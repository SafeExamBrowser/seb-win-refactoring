/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SafeExamBrowser.Monitoring.Integrity;

namespace SafeExamBrowser.Monitoring.UnitTests.Integrity
{
	[TestClass]
	public class RedirectionTests
	{
		private const ulong BASE = 0x7FF600001000;

		private static void Require64Bit()
		{
			if (!Environment.Is64BitProcess)
			{
				Assert.Inconclusive("This instruction sequence is only decoded by a 64-bit process.");
			}
		}

		private static void Require32Bit()
		{
			if (Environment.Is64BitProcess)
			{
				Assert.Inconclusive("This instruction sequence is only decoded by a 32-bit process.");
			}
		}

		private static byte[] Concat(params byte[][] parts)
		{
			var result = new List<byte>();

			foreach (var part in parts)
			{
				result.AddRange(part);
			}

			return result.ToArray();
		}

		[TestMethod]
		public void MustDecodeRelativeJump()
		{
			var code = Concat(new byte[] { 0x90, 0x90, 0xE9 }, BitConverter.GetBytes(0x100), new byte[] { 0x90 });

			Assert.IsTrue(Redirection.TryDecode(null, code, 2, BASE, out var length, out var target, out var returns));
			Assert.AreEqual(5, length);
			Assert.AreEqual(BASE + 2 + 5 + 0x100, target);
			Assert.IsFalse(returns);
		}

		[TestMethod]
		public void MustDecodeRelativeJumpBackwards()
		{
			var code = Concat(new byte[] { 0xE9 }, BitConverter.GetBytes(-0x10));

			Assert.IsTrue(Redirection.TryDecode(null, code, 0, BASE, out var length, out var target, out _));
			Assert.AreEqual(5, length);
			Assert.AreEqual(BASE + 5 - 0x10, target);
		}

		[TestMethod]
		public void MustDecodeRelativeCallAsReturning()
		{
			var code = Concat(new byte[] { 0xE8 }, BitConverter.GetBytes(0x20));

			Assert.IsTrue(Redirection.TryDecode(null, code, 0, BASE, out var length, out var target, out var returns));
			Assert.AreEqual(5, length);
			Assert.AreEqual(BASE + 5 + 0x20, target);
			Assert.IsTrue(returns);
		}

		[TestMethod]
		public void MustNotDecodeTruncatedOrUnknownSequences()
		{
			Assert.IsFalse(Redirection.TryDecode(null, new byte[] { 0xE9, 0x00, 0x00 }, 0, BASE, out _, out _, out _), "truncated jump");
			Assert.IsFalse(Redirection.TryDecode(null, new byte[] { 0x90 }, 0, BASE, out _, out _, out _), "single byte");
			Assert.IsFalse(Redirection.TryDecode(null, new byte[] { 0x90, 0x90, 0x90, 0x90, 0x90, 0x90, 0x90, 0x90 }, 0, BASE, out _, out _, out _), "no transfer of control");
			Assert.IsFalse(Redirection.TryDecode(null, new byte[] { 0x90, 0x90, 0xE9 }, 2, BASE, out _, out _, out _), "offset at the end of the code");
		}

		[TestMethod]
		public void MustDecodeJumpWithInlineTarget()
		{
			Require64Bit();

			var code = Concat(new byte[] { 0xFF, 0x25, 0, 0, 0, 0 }, BitConverter.GetBytes(0x7FF612345678UL));

			Assert.IsTrue(Redirection.TryDecode(null, code, 0, BASE, out var length, out var target, out var returns));
			Assert.AreEqual(14, length);
			Assert.AreEqual(0x7FF612345678UL, target);
			Assert.IsFalse(returns);
		}

		[TestMethod]
		public void MustDecodeJumpWithRexPrefixAndInlineTarget()
		{
			Require64Bit();

			var code = Concat(new byte[] { 0x48, 0xFF, 0x25, 0, 0, 0, 0 }, BitConverter.GetBytes(0x7FF612345678UL));

			Assert.IsTrue(Redirection.TryDecode(null, code, 0, BASE, out var length, out var target, out var returns));
			Assert.AreEqual(15, length);
			Assert.AreEqual(0x7FF612345678UL, target);
			Assert.IsFalse(returns);
		}

