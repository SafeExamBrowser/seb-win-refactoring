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
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Monitoring.Contracts.Integrity;

namespace SafeExamBrowser.Monitoring.Integrity
{
	/// <summary>
	/// Detects modifications of the executable code of operating system modules by comparing their in-memory code with the respective
	/// image file. A modification is only tolerated if it is a plain redirection to a trusted module (e.g. the hooks of a signed security
	/// product, Windows hotpatches or loader-applied import optimizations). Furthermore, the control flow guard dispatch and check routine
	/// pointers of each module are verified, since hijacking those allows to intercept every indirect call of a module.
	/// </summary>
	internal class CodePatchDetector
	{
		private const int MAX_FINDINGS_PER_MODULE = 5;
		private const int MERGE_DISTANCE = 4;

		private readonly ConcurrentDictionary<string, ModuleState> states;
		private readonly ILogger logger;
		private readonly string systemDirectory;

		internal CodePatchDetector(ILogger logger)
		{
			this.states = new ConcurrentDictionary<string, ModuleState>(StringComparer.OrdinalIgnoreCase);
			this.logger = logger;
			this.systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
		}

		internal void Detect(ProcessSnapshot process, IList<IntegrityFinding> findings)
		{
			foreach (var module in process.Modules.Where(IsSystemModule))
			{
				try
				{
					var key = $"{process.ProcessId}|{module.Base:X}|{module.Path}|{File.GetLastWriteTimeUtc(module.Path).Ticks}";
					var state = states.GetOrAdd(key, _ => new ModuleState());

					if (state.IsUnsupported)
					{
						continue;
					}

					if (state.IsInitialized && IsUnchanged(process, module, state))
					{
						VerifyGuardPointers(process, module, state, findings);
						continue;
					}

					var image = ImageFile.Load(module.Path);

					if (image == default || image.Is64Bit != (IntPtr.Size == 8))
					{
						state.IsUnsupported = true;
						continue;
					}

					VerifyCode(process, module, image, state, findings);
					VerifyGuardPointers(process, module, state, findings);
				}
				catch (Exception e)
				{
					logger.Warn($"Failed to verify code of module '{module.Path}': {e.Message}");
				}
			}
		}

		/// <summary>
		/// Determines whether the code of the given module is (still) identical to the last verified state, by comparing hashes. This avoids
		/// having to keep the original images in memory and having to re-read them from disk for every verification.
		/// </summary>
		private bool IsUnchanged(ProcessSnapshot process, LoadedModule module, ModuleState state)
		{
			foreach (var section in state.Sections)
			{
				if (!process.TryRead(module.Base + section.VirtualAddress, section.Size, out var actual) || !section.AcceptedHashes.Contains(Hash(actual)))
				{
					return false;
				}
			}

			return true;
		}

		private static string Hash(byte[] data)
		{
			using (var algorithm = SHA256.Create())
			{
				return Convert.ToBase64String(algorithm.ComputeHash(data));
			}
		}

		/// <summary>
		/// The .NET runtime legitimately modifies its own code during initialization (e.g. thread-local storage accessors and write barriers),
		/// thus its modules as well as native images of assemblies cannot be verified by comparison with their image files.
		/// </summary>
		private static readonly string[] SELF_MODIFYING_MODULES = { "clr.dll", "coreclr.dll", "mscorwks.dll", "clrjit.dll" };

		private bool IsSystemModule(LoadedModule module)
		{
			var isSystem = module.Path?.StartsWith(systemDirectory, StringComparison.OrdinalIgnoreCase) == true;
			var isNativeImage = module.Path?.EndsWith(".ni.dll", StringComparison.OrdinalIgnoreCase) == true;
			var isSelfModifying = SELF_MODIFYING_MODULES.Any(m => m.Equals(Path.GetFileName(module.Path ?? string.Empty), StringComparison.OrdinalIgnoreCase));

			return isSystem && !isNativeImage && !isSelfModifying;
		}

