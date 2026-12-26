using System.ComponentModel.Design;
using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>The commands of the Format menu, and moving several controls.</summary>
public sealed class LayoutCommandTests
{
	/// <summary>Three buttons of 40 x 23 at x = 10, 70 and 130; button4 of 20 x 20 lies in panel1. The form is 400 x 300 inside.</summary>
	static async Task<FormsDesignerHostClient> OpenAsync(bool vb, CancellationToken cancellation)
	{
		var (me, end, create) = vb ? ("Me.", "", "New") : ("this.", ";", "new");
		var controls = new (string Name, string Type, string Parent, int X, int Y, int Width, int Height)[] {
			("button1", "Button", "", 10, 11, 40, 23), ("button2", "Button", "", 70, 30, 40, 23), ("button3", "Button", "", 130, 50, 40, 23),
			("panel1", "Panel", "", 10, 100, 200, 100), ("button4", "Button", "panel1.", 5, 6, 20, 20)
		};
		var body = string.Concat(controls.SelectMany(c => new[] {
			$"{c.Name} = {create} System.Windows.Forms.{c.Type}()", $"{c.Name}.Location = {create} System.Drawing.Point({c.X}, {c.Y})",
			$"{c.Name}.Size = {create} System.Drawing.Size({c.Width}, {c.Height})", $"{c.Parent}Controls.Add({me}{c.Name})"
		}).Append($"ClientSize = {create} System.Drawing.Size(400, 300)").Select(statement => me + statement + end + "\n"));
		var fields = string.Concat(controls.Select(c => vb ? $"Friend WithEvents {c.Name} As System.Windows.Forms.{c.Type}\n" : $"private System.Windows.Forms.{c.Type} {c.Name};\n"));
		var extension = vb ? ".vb" : ".cs";
		var client = await FormsDesignerHostClient.StartAsync("", "", cancellation, FormsDesignerHostClientTests.HostDll());
		var state = await client.OpenAsync(new() {
			Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension,
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1" + extension, Kind = "Source",
					Text = vb ? "Public Class Form1\nInherits System.Windows.Forms.Form\nEnd Class\n" : "partial class Form1 : System.Windows.Forms.Form { }\n" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer" + extension, Kind = "Designer", Text = vb
					? "Partial Class Form1\nPrivate Sub InitializeComponent()\n" + body + "End Sub\n" + fields + "End Class\n"
					: "partial class Form1\n{\nprivate void InitializeComponent()\n{\n" + body + "}\n" + fields + "}\n" }
			}
		}, cancellation);
		Assert.True(state.Accepted, state.Error);
		return client;
	}

	static readonly string[] Buttons = { "button1", "button2", "button3" };

	/// <summary>Each command alone on the form as it was opened, and the bounds of the three buttons after it.</summary>
	static readonly (CommandID Command, string Expected)[] Commands = {
		(StandardCommands.AlignVerticalCenters, "10,11,40,23 10,30,40,23 10,50,40,23"),
		(StandardCommands.AlignHorizontalCenters, "10,11,40,23 70,11,40,23 130,11,40,23"),
		(StandardCommands.HorizSpaceIncrease, "10,11,40,23 78,30,40,23 146,50,40,23"),
		(StandardCommands.HorizSpaceDecrease, "10,11,40,23 62,30,40,23 114,50,40,23"),
		(StandardCommands.HorizSpaceConcatenate, "10,11,40,23 50,30,40,23 90,50,40,23"),
		// The buttons take 160 of 400: they begin at 120, with their distances.
		(StandardCommands.CenterHorizontally, "120,11,40,23 180,30,40,23 240,50,40,23"),
		(StandardCommands.AlignToGrid, "8,8,40,23 72,32,40,23 128,48,40,23"),
		(StandardCommands.SizeToGrid, "10,11,40,24 70,30,40,24 130,50,40,24"),
	};

	static string Bounds(DesignerSessionState state, params string[] names)
		=> string.Join(" ", names.Select(name => state.Components.Single(component => component.Name == name)).Select(c => $"{c.X},{c.Y},{c.Width},{c.Height}"));

	[Theory, InlineData(false), InlineData(true)]
	public async Task ACommandOfTheFormatMenu_LaysOutThreeButtons(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(vb, timeout.Token);
		var original = new[] { (10, 11), (70, 30), (130, 50) };
		foreach (var (command, expected) in Commands) {
			var state = await client.ApplyLayoutAsync(1, LayoutOperations.Of(command)!, Buttons, 0, 0, timeout.Token);
			Assert.Equal((command, expected), (command, Bounds(state, Buttons)));
			for (var index = 0; index < 3; index++)
				await client.SetBoundsAsync(1, Buttons[index], original[index].Item1, original[index].Item2, 40, 23, timeout.Token);
		}
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task MovedControls_KeepTheirDistances_InEachParent(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(vb, timeout.Token);
		var state = await client.ApplyLayoutAsync(1, "move", ["button1", "button2", "button4"], -20, -8, timeout.Token);
		Assert.Equal("-10,3,40,23 50,22,40,23 -15,-2,20,20", Bounds(state, "button1", "button2", "button4"));
		var text = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
		Assert.Contains($"button1.Location = {(vb ? "New" : "new")} System.Drawing.Point(-10, 3)", text);
		// button4 goes with its panel, once.
		state = await client.ApplyLayoutAsync(1, "move", ["button4", "panel1"], 20, 8, timeout.Token);
		Assert.Equal("30,108,200,100 -15,-2,20,20", Bounds(state, "panel1", "button4"));
	}
}
