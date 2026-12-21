/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 * 
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;

namespace SafeExamBrowser.Monitoring.Display
{
	/// <summary>
	/// Represents a display which currently is part of the desktop, including the display adapter to which it is connected.
	/// </summary>
	internal class DisplayPath
	{
		/// <summary>
		/// The device instance identifier of the display adapter.
		/// </summary>
		public string Adapter { get; set; }

		/// <summary>
		/// Indicates whether the display adapter is an indirect display adapter, i.e. not a graphics adapter which drives a display itself.
		/// </summary>
		public bool IsIndirect { get; set; }

		/// <summary>
		/// Indicates whether the display is an internal display according to the driver of the display adapter.
		/// </summary>
		public bool IsInternal => Technology == VideoOutputTechnology.DisplayPortEmbedded || Technology == VideoOutputTechnology.Internal;

		/// <summary>
		/// Indicates whether the display is connected via an indirect display adapter which is a USB device (e.g. a docking station). Such a
		/// display is physically connected to the computer and thus always an external display.
		/// </summary>
		public bool IsUsb => IsIndirect && Adapter?.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) == true;

		/// <summary>
		/// Indicates whether the display is a virtual display. That is the case for every display of an indirect display adapter which is not a
		/// USB device, since such an adapter exists in software only, as well as for every display which is declared as virtual by its driver.
		/// </summary>
		public bool IsVirtual => !IsUsb && (IsIndirect || Technology == VideoOutputTechnology.IndirectVirtual);

		/// <summary>
		/// Indicates whether the display is connected wirelessly.
		/// </summary>
		public bool IsWireless => Technology == VideoOutputTechnology.MiraCast;

		/// <summary>
		/// The video output technology of the display as reported by the driver of the display adapter.
		/// </summary>
		public VideoOutputTechnology Technology { get; set; } = VideoOutputTechnology.Uninitialized;
	}
}
