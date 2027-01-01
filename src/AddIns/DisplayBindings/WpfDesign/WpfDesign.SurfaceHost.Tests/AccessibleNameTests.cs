using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary><c>AutomationProperties.Name</c> is a text for screen readers, not the <c>x:Name</c> of the element.</summary>
public sealed class AccessibleNameTests
{
	const string Plain = """
		<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="240" Height="200">
		  <Button Content="Save"/>
		  <Button Content="Bold"/>
		  <Button Content="Bold"/>
		  <Button x:Name="ok" Content="OK"/>
		</StackPanel>
		""";

	static readonly string Named = Plain
		.Replace("Content=\"Save\"", "AutomationProperties.Name=\"Save file\" Content=\"Save\"", StringComparison.Ordinal)
		.Replace("Content=\"Bold\"", "AutomationProperties.Name=\"Bold\" Content=\"Bold\"", StringComparison.Ordinal)
		.Replace("Content=\"OK\"", "AutomationProperties.Name=\"Accept\" Content=\"OK\"", StringComparison.Ordinal);

	/// <summary>One with a space, one that two elements have, and one beside an x:Name, typed into a page that is open already.</summary>
	[Fact]
	public async Task ChildHost_ReadsAndEditsAccessibleNamesAsValues()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Plain), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		var typed = await client.UpdateAsync(WpfSurfaceHostRpcTests.Snapshot(2, Named), timeout.Token);
		Assert.True(typed.Accepted, typed.Error);
		// The IDE keeps the design before, and refuses edits, when a text has more errors than that.
		Assert.DoesNotContain(typed.Diagnostics, item => item.Severity == "Error");
		// The accessible name has not become the name of the element.
		Assert.Equal(new[] { null, null, null, "ok" }, typed.Tree!.Children.Select(node => string.IsNullOrEmpty(node.Name) ? null : node.Name));

		// It is a value of its element, so it can be changed, also to that of another one.
		var changed = await client.SetPropertyAsync(2, typed.Tree.Children[3].Id, "AutomationProperties.Name", "Save file", timeout.Token);
		Assert.True(changed.Accepted, changed.Error);
		var text = Assert.Single((await client.FlushAsync(2, timeout.Token)).Files).Text;
		Assert.Contains("<Button x:Name=\"ok\" AutomationProperties.Name=\"Save file\" Content=\"OK\"", text, StringComparison.Ordinal);
		Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(text, "AutomationProperties.Name=\"Bold\"").Count);
	}
}
