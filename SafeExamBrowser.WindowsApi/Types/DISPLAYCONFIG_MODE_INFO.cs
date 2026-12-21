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
	/// See https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_mode_info.
	/// </remarks>
	[StructLayout(LayoutKind.Sequential)]
	internal struct DISPLAYCONFIG_MODE_INFO
	{
		internal uint infoType;
		internal uint id;
		internal LUID adapterId;

		/// <summary>
		/// Native type is a union of <c>DISPLAYCONFIG_TARGET_MODE</c>, <c>DISPLAYCONFIG_SOURCE_MODE</c> and <c>DISPLAYCONFIG_DESKTOP_IMAGE_INFO</c>
		/// with a size of 48 bytes and an alignment of 8 bytes. Its content is currently not used.
		/// </summary>
		internal ulong mode0;
		internal ulong mode1;
		internal ulong mode2;
		internal ulong mode3;
		internal ulong mode4;
		internal ulong mode5;
	}
}
