using System.Text;
using System.Xml.Linq;
using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>Localizable forms: the values of each language stay in its .resx, an edit goes into the file of the edited language, and
/// whatever is not edited keeps every byte.</summary>
public sealed class LocalizationTests
{
	const string Neutral = "/project/Form1.resx", French = "/project/Form1.fr.resx";

	// Line ends, order, comments and quotes that no serializer would write again in this way.
	const string NeutralText = "\uFEFF<?xml version='1.0' encoding=\"utf-8\"?>\r\n<!-- <data name=\"button1.Text\"><value>not this</value></data> -->\r\n<root>\r\n"
		+ "  <assembly alias=\"System.Drawing\" name=\"System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a\" />\r\n"
		+ "  <data  name=\"button1.Text\" xml:space='preserve'><value>Cancel</value></data>\r\n"
		+ "  <data name=\"button1.Location\" type=\"System.Drawing.Point, System.Drawing\">\r\n    <value>12, 20</value>\r\n  </data>\r\n"
		+ "\t<data name=\"button1.Size\" type=\"System.Drawing.Size, System.Drawing\"><value>90, 30</value></data>\r\n"
		+ "  <data name=\"$this.Text\"><value>Title</value><comment>of the window</comment></data>\r\n"
		+ "  <data name=\">>button1.Name\"><value>button1</value></data>\r\n</root>\r\n\r\n";
	const string FrenchText = "<root>\n  <data name=\"button1.Text\" xml:space=\"preserve\">\n    <value>Annuler</value>\n  </data>\n</root>";

	static string Code(bool vb, params string[] statements)
	{
		var (me, end) = vb ? ("Me", "") : ("this", ";");
		var body = string.Join("\n", new[] { $"{me}.button1 = {(vb ? "New" : "new")} System.Windows.Forms.Button(){end}" }
			.Concat(statements.Select(statement => statement.Replace("@", me + ".") + end)).Append($"{me}.Controls.Add({me}.button1){end}").Select(line => "        " + line));
		return vb
			? "Partial Class Form1\n    Inherits System.Windows.Forms.Form\n    Private Sub InitializeComponent()\n" + body + "\n    End Sub\n    Friend WithEvents button1 As System.Windows.Forms.Button\nEnd Class\n"
			: "namespace Sample;\npartial class Form1\n{\n    private void InitializeComponent()\n    {\n" + body + "\n    }\n    private System.Windows.Forms.Button button1;\n}\n";
	}

	static string LocalizableCode(bool vb) => Code(vb, (vb ? "Dim resources As New System.ComponentModel.ComponentResourceManager(GetType(Form1))"
			: "System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(Form1))"),
		$"resources.ApplyResources({(vb ? "Me" : "this")}.button1, \"button1\")", "@button1.Name = \"button1\"", $"resources.ApplyResources({(vb ? "Me" : "this")}, \"$this\")");

