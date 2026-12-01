/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Monitoring.Contracts.Integrity;

namespace SafeExamBrowser.Monitoring.Integrity
{
	/// <summary>
	/// Detects foreign code within a process of SEB. All checks are based on the provenance of code (i.e. whether it belongs to a trusted
	/// module) and not on any names, thus renaming files, processes, windows or window classes has no effect on the detection.
	///
	/// The following invariants are verified:
	/// <list type="number">
	/// <item>Every loaded module is part of SEB or carries a valid code signature (embedded or catalog).</item>
	/// <item>Every executable image mapping is registered with the loader or backed by a trusted file.</item>
	/// <item>Every thread has been started at an address within a trusted module.</item>
	/// <item>Every visible top-level window has been registered, created and is handled by trusted code.</item>
	/// <item>The code of all operating system modules is unmodified, except for redirections to trusted modules.</item>
	/// </list>
	/// </summary>
	public class ProcessIntegrityScanner : IProcessIntegrityScanner
	{
		private readonly TimeSpan codeVerificationInterval;
		private readonly CodePatchDetector codePatchDetector;
		private readonly ConcurrentDictionary<int, DateTime> lastCodeVerification;
		private readonly ILogger logger;
		private readonly ModuleTrustPolicy policy;

		/// <param name="installationDirectory">The installation directory of SEB, whose content is considered trustworthy.</param>
		/// <param name="codeVerificationInterval">
		/// The minimum interval between two verifications of the code of the operating system modules, as this check is more expensive.
		/// </param>
		public ProcessIntegrityScanner(string installationDirectory, TimeSpan codeVerificationInterval, ILogger logger)
		{
			this.codeVerificationInterval = codeVerificationInterval;
			this.codePatchDetector = new CodePatchDetector(logger);
			this.lastCodeVerification = new ConcurrentDictionary<int, DateTime>();
			this.logger = logger;
			this.policy = new ModuleTrustPolicy(installationDirectory, logger);
		}

		public ScanResult Scan(int processId, ScanOptions options)
		{
			var findings = new List<IntegrityFinding>();
			var omissions = new List<string>();

			policy.Configure(options);

			using (var process = new ProcessSnapshot(processId, policy))
			{
				if (process.IsIncomplete)
				{
					// Their code is still subject to the verification of image mappings and thread start addresses.
					omissions.Add("some modules could not be observed completely and have been omitted");
				}

				VerifyModules(process, findings);
				VerifyImageMappings(process, findings);

				var threads = VerifyThreads(process, findings, omissions);

				VerifyWindows(process, threads, options?.IsManagedWindow, findings);

				if (DateTime.UtcNow - lastCodeVerification.GetOrAdd(processId, DateTime.MinValue) >= codeVerificationInterval)
				{
					codePatchDetector.Detect(process, findings);
					lastCodeVerification[processId] = DateTime.UtcNow;
				}
			}

			foreach (var omission in omissions)
			{
				logger.Debug($"The scan of process {processId} is incomplete: {omission}.");
			}

			return new ScanResult(findings, omissions);
		}

		private void VerifyModules(ProcessSnapshot process, IList<IntegrityFinding> findings)
		{
			foreach (var module in process.Modules)
			{
				if (!process.IsTrusted(module))
				{
					findings.Add(new IntegrityFinding(IntegrityFindingType.UntrustedModule, $"Module '{module.Path}' at 0x{module.Base:X} is not trusted."));
				}
			}
		}

