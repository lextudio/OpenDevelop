using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>Deleting and renaming components with names that also mean something else, or that are spelled otherwise.</summary>
public sealed class ComponentNameTests
{
	static async Task<(FormsDesignerHostClient Client, DesignerSessionState State)> OpenAsync(bool vb, string statements, (string Name, string Type)[] fields, string code, CancellationToken cancellation)
	{
		var body = string.Concat(fields.Select(field => vb ? $"Me.{field.Name} = New System.Windows.Forms.{field.Type}()\n" : $"this.{field.Name} = new System.Windows.Forms.{field.Type}();\n")) + statements;
		var declarations = string.Concat(fields.Select(field => vb ? $"Friend WithEvents {field.Name} As System.Windows.Forms.{field.Type}\n" : $"private System.Windows.Forms.{field.Type} {field.Name};\n"));
		var extension = vb ? ".vb" : ".cs";
		var client = await FormsDesignerHostClient.StartAsync("", "", cancellation, FormsDesignerHostClientTests.HostDll());
		var state = await client.OpenAsync(new() {
			Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension,
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1" + extension, Kind = "Source",
					Text = vb ? "Public Class Form1\nInherits System.Windows.Forms.Form\n" + code + "End Class\n" : "partial class Form1 : System.Windows.Forms.Form\n{\n" + code + "}\n" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer" + extension, Kind = "Designer", Text = vb
					? "Partial Class Form1\nPrivate Sub InitializeComponent()\n" + body + "End Sub\n" + declarations + "End Class\n"
					: "partial class Form1\n{\nprivate void InitializeComponent()\n{\n" + body + "}\n" + declarations + "}\n" }
			}
		}, cancellation);
		Assert.True(state.Accepted, state.Error);
		return (client, state);
	}

	static async Task<(string Designer, string Code)> TextsAsync(FormsDesignerHostClient client, CancellationToken cancellation)
	{
		var files = (await client.FlushAsync(1, cancellation)).Files;
		return (files.Single(file => file.Kind == "Designer").Text.WithoutSelf(), files.Single(file => file.Kind == "Source").Text);
	}

	static readonly (string, string)[] Fields = { ("Value", "TextBox"), ("Image", "PictureBox"), ("number1", "NumericUpDown"), ("button1", "Button") };

	static string Statements(bool vb) => vb
		? "Me.number1.Value = 5\nMe.button1.Image = Nothing\nMe.Value.Text = \"v\"\nMe.Controls.Add(Me.number1)\nMe.Controls.Add(Me.button1)\nMe.Controls.Add(Me.Value)\nMe.Controls.Add(Me.Image)\n"
		: "this.number1.Value = 5;\nthis.button1.Image = null;\nthis.Value.Text = \"v\";\nthis.Controls.Add(this.number1);\nthis.Controls.Add(this.button1);\nthis.Controls.Add(this.Value);\nthis.Controls.Add(this.Image);\n";

	[Theory, InlineData(false), InlineData(true)]
	public async Task APropertyWithTheNameOfADeletedComponent_Stays(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var (client, _) = await OpenAsync(vb, Statements(vb), Fields, "", timeout.Token);
		using (client) {
			Assert.True((await client.DeleteElementsAsync(1, ["Value", "Image"], timeout.Token)).Accepted);
			var (designer, _) = await TextsAsync(client, timeout.Token);
			Assert.Contains("number1.Value = 5", designer);
			Assert.Contains(vb ? "button1.Image = Nothing" : "button1.Image = null", designer);
			Assert.DoesNotContain("Value.Text", designer);
			Assert.DoesNotContain("PictureBox", designer);
			Assert.DoesNotContain("TextBox", designer);
			Assert.Equal(2, designer.Split("Controls.Add(").Length - 1);
		}
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task ARename_LeavesPropertiesAndLocalsOfThatName(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var code = vb ? "Sub A(Value As String)\nValue = Me.Value.Text\nEnd Sub\nSub B()\nnumber1.Value = 1\nValue.Text = \"\"\nEnd Sub\n"
			: "void A(string Value) { Value = this.Value.Text; }\nvoid B() { number1.Value = 1; Value.Text = \"\"; }\n";
		var (client, _) = await OpenAsync(vb, Statements(vb), Fields, code, timeout.Token);
		using (client) {
			Assert.True((await client.RenameAsync(1, "Value", "amount", timeout.Token)).Accepted);
			var (designer, source) = await TextsAsync(client, timeout.Token);
			Assert.Contains("number1.Value = 5", designer);
			Assert.Contains("amount.Text = \"v\"", designer);
			Assert.Contains("Controls.Add(amount)", designer);
			Assert.Contains(vb ? "WithEvents amount As" : "TextBox amount;", designer);
			Assert.Contains(vb ? "Value = Me.amount.Text" : "Value = this.amount.Text", source);
			Assert.Contains("number1.Value = 1", source);
			Assert.Contains("amount.Text = \"\"", source);
		}
	}

	[Fact]
	public async Task OtherCapitals_AreTheSameNameInVisualBasic()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var (client, state) = await OpenAsync(true, "Me.button1.Text = \"Go\"\nme.BUTTON1.Location = New System.Drawing.Point(30, 40)\nMe.Controls.Add(Me.button1)\nMe.Controls.Add(Me.Label1)\n",
			[("Button1", "Button"), ("Label1", "Label")], "", timeout.Token);
		using (client) {
			var button = state.Components.Single(component => component.Name == "Button1");
			Assert.Equal(("Go", 30, 40), (button.Text, button.X, button.Y));
			Assert.True((await client.SetPropertyAsync(1, "Button1", "Text", "Stop", timeout.Token)).Accepted);
			Assert.Single((await TextsAsync(client, timeout.Token)).Designer.Split('\n'), line => line.Contains("Button1.Text"));
			Assert.True((await client.DeleteElementsAsync(1, ["Button1"], timeout.Token)).Accepted);
			var (designer, _) = await TextsAsync(client, timeout.Token);
			Assert.DoesNotContain("button1", designer, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("Controls.Add(Label1)", designer);
		}
	}

	/// <summary>A page that the designer of the TabControl adds itself, for which the host makes the name.</summary>
	[Theory]
	[InlineData(false, "tabPage1", "tabPage2")]
	[InlineData(true, "TabPage1", "TabPage2")]
	[InlineData(true, "tabPage1", "TabPage2")]
	public async Task ANewPage_IsNamedAsInVisualStudio(bool vb, string first, string second)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var (self, end) = vb ? ("Me", "\n") : ("this", ";\n");
		var (client, _) = await OpenAsync(vb, $"{self}.tabs.Controls.Add({self}.{first}){end}{self}.Controls.Add({self}.tabs){end}", [("tabs", "TabControl"), (first, "TabPage")], "", timeout.Token);
		using (client) {
			var verb = (await client.ListVerbsAsync(1, "tabs", timeout.Token)).Items.First(item => item.Text.Contains("Add", StringComparison.OrdinalIgnoreCase));
			var state = await client.InvokeVerbAsync(1, "tabs", verb.Index, timeout.Token);
			Assert.True(state.Accepted, state.Error);
			Assert.Equal([first, second], state.Components.Where(component => component.Type.EndsWith(".TabPage")).Select(component => component.Name).Order());
			Assert.Contains($"Controls.Add({second})", (await TextsAsync(client, timeout.Token)).Designer);
		}
	}

	[Theory]
	[InlineData(false, "new System.Windows.Forms.Control[] { this.a, this.b }", "new System.Windows.Forms.Control[] {")]
	[InlineData(false, "new System.Windows.Forms.Control[2] { this.a, this.b }", "new System.Windows.Forms.Control[] {")]
	[InlineData(false, "new[] { a, b }", "new[] {")]
	[InlineData(false, "[a, b]", "[")]
	[InlineData(false, "a, b", "(")]
	[InlineData(true, "New System.Windows.Forms.Control() {Me.a, Me.b}", "New System.Windows.Forms.Control() {")]
	[InlineData(true, "New System.Windows.Forms.Control(1) {Me.a, Me.b}", "New System.Windows.Forms.Control() {")]
	[InlineData(true, "{a, b}", "{")]
	public async Task OnlyTheDeletedControl_LeavesTheList(bool vb, string list, string before)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var (client, _) = await OpenAsync(vb, (vb ? "Me" : "this") + ".Controls.AddRange(" + list + ")" + (vb ? "\n" : ";\n"), [("a", "Button"), ("b", "Button")], "", timeout.Token);
		using (client) {
			Assert.True((await client.DeleteElementsAsync(1, ["a"], timeout.Token)).Accepted);
			var line = Assert.Single((await TextsAsync(client, timeout.Token)).Designer.Split('\n'), line => line.Contains("AddRange"));
			Assert.Contains((before + "b").Replace(" ", ""), line.Replace(" ", ""));
			Assert.DoesNotContain(",", line);
		}
	}

	public static TheoryData<bool, string> Lists => new() {
		{ false, "new System.Windows.Forms.ToolStripItem[] { this.a, this.b }" }, { false, "new[] { a, b }" }, { false, "[a, b]" }, { false, "a, b" },
		{ true, "New System.Windows.Forms.ToolStripItem() {Me.a, Me.b}" }, { true, "{a, b}" }, { true, "a, b" }
	};

	[Theory, MemberData(nameof(Lists))]
	public async Task EveryListOfAddRange_IsRead(bool vb, string list)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var (self, end) = vb ? ("Me", "\n") : ("this", ";\n");
		var (client, state) = await OpenAsync(vb, $"{self}.Controls.AddRange({list.Replace("ToolStripItem", "Control")}){end}", [("a", "Button"), ("b", "Button")], "", timeout.Token);
		using (client)
			Assert.Equal(["a", "b"], state.Tree!.Children.Select(node => node.Name));
	}

	[Theory, MemberData(nameof(Lists))]
	public async Task ANewOrderOfItems_IsWrittenInEveryList(bool vb, string list)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var (self, end) = vb ? ("Me", "\n") : ("this", ";\n");
		var (client, _) = await OpenAsync(vb, $"{self}.strip.Items.AddRange({list}){end}{self}.Controls.Add({self}.strip){end}",
			[("strip", "ToolStrip"), ("a", "ToolStripButton"), ("b", "ToolStripButton")], "", timeout.Token);
		using (client) {
			Assert.True((await client.ReorderToolStripItemAsync(1, "b", 0, timeout.Token)).Accepted);
			var line = Assert.Single((await TextsAsync(client, timeout.Token)).Designer.Split('\n'), line => line.Contains("AddRange"));
			Assert.Contains("b,a", line.Replace(" ", ""));
		}
	}
}
