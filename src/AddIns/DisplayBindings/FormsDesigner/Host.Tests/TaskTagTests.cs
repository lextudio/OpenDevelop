using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>Only a component whose designer has tasks or verbs gets the tag that lists them.</summary>
public sealed class TaskTagTests
{
	static Task<DesignerSessionState> Open(FormsDesignerHostClient client, CancellationToken cancellation)
		=> client.OpenAsync(new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs", Language = "CSharp",
			Files = {
				new() { FileName = "/project/Form1.cs", Kind = "Source", Text = "partial class Form1 : System.Windows.Forms.Form { }" },
				new() { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = "partial class Form1\n{\n    void InitializeComponent()\n    {\n    }\n}\n" }
			}
		}, cancellation);

	/// <summary>A dialog of a Windows Forms designer would open behind the IDE. It opens its own editor, or the task is left out when it has none.</summary>
	[Theory]
	[InlineData("ComboBox", true, "Items", "")]
	[InlineData("ListBox", true, "Items", "")]
	[InlineData("CheckedListBox", true, "Items", "")]
	[InlineData("ListView", true, "Items,Columns", "View")]
	[InlineData("TreeView", true, "Nodes", "ImageList")]
	[InlineData("DataGridView", true, "Columns", "ReadOnly")]
	[InlineData("ImageList", true, "Images", "ColorDepth")]
	[InlineData("RichTextBox", true, "Lines", "")]
	[InlineData("MaskedTextBox", true, "Mask", "")]
	[InlineData("PictureBox", true, "Image", "SizeMode")]
	[InlineData("NotifyIcon", true, "Icon", "")]
	[InlineData("ToolStrip", true, "", "RenderMode")]
	[InlineData("ContextMenuStrip", true, "", "RenderMode")]
	[InlineData("TableLayoutPanel", true, "", "AddColumn")]
	public async Task DialogsOfWindowsForms_AreThoseOfTheIde(string type, bool hasTasks, string edited, string stays)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var state = await Open(client, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		state = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms." + type }, "x", 10, 10, cancellationToken: timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var component = state.Components.Single(item => item.Name == "x");
		var tasks = (await client.ListSmartTagActionsAsync(1, "x", timeout.Token)).Items;
		var verbs = (await client.ListVerbsAsync(1, "x", timeout.Token)).Items;
		Assert.Equal(hasTasks, component.HasTasks);
		Assert.DoesNotContain(tasks, item => item.Kind == "Method" && (item.DisplayName.EndsWith("...") || item.MemberName.StartsWith("Choose")));
		Assert.DoesNotContain(verbs, verb => verb.Text.EndsWith("..."));
		if (stays != "") Assert.Contains(tasks, item => item.MemberName == stays);
		var editors = tasks.Where(item => item.Kind == "Editor").ToArray();
		Assert.Equal(edited.Split(',', StringSplitOptions.RemoveEmptyEntries), editors.Select(item => item.MemberName));
		foreach (var editor in editors) {
			var property = component.Properties.Single(property => property.Name == editor.MemberName);
			Assert.Equal((editor.MemberName, editor.MemberName switch { "Images" => "ImageListImages", "Image" or "Icon" or "Mask" => "", _ => "ItemsCollection" }), (property.Name, property.EditorKind));
			// Whoever calls the host with it gets an answer, not a dialog that nobody sees.
			await Assert.ThrowsAnyAsync<Exception>(() => client.InvokeSmartTagMethodAsync(1, "x", editor.ListIndex, editor.ItemIndex, timeout.Token));
		}
	}

	[Fact]
	public async Task HasTasks_IsWhatTheTagWouldList()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var state = await Open(client, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		foreach (var type in new[] { "Button", "Label", "TabControl", "TableLayoutPanel", "SplitContainer", "ComboBox", "DataGridView", "MenuStrip", "Timer", "ImageList" }) {
			state = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms." + type }, "a" + type, 10, 10, cancellationToken: timeout.Token);
			Assert.True(state.Accepted, state.Error);
		}
		foreach (var component in state.Components.Where(component => !component.Name.Contains('.'))) {
			var actions = await client.ListSmartTagActionsAsync(1, component.Name, timeout.Token);
			var verbs = await client.ListVerbsAsync(1, component.Name, timeout.Token);
			Assert.Equal((component.Name, actions.Items.Any(item => item.Kind is "Method" or "Property" or "Editor") || verbs.Items.Any(verb => verb.Visible)),
				(component.Name, component.HasTasks));
		}
		Assert.All(new[] { "Form1", "aButton", "aLabel" }, name => Assert.False(state.Components.Single(component => component.Name == name).HasTasks, name));
		Assert.All(new[] { "aTabControl", "aTableLayoutPanel" }, name => Assert.True(state.Components.Single(component => component.Name == name).HasTasks, name));
	}
}