	static DesignerDocumentSnapshot Snapshot(bool vb, string code, params (string Name, string Text)[] resources)
	{
		var extension = vb ? ".vb" : ".cs";
		var snapshot = new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension, Language = vb ? "VisualBasic" : "CSharp",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1" + extension, Kind = "Source",
					Text = vb ? "Public Class Form1\nEnd Class\n" : "namespace Sample; partial class Form1 : System.Windows.Forms.Form { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer" + extension, Kind = "Designer", Text = code }
			}
		};
		foreach (var (name, text) in resources)
			snapshot.Files.Add(new DesignerSourceFileSnapshot { FileName = name, Kind = "Resource", Base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) });
		return snapshot;
	}

	static DesignerDocumentSnapshot Version(long version, DesignerDocumentSnapshot snapshot)
	{
		snapshot.Version = version;
		return snapshot;
	}

	static string TextOf(DesignerEditSet edits, string file) => Encoding.UTF8.GetString(Convert.FromBase64String(edits.Files.Single(item => item.FileName == file).Base64));
	static string CodeOf(DesignerEditSet edits) => edits.Files.Single(file => file.Kind == "Designer").Text;
	static string? Entry(DesignerEditSet edits, string file, string key) => XDocument.Parse(TextOf(edits, file).TrimStart('\uFEFF')).Root!.Elements("data")
		.SingleOrDefault(data => (string?)data.Attribute("name") == key)?.Element("value")?.Value;
	static DesignerComponentInfo Component(DesignerSessionState state, string name) => state.Components.Single(component => component.Name == name);
	static string ValueOf(DesignerSessionState state, string component, string property) => Component(state, component).Properties.Single(item => item.Name == property).Value;

	static Task<FormsDesignerHostClient> StartAsync(CancellationToken cancellation)
		=> FormsDesignerHostClient.StartAsync("", "", cancellation, FormsDesignerHostClientTests.HostDll());

	[Theory, InlineData(false), InlineData(true)]
	public async Task ADeletedControl_TakesItsValuesOutOfTheResources(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		Assert.True((await client.OpenAsync(Snapshot(vb, LocalizableCode(vb), (Neutral, NeutralText), (French, FrenchText)), timeout.Token)).Accepted);
		var state = await client.DeleteElementsAsync(1, ["button1"], timeout.Token);
		Assert.True(state.Accepted, state.Error);

		var edits = await client.FlushAsync(1, timeout.Token);
		var start = NeutralText.IndexOf("  <data  name=", StringComparison.Ordinal);
		var title = NeutralText.IndexOf("  <data name=\"$this.Text", StringComparison.Ordinal);
		Assert.Equal(NeutralText[..start] + NeutralText[title..].Replace("  <data name=\">>button1.Name\"><value>button1</value></data>\r\n", ""), TextOf(edits, Neutral));
		Assert.Empty(XDocument.Parse(TextOf(edits, French)).Root!.Elements());
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task APictureThatAnotherControlUses_StaysInTheResources(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var code = Code(vb, (vb ? "Dim resources As New System.ComponentModel.ComponentResourceManager(GetType(Form1))"
			: "System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(Form1))"), "@Text = resources.GetString(\"button1.Text\")");
		Assert.True((await client.OpenAsync(Snapshot(vb, code, (Neutral, NeutralText)), timeout.Token)).Accepted);
		Assert.True((await client.DeleteElementsAsync(1, ["button1"], timeout.Token)).Accepted);
		Assert.Equal(NeutralText, TextOf(await client.FlushAsync(1, timeout.Token), Neutral));
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task WithoutAnEdit_EveryFileKeepsEveryByte(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var snapshot = Snapshot(vb, LocalizableCode(vb), (Neutral, NeutralText), (French, FrenchText));
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.Equal("Annuler", Component(opened, "button1").Text);
		Assert.Equal("Title", Component(opened, "Form1").Text);
		var saved = await client.FlushAsync(1, timeout.Token);
		Assert.Equal(NeutralText, TextOf(saved, Neutral));
		Assert.Equal(FrenchText, TextOf(saved, French));
		// An edit that belongs to the code leaves the resources alone as well.
		await client.SetPropertyAsync(1, "button1", "CausesValidation", "False", timeout.Token);
		saved = await client.FlushAsync(1, timeout.Token);
		Assert.Contains("button1.CausesValidation = ", CodeOf(saved), StringComparison.Ordinal);
		Assert.Equal(NeutralText, TextOf(saved, Neutral));
		Assert.Equal(FrenchText, TextOf(saved, French));
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task AnEdit_GoesIntoTheFileOfItsLanguageOnly(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		Assert.True((await client.OpenAsync(Snapshot(vb, LocalizableCode(vb), (Neutral, NeutralText), (French, FrenchText)), timeout.Token)).Accepted);
		var code = CodeOf(await client.FlushAsync(1, timeout.Token));

		var state = await client.SetPropertyAsync(1, "button1", "Text", "A < B & \"C\"", timeout.Token);
		Assert.Equal("A < B & \"C\"", Component(state, "button1").Text);
		var saved = await client.FlushAsync(1, timeout.Token);
		Assert.Equal(FrenchText.Replace("Annuler", "A &lt; B &amp; \"C\"", StringComparison.Ordinal), TextOf(saved, French));
		Assert.Equal(NeutralText, TextOf(saved, Neutral));
		Assert.Equal(code, CodeOf(saved));

		// The size stays, so French still takes it from the default language.
		state = await client.SetBoundsAsync(1, "button1", 30, 40, 90, 30, timeout.Token);
		Assert.Equal((30, 40), (Component(state, "button1").X, Component(state, "button1").Y));
		await client.SetPropertyAsync(1, "Form1", "Text", "Titre", timeout.Token);
		saved = await client.FlushAsync(1, timeout.Token);
		Assert.Equal("30, 40", Entry(saved, French, "button1.Location"));
		Assert.Null(Entry(saved, French, "button1.Size"));
		Assert.Equal("Titre", Entry(saved, French, "$this.Text"));
		Assert.Contains("<assembly alias=\"System.Drawing\"", TextOf(saved, French), StringComparison.Ordinal);
		Assert.Equal(NeutralText, TextOf(saved, Neutral));
		Assert.Equal(code, CodeOf(saved));

		// The default language still has its own values.
		var french = TextOf(saved, French);
		state = await client.UpdateAsync(Version(2, Snapshot(vb, code, (Neutral, NeutralText))), timeout.Token);
		Assert.Equal(("Cancel", 12, 20), (Component(state, "button1").Text, Component(state, "button1").X, Component(state, "button1").Y));
		await client.SetPropertyAsync(2, "button1", "Text", "Close", timeout.Token);
		saved = await client.FlushAsync(2, timeout.Token);
		Assert.Equal(NeutralText.Replace(">Cancel<", ">Close<", StringComparison.Ordinal), TextOf(saved, Neutral));
		state = await client.UpdateAsync(Version(3, Snapshot(vb, code, (Neutral, TextOf(saved, Neutral)), (French, french))), timeout.Token);
		Assert.Equal(("A < B & \"C\"", 30, 40, "Titre"), (Component(state, "button1").Text, Component(state, "button1").X, Component(state, "button1").Y, Component(state, "Form1").Text));
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task Localizable_MovesTheValuesOfTheCodeToTheDefaultLanguage(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var create = vb ? "New" : "new";
		var plain = Code(vb, $"@button1.Location = {create} System.Drawing.Point(12, 20)", "@button1.Name = \"button1\"",
			$"@button1.Font = {create} System.Drawing.Font(\"No Such Font\", 9.75F, System.Drawing.FontStyle.Bold)",
			$"@button1.Size = {create} System.Drawing.Size(90, 30)", "@button1.Text = \"Cancel\"", $"@ClientSize = {create} System.Drawing.Size(300, 200)", "@Text = \"Title\"");
		var opened = await client.OpenAsync(Snapshot(vb, plain, (Neutral, "<root>\n</root>")), timeout.Token);
		Assert.Equal("False", ValueOf(opened, "Form1", "Localizable"));

		var state = await client.SetPropertyAsync(1, "Form1", "Localizable", "True", timeout.Token);
		Assert.Equal("True", ValueOf(state, "Form1", "Localizable"));
		foreach (var property in new[] { "Text", "Location", "Size", "Font" })
			Assert.Equal(ValueOf(opened, "button1", property), ValueOf(state, "button1", property));
		Assert.Equal((Component(opened, "Form1").Text, Component(opened, "Form1").Width, Component(opened, "Form1").Height),
			(Component(state, "Form1").Text, Component(state, "Form1").Width, Component(state, "Form1").Height));

		var saved = await client.FlushAsync(1, timeout.Token);
		var code = CodeOf(saved);
		foreach (var gone in new[] { "button1.Location", "button1.Text", "button1.Size", "button1.Font", "ClientSize", "\"Title\"" })
			Assert.DoesNotContain(gone, code, StringComparison.Ordinal);
		Assert.Contains("button1.Name = \"button1\"", code, StringComparison.Ordinal);
		Assert.Contains("ComponentResourceManager(" + (vb ? "GetType" : "typeof") + "(Form1))", code, StringComparison.Ordinal);
		Assert.Contains("button1, \"button1\")", code, StringComparison.Ordinal);
		Assert.Contains(", \"$this\")", code, StringComparison.Ordinal);
		Assert.Equal("No Such Font, 9.75pt, style=Bold", Entry(saved, Neutral, "button1.Font"));
		Assert.Equal("300, 200", Entry(saved, Neutral, "$this.ClientSize"));

		// What is written loads again, and its texts then go into the file of a language.
		state = await client.UpdateAsync(Version(2, Snapshot(vb, code, (Neutral, TextOf(saved, Neutral)), (French, "<root>\n</root>"))), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal("Cancel", Component(state, "button1").Text);
		await client.SetPropertyAsync(2, "button1", "Text", "Annuler", timeout.Token);
		var french = await client.FlushAsync(2, timeout.Token);
		Assert.Equal("Annuler", Entry(french, French, "button1.Text"));
		Assert.Equal("Cancel", Entry(french, Neutral, "button1.Text"));
		Assert.Equal(code, CodeOf(french));
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task ANewControl_StartsInTheDefaultLanguage_UnderAKeyOfItsOwn(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		// Entries of a label that was deleted before.
		var neutral = NeutralText.Replace("</root>", "  <data name=\"label1.Text\"><value>Old</value></data>\r\n</root>", StringComparison.Ordinal);
		Assert.True((await client.OpenAsync(Snapshot(vb, LocalizableCode(vb), (Neutral, neutral), (French, FrenchText)), timeout.Token)).Accepted);
		await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Label" }, "label1", 20, 60, cancellationToken: timeout.Token);
		var state = await client.SetPropertyAsync(1, "label1", "Text", "Nom", timeout.Token);
		Assert.Equal("Nom", Component(state, "label1").Text);
		var saved = await client.FlushAsync(1, timeout.Token);
		Assert.Contains("label1, \"label1_1\")", CodeOf(saved), StringComparison.Ordinal);
		Assert.DoesNotContain("label1.Location", CodeOf(saved), StringComparison.Ordinal);
		Assert.Contains("label1.Name = \"label1\"", CodeOf(saved), StringComparison.Ordinal);
		Assert.Equal("20, 60", Entry(saved, Neutral, "label1_1.Location"));
		Assert.Equal("Nom", Entry(saved, French, "label1_1.Text"));
		Assert.Null(Entry(saved, French, "label1_1.Location"));

		state = await client.UpdateAsync(Version(2, Snapshot(vb, CodeOf(saved), (Neutral, TextOf(saved, Neutral)), (French, TextOf(saved, French)))), timeout.Token);
		Assert.Equal(("Nom", 20, 60), (Component(state, "label1").Text, Component(state, "label1").X, Component(state, "label1").Y));
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task Reset_TakesTheValueOfTheDefaultLanguageAgain(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var opened = await client.OpenAsync(Snapshot(vb, LocalizableCode(vb), (Neutral, NeutralText), (French, FrenchText)), timeout.Token);
		// Bold in the Properties pad: French has this value itself.
		Assert.True(Component(opened, "button1").Properties.Single(item => item.Name == "Text").ShouldSerialize);
		Assert.False(Component(opened, "Form1").Properties.Single(item => item.Name == "Text").ShouldSerialize);
		var state = await client.ResetPropertyAsync(1, "button1", "Text", timeout.Token);
		Assert.Equal("Cancel", Component(state, "button1").Text);
		var saved = await client.FlushAsync(1, timeout.Token);
		Assert.Equal("<root>\n</root>", TextOf(saved, French));
		Assert.Equal(NeutralText, TextOf(saved, Neutral));
		Assert.Contains("Form1.resx", (await Assert.ThrowsAnyAsync<Exception>(() => client.ResetPropertyAsync(1, "button1", "Text", timeout.Token))).Message, StringComparison.Ordinal);
	}

	// A .resx as Visual Studio writes it. A form that is not localizable has its long texts and those with line breaks there, too.
	const string VisualStudioText = """
		<?xml version="1.0" encoding="utf-8"?>
		<root>
		  <xsd:schema id="root" xmlns="" xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:msdata="urn:schemas-microsoft-com:xml-msdata">
		    <xsd:element name="root" msdata:IsDataSet="true" />
		  </xsd:schema>
		  <resheader name="resmimetype">
		    <value>text/microsoft-resx</value>
		  </resheader>
		  <resheader name="version">
		    <value>2.0</value>
		  </resheader>
		  <resheader name="reader">
		    <value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value>
		  </resheader>
		  <resheader name="writer">
		    <value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value>
		  </resheader>
		  <data name="$this.Text" xml:space="preserve">
		    <value>From resx</value>
		  </data>
		  <data name="button1.Text" xml:space="preserve">
		    <value>First line
		Second line</value>
		  </data>
		  <data name="comboBox1.Items" xml:space="preserve">
		    <value>One</value>
		  </data>
		  <data name="button1.ToolTip" xml:space="preserve">
		    <value>A tip</value>
		  </data>
		</root>
		""";

	[Theory, InlineData(false), InlineData(true)]
	public async Task TextsFromGetString_AreShown_AndAnEditOfAnotherPropertyKeepsThem(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var me = vb ? "Me" : "this";
		string New(string type) => (vb ? "New " : "new ") + type;
		string[] fromResources = ["@button1.Text = resources.GetString(\"button1.Text\")", "@Text = resources.GetString(\"$this.Text\")",
			$"@toolTip1.SetToolTip({me}.button1, resources.GetString(\"button1.ToolTip\"))",
			vb ? "@comboBox1.Items.AddRange(New Object() {resources.GetString(\"comboBox1.Items\"), \"Two\"})"
				: "@comboBox1.Items.AddRange(new object[] {resources.GetString(\"comboBox1.Items\"), \"Two\"})"];
		var code = Code(vb, [vb ? "Dim resources As New System.ComponentModel.ComponentResourceManager(GetType(Form1))"
				: "System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(Form1))",
			$"@toolTip1 = {New("System.Windows.Forms.ToolTip()")}", $"@comboBox1 = {New("System.Windows.Forms.ComboBox()")}", $"@Controls.Add({me}.comboBox1)", .. fromResources]);

		var opened = await client.OpenAsync(Snapshot(vb, code, (Neutral, VisualStudioText)), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.Equal("From resx", Component(opened, "Form1").Text);
		Assert.Equal("From resx", ValueOf(opened, "Form1", "Text"));
		Assert.Equal("First line\nSecond line", ValueOf(opened, "button1", "Text").ReplaceLineEndings("\n"));
		Assert.Contains(Component(opened, "button1").Properties, property => property.Value == "A tip");

		Assert.True((await client.SetPropertyAsync(1, "button1", "Enabled", "False", timeout.Token)).Accepted);
		Assert.True((await client.SetPropertyAsync(1, "Form1", "MaximizeBox", "False", timeout.Token)).Accepted);
		var edits = await client.FlushAsync(1, timeout.Token);
		Assert.All(fromResources, line => Assert.Contains(line.Replace("@", me + "."), CodeOf(edits)));
		Assert.Equal(VisualStudioText, TextOf(edits, Neutral));

		// A new text goes into the code, as before; the others stay where they are.
		var changed = await client.SetPropertyAsync(1, "Form1", "Text", "Typed", timeout.Token);
		Assert.Equal("Typed", ValueOf(changed, "Form1", "Text"));
		edits = await client.FlushAsync(1, timeout.Token);
		Assert.Contains($"{me}.Text = \"Typed\"", CodeOf(edits));
		Assert.Contains("GetString(\"button1.Text\")", CodeOf(edits));
		Assert.Equal(VisualStudioText, TextOf(edits, Neutral));
	}
}
