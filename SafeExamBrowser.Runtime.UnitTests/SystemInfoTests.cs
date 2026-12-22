/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SafeExamBrowser.SystemComponents;

namespace SafeExamBrowser.Runtime.UnitTests
{
	[TestClass]
	public class SystemInfoTests
	{
		[TestMethod]
		public void GetMacAddress_MustReturnEmptyStringWhenNoAdapterIsFound()
		{
			Assert.AreEqual(string.Empty, SystemInfo.GetMacAddress(Array.Empty<string>()));
		}

		[TestMethod]
		[DataRow((string) null)]
		[DataRow("")]
		[DataRow("   ")]
		public void GetMacAddress_MustReturnEmptyStringWhenAddressIsUnavailable(string address)
		{
			Assert.AreEqual(string.Empty, SystemInfo.GetMacAddress(new[] { address }));
		}

		[TestMethod]
		public void GetMacAddress_MustNormalizeTheFirstAddress()
		{
			var addresses = new[] { "aB:cd:EF:12:34:56", "12:34:56:78:90:AB" };

			Assert.AreEqual("ABCDEF123456", SystemInfo.GetMacAddress(addresses));
		}

		[TestMethod]
		public void GetMacAddress_MustPreserveAnActualAllZeroAddress()
		{
			Assert.AreEqual("000000000000", SystemInfo.GetMacAddress(new[] { "00:00:00:00:00:00" }));
		}
	}
}
