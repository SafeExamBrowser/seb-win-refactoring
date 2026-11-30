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
	/// Defines the options for a scan by the <see cref="IProcessIntegrityScanner"/>.
	/// </summary>
	public class ScanOptions
	{
		/// <summary>
		/// Determines whether modules signed by a publisher other than Microsoft or one of the <see cref="TrustedPublishers"/> are reported
		/// as violation. If not set, such modules are only logged.
		/// </summary>
		public bool BlockUntrustedPublishers { get; set; }

		/// <summary>
		/// An optional callback to identify windows created by the user interface framework of the current process.
		/// </summary>
		public Func<IntPtr, bool> IsManagedWindow { get; set; }

		/// <summary>
		/// The publishers whose code signature is trusted in addition to Microsoft. An entry matches the common name or organization of the
		/// signing certificate, or its thumbprint.
		/// </summary>
		public IEnumerable<string> TrustedPublishers { get; set; } = new List<string>();
	}
}
