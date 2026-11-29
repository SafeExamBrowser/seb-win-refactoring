/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;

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
		/// Scans the specified process for foreign code. Window-related checks are only performed if the process is the current process,
		/// in which case <paramref name="isManagedWindow"/> (if specified) is used to identify windows created by the .NET runtime of SEB.
		/// </summary>
		IList<IntegrityFinding> Scan(int processId, Func<IntPtr, bool> isManagedWindow = default);
	}
}
