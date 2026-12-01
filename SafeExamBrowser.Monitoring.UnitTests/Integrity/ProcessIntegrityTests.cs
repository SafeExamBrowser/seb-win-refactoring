/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Monitoring.Contracts.Integrity;
using SafeExamBrowser.Monitoring.Integrity;

namespace SafeExamBrowser.Monitoring.UnitTests.Integrity
{
	/// <summary>
	/// Verifies the scanner and the process snapshot with the test process itself, as these rely on the native Windows API. Foreign code is
	/// simulated within the test process by executable memory which is not backed by a file.
	/// </summary>
	[TestClass]
	public class ProcessIntegrityTests
	{
		private static readonly string INSTALLATION = AppDomain.CurrentDomain.BaseDirectory;

		private Mock<ILogger> logger;
		private int processId;

		[TestInitialize]
		public void Initialize()
		{
			TestNative.RequireWindows();

			logger = new Mock<ILogger>();
			processId = Process.GetCurrentProcess().Id;
		}

		private ProcessSnapshot Snapshot(string installationDirectory = default)
		{
			return new ProcessSnapshot(processId, new ModuleTrustPolicy(installationDirectory ?? INSTALLATION, logger.Object));
		}

		[TestMethod]
		public void SnapshotMustProvideModulesOfProcess()
		{
			using (var sut = Snapshot())
			{
				Assert.IsTrue(sut.IsCurrentProcess);
				Assert.AreEqual(processId, sut.ProcessId);
				Assert.IsTrue(sut.Modules.Any(m => Path.GetFileName(m.Path).Equals("ntdll.dll", StringComparison.OrdinalIgnoreCase)));
				Assert.IsTrue(sut.Modules.Any(m => Path.GetFileName(m.Path).Equals("kernel32.dll", StringComparison.OrdinalIgnoreCase)));
				Assert.IsTrue(sut.Modules.All(m => m.Base != 0 && m.Size != 0));
			}
		}

		[TestMethod]
		public void SnapshotMustFailForUnknownProcess()
		{
			Assert.ThrowsExactly<Win32Exception>(() => new ProcessSnapshot(int.MaxValue - 3, new ModuleTrustPolicy(INSTALLATION, logger.Object)));
		}

		[TestMethod]
		public void SnapshotMustAttributeAddressesToTheirOrigin()
		{
			var function = TestNative.GetFunction("kernel32.dll", "GetCurrentProcessId");
			var memory = TestNative.AllocateExecutable(new byte[] { 0xC3 });

			try
			{
				using (var sut = Snapshot())
				{
					var trusted = sut.Attribute(function);
					var unbacked = sut.Attribute(memory);
					var invalid = sut.Attribute(new IntPtr(0x10));

					Assert.IsTrue(trusted.IsImage);
					Assert.IsTrue(trusted.IsTrusted);
					Assert.IsTrue(trusted.Source.EndsWith("kernel32.dll", StringComparison.OrdinalIgnoreCase));
					Assert.IsFalse(unbacked.IsImage);
					Assert.IsFalse(unbacked.IsTrusted);
					Assert.IsTrue(unbacked.Source.Contains("unbacked memory"));
					Assert.IsFalse(invalid.IsTrusted);
					Assert.IsFalse(invalid.IsImage);
					Assert.IsTrue(invalid.Source.Contains("invalid address"));
				}
			}
			finally
			{
				TestNative.VirtualFree(memory, UIntPtr.Zero, TestNative.MEM_RELEASE);
			}
		}

		[TestMethod]
		public void SnapshotMustProvideInformationAboutMappedImages()
		{
			var function = TestNative.GetFunction("kernel32.dll", "GetCurrentProcessId");
			var memory = TestNative.AllocateExecutable(new byte[] { 0xC3 });

			try
			{
				using (var sut = Snapshot())
				{
					var module = sut.FindModule(function);
					var imageBase = new IntPtr(unchecked((long) module.Base));
					var header = sut.ReadHeader(imageBase);

					Assert.IsNotNull(module);
					Assert.IsTrue(sut.IsMappedImage(imageBase));
					Assert.IsFalse(sut.IsMappedImage(memory));
					Assert.IsFalse(sut.IsMappedImage(new IntPtr(0x10)));
					Assert.AreEqual((byte) 'M', header[0]);
					Assert.AreEqual((byte) 'Z', header[1]);
					Assert.IsNull(sut.ReadHeader(new IntPtr(0x10)), "An address which is not mapped has no header.");
					Assert.IsTrue(sut.GetMappedFileName(imageBase).EndsWith("kernel32.dll", StringComparison.OrdinalIgnoreCase));
					Assert.IsNull(sut.GetMappedFileName(memory));
					Assert.IsTrue(sut.IsTrusted(module));
					Assert.IsTrue(sut.IsTrusted(module), "The result is cached.");
					Assert.IsNull(sut.FindModule(memory));
				}
			}
			finally
			{
				TestNative.VirtualFree(memory, UIntPtr.Zero, TestNative.MEM_RELEASE);
			}
		}

