using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>Properties of an object that a control has, such as FlatAppearance.BorderSize.</summary>
public sealed class PartPropertyTests
{
	static DesignerDocumentSnapshot Snapshot(bool vb, string extra = "")
	{
		var (me, end, create) = vb ? ("Me", "", "New") : ("this", ";", "new");
		var body = $"{me}.button1 = {create} System.Windows.Forms.Button(){end}\n{me}.button1.Name = \"button1\"{end}\n{extra}{me}.Controls.Add({me}.button1){end}\n{me}.ResumeLayout({(vb ? "False" : "false")}){end}\n";
		var extension = vb ? ".vb" : ".cs";
		var snapshot = new DesignerDocumentSnapshot { Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1" + extension };
		snapshot.Files.Add(new() { FileName = snapshot.DesignerFileName, Kind = "Designer", Text = vb
			? "Partial Class Form1\nInherits System.Windows.Forms.Form\nPrivate Sub InitializeComponent()\n" + body + "End Sub\nFriend button1 As System.Windows.Forms.Button\nEnd Class\n"
			: "partial class Form1 : System.Windows.Forms.Form\n{\nprivate void InitializeComponent()\n{\n" + body + "}\nprivate System.Windows.Forms.Button button1;\n}\n" });
		return snapshot;
	}

	static async Task<string> TextAsync(FormsDesignerHostClient client, CancellationToken cancellation) => (await client.FlushAsync(1, cancellation)).Files.Single().Text;

	static DesignerPropertyInfo Row(DesignerSessionState state, string name)
	{
		Assert.True(state.Accepted, state.Error);
		return state.Components.Single(item => item.Name == "button1").Properties.Single(item => item.Name == name);
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task APartOfAControl_IsShownSetAndReset(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var state = await client.OpenAsync(Snapshot(vb), timeout.Token);
		var row = Row(state, "FlatAppearance.BorderSize");
		Assert.Equal(("BorderSize", "1", "Number", false, false), (row.DisplayName, row.Value, row.Kind, row.IsReadOnly, row.ShouldSerialize));

		row = Row(await client.SetPropertyAsync(1, "button1", "FlatAppearance.BorderSize", "10", timeout.Token), "FlatAppearance.BorderSize");
		Assert.Equal(("10", true), (row.Value, row.ShouldSerialize));
		Assert.Equal("Red", Row(await client.SetPropertyAsync(1, "button1", "FlatAppearance.BorderColor", "Red", timeout.Token), "FlatAppearance.BorderColor").Value);
		var text = await TextAsync(client, timeout.Token);
		Assert.Contains("button1.FlatAppearance.BorderSize = 10", text);
		Assert.True(text.IndexOf("BorderSize", StringComparison.Ordinal) < text.IndexOf("Controls.Add", StringComparison.Ordinal), text);

		// The line that is there is changed.
		await client.SetPropertyAsync(1, "button1", "FlatAppearance.BorderSize", "3", timeout.Token);
		text = await TextAsync(client, timeout.Token);
		Assert.Contains("button1.FlatAppearance.BorderSize = 3", text);
		Assert.Equal(2, text.Split("BorderSize").Length);

		row = Row(await client.ResetPropertyAsync(1, "button1", "FlatAppearance.BorderSize", timeout.Token), "FlatAppearance.BorderSize");
		Assert.Equal(("1", false), (row.Value, row.ShouldSerialize));
		Assert.DoesNotContain("BorderSize", await TextAsync(client, timeout.Token));
		Assert.Contains("BorderColor", await TextAsync(client, timeout.Token));

		// A value that the button refuses changes nothing.
		var refused = await Record.ExceptionAsync(async () => Assert.False((await client.SetPropertyAsync(1, "button1", "FlatAppearance.BorderSize", "-1", timeout.Token)).Accepted));
		Assert.DoesNotContain("BorderSize", await TextAsync(client, timeout.Token));
		Assert.False(refused is Xunit.Sdk.XunitException, "Accepted -1.");
	}
}
