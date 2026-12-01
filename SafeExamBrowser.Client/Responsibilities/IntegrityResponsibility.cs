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
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using System.Windows.Interop;
using SafeExamBrowser.Client.Contracts;
using SafeExamBrowser.I18n.Contracts;
using SafeExamBrowser.Integrity.Contracts;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Monitoring.Contracts;
using SafeExamBrowser.Monitoring.Contracts.Integrity;
using SafeExamBrowser.UserInterface.Contracts.Windows.Data;
using Timer = System.Timers.Timer;

namespace SafeExamBrowser.Client.Responsibilities
{
	internal class IntegrityResponsibility : ClientResponsibility
	{
		private const int SW_HIDE = 0;

		private readonly ICoordinator coordinator;
		private readonly IProcessIntegrityScanner processIntegrityScanner;
		private readonly Timer processIntegrityTimer;
		private readonly ISuspensionMonitor suspensionMonitor;
		private readonly IText text;
		private readonly Timer timer;

		private readonly object processIntegrityLock = new object();

		private bool isMonitoringProcessIntegrity;
		private int processIntegrityViolationHandled;

		private IIntegrityModule IntegrityModule => Context.IntegrityModule;

		public IntegrityResponsibility(
			ClientContext context,
			ICoordinator coordinator,
			int interval_ms,
			ILogger logger,
			IProcessIntegrityScanner processIntegrityScanner,
			int processIntegrityInterval_ms,
			ISuspensionMonitor suspensionMonitor,
			IText text) : base(context, logger)
		{
			this.coordinator = coordinator;
			this.processIntegrityScanner = processIntegrityScanner;
			this.processIntegrityTimer = new Timer(processIntegrityInterval_ms);
			this.suspensionMonitor = suspensionMonitor;
			this.text = text;
			this.timer = new Timer(interval_ms);
		}

		public override void Assume(ClientTask task)
		{
			switch (task)
			{
				case ClientTask.PrepareShutdown_Wave2:
					StopIntegrityMonitoring();
					break;
				case ClientTask.ScheduleIntegrityVerification:
					ScheduleIntegrityVerification();
					break;
				case ClientTask.StartMonitoring:
					StartIntegrityMonitoring();
					break;
				case ClientTask.UpdateSessionIntegrity:
					UpdateSessionIntegrity();
					break;
				case ClientTask.VerifySessionIntegrity:
					VerifySessionIntegrity();
					break;
			}
		}

		private void ScheduleIntegrityVerification()
		{
			var random = new Random().NextDouble() * 5;
			var delay = TimeSpan.FromMinutes(10) + TimeSpan.FromMinutes(random);

			Task.Delay(delay).ContinueWith(_ => VerifyApplicationIntegrity());
		}

		private void StartIntegrityMonitoring()
		{
			suspensionMonitor.SuspensionDetected += SuspensionMonitor_SuspensionDetected;
			suspensionMonitor.Start();

			timer.AutoReset = false;
			timer.Elapsed += Timer_Elapsed;
			timer.Start();

			if (Settings.Security.VerifyProcessIntegrity)
			{
				lock (processIntegrityLock)
				{
					isMonitoringProcessIntegrity = true;
					processIntegrityTimer.AutoReset = false;
					processIntegrityTimer.Elapsed += ProcessIntegrityTimer_Elapsed;
					processIntegrityTimer.Start();
				}

				Logger.Info("Started monitoring process integrity.");
			}
			else
			{
				Logger.Warn("Process integrity verification is disabled!");
			}

			Logger.Info("Started monitoring integrity.");
		}

		private void StopIntegrityMonitoring()
		{
			suspensionMonitor.Stop();
			suspensionMonitor.SuspensionDetected -= SuspensionMonitor_SuspensionDetected;

			timer.Stop();
			timer.Elapsed -= Timer_Elapsed;

			// Removing the handler does not cancel a callback which is already running. Thus the callback must not apply its result or rearm the
			// timer once monitoring has been stopped, which is synchronized here.
			lock (processIntegrityLock)
			{
				isMonitoringProcessIntegrity = false;
				processIntegrityTimer.Stop();
				processIntegrityTimer.Elapsed -= ProcessIntegrityTimer_Elapsed;
			}

			Logger.Info("Stopped monitoring integrity.");
		}

