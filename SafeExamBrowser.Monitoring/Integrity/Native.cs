/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Runtime.InteropServices;
using System.Text;

namespace SafeExamBrowser.Monitoring.Integrity
{
	/// <summary>
	/// Native declarations required for the process integrity verification.
	/// </summary>
	internal static class Native
	{
		internal const int ERROR_NO_MORE_FILES = 18;
		internal const int GCLP_HMODULE = -16;
		internal const int GWLP_WNDPROC = -4;
		internal const int LIST_MODULES_ALL = 0x03;
		internal const uint MEM_COMMIT = 0x1000;
		internal const uint MEM_IMAGE = 0x1000000;
		internal const uint PAGE_EXECUTE = 0x10;
		internal const uint PAGE_EXECUTE_READ = 0x20;
		internal const uint PAGE_EXECUTE_READWRITE = 0x40;
		internal const uint PAGE_EXECUTE_WRITECOPY = 0x80;
		internal const uint PROCESS_QUERY_INFORMATION = 0x0400;
		internal const uint PROCESS_VM_READ = 0x0010;
		internal const uint TH32CS_SNAPTHREAD = 0x00000004;
		internal const uint THREAD_QUERY_INFORMATION = 0x0040;
		internal const int ThreadQuerySetWin32StartAddress = 9;
		internal const uint WDA_NONE = 0x0;

		internal static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

		internal delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

		[StructLayout(LayoutKind.Sequential)]
		internal struct MEMORY_BASIC_INFORMATION
		{
			public IntPtr BaseAddress;
			public IntPtr AllocationBase;
			public uint AllocationProtect;
			public IntPtr RegionSize;
			public uint State;
			public uint Protect;
			public uint Type;
		}

		[StructLayout(LayoutKind.Sequential)]
		internal struct MODULEINFO
		{
			public IntPtr lpBaseOfDll;
			public uint SizeOfImage;
			public IntPtr EntryPoint;
		}

		[StructLayout(LayoutKind.Sequential)]
		internal struct THREADENTRY32
		{
			public uint dwSize;
			public uint cntUsage;
			public uint th32ThreadID;
			public uint th32OwnerProcessID;
			public int tpBasePri;
			public int tpDeltaPri;
			public uint dwFlags;
		}

		[StructLayout(LayoutKind.Sequential)]
		internal struct RECT
		{
			public int Left;
			public int Top;
			public int Right;
			public int Bottom;
		}

		internal static bool IsExecutable(uint protect)
		{
			protect &= 0xFF;

			return protect == PAGE_EXECUTE || protect == PAGE_EXECUTE_READ || protect == PAGE_EXECUTE_READWRITE || protect == PAGE_EXECUTE_WRITECOPY;
		}

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern bool CloseHandle(IntPtr hObject);

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

		[DllImport("user32.dll")]
		internal static extern bool EnumThreadWindows(uint dwThreadId, EnumWindowsProc lpfn, IntPtr lParam);

		[DllImport("kernel32.dll", EntryPoint = "K32EnumProcessModulesEx", SetLastError = true)]
		internal static extern bool EnumProcessModulesEx(IntPtr hProcess, [Out] IntPtr[] lphModule, int cb, out int lpcbNeeded, int dwFilterFlag);

