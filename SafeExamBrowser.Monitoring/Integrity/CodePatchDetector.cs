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
		/// having to keep the original images in memory and having to re-read them from disk for every verification. Tolerated redirections
		/// may depend on data outside of the code (e.g. pointer slots or trampolines), thus their targets are verified again.
		/// </summary>
		private bool IsUnchanged(ProcessSnapshot process, LoadedModule module, ModuleState state)
		{
			foreach (var section in state.Sections)
			{
				var sectionBase = module.Base + section.VirtualAddress;

				if (!process.TryRead(sectionBase, section.Size, out var actual) || !section.AcceptedStates.TryGetValue(Hash(actual), out var redirections))
				{
					return false;
				}

				foreach (var (start, end) in redirections)
				{
					var coveredUntil = 0;

					if (!IsTrustedRedirection(process, actual, start, end, sectionBase, ref coveredUntil))
					{
						return false;
					}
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
				var redirections = new List<(int, int)>();
				var tampered = false;

				sectionState.AcceptedStates[Hash(expected)] = new List<(int, int)>();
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

					var from = Math.Max(start, coveredUntil);

					if (IsTrustedRedirection(process, actual, from, end, module.Base + section.VirtualAddress, ref coveredUntil))
					{
						redirections.Add((from, end));
					}
					else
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
					sectionState.AcceptedStates[Hash(actual)] = redirections;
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
				if (Redirection.TryDecode(process, code, candidate, sectionBase, out var length, out var target, out _) && candidate + length > start)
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
					if (Redirection.TryDecode(process, code, candidate, sectionBase, out var length, out var target, out var returns) && candidate + length > position)
					{
						if (!Redirection.ResolvesToTrustedImage(process, target))
						{
							return false;
						}

						position = candidate + length;

						// Any padding following a non-returning transfer of control is unreachable, i.e. irrelevant. The code following a call
						// is executed after its return and must thus be verified as well.
						while (!returns && position < code.Length && position < end && IsPadding(code[position]))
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
			/// <summary>
			/// The hashes of all accepted states of the section, each with the ranges of the tolerated redirections it contains.
			/// </summary>
			internal IDictionary<string, IList<(int Start, int End)>> AcceptedStates { get; } = new Dictionary<string, IList<(int, int)>>();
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
		private const int MAX_LENGTH = 23;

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

				// The longest supported sequence (the CLR thunk) has 23 bytes, but a shorter one may be located at the end of a memory region.
				if (!(process.TryRead(target, MAX_LENGTH, out var code) || process.TryRead(target, 16, out code)))
				{
					return false;
				}

				// An intermediate trampoline must pass control on without ever returning. A call would return into the trampoline's own memory,
				// whose subsequent code is not verified here (unlike the code following a call within a system module, see IsTrustedRedirection).
				if (!TryDecode(process, code, 0, target, out _, out target, out var returns) || returns)
				{
					return false;
				}
			}

			return false;
		}

		/// <param name="returns">Indicates whether the transfer of control is a call, i.e. whether the subsequent code is executed as well.</param>
		internal static bool TryDecode(ProcessSnapshot process, byte[] code, int offset, ulong baseAddress, out int length, out ulong target, out bool returns)
		{
			var is64 = IntPtr.Size == 8;
			var address = baseAddress + (ulong) offset;
			var remaining = code.Length - offset;

			length = default;
			target = default;
			returns = default;

			if (remaining < 2)
			{
				return false;
			}

			// jmp rel32 / call rel32
			if ((code[offset] == 0xE9 || code[offset] == 0xE8) && remaining >= 5)
			{
				length = 5;
				returns = code[offset] == 0xE8;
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
				returns = code[offset + prefix + 1] == 0x15;

				// The absolute target may directly follow a jump (jmp [rip + 0]; dq target), in which case it is data and never executed. After
				// a call, however, execution continues at the byte following the instruction, i.e. at the target. Thus the span of a call is
				// never extended and the following bytes are verified as code, while its target is read like any other pointer slot.
				if (is64 && displacement == 0 && !returns && remaining >= prefix + 14)
				{
					length = prefix + 14;
					target = BitConverter.ToUInt64(code, offset + prefix + 6);

					return true;
				}

				return process.TryReadPointer(slot, out target);
			}

			// mov reg, imm64; jmp reg (x64)
			if (is64 && remaining >= 12 && (code[offset] == 0x48 || code[offset] == 0x49) && code[offset + 1] >= 0xB8 && code[offset + 1] <= 0xBF)
			{
				var register = GetRegister(code[offset], code[offset + 1] - 0xB8);
				var value = BitConverter.ToUInt64(code, offset + 2);
				var next = offset + 10;

				// CLR reverse P/Invoke thunk: mov r10, imm64; mov rax, imm64; jmp rax
				if (code[offset] == 0x49 && code[offset + 1] == 0xBA && remaining >= MAX_LENGTH && code[next] == 0x48 && code[next + 1] == 0xB8)
				{
					register = GetRegister(code[next], 0);
					value = BitConverter.ToUInt64(code, next + 2);
					next += 10;
				}

				if (TryDecodeJumpToRegister(code, next, out var jumpLength, out var jumpRegister) && jumpRegister == register)
				{
					length = next - offset + jumpLength;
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

		/// <summary>
		/// Determines the number of a general purpose register, including the extension bit (REX.B) of the given REX prefix.
		/// </summary>
		private static int GetRegister(byte rex, int register)
		{
			return register + ((rex & 0x01) != 0 ? 8 : 0);
		}

		/// <summary>
		/// Decodes <c>[rex] jmp reg</c>, i.e. <c>FF /4</c> with a register operand.
		/// </summary>
		private static bool TryDecodeJumpToRegister(byte[] code, int index, out int length, out int register)
		{
			var rex = index < code.Length && (code[index] & 0xF0) == 0x40 ? code[index] : (byte) 0;
			var opcode = index + (rex != 0 ? 1 : 0);

			length = default;
			register = default;

			if (opcode + 1 < code.Length && code[opcode] == 0xFF && code[opcode + 1] >= 0xE0 && code[opcode + 1] <= 0xE7)
			{
				length = opcode - index + 2;
				register = GetRegister(rex, code[opcode + 1] - 0xE0);

				return true;
			}

			return false;
		}
	}
}
