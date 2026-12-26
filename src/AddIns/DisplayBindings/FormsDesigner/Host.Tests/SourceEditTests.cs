using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>Edits of sources that a user or another tool wrote, which do not look as this designer writes them.</summary>
public sealed class SourceEditTests
{
	/// <summary>button1 and button2, declared together and without a size, and a grid with a column.</summary>
	static async Task<FormsDesignerHostClient> OpenAsync(bool vb, CancellationToken cancellation)
	{
		var (me, end, create) = vb ? ("Me.", "", "New") : ("this.", ";", "new");
		var body = string.Concat(new[] {
			$"button1 = {create} System.Windows.Forms.Button()", $"button2 = {create} System.Windows.Forms.Button()", $"grid1 = {create} System.Windows.Forms.DataGridView()",
			$"nameColumn = {create} System.Windows.Forms.DataGridViewTextBoxColumn()", "nameColumn.HeaderText = \"Name\"", $"grid1.Columns.Add({me}nameColumn)",
			$"button1.Location = {create} System.Drawing.Point(10, 10)", $"Controls.Add({me}button1)", $"Controls.Add({me}button2)", $"Controls.Add({me}grid1)"
		}.Select(statement => me + statement + end + "\n"));
		var extension = vb ? ".vb" : ".cs";
		var client = await FormsDesignerHostClient.StartAsync("", "", cancellation, FormsDesignerHostClientTests.HostDll());
		var state = await client.OpenAsync(new() {
			Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension,
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1" + extension, Kind = "Source",
					Text = vb ? "Public Class Form1\nInherits System.Windows.Forms.Form\nDim Label1 As Integer\nEnd Class\n" : "partial class Form1 : System.Windows.Forms.Form\n{\nint label1;\n}\n" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer" + extension, Kind = "Designer", Text = vb
					? "Partial Class Form1\nPrivate Sub InitializeComponent()\n" + body + "End Sub\nFriend WithEvents button1, button2 As System.Windows.Forms.Button\nFriend WithEvents grid1 As System.Windows.Forms.DataGridView\nFriend WithEvents nameColumn As System.Windows.Forms.DataGridViewTextBoxColumn\nEnd Class\n"
					: "partial class Form1\n{\nprivate void InitializeComponent()\n{\n" + body + "}\nprivate System.Windows.Forms.Button button1, button2;\nprivate System.Windows.Forms.DataGridView grid1;\nprivate System.Windows.Forms.DataGridViewTextBoxColumn nameColumn;\n}\n" }
			}
		}, cancellation);
		Assert.True(state.Accepted, state.Error);
		Assert.Contains("label1", state.MemberNames, StringComparer.OrdinalIgnoreCase);
		return client;
	}

	static async Task<string> TextAsync(FormsDesignerHostClient client, CancellationToken cancellation)
		=> (await client.FlushAsync(1, cancellation)).Files.Single(file => file.Kind == "Designer").Text.WithoutSelf();

	[Theory, InlineData(false), InlineData(true)]
	public async Task ANameOfTheUsersCode_IsNotGivenToAControl(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(vb, timeout.Token);
		var label = new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Label" };
		var refused = await Assert.ThrowsAnyAsync<Exception>(() => client.AddElementAsync(1, "Form1", label, "label1", 10, 10, cancellationToken: timeout.Token));
		Assert.Contains("already exists", refused.Message);
		Assert.True((await client.AddElementAsync(1, "Form1", label, "label2", 10, 10, cancellationToken: timeout.Token)).Accepted);
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task ADeletedControl_TakesItsColumns_AndLeavesWhatWasDeclaredWithIt(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(vb, timeout.Token);
		var state = await client.DeleteElementsAsync(1, ["button1", "grid1"], timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal(["Form1", "button2"], state.Components.Select(component => component.Name).Order(StringComparer.Ordinal));
		var text = await TextAsync(client, timeout.Token);
		Assert.DoesNotContain("button1", text);
		Assert.DoesNotContain("grid1", text);
		Assert.DoesNotContain("nameColumn", text);
		Assert.Contains(vb ? "Friend WithEvents button2 As System.Windows.Forms.Button\n" : "private System.Windows.Forms.Button button2;\n", text);
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task AControlWithoutASize_IsMoved_AndAFontAsVisualStudioShowsIt_IsTaken(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(vb, timeout.Token);
		await client.SetBoundsAsync(1, "button1", 40, 50, 90, 30, timeout.Token);
		await client.SetBoundsAsync(1, "button2", 40, 90, 80, 30, timeout.Token);
		var state = await client.SetPropertyAsync(1, "button1", "Font", "Arial, 12pt, style=Bold, Italic", timeout.Token);
		Assert.Equal("Arial, 12, Bold, Italic", state.Components.Single(component => component.Name == "button1").Properties.Single(property => property.Name == "Font").Value);
		var text = await TextAsync(client, timeout.Token);
		var create = vb ? "New" : "new";
		foreach (var line in new[] { $"button1.Location = {create} System.Drawing.Point(40, 50)", $"button1.Size = {create} System.Drawing.Size(90, 30)", $"button2.Location = {create} System.Drawing.Point(40, 90)", $"button2.Size = {create} System.Drawing.Size(80, 30)" })
			Assert.Single(text.Split('\n'), candidate => candidate.Trim().TrimEnd(';') == line);
	}
}
