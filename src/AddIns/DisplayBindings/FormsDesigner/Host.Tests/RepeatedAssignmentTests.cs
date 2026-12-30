using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>A property that hand-edited code assigns twice: the last assignment decides, so an edit has to change that one.</summary>
public sealed class RepeatedAssignmentTests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task AnEdit_ChangesTheLastAssignment(bool vb)
	{
		var (me, end, create) = vb ? ("Me", "", "New") : ("this", ";", "new");
		var body = string.Join("\n", new[] {
			$"button1 = {create} System.Windows.Forms.Button()", "button1.Text = \"first\"", "button1.Text = \"second\"",
			$"ClientSize = {create} System.Drawing.Size(200, 100)", $"ClientSize = {create} System.Drawing.Size(300, 200)", "Controls.Add(" + me + ".button1)"
		}.Select(statement => $"{me}.{statement}{end}"));
		// The other method comes later in the file, but is no part of the design.
		var text = vb
			? $"Partial Class Form1\nInherits System.Windows.Forms.Form\nPrivate Sub InitializeComponent()\n{body}\nEnd Sub\nPrivate Sub Other()\nMe.button1.Text = \"other\"\nEnd Sub\nFriend WithEvents button1 As System.Windows.Forms.Button\nEnd Class\n"
			: $"namespace Sample;\npartial class Form1\n{{\nprivate void InitializeComponent()\n{{\n{body}\n}}\nvoid Other()\n{{\nthis.button1.Text = \"other\";\n}}\nprivate System.Windows.Forms.Button button1;\n}}\n";
		var extension = vb ? ".vb" : ".cs";
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var state = await client.OpenAsync(new() {
			Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension,
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1" + extension, Kind = "Source",
					Text = vb ? "Public Class Form1\nEnd Class\n" : "namespace Sample; partial class Form1 : System.Windows.Forms.Form { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer" + extension, Kind = "Designer", Text = text }
			}
		}, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal("second", Text(state));

		state = await client.SetPropertyAsync(state.Version, "button1", "Text", "third", timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal("third", Text(state));
		var saved = (await client.FlushAsync(state.Version, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
		Assert.Equal(text.Replace("\"second\"", "\"third\""), saved);

		static string Text(DesignerSessionState state) => state.Components.Single(component => component.Name == "button1").Properties.Single(item => item.Name == "Text").Value;
	}
}
