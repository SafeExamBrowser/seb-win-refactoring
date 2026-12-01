/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SafeExamBrowser.Monitoring.Integrity
{
	/// <summary>
	/// A minimal parser for portable executable files, providing the original code sections of an image (with base relocations applied
	/// for any given load address) as well as the location of the control flow guard function pointers.
	/// </summary>
	internal class ImageFile
	{
		private const int IMAGE_DIRECTORY_ENTRY_BASERELOC = 5;
		private const int IMAGE_DIRECTORY_ENTRY_LOAD_CONFIG = 10;
		private const ushort IMAGE_REL_BASED_DIR64 = 10;
		private const ushort IMAGE_REL_BASED_HIGHLOW = 3;
		private const uint IMAGE_SCN_CNT_CODE = 0x00000020;
		private const uint IMAGE_SCN_MEM_EXECUTE = 0x20000000;
		private const ushort PE32 = 0x10B;
		private const ushort PE32_PLUS = 0x20B;

		private byte[] data;
		private IList<(uint Rva, ushort Type)> relocations;

		internal IList<Section> CodeSections { get; private set; }
		internal ulong GuardCheckPointer { get; private set; }
		internal ulong GuardDispatchPointer { get; private set; }
		internal ulong ImageBase { get; private set; }
		internal bool Is64Bit { get; private set; }

		internal static ImageFile Load(string path)
		{
			var image = new ImageFile();

			image.data = File.ReadAllBytes(path);

			return image.TryParse() ? image : default;
		}

		/// <summary>
		/// A truncated or otherwise malformed image is not supported, which is a regular result and not an error.
		/// </summary>
		private bool TryParse()
		{
			try
			{
				return Parse();
			}
			catch (Exception e) when (e is ArgumentException || e is OverflowException)
			{
				return false;
			}
		}

		/// <summary>
		/// Returns the original content of the given section, as it is expected to be in memory if the image is loaded at the preferred
		/// base address plus the specified delta.
		/// </summary>
		internal byte[] GetRelocatedSection(Section section, long delta)
		{
			var buffer = new byte[section.Size];

			Buffer.BlockCopy(data, (int) section.RawOffset, buffer, 0, (int) Math.Min(section.Size, section.RawSize));

			if (delta != 0)
			{
				foreach (var (rva, type) in relocations)
				{
					var offset = (long) rva - section.VirtualAddress;

					if (type == IMAGE_REL_BASED_DIR64 && offset >= 0 && offset + 8 <= buffer.Length)
					{
						var value = unchecked((long) BitConverter.ToUInt64(buffer, (int) offset) + delta);

						Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buffer, (int) offset, 8);
					}
					else if (type == IMAGE_REL_BASED_HIGHLOW && offset >= 0 && offset + 4 <= buffer.Length)
					{
						var value = unchecked((uint) (BitConverter.ToUInt32(buffer, (int) offset) + delta));

						Buffer.BlockCopy(BitConverter.GetBytes(value), 0, buffer, (int) offset, 4);
					}
				}
			}

			return buffer;
		}

		private bool Parse()
		{
			if (data.Length < 0x40 || data[0] != 'M' || data[1] != 'Z')
			{
				return false;
			}

			var header = BitConverter.ToInt32(data, 0x3C);

			if (header <= 0 || header + 0x18 >= data.Length || BitConverter.ToUInt32(data, header) != 0x00004550)
			{
				return false;
			}

			var sectionCount = BitConverter.ToUInt16(data, header + 6);
			var optionalHeaderSize = BitConverter.ToUInt16(data, header + 20);
			var optional = header + 24;

			if (optional + 2 > data.Length)
			{
				return false;
			}

			var magic = BitConverter.ToUInt16(data, optional);

			if (magic != PE32 && magic != PE32_PLUS)
			{
				return false;
			}

			Is64Bit = magic == PE32_PLUS;

			// The fixed fields of the optional header (up to and including the number of data directories) must be declared by the header and
			// stored in the file. An optional header which is complete but declares no data directories is valid.
			var directories = optional + (Is64Bit ? 112 : 96);

			if (optionalHeaderSize < directories - optional || directories > data.Length)
			{
				return false;
			}

			ImageBase = Is64Bit ? BitConverter.ToUInt64(data, optional + 24) : BitConverter.ToUInt32(data, optional + 28);

			var directoryCount = BitConverter.ToUInt32(data, optional + (Is64Bit ? 108 : 92));

			// Only directory entries which are declared and fit within both the optional header and the file are present.
			var available = Math.Max(0, Math.Min(optional + optionalHeaderSize, data.Length) - directories) / 8;

			directoryCount = (uint) Math.Min(directoryCount, (uint) available);
			var sections = new List<Section>();
			var sectionTable = optional + optionalHeaderSize;

			// The section table must be stored in the file as well.
			if (sectionTable + sectionCount * 40 > data.Length)
			{
				return false;
			}

			for (var index = 0; index < sectionCount; index++)
			{
				var entry = sectionTable + index * 40;
				var section = new Section
				{
					VirtualSize = BitConverter.ToUInt32(data, entry + 8),
					VirtualAddress = BitConverter.ToUInt32(data, entry + 12),
					RawSize = BitConverter.ToUInt32(data, entry + 16),
					RawOffset = BitConverter.ToUInt32(data, entry + 20),
					Characteristics = BitConverter.ToUInt32(data, entry + 36)
				};

				sections.Add(section);
			}

			CodeSections = sections
				.Where(s => (s.Characteristics & (IMAGE_SCN_MEM_EXECUTE | IMAGE_SCN_CNT_CODE)) != 0)
				.Where(s => s.RawOffset + Math.Min(s.Size, s.RawSize) <= data.Length)
				.ToList();

			relocations = directoryCount > IMAGE_DIRECTORY_ENTRY_BASERELOC ? ParseRelocations(sections, directories) : new List<(uint, ushort)>();

			if (directoryCount > IMAGE_DIRECTORY_ENTRY_LOAD_CONFIG)
			{
				ParseLoadConfiguration(sections, directories);
			}

			return true;
		}

		private IList<(uint, ushort)> ParseRelocations(IList<Section> sections, int directories)
		{
			var result = new List<(uint, ushort)>();
			var rva = BitConverter.ToUInt32(data, directories + IMAGE_DIRECTORY_ENTRY_BASERELOC * 8);
			var size = BitConverter.ToUInt32(data, directories + IMAGE_DIRECTORY_ENTRY_BASERELOC * 8 + 4);

			if (rva != 0 && TryGetOffset(sections, rva, out var offset))
			{
				var end = Math.Min(offset + size, data.Length);

				while (offset + 8 <= end)
				{
					var page = BitConverter.ToUInt32(data, (int) offset);
					var blockSize = BitConverter.ToUInt32(data, (int) offset + 4);

					if (blockSize < 8)
					{
						break;
					}

					for (var entry = offset + 8; entry + 2 <= offset + blockSize && entry + 2 <= end; entry += 2)
					{
						var value = BitConverter.ToUInt16(data, (int) entry);

						result.Add((page + (uint) (value & 0x0FFF), (ushort) (value >> 12)));
					}

					offset += blockSize;
				}
			}

			return result;
		}

		private void ParseLoadConfiguration(IList<Section> sections, int directories)
		{
			var rva = BitConverter.ToUInt32(data, directories + IMAGE_DIRECTORY_ENTRY_LOAD_CONFIG * 8);

			if (rva != 0 && TryGetOffset(sections, rva, out var offset) && offset + 4 <= data.Length)
			{
				var size = BitConverter.ToUInt32(data, (int) offset);
				var check = Is64Bit ? 0x70 : 0x48;
				var dispatch = Is64Bit ? 0x78 : 0x4C;
				var pointerSize = Is64Bit ? 8 : 4;

				if (size >= check + pointerSize && offset + check + pointerSize <= data.Length)
				{
					GuardCheckPointer = Is64Bit ? BitConverter.ToUInt64(data, (int) offset + check) : BitConverter.ToUInt32(data, (int) offset + check);
				}

				if (size >= dispatch + pointerSize && offset + dispatch + pointerSize <= data.Length)
				{
					GuardDispatchPointer = Is64Bit ? BitConverter.ToUInt64(data, (int) offset + dispatch) : BitConverter.ToUInt32(data, (int) offset + dispatch);
				}
			}
		}

		/// <summary>
		/// Maps the given address to the file, provided it lies within the data of a section which is actually stored in the file (i.e. not in
		/// the zero-filled tail of a section).
		/// </summary>
		private bool TryGetOffset(IList<Section> sections, uint rva, out long offset)
		{
			var section = sections.FirstOrDefault(s => rva >= s.VirtualAddress && rva < s.VirtualAddress + Math.Min(s.Size, s.RawSize));

			offset = section != default ? section.RawOffset + (rva - section.VirtualAddress) : default;

			return section != default && offset < data.Length;
		}

		internal class Section
		{
			internal uint Characteristics { get; set; }
			internal uint RawOffset { get; set; }
			internal uint RawSize { get; set; }
			internal uint VirtualAddress { get; set; }
			internal uint VirtualSize { get; set; }

			internal uint Size => VirtualSize != 0 ? VirtualSize : RawSize;
		}
	}
}
