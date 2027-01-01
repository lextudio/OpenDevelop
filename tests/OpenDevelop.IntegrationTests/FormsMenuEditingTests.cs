using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

[Collection("30 Add-ins and specialized fixtures")]
public sealed class FormsMenuEditingTests(OpenDevelopAppFixture app)
{
	// The WinForms cell this fixture is designed in: Microsoft WinForms on Windows, LibreWinForms elsewhere.
	bool MicrosoftCell => app.FormsDesignCell == RuntimeCell.MicrosoftWinForms;

	[Fact]
	[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWinForms)]
	public Task ComponentTray_ContainsStripLevelObjects_NotToolStripItems_LibreWinForms()
		=> ComponentTray_ContainsStripLevelObjects_NotToolStripItemsAsync(RuntimeCell.LibreWinForms);

	[Fact(Skip = "The Microsoft designer backends are Windows-only; see AddInTests.MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(AddInTests.MicrosoftDesignerBackendsAvailable), SkipType = typeof(AddInTests))]
	[Trait("DesignerBackend", "Microsoft")]
	[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
	public Task ComponentTray_ContainsStripLevelObjects_NotToolStripItems_MicrosoftWinForms()
		=> ComponentTray_ContainsStripLevelObjects_NotToolStripItemsAsync(RuntimeCell.MicrosoftWinForms);

	async Task ComponentTray_ContainsStripLevelObjects_NotToolStripItemsAsync(string cell)
	{
		await OpenFixture(cell);
		JsonElement tray = default;
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
			tray = await app.InvokeAsync("od.forms-designer.component-tray-status");
			return tray.TryGetProperty("items", out _);
		}, TimeSpan.FromSeconds(10)), tray.ToString());
		var names = tray.GetProperty("items").EnumerateArray().Select(item => item.GetString()).ToArray();
		Assert.Contains("contextMenu", names);
		Assert.Contains("menuStrip", names);
		Assert.Contains("statusStrip", names);
		Assert.DoesNotContain("contextItem", names);
		Assert.DoesNotContain("fileItem", names);
		Assert.DoesNotContain("menuItem", names);
		await app.InvokeAsync("od.close-active-view");
	}

	/// <summary>The Properties pad's rows for a font (family, size, unit and styles to choose from) and for a padding (a box per side).</summary>
	[Fact]
	[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWinForms)]
	public Task PropertiesPad_ChoosesAFontAndEditsEachSideOfAPadding_LibreWinForms()
		=> PropertiesPadFontAndPaddingAsync(RuntimeCell.LibreWinForms);

	[Fact(Skip = "The Microsoft designer backends are Windows-only; see AddInTests.MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(AddInTests.MicrosoftDesignerBackendsAvailable), SkipType = typeof(AddInTests))]
	[Trait("DesignerBackend", "Microsoft")]
	[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
	public Task PropertiesPad_ChoosesAFontAndEditsEachSideOfAPadding_MicrosoftWinForms()
		=> PropertiesPadFontAndPaddingAsync(RuntimeCell.MicrosoftWinForms);

	[Fact]
	[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWinForms)]
	public Task UndoSaveAndClose_RightAfterAnEdit_WaitForIt_LibreWinForms()
		=> UndoSaveAndCloseRightAfterAnEditAsync(RuntimeCell.LibreWinForms);

	[Fact(Skip = "The Microsoft designer backends are Windows-only; see AddInTests.MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(AddInTests.MicrosoftDesignerBackendsAvailable), SkipType = typeof(AddInTests))]
	[Trait("DesignerBackend", "Microsoft")]
	[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
	public Task UndoSaveAndClose_RightAfterAnEdit_WaitForIt_MicrosoftWinForms()
		=> UndoSaveAndCloseRightAfterAnEditAsync(RuntimeCell.MicrosoftWinForms);

	[Fact]
	[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWinForms)]
	public Task FormDerivedFromAnotherForm_ShowsItsControlsLocked_LibreWinForms()
		=> FormDerivedFromAnotherFormAsync(RuntimeCell.LibreWinForms);

	[Fact(Skip = "The Microsoft designer backends are Windows-only; see AddInTests.MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(AddInTests.MicrosoftDesignerBackendsAvailable), SkipType = typeof(AddInTests))]
	[Trait("DesignerBackend", "Microsoft")]
	[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
	public Task FormDerivedFromAnotherForm_ShowsItsControlsLocked_MicrosoftWinForms()
		=> FormDerivedFromAnotherFormAsync(RuntimeCell.MicrosoftWinForms);

	/// <summary>The base form's name does not end in Form, so only the derived form's InitializeComponent tells that it is a form.</summary>
	async Task FormDerivedFromAnotherFormAsync(string cell)
	{
		var directory = await OpenFixture(cell, """
			namespace WinFormsSample {
			partial class Form1 {
			    private System.Windows.Forms.Button own;
			    private void InitializeComponent() {
			        this.own = new System.Windows.Forms.Button();
			        this.own.Location = new System.Drawing.Point(20, 160);
			        this.own.Name = "own";
			        this.own.Size = new System.Drawing.Size(90, 30);
			        this.Controls.Add(this.own);
			        this.ClientSize = new System.Drawing.Size(420, 260);
			        this.Name = "Form1";
			    }
			}}
			""", """
			namespace WinFormsSample {
			public partial class Form1 : CommonWindow {
			    public Form1() { InitializeComponent(); }
			}
			public class CommonWindow : System.Windows.Forms.Form {
			    private System.Windows.Forms.Button inherited = new System.Windows.Forms.Button {
			        Name = "inherited", Text = "Base", Location = new System.Drawing.Point(20, 20), Size = new System.Drawing.Size(120, 40) };
			    public CommonWindow() { Controls.Add(inherited); }
			}}
			""");
		// The project was never built, so there is no base form yet: the form opens with its own controls and says why.
		var status = await app.InvokeAsync("od.forms-designer.status");
		Assert.DoesNotContain("inherited", status.GetProperty("controlNames").EnumerateArray().Select(item => item.GetString()));
		Assert.Contains("Build the project", status.GetProperty("message").GetString());

		await app.InvokeAsync("od.close-active-view");
		var build = await app.InvokeAsync("od.build-solution");
		Assert.True(build.GetProperty("success").GetBoolean(), build.ToString());
		await app.InvokeAsync("od.open-file", Path.Combine(directory, "Form1.cs"));
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
			status = await app.InvokeAsync("od.forms-designer.status");
			return status.GetProperty("designerLoaded").GetBoolean();
		}, TimeSpan.FromSeconds(120)), status.ToString());
		Assert.Contains("inherited", status.GetProperty("controlNames").EnumerateArray().Select(item => item.GetString()));
		Assert.Equal("", status.GetProperty("message").GetString());

		// It can be selected, and is locked; the form's own button is not.
		await app.InvokeAsync("od.forms-designer.select", "inherited");
		status = await app.InvokeAsync("od.forms-designer.status");
		Assert.Equal("inherited", status.GetProperty("selectedComponent").GetString());
		Assert.True(status.GetProperty("selectedIsLocked").GetBoolean(), status.ToString());
		var refused = await app.InvokeAsync("od.forms-designer.set-bounds", "inherited", 60, 60, 120, 40);
		Assert.Contains("comes from the base form", refused.ToString());
		await app.InvokeAsync("od.forms-designer.select", "own");
		Assert.False((await app.InvokeAsync("od.forms-designer.status")).GetProperty("selectedIsLocked").GetBoolean());
		var moved = await app.InvokeAsync("od.forms-designer.set-bounds", "own", 40, 180, 90, 30);
		Assert.True(moved.GetProperty("success").GetBoolean(), moved.ToString());

		await app.InvokeAsync("od.file.save-all");
		var source = await File.ReadAllTextAsync(Path.Combine(directory, "Form1.Designer.cs"));
		Assert.Contains("Point(40, 180)", source);
		Assert.DoesNotContain("inherited", source);
		await app.InvokeAsync("od.close-active-view");
	}

	[Fact]
	[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWinForms)]
	public Task PropertiesPad_ShowsAnImageOfTheProjectsResources_LibreWinForms()
		=> ProjectImageAsync(RuntimeCell.LibreWinForms);

	[Fact(Skip = "The Microsoft designer backends are Windows-only; see AddInTests.MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(AddInTests.MicrosoftDesignerBackendsAvailable), SkipType = typeof(AddInTests))]
	[Trait("DesignerBackend", "Microsoft")]
	[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
	public Task PropertiesPad_ShowsAnImageOfTheProjectsResources_MicrosoftWinForms()
		=> ProjectImageAsync(RuntimeCell.MicrosoftWinForms);

	/// <summary>An image of Properties.Resources, chosen in the menu of the row, read back from the code, undone, replaced by a file and taken away.</summary>
	async Task ProjectImageAsync(string cell)
	{
		const string png = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEElEQVR4nGP4z8AARAwQCgAf7gP9i18U1AAAAABJRU5ErkJggg==";
		const string assignment = "this.box.Image = global::WinFormsSample.Properties.Resources.my_logo;";
		var directory = await OpenFixture(cell, """
			namespace WinFormsSample {
			partial class Form1 {
			    private System.Windows.Forms.PictureBox box;
			    private void InitializeComponent() {
			        this.box = new System.Windows.Forms.PictureBox();
			        this.box.Location = new System.Drawing.Point(20, 20);
			        this.box.Name = "box";
			        this.box.Size = new System.Drawing.Size(90, 60);
			        this.Controls.Add(this.box);
			        this.ClientSize = new System.Drawing.Size(420, 260);
			        this.Name = "Form1";
			    }
			}}
			""");
		var designerFile = Path.Combine(directory, "Form1.Designer.cs");
		Directory.CreateDirectory(Path.Combine(directory, "Properties"));
		Directory.CreateDirectory(Path.Combine(directory, "Resources"));
		await File.WriteAllBytesAsync(Path.Combine(directory, "Resources", "my-logo.png"), Convert.FromBase64String(png));
		await File.WriteAllTextAsync(Path.Combine(directory, "Properties", "Resources.resx"), """
			<root>
			  <data name="my-logo" type="System.Resources.ResXFileRef, System.Windows.Forms"><value>..\Resources\my-logo.png;System.Drawing.Bitmap, System.Drawing</value></data>
			  <data name="broken" type="System.Drawing.Bitmap, System.Drawing" mimetype="application/x-microsoft.net.object.bytearray.base64"><value>iVBORw0KGgo=</value></data>
			  <data name="Greeting" xml:space="preserve"><value>Hello</value></data>
			</root>
			""");
		await File.WriteAllTextAsync(Path.Combine(directory, "Properties", "Resources.Designer.cs"), """
			namespace WinFormsSample.Properties {
			    internal class Resources {
			        internal static global::System.Resources.ResourceManager ResourceManager { get; } = new global::System.Resources.ResourceManager("WinFormsSample.Properties.Resources", typeof(Resources).Assembly);
			        internal static System.Drawing.Bitmap my_logo { get { object obj = ResourceManager.GetObject("my-logo", null); return ((System.Drawing.Bitmap)(obj)); } }
			        internal static System.Drawing.Bitmap broken { get { return ((System.Drawing.Bitmap)(ResourceManager.GetObject("broken", null))); } }
			        internal static string Greeting { get { return ResourceManager.GetString("Greeting", null); } }
			    }
			}
			""");
		await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");

		// Selected on every try: saving leaves the source in front, and the designer loads again.
		async Task<JsonElement> ChooseAsync(string? choice)
		{
			JsonElement result = default;
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				await app.InvokeAsync("od.forms-designer.select", "box");
				result = choice == null ? await app.InvokeAsync("od.forms-designer.properties-pad.choose-image", "Image")
					: await app.InvokeAsync("od.forms-designer.properties-pad.choose-image", "Image", choice);
				return result.GetProperty("success").GetBoolean();
			}, TimeSpan.FromSeconds(45)), result.ToString());
			return result;
		}
		async Task<string> SavedAsync()
		{
			await app.InvokeAsync("od.file.save-all");
			return await File.ReadAllTextAsync(designerFile);
		}

		var chosen = await ChooseAsync("my_logo");
		// The damaged image is offered with a warning instead of a preview, and does not keep the menu from opening.
		// The images, then the entry for a file.
		var entries = chosen.GetProperty("entries").EnumerateArray().Select(entry => entry.GetString()).ToArray();
		Assert.Equal(3, entries.Length);
		Assert.Equal(["broken", "my_logo"], entries.Take(2));
		Assert.Equal(["broken"], chosen.GetProperty("damaged").EnumerateArray().Select(entry => entry.GetString()));
		Assert.Contains(assignment, await SavedAsync());
		// The design host has read the image from the code: the row knows which one it is, and can take it away.
		var shown = await ChooseAsync(null);
		Assert.Equal("my_logo", shown.GetProperty("current").GetString());
		entries = shown.GetProperty("entries").EnumerateArray().Select(entry => entry.GetString()).ToArray();
		Assert.Equal(4, entries.Length);
		var none = entries[3]!;

		Assert.True((await app.InvokeFormsHistoryAsync("od.forms-designer.undo")).GetProperty("success").GetBoolean());
		Assert.DoesNotContain("box.Image", await SavedAsync());
		Assert.True((await app.InvokeFormsHistoryAsync("od.forms-designer.redo")).GetProperty("success").GetBoolean());
		Assert.Contains(assignment, await SavedAsync());

		// A file instead goes into the form's own resources.
		JsonElement replaced = default;
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
			await app.InvokeAsync("od.forms-designer.select", "box");
			replaced = await app.InvokeAsync("od.forms-designer.properties-pad.replace-resource-image", "Image", png);
			return replaced.GetProperty("success").GetBoolean();
		}, TimeSpan.FromSeconds(45)), replaced.ToString());
		var source = await SavedAsync();
		Assert.DoesNotContain("Properties.Resources", source);
		Assert.Contains("GetObject(\"box.Image\")", source);
		Assert.Contains("box.Image", await File.ReadAllTextAsync(Path.Combine(directory, "Form1.resx")));

		await ChooseAsync(none);
		Assert.DoesNotContain("box.Image", await SavedAsync());
		Assert.DoesNotContain("box.Image", await File.ReadAllTextAsync(Path.Combine(directory, "Form1.resx")));
		await app.InvokeAsync("od.close-active-view");
	}

	[Fact]
	[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWinForms)]
	public Task PropertiesPad_BindsToASetting_AndChoosesAFormatAndAMask_LibreWinForms() => BindToSettingAsync(RuntimeCell.LibreWinForms);

	[Fact(Skip = "The Microsoft designer backends are Windows-only; see AddInTests.MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(AddInTests.MicrosoftDesignerBackendsAvailable), SkipType = typeof(AddInTests))]
	[Trait("DesignerBackend", "Microsoft")]
	[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
	public Task PropertiesPad_BindsToASetting_AndChoosesAFormatAndAMask_MicrosoftWinForms() => BindToSettingAsync(RuntimeCell.MicrosoftWinForms);

	/// <summary>A text bound to a setting in the dialog of (ApplicationSettings): shown on the form, read-only in its row, kept when the
	/// control is moved, and undone. Then the dialogs of a FormatString and a Mask.</summary>
	async Task BindToSettingAsync(string cell)
	{
		var directory = await OpenFixture(cell, """
			namespace WinFormsSample {
			partial class Form1 {
			    private System.Windows.Forms.TextBox box;
			    private System.Windows.Forms.ComboBox prices;
			    private System.Windows.Forms.MaskedTextBox day;
			    private void InitializeComponent() {
			        this.box = new System.Windows.Forms.TextBox();
			        this.box.Location = new System.Drawing.Point(20, 20);
			        this.box.Name = "box";
			        this.box.Size = new System.Drawing.Size(90, 23);
			        this.box.Text = "typed";
			        this.prices = new System.Windows.Forms.ComboBox();
			        this.prices.Location = new System.Drawing.Point(20, 90);
			        this.prices.Name = "prices";
			        this.prices.Size = new System.Drawing.Size(90, 23);
			        this.day = new System.Windows.Forms.MaskedTextBox();
			        this.day.Location = new System.Drawing.Point(20, 130);
			        this.day.Name = "day";
			        this.day.Size = new System.Drawing.Size(90, 23);
			        this.Controls.Add(this.box);
			        this.Controls.Add(this.prices);
			        this.Controls.Add(this.day);
			        this.ClientSize = new System.Drawing.Size(420, 260);
			        this.Name = "Form1";
			    }
			}}
			""");
		var designerFile = Path.Combine(directory, "Form1.Designer.cs");
		Directory.CreateDirectory(Path.Combine(directory, "Properties"));
		await File.WriteAllTextAsync(Path.Combine(directory, "Properties", "Settings.settings"), """
			<SettingsFile xmlns="http://schemas.microsoft.com/VisualStudio/2004/01/settings" CurrentProfile="(Default)" GeneratedClassNamespace="WinFormsSample.Properties" GeneratedClassName="Settings">
			  <Profiles />
			  <Settings>
			    <Setting Name="User" Type="System.String" Scope="User"><Value Profile="(Default)">Ann</Value></Setting>
			    <Setting Name="Start" Type="System.DateTime" Scope="User"><Value Profile="(Default)">2026-01-02</Value></Setting>
			  </Settings>
			</SettingsFile>
			""");
		await File.WriteAllTextAsync(Path.Combine(directory, "Properties", "Settings.Designer.cs"), """
			namespace WinFormsSample.Properties {
			    internal sealed partial class Settings : global::System.Configuration.ApplicationSettingsBase {
			        public static Settings Default { get; } = new Settings();
			        [global::System.Configuration.UserScopedSettingAttribute()]
			        [global::System.Configuration.DefaultSettingValueAttribute("Ann")]
			        public string User { get { return ((string)(this["User"])); } set { this["User"] = value; } }
			        [global::System.Configuration.UserScopedSettingAttribute()]
			        [global::System.Configuration.DefaultSettingValueAttribute("2026-01-02")]
			        public global::System.DateTime Start { get { return ((global::System.DateTime)(this["Start"])); } set { this["Start"] = value; } }
			    }
			}
			""");
		await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
		const string row = "ApplicationSettings";
		const string dialog = "od.forms-designer.properties-pad.edit-in-dialog";
		async Task<string> SavedAsync()
		{
			await app.InvokeAsync("od.file.save-all");
			return await File.ReadAllTextAsync(designerFile);
		}

		JsonElement bound = default;
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
			await app.InvokeAsync("od.forms-designer.select", "box");
			bound = await app.InvokeAsync(dialog, row, "Text=User");
			return bound.GetProperty("success").GetBoolean();
		}, TimeSpan.FromSeconds(45)), bound.ToString());
		// No property of the box is a date, so the dialog has boxes for its texts only.
		var boxes = bound.GetProperty("boxes").EnumerateArray().Select(item => item.GetString()).ToArray();
		Assert.Contains("Text", boxes);
		Assert.DoesNotContain("Multiline", boxes);

		// Not selected again: the box is still the component in the pad, and the form shows the setting's value.
		JsonElement shown = default;
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
			shown = await app.InvokeAsync(dialog, row);
			return shown.GetProperty("success").GetBoolean() && shown.GetProperty("value").GetString() == "Text = User";
		}, TimeSpan.FromSeconds(20)), shown.ToString());
		Assert.Equal("Ann", shown.GetProperty("shownText").GetString());
		var typed = await app.InvokeAsync("od.forms-designer.properties-pad.edit", "Text", "other");
		Assert.False(typed.GetProperty("success").GetBoolean());
		Assert.Contains("read-only", typed.GetProperty("error").GetString());

		Assert.True((await app.InvokeAsync("od.forms-designer.set-bounds", "box", "60", "50", "90", "23")).GetProperty("success").GetBoolean());
		var source = await SavedAsync();
		Assert.Contains("Point(60, 50)", source);
		Assert.Contains("box.DataBindings.Add(new System.Windows.Forms.Binding(\"Text\", global::WinFormsSample.Properties.Settings.Default, \"User\", true, System.Windows.Forms.DataSourceUpdateMode.OnPropertyChanged));", source);
		Assert.Contains("box.Text = global::WinFormsSample.Properties.Settings.Default.User;", source);

		// The move, then the binding.
		for (var step = 0; step < 2; step++)
			Assert.True((await app.InvokeFormsHistoryAsync("od.forms-designer.undo")).GetProperty("success").GetBoolean());
		source = await SavedAsync();
		Assert.Contains("box.Text = \"typed\";", source);
		Assert.DoesNotContain("Settings.Default", source);
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
			await app.InvokeAsync("od.forms-designer.select", "box");
			shown = await app.InvokeAsync(dialog, row);
			return shown.GetProperty("success").GetBoolean() && shown.GetProperty("shownText").GetString() == "typed";
		}, TimeSpan.FromSeconds(45)), shown.ToString());

		// The rows with a text and a dialog. A format needs FormattingEnabled, which comes and goes with it in one step.
		foreach (var (component, property, script, value) in new[] { ("prices", "FormatString", "kind=Number;decimals=1", "N1"), ("day", "Mask", "mask=00/00/0000;try=12", "00/00/0000") }) {
			await app.InvokeAsync("od.forms-designer.select", component);
			var edited = await app.InvokeAsync(dialog, property, script);
			Assert.True(edited.GetProperty("success").GetBoolean() && edited.GetProperty("changed").GetBoolean(), edited.ToString());
			source = await SavedAsync();
			Assert.Contains($"{component}.{property} = \"{value}\";", source);
			Assert.Equal(property == "FormatString", source.Contains("prices.FormattingEnabled = true;"));
			Assert.True((await app.InvokeFormsHistoryAsync("od.forms-designer.undo")).GetProperty("success").GetBoolean());
			source = await SavedAsync();
			Assert.DoesNotContain($".{property} =", source);
			Assert.DoesNotContain("FormattingEnabled", source);
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
				(await app.InvokeAsync("od.forms-designer.status")).GetProperty("designerLoaded").GetBoolean(), TimeSpan.FromSeconds(45)));
		}
		await app.InvokeAsync("od.close-active-view");
	}

	[Fact]
	[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWinForms)]
	public Task Paste_KeepsTheSizeAndTheChildren_AndReachesAnotherForm_LibreWinForms() => PasteAsync(RuntimeCell.LibreWinForms);

	[Fact(Skip = "The Microsoft designer backends are Windows-only; see AddInTests.MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(AddInTests.MicrosoftDesignerBackendsAvailable), SkipType = typeof(AddInTests))]
	[Trait("DesignerBackend", "Microsoft")]
	[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
	public Task Paste_KeepsTheSizeAndTheChildren_AndReachesAnotherForm_MicrosoftWinForms() => PasteAsync(RuntimeCell.MicrosoftWinForms);

	async Task PasteAsync(string cell)
	{
		var directory = await OpenFixture(cell, """
			namespace WinFormsSample {
			partial class Form1 {
			    private System.Windows.Forms.Panel box;
			    private System.Windows.Forms.Button ok;
			    private System.Windows.Forms.TextBox name;
			    private void InitializeComponent() {
			        this.box = new System.Windows.Forms.Panel();
			        this.ok = new System.Windows.Forms.Button();
			        this.name = new System.Windows.Forms.TextBox();
			        this.ok.Font = new System.Drawing.Font("Arial", 12F, System.Drawing.FontStyle.Bold);
			        this.ok.Location = new System.Drawing.Point(12, 14);
			        this.ok.Name = "ok";
			        this.ok.Size = new System.Drawing.Size(130, 44);
			        this.ok.Text = "Save";
			        this.name.Location = new System.Drawing.Point(12, 70);
			        this.name.Name = "name";
			        this.name.Size = new System.Drawing.Size(150, 23);
			        this.box.Controls.Add(this.name);
			        this.box.Controls.Add(this.ok);
			        this.box.Location = new System.Drawing.Point(20, 20);
			        this.box.Name = "box";
			        this.box.Size = new System.Drawing.Size(180, 110);
			        this.Controls.Add(this.box);
			        this.ClientSize = new System.Drawing.Size(420, 260);
			        this.Name = "Form1";
			    }
			}}
			""");
		await File.WriteAllTextAsync(Path.Combine(directory, "Form2.cs"), """
			namespace WinFormsSample {
			public partial class Form2 : System.Windows.Forms.Form {
			    public Form2() { InitializeComponent(); }
			}}
			""");
		await File.WriteAllTextAsync(Path.Combine(directory, "Form2.Designer.cs"), """
			namespace WinFormsSample {
			partial class Form2 {
			    private void InitializeComponent() {
			        this.ClientSize = new System.Drawing.Size(420, 260);
			        this.Name = "Form2";
			    }
			}}
			""");

		async Task RunAsync(string command)
		{
			var result = await app.InvokeAsync("od.forms-designer.routed-command", command);
			Assert.True(result.GetProperty("success").GetBoolean() && result.GetProperty("executed").GetBoolean(), command + ": " + result);
		}
		async Task<string> SavedAsync(string form)
		{
			await app.InvokeAsync("od.file.save-all");
			return await File.ReadAllTextAsync(Path.Combine(directory, form + ".Designer.cs"));
		}
		static void AssertPasted(string source, int place, string panel, string button, string textBox)
		{
			Assert.True(source.Contains($"{panel}.Location = new System.Drawing.Point({place}, {place});", StringComparison.Ordinal), source);
			Assert.True(source.Contains(panel + ".Size = new System.Drawing.Size(180, 110);", StringComparison.Ordinal), source);
			Assert.True(source.Contains(button + ".Location = new System.Drawing.Point(12, 14);", StringComparison.Ordinal), source);
			Assert.True(source.Contains(button + ".Size = new System.Drawing.Size(130, 44);", StringComparison.Ordinal), source);
			Assert.True(source.Contains(button + ".Text = \"Save\";", StringComparison.Ordinal), source);
			Assert.Matches(button + @"\.Font = new System\.Drawing\.Font\(""Arial"", 12F, .*(Bold|1)", source);
			// The one that is on top stays on top.
			Assert.Matches($@"(?s){panel}\.Controls\.Add\((this\.)?{textBox}\).*{panel}\.Controls\.Add\((this\.)?{button}\)", source);
		}

		await app.InvokeAsync("od.forms-designer.select", "box");
		await RunAsync("copy");
		await RunAsync("paste");
		// Beside the original, which has the same place and the names.
		AssertPasted(await SavedAsync("Form1"), 30, "panel1", "button1", "textBox1");
		Assert.True((await app.InvokeFormsHistoryAsync("od.forms-designer.undo")).GetProperty("success").GetBoolean());
		Assert.DoesNotContain("panel1", await SavedAsync("Form1"));

		// Cut here, paste into another form.
		await app.InvokeAsync("od.forms-designer.select", "box");
		await RunAsync("cut");
		Assert.DoesNotContain("ok = ", await SavedAsync("Form1"));
		await app.InvokeAsync("od.open-file", Path.Combine(directory, "Form2.cs"));
		JsonElement status = default;
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
			status = await app.InvokeAsync("od.forms-designer.status");
			return status.GetProperty("designerLoaded").GetBoolean();
		}, TimeSpan.FromSeconds(120)), status.ToString());
		await RunAsync("paste");
		// Nothing is in the way on the empty form, and the names are free.
		AssertPasted(await SavedAsync("Form2"), 20, "box", "ok", "name");

		// What is copied later in another program takes the place of the components. Linux has no program for it that is always there.
		if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) {
			using (var copy = Process.Start(new ProcessStartInfo(OperatingSystem.IsMacOS() ? "pbcopy" : "clip") { RedirectStandardInput = true, UseShellExecute = false })!) {
				await copy.StandardInput.WriteAsync("text");
				copy.StandardInput.Close();
				await copy.WaitForExitAsync();
			}
			var later = await app.InvokeAsync("od.forms-designer.routed-command", "paste");
			Assert.False(later.GetProperty("canExecute").GetBoolean(), later.ToString());
		}
	}

	/// <summary>The design host answers a moment after the edit. What the user does in that moment must still see the edit.</summary>
	async Task UndoSaveAndCloseRightAfterAnEditAsync(string cell)
	{
		var directory = await OpenFixture(cell, """
			namespace WinFormsSample {
			partial class Form1 {
			    private System.Windows.Forms.Button ok;
			    private void InitializeComponent() {
			        this.ok = new System.Windows.Forms.Button();
			        this.ok.Location = new System.Drawing.Point(20, 20);
			        this.ok.Name = "ok";
			        this.ok.Size = new System.Drawing.Size(160, 60);
			        this.Controls.Add(this.ok);
			        this.ClientSize = new System.Drawing.Size(420, 260);
			        this.Name = "Form1";
			    }
			}}
			""");
		var designerFile = Path.Combine(directory, "Form1.Designer.cs");
		async Task<JsonElement> MoveThenAsync(int x, string next)
		{
			var result = await app.InvokeAsync("od.forms-designer.set-bounds-then", "ok", x, 40, 160, 60, next);
			Assert.True(result.GetProperty("success").GetBoolean(), next + ": " + result);
			Assert.True(result.GetProperty("pending").GetBoolean(), next + " did not come before the host's answer: " + result);
			return result;
		}

		// The very first edit: there is nothing to undo yet when Undo is asked for.
		await MoveThenAsync(48, "undo");
		await app.InvokeAsync("od.file.save-all");
		Assert.Contains("Point(20, 20)", await File.ReadAllTextAsync(designerFile));

		await MoveThenAsync(64, "save");
		Assert.Contains("Point(64, 40)", await File.ReadAllTextAsync(designerFile));

		await app.InvokeAsync("od.test.queue-dialog-answer", "save-changes", "[\"save\"]");
		var closed = await MoveThenAsync(80, "close");
		Assert.True(closed.GetProperty("closed").GetBoolean(), closed.ToString());
		Assert.Contains("Point(80, 40)", await File.ReadAllTextAsync(designerFile));
	}

	async Task PropertiesPadFontAndPaddingAsync(string cell)
	{
		var directory = await OpenFixture(cell, """
			namespace WinFormsSample {
			partial class Form1 {
			    private System.Windows.Forms.Button ok;
			    private void InitializeComponent() {
			        this.ok = new System.Windows.Forms.Button();
			        this.ok.Font = new System.Drawing.Font("Arial", 12F);
			        this.ok.Location = new System.Drawing.Point(20, 20);
			        this.ok.Name = "ok";
			        this.ok.Padding = new System.Windows.Forms.Padding(1, 2, 3, 4);
			        this.ok.Size = new System.Drawing.Size(160, 60);
			        this.ok.Text = "OK";
			        this.Controls.Add(this.ok);
			        this.ClientSize = new System.Drawing.Size(420, 260);
			        this.Name = "Form1";
			    }
			}}
			""");
		await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
		await app.InvokeAsync("od.forms-designer.select", "ok");
		// An accepted edit replaces the pad's rows, so an action can meet the pad between two states.
		async Task<JsonElement> RowAsync(string action, params object[] arguments)
		{
			JsonElement result = default;
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				result = await app.InvokeAsync("od.forms-designer.properties-pad." + action, arguments);
				return result.GetProperty("success").GetBoolean();
			}, TimeSpan.FromSeconds(20)), action + " " + string.Join(" ", arguments) + ": " + result);
			return result;
		}

		var row = await RowAsync("edit-font", "Font");
		var font = row.GetProperty("before");
		Assert.Equal(("Arial", "12", ""), (font.GetProperty("family").GetString(), font.GetProperty("size").GetString(), font.GetProperty("styles").GetString()));
		// Three lines of the pad: anything taller pushes the other rows away.
		Assert.InRange(row.GetProperty("height").GetDouble(), 50, 75);
		Assert.True(row.GetProperty("families").GetInt32() > 5, row.ToString());
		// Only the families in view are loaded, of hundreds.
		Assert.InRange(row.GetProperty("rendered").GetInt32(), 1, 60);
		// Each listed family is written in itself.
		Assert.False(string.IsNullOrEmpty(row.GetProperty("firstFamily").GetString()), row.ToString());
		Assert.Equal(row.GetProperty("firstFamily").GetString(), row.GetProperty("firstTypeface").GetString());

		// LibreWPF up to OpenAvalon 12.0.0-preview.208 cannot lay out text in this macOS font: the list still shows its name.
		if (OperatingSystem.IsMacOS()) {
			var scrolled = await RowAsync("edit-font", "Font", "", "Noto Sans Avestan");
			Assert.False(string.IsNullOrEmpty(scrolled.GetProperty("scrolledTypeface").GetString()), scrolled.ToString());
		}

		await RowAsync("edit-font", "Font", "family", "Courier New");
		await RowAsync("edit-font", "Font", "size", "14.5px");
		await RowAsync("edit-font", "Font", "Bold", "True");
		await RowAsync("edit-font", "Font", "Underline", "True");
		var shown = (await RowAsync("edit-font", "Font")).GetProperty("before");
		Assert.Equal(("Courier New", "14.5px", "Bold, Underline"), (shown.GetProperty("family").GetString(), shown.GetProperty("size").GetString(), shown.GetProperty("styles").GetString()));

		// A quick user does not wait for the host between two edits: none of them may be lost.
		async Task<(string?, string?, string?)> FontAsync()
		{
			var now = (await RowAsync("edit-font", "Font")).GetProperty("before");
			return (now.GetProperty("family").GetString(), now.GetProperty("size").GetString(), now.GetProperty("styles").GetString());
		}
		foreach (var (part, value) in new[] { ("size", "20"), ("Bold", "False"), ("size", "9pt"), ("Italic", "True"), ("size", "14.5px"), ("Italic", "False") })
			await RowAsync("edit-font", "Font", part, value, "False");
		await RowAsync("edit-font", "Font", "Bold", "True");
		Assert.Equal(("Courier New", "14.5px", "Bold, Underline"), await FontAsync());

		// Another control does not get the value on its way, and it is still there on the way back.
		await RowAsync("edit-font", "Font", "size", "30", "False");
		await app.InvokeAsync("od.forms-designer.select", "Form1");
		Assert.NotEqual("30px", (await FontAsync()).Item2);
		await app.InvokeAsync("od.forms-designer.select", "ok");
		Assert.Equal("30px", (await FontAsync()).Item2);

		// Undo right after an edit shows what the host has, not what was sent last.
		await RowAsync("edit-font", "Font", "Strikeout", "True", "False");
		foreach (var expected in new[] { ("Courier New", "30px", "Bold, Underline"), ("Courier New", "14.5px", "Bold, Underline") }) {
			await app.InvokeAsync("od.forms-designer.undo");
			(string?, string?, string?) now = default;
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				await app.InvokeAsync("od.forms-designer.select", "ok");
				return (now = await FontAsync()) == expected;
			}, TimeSpan.FromSeconds(20)), "After undo: " + now);
		}

		// The brush editor below the row has the colors with a name and the user's own.
		async Task<JsonElement> ColorAsync(string property, string script, Func<JsonElement, bool> matches)
		{
			var area = await app.InvokeAsync("od.property-pad.brush-area", property, script);
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				if (area.GetProperty("success").GetBoolean() && area.GetProperty("open").ValueKind == JsonValueKind.String && matches(area)) return true;
				area = await app.InvokeAsync("od.property-pad.brush-area");
				return false;
			}, TimeSpan.FromSeconds(20)), area.ToString());
			return area;
		}
		var color = await ColorAsync("BackColor", "", area => area.GetProperty("open").GetString() == "BackColor");
		Assert.Equal(2, color.GetProperty("tabs").GetArrayLength());
		await ColorAsync("", "resource:Highlight", area => area.GetProperty("kind").GetString() == "Resource");
		await ColorAsync("ForeColor", "color:#FF010203", area => area.GetProperty("open").GetString() == "ForeColor" && area.GetProperty("color").GetString() == "#FF010203");
		await app.InvokeAsync("od.property-pad.brush-area", "ForeColor");

		// The font editor of the category: one value on three lines.
		async Task TextAsync(string styles, string part = "", string value = "")
		{
			JsonElement text = default;
			if (part.Length > 0)
				Assert.True((text = await app.InvokeAsync("od.property-pad.text-category", part, value)).GetProperty("success").GetBoolean(), text.ToString());
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				text = await app.InvokeAsync("od.property-pad.text-category");
				return text.GetProperty("success").GetBoolean() && text.GetProperty("family").GetString() == "Courier New" && text.GetProperty("size").GetString() == "14.5px"
					&& text.GetProperty("on").GetString() == styles;
			}, TimeSpan.FromSeconds(20)), styles + ": " + text);
			Assert.InRange(text.GetProperty("height").GetDouble(), 71, 75);
		}
		await TextAsync("BU");
		await TextAsync("BIU", "I", "True");
		await TextAsync("BU", "I", "False");

		var boxes = await RowAsync("edit-boxes", "Padding");
		Assert.Equal(new[] { "1", "2", "3", "4" }, boxes.GetProperty("before").EnumerateArray().Select(box => box.GetString()));
		// A padding has no fractions: nothing is sent and the row shows the old value again.
		var fraction = await app.InvokeAsync("od.forms-designer.properties-pad.edit-boxes", "Padding", "1|2.5|3|4");
		Assert.False(fraction.GetProperty("success").GetBoolean(), fraction.ToString());
		Assert.Equal(new[] { "1", "2", "3", "4" }, fraction.GetProperty("after").EnumerateArray().Select(box => box.GetString()));
		await RowAsync("edit-boxes", "Padding", "8|4|8|4");

		// The layout editor stands in place of these rows: the location and the size with two boxes each.
		async Task LayoutAsync(string expected, string part = "", string value = "")
		{
			JsonElement layout = default;
			if (part.Length > 0) {
				layout = await app.InvokeAsync("od.property-pad.layout-category", part, value);
				Assert.True(layout.GetProperty("success").GetBoolean(), layout.ToString());
			}
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				layout = await app.InvokeAsync("od.property-pad.layout-category");
				return layout.GetProperty("success").GetBoolean() && layout.GetProperty("place").GetString() + layout.GetProperty("state").GetString() == expected;
			}, TimeSpan.FromSeconds(20)), expected + ": " + layout);
		}
		await LayoutAsync("20,20|160,60||||3,3,3,3|8,4,8,4");
		await LayoutAsync("30,-5|160,60||||3,3,3,3|8,4,8,4", "Location", "30,-5");
		await LayoutAsync("30,-5|170,61||||3,3,3,3|8,4,8,4", "Size", "170,61");
		await LayoutAsync("30,-5|170,61||||3,3,3,3|8,4,8,4", "Size", "170,61.5");
		await LayoutAsync("30,-5|170,61||||0,1,2,3|8,4,8,4", "Margin", "0,1,2,3");

		await app.InvokeAsync("od.file.save", Path.Combine(directory, "Form1.Designer.cs"));
		await app.InvokeAsync("od.file.save", Path.Combine(directory, "Form1.cs"));
		var code = await File.ReadAllTextAsync(Path.Combine(directory, "Form1.Designer.cs"));
		Assert.Matches(@"ok\.Font = new System\.Drawing\.Font\(""Courier New"", 14\.5F, [^|;]*FontStyle\.Bold \| System\.Drawing\.FontStyle\.Underline\)*, System\.Drawing\.GraphicsUnit\.Pixel", code);
		Assert.Matches(@"ok\.Padding = new System\.Windows\.Forms\.Padding\(8, 4, 8, 4\)", code);
		Assert.Contains("ok.BackColor = System.Drawing.SystemColors.Highlight;", code);
		Assert.Matches(@"ok\.ForeColor = System\.Drawing\.Color\.FromArgb\((255, )?1, 2, 3\)", code);
		Assert.Matches(@"ok\.Margin = new System\.Windows\.Forms\.Padding\(0, 1, 2, 3\)", code);
		Assert.Matches(@"ok\.Location = new System\.Drawing\.Point\(30, -5\)", code);
		Assert.Matches(@"ok\.Size = new System\.Drawing\.Size\(170, 61\)", code);
		await app.InvokeAsync("od.close-active-view");
	}

	/// <summary>The Properties pad shows the texts that two ToolTips give a button, each as its own row, and an edit changes
	/// the call of the right ToolTip in the saved file.</summary>
	[Fact]
	[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWinForms)]
	public Task PropertiesPadToolTips_ChangeTheCallsInTheSource_LibreWinForms() => PropertiesPadToolTipsAsync(RuntimeCell.LibreWinForms);

	[Fact(Skip = "The Microsoft designer backends are Windows-only; see AddInTests.MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(AddInTests.MicrosoftDesignerBackendsAvailable), SkipType = typeof(AddInTests))]
	[Trait("DesignerBackend", "Microsoft")]
	[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
	public Task PropertiesPadToolTips_ChangeTheCallsInTheSource_MicrosoftWinForms() => PropertiesPadToolTipsAsync(RuntimeCell.MicrosoftWinForms);

	async Task PropertiesPadToolTipsAsync(string cell)
	{
		var directory = await OpenFixture(cell, """
			namespace WinFormsSample {
			partial class Form1 {
			    private System.ComponentModel.IContainer components = null;
			    private System.Windows.Forms.Button ok;
			    private System.Windows.Forms.ToolTip toolTip1, toolTip2;
			    private void InitializeComponent() {
			        this.components = new System.ComponentModel.Container();
			        this.toolTip1 = new System.Windows.Forms.ToolTip(this.components);
			        this.toolTip2 = new System.Windows.Forms.ToolTip(this.components);
			        this.ok = new System.Windows.Forms.Button();
			        this.ok.Location = new System.Drawing.Point(20, 20);
			        this.ok.Name = "ok";
			        this.ok.Size = new System.Drawing.Size(160, 60);
			        this.ok.Text = "OK";
			        this.toolTip1.SetToolTip(this.ok, "Old");
			        this.toolTip2.SetToolTip(this.ok, "Other");
			        this.Controls.Add(this.ok);
			        this.ClientSize = new System.Drawing.Size(420, 260);
			        this.Name = "Form1";
			    }
			}}
			""");
		await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
		await app.InvokeAsync("od.forms-designer.select", "ok");
		async Task EditAsync(string row, string before, string value)
		{
			JsonElement result = default;
			// The pad can still show the rows of the state before.
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				result = await app.InvokeAsync("od.forms-designer.properties-pad.edit", row, value);
				return result.GetProperty("success").GetBoolean();
			}, TimeSpan.FromSeconds(20)), row + ": " + result);
			Assert.Equal(before, result.GetProperty("before").GetString());
			Assert.True(result.GetProperty("error").ValueKind == JsonValueKind.Null, row + ": " + result);
		}
		await EditAsync("ToolTip_toolTip1", "Old", "Confirms");
		await EditAsync("ToolTip_toolTip2", "Other", "");

		await app.InvokeAsync("od.file.save", Path.Combine(directory, "Form1.Designer.cs"));
		await app.InvokeAsync("od.file.save", Path.Combine(directory, "Form1.cs"));
		var code = await File.ReadAllTextAsync(Path.Combine(directory, "Form1.Designer.cs"));
		Assert.Matches(@"toolTip1\.SetToolTip\((this\.)?ok, ""Confirms""\);", code);
		Assert.DoesNotContain("toolTip2.SetToolTip", code, StringComparison.Ordinal);
		Assert.DoesNotContain("ok.ToolTip", code, StringComparison.Ordinal);
		await app.InvokeAsync("od.close-active-view");
	}

	/// <summary>A BindingSource takes a class of the project in the Properties pad, a text box is bound to one of its members, and what
	/// is written compiles.</summary>
	[Fact]
	[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWinForms)]
	public Task PropertiesPadBindings_AreWrittenToTheSource_LibreWinForms() => PropertiesPadBindingsAsync(RuntimeCell.LibreWinForms);

	[Fact(Skip = "The Microsoft designer backends are Windows-only; see AddInTests.MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(AddInTests.MicrosoftDesignerBackendsAvailable), SkipType = typeof(AddInTests))]
	[Trait("DesignerBackend", "Microsoft")]
	[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
	public Task PropertiesPadBindings_AreWrittenToTheSource_MicrosoftWinForms() => PropertiesPadBindingsAsync(RuntimeCell.MicrosoftWinForms);

	async Task PropertiesPadBindingsAsync(string cell)
	{
		var directory = await OpenFixture(cell, """
			namespace WinFormsSample {
			partial class Form1 {
			    private System.ComponentModel.IContainer components = null;
			    private System.Windows.Forms.TextBox nameBox, noteBox;
			    private System.Windows.Forms.BindingSource customers;
			    private void InitializeComponent() {
			        this.components = new System.ComponentModel.Container();
			        this.nameBox = new System.Windows.Forms.TextBox();
			        this.noteBox = new System.Windows.Forms.TextBox();
			        this.customers = new System.Windows.Forms.BindingSource(this.components);
			        this.nameBox.Location = new System.Drawing.Point(20, 20);
			        this.nameBox.Name = "nameBox";
			        this.noteBox.Location = new System.Drawing.Point(20, 60);
			        this.noteBox.Name = "noteBox";
			        this.Controls.Add(this.nameBox);
			        this.Controls.Add(this.noteBox);
			        this.ClientSize = new System.Drawing.Size(420, 260);
			        this.Name = "Form1";
			    }
			}}
			""", """
			namespace WinFormsSample {
			public partial class Form1 : System.Windows.Forms.Form {
			    public Form1() { InitializeComponent(); }
			}
			public class Customer {
			    public string Name { get; set; } = "";
			    public string Note { get; set; } = "";
			}}
			""");
		string FilePath(string name) => Path.Combine(directory, name);
		async Task BuildAsync()
		{
			using var build = Process.Start(new ProcessStartInfo("dotnet") {
				ArgumentList = { "build", FilePath(cell == RuntimeCell.MicrosoftWinForms ? "WinFormsSample.csproj" : "LibreWinFormsSample.csproj"),
					"--no-restore", "--verbosity", "quiet", "-p:UseSharedCompilation=false", "-nodeReuse:false" },
				UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
			})!;
			var output = await build.StandardOutput.ReadToEndAsync();
			await build.WaitForExitAsync();
			Assert.True(build.ExitCode == 0, output);
		}
		async Task<string> SaveAsync()
		{
			await app.InvokeAsync("od.file.save", FilePath("Form1.Designer.cs"));
			await app.InvokeAsync("od.file.save", FilePath("Form1.cs"));
			return await File.ReadAllTextAsync(FilePath("Form1.Designer.cs"));
		}
		async Task InPadAsync(string component, string action, params string[] arguments)
		{
			JsonElement result = default;
			// The pad can still show the rows of the state before.
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				await app.InvokeAsync("od.forms-designer.select", component);
				result = await app.InvokeAsync("od.forms-designer.properties-pad." + action, arguments);
				return result.GetProperty("success").GetBoolean();
			}, TimeSpan.FromSeconds(20)), component + "." + arguments[0] + ": " + result);
		}

		// The classes of the project come from its output, which the design host reads when the form is opened.
		await BuildAsync();
		await app.InvokeAsync("od.close-active-view");
		await app.InvokeAsync("od.open-file", FilePath("Form1.cs"));
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
			(await app.InvokeAsync("od.forms-designer.status")).GetProperty("designerLoaded").GetBoolean(), TimeSpan.FromSeconds(120)));
		await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
		await InPadAsync("customers", "edit", "DataSource", "WinFormsSample.Customer");
		await InPadAsync("nameBox", "edit", "DataBindings_Text", "customers - Name");
		await InPadAsync("noteBox", "edit", "DataBindings_Text", "customers - Note");
		var code = await SaveAsync();
		Assert.Matches(@"customers\.DataSource = typeof\((global::)?WinFormsSample\.Customer\);", code);
		Assert.Matches(@"nameBox\.DataBindings\.Add\(new System\.Windows\.Forms\.Binding\(""Text"", (this\.)?customers, ""Name"", true\)\);", code);
		Assert.Matches(@"noteBox\.DataBindings\.Add\(.*""Note"", true\)\);", code);
		await BuildAsync();

		await InPadAsync("noteBox", "reset", "DataBindings_Text");
		code = await SaveAsync();
		Assert.DoesNotContain("noteBox.DataBindings", code, StringComparison.Ordinal);
		Assert.Contains("nameBox.DataBindings", code, StringComparison.Ordinal);
		await app.InvokeAsync("od.close-active-view");
	}

	/// <summary>The whole way of a form with pictures in its .resx: open it, edit it, save it, build it, close it, open it again and go
	/// on editing. What the first round wrote is what the second one shows, and editing there and back leaves the same file.</summary>
	[Fact]
	[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWinForms)]
	public Task OpenEditSaveBuildReopen_KeepsTheForm_LibreWinForms() => OpenEditSaveBuildReopenAsync(RuntimeCell.LibreWinForms);

	[Fact(Skip = "The Microsoft designer backends are Windows-only; see AddInTests.MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(AddInTests.MicrosoftDesignerBackendsAvailable), SkipType = typeof(AddInTests))]
	[Trait("DesignerBackend", "Microsoft")]
	[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
	public Task OpenEditSaveBuildReopen_KeepsTheForm_MicrosoftWinForms() => OpenEditSaveBuildReopenAsync(RuntimeCell.MicrosoftWinForms);

	async Task OpenEditSaveBuildReopenAsync(string cell)
	{
		const string title = "Order \"42\" \\ Größe ✓";
		var directory = await OpenFixture(cell, await File.ReadAllTextAsync(
			Path.Combine(Path.GetDirectoryName(app.WinFormsSampleSolutionPath)!, "Form1.Designer.cs")));
		string FilePath(string name) => Path.Combine(directory, name);
		var resources = await File.ReadAllTextAsync(FilePath("Form1.resx"));
		async Task EditAsync(string component, string row, string before, string value)
		{
			JsonElement result = default;
			// The pad can still show the rows of the state before.
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				await app.InvokeAsync("od.forms-designer.select", component);
				result = await app.InvokeAsync("od.forms-designer.properties-pad.edit", row, value);
				return result.GetProperty("success").GetBoolean() && result.GetProperty("selectedName").GetString() == component;
			}, TimeSpan.FromSeconds(20)), component + "." + row + ": " + result);
			Assert.Equal(before, result.GetProperty("before").GetString());
		}
		async Task<string> SaveAsync()
		{
			foreach (var name in new[] { "Form1.Designer.cs", "Form1.cs" })
				await app.InvokeAsync("od.file.save", FilePath(name));
			return await File.ReadAllTextAsync(FilePath("Form1.Designer.cs"));
		}
		async Task SucceedsAsync(string action, params object[] arguments)
		{
			var result = await app.InvokeAsync("od.forms-designer." + action, arguments);
			Assert.True(result.GetProperty("success").GetBoolean(), action + ": " + result);
		}

		async Task<JsonElement> DesignerAsync()
		{
			JsonElement status = default;
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				status = await app.InvokeAsync("od.forms-designer.status");
				return status.GetProperty("designerLoaded").GetBoolean();
			}, TimeSpan.FromSeconds(120)), status.ToString());
			return status;
		}

		await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
		await EditAsync("Form1", "Text", "Form1", title);
		await EditAsync("dropPanel", "Anchor", "Top, Left", "Top, Bottom, Left, Right");
		await SucceedsAsync("add-control", "Form1", "System.Windows.Forms.Button", "saveButton", 290, 200);
		await EditAsync("saveButton", "Enabled", "True", "False");
		await SucceedsAsync("set-event", "saveButton", "Click", "saveButton_Click");
		// A new handler shows its code; go back to the form.
		await SucceedsAsync("activate-design");
		await DesignerAsync();
		await SucceedsAsync("set-bounds", "saveButton", 288, 240, 100, 32);
		var saved = await SaveAsync();
		Assert.Matches(@"saveButton\.Click \+= ", saved);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(await File.ReadAllTextAsync(FilePath("Form1.cs")), @"void saveButton_Click\("));
		Assert.Contains("GetObject(\"dropPanel.BackgroundImage\")", saved, StringComparison.Ordinal);
		Assert.Equal(resources, await File.ReadAllTextAsync(FilePath("Form1.resx")));

		// What the designer wrote compiles.
		var project = cell == RuntimeCell.MicrosoftWinForms ? "WinFormsSample.csproj" : "LibreWinFormsSample.csproj";
		async Task BuildAsync()
		{
			using var build = Process.Start(new ProcessStartInfo("dotnet") {
				ArgumentList = { "build", FilePath(project), "--no-restore", "--verbosity", "quiet", "-p:UseSharedCompilation=false", "-nodeReuse:false" },
				UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
			})!;
			var output = await build.StandardOutput.ReadToEndAsync();
			await build.WaitForExitAsync();
			Assert.True(build.ExitCode == 0, output + saved);
		}
		await BuildAsync();

		await app.InvokeAsync("od.close-active-view");
		Assert.False((await app.InvokeAsync("od.forms-designer.status")).GetProperty("designerLoaded").GetBoolean());
		await app.InvokeAsync("od.open-file", FilePath("Form1.cs"));
		var status = await DesignerAsync();
		RuntimeCell.AssertWinFormsBackend(status, cell);
		Assert.Superset(new HashSet<string?> { "dropPanel", "saveButton" },
			status.GetProperty("controlNames").EnumerateArray().Select(name => name.GetString()).ToHashSet());

		// Each edit reports the value it replaces: the one that the first round saved.
		await EditAsync("Form1", "Text", title, "Changed");
		await EditAsync("dropPanel", "Anchor", "Top, Bottom, Left, Right", "Top, Left");
		await EditAsync("saveButton", "Enabled", "False", "True");
		Assert.NotEqual(saved, await SaveAsync());
		// The design host has loaded the output of the first build. On Windows it must not keep the file from being replaced.
		await BuildAsync();
		await EditAsync("saveButton", "Enabled", "True", "False");
		await EditAsync("dropPanel", "Anchor", "Top, Left", "Top, Bottom, Left, Right");
		await EditAsync("Form1", "Text", "Changed", title);
		Assert.Equal(saved, await SaveAsync());
		await app.InvokeAsync("od.close-active-view");
	}

	/// <summary>A component renamed in the Properties pad is renamed in Form1.cs too, as one step of the designer's undo, and the
	/// project still builds.</summary>
	[Fact]
	[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWinForms)]
	public Task RenamedComponent_IsRenamedInTheCodeOfTheForm_LibreWinForms() => RenamedComponentAsync(RuntimeCell.LibreWinForms);

	[Fact(Skip = "The Microsoft designer backends are Windows-only; see AddInTests.MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(AddInTests.MicrosoftDesignerBackendsAvailable), SkipType = typeof(AddInTests))]
	[Trait("DesignerBackend", "Microsoft")]
	[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
	public Task RenamedComponent_IsRenamedInTheCodeOfTheForm_MicrosoftWinForms() => RenamedComponentAsync(RuntimeCell.MicrosoftWinForms);

	async Task RenamedComponentAsync(string cell)
	{
		var sample = Path.GetDirectoryName(app.WinFormsSampleSolutionPath)!;
		var code = (await File.ReadAllTextAsync(Path.Combine(sample, "Form1.cs")))
			.Replace("            InitializeComponent();", "            InitializeComponent();\n            this.dropPanel.Visible = dropPanel != null; // dropPanel", StringComparison.Ordinal);
		var directory = await OpenFixture(cell, await File.ReadAllTextAsync(Path.Combine(sample, "Form1.Designer.cs")), code);
		async Task<string> SaveAsync()
		{
			foreach (var name in new[] { "Form1.Designer.cs", "Form1.cs" })
				await app.InvokeAsync("od.file.save", Path.Combine(directory, name));
			return await File.ReadAllTextAsync(Path.Combine(directory, "Form1.cs"));
		}
		async Task HistoryAsync(string action)
		{
			JsonElement result = default;
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				result = await app.InvokeAsync("od.forms-designer." + action);
				return result.GetProperty("success").GetBoolean();
			}, TimeSpan.FromSeconds(30)), action + ": " + result);
		}

		await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
		JsonElement edited = default;
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
			await app.InvokeAsync("od.forms-designer.select", "dropPanel");
			edited = await app.InvokeAsync("od.forms-designer.properties-pad.edit", "Name", "board");
			return edited.GetProperty("success").GetBoolean();
		}, TimeSpan.FromSeconds(20)), edited.ToString());
		var renamed = code.Replace("this.dropPanel.Visible = dropPanel != null", "this.board.Visible = board != null", StringComparison.Ordinal);
		Assert.Equal(renamed, await SaveAsync());
		Assert.DoesNotContain("dropPanel;", await File.ReadAllTextAsync(Path.Combine(directory, "Form1.Designer.cs")), StringComparison.Ordinal);
		await HistoryAsync("undo");
		Assert.Equal(code, await SaveAsync());
		await HistoryAsync("redo");
		Assert.Equal(renamed, await SaveAsync());

		using var build = Process.Start(new ProcessStartInfo("dotnet") {
			ArgumentList = { "build", Path.Combine(directory, cell == RuntimeCell.MicrosoftWinForms ? "WinFormsSample.csproj" : "LibreWinFormsSample.csproj"),
				"--no-restore", "--verbosity", "quiet", "-p:UseSharedCompilation=false", "-nodeReuse:false" },
			UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
		})!;
		var output = await build.StandardOutput.ReadToEndAsync();
		await build.WaitForExitAsync();
		Assert.True(build.ExitCode == 0, output);
		await app.InvokeAsync("od.close-active-view");
	}

	/// <summary>A language chosen in the Properties pad makes the form localizable. Its texts go into the .resx of that language, and the
	/// built program shows them.</summary>
	[Fact]
	[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWinForms)]
	public Task Language_WritesTheTextsToItsResources_AndTheProgramShowsThem_LibreWinForms() => LanguageAsync(RuntimeCell.LibreWinForms);

	[Fact(Skip = "The Microsoft designer backends are Windows-only; see AddInTests.MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(AddInTests.MicrosoftDesignerBackendsAvailable), SkipType = typeof(AddInTests))]
	[Trait("DesignerBackend", "Microsoft")]
	[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
	public Task Language_WritesTheTextsToItsResources_AndTheProgramShowsThem_MicrosoftWinForms() => LanguageAsync(RuntimeCell.MicrosoftWinForms);

	async Task LanguageAsync(string cell)
	{
		var directory = await OpenFixture(cell, """
			namespace WinFormsSample {
			partial class Form1 {
			    private System.Windows.Forms.Button closeButton;
			    private void InitializeComponent() {
			        this.closeButton = new System.Windows.Forms.Button();
			        this.closeButton.Location = new System.Drawing.Point(20, 30);
			        this.closeButton.Name = "closeButton";
			        this.closeButton.Size = new System.Drawing.Size(90, 30);
			        this.closeButton.Text = "Close";
			        this.Controls.Add(this.closeButton);
			        this.ClientSize = new System.Drawing.Size(600, 400);
			    }
			}}
			""", """
			using System;
			using System.Globalization;
			using System.IO;
			using System.Windows.Forms;
			namespace WinFormsSample {
			public partial class Form1 : Form {
			    public Form1() {
			        var probe = Environment.GetEnvironmentVariable("OD_LANGUAGE_PROBE");
			        if (probe == null) { InitializeComponent(); return; }
			        var lines = "";
			        foreach (var language in new[] { "en", "fr-CA" }) {
			            CultureInfo.CurrentUICulture = new CultureInfo(language);
			            Controls.Clear();
			            InitializeComponent();
			            lines += closeButton.Text + " " + closeButton.Left + "," + closeButton.Top + " " + closeButton.Width + "\n";
			        }
			        File.WriteAllText(probe, lines);
			        Environment.Exit(0);
			    }
			}}
			""");
		var project = Path.Combine(directory, cell == RuntimeCell.MicrosoftWinForms ? "WinFormsSample.csproj" : "LibreWinFormsSample.csproj");
		var projectText = await File.ReadAllTextAsync(project);
		string FileText(string name) => File.ReadAllText(Path.Combine(directory, name));
		async Task EditAsync(string component, string property, string value)
		{
			JsonElement edited = default;
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				await app.InvokeAsync("od.forms-designer.select", component);
				edited = await app.InvokeAsync("od.forms-designer.properties-pad.edit", property, value);
				return edited.GetProperty("success").GetBoolean();
			}, TimeSpan.FromSeconds(20)), edited.ToString());
		}

		await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
		await EditAsync("Form1", "Language", "French [fr]");
		await EditAsync("closeButton", "Text", "Fermer");
		Assert.True((await app.InvokeAsync("od.forms-designer.set-bounds", "closeButton", "50", "60", "90", "30")).GetProperty("success").GetBoolean());
		await app.InvokeAsync("od.file.save", Path.Combine(directory, "Form1.cs"));
		Assert.Contains("<value>Fermer</value>", FileText("Form1.fr.resx"), StringComparison.Ordinal);
		Assert.DoesNotContain("closeButton.Size", FileText("Form1.fr.resx"), StringComparison.Ordinal);
		Assert.Contains("<value>Close</value>", FileText("Form1.resx"), StringComparison.Ordinal);
		Assert.DoesNotContain("\"Close\"", FileText("Form1.Designer.cs"), StringComparison.Ordinal);

		// A language that is only looked at gets no file, and the default one has its own text again.
		await EditAsync("Form1", "Language", "German [de]");
		await EditAsync("Form1", "Language", "(Default)");
		await EditAsync("closeButton", "Text", "Quit");
		await app.InvokeAsync("od.file.save", Path.Combine(directory, "Form1.cs"));
		Assert.False(File.Exists(Path.Combine(directory, "Form1.de.resx")));
		Assert.Contains("<value>Quit</value>", FileText("Form1.resx"), StringComparison.Ordinal);
		Assert.Contains("<value>Fermer</value>", FileText("Form1.fr.resx"), StringComparison.Ordinal);
		// The SDK takes the new files in by itself; items of their own would break the build.
		Assert.Equal(projectText, await File.ReadAllTextAsync(project));

		using var build = Process.Start(new ProcessStartInfo("dotnet") {
			ArgumentList = { "build", project, "--no-restore", "--verbosity", "quiet", "-p:UseSharedCompilation=false", "-nodeReuse:false" },
			UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
		})!;
		var output = await build.StandardOutput.ReadToEndAsync();
		await build.WaitForExitAsync();
		Assert.True(build.ExitCode == 0, output);
		var probe = Path.Combine(directory, "probe.txt");
		using var program = Process.Start(new ProcessStartInfo("dotnet") {
			ArgumentList = { "run", "--no-build", "--project", project }, UseShellExecute = false, CreateNoWindow = true, Environment = { ["OD_LANGUAGE_PROBE"] = probe }
		})!;
		await program.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
		Assert.Equal("Quit 20,30 90\nFermer 50,60 90\n", await File.ReadAllTextAsync(probe));
		await app.InvokeAsync("od.close-active-view");
	}

	/// <summary>A rubber band inside a panel that fills the form selects the controls it touches, and Tab, the arrow keys and
	/// a drag act on that selection. The canvas's own handling runs in process, without the mouse or the keyboard focus.</summary>
	[Fact]
	[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWinForms)]
	public Task CanvasRubberBandAndKeys_ActOnTheControlsInAFullFormPanel_LibreWinForms()
		=> CanvasRubberBandAndKeysAsync(RuntimeCell.LibreWinForms);

	[Fact(Skip = "The Microsoft designer backends are Windows-only; see AddInTests.MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(AddInTests.MicrosoftDesignerBackendsAvailable), SkipType = typeof(AddInTests))]
	[Trait("DesignerBackend", "Microsoft")]
	[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
	public Task CanvasRubberBandAndKeys_ActOnTheControlsInAFullFormPanel_MicrosoftWinForms()
		=> CanvasRubberBandAndKeysAsync(RuntimeCell.MicrosoftWinForms);

	async Task CanvasRubberBandAndKeysAsync(string cell)
	{
		static string Button(string name, int x, int y, int tab) => $"""
			        this.{name} = new System.Windows.Forms.Button();
			        this.{name}.Location = new System.Drawing.Point({x}, {y});
			        this.{name}.Name = "{name}";
			        this.{name}.Size = new System.Drawing.Size(100, 32);
			        this.{name}.TabIndex = {tab};
			        this.board.Controls.Add(this.{name});

			""";
		var directory = await OpenFixture(cell, $$$"""
			namespace WinFormsSample {
			partial class Form1 {
			    private System.Windows.Forms.Panel board;
			    private System.Windows.Forms.Button first, second, third;
			    private void InitializeComponent() {
			        this.board = new System.Windows.Forms.Panel();
			        this.board.Dock = System.Windows.Forms.DockStyle.Fill;
			        this.board.Name = "board";
			        this.board.TabIndex = 0;
			{{{Button("first", 20, 20, 1)}}}{{{Button("second", 160, 20, 2)}}}{{{Button("third", 20, 120, 3)}}}        this.Controls.Add(this.board);
			        this.ClientSize = new System.Drawing.Size(420, 260);
			        this.Name = "Form1";
			    }
			}}
			""");
		async Task<string> SelectedAsync() => (await app.InvokeAsync("od.forms-designer.status")).GetProperty("selectedComponent").GetString()!;
		async Task PressAsync(string key)
		{
			var pressed = await app.InvokeAsync("od.design-canvas.press-key", key);
			Assert.True(pressed.GetProperty("accepted").GetBoolean(), key + ": " + pressed);
		}
		async Task<(int, int)[]> PositionsAsync()
		{
			await app.InvokeAsync("od.file.save", Path.Combine(directory, "Form1.Designer.cs"));
			await app.InvokeAsync("od.file.save", Path.Combine(directory, "Form1.cs"));
			var code = await File.ReadAllTextAsync(Path.Combine(directory, "Form1.Designer.cs"));
			return new[] { "first", "second", "third" }.Select(name => {
				var match = System.Text.RegularExpressions.Regex.Match(code, name + @"\.Location = new (?:System\.Drawing\.)?Point\((\d+), (\d+)\)");
				Assert.True(match.Success, code);
				return (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value));
			}).ToArray();
		}

		// Design units, from the screen bounds the designer reports: "first" is 100 units wide.
		async Task<(double X, double Y, double Width)> ScreenAsync(string name)
		{
			var bounds = await app.InvokeAsync("od.forms-designer.query-control-screen-bounds", name);
			return (bounds.GetProperty("x").GetDouble(), bounds.GetProperty("y").GetDouble(), bounds.GetProperty("width").GetDouble());
		}
		var (form, button) = (await ScreenAsync("Form1"), await ScreenAsync("first"));
		var scale = button.Width / 100;
		var (x, y) = ((button.X - form.X) / scale, (button.Y - form.Y) / scale);

		var band = await app.InvokeAsync("od.design-canvas.rubber-band", x - 8, y - 8, x + 250, y + 40);
		Assert.True(band.GetProperty("accepted").GetBoolean(), band.ToString());
		Assert.Equal("first", await SelectedAsync());
		await PressAsync("Right");
		Assert.Equal(new[] { (21, 20), (161, 20), (20, 120) }, await PositionsAsync());

		// A drag of one of them takes the other along. Snapping may change the distance, not make it differ.
		var drag = await app.InvokeAsync("od.design-canvas.drag", x + 10, y + 10, 33, 47);
		Assert.Equal("first", drag.GetProperty("dragged").GetString());
		var moved = await PositionsAsync();
		var (dx, dy) = (moved[0].Item1 - 21, moved[0].Item2 - 20);
		Assert.InRange(dx, 20, 46);
		Assert.InRange(dy, 34, 60);
		Assert.Equal(new[] { (21 + dx, 20 + dy), (161 + dx, 20 + dy), (20, 120) }, moved);

		// Tab walks the controls in tab order and selects one of them, however often it is pressed.
		foreach (var next in new[] { "second", "third", "board", "first" }) {
			await PressAsync("Tab");
			Assert.Equal(next, await SelectedAsync());
		}

		// An edit is saved when the source pane was the active one, too.
		var shown = await app.InvokeAsync("od.design-canvas.show-source");
		Assert.DoesNotContain("Designer", shown.GetProperty("activeView").GetString()!);
		await PressAsync("Right");
		moved[0].Item1++;
		Assert.Equal(moved, await PositionsAsync());
		await app.InvokeAsync("od.close-active-view");
	}

    // The two popup kinds must exercise the same pointer -> focused editor -> key ->
    // property transaction path. Calling set-property here would miss the original bug.
    [Theory]
    [InlineData("contextMenu", "contextItem")]
    [InlineData("fileItem", "menuItem")]
    [Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
    public async Task PopupItem_Click_Edit_Cancel_Commit_Undo(string owner, string item)
    {
		// LibreWinForms attaches ToolStripMenuItemDesigner, but selecting a menu item does not expand
		// its dropdown yet (no popup, no "Type Here"/insertion node), so skip off Windows for now.
		Assert.SkipUnless(MicrosoftCell, "LibreWinForms: selecting a menu item does not expand its dropdown yet.");
        await OpenFixture(RuntimeCell.MicrosoftWinForms);
        Assert.True((await app.InvokeAsync("od.forms-designer.select", owner)).GetProperty("success").GetBoolean());
        await ClickItem(item);
        await AssertEditing(item, "Original");
        Assert.True((await app.InvokeAsync("od.forms-designer.item-editor-input", "Discarded", true)).GetProperty("success").GetBoolean());
        Assert.Equal("Original", (await Editor()).GetProperty("selectedText").GetString());
        await ClickItem(item);
        await AssertEditing(item, "Original");
        Assert.True((await app.InvokeAsync("od.forms-designer.item-editor-input", "Edited", false)).GetProperty("success").GetBoolean());
        Assert.Equal("Edited", (await Editor()).GetProperty("selectedText").GetString());
        Assert.True((await app.InvokeAsync("od.forms-designer.status")).GetProperty("canUndo").GetBoolean());
        await app.InvokeFormsHistoryAsync("od.forms-designer.undo");
        await app.InvokeAsync("od.forms-designer.select", owner);
        await ClickItem(item);
        await AssertEditing(item, "Original");
        await app.InvokeAsync("od.forms-designer.item-editor-input", "Original", true);
        await app.InvokeAsync("od.close-active-view");
    }

    [Theory]
    [InlineData("contextMenu")]
    [InlineData("fileItem")]
    [Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
    public async Task PopupTypeHere_Click_CreateItem_AndUndoRemovesIt(string owner)
    {
		// LibreWinForms attaches ToolStripMenuItemDesigner, but selecting a menu item does not expand
		// its dropdown yet (no popup, no "Type Here"/insertion node), so skip off Windows for now.
		Assert.SkipUnless(MicrosoftCell, "LibreWinForms: selecting a menu item does not expand its dropdown yet.");
        await OpenFixture(RuntimeCell.MicrosoftWinForms);
        var beforeNames = (await app.InvokeAsync("od.forms-designer.status")).GetProperty("controlNames")
            .EnumerateArray().Select(name => name.GetString()).ToHashSet(StringComparer.Ordinal);
        await app.InvokeAsync("od.forms-designer.select", owner);
        JsonElement status = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
            status = await app.InvokeAsync("od.forms-designer.popup-type-here-status");
            return status.GetProperty("items").EnumerateArray().Any(item => item.GetProperty("ownerId").GetString() == owner);
        }, TimeSpan.FromSeconds(10)), status.ToString());
        await Click(await AtRest(async () => (await app.InvokeAsync("od.forms-designer.popup-type-here-status")).GetProperty("items").EnumerateArray()
            .SingleOrDefault(item => item.GetProperty("ownerId").GetString() == owner)));
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            (await app.InvokeAsync("od.forms-designer.popup-type-here-status")).GetProperty("items").EnumerateArray()
                .Any(item => item.GetProperty("ownerId").GetString() == owner && item.GetProperty("editing").GetBoolean() && item.GetProperty("focused").GetBoolean()),
            TimeSpan.FromSeconds(10)));
        Assert.True((await app.InvokeAsync("od.forms-designer.popup-type-here-input", "Created", false)).GetProperty("success").GetBoolean());
        JsonElement afterAdd = default;
        string createdName = null;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
            afterAdd = await app.InvokeAsync("od.forms-designer.status");
            // A typed item is named after its text.
            createdName = afterAdd.GetProperty("controlNames").EnumerateArray().Select(name => name.GetString())
                .FirstOrDefault(name => !beforeNames.Contains(name) && name == "createdToolStripMenuItem");
            return createdName != null;
        }, TimeSpan.FromSeconds(10)), afterAdd.ToString());
        await app.InvokeAsync("od.forms-designer.select", createdName);
        Assert.Equal("Created", (await Editor()).GetProperty("selectedText").GetString());
        await app.InvokeFormsHistoryAsync("od.forms-designer.undo");
        JsonElement afterUndo = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
            afterUndo = await app.InvokeAsync("od.forms-designer.status");
            return !afterUndo.GetProperty("controlNames").EnumerateArray().Any(name => name.GetString() == createdName);
        }, TimeSpan.FromSeconds(20)), afterUndo.ToString());
        await app.InvokeAsync("od.close-active-view");
    }

    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinForms)]
    public async Task StatusStrip_InsertionNode_Click_AddsItem_AndUndoRemovesIt()
    {
		// LibreWinForms attaches ToolStripMenuItemDesigner, but selecting a menu item does not expand
		// its dropdown yet (no popup, no "Type Here"/insertion node), so skip off Windows for now.
		Assert.SkipUnless(MicrosoftCell, "LibreWinForms: selecting a menu item does not expand its dropdown yet.");
        await OpenFixture(RuntimeCell.MicrosoftWinForms);
        await app.InvokeAsync("od.forms-designer.select", "statusStrip");
        var bounds = await AtRest(async () => (await Editor()).GetProperty("insertion"));
        await app.InvokeAsync("od.pointer-events", true);
        await Click(bounds);
        JsonElement menu = default;
        if (!await OpenDevelopAppFixture.PollUntilAsync(async () => {
            menu = await app.InvokeAsync("od.forms-designer.item-insertion-popup-status");
            return menu.GetProperty("open").GetBoolean() && menu.GetProperty("items").GetArrayLength() == 4;
        }, TimeSpan.FromSeconds(10)))
            Assert.Fail($"{menu}\nclicked: {bounds}\nnow: {await Editor()}\npointer events: {await app.InvokeAsync("od.pointer-events", false)}");
        var statusLabel = menu.GetProperty("items").EnumerateArray().Single(item =>
            item.GetProperty("typeName").GetString() == "ToolStripStatusLabel");
        await Click(statusLabel);
        JsonElement afterAdd = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
            afterAdd = await app.InvokeAsync("od.forms-designer.status");
            return afterAdd.GetProperty("controlNames").EnumerateArray()
                .Any(name => name.GetString() == "toolStripStatusLabel");
        }, TimeSpan.FromSeconds(10)), afterAdd.ToString());
        Assert.True(afterAdd.GetProperty("canUndo").GetBoolean());
        await app.InvokeFormsHistoryAsync("od.forms-designer.undo");
        JsonElement afterUndo = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
            afterUndo = await app.InvokeAsync("od.forms-designer.status");
            return !afterUndo.GetProperty("controlNames").EnumerateArray()
                .Any(name => name.GetString() == "toolStripStatusLabel");
        }, TimeSpan.FromSeconds(20)), afterUndo.ToString());
        await app.InvokeAsync("od.close-active-view");
    }

    Task<JsonElement> Editor() => app.InvokeAsync("od.forms-designer.item-editor-status");

    async Task AssertEditing(string name, string text)
    {
        JsonElement state = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
            state = await Editor();
            return state.GetProperty("editing").GetBoolean() && state.GetProperty("visible").GetBoolean()
                && state.GetProperty("focused").GetBoolean();
        }, TimeSpan.FromSeconds(10)), state.ToString());
        Assert.Equal(name, state.GetProperty("componentName").GetString());
        Assert.Equal(text, state.GetProperty("text").GetString());
        Assert.NotEmpty(state.GetProperty("popupOwners").EnumerateArray());
        // A second read catches selection-refresh cancellation after the click completed.
        Assert.True((await Editor()).GetProperty("focused").GetBoolean());
    }

    async Task ClickItem(string item) => await Click(await AtRest(() => app.InvokeAsync("od.forms-designer.query-control-screen-bounds", item)));

    /// <summary>The bounds once they stay the same: the canvas scrolls to a menu a moment after it opened, and is fitted, or gets its
    /// tray, right after the load. A click at the place from before that hits something else.</summary>
    static async Task<JsonElement> AtRest(Func<Task<JsonElement>> read)
    {
        JsonElement bounds = default;
        var equalReads = 0;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
            var next = (await read()).Clone();
            equalReads = next.ValueKind == JsonValueKind.Object && bounds.ValueKind == JsonValueKind.Object
                && next.GetRawText() == bounds.GetRawText() ? equalReads + 1 : 0;
            bounds = next;
            return equalReads >= 3;
        }, TimeSpan.FromSeconds(10), initialDelayMs: 100, maxDelayMs: 100), "This does not come to rest: " + bounds);
        return bounds;
    }

    async Task Click(JsonElement bounds)
    {
        var x = bounds.GetProperty("x").GetDouble() + bounds.GetProperty("width").GetDouble() / 2;
        var y = bounds.GetProperty("y").GetDouble() + bounds.GetProperty("height").GetDouble() / 2;
        Assert.True((await app.PressPointerAsync(x, y)).GetProperty("ok").GetBoolean());
        try { }
        finally { Assert.True((await app.ReleasePointerAsync(x, y)).GetProperty("ok").GetBoolean()); }
    }

    /// <summary>Opens a copy of the sample with this designer code (null: the menu form) and returns its folder.</summary>
    async Task<string> OpenFixture(string cell, string? designerCode = null, string? formCode = null)
    {
        var microsoft = cell == RuntimeCell.MicrosoftWinForms;
        // Never edit the user's Jexus solution or the tracked sample: each test designs a unique
        // copy. The IDE keeps that copy open until another solution replaces it, so the fixture
        // deletes it at shutdown, after the IDE has stopped (OD_TEST_KEEP_ARTIFACTS=1 keeps it for
        // failure inspection). Off Windows the copy sits in the LibreWinForms sample's own obj/
        // (git-ignored, outside its compile globs) so it inherits the same SDK, package-version and
        // feed configuration the real sample restores with; a system temp folder has none of them.
        var directory = app.RegisterRunArtifactDirectory(microsoft
            ? Directory.CreateTempSubdirectory("od-menu-edit-").FullName
            : Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(app.LibreWinFormsSampleSolutionPath)!, "obj", "od-menu-edit-" + Guid.NewGuid().ToString("N"))).FullName);
        var sample = Path.GetDirectoryName(app.WinFormsSampleSolutionPath)!;
        foreach (var file in Directory.GetFiles(sample))
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
        await File.WriteAllTextAsync(Path.Combine(directory, "Form1.Designer.cs"), designerCode ?? """
            namespace WinFormsSample {
            partial class Form1 {
                private System.ComponentModel.IContainer components;
                private System.Windows.Forms.ContextMenuStrip contextMenu;
                private System.Windows.Forms.ToolStripMenuItem contextItem, fileItem, menuItem;
                private System.Windows.Forms.MenuStrip menuStrip;
                private System.Windows.Forms.StatusStrip statusStrip;
                private void InitializeComponent() {
                    this.components = new System.ComponentModel.Container();
                    this.contextMenu = new System.Windows.Forms.ContextMenuStrip(this.components);
                    this.contextItem = new System.Windows.Forms.ToolStripMenuItem();
                    this.contextItem.Text = "Original";
                    this.contextMenu.Items.Add(this.contextItem);
                    this.menuStrip = new System.Windows.Forms.MenuStrip();
                    this.fileItem = new System.Windows.Forms.ToolStripMenuItem();
                    this.fileItem.Text = "File";
                    this.menuItem = new System.Windows.Forms.ToolStripMenuItem();
                    this.menuItem.Text = "Original";
                    this.fileItem.DropDownItems.Add(this.menuItem);
                    this.menuStrip.Items.Add(this.fileItem);
                    this.statusStrip = new System.Windows.Forms.StatusStrip();
                    this.Controls.Add(this.menuStrip);
                    this.Controls.Add(this.statusStrip);
                    this.ClientSize = new System.Drawing.Size(600, 400);
                }
            }}
            """);
        if (formCode != null)
            await File.WriteAllTextAsync(Path.Combine(directory, "Form1.cs"), formCode);
        // Off Windows the form is designed by LibreWinForms: swap the Microsoft project for the
        // LibreWinForms sample's, pointed at the local copies of the same Form1 sources.
        var projectName = "WinFormsSample";
        if (!microsoft) {
            projectName = "LibreWinFormsSample";
            foreach (var microsoftFile in new[] { "WinFormsSample.csproj", "WinFormsSample.sln", "WinFormsSample.slnx" })
                File.Delete(Path.Combine(directory, microsoftFile));
            var libre = Path.GetDirectoryName(app.LibreWinFormsSampleSolutionPath)!;
            var project = await File.ReadAllTextAsync(Path.Combine(libre, "LibreWinFormsSample.csproj"));
            // The copied sources are local now; the SDK's default globbing picks them up.
            project = System.Text.RegularExpressions.Regex.Replace(project, @"\s*<Compile Include=""\.\.\\WinFormsSample\\[^""]+"" Link=""[^""]+"" />", "");
            await File.WriteAllTextAsync(Path.Combine(directory, "LibreWinFormsSample.csproj"), project);
            File.Copy(app.LibreWinFormsSampleSolutionPath, Path.Combine(directory, "LibreWinFormsSample.slnx"));
        }
        using var restore = Process.Start(new ProcessStartInfo("dotnet") {
            ArgumentList = { "restore", Path.Combine(directory, projectName + ".csproj"), "--verbosity", "quiet" },
            UseShellExecute = false, CreateNoWindow = true
        })!;
        await restore.WaitForExitAsync();
        Assert.Equal(0, restore.ExitCode);
        Assert.True((await app.ReopenSolutionAsync(Path.Combine(directory, microsoft ? "WinFormsSample.sln" : "LibreWinFormsSample.slnx"))).GetProperty("success").GetBoolean());
        await app.InvokeAsync("od.open-file", Path.Combine(directory, "Form1.cs"));
        JsonElement status = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
            status = await app.InvokeAsync("od.forms-designer.status");
            return status.GetProperty("designerLoaded").GetBoolean();
        }, TimeSpan.FromSeconds(120)), status.ToString());
        RuntimeCell.AssertWinFormsBackend(status, cell);
        return directory;
    }
}
