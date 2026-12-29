using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>A form derived from another form shows the controls of its base form, locked as in Visual Studio.</summary>
public sealed class InheritedFormTests
{
	const string Fixture = "FormsDesigner.CustomControlFixture";

	/// <summary>Form1 derived from <paramref name="baseName"/>, which only the primary file names. It has the button okButton and what
	/// <paramref name="statements"/> say.</summary>
	internal static DesignerDocumentSnapshot Snapshot(bool vb, string baseName, string head = "", string fields = "", params string[] statements)
	{
		var (me, end, create) = vb ? ("Me", "", "New") : ("this", ";", "new");
		var body = string.Join("\n", statements.Append("okButton.Location = " + create + " System.Drawing.Point(20, 200)")
			.Append("okButton.Size = " + create + " System.Drawing.Size(75, 23)").Append("okButton.Text = \"Derived\"").Append("Controls.Add(" + me + ".okButton)")
			.Append("Text = \"Form1\"").Select(statement => $"{me}.{statement}{end}"));
		var text = vb
			? "Partial Class Form1\nPrivate Sub InitializeComponent()\nMe.okButton = New System.Windows.Forms.Button()\n" + body
				+ "\nEnd Sub\nFriend WithEvents okButton As System.Windows.Forms.Button\n" + fields + "\nEnd Class\n"
			: "namespace Sample.Forms\n{\npartial class Form1\n{\nprivate void InitializeComponent()\n{\nthis.okButton = new System.Windows.Forms.Button();\n" + body
				+ "\n}\nprivate System.Windows.Forms.Button okButton;\n" + fields + "\n}\n}\n";
		var primary = vb ? head + "\nPublic Class Form1\nInherits " + baseName + "\nEnd Class\n"
			: head + "\nnamespace Sample.Forms\n{\npublic partial class Form1 : " + baseName + "\n{\n}\n}\n";
		var extension = vb ? ".vb" : ".cs";
		return new() {
			Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension,
			ProjectAssemblyPath = FormsDesignerHostClientTests.CustomControlFixtureDll(),
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1" + extension, Kind = "Source", Text = primary },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer" + extension, Kind = "Designer", Text = text }
			}
		};
	}

	static async Task<FormsDesignerHostClient> StartAsync(CancellationToken cancellation)
		=> await FormsDesignerHostClient.StartAsync("", "", cancellation, FormsDesignerHostClientTests.HostDll());

	static DesignerComponentInfo Component(DesignerSessionState state, string name) => state.Components.Single(item => item.Name == name);

	static async Task<string> FlushAsync(FormsDesignerHostClient client, CancellationToken cancellation)
		=> (await client.FlushAsync(1, cancellation)).Files.Single(file => file.Kind == "Designer").Text;

#if !MICROSOFT_FORMS_DESIGNER_HOST
	/// <summary>The base form is in the program itself: its start, which registers the platform of the process, must not run in the host.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task ABaseFormOfAProgram_IsShown(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var snapshot = Snapshot(vb, "FormsDesigner.ProgramFixture.BaseForm", "", "",
			"ClientSize = " + (vb ? "New" : "new") + " System.Drawing.Size(500, 300)");
		snapshot.ProjectAssemblyPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
			"../../../ProgramFixture/bin/Debug/net11.0-windows/FormsDesigner.ProgramFixture.dll"));
		snapshot.TargetFramework = "net11.0-windows";
		var state = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Empty(state.Diagnostics);
		var header = Component(state, "header");
		Assert.Equal((12, 12, 476, 40), (header.X, header.Y, header.Width, header.Height));
		// The base form scales itself for the font of the system, here it has the size of Windows. Its button is anchored at the right.
		var close = Component(state, "close");
		Assert.Equal((388, 258, 100, 30), (close.X, close.Y, close.Width, close.Height));
	}