		private void VerifyImageMappings(ProcessSnapshot process, IList<IntegrityFinding> findings)
		{
			var address = IntPtr.Zero;
			var bases = new HashSet<ulong>(process.Modules.Select(m => m.Base));
			var reported = new HashSet<long>();

			while (process.TryQuery(address, out var info))
			{
				var allocationBase = info.AllocationBase.ToInt64();
				var isExecutableImage = info.State == Native.MEM_COMMIT && info.Type == Native.MEM_IMAGE && Native.IsExecutable(info.Protect);

				if (isExecutableImage && !bases.Contains(unchecked((ulong) allocationBase)) && !reported.Contains(allocationBase))
				{
					var path = process.GetMappedFileName(info.AllocationBase);

					// An image which has been loaded after the modules were enumerated and unloaded again before its path could be determined
					// is no evidence of foreign code. Only a mapping which is still present without a resolvable path is reported.
					if (path == default && !process.IsMappedImage(info.AllocationBase))
					{
						logger.Debug($"Executable image at 0x{allocationBase:X} has been unloaded in the meantime.");
					}
					else if (path == default || !policy.IsTrusted(path, process.ReadHeader(info.AllocationBase)))
					{
						findings.Add(new IntegrityFinding(IntegrityFindingType.HiddenImage, $"Executable image '{path ?? "<unknown>"}' at 0x{allocationBase:X} is not registered with the loader."));
					}

					reported.Add(allocationBase);
				}

				var next = unchecked(info.BaseAddress.ToInt64() + info.RegionSize.ToInt64());

				if (next <= address.ToInt64())
				{
					break;
				}

				address = new IntPtr(next);
			}
		}

		/// <returns>
		/// All threads of the process with the origin of their start address, if it could be determined. If the threads could not be
		/// enumerated completely, the reason is added to the omissions, while the findings collected so far are preserved.
		/// </returns>
		private IDictionary<uint, AddressOrigin?> VerifyThreads(ProcessSnapshot process, IList<IntegrityFinding> findings, IList<string> omissions)
		{
			var threads = new Dictionary<uint, AddressOrigin?>();
			var snapshot = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPTHREAD, 0);

			// Without the threads, neither threads nor windows can be verified, thus the scan is incomplete (but not discarded).
			if (snapshot == Native.INVALID_HANDLE_VALUE)
			{
				omissions.Add($"the thread snapshot could not be created (error {Marshal.GetLastWin32Error()}), thus threads and windows have not been verified");

				return threads;
			}

			try
			{
				var entry = new Native.THREADENTRY32 { dwSize = (uint) Marshal.SizeOf<Native.THREADENTRY32>() };
				var success = Native.Thread32First(snapshot, ref entry);
				var error = success ? 0 : Marshal.GetLastWin32Error();

				while (success)
				{
					if (entry.th32OwnerProcessID == process.ProcessId)
					{
						threads[entry.th32ThreadID] = default;

						if (TryGetStartAddress(entry.th32ThreadID, out var start))
						{
							var origin = process.Attribute(start);

							threads[entry.th32ThreadID] = origin;

							if (!origin.IsTrusted)
							{
								findings.Add(new IntegrityFinding(IntegrityFindingType.ForeignThread, $"Thread {entry.th32ThreadID} has been started at 0x{start.ToInt64():X} in {origin.Source}."));
							}
						}
					}

					success = Native.Thread32Next(snapshot, ref entry);
					error = success ? 0 : Marshal.GetLastWin32Error();
				}

				// Only ERROR_NO_MORE_FILES marks the regular end of the enumeration, any other error is a failure to enumerate.
				if (error != Native.ERROR_NO_MORE_FILES)
				{
					omissions.Add($"the threads could not be enumerated completely (error {error})");
				}
				else if (!threads.Any())
				{
					omissions.Add("no threads of the process have been found");
				}
			}
			finally
			{
				Native.CloseHandle(snapshot);
			}

			return threads;
		}

