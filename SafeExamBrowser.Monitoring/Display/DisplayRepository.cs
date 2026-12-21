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
using System.Windows.Forms;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.SystemComponents.Contracts.Registry;
using SafeExamBrowser.WindowsApi.Contracts;

namespace SafeExamBrowser.Monitoring.Display
{
	internal class DisplayRepository
	{
		private readonly ILogger logger;
		private readonly INativeMethods nativeMethods;
		private readonly IRegistry registry;

		internal DisplayRepository(ILogger logger, INativeMethods nativeMethods, IRegistry registry)
		{
			this.logger = logger;
			this.nativeMethods = nativeMethods;
			this.registry = registry;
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

		/// <summary>
		/// Attempts to load all display paths which are currently active, i.e. all displays which are part of the desktop.
		/// </summary>
		internal bool TryLoadPaths(out IList<DisplayPath> paths)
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
	}
}