		private void ProcessIntegrityTimer_Elapsed(object sender, ElapsedEventArgs e)
		{
			var result = ScanProcessIntegrity();

			lock (processIntegrityLock)
			{
				// The result of a scan which has been started before monitoring was stopped is discarded.
				if (!isMonitoringProcessIntegrity)
				{
					return;
				}

				if (result != default)
				{
					EvaluateProcessIntegrity(result);
				}

				processIntegrityTimer.Start();
			}
		}

		private ScanResult ScanProcessIntegrity()
		{
			try
			{
				var options = new ScanOptions
				{
					BlockUntrustedPublishers = Settings.Security.BlockUntrustedModulePublishers,
					IsManagedWindow = IsManagedWindow,
					TrustedPublishers = Settings.Security.TrustedModulePublishers
				};

				return processIntegrityScanner.Scan(Process.GetCurrentProcess().Id, options);
			}
			catch (Exception e)
			{
				Logger.Error("Failed to verify process integrity!", e);

				return default;
			}
		}

		private void EvaluateProcessIntegrity(ScanResult result)
		{
			// Findings are acted on even if the scan is incomplete, whereas an incomplete scan without findings is not a successful verification.
			if (result.Findings.Any())
			{
				HandleProcessIntegrityViolation(result.Findings);
			}
			else if (result.IsComplete)
			{
				Logger.Debug("Process integrity successfully verified.");
			}
			else
			{
				Logger.Warn($"Process integrity could not be verified completely: {string.Join("; ", result.Omissions)}.");
			}
		}

		private void HandleProcessIntegrityViolation(IList<IntegrityFinding> findings)
		{
			foreach (var finding in findings)
			{
				Logger.Error($"Process integrity violation: {finding}");

				// Foreign windows are hidden immediately, as their content must not be accessible to the user any longer. The request is posted
				// asynchronously, so that an unresponsive window thread cannot block the verification.
				if (finding.Type == IntegrityFindingType.ForeignWindow && ShowWindowAsync(finding.Window, SW_HIDE))
				{
					Logger.Info($"Requested to hide foreign window 0x{finding.Window.ToInt64():X}.");
				}
			}

			if (Interlocked.Exchange(ref processIntegrityViolationHandled, 1) == 1)
			{
				Logger.Warn("Process integrity is compromised, but the violation is already being handled.");
			}
			else if (coordinator.RequestSessionLock())
			{
				Logger.Warn($"Process integrity is compromised ({string.Join(", ", findings.Select(f => f.Type).Distinct())})!");

				Task.Run(() =>
				{
					var shutdownRequested = false;

					try
					{
						ShowLockScreen(text.Get(TextKey.LockScreen_RuntimeIntegrityMessage), text.Get(TextKey.LockScreen_Title), Enumerable.Empty<LockScreenOption>());
					}
					catch (Exception e)
					{
						// A failing lock screen must not prevent the shutdown.
						Logger.Error("Failed to show lock screen for process integrity violation!", e);
					}

					try
					{
						Logger.Info("Attempting to shutdown due to process integrity violation...");
						shutdownRequested = TryRequestShutdown();
					}
					catch (Exception e)
					{
						Logger.Error("Failed to request shutdown due to process integrity violation!", e);
					}
					finally
					{
						coordinator.ReleaseSessionLock();

						if (!shutdownRequested)
						{
							// The response is not complete, thus a later scan must be able to retry it.
							Logger.Warn("Shutdown due to process integrity violation could not be initiated, the response will be retried.");
							Interlocked.Exchange(ref processIntegrityViolationHandled, 0);
						}
					}
				});
			}
			else
			{
				Logger.Warn("Process integrity is compromised but lock screen is already active!");
				Interlocked.Exchange(ref processIntegrityViolationHandled, 0);
			}
		}

		/// <summary>
		/// Determines whether the given window is a presentation source of the user interface framework of SEB. The list of presentation
		/// sources is application-wide and can safely be enumerated from any thread.
		/// </summary>
		private bool IsManagedWindow(IntPtr handle)
		{
			return HwndSource.FromHwnd(handle) != default;
		}

		[DllImport("user32.dll")]
		private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

		private void SuspensionMonitor_SuspensionDetected()
		{
			if (coordinator.RequestSessionLock())
			{
				Logger.Warn("Application has been suspended!");

				ShowLockScreen(text.Get(TextKey.LockScreen_ApplicationSuspensionMessage), text.Get(TextKey.LockScreen_Title), Enumerable.Empty<LockScreenOption>());

				Logger.Info("Attempting to shutdown due to application suspension...");
				TryRequestShutdown();

				coordinator.ReleaseSessionLock();
			}
			else
			{
				Logger.Warn($"Application has been suspended but lock screen is already active!");
				Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ => SuspensionMonitor_SuspensionDetected());
			}
		}

