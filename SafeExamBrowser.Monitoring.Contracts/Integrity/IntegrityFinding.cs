/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;

namespace SafeExamBrowser.Monitoring.Contracts.Integrity
{
	/// <summary>
	/// A piece of foreign code detected by an <see cref="IProcessIntegrityScanner"/>.
	/// </summary>
	public class IntegrityFinding
	{
		/// <summary>
		/// A human-readable description of the finding, intended for logging purposes.
		/// </summary>
		public string Description { get; }

		/// <summary>
		/// The handle of the affected window, if the finding is of type <see cref="IntegrityFindingType.ForeignWindow"/>.
		/// </summary>
		public IntPtr Window { get; }

		/// <summary>
		/// The type of the finding.
		/// </summary>
		public IntegrityFindingType Type { get; }

		public IntegrityFinding(IntegrityFindingType type, string description, IntPtr window = default)
		{
			Description = description;
			Type = type;
			Window = window;
		}

		public override string ToString()
		{
			return $"{Type}: {Description}";
		}
	}
}
