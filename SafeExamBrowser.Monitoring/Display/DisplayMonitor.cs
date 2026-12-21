/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 * 
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Monitoring.Contracts.Display;
using SafeExamBrowser.Monitoring.Contracts.Display.Events;
using SafeExamBrowser.Settings.Monitoring;
using SafeExamBrowser.SystemComponents.Contracts;
using SafeExamBrowser.SystemComponents.Contracts.Registry;
using SafeExamBrowser.WindowsApi.Contracts;
using OperatingSystem = SafeExamBrowser.SystemComponents.Contracts.OperatingSystem;

namespace SafeExamBrowser.Monitoring.Display
{
	public class DisplayMonitor : IDisplayMonitor
	{
		private IBounds originalWorkingArea;
		private readonly ILogger logger;
		private readonly INativeMethods nativeMethods;
		private readonly DisplayRepository repository;
		private readonly ISystemInfo systemInfo;
		private string wallpaper;

		public event DisplayChangedEventHandler DisplayChanged;

		public DisplayMonitor(ILogger logger, INativeMethods nativeMethods, IRegistry registry, ISystemInfo systemInfo)
			: this(logger, nativeMethods, new DisplayRepository(logger, nativeMethods, registry), systemInfo)
		{
		}

		internal DisplayMonitor(ILogger logger, INativeMethods nativeMethods, DisplayRepository repository, ISystemInfo systemInfo)
		{
			this.logger = logger;
			this.nativeMethods = nativeMethods;
			this.repository = repository;
			this.systemInfo = systemInfo;
		}

		public void InitializePrimaryDisplay(int taskbarHeight)
		{
			InitializeWorkingArea(taskbarHeight);
			InitializeWallpaper();
		}

		public void ResetPrimaryDisplay()
		{
			ResetWorkingArea();
			ResetWallpaper();
		}

		public void StartMonitoringDisplayChanges()
		{
			SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;
			logger.Info("Started monitoring display changes.");
		}

		public void StopMonitoringDisplayChanges()
		{
			SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
			logger.Info("Stopped monitoring display changes.");
		}

		public ValidationResult ValidateConfiguration(DisplaySettings settings)
		{
			var result = new ValidationResult();
			var displaysAllowed = ValidateDisplays(settings, result);
			var pathsAllowed = ValidatePaths(settings, result);

			result.IsAllowed = displaysAllowed && pathsAllowed;

			if (result.IsAllowed)
			{
				logger.Info("Display configuration is valid.");
			}
			else
			{
				logger.Warn("Display configuration is not valid!");
			}

			return result;
		}

		private void SystemEvents_DisplaySettingsChanged(object sender, EventArgs e)
		{
			logger.Info("Display change detected!");
			Task.Run(() => DisplayChanged?.Invoke());
		}

		private bool ValidateDisplays(DisplaySettings settings, ValidationResult result)
		{
			var allowed = false;

			if (repository.TryLoadDisplays(out var displays))
			{
				var active = displays.Where(d => d.IsActive);
				var count = active.Count();
				var hasAllowedCount = count <= settings.AllowedDisplays;
				var hasAllowedTypes = !settings.InternalDisplayOnly || active.All(d => d.IsInternal);

				allowed = hasAllowedCount && hasAllowedTypes;
				result.ExternalDisplays = active.Count(d => !d.IsInternal);
				result.InternalDisplays = active.Count(d => d.IsInternal);

				if (hasAllowedCount)
				{
					logger.Info($"Detected {count} active displays and {settings.AllowedDisplays} are allowed.");
				}
				else
				{
					logger.Warn($"Detected {count} active displays but only {settings.AllowedDisplays} are allowed!");
				}

				if (!hasAllowedTypes)
				{
					logger.Warn("Detected external display(s) but only internal displays are allowed!");
				}
			}
			else
			{
				allowed = settings.IgnoreError;
				logger.Warn($"Failed to validate displays{(allowed ? ", ignoring error." : " and errors are not allowed!")}");
			}

			return allowed;
		}

