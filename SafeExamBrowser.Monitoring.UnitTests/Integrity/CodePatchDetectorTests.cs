/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Monitoring.Contracts.Integrity;
using SafeExamBrowser.Monitoring.Integrity;

namespace SafeExamBrowser.Monitoring.UnitTests.Integrity
{
	/// <summary>
	/// Verifies the detection of modified operating system code by patching the code of a rarely used function of <c>user32.dll</c> within
	/// the test process. The original code is always restored. The patches only work for a 64-bit process, as they use RIP-relative addressing.
	/// </summary>
	[TestClass]
	public class CodePatchDetectorTests
	{
		private const string MODULE = "user32.dll";
		private const string FUNCTION = "GetDoubleClickTime";

		private CodePatchDetector sut;
		private ProcessSnapshot snapshot;
		private IntPtr function;
		private byte[] original;
		private readonly IList<IntPtr> allocations = new List<IntPtr>();

		[TestInitialize]
		public void Initialize()
		{
			TestNative.RequireWindows();

			if (!Environment.Is64BitProcess)
			{
				Assert.Inconclusive("The patches are only applicable to a 64-bit process.");
			}

			var logger = new Mock<ILogger>();

			function = TestNative.GetFunction(MODULE, FUNCTION);
			sut = new CodePatchDetector(logger.Object);
			snapshot = new ProcessSnapshot(Process.GetCurrentProcess().Id, new ModuleTrustPolicy(AppDomain.CurrentDomain.BaseDirectory, logger.Object));
		}

		[TestCleanup]
		public void Cleanup()
		{
			if (original != default)
			{
				TestNative.Restore(function, original);
			}

			foreach (var allocation in allocations)
			{
				TestNative.VirtualFree(allocation, UIntPtr.Zero, TestNative.MEM_RELEASE);
			}

			snapshot?.Dispose();
		}

		private IList<IntegrityFinding> Detect()
		{
			var findings = new List<IntegrityFinding>();

			snapshot.Dispose();
			snapshot = new ProcessSnapshot(Process.GetCurrentProcess().Id, new ModuleTrustPolicy(AppDomain.CurrentDomain.BaseDirectory, new Mock<ILogger>().Object));
			sut.Detect(snapshot, findings);

			return findings.Where(f => f.Type == IntegrityFindingType.CodePatch && f.Description.Contains(MODULE)).ToList();
		}

		private IntPtr Allocate(params byte[] content)
		{
			var memory = TestNative.AllocateExecutable(content);

			allocations.Add(memory);

			return memory;
		}

		/// <summary>
		/// jmp qword ptr [rip + 0]; dq target
		/// </summary>
		private static byte[] JumpTo(IntPtr target)
		{
			return new byte[] { 0xFF, 0x25, 0, 0, 0, 0 }.Concat(BitConverter.GetBytes(target.ToInt64())).ToArray();
		}

		/// <summary>
		/// call qword ptr [rip + 0]; dq target
		/// </summary>
		private static byte[] CallTo(IntPtr target)
		{
			return new byte[] { 0xFF, 0x15, 0, 0, 0, 0 }.Concat(BitConverter.GetBytes(target.ToInt64())).ToArray();
		}

		private void ApplyPatch(byte[] patch)
		{
			Detect();

			original = TestNative.Patch(function, patch);
		}

		[TestMethod]
		public void MustNotReportUnmodifiedCode()
		{
			Assert.AreEqual(0, Detect().Count);
			Assert.AreEqual(0, Detect().Count, "The second verification is answered by the cached state.");
		}

		[TestMethod]
		public void MustReportRedirectionToUnbackedMemory()
		{
			var target = Allocate(0xC3);

			ApplyPatch(JumpTo(target));

			var findings = Detect();

			Assert.IsTrue(findings.Any(), "The modified code has not been detected.");
			Assert.IsTrue(findings.First().Description.Contains(FUNCTION) || findings.First().Description.Contains("RVA"), findings.First().Description);
			Assert.IsTrue(findings.First().Description.Contains("unbacked memory"), findings.First().Description);
		}

		[TestMethod]
		public void MustToleratePlainRedirectionToTrustedModule()
		{
			var target = TestNative.GetFunction("kernel32.dll", "GetCurrentProcessId");

			ApplyPatch(JumpTo(target));

			Assert.AreEqual(0, Detect().Count, "A redirection to a trusted module is tolerated.");
		}

		[TestMethod]
		public void MustReportAgainAfterTolerableRedirectionIsChangedToUntrustedTarget()
		{
			var trusted = TestNative.GetFunction("kernel32.dll", "GetCurrentProcessId");
			var memory = Allocate(0xC3);

			ApplyPatch(JumpTo(trusted));

			Assert.AreEqual(0, Detect().Count);

			TestNative.Patch(function, JumpTo(memory));

			Assert.IsTrue(Detect().Any(), "A changed destination must not be accepted by a cached verdict.");
		}

		[TestMethod]
		public void MustReportRedirectionViaTrampolineWhichReturns()
		{
			// The trampoline calls a trusted function and returns into its own (unverified) memory afterwards.
			var trusted = TestNative.GetFunction("kernel32.dll", "GetCurrentProcessId");
			var trampoline = Allocate(CallTo(trusted).Concat(new byte[] { 0xC3 }).ToArray());

			ApplyPatch(JumpTo(trampoline));

			Assert.IsTrue(Detect().Any(), "A trampoline which returns must not be resolved to the called image.");
		}

		[TestMethod]
		public void MustToleratePlainRedirectionViaTrampolineWhichDoesNotReturn()
		{
			var trusted = TestNative.GetFunction("kernel32.dll", "GetCurrentProcessId");
			var trampoline = Allocate(JumpTo(trusted));

			ApplyPatch(JumpTo(trampoline));

			Assert.AreEqual(0, Detect().Count);
		}

		[TestMethod]
		public void MustVerifyCodeFollowingACallWithInlineTarget()
		{
			// After the call returns, execution continues at the bytes which contain the target address, i.e. they are code and not data.
			var trusted = TestNative.GetFunction("kernel32.dll", "GetCurrentProcessId");

			ApplyPatch(CallTo(trusted));

			Assert.IsTrue(Detect().Any(), "The bytes following the call must be verified.");
		}

		[TestMethod]
		public void MustReportOtherModificationsOfCode()
		{
			ApplyPatch(new byte[] { 0x90, 0x90, 0x90, 0xC3, 0x90, 0x90, 0x90, 0x90 });

			var findings = Detect();

			Assert.IsTrue(findings.Any());
			Assert.IsTrue(findings.First().Description.Contains("has been modified"), findings.First().Description);
		}

		[TestMethod]
		public void MustAcceptRestoredCode()
		{
			var target = Allocate(0xC3);

			ApplyPatch(JumpTo(target));
			Assert.IsTrue(Detect().Any());

			TestNative.Restore(function, original);
			original = default;

			Assert.AreEqual(0, Detect().Count);
		}
	}
}