#endif
	[Theory, InlineData(false), InlineData(true)]
	public async Task TheControlsOfTheBaseForms_AreShownAndLocked(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var state = await client.OpenAsync(Snapshot(vb, Fixture + ".MiddleForm"), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Empty(state.Diagnostics);

		// The size of the base form too: this form does not set its own.
		var root = Component(state, "Form1");
		Assert.Equal((400, 300, "Form1"), (root.Width, root.Height, root.Text));
		Assert.Equal(new[] {
			("button1", "Form1", 300, 250, 80, 30, "Base OK"), ("checkBox1", "Form1", 10, 100, 120, 24, "Middle"), ("nameLabel", "Form1", 10, 60, 150, 23, "base name"),
			("okButton", "Form1", 20, 200, 75, 23, "Derived"), ("panel1", "Form1", 10, 10, 200, 40, ""), ("titleLabel", "panel1", 4, 6, 100, 20, "Title")
		}, state.Components.Where(item => item.IsControl && item != root).OrderBy(item => item.Name, StringComparer.Ordinal)
			.Select(item => (item.Name, item.Parent, item.X, item.Y, item.Width, item.Height, item.Text)));
		Assert.Equal("refreshTimer", Assert.Single(state.TrayComponents).Name);

		// Locked in the outline and in the Properties pad; the form's own button is not.
		var nodes = state.Tree!.Children.Concat(state.Tree.Children.SelectMany(node => node.Children)).ToDictionary(node => node.Name!);
		Assert.Equal(new[] { "button1", "checkBox1", "nameLabel", "panel1", "titleLabel" },
			nodes.Values.Where(node => node.IsDesignTimeLocked == true).Select(node => node.Name).Order(StringComparer.Ordinal));
		Assert.Null(state.Tree.IsDesignTimeLocked);
		foreach (var inherited in new[] { "button1", "checkBox1", "nameLabel", "panel1", "refreshTimer", "titleLabel" })
			Assert.DoesNotContain(Component(state, inherited).Properties, item => !item.IsReadOnly || item.EditorKind.Length > 0);
		Assert.False(Component(state, "okButton").Properties.Single(item => item.Name == "Text").IsReadOnly);
		Assert.False(root.Properties.Single(item => item.Name == "Text").IsReadOnly);
		// The source cannot name a private control of the base form.
		Assert.Equal(new[] { "", "okButton" }, root.Properties.Single(item => item.Name == "AcceptButton").AllowedValues);
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task AnInheritedControl_IsNotEdited(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		Assert.True((await client.OpenAsync(Snapshot(vb, Fixture + ".BaseForm"), timeout.Token)).Accepted);
		var before = await FlushAsync(client, timeout.Token);
		foreach (var name in new[] { "button1", "nameLabel" }) {
			foreach (var edit in new Func<Task>[] {
				() => client.SetPropertyAsync(1, name, "Text", "changed", timeout.Token),
				() => client.ResetPropertyAsync(1, name, "Text", timeout.Token),
				() => client.RenameAsync(1, name, "renamed", timeout.Token),
				() => client.SetEventAsync(1, name, "Click", "OnClick", timeout.Token),
				() => client.ActivateDefaultEventAsync(1, name, timeout.Token),
				() => client.SetBoundsAsync(1, name, 1, 2, 30, 40, timeout.Token),
				() => client.DeleteElementsAsync(1, new[] { "okButton", name }, timeout.Token),
				() => client.SetZOrderAsync(1, name, true, timeout.Token),
				() => client.ApplyLayoutAsync(1, "move", new[] { "okButton", name }, 5, 5, timeout.Token),
			}) {
				var refused = await Assert.ThrowsAnyAsync<Exception>(edit);
				Assert.Contains(name + " comes from the base form BaseForm", refused.Message);
			}
		}
		var added = await Assert.ThrowsAnyAsync<Exception>(() => client.AddElementAsync(1, "panel1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Button" }, "button9", 1, 1, null, timeout.Token));
		Assert.Contains("panel1 comes from the base form BaseForm", added.Message);
		var reference = await Assert.ThrowsAnyAsync<Exception>(() => client.SetPropertyAsync(1, "Form1", "AcceptButton", "button1", timeout.Token));
		Assert.Contains("button1 is private in the base form BaseForm", reference.Message);
		Assert.Equal(before, await FlushAsync(client, timeout.Token));
	}

	/// <summary>A handler that the derived form inherits is bound, not made again. A private method or one with other parameters
	/// (Control.OnClick) is no handler that it could use.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task AHandlerOfTheBaseForm_IsNotMadeAgain(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		Assert.True((await client.OpenAsync(Snapshot(vb, Fixture + ".MiddleForm"), timeout.Token)).Accepted);
		foreach (var (handler, made) in new[] { ("SharedClick", false), ("PrivateClick", true), ("OnClick", true), ("OwnClick", true) }) {
			var state = await client.SetEventAsync(1, "okButton", "Click", handler, timeout.Token);
			Assert.Equal(handler, Component(state, "okButton").Events.Single(item => item.Name == "Click").Handler);
			var primary = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Source").Text;
			Assert.Equal(made, primary.Contains(handler + "(", StringComparison.Ordinal));
		}
	}

	/// <summary>A change of the code alone leaves the surface as it is, seen here by the menu that the selection holds open; the host takes
	/// the new code all the same. Another base class makes a new surface.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task AChangeOfTheCodeAlone_KeepsTheSurface(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var create = vb ? "New" : "new";
		DesignerDocumentSnapshot Next(long version, string baseName, string member)
		{
			var snapshot = Snapshot(vb, baseName, "", vb ? "Friend WithEvents menuStrip1 As System.Windows.Forms.MenuStrip\nFriend WithEvents fileMenu As System.Windows.Forms.ToolStripMenuItem"
				: "private System.Windows.Forms.MenuStrip menuStrip1;\nprivate System.Windows.Forms.ToolStripMenuItem fileMenu;",
				$"menuStrip1 = {create} System.Windows.Forms.MenuStrip()", $"fileMenu = {create} System.Windows.Forms.ToolStripMenuItem()",
				$"menuStrip1.Items.AddRange({create} System.Windows.Forms.ToolStripItem() {{{(vb ? "Me" : "this")}.fileMenu}})".Replace("ToolStripItem()", vb ? "ToolStripItem()" : "ToolStripItem[]"),
				"fileMenu.Text = \"File\"", $"Controls.Add({(vb ? "Me" : "this")}.menuStrip1)");
			snapshot.Version = version;
			var primary = snapshot.Files.Single(file => file.Kind == "Source");
			primary.Text = primary.Text.Replace(vb ? "\nEnd Class" : "\n{\n}\n}", vb ? "\n" + member + "\nEnd Class" : "\n{\n" + member + "\n}\n}");
			return snapshot;
		}
		Assert.True((await client.OpenAsync(Next(1, Fixture + ".BaseForm", ""), timeout.Token)).Accepted);
		Assert.NotEmpty((await client.SetSelectionAsync(1, new[] { "fileMenu" }, timeout.Token)).Popups);

		var code = vb ? "Private Sub Typed()\nEnd Sub" : "void Typed() { }";
		var state = await client.UpdateAsync(Next(2, Fixture + ".BaseForm", code), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.NotEmpty(state.Popups);
		await client.SetEventAsync(2, "okButton", "Click", "Pressed", timeout.Token);
		var primaryText = (await client.FlushAsync(2, timeout.Token)).Files.Single(file => file.Kind == "Source").Text;
		Assert.Contains("Typed()", primaryText);
		Assert.Contains("Pressed(", primaryText);

		state = await client.UpdateAsync(Next(3, Fixture + ".MiddleForm", code), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Empty(state.Popups);
		Assert.Contains(state.Components, item => item.Name == "checkBox1");
	}

	/// <summary>The form's own controls and its own properties are edited as in any form, and the source keeps only them.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task TheOwnControls_AreEditedAndWritten(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb, Fixture + ".BaseForm", "", "", "nameLabel.Text = \"from the derived form\"", "ClientSize = " + (vb ? "New" : "new") + " System.Drawing.Size(500, 350)");
		using (var client = await StartAsync(timeout.Token)) {
			var opened = await client.OpenAsync(snapshot, timeout.Token);
			Assert.True(opened.Accepted, opened.Error);
			// What the source sets on an accessible control of the base form is shown and stays.
			Assert.Equal("from the derived form", Component(opened, "nameLabel").Text);
			Assert.Equal((500, 350), (Component(opened, "Form1").Width, Component(opened, "Form1").Height));
			await client.SetPropertyAsync(1, "okButton", "Text", "Go", timeout.Token);
			await client.SetPropertyAsync(1, "Form1", "Text", "Mine", timeout.Token);
			await client.SetBoundsAsync(1, "Form1", 0, 0, 640, 480, timeout.Token);
			await client.RenameAsync(1, "okButton", "goButton", timeout.Token);
			snapshot.Files.Single(file => file.Kind == "Designer").Text = await FlushAsync(client, timeout.Token);
		}
		var text = snapshot.Files.Single(file => file.Kind == "Designer").Text;
		Assert.Contains("nameLabel.Text = \"from the derived form\"", text);
		foreach (var inherited in new[] { "button1", "panel1", "titleLabel", "refreshTimer", "BaseForm" })
			Assert.DoesNotContain(inherited, text);
		using var second = await StartAsync(timeout.Token);
		var reopened = await second.OpenAsync(snapshot, timeout.Token);
		Assert.Equal(("Go", "Mine", 640, 480), (Component(reopened, "goButton").Text, Component(reopened, "Form1").Text, Component(reopened, "Form1").Width, Component(reopened, "Form1").Height));
		Assert.Equal("Base OK", Component(reopened, "button1").Text);
	}

	/// <summary>Both forms may have a private button1, as the designer names them.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task AnOwnControlWithTheNameOfAPrivateOne_KeepsItsName(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var state = await client.OpenAsync(Snapshot(vb, Fixture + ".BaseForm", "",
			vb ? "Friend WithEvents button1 As System.Windows.Forms.Button" : "private System.Windows.Forms.Button button1;",
			"button1 = " + (vb ? "New" : "new") + " System.Windows.Forms.Button()", "button1.Text = \"Own\"", "Controls.Add(" + (vb ? "Me" : "this") + ".button1)"), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal(("Own", "Base OK"), (Component(state, "button1").Text, Component(state, "button1 (BaseForm)").Text));
		Assert.Equal("Changed", Component(await client.SetPropertyAsync(1, "button1", "Text", "Changed", timeout.Token), "button1").Text);
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetPropertyAsync(1, "button1 (BaseForm)", "Text", "Changed", timeout.Token));
	}

	/// <summary>Visual Studio writes the order of a derived form's own controls, which would else be behind the inherited ones.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task TheOrderInTheSource_IsLoaded(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var snapshot = Snapshot(vb, Fixture + ".BaseForm");
		var behind = await client.OpenAsync(snapshot, timeout.Token);
		Assert.Equal("okButton", behind.Tree!.Children[^1].Name);
		var file = snapshot.Files.Single(item => item.Kind == "Designer");
		file.Text = vb ? file.Text.Replace("Me.Text = \"Form1\"", "Me.Text = \"Form1\"\nMe.Controls.SetChildIndex(Me.okButton, 0)")
			: file.Text.Replace("this.Text = \"Form1\";", "this.Text = \"Form1\";\nthis.Controls.SetChildIndex(this.okButton, 0);");
		snapshot.Version = 2;
		Assert.Equal("okButton", (await client.UpdateAsync(snapshot, timeout.Token)).Tree!.Children[0].Name);
	}

	/// <summary>A new control comes in front of the inherited ones, which only SetChildIndex can say.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task ANewControl_ComesInFrontOfTheInheritedOnes(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var snapshot = Snapshot(vb, Fixture + ".BaseForm");
		await client.OpenAsync(snapshot, timeout.Token);
		var state = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "Label" }, "label9", 5, 5, cancellationToken: timeout.Token);
		Assert.Equal("label9", state.Tree!.Children[0].Name);
		var file = snapshot.Files.Single(item => item.Kind == "Designer");
		file.Text = (await client.FlushAsync(1, timeout.Token)).Files.Single(item => item.Kind == "Designer").Text;
		Assert.Contains("Controls.SetChildIndex(" + (vb ? "Me." : "this.") + "label9, 0)", file.Text);
		snapshot.Version = 2;
		Assert.Equal(state.Tree.Children.Select(child => child.Name), (await client.UpdateAsync(snapshot, timeout.Token)).Tree!.Children.Select(child => child.Name));
	}

	/// <summary>How the source may name the base form: C# using, alias, own namespace of the project; Visual Basic Imports; and the bare name,
	/// for Visual Basic's root namespace and C#'s global usings, which no file of the form shows.</summary>
	[Theory]
	[InlineData(false, "using FormsDesigner.CustomControlFixture;", "BaseForm")]
	[InlineData(false, "using Common = FormsDesigner.CustomControlFixture.BaseForm;", "Common, System.IDisposable")]
	[InlineData(false, "", "global::FormsDesigner.CustomControlFixture.BaseForm")]
	[InlineData(false, "", "BaseForm")]
	[InlineData(true, "Imports FormsDesigner.CustomControlFixture", "BaseForm")]
	[InlineData(true, "Imports Common = FormsDesigner.CustomControlFixture.BaseForm", "Common")]
	[InlineData(true, "", "Global.FormsDesigner.CustomControlFixture.BaseForm")]
	[InlineData(true, "", "baseform")]
	public async Task TheBaseForm_IsFoundByItsNameInTheSource(bool vb, string head, string baseName)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var state = await client.OpenAsync(Snapshot(vb, baseName, head), timeout.Token);
		Assert.Empty(state.Diagnostics);
		Assert.Equal("Base OK", Component(state, "button1").Text);
	}

	/// <summary>A <c>Friend WithEvents</c> control of a Visual Basic form is a property over a field with an underscore.</summary>
	[Fact]
	public async Task TheControlsOfAVisualBasicBaseForm_HaveTheirNames()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var state = await client.OpenAsync(Snapshot(true, Fixture + ".VisualBasicBaseForm"), timeout.Token);
		Assert.Equal("Save", Component(state, "SaveButton").Text);
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetPropertyAsync(1, "SaveButton", "Text", "Changed", timeout.Token));
	}

	/// <summary>The form opens as before, without the controls of the base form, and says why.</summary>
	[Theory]
	[InlineData(false, Fixture + ".ThrowingForm", "No connection string.")]
	[InlineData(true, Fixture + ".ThrowingForm", "No connection string.")]
	[InlineData(false, Fixture + ".AbstractForm", "is abstract")]
	[InlineData(false, "Sample.Forms.NotBuiltYet", "Build the project")]
	[InlineData(true, "NotBuiltYet", "Build the project")]
	public async Task ABaseFormThatCannotBeCreated_LeavesTheOwnControls(bool vb, string baseName, string reason)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var state = await client.OpenAsync(Snapshot(vb, baseName), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Contains(reason, Assert.Single(state.Diagnostics).Message);
		Assert.Equal(new[] { "Form1", "okButton" }, state.Components.Select(item => item.Name));
		Assert.Equal("Go", Component(await client.SetPropertyAsync(1, "okButton", "Text", "Go", timeout.Token), "okButton").Text);
	}

	/// <summary>An ordinary form and a user control have no message.</summary>
	[Theory]
	[InlineData(false, "System.Windows.Forms.Form")]
	[InlineData(false, "Form")]
	[InlineData(true, "System.Windows.Forms.Form")]
	[InlineData(false, "System.Windows.Forms.UserControl")]
	public async Task AClassWithoutABaseForm_OpensAsBefore(bool vb, string baseName)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var state = await client.OpenAsync(Snapshot(vb, baseName), timeout.Token);
		Assert.Empty(state.Diagnostics);
		Assert.Equal(new[] { "Form1", "okButton" }, state.Components.Select(item => item.Name));
	}
}
