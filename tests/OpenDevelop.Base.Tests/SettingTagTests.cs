using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace OpenDevelop.Base.Tests;

// SettingTag (VS's): two well-known tags, compared by value and converted to their text.
public class SettingTagTests
{
	[Fact]
	public void Tags_CompareByValue_AndConvertToText()
	{
		Assert.Equal("performance", (string)SettingTag.Performance);
		Assert.Equal("accessibility", SettingTag.Accessibility.ToString());
		Assert.True(SettingTag.Performance == SettingTag.Performance);
		Assert.True(SettingTag.Performance != SettingTag.Accessibility);
		Assert.Equal(string.Empty, (string)default(SettingTag));
		var setting = new ExternalSettingsProviderConfiguration("p", "P", null, System.Array.Empty<ExternalSetting>()) { Tags = new[] { SettingTag.Performance } };
		Assert.Equal(SettingTag.Performance, Assert.Single(setting.Tags));
	}
}
