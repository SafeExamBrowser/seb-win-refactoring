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
using System.Threading.Tasks;
using SafeExamBrowser.Lockdown.Contracts;
using SafeExamBrowser.Logging.Contracts;

namespace SafeExamBrowser.Lockdown
{
	public class FeatureConfigurationMonitor : IFeatureConfigurationMonitor
	{
		private readonly object @lock = new object();

		private IDictionary<IFeatureConfiguration, FeatureConfigurationStatus> configurations;
		private ILogger logger;
		private readonly int timeout_ms;
		private object activeRun;

		public FeatureConfigurationMonitor(ILogger logger, int timeout_ms)
		{
			if (timeout_ms < 0)
			{
				throw new ArgumentException("Must be 0 or greater!", nameof(timeout_ms));
			}

			this.configurations = new Dictionary<IFeatureConfiguration, FeatureConfigurationStatus>();
			this.logger = logger;
			this.timeout_ms = timeout_ms;
		}

		public void Observe(IFeatureConfiguration configuration, FeatureConfigurationStatus status)
		{
			lock (@lock)
			{
				configurations.Add(configuration, status);
			}
		}

		public void Reset()
		{
			lock (@lock)
			{
				configurations.Clear();

				if (activeRun != null)
				{
					activeRun = null;
					logger.Info("Stopped monitoring.");
				}
				else
				{
					logger.Info("Monitoring is not running.");
				}
			}
		}

		public void Start()
		{
			lock (@lock)
			{
				if (activeRun == null)
				{
					var run = new object();

					activeRun = run;
					Task.Run(() => Monitor(run));
					logger.Info("Started monitoring.");
				}
				else
				{
					logger.Info("Monitoring is already running.");
				}
			}
		}

		private void Monitor(object run)
		{
			KeyValuePair<IFeatureConfiguration, FeatureConfigurationStatus>[] snapshot;

			lock (@lock)
			{
				if (activeRun != run)
				{
					return;
				}

				if (configurations.Count == 0)
				{
					activeRun = null;
					logger.Info("Nothing to be monitored, stopped monitoring.");

					return;
				}

				snapshot = configurations.ToArray();
			}

			logger.Debug($"Checking {snapshot.Length} configurations...");

			foreach (var item in snapshot)
			{
				// Reset must wait for the current check before the service restores the configuration.
				lock (@lock)
				{
					if (activeRun == run)
					{
						Enforce(item.Key, item.Value, run);
					}

					if (activeRun != run)
					{
						logger.Info("Monitoring was aborted.");

						return;
					}
				}
			}

			Task.Delay(timeout_ms).ContinueWith((_) => Monitor(run));
		}

		private void Enforce(IFeatureConfiguration configuration, FeatureConfigurationStatus status, object run)
		{
			var currentStatus = configuration.GetStatus();

			if (activeRun == run && currentStatus != status)
			{
				logger.Warn($"{configuration} is {currentStatus.ToString().ToLower()} instead of {status.ToString().ToLower()}!");

				if (status == FeatureConfigurationStatus.Disabled)
				{
					configuration.DisableFeature();
				}
				else if (status == FeatureConfigurationStatus.Enabled)
				{
					configuration.EnableFeature();
				}
			}
		}
	}
}
