/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 * 
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Linq;
using System.Timers;
using SafeExamBrowser.Integrity.Contracts;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Monitoring.Contracts;
using SafeExamBrowser.Monitoring.Contracts.Integrity;

namespace SafeExamBrowser.Runtime.Responsibilities
{
	internal class IntegrityResponsibility : RuntimeResponsibility
	{
		private readonly IIntegrityModule integrityModule;
		private readonly IProcessIntegrityScanner processIntegrityScanner;
		private readonly Action shutdown;
		private readonly ISuspensionMonitor suspensionMonitor;
		private readonly Timer timer;

		private volatile bool isMonitoring;
		private bool processIntegrityViolationHandled;

		public IntegrityResponsibility(
			IIntegrityModule integrityModule,
			int interval_ms,
			ILogger logger,
			IProcessIntegrityScanner processIntegrityScanner,
			RuntimeContext runtimeContext,
			Action shutdown,
			ISuspensionMonitor suspensionMonitor) : base(logger, runtimeContext)
		{
			this.integrityModule = integrityModule;
			this.processIntegrityScanner = processIntegrityScanner;
			this.shutdown = shutdown;
			this.suspensionMonitor = suspensionMonitor;
			this.timer = new Timer(interval_ms);
		}

		public override void Assume(RuntimeTask task)
		{
			switch (task)
			{
				case RuntimeTask.StartIntegrityMonitoring:
					StartIntegrityMonitoring();
					break;
				case RuntimeTask.StopIntegrityMonitoring:
					StopIntegrityMonitoring();
					break;
			}
		}

		private void StartIntegrityMonitoring()
		{
			suspensionMonitor.SuspensionDetected += SuspensionMonitor_SuspensionDetected;
			suspensionMonitor.Start();

			isMonitoring = true;
			timer.AutoReset = false;
			timer.Elapsed += Timer_Elapsed;
			timer.Start();

			Logger.Info("Started monitoring integrity.");
		}

		private void StopIntegrityMonitoring()
		{
			suspensionMonitor.Stop();
			suspensionMonitor.SuspensionDetected -= SuspensionMonitor_SuspensionDetected;

			isMonitoring = false;
			timer.Stop();
			timer.Elapsed -= Timer_Elapsed;

			Logger.Info("Stopped monitoring integrity.");
		}

		private void SuspensionMonitor_SuspensionDetected()
		{
			Logger.Info("Initiating shutdown due to application suspension...");
			shutdown.Invoke();
		}

		private void Timer_Elapsed(object sender, ElapsedEventArgs e)
		{
			VerifyRuntimeIntegrity();
			VerifyClientProcessIntegrity();
			timer.Start();
		}

		/// <summary>
		/// Verifies the integrity of the client process from the outside, i.e. independently of any code running within the client process,
		/// which could have been manipulated by injected code.
		/// </summary>
		private void VerifyClientProcessIntegrity()
		{
			var client = Context.ClientProcess;
			var settings = Session?.Settings.Security;
			var enabled = settings?.VerifyProcessIntegrity == true;

			if (!enabled || client == default || client.HasTerminated || processIntegrityViolationHandled)
			{
				return;
			}

			try
			{
				var options = new ScanOptions
				{
					BlockUntrustedPublishers = settings.BlockUntrustedModulePublishers,
					TrustedPublishers = settings.TrustedModulePublishers
				};
				var result = processIntegrityScanner.Scan(client.Id, options);

				// The result is discarded if monitoring has been stopped or the client has changed during the scan (e.g. due to a reconfiguration).
				if (!isMonitoring || client != Context.ClientProcess || client.HasTerminated)
				{
					return;
				}

				if (result.Findings.Any())
				{
					foreach (var finding in result.Findings)
					{
						Logger.Error($"Client process integrity violation: {finding}");
					}

					processIntegrityViolationHandled = true;
					Logger.Warn("Integrity of client process is compromised! Initiating shutdown...");
					shutdown.Invoke();
				}
				else if (result.IsComplete)
				{
					Logger.Debug("Client process integrity successfully verified.");
				}
				else
				{
					Logger.Warn($"Client process integrity could not be verified completely: {string.Join("; ", result.Omissions)}.");
				}
			}
			catch (Exception ex)
			{
				if (!client.HasTerminated)
				{
					Logger.Error("Failed to verify client process integrity!", ex);
				}
			}
		}

		private void VerifyRuntimeIntegrity()
		{
			Logger.Debug("Attempting to verify runtime integrity...");

			if (integrityModule.TryVerifyRuntimeIntegrity(out var violations))
			{
				HandleRuntimeIntegrityStatus(violations);
			}
			else
			{
				Logger.Warn("Failed to verify runtime integrity!");
			}
		}

		private void HandleRuntimeIntegrityStatus(RuntimeIntegrityViolation violations)
		{
			if (violations == RuntimeIntegrityViolation.None)
			{
				Logger.Debug("Runtime integrity successfully verified.");
			}
			else
			{
				Logger.Warn($"Runtime integrity is compromised ({violations:G})!");
			}
		}
	}
}
