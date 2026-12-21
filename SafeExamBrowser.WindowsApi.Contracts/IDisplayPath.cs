/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 * 
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

namespace SafeExamBrowser.WindowsApi.Contracts
{
	/// <summary>
	/// Represents an active display path, i.e. a display which currently is part of the desktop.
	/// </summary>
	public interface IDisplayPath
	{
		/// <summary>
		/// The device interface path of the display adapter to which the display is connected.
		/// </summary>
		string AdapterPath { get; }

		/// <summary>
		/// The video output technology of the display as reported by the driver of its display adapter.
		/// </summary>
		uint OutputTechnology { get; }
	}
}
