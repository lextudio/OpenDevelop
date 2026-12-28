using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Debugger.AddIn.Ios;
using Debugger.AddIn.Ios.Signing;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class IosSigningTests
{
	const string Device = "00008132-0000000000000001";
	static readonly DateTimeOffset now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

	static ProvisioningProfile Profile(string uuid, string id, string team = "TEAM000001", int days = 5) =>
		new(uuid, uuid, team, "Example", id, now.AddDays(days), true, new[] { Device }, new[] { "AB" });

	[Fact]
	public void AProfileIsReadFromItsSignedFile()
	{
		string list = """
			<?xml version="1.0" encoding="UTF-8"?>
			<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
			<plist version="1.0"><dict>
			<key>Name</key><string>iOS Team Provisioning Profile</string><key>UUID</key><string>u-1</string>
			<key>TeamIdentifier</key><array><string>TEAM000001</string></array><key>TeamName</key><string>Example &amp; Co</string>
			<key>ExpirationDate</key><date>2027-01-03T10:00:00Z</date><key>ProvisionedDevices</key><array><string>00008132-0000000000000001</string></array>
			<key>DeveloperCertificates</key><array><data>AQID</data></array>
			<key>Entitlements</key><dict><key>application-identifier</key><string>TEAM000001.com.example.app</string><key>get-task-allow</key><true/></dict>
			</dict></plist>
			""";
		var profile = ProvisioningProfile.Parse(new byte[] { 0x30, 0x82, 0xFF }.Concat(Encoding.UTF8.GetBytes(list)).Concat(new byte[] { 0xA0, 0x00 }).ToArray())!;
		Assert.Equal(("u-1", "TEAM000001", "Example & Co", "com.example.app"), (profile.Uuid, profile.TeamId, profile.TeamName, profile.ApplicationId));
		string certificate = Convert.ToHexString(SHA1.HashData(new byte[] { 1, 2, 3 }));
		Assert.True(profile.Allows("com.example.app", Device, new[] { certificate }, now));
		Assert.False(profile.Allows("com.example.app", Device, new[] { certificate }, now.AddDays(3)));
		Assert.False(profile.Allows("com.example.app", "other", new[] { certificate }, now));
		Assert.False(profile.Allows("com.example.app", Device, new[] { "00" }, now));
		Assert.Null(ProvisioningProfile.Parse(new byte[] { 1, 2, 3 }));
	}

	[Fact]
	public void TheExactProfileOfTheChosenTeamIsUsed()
	{
		var profiles = new[] { Profile("any", "*", days: 300), Profile("old", "com.example.app", days: -1), Profile("exact", "com.example.app"), Profile("other", "com.example.app", "TEAM000002", 90) };
		string? Choose(string id, string? team) => ProvisioningProfile.Choose(profiles, id, Device, team, new[] { "AB" }, now)?.Uuid;
		Assert.Equal("exact", Choose("com.example.app", "TEAM000001"));
		Assert.Equal("other", Choose("com.example.app", null));
		Assert.Equal("any", Choose("com.example.app2", "TEAM000001"));
		Assert.Null(Choose("com.example.app2", "TEAM000002"));
	}

	[Theory]
	[InlineData("com.companyname.MyApp", "com.example", false, "com.example.myapp")]
	[InlineData("com.companyname.MyApp", "com.example", true, "com.example.myapp.dev")]
	[InlineData("org.known.app", "com.example", false, "org.known.app")]
	[InlineData("org.known.app", "com.example", true, "org.known.app.dev")]
	[InlineData("", "com.example", false, "com.example.projectname")]
	public void ASuggestedIdIsOneTheTeamCanRegister(string declared, string prefix, bool isFree, string expected) =>
		Assert.Equal(expected, IosProvisioning.SuggestId(declared, "Project Name", prefix, isFree));

	[Fact]
	public void TheProjectForXcodeTakesNothingButIds()
	{
		string project = IosProvisioning.CreateProject("TEAM000001", "com.example.my-app");
		Assert.Contains("DEVELOPMENT_TEAM = TEAM000001; PRODUCT_BUNDLE_IDENTIFIER = \"com.example.my-app\";", project);
		Assert.Throws<ArgumentException>(() => IosProvisioning.CreateProject("TEAM000001", "com.example\"; X = \""));
		Assert.Throws<ArgumentException>(() => IosProvisioning.CreateProject("TEAM; X = 1", "com.example.app"));
	}

	[Fact]
	public void TheTokenIsSignedWithTheKey()
	{
		using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var key = new AppStoreConnectKey("KEY0000001", "issuer", ecdsa.ExportPkcs8PrivateKeyPem());
		Assert.True(AppStoreConnectKey.IsKeyFile(key.Pem));
		Assert.False(AppStoreConnectKey.IsKeyFile("no key"));
		Assert.DoesNotContain("PRIVATE", key.ToString());
		string[] parts = key.CreateToken(now).Split('.');
		Assert.True(ecdsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), System.Buffers.Text.Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256));
		var claims = JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(parts[1])).RootElement;
		Assert.Equal(("issuer", "appstoreconnect-v1", 300L), (claims.GetProperty("iss").GetString(), claims.GetProperty("aud").GetString(), claims.GetProperty("exp").GetInt64() - claims.GetProperty("iat").GetInt64()));
	}

	[Theory]
	[InlineData("/x/AuthKey_ABCDE12345.p8", "ABCDE12345")]
	[InlineData("/x/AuthKey_ABCDE12345 (1).p8", "ABCDE12345")]
	[InlineData("/x/company.p8", null)]
	public void TheKeyIdIsInTheNameOfTheFile(string file, string? expected) => Assert.Equal(expected, AppStoreConnectKey.KeyIdOf(file));

	[Fact]
	public void TheTeamsOfXcodeAreRead()
	{
		const string empty = "<plist version=\"1.0\"><dict/></plist>";
		string tool = """
			<plist version="1.0"><dict><key>IDEProvisioningTeamByIdentifier</key><dict><key>account</key><array>
			<dict><key>isFreeProvisioningTeam</key><true/><key>teamID</key><string>TEAM000001</string><key>teamName</key><string>A Person</string></dict>
			<dict><key>isFreeProvisioningTeam</key><false/><key>teamID</key><string>TEAM000002</string><key>teamName</key><string>Example</string></dict>
			</array></dict></dict></plist>
			""";
		var expected = new[] { new IosSigningTeam("TEAM000001", "A Person", true), new IosSigningTeam("TEAM000002", "Example", false) };
		// An older Xcode without the list of accounts
		Assert.Equal(expected, IosSigningSettings.ParseXcodeTeams(tool, empty).Teams);
		Assert.Empty(IosSigningSettings.ParseXcodeTeams(empty, empty).Teams);

		// A new account: Xcode has it, its teams come with the command line tool
		var before = IosSigningSettings.ParseXcodeTeams(Accounts("account"), empty);
		Assert.Empty(before.Teams);
		Assert.Equal(new[] { "account" }, before.AccountsWithoutTeams);
		var after = IosSigningSettings.ParseXcodeTeams(Accounts("account"), tool);
		Assert.Equal(expected, after.Teams);
		Assert.Empty(after.AccountsWithoutTeams);
		// Signed out: the tool still has them
		Assert.Empty(IosSigningSettings.ParseXcodeTeams(Accounts("other"), tool).Teams);

		static string Accounts(string identifier) => "<plist version=\"1.0\"><dict><key>DVTDeveloperAccountManagerAppleIDLists</key><dict><key>IDE.Identifiers.Prod</key><array><dict><key>identifier</key><string>"
			+ identifier + "</string></dict></array></dict></dict></plist>";
	}

	[Fact]
	public void ATeamWithAKeyTellsWhetherXcodeKnowsIt()
	{
		var paid = new IosSigningTeam("TEAM000002", "Example", false, "KEY0000001", "issuer");
		var free = new IosSigningTeam("TEAM000001", "A Person", true);
		Assert.Equal(new[] { paid, free with { IsInXcode = true } }, IosSigningSettings.Join(new[] { paid }, new[] { free }));
		// Signed in there too: still one row, with its key
		Assert.Equal(new[] { paid with { IsInXcode = true } }, IosSigningSettings.Join(new[] { paid }, new[] { new IosSigningTeam("TEAM000002", "Example", false) }));
		// Signed out again, also when an older list was stored
		Assert.Equal(new[] { paid }, IosSigningSettings.Join(new[] { paid with { IsInXcode = true } }, Array.Empty<IosSigningTeam>()));
		Assert.DoesNotContain("IsInXcode", JsonSerializer.Serialize(paid with { IsInXcode = true }));
	}

	[Fact]
	public void TheBuildGetsTheIdAndTheProfile()
	{
		var directory = Directory.CreateTempSubdirectory("od-ios-signing-");
		try {
			var targets = XDocument.Load(IosDeviceDebugSession.WriteBuildInjection(directory.FullName, null, null, new IosBuildSigning("com.example.app", "u-1")));
			Assert.Equal("u-1", targets.Descendants("CodesignProvision").Single().Value);
			string manifest = targets.Descendants("PartialAppManifest").Single().Attribute("Include")!.Value;
			Assert.Equal("com.example.app", IosSigning.ReadDeclaredId(manifest, "other"));
			Assert.Empty(targets.Descendants("ResolvedFileToPublish"));
			Assert.Equal("other", IosSigning.ReadDeclaredId(Path.Combine(directory.FullName, "none.plist"), "other"));
		} finally {
			directory.Delete(true);
		}
	}
}
