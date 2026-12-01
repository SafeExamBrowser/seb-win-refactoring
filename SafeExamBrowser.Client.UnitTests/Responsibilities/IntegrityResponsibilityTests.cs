/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 * 
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using SafeExamBrowser.Client.Contracts;
using SafeExamBrowser.Client.Responsibilities;
using SafeExamBrowser.Communication.Contracts.Proxies;
using SafeExamBrowser.Configuration.Contracts.Cryptography;
using SafeExamBrowser.Core.Contracts.ResponsibilityModel;
using SafeExamBrowser.I18n.Contracts;
using SafeExamBrowser.Integrity.Contracts;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Monitoring.Contracts;
using SafeExamBrowser.Monitoring.Contracts.Integrity;
using SafeExamBrowser.Settings;
using SafeExamBrowser.Settings.UserInterface;
using SafeExamBrowser.UserInterface.Contracts;
using SafeExamBrowser.UserInterface.Contracts.MessageBox;
using SafeExamBrowser.UserInterface.Contracts.Windows;
using SafeExamBrowser.UserInterface.Contracts.Windows.Data;

namespace SafeExamBrowser.Client.UnitTests.Responsibilities
{
	[TestClass]
	public class IntegrityResponsibilityTests
	{
		private const int INTERVAL_MS = 5;
		private const int TIMEOUT_MS = 5000;

		private ClientContext context;
		private Mock<ICoordinator> coordinator;
		private Mock<ILockScreen> lockScreen;
		private Mock<ILogger> logger;
		private Mock<IMessageBox> messageBox;
		private Mock<IProcessIntegrityScanner> scanner;
		private Mock<IRuntimeProxy> runtime;
		private AppSettings settings;
		private Mock<ISuspensionMonitor> suspensionMonitor;
		private Mock<IText> text;
		private Mock<IUserInterfaceFactory> uiFactory;

		private IntegrityResponsibility sut;

		[TestInitialize]
		public void Initialize()
		{
			var hashAlgorithm = new Mock<IHashAlgorithm>();
			var responsibilities = new Mock<IResponsibilityCollection<ClientTask>>();

			context = new ClientContext();
			coordinator = new Mock<ICoordinator>();
			lockScreen = new Mock<ILockScreen>();
			logger = new Mock<ILogger>();
			messageBox = new Mock<IMessageBox>();
			runtime = new Mock<IRuntimeProxy>();
			scanner = new Mock<IProcessIntegrityScanner>();
			settings = new AppSettings();
			suspensionMonitor = new Mock<ISuspensionMonitor>();
			text = new Mock<IText>();
			uiFactory = new Mock<IUserInterfaceFactory>();

			context.HashAlgorithm = hashAlgorithm.Object;
			context.IntegrityModule = new Mock<IIntegrityModule>().Object;
			context.MessageBox = messageBox.Object;
			context.Responsibilities = responsibilities.Object;
			context.Runtime = runtime.Object;
			context.Settings = settings;
			context.UserInterfaceFactory = uiFactory.Object;

			settings.Security.VerifyProcessIntegrity = true;

			coordinator.Setup(c => c.RequestSessionLock()).Returns(true);
			lockScreen.Setup(l => l.WaitForResult()).Returns(new LockScreenResult { Canceled = true });
			runtime.Setup(r => r.RequestShutdown()).Returns(new CommunicationResult(true));
			uiFactory
				.Setup(f => f.CreateLockScreen(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IEnumerable<LockScreenOption>>(), It.IsAny<LockScreenSettings>()))
				.Returns(lockScreen.Object);

			// Process integrity is verified at the given interval, whereas the other integrity verification is irrelevant for these tests.
			sut = new IntegrityResponsibility(context, coordinator.Object, int.MaxValue / 2, logger.Object, scanner.Object, INTERVAL_MS, suspensionMonitor.Object, text.Object);
		}

		[TestCleanup]
		public void Cleanup()
		{
			sut.Assume(ClientTask.PrepareShutdown_Wave2);
		}

		private static ScanResult Violation(IntegrityFindingType type = IntegrityFindingType.UntrustedModule, IntPtr window = default, string[] omissions = default)
		{
			return new ScanResult(new[] { new IntegrityFinding(type, "Injected code", window) }, omissions);
		}

		[TestMethod]
		public void MustShowLockScreenAndRequestShutdownIfProcessIntegrityIsCompromised()
		{
			var released = new ManualResetEvent(false);

			coordinator.Setup(c => c.ReleaseSessionLock()).Callback(() => released.Set());
			scanner.Setup(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>())).Returns(Violation());

			sut.Assume(ClientTask.StartMonitoring);

			Assert.IsTrue(released.WaitOne(TIMEOUT_MS), "The violation was not handled.");

