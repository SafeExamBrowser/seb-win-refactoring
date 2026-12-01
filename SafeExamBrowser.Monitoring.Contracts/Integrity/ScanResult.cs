/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Collections.Generic;
using System.Linq;

namespace SafeExamBrowser.Monitoring.Contracts.Integrity
{
	/// <summary>
	/// The outcome of a scan by the <see cref="IProcessIntegrityScanner"/>. A scan which found nothing is only a clean result if it has
	/// also been <see cref="IsComplete">complete</see>: findings of an incomplete scan are still valid, but the absence of findings is not.
	/// </summary>
	public class ScanResult
	{
		/// <summary>
		/// The foreign code which has been detected. Findings are preserved even if the scan could not be completed.
		/// </summary>
		public IList<IntegrityFinding> Findings { get; }

		/// <summary>
		/// Indicates whether everything which is subject to the verification could be observed. This is not the case if e.g. the threads or
		/// the modules of the process could not be enumerated.
		/// </summary>
		public bool IsComplete => !Omissions.Any();

		/// <summary>
		/// Describes what could not be observed during the scan.
		/// </summary>
		public IList<string> Omissions { get; }

		public ScanResult(IEnumerable<IntegrityFinding> findings, IEnumerable<string> omissions = default)
		{
			Findings = (findings ?? Enumerable.Empty<IntegrityFinding>()).ToList();
			Omissions = (omissions ?? Enumerable.Empty<string>()).ToList();
		}
	}
}
