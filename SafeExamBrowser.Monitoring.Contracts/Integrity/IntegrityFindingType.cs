/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

namespace SafeExamBrowser.Monitoring.Contracts.Integrity
{
	/// <summary>
	/// Defines all types of foreign code which can be detected by an <see cref="IProcessIntegrityScanner"/>.
	/// </summary>
	public enum IntegrityFindingType
	{
		/// <summary>
		/// The code of a system module has been modified to redirect execution to foreign code (e.g. an inline hook or a hijacked control
		/// flow guard dispatch routine), or has been modified in any way which is not a redirection to a trusted module.
		/// </summary>
		CodePatch,

		/// <summary>
		/// A thread has been started at an address which does not belong to a trusted module (e.g. injected shellcode or a thread created
		/// by an injected library).
		/// </summary>
		ForeignThread,

		/// <summary>
		/// A top-level window has been created by foreign code, i.e. its window procedure, window class or thread do not belong to SEB.
		/// </summary>
		ForeignWindow,

		/// <summary>
		/// An executable image has been mapped into the process without being registered with the loader (e.g. via manual mapping), and
		/// its backing file is not trusted or not available.
		/// </summary>
		HiddenImage,

		/// <summary>
		/// A module has been loaded whose file is neither part of SEB or the operating system, nor signed with a valid code signature.
		/// </summary>
		UntrustedModule
	}
}