		private void VerifyCode(ProcessSnapshot process, LoadedModule module, ImageFile image, ModuleState state, IList<IntegrityFinding> findings)
		{
			var delta = unchecked((long) (module.Base - image.ImageBase));
			var count = 0;
			var sections = new List<SectionState>();

			state.GuardPointers = new[] { ("dispatch", image.GuardDispatchPointer), ("check", image.GuardCheckPointer) }
				.Where(p => p.Item2 != 0)
				.Select(p => (p.Item1, unchecked((ulong) ((long) p.Item2 + delta))))
				.ToList();

			foreach (var section in image.CodeSections)
			{
				var expected = image.GetRelocatedSection(section, delta);
				var sectionState = new SectionState { Size = expected.Length, VirtualAddress = section.VirtualAddress };
				var tampered = false;

				sectionState.AcceptedHashes.Add(Hash(expected));
				sections.Add(sectionState);

				if (!process.TryRead(module.Base + section.VirtualAddress, expected.Length, out var actual))
				{
					continue;
				}

				var coveredUntil = 0;

				foreach (var (start, end) in FindDifferences(expected, actual))
				{
					var address = module.Base + section.VirtualAddress + (ulong) start;

					if (end <= coveredUntil)
					{
						continue;
					}

					if (!IsTrustedRedirection(process, actual, Math.Max(start, coveredUntil), end, module.Base + section.VirtualAddress, ref coveredUntil))
					{
						var bytes = BitConverter.ToString(actual, start, Math.Min(end - start, 16));
						var description = $"Code of '{Path.GetFileName(module.Path)}' at RVA 0x{address - module.Base:X} has been modified to [{bytes}] ({Describe(process, actual, start, module.Base + section.VirtualAddress)}).";

						tampered = true;

						if (count++ < MAX_FINDINGS_PER_MODULE)
						{
							findings.Add(new IntegrityFinding(IntegrityFindingType.CodePatch, description));
						}
					}
				}

				if (!tampered)
				{
					// The current content only consists of tolerated modifications (if any), thus it doesn't need to be analyzed again.
					sectionState.AcceptedHashes.Add(Hash(actual));
				}
			}

			state.Sections = sections;
			state.IsInitialized = true;
		}

		private void VerifyGuardPointers(ProcessSnapshot process, LoadedModule module, ModuleState state, IList<IntegrityFinding> findings)
		{
			foreach (var (name, pointer) in state.GuardPointers)
			{
				if (process.TryReadPointer(pointer, out var target) && target != 0)
				{
					var origin = process.Attribute(new IntPtr(unchecked((long) target)));

					if (!origin.IsTrusted)
					{
						var description = $"Control flow guard {name} routine of '{Path.GetFileName(module.Path)}' has been redirected to {origin.Source}.";

						findings.Add(new IntegrityFinding(IntegrityFindingType.CodePatch, description));
					}
				}
			}
		}

		private IEnumerable<(int Start, int End)> FindDifferences(byte[] expected, byte[] actual)
		{
			var index = 0;

			while (index < expected.Length)
			{
				if (expected[index] != actual[index])
				{
					var start = index;
					var end = index + 1;

					for (var next = end; next < expected.Length && next < end + MERGE_DISTANCE; next++)
					{
						if (expected[next] != actual[next])
						{
							end = next + 1;
						}
					}

					yield return (start, end);

					index = end;
				}
				else
				{
					index++;
				}
			}
		}

		private string Describe(ProcessSnapshot process, byte[] code, int start, ulong sectionBase)
		{
			for (var candidate = start; candidate >= Math.Max(0, start - 14); candidate--)
			{
				if (Redirection.TryDecode(process, code, candidate, sectionBase, out var length, out var target) && candidate + length > start)
				{
					return $"redirects to {process.Attribute(new IntPtr(unchecked((long) target))).Source}";
				}
			}

			return "no redirection";
		}

		/// <summary>
		/// Verifies that the modified bytes in the range [start, end) consist exclusively of redirections to trusted modules (e.g. adjacent
		/// thunks rewritten by the loader), each optionally followed by one byte of padding.
		/// </summary>
		private bool IsTrustedRedirection(ProcessSnapshot process, byte[] code, int start, int end, ulong sectionBase, ref int coveredUntil)
		{
			var position = start;

			while (position < end)
			{
				var decoded = false;

				for (var candidate = position; candidate >= Math.Max(0, position - 14) && !decoded; candidate--)
				{
					if (Redirection.TryDecode(process, code, candidate, sectionBase, out var length, out var target) && candidate + length > position)
					{
						if (!Redirection.ResolvesToTrustedImage(process, target))
						{
							return false;
						}

						position = candidate + length;

						// Any padding following an unconditional transfer of control is unreachable, i.e. irrelevant.
						while (position < code.Length && position < end && IsPadding(code[position]))
						{
							position++;
						}

						coveredUntil = Math.Max(coveredUntil, position);
						decoded = true;
					}
				}

				if (!decoded)
				{
					return false;
				}
			}

			return true;
		}

		private bool IsPadding(byte value)
		{
			return value == 0x00 || value == 0x90 || value == 0xCC;
		}

		private class ModuleState
		{
			internal IList<(string Name, ulong Address)> GuardPointers { get; set; } = new List<(string, ulong)>();
			internal bool IsInitialized { get; set; }
			internal bool IsUnsupported { get; set; }
			internal IList<SectionState> Sections { get; set; } = new List<SectionState>();
		}

		private class SectionState
		{
			internal ISet<string> AcceptedHashes { get; } = new HashSet<string>();
			internal int Size { get; set; }
			internal uint VirtualAddress { get; set; }
		}
	}