		/// <summary>
		/// The windows are enumerated per thread, as the process may run on a different desktop than the caller (e.g. with kiosk mode
		/// <c>CreateNewDesktop</c>). If the caller runs in another user session (e.g. as service), no windows are accessible. For another
		/// process, the window class and the creating thread are verified, as the window procedure is not accessible.
		/// </summary>
		private void VerifyWindows(ProcessSnapshot process, IDictionary<uint, AddressOrigin?> threads, Func<IntPtr, bool> isManagedWindow, IList<IntegrityFinding> findings)
		{
			var windows = new List<(IntPtr Handle, uint ThreadId)>();

			foreach (var threadId in threads.Keys)
			{
				Native.EnumThreadWindows(threadId, (handle, _) =>
				{
					if (Native.IsWindowVisible(handle) && HasArea(handle))
					{
						windows.Add((handle, threadId));
					}

					return true;
				}, IntPtr.Zero);
			}

			foreach (var (handle, threadId) in windows)
			{
				var reasons = new List<string>();
				var classModule = process.Attribute(Native.GetClassModule(handle));

				if (!classModule.IsTrusted)
				{
					reasons.Add($"window class registered by {classModule.Source}");
				}

				if (threads.TryGetValue(threadId, out var thread) && thread.HasValue && !thread.Value.IsTrusted)
				{
					reasons.Add($"created by thread {threadId} started in {thread.Value.Source}");
				}

				// The window procedure of a window of another process is not accessible.
				if (process.IsCurrentProcess)
				{
					var procedure = Native.GetWindowProcedure(handle);
					var procedureOrigin = process.Attribute(procedure);

					if (procedureOrigin.IsImage ? !procedureOrigin.IsTrusted : !IsManagedWindow(process, handle, procedure, isManagedWindow))
					{
						reasons.Add($"window procedure in {procedureOrigin.Source}");
					}
				}

				// A window which has been destroyed in the meantime yields invalid attributes, which are no evidence of foreign code.
				if (reasons.Any() && IsAlive(handle, threadId, process.ProcessId))
				{
					var affinity = Native.GetWindowDisplayAffinity(handle, out var value) && value != Native.WDA_NONE ? $", hidden from screen capture (affinity 0x{value:X})" : string.Empty;
					var description = $"Window '{GetText(handle)}' of class '{GetClassName(handle)}' [0x{handle.ToInt64():X}] is foreign: {string.Join(", ", reasons)}{affinity}.";

					findings.Add(new IntegrityFinding(IntegrityFindingType.ForeignWindow, description, handle));
				}
			}
		}

		/// <summary>
		/// Windows of the .NET runtime have a window procedure in dynamically allocated memory (a reverse P/Invoke thunk). Such a window is
		/// legitimate if it is known to the user interface framework of SEB (if a callback is available), or if the thunk leads to trusted
		/// code. Native code allocated by an attacker (e.g. a manually mapped library) does neither.
		/// </summary>
		private bool IsManagedWindow(ProcessSnapshot process, IntPtr handle, IntPtr procedure, Func<IntPtr, bool> isManagedWindow)
		{
			if (isManagedWindow != default)
			{
				try
				{
					if (isManagedWindow.Invoke(handle))
					{
						return true;
					}
				}
				catch (Exception e)
				{
					logger.Error($"Failed to determine whether window 0x{handle.ToInt64():X} is managed!", e);
				}
			}

			return Redirection.ResolvesToTrustedImage(process, unchecked((ulong) procedure.ToInt64()));
		}

		private bool TryGetStartAddress(uint threadId, out IntPtr start)
		{
			var thread = Native.OpenThread(Native.THREAD_QUERY_INFORMATION, false, threadId);

			start = IntPtr.Zero;

			if (thread != IntPtr.Zero)
			{
				try
				{
					return Native.NtQueryInformationThread(thread, Native.ThreadQuerySetWin32StartAddress, out start, IntPtr.Size, IntPtr.Zero) == 0 && start != IntPtr.Zero;
				}
				finally
				{
					Native.CloseHandle(thread);
				}
			}

			return false;
		}

		private static bool IsAlive(IntPtr handle, uint threadId, int processId)
		{
			return Native.IsWindow(handle) && Native.GetWindowThreadProcessId(handle, out var owner) == threadId && owner == processId;
		}

		private static bool HasArea(IntPtr handle)
		{
			return Native.GetWindowRect(handle, out var rect) && rect.Right - rect.Left > 0 && rect.Bottom - rect.Top > 0;
		}

		private static string GetClassName(IntPtr handle)
		{
			var name = new StringBuilder(256);

			return Native.GetClassName(handle, name, name.Capacity) > 0 ? name.ToString() : string.Empty;
		}

		/// <summary>
		/// Unlike <c>GetWindowText</c>, this does not send a message to the window and can thus not be blocked by an unresponsive thread.
		/// </summary>
		private static string GetText(IntPtr handle)
		{
			var text = new StringBuilder(256);

			return Native.InternalGetWindowText(handle, text, text.Capacity) > 0 ? text.ToString() : string.Empty;
		}
	}
}