		[DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
		private static extern IntPtr GetClassLongPtr64(IntPtr hWnd, int nIndex);

		[DllImport("user32.dll", EntryPoint = "GetClassLongW")]
		private static extern uint GetClassLong32(IntPtr hWnd, int nIndex);

		[DllImport("user32.dll", CharSet = CharSet.Unicode)]
		internal static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

		[DllImport("kernel32.dll")]
		internal static extern int GetCurrentProcessId();

		[DllImport("kernel32.dll", EntryPoint = "K32GetMappedFileNameW", CharSet = CharSet.Unicode, SetLastError = true)]
		internal static extern int GetMappedFileName(IntPtr hProcess, IntPtr lpv, StringBuilder lpFilename, int nSize);

		[DllImport("kernel32.dll", EntryPoint = "K32GetModuleFileNameExW", CharSet = CharSet.Unicode, SetLastError = true)]
		internal static extern int GetModuleFileNameEx(IntPtr hProcess, IntPtr hModule, StringBuilder lpFilename, int nSize);

		[DllImport("kernel32.dll", EntryPoint = "K32GetModuleInformation", SetLastError = true)]
		internal static extern bool GetModuleInformation(IntPtr hProcess, IntPtr hModule, out MODULEINFO lpmodinfo, int cb);

		[DllImport("user32.dll")]
		internal static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint pdwAffinity);

		[DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
		private static extern IntPtr GetWindowLongPtrW64(IntPtr hWnd, int nIndex);

		[DllImport("user32.dll", EntryPoint = "GetWindowLongPtrA")]
		private static extern IntPtr GetWindowLongPtrA64(IntPtr hWnd, int nIndex);

		[DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
		private static extern int GetWindowLongW32(IntPtr hWnd, int nIndex);

		[DllImport("user32.dll", EntryPoint = "GetWindowLongA")]
		private static extern int GetWindowLongA32(IntPtr hWnd, int nIndex);

		[DllImport("user32.dll")]
		internal static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

		[DllImport("user32.dll", CharSet = CharSet.Unicode)]
		internal static extern int InternalGetWindowText(IntPtr hWnd, StringBuilder pString, int cchMaxCount);

		[DllImport("user32.dll")]
		internal static extern bool IsWindow(IntPtr hWnd);

		[DllImport("user32.dll")]
		internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

		[DllImport("user32.dll")]
		internal static extern bool IsWindowUnicode(IntPtr hWnd);

		[DllImport("user32.dll")]
		internal static extern bool IsWindowVisible(IntPtr hWnd);

		[DllImport("ntdll.dll")]
		internal static extern int NtQueryInformationThread(IntPtr threadHandle, int threadInformationClass, out IntPtr threadInformation, int threadInformationLength, IntPtr returnLength);

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern IntPtr OpenThread(uint dwDesiredAccess, bool bInheritHandle, uint dwThreadId);

		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		internal static extern uint QueryDosDevice(string lpDeviceName, StringBuilder lpTargetPath, int ucchMax);

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, [Out] byte[] lpBuffer, IntPtr nSize, out IntPtr lpNumberOfBytesRead);

		[DllImport("user32.dll")]
		internal static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern bool Thread32First(IntPtr hSnapshot, ref THREADENTRY32 lpte);

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern bool Thread32Next(IntPtr hSnapshot, ref THREADENTRY32 lpte);

		[DllImport("kernel32.dll", SetLastError = true)]
		internal static extern IntPtr VirtualQueryEx(IntPtr hProcess, IntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, IntPtr dwLength);

		internal static IntPtr GetClassModule(IntPtr window)
		{
			return IntPtr.Size == 8 ? GetClassLongPtr64(window, GCLP_HMODULE) : new IntPtr(unchecked((int) GetClassLong32(window, GCLP_HMODULE)));
		}

		/// <summary>
		/// Retrieves the actual window procedure address. For windows of the current process, the result is only a real address if the
		/// character set of the query matches the one of the window, which is why both variants are needed.
		/// </summary>
		internal static IntPtr GetWindowProcedure(IntPtr window)
		{
			var unicode = IsWindowUnicode(window);

			if (IntPtr.Size == 8)
			{
				return unicode ? GetWindowLongPtrW64(window, GWLP_WNDPROC) : GetWindowLongPtrA64(window, GWLP_WNDPROC);
			}

			return new IntPtr(unicode ? GetWindowLongW32(window, GWLP_WNDPROC) : GetWindowLongA32(window, GWLP_WNDPROC));
		}
	}
}