	/// <summary>
	/// Decodes the common machine code sequences which unconditionally transfer control to another address.
	/// </summary>
	internal static class Redirection
	{
		private const int MAX_HOPS = 3;

		/// <summary>
		/// Determines whether the given target is located in a trusted image, following intermediate trampolines (i.e. redirections in
		/// dynamically allocated memory, as commonly used by hooking libraries) up to a certain depth.
		/// </summary>
		internal static bool ResolvesToTrustedImage(ProcessSnapshot process, ulong target)
		{
			for (var hop = 0; hop < MAX_HOPS; hop++)
			{
				var origin = process.Attribute(new IntPtr(unchecked((long) target)));

				if (origin.IsImage)
				{
					return origin.IsTrusted;
				}

				if (!process.TryRead(target, 16, out var code) || !TryDecode(process, code, 0, target, out _, out target))
				{
					return false;
				}
			}

			return false;
		}

		internal static bool TryDecode(ProcessSnapshot process, byte[] code, int offset, ulong baseAddress, out int length, out ulong target)
		{
			var is64 = IntPtr.Size == 8;
			var address = baseAddress + (ulong) offset;
			var remaining = code.Length - offset;

			length = default;
			target = default;

			if (remaining < 2)
			{
				return false;
			}

			// jmp rel32 / call rel32
			if ((code[offset] == 0xE9 || code[offset] == 0xE8) && remaining >= 5)
			{
				length = 5;
				target = unchecked(address + 5 + (ulong) (long) BitConverter.ToInt32(code, offset + 1));

				return true;
			}

			// [rex.w] jmp qword ptr [rip + disp32] / call qword ptr [rip + disp32] (x64), jmp dword ptr [abs32] (x86)
			var prefix = is64 && code[offset] == 0x48 ? 1 : 0;

			if (remaining >= prefix + 6 && code[offset + prefix] == 0xFF && (code[offset + prefix + 1] == 0x25 || code[offset + prefix + 1] == 0x15))
			{
				var displacement = BitConverter.ToInt32(code, offset + prefix + 2);
				var slot = is64 ? unchecked(address + (ulong) (prefix + 6) + (ulong) (long) displacement) : unchecked((uint) displacement);

				length = prefix + 6;

				// The absolute target may directly follow the instruction (jmp [rip + 0]; dq target).
				if (is64 && displacement == 0 && remaining >= prefix + 14)
				{
					length = prefix + 14;
					target = BitConverter.ToUInt64(code, offset + prefix + 6);

					return true;
				}

				return process.TryReadPointer(slot, out target);
			}

			// mov rax/r10/r11, imm64; ...; jmp reg (x64)
			if (is64 && remaining >= 12 && (code[offset] == 0x48 || code[offset] == 0x49) && code[offset + 1] >= 0xB8 && code[offset + 1] <= 0xBB)
			{
				var value = BitConverter.ToUInt64(code, offset + 2);
				var next = offset + 10;

				// CLR reverse P/Invoke thunk: mov r10, imm64; mov rax, imm64; jmp rax
				if (code[offset] == 0x49 && code[offset + 1] == 0xBA && remaining >= 23 && code[next] == 0x48 && code[next + 1] == 0xB8)
				{
					value = BitConverter.ToUInt64(code, next + 2);
					next += 10;
				}

				if (IsJumpToRegister(code, next))
				{
					length = next - offset + (code[next] == 0xFF ? 2 : 3);
					target = value;

					return true;
				}
			}

			// mov eax, imm32; jmp eax (x86) / mov eax, imm32; jmp rel32 (x86 CLR thunk)
			if (!is64 && remaining >= 7 && code[offset] == 0xB8)
			{
				if (code[offset + 5] == 0xFF && code[offset + 6] == 0xE0)
				{
					length = 7;
					target = BitConverter.ToUInt32(code, offset + 1);

					return true;
				}

				if (remaining >= 10 && code[offset + 5] == 0xE9)
				{
					length = 10;
					target = unchecked(address + 10 + (ulong) (long) BitConverter.ToInt32(code, offset + 6));

					return true;
				}
			}

			// push imm32; ret
			if (remaining >= 6 && code[offset] == 0x68 && code[offset + 5] == 0xC3)
			{
				length = 6;
				target = is64 ? unchecked((ulong) (long) BitConverter.ToInt32(code, offset + 1)) : BitConverter.ToUInt32(code, offset + 1);

				return true;
			}

			return false;
		}

		private static bool IsJumpToRegister(byte[] code, int index)
		{
			if (index + 1 < code.Length && code[index] == 0xFF && code[index + 1] >= 0xE0 && code[index + 1] <= 0xE3)
			{
				return true;
			}

			return index + 2 < code.Length && (code[index] == 0x48 || code[index] == 0x41) && code[index + 1] == 0xFF && code[index + 2] >= 0xE0 && code[index + 2] <= 0xE3;
		}
	}
}