		[TestMethod]
		public void MustDecodeMoveAndJumpToRegister()
		{
			Require64Bit();

			var code = Concat(new byte[] { 0x48, 0xB8 }, BitConverter.GetBytes(0x7FF612345678UL), new byte[] { 0xFF, 0xE0 });

			Assert.IsTrue(Redirection.TryDecode(null, code, 0, BASE, out var length, out var target, out var returns));
			Assert.AreEqual(12, length);
			Assert.AreEqual(0x7FF612345678UL, target);
			Assert.IsFalse(returns);
		}

		[TestMethod]
		public void MustDecodeMoveAndJumpToExtendedRegister()
		{
			Require64Bit();

			// mov r10, imm64; jmp r10
			var code = Concat(new byte[] { 0x49, 0xBA }, BitConverter.GetBytes(0x7FF612345678UL), new byte[] { 0x41, 0xFF, 0xE2 });

			Assert.IsTrue(Redirection.TryDecode(null, code, 0, BASE, out var length, out var target, out _));
			Assert.AreEqual(13, length);
			Assert.AreEqual(0x7FF612345678UL, target);
		}

		[TestMethod]
		public void MustNotDecodeMoveAndJumpToOtherRegister()
		{
			Require64Bit();

			// mov rax, imm64; jmp rcx
			var code = Concat(new byte[] { 0x48, 0xB8 }, BitConverter.GetBytes(0x7FF612345678UL), new byte[] { 0xFF, 0xE1 });

			Assert.IsFalse(Redirection.TryDecode(null, code, 0, BASE, out _, out _, out _));
		}

		[TestMethod]
		public void MustDecodeReversePInvokeThunkOfTheRuntime()
		{
			Require64Bit();

			// mov r10, imm64 (context); mov rax, imm64 (target); jmp rax
			var code = Concat(new byte[] { 0x49, 0xBA }, BitConverter.GetBytes(0x1111111111111111UL), new byte[] { 0x48, 0xB8 }, BitConverter.GetBytes(0x7FF612345678UL), new byte[] { 0xFF, 0xE0, 0x90 });

			Assert.IsTrue(Redirection.TryDecode(null, code, 0, BASE, out var length, out var target, out var returns));
			Assert.AreEqual(22, length);
			Assert.AreEqual(0x7FF612345678UL, target);
			Assert.IsFalse(returns);
		}

		[TestMethod]
		public void MustDecodePushAndReturn()
		{
			var code = Concat(new byte[] { 0x68 }, BitConverter.GetBytes(0x12345678), new byte[] { 0xC3 });

			Assert.IsTrue(Redirection.TryDecode(null, code, 0, BASE, out var length, out var target, out var returns));
			Assert.AreEqual(6, length);
			Assert.AreEqual(0x12345678UL, target);
			Assert.IsFalse(returns);
		}

		[TestMethod]
		public void MustDecodeMoveAndJumpOfThe32BitRuntime()
		{
			Require32Bit();

			var code = Concat(new byte[] { 0xB8 }, BitConverter.GetBytes(0x12345678), new byte[] { 0xFF, 0xE0 });

			Assert.IsTrue(Redirection.TryDecode(null, code, 0, 0x1000, out var length, out var target, out var returns));
			Assert.AreEqual(7, length);
			Assert.AreEqual(0x12345678UL, target);
			Assert.IsFalse(returns);
		}

		[TestMethod]
		public void MustDecodeMoveAndRelativeJumpOfThe32BitRuntime()
		{
			Require32Bit();

			var code = Concat(new byte[] { 0xB8 }, BitConverter.GetBytes(0x12345678), new byte[] { 0xE9 }, BitConverter.GetBytes(0x100));

			Assert.IsTrue(Redirection.TryDecode(null, code, 0, 0x1000, out var length, out var target, out _));
			Assert.AreEqual(10, length);
			Assert.AreEqual(0x1000UL + 10 + 0x100, target);
		}
	}
}
