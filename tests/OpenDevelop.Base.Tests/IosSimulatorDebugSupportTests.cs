using Debugger.AddIn.Ios;
using ICSharpCode.SharpDevelop.Designer.Devices;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class IosSimulatorDebugSupportTests
{
	[Theory]
	[InlineData("net11.0-ios", true)]
	[InlineData("net11.0-ios26.0", true)]
	[InlineData("net12.0-ios", true)]
	[InlineData("net10.0-ios", false)] // Mono: not debuggable by the CoreCLR debugger
	[InlineData("net11.0-maccatalyst", false)]
	[InlineData("net11.0", false)]
	[InlineData(null, false)]
	public void IsDebuggableTargetFramework_AcceptsOnlyNet11IosAndLater(string? targetFramework, bool expected)
	{
		Assert.Equal(expected, IosSimulatorDebugSupport.IsDebuggableTargetFramework(targetFramework));
	}

	[Fact]
	public void ParseLaunchedProcessId_ReadsSimctlLaunchOutput()
	{
		Assert.Equal(60596, IosSimulatorDebugSupport.ParseLaunchedProcessId("com.companyname.unospike: 60596\n", "com.companyname.unospike"));
		Assert.Throws<InvalidOperationException>(() => IosSimulatorDebugSupport.ParseLaunchedProcessId("An error was encountered", "com.x"));
	}

	[Fact]
	public void SelectSimulator_PrefersTheProjectChoice_ThenABootedIphone_ThenTheNewestIphone()
	{
		var oldPhone = Simulator("A", DeviceFamily.Phone, "17.2", DeviceState.Shutdown);
		var newPhone = Simulator("B", DeviceFamily.Phone, "26.5", DeviceState.Shutdown);
		var bootedPhone = Simulator("C", DeviceFamily.Phone, "26.0", DeviceState.Booted);
		var bootedPad = Simulator("D", DeviceFamily.Tablet, "26.5", DeviceState.Booted);

		Assert.Same(bootedPad, IosSimulatorProjectBehavior.SelectSimulator(new[] { Device.Host, oldPhone, bootedPhone, bootedPad }, "D"));
		Assert.Same(bootedPad, IosSimulatorProjectBehavior.SelectSimulator(new[] { bootedPad }, "ios:D"));
		Assert.Same(bootedPhone, IosSimulatorProjectBehavior.SelectSimulator(new[] { oldPhone, newPhone, bootedPhone, bootedPad }, "gone"));
		Assert.Same(newPhone, IosSimulatorProjectBehavior.SelectSimulator(new[] { oldPhone, newPhone, bootedPad }, ""));
		Assert.Null(IosSimulatorProjectBehavior.SelectSimulator(new[] { Device.Host }, ""));
		Assert.Equal("D", IosSimulatorProjectBehavior.SimctlUdid(bootedPad));
	}

	[Fact]
	public void IsFreshBuild_AcceptsOnlyABundleThatARecentBuildWrote()
	{
		var root = Directory.CreateTempSubdirectory("od-ios-bundle-");
		try {
			var bundle = Directory.CreateDirectory(Path.Combine(root.FullName, "App.app")).FullName;
			var executable = Path.Combine(bundle, "App");
			File.WriteAllText(executable, "");
			var written = new DateTime(2026, 11, 4, 12, 0, 30, DateTimeKind.Utc);
			File.SetLastWriteTimeUtc(executable, written);
			var started = written.AddSeconds(-20);
			var finished = written.AddSeconds(5);
			var age = TimeSpan.FromMinutes(2);

			Assert.True(IosSimulatorDebugSupport.IsFreshBuild(bundle, started, finished, finished.AddSeconds(1), age));
			// Written before that build started: an earlier build's output, which this build may not have refreshed
			Assert.False(IosSimulatorDebugSupport.IsFreshBuild(bundle, written.AddSeconds(1), finished, finished.AddSeconds(1), age));
			Assert.False(IosSimulatorDebugSupport.IsFreshBuild(bundle, started, finished, finished + age + TimeSpan.FromSeconds(1), age));
			Assert.False(IosSimulatorDebugSupport.IsFreshBuild(null, started, finished, finished.AddSeconds(1), age));
			Assert.False(IosSimulatorDebugSupport.IsFreshBuild(Path.Combine(root.FullName, "Missing.app"), started, finished, finished.AddSeconds(1), age));
		} finally {
			root.Delete(true);
		}
	}

	[Fact]
	public void BuildChoices_ListsAutomaticThenSimulators_AndChecksTheStoredOne()
	{
		var phone = Simulator("P", DeviceFamily.Phone, "26.5", DeviceState.Booted);
		var pad = Simulator("T", DeviceFamily.Tablet, "26.5", DeviceState.Shutdown);
		var devices = new[] { Device.Host, pad, phone };

		var automatic = IosSimulatorAnchor.BuildChoices(devices, "", "Automatic");
		Assert.Equal(new[] { "Automatic", "Sim P (iOS 26.5) \u2022", "Sim T (iOS 26.5)" }, automatic.Select(c => c.Label));
		Assert.Equal(new[] { true, false, false }, automatic.Select(c => c.IsChecked));
		Assert.Equal(new string?[] { null, "P", "T" }, automatic.Select(c => c.Udid));

		Assert.Equal(new[] { false, false, true }, IosSimulatorAnchor.BuildChoices(devices, "T", "Automatic").Select(c => c.IsChecked));
		Assert.Equal(new[] { false, false, true }, IosSimulatorAnchor.BuildChoices(devices, "ios:T", "Automatic").Select(c => c.IsChecked));
		// A stored simulator that was deleted falls back to Automatic, which is what F5 then does
		Assert.Equal(new[] { true, false, false }, IosSimulatorAnchor.BuildChoices(devices, "gone", "Automatic").Select(c => c.IsChecked));
	}

	static Device Simulator(string udid, DeviceFamily family, string runtime, DeviceState state) =>
		new(DevicePlatform.IosSimulator, "ios:" + udid, "Sim " + udid, family, "iOS", runtime, state);

	const string OldUdid = "0123456789abcdef0123456789abcdef01234567", NewUdid = "00008110-0123456789ABCDEF";

	[Fact]
	public void PhysicalDevices_AreReadFromDevicectl()
	{
		const string json = """
			{ "result": { "devices": [
			  { "properties": { "connection": { "pairingState": "paired", "state": "disconnected" }, "state": { "name": "Work phone" },
			    "hardware": { "reality": "physical", "platform": "iOS", "udid": "00008110-0123456789ABCDEF" }, "software": { "osVersionNumber": { "stringValue": "26.1" } } } },
			  { "properties": { "connection": { "pairingState": "paired", "state": "connected" }, "state": { "name": "My iPad" },
			    "hardware": { "reality": "physical", "platform": "iOS", "udid": "0123456789abcdef0123456789abcdef01234567" }, "software": { "osVersionNumber": { "stringValue": "17.7.11" } } } },
			  { "properties": { "connection": { "pairingState": "paired", "state": "connected" }, "state": { "name": "A simulator" },
			    "hardware": { "reality": "simulated", "platform": "iOS", "udid": "981689A4-0AFE-4CAC-8DA0-D0FC9BB94363" } } },
			  { "properties": { "connection": { "pairingState": "unpaired" }, "state": { "name": "A stranger" }, "hardware": { "reality": "physical", "platform": "iOS", "udid": "x" } } },
			  { } ] } }
			""";
		Assert.Equal([new IosDevice(OldUdid, "My iPad", "17.7.11", true), new IosDevice(NewUdid, "Work phone", "26.1", false)], IosDevice.Parse(json));
		Assert.Empty(IosDevice.Parse("{}"));
		// Over Wi-Fi an idle device is not connected but connects on demand
		Assert.Equal([true, false], IosDevice.Parse(json.Replace("\"state\": \"disconnected\"", "\"state\": \"disconnected\", \"transportType\": \"localNetwork\"")
			.Replace("\"state\": \"connected\"", "\"state\": \"unavailable\", \"transportType\": \"localNetwork\"")).OrderByDescending(d => d.Name).Select(d => d.IsConnected));
	}

	[Theory]
	[InlineData("fd12:3456:789a::1", true)]
	[InlineData("2001:db8::1", false)]
	[InlineData("192.168.1.20", false)]
	[InlineData("", false)]
	public void TunnelAddress_IsAUniqueLocalOne(string address, bool accepted)
	{
		var expected = accepted ? System.Net.IPAddress.Parse(address) : null;
		Assert.Equal(expected, IosDevice.ParseTunnelAddress($$"""{ "result": { "properties": { "connection": { "tunnelIPAddressString": "{{address}}" } } } }"""));
		Assert.Equal(expected, IosDevice.ParseTunnelAddress($$"""{ "result": { "connectionProperties": { "tunnelIPAddress": "{{address}}" } } }"""));
		Assert.Null(IosDevice.ParseTunnelAddress("{}"));
	}

	[Fact]
	public void PhysicalDevice_IsToldFromASimulator_AndIsNotReplacedWhenItIsAway()
	{
		Assert.True(IosDevice.IsDeviceUdid(OldUdid));
		Assert.True(IosDevice.IsDeviceUdid(NewUdid));
		foreach (var other in new[] { null, "", "981689A4-0AFE-4CAC-8DA0-D0FC9BB94363", "ios:981689A4-0AFE-4CAC-8DA0-D0FC9BB94363" })
			Assert.False(IosDevice.IsDeviceUdid(other));
		IosDevice[] devices = [new(OldUdid, "My iPad", "17.7.11", true)];
		var choices = IosSimulatorAnchor.BuildChoices([], OldUdid, "Automatic", devices);
		Assert.Equal(["Automatic", "My iPad (iOS 17.7.11) \u2022"], choices.Select(c => c.Label));
		Assert.Equal([false, true], choices.Select(c => c.IsChecked));
		Assert.Equal([false, false], IosSimulatorAnchor.BuildChoices([], NewUdid, "Automatic", devices).Select(c => c.IsChecked));
	}

	[Fact]
	public void UsbMux_FindsOnlyTheDeviceOnTheCable_AndFramesItsMessages()
	{
		var answer = System.Xml.Linq.XDocument.Parse($"""
			<plist version="1.0"><dict><key>DeviceList</key><array>
			  <dict><key>DeviceID</key><integer>4</integer><key>Properties</key><dict><key>ConnectionType</key><string>Network</string><key>SerialNumber</key><string>{NewUdid}</string></dict></dict>
			  <dict><key>DeviceID</key><integer>7</integer><key>Properties</key><dict><key>ConnectionType</key><string>USB</string><key>SerialNumber</key><string>{NewUdid.Replace("-", "")}</string></dict></dict>
			</array></dict></plist>
			""");
		Assert.Equal(7, UsbMux.FindUsbDevice(answer, NewUdid));
		Assert.Null(UsbMux.FindUsbDevice(answer, OldUdid));
		var message = UsbMux.Encode(new Dictionary<string, object> { ["MessageType"] = "Connect", ["DeviceID"] = 7 });
		Assert.Equal(message.Length, BitConverter.ToInt32(message, 0));
		Assert.Equal([1, 8, 1], new[] { 4, 8, 12 }.Select(i => BitConverter.ToInt32(message, i)));
		Assert.Contains("<key>DeviceID</key><integer>7</integer>", System.Text.Encoding.UTF8.GetString(message, 16, message.Length - 16));
	}

	[Fact]
	public void DeviceBuild_CarriesTheAgent_AndTheTokenStaysOutOfIt()
	{
		var directory = Directory.CreateTempSubdirectory("od-ios-injection").FullName;
		try {
			var agent = Path.Combine(directory, IosDeviceDebugSession.AgentFileName);
			Assert.Throws<FileNotFoundException>(() => IosDeviceDebugSession.WriteBuildInjection(directory, agent, null));
			File.WriteAllText(agent, "");
			var own = Path.Combine(directory, "own.targets");
			File.WriteAllText(own, "<Project />");
			var targets = File.ReadAllText(IosDeviceDebugSession.WriteBuildInjection(directory, agent, own));
			Assert.Contains("PublishFolderType=\"DynamicLibrary\"", targets);
			Assert.Contains(agent, targets);
			Assert.Contains(own, targets);
		} finally {
			Directory.Delete(directory, true);
		}
		var environment = IosDeviceDebugSession.GetLaunchEnvironment(41000, "secret", null);
		Assert.All(environment.Keys, key => Assert.StartsWith("DEVICECTL_CHILD_", key));
		Assert.Equal("secret", environment["DEVICECTL_CHILD_OD_IOS_DEBUG_TOKEN"]);
		Assert.DoesNotContain("DEVICECTL_CHILD_OD_IOS_DEBUG_ADDRESS", environment.Keys);
		Assert.Equal("fd12::1", IosDeviceDebugSession.GetLaunchEnvironment(41000, "secret", System.Net.IPAddress.Parse("fd12::1"))["DEVICECTL_CHILD_OD_IOS_DEBUG_ADDRESS"]);
	}
}
