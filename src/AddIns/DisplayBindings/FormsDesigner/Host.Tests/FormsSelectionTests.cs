using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>Components on the form and in the tray, selected together.</summary>
public sealed class FormsSelectionTests
{
	static readonly DesignerComponentInfo[] Components = [
		new() { Name = "Form1", IsControl = true },
		new() { Name = "timer1", IsTrayComponent = true },
		new() { Name = "menuStrip1", Parent = "Form1", IsControl = true, IsTrayComponent = true },
		new() { Name = "fileItem", Parent = "menuStrip1" },
		new() { Name = "contextMenu1", IsControl = true, IsTrayComponent = true },
		new() { Name = "button1", Parent = "Form1", IsControl = true }
	];

	[Fact]
	public void SelectAll_TakesTheTrayToo_AndStartsOnTheForm()
		=> Assert.Equal(["menuStrip1", "fileItem", "button1", "timer1", "contextMenu1"], FormsSelection.All(Components));

	/// <summary>It is selected after a deletion. A context menu is a control without a parent too.</summary>
	[Fact]
	public void TheForm_IsFoundAmongTheComponents()
	{
		Assert.Equal("Form1", FormsSelection.Form(Components.Reverse().ToArray())?.Name);
		Assert.Null(FormsSelection.Form(null));
	}

	/// <summary>After Del and Ctrl+Z the form stayed selected.</summary>
	[Theory]
	[InlineData("button1", "button1")]
	[InlineData("timer1 button1", "timer1 button1")]
	[InlineData("menuStrip1 fileItem", "menuStrip1")]
	[InlineData("", "")]
	public void UndoSelectsWhatItBringsBack(string deleted, string expected)
		=> Assert.Equal(expected, string.Join(" ", FormsSelection.Restored(Components.Where(item => !deleted.Split(' ').Contains(item.Name)).ToArray(), Components)));

	[Theory]
	[InlineData("timer1", "button1", true, "button1 timer1")]
	[InlineData("timer1", "button1", false, "button1")]
	[InlineData("button1 timer1", "button1 menuStrip1", true, "button1 menuStrip1 timer1")]
	// Ctrl on a selected one takes that one out, whether or not others of the form are selected.
	[InlineData("button1 timer1", "", true, "timer1")]
	[InlineData("button1 menuStrip1 timer1", "button1", true, "button1 timer1")]
	[InlineData("timer1", "", false, "")]
	public void AClickOnTheForm_KeepsTheTrayWithCtrl(string before, string onForm, bool ctrl, string expected)
	{
		static string[] Names(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		Assert.Equal(Names(expected), FormsSelection.AfterCanvas(Components, Names(before), Names(onForm), ctrl));
	}

	/// <summary>A selection of both is deleted in one step.</summary>
	[Fact]
	public async Task ASelectionOfBoth_IsDeletedInOneStep()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var snapshot = new DesignerDocumentSnapshot { Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs" };
		snapshot.Files.Add(new() { FileName = "/project/Form1.cs", Kind = "Source", Text = "partial class Form1 : System.Windows.Forms.Form\n{\n}\n" });
		snapshot.Files.Add(new() { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = """
			partial class Form1
			{
				private System.ComponentModel.IContainer components = null;
				private void InitializeComponent()
				{
					this.components = new System.ComponentModel.Container();
					this.timer1 = new System.Windows.Forms.Timer(this.components);
					this.button1 = new System.Windows.Forms.Button();
					this.timer1.Interval = 50;
					this.Controls.Add(this.button1);
				}
				private System.Windows.Forms.Timer timer1;
				private System.Windows.Forms.Button button1;
			}
			""" });
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var all = FormsSelection.All(opened.Components);
		Assert.Equal(["button1", "timer1"], all);

		// Nothing at all, as after a click beside the form.
		var none = await client.SetSelectionAsync(1, [], timeout.Token);
		Assert.True(none.Accepted, none.Error);
		Assert.Equal(3, none.Components.Count);
		Assert.True((await client.SetSelectionAsync(1, all, timeout.Token)).Accepted);
		var state = await client.DeleteElementsAsync(1, all, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal(["Form1"], state.Components.Select(item => item.Name));
		var text = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
		Assert.DoesNotContain("timer1", text);
		Assert.DoesNotContain("button1", text);
	}
}