		private bool ValidatePaths(DisplaySettings settings, ValidationResult result)
		{
			var allowed = false;

			if (repository.IsRemoteSession())
			{
				allowed = true;
				logger.Info("Detected remote session, the active display paths are thus not validated.");
			}
			else
			{
				var loaded = repository.TryLoadPaths(out var paths);
				var count = paths.Count;
				var hasAllowedCount = count <= settings.AllowedDisplays;
				var hasAllowedTypes = !settings.InternalDisplayOnly || !paths.Any(p => p.IsUsb);

				result.VirtualDisplays = paths.Count(p => p.IsVirtual || p.IsWireless);
				allowed = hasAllowedCount && hasAllowedTypes && result.VirtualDisplays == 0 && (loaded || settings.IgnoreError);

				if (count > result.ExternalDisplays + result.InternalDisplays)
				{
					// Not every display is necessarily known to the operating system as monitor device, the counts need to be corrected in that case.
					result.InternalDisplays = paths.Count(p => p.IsInternal);
					result.ExternalDisplays = count - result.InternalDisplays;
				}

				if (!hasAllowedCount)
				{
					logger.Warn($"Detected {count} active display paths but only {settings.AllowedDisplays} are allowed!");
				}
				else if (loaded)
				{
					logger.Info($"Detected {count} active display paths and {settings.AllowedDisplays} are allowed.");
				}

				if (!hasAllowedTypes)
				{
					logger.Warn("Detected USB display(s) connected e.g. via a docking station but only internal displays are allowed!");
				}

				if (result.VirtualDisplays > 0)
				{
					logger.Warn($"Detected {result.VirtualDisplays} virtual or wireless display(s) but these are never allowed!");
				}

				if (!loaded)
				{
					logger.Warn($"Failed to validate active display paths{(settings.IgnoreError ? ", ignoring error." : " and errors are not allowed!")}");
				}
			}

			return allowed;
		}

		private void InitializeWorkingArea(int taskbarHeight)
		{
			var identifier = GetIdentifierForPrimaryDisplay();

			if (originalWorkingArea == null)
			{
				originalWorkingArea = nativeMethods.GetWorkingArea();
				LogWorkingArea($"Saved original working area for {identifier}", originalWorkingArea);
			}

			var area = new Bounds
			{
				Left = 0,
				Top = 0,
				Right = Screen.PrimaryScreen.Bounds.Width,
				Bottom = Screen.PrimaryScreen.Bounds.Height - taskbarHeight
			};

			LogWorkingArea($"Trying to set new working area for {identifier}", area);
			nativeMethods.SetWorkingArea(area);
			LogWorkingArea($"Working area of {identifier} is now set to", nativeMethods.GetWorkingArea());
		}

		private void InitializeWallpaper()
		{
			if (systemInfo.OperatingSystem == OperatingSystem.Windows7)
			{
				var path = nativeMethods.GetWallpaperPath();

				if (!string.IsNullOrEmpty(path))
				{
					wallpaper = path;
					logger.Info($"Saved wallpaper image: {wallpaper}.");
				}

				nativeMethods.RemoveWallpaper();
				logger.Info("Removed current wallpaper.");
			}
		}

		private void ResetWorkingArea()
		{
			var identifier = GetIdentifierForPrimaryDisplay();

			if (originalWorkingArea != null)
			{
				nativeMethods.SetWorkingArea(originalWorkingArea);
				LogWorkingArea($"Restored original working area for {identifier}", originalWorkingArea);
			}
			else
			{
				logger.Warn($"Could not restore original working area for {identifier}!");
			}
		}

		private void ResetWallpaper()
		{
			if (systemInfo.OperatingSystem == OperatingSystem.Windows7 && !String.IsNullOrEmpty(wallpaper))
			{
				nativeMethods.SetWallpaper(wallpaper);
				logger.Info($"Restored wallpaper image: {wallpaper}.");
			}
		}

		private string GetIdentifierForPrimaryDisplay()
		{
			var name = Screen.PrimaryScreen.DeviceName?.Replace(@"\\.\", string.Empty);
			var resolution = $"{Screen.PrimaryScreen.Bounds.Width}x{Screen.PrimaryScreen.Bounds.Height}";
			var identifier = $"{name} ({resolution})";

			return identifier;
		}

		private void LogWorkingArea(string message, IBounds area)
		{
			logger.Info($"{message}: Left = {area.Left}, Top = {area.Top}, Right = {area.Right}, Bottom = {area.Bottom}.");
		}
	}
}
