/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SafeExamBrowser.Monitoring.Contracts.Integrity;

namespace SafeExamBrowser.Monitoring.UnitTests.Integrity
{
	[TestClass]
	public class ScanResultTests
	{
		[TestMethod]
		public void MustBeCompleteWithoutOmissions()
		{
			var sut = new ScanResult(new IntegrityFinding[0]);

			Assert.IsTrue(sut.IsComplete);
			Assert.AreEqual(0, sut.Findings.Count);
			Assert.AreEqual(0, sut.Omissions.Count);
		}

		[TestMethod]
		public void MustBeIncompleteWithOmissions()
		{
			var sut = new ScanResult(new IntegrityFinding[0], new[] { "threads could not be enumerated" });

			Assert.IsFalse(sut.IsComplete);
			Assert.AreEqual("threads could not be enumerated", sut.Omissions.Single());
		}

		[TestMethod]
		public void MustPreserveFindingsOfIncompleteScan()
		{
			var finding = new IntegrityFinding(IntegrityFindingType.UntrustedModule, "Injected module");
			var sut = new ScanResult(new[] { finding }, new[] { "threads could not be enumerated" });

			Assert.IsFalse(sut.IsComplete);
			Assert.AreSame(finding, sut.Findings.Single());
		}

		[TestMethod]
		public void MustTreatNullAsEmpty()
		{
			var sut = new ScanResult(null, null);

			Assert.IsTrue(sut.IsComplete);
			Assert.AreEqual(0, sut.Findings.Count);
		}

		[TestMethod]
		public void MustNotBeAffectedByChangesOfTheSourceCollections()
		{
			var findings = new[] { new IntegrityFinding(IntegrityFindingType.HiddenImage, "Hidden image") }.ToList();
			var omissions = new[] { "omitted" }.ToList();
			var sut = new ScanResult(findings, omissions);

			findings.Clear();
			omissions.Clear();

			Assert.AreEqual(1, sut.Findings.Count);
			Assert.IsFalse(sut.IsComplete);
		}
	}
}
