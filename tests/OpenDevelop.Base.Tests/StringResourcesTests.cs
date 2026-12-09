using System.IO;
using ICSharpCode.Core;
using OpenDevelop.Extensibility.Build;
using Xunit;

namespace OpenDevelop.Base.Tests;

// VisualStudio.Extensibility's localized strings: "%Key%" texts and .vsextension/string-resources.json.
public sealed class StringResourcesTests
{
	[Theory]
	[InlineData("%Sample.Menu%", "${res:Sample.Menu}")]
	[InlineData("Plain text", "Plain text")]
	[InlineData("50% off %x%", "50% off %x%")]
	[InlineData("%two words%", "%two words%")]
	[InlineData("${res:Already}", "${res:Already}")]
	public void Localized_TurnsAWholePercentKeyIntoAResourceReference(string text, string expected)
		=> Assert.Equal(expected, AddInManifestGenerator.Localized(text));

	// The same rule at run time, for texts an extension passes to the IDE (a tool window title, a prompt message).
	[Theory]
	[InlineData("%Sample.Title%", "${res:Sample.Title}")]
	[InlineData("Plain text", "Plain text")]
	[InlineData("50% off %x%", "50% off %x%")]
	[InlineData("%two words%", "%two words%")]
	[InlineData("", "")]
	public void ExtensionText_TurnsAWholePercentKeyIntoAResourceReference(string text, string expected)
	{
		Assert.Equal(expected, ICSharpCode.SharpDevelop.Extensibility.ExtensionText.ToResourceReference(text));
		if (expected == text)
			Assert.Equal(text, ICSharpCode.SharpDevelop.Extensibility.ExtensionText.Localize(text)); // no lookup
	}

	[Fact]
	public void JsonStrings_FollowTheLanguage_ThroughItsParentCultures_ToTheNeutralFile()
	{
		string root = Path.Combine(Path.GetTempPath(), "od-string-resources-" + System.Guid.NewGuid().ToString("N"));
		try {
			Directory.CreateDirectory(Path.Combine(root, "zh"));
			string neutral = Path.Combine(root, "string-resources.json");
			File.WriteAllText(neutral, "{ \"A\": \"neutral A\", \"B\": \"neutral B\", \"N\": 3 }");
			File.WriteAllText(Path.Combine(root, "zh", "string-resources.json"), "{ \"A\": \"中文 A\" }");
			string language = "zh-Hans";
			var strings = new JsonStringResourceManager(neutral, () => language);

			Assert.Equal("中文 A", strings.GetString("A")); // zh-Hans falls back to zh
			Assert.Equal("neutral B", strings.GetString("B")); // then to the neutral file
			Assert.Null(strings.GetString("N")); // not a string
			Assert.Null(strings.GetString("Missing"));
			language = "de";
			Assert.Equal("neutral A", strings.GetString("A"));
		} finally {
			Directory.Delete(root, recursive: true);
		}
	}
}