		private void Timer_Elapsed(object sender, ElapsedEventArgs e)
		{
			VerifyRuntimeIntegrity();
			timer.Start();
		}

		private void UpdateSessionIntegrity()
		{
			var hasQuitPassword = !string.IsNullOrEmpty(Settings?.Security.QuitPasswordHash);

			if (hasQuitPassword)
			{
				IntegrityModule?.ClearSession(Settings.Browser.ConfigurationKey);
			}
		}

		private void VerifyApplicationIntegrity()
		{
			Logger.Info($"Attempting to verify application integrity...");

			if (IntegrityModule.TryVerifyApplicationIntegrity(out var isValid))
			{
				HandleApplicationIntegrityStatus(isValid);
			}
			else
			{
				Logger.Warn("Failed to verify application integrity!");
			}
		}

		private void VerifyRuntimeIntegrity()
		{
			Logger.Debug("Attempting to verify runtime integrity...");

			if (IntegrityModule.TryVerifyRuntimeIntegrity(out var violations))
			{
				HandleRuntimeIntegrityStatus(violations);
			}
			else
			{
				Logger.Warn("Failed to verify runtime integrity!");
			}
		}

		private void VerifySessionIntegrity()
		{
			var hasQuitPassword = !string.IsNullOrEmpty(Settings.Security.QuitPasswordHash);

			if (hasQuitPassword && Settings.Security.VerifySessionIntegrity)
			{
				Logger.Info($"Attempting to verify session integrity...");

				if (IntegrityModule.TryVerifySessionIntegrity(Settings.Browser.ConfigurationKey, out var isValid))
				{
					HandleSessionIntegrityStatus(isValid);
				}
				else
				{
					Logger.Warn("Failed to verify session integrity!");
				}
			}
		}

		private void HandleApplicationIntegrityStatus(bool isValid)
		{
			if (isValid)
			{
				Logger.Info("Application integrity successfully verified.");
			}
			else if (coordinator.RequestSessionLock())
			{
				Logger.Warn("Application integrity is compromised!");

				ShowLockScreen(text.Get(TextKey.LockScreen_ApplicationIntegrityMessage), text.Get(TextKey.LockScreen_Title), Enumerable.Empty<LockScreenOption>());
				coordinator.ReleaseSessionLock();
			}
			else
			{
				Logger.Warn("Application integrity is compromised but lock screen is already active!");
				Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ => VerifyApplicationIntegrity());
			}
		}

		private void HandleRuntimeIntegrityStatus(RuntimeIntegrityViolation violations)
		{
			if (violations == RuntimeIntegrityViolation.None)
			{
				Logger.Debug("Runtime integrity successfully verified.");
			}
			else if (violations.HasFlag(RuntimeIntegrityViolation.Behavior) && coordinator.RequestSessionLock())
			{
				Logger.Warn($"Runtime integrity is compromised ({violations:G})!");

				Task.Run(() =>
				{
					ShowLockScreen(text.Get(TextKey.LockScreen_RuntimeIntegrityMessage), text.Get(TextKey.LockScreen_Title), Enumerable.Empty<LockScreenOption>());

					Logger.Info("Attempting to shutdown due to runtime integrity violation...");
					TryRequestShutdown();

					coordinator.ReleaseSessionLock();
				});
			}
			else if (coordinator.IsSessionLocked())
			{
				Logger.Warn($"Runtime integrity is compromised ({violations:G}) but lock screen is already active!");
			}
			else
			{
				Logger.Warn($"Runtime integrity is compromised ({violations:G})!");
			}
		}

		private void HandleSessionIntegrityStatus(bool isValid)
		{
			if (isValid)
			{
				Logger.Info("Session integrity successfully verified.");
				IntegrityModule.CacheSession(Settings.Browser.ConfigurationKey);
			}
			else if (coordinator.RequestSessionLock())
			{
				Logger.Warn("Session integrity is compromised!");

				Task.Delay(1000).ContinueWith(_ =>
				{
					ShowLockScreen(text.Get(TextKey.LockScreen_SessionIntegrityMessage), text.Get(TextKey.LockScreen_Title), Enumerable.Empty<LockScreenOption>());
					coordinator.ReleaseSessionLock();
				});
			}
			else
			{
				Logger.Warn("Session integrity is compromised but lock screen is already active!");
				Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ => VerifySessionIntegrity());
			}
		}
	}
}
