/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Monitoring.Contracts.Integrity;
using SafeExamBrowser.Monitoring.Integrity;

namespace SafeExamBrowser.Monitoring.UnitTests.Integrity
{
	[TestClass]
	public class ModuleTrustPolicyTests
	{
		private string directory;
		private Mock<ILogger> logger;

		[TestInitialize]
		public void Initialize()
		{
			directory = Path.Combine(Path.GetTempPath(), $"seb-install-{Guid.NewGuid():N}");
			logger = new Mock<ILogger>();

			Directory.CreateDirectory(directory);
		}

		[TestCleanup]
		public void Cleanup()
		{
			Directory.Delete(directory, true);
		}

		private string CreateFile(string folder, string name = "module.dll")
		{
			var path = Path.Combine(folder, name);

			Directory.CreateDirectory(folder);
			File.WriteAllBytes(path, new PeBuilder().AddCode(0x1000, new byte[16]).Build());

			return path;
		}

		private static void RequireWindows()
		{
			if (Environment.OSVersion.Platform != PlatformID.Win32NT)
			{
				Assert.Inconclusive("The verification of code signatures requires Windows.");
			}
		}

		private static string System32(string name)
		{
			return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), name);
		}

		[TestMethod]
		public void MustNotTrustEmptyPaths()
		{
			var sut = new ModuleTrustPolicy(directory, logger.Object);

			Assert.IsFalse(sut.IsTrusted(null));
			Assert.IsFalse(sut.IsTrusted(string.Empty));
			Assert.IsFalse(sut.IsTrusted("   "));
		}

		[TestMethod]
		public void MustNotTrustMissingFiles()
		{
			var sut = new ModuleTrustPolicy(directory, logger.Object);

			Assert.IsFalse(sut.IsTrusted(Path.Combine(directory, "missing.dll")));
		}

		[TestMethod]
		public void MustTrustFilesInInstallationDirectory()
		{
			var sut = new ModuleTrustPolicy(directory, logger.Object);

			Assert.IsTrue(sut.IsTrusted(CreateFile(directory)));
			Assert.IsTrue(sut.IsTrusted(CreateFile(Path.Combine(directory, "Sub", "Folder"))), "Files in subdirectories belong to the installation as well.");
		}

		[TestMethod]
		public void MustNotTrustFilesInDirectoryWithSamePrefixAsInstallationDirectory()
		{
			var sut = new ModuleTrustPolicy(directory, logger.Object);

			// On other platforms, the verification of the signature is not available, which results in the same (untrusted) outcome.
			Assert.IsFalse(sut.IsTrusted(CreateFile(directory + "-other")));

			Directory.Delete(directory + "-other", true);
		}

		[TestMethod]
		public void MustNotTrustAnythingWithoutInstallationDirectoryExceptSignedFiles()
		{
			var sut = new ModuleTrustPolicy(null, logger.Object);

			Assert.IsFalse(sut.IsTrusted(CreateFile(directory)), "An unsigned file must not be trusted.");
		}

		[TestMethod]
		public void MustNotTrustUnsignedFileOutsideOfInstallationDirectory()
		{
			RequireWindows();

			var sut = new ModuleTrustPolicy(Path.Combine(directory, "install"), logger.Object);

			Assert.IsFalse(sut.IsTrusted(CreateFile(Path.Combine(directory, "other"))));
			logger.Verify(l => l.Warn(It.Is<string>(m => m.Contains("does not have a valid code signature"))), Times.AtLeastOnce);
		}

		[TestMethod]
		public void MustTrustFilesSignedByMicrosoft()
		{
			RequireWindows();

			var sut = new ModuleTrustPolicy(directory, logger.Object);

			Assert.IsTrue(sut.IsTrusted(System32("kernel32.dll")));
			Assert.IsTrue(sut.IsTrusted(System32("kernel32.dll")), "The second verification is answered by the cache.");
			Assert.IsTrue(sut.IsTrusted(System32("ntdll.dll")));
		}

		[TestMethod]
		public void MustTrustModuleWhichMatchesTheImageInMemory()
		{
			RequireWindows();

			var sut = new ModuleTrustPolicy(directory, logger.Object);
			var header = new byte[0x1000];

			using (var stream = File.OpenRead(System32("kernel32.dll")))
			{
				stream.Read(header, 0, header.Length);
			}

			Assert.IsTrue(sut.IsTrusted(System32("kernel32.dll"), header));
		}

		[TestMethod]
		public void MustNotTrustModuleWhichDoesNotMatchTheImageInMemory()
		{
			RequireWindows();

			var sut = new ModuleTrustPolicy(directory, logger.Object);
			var other = new byte[0x1000];

			using (var stream = File.OpenRead(System32("ntdll.dll")))
			{
				stream.Read(other, 0, other.Length);
			}

			Assert.IsFalse(sut.IsTrusted(System32("kernel32.dll"), other));
			Assert.IsFalse(sut.IsTrusted(System32("kernel32.dll"), new byte[0]), "An inaccessible header does not match any file.");
			logger.Verify(l => l.Warn(It.Is<string>(m => m.Contains("does not match the image loaded in memory"))), Times.AtLeastOnce);
		}

		[TestMethod]
		public void MustTrustConfiguredPublishersOnly()
		{
			RequireWindows();

			var sut = new ModuleTrustPolicy(directory, logger.Object);

			// Files signed by Microsoft are trusted regardless of the configuration.
			sut.Configure(new ScanOptions { BlockUntrustedPublishers = true, TrustedPublishers = new[] { " ", null, " Contoso Ltd. " } });

			Assert.IsTrue(sut.IsTrusted(System32("kernel32.dll")));

			sut.Configure(null);

			Assert.IsTrue(sut.IsTrusted(System32("kernel32.dll")));
		}
	}
}
