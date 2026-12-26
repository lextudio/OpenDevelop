using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>The order of the Controls.Add lines is the order from front to back.</summary>
public sealed partial class ControlOrderTests
{
	const string Plain = "this.panel1.Controls.Add(this.inner1);\nthis.panel1.Controls.Add(this.inner2);\nthis.panel1.Name = \"panel1\";\n";

	static DesignerDocumentSnapshot Snapshot(bool vb, string ofForm, string ofPanel = Plain)
	{
		string[] names = ["button1", "button2", "button3", "inner1", "inner2"];
		var body = "this.panel1 = new System.Windows.Forms.Panel();\n" + String.Concat(names.Select(name => $"this.{name} = new System.Windows.Forms.Button();\n")) + "this.SuspendLayout();\n//\n// panel1\n//\n" + ofPanel
			+ String.Concat(names.Select(name => $"//\n// {name}\n//\nthis.{name}.Name = \"{name}\";\n")) + "//\n// Form1\n//\n" + ofForm + "this.Name = \"Form1\";\nthis.ResumeLayout(false);\n";
		var fields = names.Select(name => (name, type: "System.Windows.Forms.Button")).Prepend(("panel1", "System.Windows.Forms.Panel"));
		string Vb(string text) => text.Replace("//", "'").Replace("this", "Me").Replace("new ", "New ").Replace("false", "False").Replace(";", "");
		var extension = vb ? ".vb" : ".cs";
		return new DesignerDocumentSnapshot { Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension, Files = {
			new() { FileName = "/project/Form1" + extension, Kind = "Source", Text = vb ? "Public Class Form1\nEnd Class\n" : "partial class Form1 : System.Windows.Forms.Form { }" },
			new() { FileName = "/project/Form1.Designer" + extension, Kind = "Designer", Text = vb
				? "Partial Class Form1\nInherits System.Windows.Forms.Form\nPrivate Sub InitializeComponent()\n" + Vb(body) + "End Sub\n" + String.Concat(fields.Select(field => $"Friend {field.Item1} As {field.Item2}\n")) + "End Class\n"
				: "partial class Form1\n{\nprivate void InitializeComponent()\n{\n" + body + "}\n" + String.Concat(fields.Select(field => $"private {field.Item2} {field.Item1};\n")) + "}\n" } } };
	}

	static string Lines(params string[] controls) => String.Concat(controls.Select(name => $"this.Controls.Add(this.{name});\n"));
	static string TextOf(DesignerDocumentSnapshot snapshot) => snapshot.Files.Single(file => file.Kind == "Designer").Text;
	static async Task<string> TextAsync(FormsDesignerHostClient client, long version, CancellationToken token) => (await client.FlushAsync(version, token)).Files.Single(file => file.Kind == "Designer").Text;

	/// <summary>The lines without "this.", semicolons and indentation.</summary>
	static string[] Bare(string text) => text.Split('\n').Select(line => line.Trim().TrimEnd(';').Replace("this.", "").Replace("Me.", "")).Where(line => line.Length > 0).ToArray();

	static string[] Adds(string text, string parent = "") => Bare(text).Where(line => line.StartsWith(parent + "Controls.", StringComparison.Ordinal)).Select(line => line[(parent.Length + 9)..]).ToArray();

	static string[] Children(DesignerSessionState state, string parent = "Form1") => Find(state.Tree!, parent)!.Children.Select(child => child.Name).ToArray();

	static DesignerElementNode? Find(DesignerElementNode node, string name) => node.Name == name ? node : node.Children.Select(child => Find(child, name)).FirstOrDefault(found => found != null);

	static async Task<FormsDesignerHostClient> OpenAsync(DesignerDocumentSnapshot snapshot, CancellationToken token)
	{
		var client = await FormsDesignerHostClient.StartAsync("", "", token, FormsDesignerHostClientTests.HostDll());
		var state = await client.OpenAsync(snapshot, token);
		Assert.True(state.Accepted, state.Error);
		return client;
	}

