/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SafeExamBrowser.Monitoring.Integrity;

namespace SafeExamBrowser.Monitoring.UnitTests.Integrity
{
	[TestClass]
	public class ImageFileTests
	{
		private const ushort DIR64 = 10;
		private const ushort HIGHLOW = 3;

		private string path;

		[TestCleanup]
		public void Cleanup()
		{
			if (path != default && File.Exists(path))
			{
				File.Delete(path);
			}
		}

		private ImageFile Load(PeBuilder builder)
		{
			path = builder.Save();

			return ImageFile.Load(path);
		}

		[TestMethod]
		public void MustParse64BitImage()
		{
			var code = new byte[] { 0x90, 0x90, 0xC3, 0xCC };
			var sut = Load(new PeBuilder { ImageBase = 0x180000000 }.AddCode(0x1000, code).AddSection(".data", 0x2000, new byte[16], PeBuilder.DATA));

			Assert.IsNotNull(sut);
			Assert.IsTrue(sut.Is64Bit);
			Assert.AreEqual(0x180000000UL, sut.ImageBase);
			Assert.AreEqual(1, sut.CodeSections.Count);
			Assert.AreEqual(0x1000u, sut.CodeSections.Single().VirtualAddress);
			Assert.AreEqual((uint) code.Length, sut.CodeSections.Single().Size);
			CollectionAssert.AreEqual(code, sut.GetRelocatedSection(sut.CodeSections.Single(), 0));
		}

		[TestMethod]
		public void MustParse32BitImage()
		{
			var sut = Load(new PeBuilder { Is64Bit = false, ImageBase = 0x400000 }.AddCode(0x1000, new byte[8]));

			Assert.IsNotNull(sut);
			Assert.IsFalse(sut.Is64Bit);
			Assert.AreEqual(0x400000UL, sut.ImageBase);
			Assert.AreEqual(1, sut.CodeSections.Count);
		}

		[TestMethod]
		public void MustUseRawSizeIfVirtualSizeIsZero()
		{
			var sut = Load(new PeBuilder().AddCode(0x1000, new byte[24], 0));

			Assert.AreEqual(24u, sut.CodeSections.Single().Size);
		}

		[TestMethod]
		public void MustApplyBaseRelocationsForLoadAddressDelta()
		{
			var code = new byte[32];
			var sut = default(ImageFile);

			Array.Copy(BitConverter.GetBytes(0x180001000UL), 0, code, 8, 8);
			Array.Copy(BitConverter.GetBytes(0x180002000UL), 0, code, 24, 8);

			sut = Load(new PeBuilder { ImageBase = 0x180000000 }.AddCode(0x1000, code).AddRelocations(0x2000, 0x1000, (8, DIR64), (24, DIR64), (0, 0)));

			var original = sut.GetRelocatedSection(sut.CodeSections.Single(), 0);
			var moved = sut.GetRelocatedSection(sut.CodeSections.Single(), 0x10000);

			CollectionAssert.AreEqual(code, original);
			Assert.AreEqual(0x180011000UL, BitConverter.ToUInt64(moved, 8));
			Assert.AreEqual(0x180012000UL, BitConverter.ToUInt64(moved, 24));
			Assert.AreEqual(0UL, BitConverter.ToUInt64(moved, 0), "Content without relocation must not change.");
		}

		[TestMethod]
		public void MustApplyHighLowRelocationsOfImagesWith32Bit()
		{
			var code = new byte[16];
			var sut = default(ImageFile);

			Array.Copy(BitConverter.GetBytes(0x401000u), 0, code, 4, 4);

			sut = Load(new PeBuilder { Is64Bit = false, ImageBase = 0x400000 }.AddCode(0x1000, code).AddRelocations(0x2000, 0x1000, (4, HIGHLOW)));

			var moved = sut.GetRelocatedSection(sut.CodeSections.Single(), -0x1000);

			Assert.AreEqual(0x400000u, BitConverter.ToUInt32(moved, 4));
		}

		[TestMethod]
		public void MustNotRelocateEntriesWhichDoNotFitIntoTheSection()
		{
			// The first entry lies far beyond the section, the second one only partially overlaps its end.
			var code = new byte[8];
			var sut = Load(new PeBuilder().AddCode(0x1000, code).AddRelocations(0x2000, 0x1000, (0xFF8, DIR64), (4, DIR64)));
			var moved = sut.GetRelocatedSection(sut.CodeSections.Single(), 1);

			CollectionAssert.AreEqual(code, moved);
		}

		[TestMethod]
		public void MustParseGuardPointersOf64BitImage()
		{
			var sut = Load(new PeBuilder().AddCode(0x1000, new byte[8]).AddLoadConfiguration(0x2000, 0x180004000, 0x180005000));

			Assert.AreEqual(0x180004000UL, sut.GuardCheckPointer);
			Assert.AreEqual(0x180005000UL, sut.GuardDispatchPointer);
		}

		[TestMethod]
		public void MustParseGuardPointersOf32BitImage()
		{
			var sut = Load(new PeBuilder { Is64Bit = false }.AddCode(0x1000, new byte[8]).AddLoadConfiguration(0x2000, 0x404000, 0x405000));

			Assert.AreEqual(0x404000UL, sut.GuardCheckPointer);
			Assert.AreEqual(0x405000UL, sut.GuardDispatchPointer);
		}

		[TestMethod]
		public void MustNotFindGuardPointersWithoutLoadConfiguration()
		{
			var sut = Load(new PeBuilder().AddCode(0x1000, new byte[8]));

			Assert.AreEqual(0UL, sut.GuardCheckPointer);
			Assert.AreEqual(0UL, sut.GuardDispatchPointer);
		}