			lockScreen.Verify(l => l.Show(), Times.Once);
			runtime.Verify(r => r.RequestShutdown(), Times.Once);
			logger.Verify(l => l.Error(It.Is<string>(m => m.Contains("Injected code"))), Times.AtLeastOnce);
		}

		[TestMethod]
		public void MustHandleViolationOnlyOnce()
		{
			var scans = 0;
			var released = new ManualResetEvent(false);

			coordinator.Setup(c => c.ReleaseSessionLock()).Callback(() => released.Set());
			scanner.Setup(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>())).Returns(Violation()).Callback(() => Interlocked.Increment(ref scans));

			sut.Assume(ClientTask.StartMonitoring);

			Assert.IsTrue(released.WaitOne(TIMEOUT_MS));
			SpinWait.SpinUntil(() => Volatile.Read(ref scans) >= 5, TIMEOUT_MS);

			runtime.Verify(r => r.RequestShutdown(), Times.Once);
			coordinator.Verify(c => c.RequestSessionLock(), Times.Once);
		}

		[TestMethod]
		public void MustActOnFindingsEvenIfScanIsIncomplete()
		{
			var released = new ManualResetEvent(false);

			coordinator.Setup(c => c.ReleaseSessionLock()).Callback(() => released.Set());
			scanner.Setup(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>())).Returns(Violation(omissions: new[] { "the threads could not be enumerated" }));

			sut.Assume(ClientTask.StartMonitoring);

			Assert.IsTrue(released.WaitOne(TIMEOUT_MS));
			runtime.Verify(r => r.RequestShutdown(), Times.Once);
		}

		[TestMethod]
		public void MustNotLockIfProcessIntegrityIsValid()
		{
			var scans = 0;

			scanner.Setup(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>())).Returns(new ScanResult(new IntegrityFinding[0])).Callback(() => Interlocked.Increment(ref scans));

			sut.Assume(ClientTask.StartMonitoring);

			Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref scans) >= 3, TIMEOUT_MS), "Process integrity was not verified repeatedly.");

			coordinator.Verify(c => c.RequestSessionLock(), Times.Never);
			runtime.Verify(r => r.RequestShutdown(), Times.Never);
			logger.Verify(l => l.Debug(It.Is<string>(m => m.Contains("successfully verified"))), Times.AtLeastOnce);
		}

		[TestMethod]
		public void MustNotConsiderIncompleteScanAsSuccessfulVerification()
		{
			var scans = 0;

			scanner.Setup(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>())).Returns(new ScanResult(new IntegrityFinding[0], new[] { "the thread snapshot could not be created" })).Callback(() => Interlocked.Increment(ref scans));

			sut.Assume(ClientTask.StartMonitoring);

			Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref scans) >= 3, TIMEOUT_MS));

			coordinator.Verify(c => c.RequestSessionLock(), Times.Never);
			logger.Verify(l => l.Warn(It.Is<string>(m => m.Contains("could not be verified completely") && m.Contains("thread snapshot"))), Times.AtLeastOnce);
			logger.Verify(l => l.Debug(It.Is<string>(m => m.Contains("successfully verified"))), Times.Never);
		}

		[TestMethod]
		public void MustStillRequestShutdownIfLockScreenFails()
		{
			var released = new ManualResetEvent(false);

			coordinator.Setup(c => c.ReleaseSessionLock()).Callback(() => released.Set());
			scanner.Setup(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>())).Returns(Violation());
			uiFactory
				.Setup(f => f.CreateLockScreen(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IEnumerable<LockScreenOption>>(), It.IsAny<LockScreenSettings>()))
				.Throws(new InvalidOperationException("The lock screen cannot be created."));

			sut.Assume(ClientTask.StartMonitoring);

			Assert.IsTrue(released.WaitOne(TIMEOUT_MS));

			runtime.Verify(r => r.RequestShutdown(), Times.Once);
			logger.Verify(l => l.Error(It.Is<string>(m => m.Contains("lock screen")), It.IsAny<Exception>()), Times.Once);
		}

		[TestMethod]
		public void MustRetryResponseIfShutdownCouldNotBeInitiated()
		{
			var requests = 0;

			runtime.Setup(r => r.RequestShutdown()).Returns(new CommunicationResult(false)).Callback(() => Interlocked.Increment(ref requests));
			scanner.Setup(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>())).Returns(Violation());

			sut.Assume(ClientTask.StartMonitoring);

			Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref requests) >= 2, TIMEOUT_MS), "The response was not retried.");
			coordinator.Verify(c => c.ReleaseSessionLock(), Times.AtLeast(2));
		}

		[TestMethod]
		public void MustNotShowLockScreenIfSessionIsAlreadyLocked()
		{
			var scans = 0;

			coordinator.Setup(c => c.RequestSessionLock()).Returns(false);
			scanner.Setup(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>())).Returns(Violation()).Callback(() => Interlocked.Increment(ref scans));

			sut.Assume(ClientTask.StartMonitoring);

			Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref scans) >= 3, TIMEOUT_MS));

			lockScreen.Verify(l => l.Show(), Times.Never);
			runtime.Verify(r => r.RequestShutdown(), Times.Never);
		}

		[TestMethod]
		public void MustDiscardResultAndNotRearmTimerIfMonitoringIsStoppedDuringScan()
		{
			var scans = 0;
			var started = new ManualResetEvent(false);
			var proceed = new ManualResetEvent(false);

			scanner.Setup(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>())).Returns(() =>
			{
				Interlocked.Increment(ref scans);
				started.Set();
				proceed.WaitOne(TIMEOUT_MS);

				return Violation(IntegrityFindingType.ForeignWindow, new IntPtr(0x1234));
			});

			sut.Assume(ClientTask.StartMonitoring);

			Assert.IsTrue(started.WaitOne(TIMEOUT_MS));

			sut.Assume(ClientTask.PrepareShutdown_Wave2);
			proceed.Set();
			Thread.Sleep(20 * INTERVAL_MS);

			Assert.AreEqual(1, Volatile.Read(ref scans), "The timer has been restarted after monitoring was stopped.");
			coordinator.Verify(c => c.RequestSessionLock(), Times.Never);
			runtime.Verify(r => r.RequestShutdown(), Times.Never);
		}

		[TestMethod]
		public void MustContinueMonitoringAfterScanFailure()
		{
			var scans = 0;

			scanner.Setup(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>())).Callback(() =>
			{
				if (Interlocked.Increment(ref scans) == 1)
				{
					throw new InvalidOperationException("The scan failed.");
				}
			}).Returns(new ScanResult(new IntegrityFinding[0]));

			sut.Assume(ClientTask.StartMonitoring);

			Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref scans) >= 3, TIMEOUT_MS), "Monitoring did not continue after a failed scan.");
			logger.Verify(l => l.Error(It.Is<string>(m => m.Contains("Failed to verify process integrity")), It.IsAny<Exception>()), Times.Once);
			coordinator.Verify(c => c.RequestSessionLock(), Times.Never);
		}

		[TestMethod]
		public void MustTryToHideForeignWindows()
		{
			var released = new ManualResetEvent(false);

			coordinator.Setup(c => c.ReleaseSessionLock()).Callback(() => released.Set());
			scanner.Setup(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>())).Returns(Violation(IntegrityFindingType.ForeignWindow, new IntPtr(0x7FFF0)));

			sut.Assume(ClientTask.StartMonitoring);

			Assert.IsTrue(released.WaitOne(TIMEOUT_MS));
			logger.Verify(l => l.Error(It.Is<string>(m => m.Contains("ForeignWindow"))), Times.AtLeastOnce);
		}

		[TestMethod]
		public void MustPassSettingsToScanner()
		{
			var options = default(ScanOptions);
			var sync = new ManualResetEvent(false);

			settings.Security.BlockUntrustedModulePublishers = true;
			settings.Security.TrustedModulePublishers.Add("Contoso Ltd.");
			scanner.Setup(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>())).Returns(new ScanResult(new IntegrityFinding[0])).Callback<int, ScanOptions>((_, o) =>
			{
				options = o;
				sync.Set();
			});

			sut.Assume(ClientTask.StartMonitoring);

			Assert.IsTrue(sync.WaitOne(TIMEOUT_MS));
			Assert.IsTrue(options.BlockUntrustedPublishers);
			Assert.IsTrue(options.TrustedPublishers.Contains("Contoso Ltd."));
			Assert.IsFalse(options.IsManagedWindow(IntPtr.Zero), "A window which is unknown to the user interface framework must not be considered managed.");
		}

		[TestMethod]
		public void MustNotVerifyProcessIntegrityIfDisabled()
		{
			settings.Security.VerifyProcessIntegrity = false;

			sut.Assume(ClientTask.StartMonitoring);
			Thread.Sleep(20 * INTERVAL_MS);

			scanner.Verify(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>()), Times.Never);
			logger.Verify(l => l.Warn(It.Is<string>(m => m.Contains("disabled"))), Times.Once);
		}

		[TestMethod]
		public void MustIgnoreUnrelatedTasks()
		{
			var tasks = Enum.GetValues(typeof(ClientTask)).Cast<ClientTask>().Where(t => t != ClientTask.PrepareShutdown_Wave2 && t != ClientTask.ScheduleIntegrityVerification && t != ClientTask.StartMonitoring && t != ClientTask.UpdateSessionIntegrity && t != ClientTask.VerifySessionIntegrity);

			foreach (var task in tasks)
			{
				sut.Assume(task);
			}

			scanner.Verify(s => s.Scan(It.IsAny<int>(), It.IsAny<ScanOptions>()), Times.Never);
			coordinator.Verify(c => c.RequestSessionLock(), Times.Never);
		}
	}
}
