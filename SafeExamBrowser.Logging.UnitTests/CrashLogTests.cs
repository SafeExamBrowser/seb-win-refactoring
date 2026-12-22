/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using SafeExamBrowser.Configuration.Contracts;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.SystemComponents.Contracts;

namespace SafeExamBrowser.Logging.UnitTests
{
	[TestClass]
	public class CrashLogTests
	{
		[TestMethod]
		public void Set_MustCreateDirectoryBeforeSaving()
		{
			var appConfig = new AppConfig { TemporaryDirectory = Path.Combine(Path.GetTempPath(), "SafeExamBrowser", "Temp") };
			var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
			var path = Path.Combine(appConfig.TemporaryDirectory, "CrashLog.txt");
			var sequence = new MockSequence();
			var sut = new CrashLog(appConfig, fileSystem.Object, Mock.Of<ILogger>());

			fileSystem.InSequence(sequence).Setup(f => f.CreateDirectory(appConfig.TemporaryDirectory));
			fileSystem.InSequence(sequence).Setup(f => f.Save("first.log" + Environment.NewLine + "second.log", path));

			sut.Set("first.log", "second.log");

			fileSystem.Verify(f => f.Save(It.IsAny<string>(), path), Times.Once);
		}

		[TestMethod]
		public void Set_MustPropagateDirectoryCreationFailure()
		{
			var appConfig = new AppConfig { TemporaryDirectory = Path.Combine(Path.GetTempPath(), "SafeExamBrowser", "Temp") };
			var fileSystem = new Mock<IFileSystem>();
			var sut = new CrashLog(appConfig, fileSystem.Object, Mock.Of<ILogger>());

			fileSystem.Setup(f => f.CreateDirectory(appConfig.TemporaryDirectory)).Throws<UnauthorizedAccessException>();

			Assert.ThrowsExactly<UnauthorizedAccessException>(() => sut.Set("first.log"));

			fileSystem.Verify(f => f.Save(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
		}
	}
}