		[TestMethod]
		public void SnapshotMustReadMemory()
		{
			var pointer = Marshal.AllocHGlobal(16);

			try
			{
				Marshal.WriteInt64(pointer, 0, 0x1122334455667788);
				Marshal.WriteInt64(pointer, 8, 0x0102030405060708);

				using (var sut = Snapshot())
				{
					var address = unchecked((ulong) pointer.ToInt64());

					Assert.IsTrue(sut.TryRead(address, 16, out var buffer));
					Assert.AreEqual(16, buffer.Length);
					Assert.AreEqual(0x1122334455667788, BitConverter.ToInt64(buffer, 0));
					Assert.IsTrue(sut.TryReadPointer(address, out var value));
					Assert.AreEqual(IntPtr.Size == 8 ? 0x1122334455667788UL : 0x55667788UL, value);
					Assert.IsFalse(sut.TryRead(0x10, 16, out _));
					Assert.IsFalse(sut.TryReadPointer(0x10, out _));
				}
			}
			finally
			{
				Marshal.FreeHGlobal(pointer);
			}
		}

		[TestMethod]
		public void ScannerMustProvideCompleteResultOrExplainOmissions()
		{
			var sut = new ProcessIntegrityScanner(INSTALLATION, TimeSpan.FromMinutes(1), logger.Object);
			var result = sut.Scan(processId, new ScanOptions { IsManagedWindow = _ => true });

			Assert.IsNotNull(result);
			Assert.IsNotNull(result.Findings);
			Assert.AreEqual(!result.Omissions.Any(), result.IsComplete);
			Assert.IsTrue(result.Omissions.All(o => !string.IsNullOrWhiteSpace(o)));
		}

		[TestMethod]
		public void ScannerMustNotFailWithoutOptions()
		{
			var sut = new ProcessIntegrityScanner(INSTALLATION, TimeSpan.Zero, logger.Object);

			Assert.IsNotNull(sut.Scan(processId, null));
			Assert.IsNotNull(sut.Scan(processId, new ScanOptions()), "The second scan reuses the cached state of the first one.");
		}

		[TestMethod]
		public void ScannerMustFailForUnknownProcess()
		{
			var sut = new ProcessIntegrityScanner(INSTALLATION, TimeSpan.FromMinutes(1), logger.Object);

			Assert.ThrowsExactly<Win32Exception>(() => sut.Scan(int.MaxValue - 3, new ScanOptions()));
		}

		[TestMethod]
		public void ScannerMustDetectThreadStartedInUnbackedMemory()
		{
			// An endless loop (jmp $), i.e. a thread which executes code which has not been loaded as module.
			var memory = TestNative.AllocateExecutable(new byte[] { 0xEB, 0xFE });
			var thread = TestNative.StartThread(memory);

			try
			{
				var sut = new ProcessIntegrityScanner(INSTALLATION, TimeSpan.FromMinutes(1), logger.Object);
				var result = sut.Scan(processId, new ScanOptions { IsManagedWindow = _ => true });
				var finding = result.Findings.FirstOrDefault(f => f.Type == IntegrityFindingType.ForeignThread);

				Assert.IsNotNull(finding, "The thread has not been detected.");
				Assert.IsTrue(finding.Description.Contains("unbacked memory"), finding.Description);
				Assert.IsTrue(finding.Description.Contains($"0x{memory.ToInt64():X}"), finding.Description);
			}
			finally
			{
				TestNative.TerminateThread(thread, 0);
				TestNative.CloseHandle(thread);
				TestNative.VirtualFree(memory, UIntPtr.Zero, TestNative.MEM_RELEASE);
			}
		}

		[TestMethod]
		public void ScannerMustReportModulesWhichAreNotTrusted()
		{
			var assembly = Path.GetFileName(typeof(ProcessIntegrityTests).Assembly.Location);
			var other = Path.Combine(Path.GetTempPath(), $"seb-install-{Guid.NewGuid():N}");

			using (var snapshot = Snapshot())
			{
				if (!snapshot.Modules.Any(m => Path.GetFileName(m.Path).Equals(assembly, StringComparison.OrdinalIgnoreCase)))
				{
					Assert.Inconclusive("The test assembly is not listed as module of the test process.");
				}
			}

			var inside = new ProcessIntegrityScanner(INSTALLATION, TimeSpan.FromMinutes(1), logger.Object).Scan(processId, new ScanOptions { IsManagedWindow = _ => true });
			var outside = new ProcessIntegrityScanner(other, TimeSpan.FromMinutes(1), logger.Object).Scan(processId, new ScanOptions { IsManagedWindow = _ => true });

			Assert.IsFalse(inside.Findings.Any(f => f.Type == IntegrityFindingType.UntrustedModule && f.Description.Contains(assembly)), "Modules of the installation directory are trusted.");
			Assert.IsTrue(outside.Findings.Any(f => f.Type == IntegrityFindingType.UntrustedModule && f.Description.Contains(assembly)), "An unsigned module outside of the installation directory must be reported.");
		}
	}
}
