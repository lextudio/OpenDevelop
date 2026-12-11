using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class LegacySettingMigrationTests
{
	static string Key(string id) => SDExtensibilityHost.SettingKey(id);

	[Fact]
	public void MovesTerminalValues_InTheFormTheirSettingsParse_Once()
	{
		var properties = new Properties();
		properties.Set("Terminal.FontSize", 15.5);
		properties.Set("Terminal.ScrollbackLines", 2000);
		properties.Set("Terminal.VisualBell", false);
		properties.Set("Terminal.FontFamily", "Menlo, monospace");
		properties.Set("Terminal.DefaultShell", "/bin/zsh");

		LegacySettingMigration.Run(properties);

		Assert.Equal("15.5", properties.Get(Key("OpenDevelop.Terminal.FontSize"), (string)null));
		Assert.Equal(15.5m, Setting.Decimal("OpenDevelop.Terminal.FontSize", "", 13, 6, 48).Parse(properties.Get(Key("OpenDevelop.Terminal.FontSize"), (string)null)));
		Assert.Equal(2000, Setting.Integer("t.x", "", 10_000, 0, 1_000_000).Parse(properties.Get(Key("OpenDevelop.Terminal.ScrollbackLines"), (string)null)));
		Assert.False(Setting.Boolean("t.x", "", true).Parse(properties.Get(Key("OpenDevelop.Terminal.VisualBell"), (string)null)));
		Assert.Equal("Menlo, monospace", properties.Get(Key("OpenDevelop.Terminal.FontFamily"), (string)null));
		Assert.Equal("/bin/zsh", properties.Get(Key("OpenDevelop.Terminal.DefaultShell"), (string)null));
		Assert.False(properties.Contains("Terminal.FontSize"));
		Assert.False(properties.Contains("Terminal.DefaultShell"));

		// A later run leaves the moved values alone.
		properties.Set(Key("OpenDevelop.Terminal.FontSize"), "20");
		LegacySettingMigration.Run(properties);
		Assert.Equal("20", properties.Get(Key("OpenDevelop.Terminal.FontSize"), (string)null));
	}

	[Fact]
	public void KeepsANewerValue_AndDropsTheLegacyKey()
	{
		var properties = new Properties();
		properties.Set("Terminal.VisualBell", false);
		properties.Set(Key("OpenDevelop.Terminal.VisualBell"), "True");

		LegacySettingMigration.Run(properties);

		Assert.Equal("True", properties.Get(Key("OpenDevelop.Terminal.VisualBell"), (string)null));
		Assert.False(properties.Contains("Terminal.VisualBell"));
	}

	[Fact]
	public void MovesAStringList_AsTheJsonArrayAStringArraySettingParses()
	{
		var properties = new Properties();
		properties.SetList("AndroidSdkManager.RecentPaths", new[] { "/opt/android", "/Users/me/Library/Android/sdk" });
		properties.Set("AndroidSdkManager.SdkPath", "/opt/android");

		LegacySettingMigration.Run(properties);

		var stored = properties.Get(Key("ICSharpCode.AndroidSdkManager.RecentPaths"), (string)null);
		Assert.Equal(new[] { "/opt/android", "/Users/me/Library/Android/sdk" },
			Setting.StringArray("t.x", "", System.Array.Empty<string>()).Parse(stored));
		Assert.Equal("/opt/android", properties.Get(Key("ICSharpCode.AndroidSdkManager.SdkPath"), (string)null));
		Assert.False(properties.Contains("AndroidSdkManager.RecentPaths"));
	}
}
