/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 * 
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Monitoring.Display;
using SafeExamBrowser.Settings.Monitoring;
using SafeExamBrowser.SystemComponents.Contracts;
using SafeExamBrowser.SystemComponents.Contracts.Registry;
using SafeExamBrowser.WindowsApi.Contracts;

namespace SafeExamBrowser.Monitoring.UnitTests.Display
{
	[TestClass]
	public class DisplayMonitorTests
	{
		private const string GRAPHICS_ADAPTER = @"PCI\VEN_8086&DEV_9A49&SUBSYS_22B817AA&REV_01\3&11583659&0&10";
		private const string INDIRECT_FILTER = "IndirectKmd";
		private const string INTERFACE_CLASS = "{5b45201d-f2f2-4f3b-85bb-30ff1f953599}";
		private const string ROOT_ADAPTER = @"ROOT\DISPLAY\0000";
		private const string SOFTWARE_ADAPTER = @"SWD\{1BAAD4AC-CD9D-4207-B4FF-C4F160604B13}\0000";
		private const string USB_ADAPTER = @"USB\VID_17E9&PID_4301&MI_01\7&2B3C4D5E&0&0001";

		private Mock<INativeMethods> nativeMethods;
		private IList<IDisplayPath> paths;
		private Mock<IRegistry> registry;
		private TestableDisplayRepository repository;
		private DisplaySettings settings;

		private DisplayMonitor sut;

		[TestInitialize]
		public void Initialize()
		{
			nativeMethods = new Mock<INativeMethods>();
			paths = new List<IDisplayPath>();
			registry = new Mock<IRegistry>();
			repository = new TestableDisplayRepository(Mock.Of<ILogger>(), nativeMethods.Object, registry.Object);
			settings = new DisplaySettings { AllowedDisplays = 1 };

			nativeMethods.Setup(n => n.GetActiveDisplayPaths()).Returns(paths);

			sut = new DisplayMonitor(Mock.Of<ILogger>(), nativeMethods.Object, repository, Mock.Of<ISystemInfo>());
		}

