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
	/// Verifies that a process of SEB does not contain foreign code, i.e. code which has been injected by another application. Such code
	/// could e.g. create user interfaces from within SEB itself (which are thus considered trustworthy by all window and process based
	/// security mechanisms), or install hooks to manipulate or hide from the security mechanisms of SEB.
	///
	/// The verification does not depend on the name of any file, process, window or window class and can thus not be evaded by renaming.
	/// </summary>
	public interface IProcessIntegrityScanner
	{
		/// <summary>
		/// Scans the specified process for foreign code. The process may be the current or another process. Windows are only verified if
		/// they are accessible, i.e. if the caller runs in the same user session as the process. Findings are returned even if parts of
		/// the process could not be observed, which is indicated by <see cref="ScanResult.IsComplete"/>.
		/// </summary>
		ScanResult Scan(int processId, ScanOptions options);
	}
}
