using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>Only a component whose designer has tasks or verbs gets the tag that lists them.</summary>
public sealed class TaskTagTests
{
	[Fact]
	public async Task HasTasks_IsWhatTheTagWouldList()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var state = await client.OpenAsync(new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs", Language = "CSharp",
			Files = {
				new() { FileName = "/project/Form1.cs", Kind = "Source", Text = "partial class Form1 : System.Windows.Forms.Form { }" },
				new() { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = "partial class Form1\n{\n    void InitializeComponent()\n    {\n    }\n}\n" }
			}
		}, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		foreach (var type in new[] { "Button", "Label", "TabControl", "TableLayoutPanel", "SplitContainer", "ComboBox", "DataGridView", "MenuStrip", "Timer", "ImageList" }) {
			state = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms." + type }, "a" + type, 10, 10, cancellationToken: timeout.Token);
			Assert.True(state.Accepted, state.Error);
		}
		foreach (var component in state.Components.Where(component => !component.Name.Contains('.'))) {
			var actions = await client.ListSmartTagActionsAsync(1, component.Name, timeout.Token);
			var verbs = await client.ListVerbsAsync(1, component.Name, timeout.Token);
			Assert.Equal((component.Name, actions.Items.Any(item => item.Kind is "Method" or "Property") || verbs.Items.Any(verb => verb.Visible)),
				(component.Name, component.HasTasks));
		}
		Assert.All(new[] { "Form1", "aButton", "aLabel" }, name => Assert.False(state.Components.Single(component => component.Name == name).HasTasks, name));
		Assert.All(new[] { "aTabControl", "aTableLayoutPanel" }, name => Assert.True(state.Components.Single(component => component.Name == name).HasTasks, name));
	}
}