		[TestMethod]
		public void MustAcceptCompleteOptionalHeaderWithoutDataDirectories()
		{
			var sut = Load(new PeBuilder { DirectoryCount = 0 }.AddCode(0x1000, new byte[8]));

			Assert.IsNotNull(sut);
			Assert.AreEqual(1, sut.CodeSections.Count);
			Assert.AreEqual(0UL, sut.GuardCheckPointer);
		}

		[TestMethod]
		public void MustIgnoreDirectoriesBeyondTheOptionalHeader()
		{
			// The image declares more data directories than the optional header can hold, thus the section table must not be read as directories.
			var sut = Load(new PeBuilder { DirectoryCount = 0 }.AddCode(0x1000, new byte[8]));
			var builder = new PeBuilder { DirectoryCount = 0xFFFF, OptionalHeaderSize = 112 }.AddCode(0x1000, new byte[8]);

			Assert.IsNotNull(sut);

			sut = Load(builder);

			Assert.IsNotNull(sut);
			Assert.AreEqual(1, sut.CodeSections.Count);
			Assert.AreEqual(0UL, sut.GuardCheckPointer);
		}

		[TestMethod]
		public void MustRejectTruncatedOptionalHeader()
		{
			// The file ends right after the magic number of the optional header, i.e. before the number of data directories.
			var builder = new PeBuilder { Is64Bit = false }.AddCode(0x1000, new byte[8]);
			var truncated = PeBuilder.HEADER + 24 + 2 + 8;

			builder.Truncate = truncated;

			Assert.IsNull(Load(builder));
		}

		[TestMethod]
		public void MustRejectTruncatedOptionalHeaderOf64BitImage()
		{
			var builder = new PeBuilder().AddCode(0x1000, new byte[8]);

			builder.Truncate = PeBuilder.HEADER + 24 + 100;

			Assert.IsNull(Load(builder));
		}

		[TestMethod]
		public void MustRejectOptionalHeaderWhichIsTooSmallForItsFixedFields()
		{
			foreach (var is64Bit in new[] { true, false })
			{
				var builder = new PeBuilder { Is64Bit = is64Bit, OptionalHeaderSize = 64 }.AddCode(0x1000, new byte[8]);

				Assert.IsNull(Load(builder), $"64 bit: {is64Bit}");
			}
		}

		[TestMethod]
		public void MustRejectSectionTableBeyondEndOfFile()
		{
			var builder = new PeBuilder { DeclaredSectionCount = 200 }.AddCode(0x1000, new byte[8]);

			builder.Truncate = 0x400;

			Assert.IsNull(Load(builder));
		}

		[TestMethod]
		public void MustRejectFilesWhichAreNotPortableExecutables()
		{
			var valid = new PeBuilder().AddCode(0x1000, new byte[8]).Build();
			var tooShort = new byte[] { (byte) 'M', (byte) 'Z' };
			var noDosSignature = (byte[]) valid.Clone();
			var noPeSignature = (byte[]) valid.Clone();
			var unknownMagic = (byte[]) valid.Clone();
			var invalidHeaderOffset = (byte[]) valid.Clone();
			var headerBeyondFile = (byte[]) valid.Clone();

			noDosSignature[0] = 0;
			noPeSignature[PeBuilder.HEADER] = 0;
			unknownMagic[PeBuilder.HEADER + 24] = 0x55;
			invalidHeaderOffset[0x3C] = 0;
			invalidHeaderOffset[0x3D] = 0;
			Array.Copy(BitConverter.GetBytes(int.MaxValue - 4), 0, headerBeyondFile, 0x3C, 4);

			foreach (var data in new[] { tooShort, noDosSignature, noPeSignature, unknownMagic, invalidHeaderOffset, headerBeyondFile })
			{
				path = Path.Combine(Path.GetTempPath(), $"seb-pe-{Guid.NewGuid():N}.bin");
				File.WriteAllBytes(path, data);

				Assert.IsNull(ImageFile.Load(path));
				File.Delete(path);
			}
		}

		[TestMethod]
		public void MustNotMapAddressesWithinTheZeroFilledTailOfASection()
		{
			// The relocation directory points into the part of its section which is not stored in the file, thus nothing can be read there.
			var code = new byte[16];
			var builder = new PeBuilder().AddCode(0x1000, code).AddRelocations(0x2000, 0x1000, (0, DIR64));
			var data = builder.Build();
			var sut = default(ImageFile);

			Array.Copy(BitConverter.GetBytes(0x3000u), 0, data, PeBuilder.HEADER + 24 + 112 + 5 * 8, 4);
			path = Path.Combine(Path.GetTempPath(), $"seb-pe-{Guid.NewGuid():N}.bin");
			File.WriteAllBytes(path, data);
			sut = ImageFile.Load(path);

			CollectionAssert.AreEqual(code, sut.GetRelocatedSection(sut.CodeSections.Single(), 0x1000));
		}

		[TestMethod]
		public void MustIgnoreSectionsWhichAreNotStoredInTheFile()
		{
			var builder = new PeBuilder().AddCode(0x1000, new byte[0x200]).AddCode(0x2000, new byte[0x200]);

			builder.Truncate = 0x400 + 0x200;

			var sut = Load(builder);

			Assert.IsNotNull(sut);
			Assert.AreEqual(1, sut.CodeSections.Count);
			Assert.AreEqual(0x1000u, sut.CodeSections.Single().VirtualAddress);
		}

		[TestMethod]
		public void MustFailIfFileDoesNotExist()
		{
			Assert.ThrowsExactly<FileNotFoundException>(() => ImageFile.Load(Path.Combine(Path.GetTempPath(), $"seb-pe-{Guid.NewGuid():N}.missing")));
		}
	}
}
