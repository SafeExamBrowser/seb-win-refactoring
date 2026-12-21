/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 * 
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Runtime.InteropServices;

namespace SafeExamBrowser.WindowsApi.Types
{
	/// <remarks>
	/// See https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_path_target_info.
	/// </remarks>
	[StructLayout(LayoutKind.Sequential)]
	internal struct DISPLAYCONFIG_PATH_TARGET_INFO
	{
		/// <summary>
		/// The identifier of the display adapter to which the target (i.e. the display) is connected.
		/// </summary>
		internal LUID adapterId;
		internal uint id;
		internal uint modeInfoIdx;

		/// <summary>
		/// The connector type of the target, see
		/// https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ne-wingdi-displayconfig_video_output_technology.
		/// </summary>
		internal uint outputTechnology;
		internal uint rotation;
		internal uint scaling;
		internal DISPLAYCONFIG_RATIONAL refreshRate;
		internal uint scanLineOrdering;

		/// <summary>
		/// Native type is <c>BOOL</c>, declared as integer in order to keep the structure blittable.
		/// </summary>
		internal int targetAvailable;
		internal uint statusFlags;
	}
}
