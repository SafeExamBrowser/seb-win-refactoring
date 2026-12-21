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
using System.Management;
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
		private readonly IRegistry registry;
		private readonly ISystemInfo systemInfo;
		private string wallpaper;

		public event DisplayChangedEventHandler DisplayChanged;

		public DisplayMonitor(ILogger logger, INativeMethods nativeMethods, IRegistry registry, ISystemInfo systemInfo)
		{
			this.logger = logger;
			this.nativeMethods = nativeMethods;
			this.registry = registry;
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

		/// <summary>
		/// Determines whether the current user session is a remote session, in which case the displays are provided by the remote connection.
		/// </summary>
		internal virtual bool IsRemoteSession()
		{
			return SystemInformation.TerminalServerSession;
		}

		/// <summary>
		/// Attempts to load all displays which are known to the operating system as monitor devices.
		/// </summary>
		internal virtual bool TryLoadDisplays(out IList<Display> displays)
		{
			var success = true;

			displays = new List<Display>();

			try
			{
				using (var searcher = new ManagementObjectSearcher(@"Root\WMI", "SELECT * FROM WmiMonitorBasicDisplayParams"))
				using (var results = searcher.Get())
				{
					var displayParameters = results.Cast<ManagementObject>();

					foreach (var display in displayParameters)
					{
						displays.Add(new Display
						{
							Identifier = Convert.ToString(display["InstanceName"]),
							IsActive = Convert.ToBoolean(display["Active"])
						});
					}
				}

				using (var searcher = new ManagementObjectSearcher(@"Root\WMI", "SELECT * FROM WmiMonitorConnectionParams"))
				using (var results = searcher.Get())
				{
					var connectionParameters = results.Cast<ManagementObject>();

					foreach (var connection in connectionParameters)
					{
						var identifier = Convert.ToString(connection["InstanceName"]);
						var isActive = Convert.ToBoolean(connection["Active"]);
						var technologyValue = Convert.ToInt64(connection["VideoOutputTechnology"]);
						var technology = (VideoOutputTechnology) technologyValue;
						var display = displays.FirstOrDefault(d => d.Identifier?.Equals(identifier, StringComparison.OrdinalIgnoreCase) == true);

						if (!Enum.IsDefined(typeof(VideoOutputTechnology), technology))
						{
							logger.Warn($"Detected undefined video output technology '{technologyValue}' for display '{identifier}'!");
						}

						if (display != default(Display))
						{
							display.IsActive &= isActive;
							display.Technology = technology;
						}
					}
				}
			}
			catch (Exception e)
			{
				success = false;
				logger.Error("Failed to query displays!", e);
			}

			foreach (var display in displays)
			{
				logger.Info($"Detected {(display.IsActive ? "active" : "inactive")}, {(display.IsInternal ? "internal" : "external")} display '{display.Identifier}' connected via '{display.Technology}'.");
			}

			return success;
		}

		private void SystemEvents_DisplaySettingsChanged(object sender, EventArgs e)
		{
			logger.Info("Display change detected!");
			Task.Run(() => DisplayChanged?.Invoke());
		}

		private bool ValidateDisplays(DisplaySettings settings, ValidationResult result)
		{
			var allowed = false;

			if (TryLoadDisplays(out var displays))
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

			if (IsRemoteSession())
			{
				allowed = true;
				logger.Info("Detected remote session, the active display paths are thus not validated.");
			}
			else
			{
				var loaded = TryLoadPaths(out var paths);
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
					logger.Warn("Detected USB display(s) but only internal displays are allowed!");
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

		private bool TryLoadPaths(out IList<DisplayPath> paths)
		{
			var success = true;

			paths = new List<DisplayPath>();

			try
			{
				foreach (var path in nativeMethods.GetActiveDisplayPaths())
				{
					var hasAdapter = TryGetAdapter(path.AdapterPath, out var adapter, out var isIndirect);

					paths.Add(new DisplayPath
					{
						Adapter = adapter ?? path.AdapterPath,
						IsIndirect = isIndirect,
						Technology = ToTechnology(path.OutputTechnology)
					});

					success &= hasAdapter;
				}
			}
			catch (Exception e)
			{
				success = false;
				logger.Error("Failed to query active display paths!", e);
			}

			foreach (var path in paths)
			{
				logger.Info($"Detected active, {GetTypeOf(path)} display path connected via '{path.Technology}' on {(path.IsIndirect ? "indirect " : "")}adapter '{path.Adapter}'.");
			}

			return success;
		}

		private bool TryGetAdapter(string path, out string adapter, out bool isIndirect)
		{
			// A device interface path has the form "\\?\<enumerator>#<device>#<instance>#{<interface class>}", whereas the device instance identifier
			// (and thus the name of the registry key of the device) has the form "<enumerator>\<device>\<instance>".
			const string INDIRECT_DISPLAY_FILTER = "IndirectKmd";
			const string PREFIX = @"\\?\";
			const char SEPARATOR = '#';

			var parts = path?.StartsWith(PREFIX, StringComparison.Ordinal) == true ? path.Substring(PREFIX.Length).Split(SEPARATOR) : new string[0];
			var success = parts.Length >= 4 && parts.All(p => p.Length > 0) && parts.Last().StartsWith("{", StringComparison.Ordinal);

			adapter = default;
			isIndirect = false;

			if (success)
			{
				adapter = $@"{parts[0]}\{parts[1]}\{string.Join(SEPARATOR.ToString(), parts.Skip(2).Take(parts.Length - 3))}";

				var key = $@"{RegistryValue.MachineHive.Devices_Key}\{adapter}";
				var name = RegistryValue.MachineHive.Devices_UpperFilters_Name;

				success = registry.TryGetNames(key, out var names);

				if (success && names.Contains(name, StringComparer.OrdinalIgnoreCase))
				{
					success = registry.TryRead(key, name, out var value);
					isIndirect = success && ((value as IEnumerable<string>) ?? new[] { value as string }).Contains(INDIRECT_DISPLAY_FILTER, StringComparer.OrdinalIgnoreCase);
				}
			}

			if (!success)
			{
				logger.Error($"Failed to determine display adapter for device interface path '{path}'!");
			}

			return success;
		}

		private string GetTypeOf(DisplayPath path)
		{
			var type = path.IsInternal ? "internal" : "external";

			if (path.IsUsb)
			{
				type = "USB";
			}
			else if (path.IsVirtual)
			{
				type = "virtual";
			}
			else if (path.IsWireless)
			{
				type = "wireless";
			}

			return type;
		}

		private VideoOutputTechnology ToTechnology(uint value)
		{
			// The native enumeration is a signed integer, with the exception of the value for internal displays which exceeds its positive range.
			var technology = (VideoOutputTechnology) (value == (uint) VideoOutputTechnology.Internal ? (long) value : unchecked((int) value));

			if (!Enum.IsDefined(typeof(VideoOutputTechnology), technology))
			{
				logger.Warn($"Detected undefined video output technology '{value}' for an active display path!");
			}

			return technology;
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
