using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>Values of a type that is no enum but has named ones: offered as suggestions, and still free text.</summary>
public sealed class SuggestedValuesTests
{
	const string Xaml = """
		<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="240" Height="120">
		  <TextBlock x:Name="text" Text="Text" TextDecorations="Underline"/>
		  <CheckBox x:Name="check" Content="Check"/>
		</StackPanel>
		""";

	static DesignerPropertyInfo Row(DesignerSessionState state, int child, string name) => state.Tree!.Children[child].Properties.Single(property => property.Name == name);

	[Fact]
	public async Task NamedValuesAndNullableChoices_AreSuggestedAndWritten()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var (text, check) = (opened.Tree!.Children[0].Id, opened.Tree.Children[1].Id);

		// In order of weight, and the two names of 400 once.
		var weights = Row(opened, 0, "FontWeight").SuggestedValues;
		Assert.True(weights.IndexOf("Thin") >= 0 && weights.IndexOf("Thin") < weights.IndexOf("Normal") && weights.IndexOf("Normal") < weights.IndexOf("Bold"), string.Join(",", weights));
		Assert.Equal(weights.Distinct(), weights);
		Assert.DoesNotContain("Regular", weights);
		Assert.Contains("Italic", Row(opened, 0, "FontStyle").SuggestedValues);
		Assert.Contains("Condensed", Row(opened, 0, "FontStretch").SuggestedValues);
		Assert.Contains("Hand", Row(opened, 0, "Cursor").SuggestedValues);
		Assert.Equal(new[] { "True", "False" }, Row(opened, 1, "IsChecked").SuggestedValues);
		Assert.Equal("Underline", Row(opened, 0, "TextDecorations").Value);
		Assert.Contains("Strikethrough", Row(opened, 0, "TextDecorations").SuggestedValues);
		Assert.Empty(Row(opened, 0, "Text").SuggestedValues);

		foreach (var (id, child, name, value) in new[] {
			(text, 0, "FontWeight", "Bold"), (text, 0, "FontStyle", "Italic"), (text, 0, "FontStretch", "Condensed"), (text, 0, "Cursor", "Hand"),
			(text, 0, "TextDecorations", "Strikethrough"), (check, 1, "IsChecked", "True") }) {
			var state = await client.SetPropertyAsync(1, id, name, value, timeout.Token);
			Assert.True(state.Accepted, name + ": " + state.Error);
			Assert.Equal(value, Row(state, child, name).Value);
			Assert.Contains($"{name}=\"{value}\"", Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text, StringComparison.Ordinal);
		}
		// Not only the listed ones, and no wrong ones.
		Assert.True((await client.SetPropertyAsync(1, text, "FontWeight", "450", timeout.Token)).Accepted);
		Assert.True((await client.SetPropertyAsync(1, text, "TextDecorations", "Underline, Strikethrough", timeout.Token)).Accepted);
		foreach (var (name, value) in new[] { ("FontWeight", "Heavyish"), ("TextDecorations", "Wavy") })
			Assert.False((await client.SetPropertyAsync(1, text, name, value, timeout.Token)).Accepted, name);
		var last = await client.SetPropertyAsync(1, check, "IsChecked", "", timeout.Token);
		Assert.True(last.Accepted, last.Error);
		Assert.True(Row(last, 1, "IsChecked").IsNull);
		Assert.Contains("FontWeight=\"450\"", Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text, StringComparison.Ordinal);
	}
}