		[TestMethod]
		public void ValidateConfiguration_MustAllowInternalDisplay()
		{
			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
			Assert.AreEqual(1, result.InternalDisplays);
			Assert.AreEqual(0, result.ExternalDisplays);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustAllowExternalDisplayIfNotRestrictedToInternal()
		{
			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.HDMI);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
			Assert.AreEqual(0, result.InternalDisplays);
			Assert.AreEqual(1, result.ExternalDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectExternalDisplayIfRestrictedToInternal()
		{
			settings.AllowedDisplays = 2;
			settings.InternalDisplayOnly = true;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.DisplayPortEmbedded);
			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.DisplayPortExternal);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.InternalDisplays);
			Assert.AreEqual(1, result.ExternalDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustAllowAsManyDisplaysAsConfigured()
		{
			settings.AllowedDisplays = 2;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.HDMI);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
			Assert.AreEqual(1, result.InternalDisplays);
			Assert.AreEqual(1, result.ExternalDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectMoreDisplaysThanConfigured()
		{
			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.HDMI);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.InternalDisplays);
			Assert.AreEqual(1, result.ExternalDisplays);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustIgnoreInactiveDisplays()
		{
			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			repository.AddDisplay(VideoOutputTechnology.HDMI, false);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
			Assert.AreEqual(1, result.InternalDisplays);
			Assert.AreEqual(0, result.ExternalDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustTreatDisplayWithoutConnectionInformationAsExternal()
		{
			AddPath(GRAPHICS_ADAPTER, VideoOutputTechnology.HDMI);
			repository.AddDisplay(VideoOutputTechnology.Uninitialized, true);

			var allowed = sut.ValidateConfiguration(settings);

			settings.InternalDisplayOnly = true;

			var rejected = sut.ValidateConfiguration(settings);

			Assert.IsTrue(allowed.IsAllowed);
			Assert.AreEqual(0, allowed.InternalDisplays);
			Assert.AreEqual(1, allowed.ExternalDisplays);
			Assert.IsFalse(rejected.IsAllowed);
		}

		[TestMethod]
		public void ValidateConfiguration_MustOnlyTreatEmbeddedTechnologiesAsInternal()
		{
			settings.InternalDisplayOnly = true;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.LVDS);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(0, result.InternalDisplays);
			Assert.AreEqual(1, result.ExternalDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectIfDisplaysCannotBeLoaded()
		{
			AddPath(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			repository.HasDisplays = false;

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
		}

		[TestMethod]
		public void ValidateConfiguration_MustAllowIfDisplaysCannotBeLoadedAndErrorsAreIgnored()
		{
			settings.IgnoreError = true;

			AddPath(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			repository.HasDisplays = false;

			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectMoreActivePathsThanDisplaysConfigured()
		{
			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(GRAPHICS_ADAPTER, VideoOutputTechnology.HDMI);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.InternalDisplays);
			Assert.AreEqual(1, result.ExternalDisplays);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustAllowAsManyActivePathsAsDisplaysConfigured()
		{
			settings.AllowedDisplays = 2;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(GRAPHICS_ADAPTER, VideoOutputTechnology.HDMI);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
			Assert.AreEqual(1, result.InternalDisplays);
			Assert.AreEqual(1, result.ExternalDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustDetermineCountsFromActivePathsIfDisplaysAreUnknown()
		{
			settings.AllowedDisplays = 3;

			AddPath(GRAPHICS_ADAPTER, VideoOutputTechnology.DisplayPortEmbedded);
			AddPath(GRAPHICS_ADAPTER, VideoOutputTechnology.HDMI);
			AddPath(USB_ADAPTER, VideoOutputTechnology.DisplayPortExternal, INDIRECT_FILTER);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
			Assert.AreEqual(1, result.InternalDisplays);
			Assert.AreEqual(2, result.ExternalDisplays);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustNotDetermineCountsFromActivePathsIfDisplaysAreKnown()
		{
			settings.AllowedDisplays = 2;

			AddPath(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			repository.AddDisplay(VideoOutputTechnology.HDMI, true);
			repository.AddDisplay(VideoOutputTechnology.HDMI, true);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
			Assert.AreEqual(0, result.InternalDisplays);
			Assert.AreEqual(2, result.ExternalDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustAllowIfThereAreNoActivePaths()
		{
			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
			Assert.AreEqual(0, result.InternalDisplays);
			Assert.AreEqual(0, result.ExternalDisplays);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectWirelessDisplay()
		{
			settings.AllowedDisplays = 2;
			settings.IgnoreError = true;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.MiraCast);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectDisplayDeclaredAsVirtual()
		{
			settings.AllowedDisplays = 2;
			settings.IgnoreError = true;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(GRAPHICS_ADAPTER, VideoOutputTechnology.IndirectVirtual);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectDisplayOfSoftwareAdapter()
		{
			settings.AllowedDisplays = 2;
			settings.IgnoreError = true;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(SOFTWARE_ADAPTER, VideoOutputTechnology.HDMI, INDIRECT_FILTER);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectDisplayOfRootAdapter()
		{
			settings.AllowedDisplays = 2;
			settings.IgnoreError = true;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(ROOT_ADAPTER, VideoOutputTechnology.HDMI, INDIRECT_FILTER);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectDisplayOfIndirectAdapterWhichIsNoUsbDevice()
		{
			settings.AllowedDisplays = 3;
			settings.IgnoreError = true;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(@"PCI\VEN_5853&DEV_1003\3&267A616A&0&18", VideoOutputTechnology.IndirectWired, INDIRECT_FILTER);
			AddPath(@"USBDISPLAY\VID_17E9&PID_4301\0000", VideoOutputTechnology.IndirectWired, INDIRECT_FILTER);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(2, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectVirtualDisplayAsOnlyActiveDisplay()
		{
			AddPath(SOFTWARE_ADAPTER, VideoOutputTechnology.Internal, INDIRECT_FILTER);
			repository.AddDisplay(VideoOutputTechnology.Internal, false);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustCountVirtualDisplays()
		{
			settings.AllowedDisplays = 5;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(GRAPHICS_ADAPTER, VideoOutputTechnology.MiraCast);
			AddPath(SOFTWARE_ADAPTER, VideoOutputTechnology.HDMI, INDIRECT_FILTER);
			AddPath(USB_ADAPTER, VideoOutputTechnology.HDMI, INDIRECT_FILTER);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(2, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustTreatDisplayOfUsbAdapterAsExternal()
		{
			settings.AllowedDisplays = 2;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(USB_ADAPTER, VideoOutputTechnology.IndirectWired, INDIRECT_FILTER);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
			Assert.AreEqual(1, result.InternalDisplays);
			Assert.AreEqual(1, result.ExternalDisplays);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustTreatDisplayOfUsbAdapterAsExternalRegardlessOfTechnology()
		{
			settings.AllowedDisplays = 2;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(USB_ADAPTER, VideoOutputTechnology.IndirectVirtual, INDIRECT_FILTER);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustOnlyTreatIndirectUsbAdapterAsExternalRegardlessOfTechnology()
		{
			settings.AllowedDisplays = 2;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(USB_ADAPTER, VideoOutputTechnology.IndirectVirtual);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectDisplayOfUsbAdapterIfTooManyDisplays()
		{
			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(USB_ADAPTER, VideoOutputTechnology.HDMI, INDIRECT_FILTER);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.InternalDisplays);
			Assert.AreEqual(1, result.ExternalDisplays);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectDisplayOfUsbAdapterIfRestrictedToInternal()
		{
			settings.InternalDisplayOnly = true;

			AddPath(USB_ADAPTER, VideoOutputTechnology.HDMI, INDIRECT_FILTER);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustNotTreatAdapterWithOtherFilterAsIndirect()
		{
			AddDisplay(ROOT_ADAPTER, VideoOutputTechnology.HDMI, "OtherFilter");

			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustIgnoreCasingOfAdapterAndFilter()
		{
			settings.AllowedDisplays = 3;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(USB_ADAPTER.ToLowerInvariant(), VideoOutputTechnology.HDMI, INDIRECT_FILTER.ToUpperInvariant());
			AddPath(SOFTWARE_ADAPTER.ToLowerInvariant(), VideoOutputTechnology.HDMI, "OtherFilter", INDIRECT_FILTER.ToLowerInvariant());

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustDetermineAdapterFromDeviceInterfacePath()
		{
			var graphics = Key(GRAPHICS_ADAPTER);
			var names = default(IEnumerable<string>);
			var virtualMachine = Key(@"VMBUS\{da0a7802-e377-4aac-8e77-0558eb1073f8}\{5620e0c7-8062-4dce-aeb7-520c7ef76171}");
			var withSeparator = Key(@"ROOT\DISPLAY\00#01");

			settings.AllowedDisplays = 3;

			AddPath(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(@"VMBUS\{da0a7802-e377-4aac-8e77-0558eb1073f8}\{5620e0c7-8062-4dce-aeb7-520c7ef76171}", VideoOutputTechnology.Other);
			AddPath(@"ROOT\DISPLAY\00#01", VideoOutputTechnology.HDMI);

			var result = sut.ValidateConfiguration(settings);

			registry.Verify(r => r.TryGetNames(graphics, out names), Times.Once);
			registry.Verify(r => r.TryGetNames(virtualMachine, out names), Times.Once);
			registry.Verify(r => r.TryGetNames(withSeparator, out names), Times.Once);

			Assert.IsTrue(result.IsAllowed);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectIfPathsCannotBeQueried()
		{
			nativeMethods.Setup(n => n.GetActiveDisplayPaths()).Throws(new Win32Exception(5));
			repository.AddDisplay(VideoOutputTechnology.Internal, true);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.InternalDisplays);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustAllowIfPathsCannotBeQueriedAndErrorsAreIgnored()
		{
			settings.IgnoreError = true;

			nativeMethods.Setup(n => n.GetActiveDisplayPaths()).Throws(new Win32Exception(5));
			repository.AddDisplay(VideoOutputTechnology.Internal, true);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
		}

		[TestMethod]
		public void ValidateConfiguration_MustNotFailIfQueryOfPathsThrowsUnexpectedException()
		{
			nativeMethods.Setup(n => n.GetActiveDisplayPaths()).Throws(new EntryPointNotFoundException());
			repository.AddDisplay(VideoOutputTechnology.Internal, true);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectIfAdapterCannotBeDetermined()
		{
			var invalid = new Mock<IDisplayPath>();
			var malformed = new[]
			{
				string.Empty,
				@"\\.\DISPLAY1",
				$@"\\?\ROOT#DISPLAY#{INTERFACE_CLASS}",
				$@"\\?\ROOT##0000#{INTERFACE_CLASS}",
				@"\\?\ROOT#DISPLAY#0000#0001"
			};

			invalid.SetupGet(p => p.OutputTechnology).Returns((uint) VideoOutputTechnology.Internal);
			paths.Add(invalid.Object);
			repository.AddDisplay(VideoOutputTechnology.Internal, true);

			foreach (var path in malformed)
			{
				invalid.SetupGet(p => p.AdapterPath).Returns(path);

				var result = sut.ValidateConfiguration(settings);

				Assert.IsFalse(result.IsAllowed);
				Assert.AreEqual(0, result.VirtualDisplays);
			}

			registry.VerifyNoOtherCalls();
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectIfAdapterIsMissing()
		{
			var missing = new Mock<IDisplayPath>();

			missing.SetupGet(p => p.AdapterPath).Returns(default(string));
			missing.SetupGet(p => p.OutputTechnology).Returns((uint) VideoOutputTechnology.Internal);
			paths.Add(missing.Object);
			repository.AddDisplay(VideoOutputTechnology.Internal, true);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectIfAdapterCannotBeRead()
		{
			var names = default(IEnumerable<string>);

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			registry.Setup(r => r.TryGetNames(Key(GRAPHICS_ADAPTER), out names)).Returns(false);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectIfFiltersOfAdapterCannotBeRead()
		{
			var value = default(object);

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal, INDIRECT_FILTER);
			registry.Setup(r => r.TryRead(Key(GRAPHICS_ADAPTER), RegistryValue.MachineHive.Devices_UpperFilters_Name, out value)).Returns(false);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustAllowIfAdapterCannotBeDeterminedAndErrorsAreIgnored()
		{
			var names = default(IEnumerable<string>);

			settings.IgnoreError = true;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			registry.Setup(r => r.TryGetNames(Key(GRAPHICS_ADAPTER), out names)).Returns(false);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsTrue(result.IsAllowed);
		}

		[TestMethod]
		public void ValidateConfiguration_MustRejectVirtualDisplayEvenIfErrorsAreIgnored()
		{
			var names = default(IEnumerable<string>);

			settings.AllowedDisplays = 2;
			settings.IgnoreError = true;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(SOFTWARE_ADAPTER, VideoOutputTechnology.HDMI, INDIRECT_FILTER);
			registry.Setup(r => r.TryGetNames(Key(GRAPHICS_ADAPTER), out names)).Returns(false);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustEnforceDisplayCountEvenIfErrorsAreIgnored()
		{
			var names = default(IEnumerable<string>);

			settings.IgnoreError = true;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(ROOT_ADAPTER, VideoOutputTechnology.HDMI);
			registry.Setup(r => r.TryGetNames(Key(ROOT_ADAPTER), out names)).Returns(false);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(1, result.InternalDisplays);
			Assert.AreEqual(1, result.ExternalDisplays);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustEnforceInternalDisplayEvenIfErrorsAreIgnored()
		{
			var names = default(IEnumerable<string>);

			settings.AllowedDisplays = 2;
			settings.IgnoreError = true;
			settings.InternalDisplayOnly = true;

			AddDisplay(GRAPHICS_ADAPTER, VideoOutputTechnology.Internal);
			AddPath(USB_ADAPTER, VideoOutputTechnology.HDMI, INDIRECT_FILTER);
			registry.Setup(r => r.TryGetNames(Key(GRAPHICS_ADAPTER), out names)).Returns(false);

			var result = sut.ValidateConfiguration(settings);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustNotValidatePathsInRemoteSession()
		{
			AddPath(SOFTWARE_ADAPTER, VideoOutputTechnology.IndirectVirtual, INDIRECT_FILTER);
			AddPath(GRAPHICS_ADAPTER, VideoOutputTechnology.MiraCast);
			repository.AddDisplay(VideoOutputTechnology.HDMI, true);
			repository.HasRemoteSession = true;

			var result = sut.ValidateConfiguration(settings);

			nativeMethods.Verify(n => n.GetActiveDisplayPaths(), Times.Never);
			registry.VerifyNoOtherCalls();

			Assert.IsTrue(result.IsAllowed);
			Assert.AreEqual(0, result.InternalDisplays);
			Assert.AreEqual(1, result.ExternalDisplays);
			Assert.AreEqual(0, result.VirtualDisplays);
		}

		[TestMethod]
		public void ValidateConfiguration_MustStillValidateDisplaysInRemoteSession()
		{
			repository.AddDisplay(VideoOutputTechnology.HDMI, true);
			repository.AddDisplay(VideoOutputTechnology.HDMI, true);
			repository.HasRemoteSession = true;

			var result = sut.ValidateConfiguration(settings);

			nativeMethods.Verify(n => n.GetActiveDisplayPaths(), Times.Never);

			Assert.IsFalse(result.IsAllowed);
			Assert.AreEqual(2, result.ExternalDisplays);
		}

		/// <summary>
		/// Adds a display which is known to the operating system as monitor device and thus also is part of the desktop.
		/// </summary>
		private void AddDisplay(string adapter, VideoOutputTechnology technology, params string[] filters)
		{
			AddPath(adapter, technology, filters);
			repository.AddDisplay(technology, true);
		}

		/// <summary>
		/// Adds a display which is part of the desktop, but not known to the operating system as monitor device.
		/// </summary>
		private void AddPath(string adapter, VideoOutputTechnology technology, params string[] filters)
		{
			var key = Key(adapter);
			var name = RegistryValue.MachineHive.Devices_UpperFilters_Name;
			var names = filters.Any() ? new[] { "Service", name } : new[] { "Service" } as IEnumerable<string>;
			var path = new Mock<IDisplayPath>();
			var value = filters as object;

			path.SetupGet(p => p.AdapterPath).Returns($@"\\?\{adapter.Replace('\\', '#')}#{INTERFACE_CLASS}");
			path.SetupGet(p => p.OutputTechnology).Returns(unchecked((uint) technology));
			registry.Setup(r => r.TryGetNames(key, out names)).Returns(true);
			registry.Setup(r => r.TryRead(key, name, out value)).Returns(true);

			paths.Add(path.Object);
		}

		private string Key(string adapter)
		{
			return $@"{RegistryValue.MachineHive.Devices_Key}\{adapter}";
		}

		private class TestableDisplayRepository : DisplayRepository
		{
			private readonly IList<Monitoring.Display.Display> displays = new List<Monitoring.Display.Display>();

			internal bool HasDisplays { get; set; } = true;
			internal bool HasRemoteSession { get; set; }

			internal TestableDisplayRepository(ILogger logger, INativeMethods nativeMethods, IRegistry registry) : base(logger, nativeMethods, registry)
			{
			}

			internal void AddDisplay(VideoOutputTechnology technology, bool isActive)
			{
				displays.Add(new Monitoring.Display.Display { Identifier = $"Display {displays.Count}", IsActive = isActive, Technology = technology });
			}

			internal override bool IsRemoteSession()
			{
				return HasRemoteSession;
			}

			internal override bool TryLoadDisplays(out IList<Monitoring.Display.Display> displays)
			{
				displays = this.displays;

				return HasDisplays;
			}
		}
	}
}
