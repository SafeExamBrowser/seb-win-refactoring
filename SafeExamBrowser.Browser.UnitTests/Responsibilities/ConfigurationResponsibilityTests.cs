/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 * 
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using CefSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using SafeExamBrowser.Browser;
using SafeExamBrowser.Browser.Responsibilities;
using SafeExamBrowser.Browser.Responsibilities.Browser;
using SafeExamBrowser.Configuration.Contracts;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Settings.Browser;
using SafeExamBrowser.Settings.Logging;

namespace SafeExamBrowser.Browser.UnitTests.Responsibilities
{
	[TestClass]
	public class ConfigurationResponsibilityTests
	{
		private ConfigurationResponsibility sut;

		[TestInitialize]
		public void Initialize()
		{
			var logger = new Mock<IModuleLogger>();
			logger.SetupGet(l => l.LogLevel).Returns(LogLevel.Info);

			var context = new BrowserApplicationContext
			{
				AppConfig = new AppConfig
			{
					BrowserCachePath = @"C:\Cache",
					BrowserLogFilePath = @"C:\Log.txt",
					ProgramInformationalVersion = "3.0.0"
				},
				Logger = logger.Object,
				Settings = new global::SafeExamBrowser.Settings.Browser.BrowserSettings()
			};

			sut = new ConfigurationResponsibility(context);
		}

		[TestMethod]
		public void MustDisableWgcScreenCapturer()
		{
			var result = sut.TryAssume<CefSettingsBase>(BrowserTask.InitializeBrowserConfiguration, out var settings);

			Assert.IsTrue(result);
			Assert.IsTrue(settings.CefCommandLineArgs.ContainsKey("disable-features"));
			Assert.AreEqual("AllowWgcScreenCapturer", settings.CefCommandLineArgs["disable-features"]);
		}
	}
}
