/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace SafeExamBrowser.Monitoring.Integrity
{
	/// <summary>
	/// Provides read access to the memory and the loaded modules of a process and allows to attribute addresses to their origin.
	/// </summary>
	internal class ProcessSnapshot : IDisposable
	{
		private const int MAX_MODULE_ENUMERATION_ATTEMPTS = 5;

		private static readonly Lazy<IList<(string Device, string Drive)>> devices = new Lazy<IList<(string, string)>>(LoadDevices);

		private readonly IntPtr handle;
		private readonly ModuleTrustPolicy policy;

		internal IntPtr Handle => handle;
		internal bool IsCurrentProcess { get; }

		/// <summary>
		/// Indicates whether some modules could not be observed completely (e.g. because they were being unloaded) and have thus been omitted.
		/// Their code is still subject to the verification of image mappings and thread start addresses.
		/// </summary>
		internal bool IsIncomplete { get; private set; }
		internal IList<LoadedModule> Modules { get; }
		internal int ProcessId { get; }

		internal ProcessSnapshot(int processId, ModuleTrustPolicy policy)
		{
			this.handle = Native.OpenProcess(Native.PROCESS_QUERY_INFORMATION | Native.PROCESS_VM_READ, false, processId);
			this.policy = policy;

			if (handle == IntPtr.Zero)
			{
				throw new Win32Exception(Marshal.GetLastWin32Error(), $"Failed to open process with ID = {processId}!");
			}

			try
			{
				IsCurrentProcess = processId == Native.GetCurrentProcessId();
				Modules = LoadModules();
				ProcessId = processId;
			}
			catch
			{
				Native.CloseHandle(handle);

				throw;
			}
		}

		public void Dispose()
		{
			Native.CloseHandle(handle);
		}

		/// <summary>
		/// Attributes the given address to a module or memory region and determines whether it is trustworthy.
		/// </summary>
		internal AddressOrigin Attribute(IntPtr address)
		{
			var module = FindModule(address);

			if (module != default)
			{
				return new AddressOrigin(module.Path, IsTrusted(module), true);
			}

			if (TryQuery(address, out var info) && info.State == Native.MEM_COMMIT)
			{
				if (info.Type == Native.MEM_IMAGE)
				{
					var path = GetMappedFileName(info.AllocationBase);

					return new AddressOrigin(path ?? "<unknown image>", path != default && policy.IsTrusted(path, ReadHeader(info.AllocationBase)), true);
				}

				return new AddressOrigin($"<unbacked memory at 0x{info.AllocationBase.ToInt64():X}>", false, false);
			}

			return new AddressOrigin("<invalid address>", false, false);
		}

		internal LoadedModule FindModule(IntPtr address)
		{
			var value = unchecked((ulong) address.ToInt64());

			return Modules.FirstOrDefault(m => value >= m.Base && value < m.Base + m.Size);
		}

		internal string GetMappedFileName(IntPtr address)
		{
			var buffer = new StringBuilder(1024);
			var length = Native.GetMappedFileName(handle, address, buffer, buffer.Capacity);

			return length > 0 ? ToDosPath(buffer.ToString(0, length)) : default;
		}

		internal bool IsTrusted(LoadedModule module)
		{
			if (!module.IsTrusted.HasValue)
			{
				module.IsTrusted = policy.IsTrusted(module.Path, ReadHeader(new IntPtr(unchecked((long) module.Base))));
			}

			return module.IsTrusted.Value;
		}

		/// <summary>
		/// Reads the header page of the image mapped at the given address. Returns an empty array if the header is inaccessible although the
		/// image is still mapped, and <c>null</c> if the image is no longer mapped (e.g. because it has been unloaded in the meantime).
		/// </summary>
		internal byte[] ReadHeader(IntPtr imageBase)
		{
			const int HEADER_SIZE = 0x1000;

			if (TryRead(unchecked((ulong) imageBase.ToInt64()), HEADER_SIZE, out var header))
			{
				return header;
			}

			return IsMappedImage(imageBase) ? new byte[0] : default;
		}

		/// <summary>
		/// Determines whether an image is currently mapped at the given address, i.e. whether it has not been unloaded in the meantime.
		/// </summary>
		internal bool IsMappedImage(IntPtr address)
		{
			return TryQuery(address, out var info) && info.State == Native.MEM_COMMIT && info.Type == Native.MEM_IMAGE;
		}

		internal bool TryRead(ulong address, int length, out byte[] buffer)
		{
			buffer = new byte[length];

			var success = Native.ReadProcessMemory(handle, new IntPtr(unchecked((long) address)), buffer, new IntPtr(length), out var read);

			return success && read.ToInt64() == length;
		}

		internal bool TryReadPointer(ulong address, out ulong value)
		{
			value = default;

			if (TryRead(address, IntPtr.Size, out var buffer))
			{
				value = IntPtr.Size == 8 ? BitConverter.ToUInt64(buffer, 0) : BitConverter.ToUInt32(buffer, 0);

				return true;
			}

			return false;
		}

		internal bool TryQuery(IntPtr address, out Native.MEMORY_BASIC_INFORMATION info)
		{
			return Native.VirtualQueryEx(handle, address, out info, new IntPtr(Marshal.SizeOf<Native.MEMORY_BASIC_INFORMATION>())) != IntPtr.Zero;
		}

		private IList<LoadedModule> LoadModules()
		{
			var modules = new List<LoadedModule>();

			foreach (var module in EnumerateModuleHandles())
			{
				if (TryLoadModule(module, out var loaded) || TryLoadModule(module, out loaded))
				{
					modules.Add(loaded);
				}
				else
				{
					IsIncomplete = true;
				}
			}

			return modules;
		}

		/// <summary>
		/// Enumerates the handles of all modules. If the module list grows between the two calls (the first one only determines the required
		/// size), the enumeration is repeated within a bound. If it can not be completed, the process is marked as incompletely observed
		/// instead of silently omitting the remaining modules.
		/// </summary>
		private IList<IntPtr> EnumerateModuleHandles()
		{
			var capacity = 1024;
			var complete = false;
			var result = default(IntPtr[]);
			var resultCount = 0;

			for (var attempt = 0; attempt < MAX_MODULE_ENUMERATION_ATTEMPTS && !complete; attempt++)
			{
				var handles = new IntPtr[capacity];

				if (!Native.EnumProcessModulesEx(handle, handles, handles.Length * IntPtr.Size, out var needed, Native.LIST_MODULES_ALL))
				{
					if (result == default)
					{
						throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to enumerate modules!");
					}

					break;
				}

				var count = Math.Max(0, needed) / IntPtr.Size;

				result = handles;
				resultCount = Math.Min(count, handles.Length);
				complete = count <= handles.Length;

				// Some spare capacity covers modules which are loaded in between two calls.
				capacity = count + 32;
			}

			IsIncomplete |= !complete;

			return result.Take(resultCount).ToList();
		}

		private bool TryLoadModule(IntPtr module, out LoadedModule loaded)
		{
			var path = new StringBuilder(1024);

			loaded = default;

			if (Native.GetModuleInformation(handle, module, out var info, Marshal.SizeOf<Native.MODULEINFO>()))
			{
				var length = Native.GetModuleFileNameEx(handle, module, path, path.Capacity);

				if (length > 0)
				{
					loaded = new LoadedModule
					{
						Base = unchecked((ulong) info.lpBaseOfDll.ToInt64()),
						Path = path.ToString(0, length),
						Size = info.SizeOfImage
					};
				}
			}

			return loaded != default;
		}

		private static IList<(string Device, string Drive)> LoadDevices()
		{
			var devices = new List<(string, string)>();

			foreach (var drive in Environment.GetLogicalDrives().Select(d => d.TrimEnd(Path.DirectorySeparatorChar)))
			{
				var target = new StringBuilder(1024);

				if (Native.QueryDosDevice(drive, target, target.Capacity) > 0)
				{
					devices.Add((target.ToString(), drive));
				}
			}

			return devices;
		}

		private static string ToDosPath(string devicePath)
		{
			foreach (var (device, drive) in devices.Value)
			{
				if (devicePath.StartsWith(device + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
				{
					return drive + devicePath.Substring(device.Length);
				}
			}

			return default;
		}
	}

	internal class LoadedModule
	{
		internal ulong Base { get; set; }
		internal bool? IsTrusted { get; set; }
		internal string Path { get; set; }
		internal ulong Size { get; set; }
	}

	internal struct AddressOrigin
	{
		/// <summary>
		/// Indicates whether the address belongs to an executable image (as opposed to e.g. dynamically allocated memory).
		/// </summary>
		internal bool IsImage { get; }
		internal bool IsTrusted { get; }
		internal string Source { get; }

		internal AddressOrigin(string source, bool isTrusted, bool isImage)
		{
			IsImage = isImage;
			IsTrusted = isTrusted;
			Source = source;
		}
	}
}
