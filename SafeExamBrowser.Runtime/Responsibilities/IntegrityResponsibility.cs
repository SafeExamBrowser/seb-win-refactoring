/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 * 
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Timers;
using SafeExamBrowser.Integrity.Contracts;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Monitoring.Contracts;

namespace SafeExamBrowser.Runtime.Responsibilities
{
	internal class IntegrityResponsibility : RuntimeResponsibility
	{
		private readonly IIntegrityModule integrityModule;
		private readonly Action shutdown;
		private readonly ISuspensionMonitor suspensionMonitor;
		private readonly Timer timer;

		public IntegrityResponsibility(
			IIntegrityModule integrityModule,
			int interval_ms,
			ILogger logger,
			RuntimeContext runtimeContext,
			Action shutdown,
			ISuspensionMonitor suspensionMonitor) : base(logger, runtimeContext)
		{
			this.integrityModule = integrityModule;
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

			timer.AutoReset = false;
			timer.Elapsed += Timer_Elapsed;
			timer.Start();

			Logger.Info("Started monitoring integrity.");
		}

		private void StopIntegrityMonitoring()
		{
			suspensionMonitor.Stop();
			suspensionMonitor.SuspensionDetected -= SuspensionMonitor_SuspensionDetected;

			timer.Stop();
			timer.Elapsed -= Timer_Elapsed;

			Logger.Info("Stopped monitoring integrity.");
		}

		private void SuspensionMonitor_SuspensionDetected()
		{
			Logger.Info("Initiating shutdown due to application suspension...");
			shutdown.Invoke();
		}

		private void Timer_Elapsed(object sender, ElapsedEventArgs args)
		{
			try
			{
				VerifyRuntimeIntegrity();
			}
			catch (Exception e)
			{
				Logger.Error("Failed to monitor integrity!", e);
			}
			finally
			{
				timer.Start();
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
