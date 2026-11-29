/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 * 
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using SafeExamBrowser.Client.Contracts;
using SafeExamBrowser.Client.Responsibilities;
using SafeExamBrowser.I18n.Contracts;
using SafeExamBrowser.Integrity.Contracts;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Monitoring.Contracts;
using SafeExamBrowser.Monitoring.Contracts.Integrity;

namespace SafeExamBrowser.Client.UnitTests.Responsibilities
{
	[TestClass]
	public class IntegrityResponsibilityTests
	{
		private Mock<IText> text;
		private Mock<IIntegrityModule> integrityModule;

		[TestInitialize]
		public void Initialize()
		{
			var context = new ClientContext();
			var coordinator = new Mock<ICoordinator>();
			var logger = new Mock<ILogger>();
			var monitor = new Mock<ISuspensionMonitor>();
			var valid = true;

			text = new Mock<IText>();
			integrityModule = new Mock<IIntegrityModule>();

			integrityModule.Setup(m => m.TryVerifySessionIntegrity(It.IsAny<string>(), out valid)).Returns(true);

			var scanner = new Mock<IProcessIntegrityScanner>();
			var sut = new IntegrityResponsibility(context, coordinator.Object, 0, logger.Object, scanner.Object, 0, monitor.Object, text.Object);
		}
	}
}
