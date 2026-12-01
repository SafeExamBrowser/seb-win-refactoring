/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SafeExamBrowser.Monitoring.UnitTests.Integrity
{
	/// <summary>
	/// Native functions required to simulate foreign code within the test process. These tests only run on Windows.
	/// </summary>
	internal static class TestNative
	{
		internal const uint MEM_COMMIT = 0x1000;
		internal const uint MEM_RELEASE = 0x8000;
		internal const uint MEM_RESERVE = 0x2000;
		internal const uint PAGE_EXECUTE_READWRITE = 0x40;

		internal static void RequireWindows()
		{
			if (Environment.OSVersion.Platform != PlatformID.Win32NT)
			{
				Assert.Inconclusive("This test requires Windows.");
			}
		}

		/// <summary>
		/// Allocates executable memory which is not backed by any file and fills it with the given content.
		/// </summary>
		internal static IntPtr AllocateExecutable(byte[] content)
		{
			var memory = VirtualAlloc(IntPtr.Zero, (UIntPtr) 0x1000, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);

			Assert.AreNotEqual(IntPtr.Zero, memory, "Failed to allocate memory.");
			Marshal.Copy(content, 0, memory, content.Length);

			return memory;
		}

		/// <summary>
		/// Starts a thread at the given address, i.e. executes the code at that address.
		/// </summary>
		internal static IntPtr StartThread(IntPtr start)
		{
			var thread = CreateThread(IntPtr.Zero, UIntPtr.Zero, start, IntPtr.Zero, 0, out _);

			Assert.AreNotEqual(IntPtr.Zero, thread, "Failed to create thread.");

			return thread;
		}

		internal static IntPtr GetFunction(string module, string function)
		{
			var handle = LoadLibrary(module);

			Assert.AreNotEqual(IntPtr.Zero, handle, $"Failed to load {module}.");

			var address = GetProcAddress(handle, function);

			Assert.AreNotEqual(IntPtr.Zero, address, $"Failed to find {function}.");

			return address;
		}

		/// <summary>
		/// Overwrites the code at the given address and returns the original content, which must be restored by the caller.
		/// </summary>
		internal static byte[] Patch(IntPtr address, byte[] patch)
		{
			var original = new byte[patch.Length];

			Assert.IsTrue(VirtualProtect(address, (UIntPtr) patch.Length, PAGE_EXECUTE_READWRITE, out var previous), "Failed to unprotect code.");

			try
			{
				Marshal.Copy(address, original, 0, original.Length);
				Marshal.Copy(patch, 0, address, patch.Length);
				FlushInstructionCache(GetCurrentProcess(), address, (UIntPtr) patch.Length);
			}
			finally
			{
				VirtualProtect(address, (UIntPtr) patch.Length, previous, out _);
			}

			return original;
		}

		internal static void Restore(IntPtr address, byte[] original)
		{
			if (VirtualProtect(address, (UIntPtr) original.Length, PAGE_EXECUTE_READWRITE, out var previous))
			{
				Marshal.Copy(original, 0, address, original.Length);
				FlushInstructionCache(GetCurrentProcess(), address, (UIntPtr) original.Length);
				VirtualProtect(address, (UIntPtr) original.Length, previous, out _);
			}
		}

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern bool CloseHandle(IntPtr handle);

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern IntPtr CreateThread(IntPtr attributes, UIntPtr stackSize, IntPtr start, IntPtr parameter, uint flags, out uint id);

		[DllImport("kernel32.dll")]
		internal static extern bool FlushInstructionCache(IntPtr process, IntPtr address, UIntPtr size);

		[DllImport("kernel32.dll")]
		internal static extern IntPtr GetCurrentProcess();

		[DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
		internal static extern IntPtr GetProcAddress(IntPtr module, string name);

		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		internal static extern IntPtr LoadLibrary(string name);

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern bool TerminateThread(IntPtr thread, uint exitCode);

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protect);

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern bool VirtualFree(IntPtr address, UIntPtr size, uint type);

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern bool VirtualProtect(IntPtr address, UIntPtr size, uint protect, out uint previous);
	}
}
