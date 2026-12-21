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
	/// See https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_path_info.
	/// </remarks>
	[StructLayout(LayoutKind.Sequential)]
	internal struct DISPLAYCONFIG_PATH_INFO
	{
		internal DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
		internal DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
		internal uint flags;
	}
}