	/// <summary>The source, loaded again, gives the order that was on the surface.</summary>
	static async Task AssertLoadsAsync(FormsDesignerHostClient client, DesignerDocumentSnapshot snapshot, DesignerSessionState state, string parent, CancellationToken token)
	{
		var text = await TextAsync(client, snapshot.Version, token);
		snapshot.Files.Single(file => file.Kind == "Designer").Text = text;
		snapshot.Version++;
		Assert.Equal(Children(state, parent), Children(await client.UpdateAsync(snapshot, token), parent));
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task OnlyTheLineOfTheControl_Moves(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb, Lines("button1", "button2", "button3", "panel1"));
		using var client = await OpenAsync(snapshot, timeout.Token);
		var before = Bare(TextOf(snapshot));

		var state = await client.SetZOrderAsync(1, "button3", true, timeout.Token);
		var text = await TextAsync(client, 1, timeout.Token);
		Assert.Equal(["Add(button3)", "Add(button1)", "Add(button2)", "Add(panel1)"], Adds(text));
		Assert.Equal(before.Where(line => line != "Controls.Add(button3)"), Bare(text).Where(line => line != "Controls.Add(button3)"));
		Assert.Equal(["button3", "button1", "button2", "panel1"], Children(state));

		state = await client.SetZOrderAsync(1, "button1", false, timeout.Token);
		Assert.Equal(["Add(button3)", "Add(button2)", "Add(panel1)", "Add(button1)"], Adds(await TextAsync(client, 1, timeout.Token)));
		// The comment above the lines of the panel stays there, though its first line goes.
		state = await client.SetZOrderAsync(1, "inner1", false, timeout.Token);
		text = await TextAsync(client, 1, timeout.Token);
		Assert.Equal(["Add(inner2)", "Add(inner1)"], Adds(text, "panel1."));
		var lines = Bare(text);
		var mark = vb ? "'" : "//";
		Assert.Equal([mark, mark + " panel1", mark, "panel1.Controls.Add(inner2)", "panel1.Controls.Add(inner1)"], lines.Skip(Array.IndexOf(lines, mark + " panel1") - 1).Take(5));
		await AssertLoadsAsync(client, snapshot, state, "panel1", timeout.Token);
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task WhatIsInFrontAlready_IsNotWritten(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb, Lines("button1", "button2"));
		using var client = await OpenAsync(snapshot, timeout.Token);
		await client.SetZOrderAsync(1, "button1", true, timeout.Token);
		Assert.Equal(TextOf(snapshot), await TextAsync(client, 1, timeout.Token));
	}

	/// <summary>Lines that are not plain stay, and so does what an older version wrote.</summary>
	[Theory]
	[InlineData(false, "this.Controls.AddRange(new System.Windows.Forms.Control[] { this.button1, this.button2 });\n", "SetChildIndex(button2, 0)")]
	[InlineData(true, "this.Controls.AddRange(New System.Windows.Forms.Control() { this.button1, this.button2 });\n", "SetChildIndex(button2, 0)")]
	[InlineData(false, "this.Controls.Add(this.button1);\nthis.Controls.Add(this.button2);\nthis.Controls.SetChildIndex(this.button1, 0);\n", "SetChildIndex(button2, 0)")]
	[InlineData(true, "this.Controls.Add(this.button1);\nthis.Controls.Add(this.button2);\nthis.Controls.SetChildIndex(this.button1, 0);\n", "SetChildIndex(button2, 0)")]
	[InlineData(false, "this.Controls.Add(this.button1);\nthis.Controls.Add(this.button2);\nthis.Controls.SetChildIndex(this.button2, 1);\n", "Add(button1)")]
	[InlineData(true, "this.Controls.Add(this.button1);\nthis.Controls.Add(this.button2);\nthis.Controls.SetChildIndex(this.button2, 1);\n", "Add(button1)")]
	public async Task OtherLines_AreUnderstood(bool vb, string lines, string last)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb, lines);
		using var client = await OpenAsync(snapshot, timeout.Token);
		var state = await client.SetZOrderAsync(1, "button2", true, timeout.Token);
		Assert.Equal(["button2", "button1"], Children(state));
		Assert.Equal(last, Adds(await TextAsync(client, 1, timeout.Token))[^1]);
		await AssertLoadsAsync(client, snapshot, state, "Form1", timeout.Token);
	}

	/// <summary>Older versions wrote a new control at the end, created after the others had been added.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task AControlThatIsCreatedLater_CanComeToTheFront(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb, Lines("button1", "button2"));
		var file = snapshot.Files.Single(item => item.Kind == "Designer");
		var (created, added) = vb ? ("Me.button2 = New System.Windows.Forms.Button()\n", "Me.Controls.Add(Me.button2)\n") : ("this.button2 = new System.Windows.Forms.Button();\n", "this.Controls.Add(this.button2);\n");
		var named = vb ? "Me.button2.Name = \"button2\"\n" : "this.button2.Name = \"button2\";\n";
		file.Text = file.Text.Replace(created, "").Replace(named, "").Replace(added, created + named + added);
		using var client = await OpenAsync(snapshot, timeout.Token);
		var state = await client.SetZOrderAsync(1, "button2", true, timeout.Token);
		var lines = Bare(await TextAsync(client, 1, timeout.Token));
		Assert.Equal(["Add(button2)", "Add(button1)"], Adds(String.Join('\n', lines)));
		Assert.True(Array.FindIndex(lines, line => line.StartsWith("button2 = ")) < Array.IndexOf(lines, "Controls.Add(button2)"));
		await AssertLoadsAsync(client, snapshot, state, "Form1", timeout.Token);
	}
}
