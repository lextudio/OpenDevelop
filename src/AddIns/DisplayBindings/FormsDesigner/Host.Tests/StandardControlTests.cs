using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>A form opens with each of the standard controls on it, and with the values their designer code usually sets.</summary>
public sealed class StandardControlTests
{
	public static TheoryData<string, string> Controls => new() {
		{ "Button", "" }, { "CheckBox", "Checked = true" }, { "CheckedListBox", "FormattingEnabled = true" }, { "ComboBox", "FormattingEnabled = true" },
		{ "DataGridView", "ColumnHeadersHeight = 30" }, { "DateTimePicker", "" }, { "DateTimePicker", "Format = System.Windows.Forms.DateTimePickerFormat.Short" },
		{ "DomainUpDown", "Text = \"one\"" }, { "FlowLayoutPanel", "" }, { "GroupBox", "Text = \"group\"" }, { "HScrollBar", "Value = 5" }, { "Label", "Text = \"label\"" },
		{ "LinkLabel", "Text = \"link\"" }, { "ListBox", "FormattingEnabled = true" }, { "ListView", "View = System.Windows.Forms.View.Details" }, { "MaskedTextBox", "Mask = \"000\"" },
		{ "MonthCalendar", "" }, { "NumericUpDown", "Value = new decimal(new int[] { 5, 0, 0, 0 })" }, { "Panel", "" }, { "PictureBox", "TabStop = false" },
		{ "ProgressBar", "Value = 40" }, { "PropertyGrid", "" }, { "RadioButton", "Checked = true" }, { "RichTextBox", "Text = \"rich\"" }, { "SplitContainer", "SplitterDistance = 50" },
		{ "Splitter", "TabStop = false" }, { "StatusStrip", "" }, { "TabControl", "SelectedIndex = 0" }, { "TableLayoutPanel", "ColumnCount = 2" }, { "TextBox", "Multiline = true" },
		{ "ToolStrip", "" }, { "MenuStrip", "" }, { "TreeView", "" }, { "VScrollBar", "Value = 5" }, { "WebBrowser", "" },
		{ "TrackBar", "" }, { "TrackBar", "Value = 5" }, { "TrackBar", "Orientation = System.Windows.Forms.Orientation.Vertical" }, { "TrackBar", "TickStyle = System.Windows.Forms.TickStyle.None" },
	};

	[Theory, MemberData(nameof(Controls))]
	public async Task AForm_OpensWithTheControl(string type, string setting)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var designer = "namespace Sample;\npartial class Form1\n{\nprivate void InitializeComponent()\n{\nthis.item1 = new System.Windows.Forms." + type + "();\n"
			+ "this.item1.Location = new System.Drawing.Point(10, 20);\nthis.item1.Name = \"item1\";\nthis.item1.Size = new System.Drawing.Size(150, 100);\n"
			+ (setting.Length == 0 ? "" : "this.item1." + setting + ";\n")
			+ "this.ClientSize = new System.Drawing.Size(300, 250);\nthis.Controls.Add(this.item1);\nthis.Name = \"Form1\";\n}\nprivate System.Windows.Forms." + type + " item1;\n}\n";
		var state = await client.OpenAsync(new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = "namespace Sample; partial class Form1 : System.Windows.Forms.Form { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = designer }
			}
		}, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		// On a slow machine the first picture can come late; until then the form is shown as an outline, with a warning.
		while (state.Diagnostics.Any(diagnostic => diagnostic.Message.StartsWith("GPU frame readback is unavailable", StringComparison.Ordinal))) {
			await Task.Delay(500, timeout.Token);
			state = await client.SetSelectionAsync(1, ["item1"], timeout.Token);
		}
		Assert.Empty(state.Diagnostics);
		// Of the controls on a form only the strips are also listed below it.
		Assert.Equal(type is "BindingNavigator" || type.EndsWith("Strip", StringComparison.Ordinal), state.Components.Single(component => component.Name == "item1").IsTrayComponent);
		Assert.NotNull(state.Render);
	}

	/// <summary>The control keeps its values itself: there is no native one behind it outside of Windows.</summary>
	[Fact]
	public async Task ATrackBar_KeepsItsValues()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var designer = "namespace Sample;\npartial class Form1\n{\nprivate void InitializeComponent()\n{\nthis.track = new System.Windows.Forms.TrackBar();\n"
			+ "this.track.Maximum = 50;\nthis.track.Minimum = 10;\nthis.track.TickFrequency = 5;\nthis.track.Value = 30;\nthis.track.Size = new System.Drawing.Size(150, 45);\n"
			+ "this.Controls.Add(this.track);\n}\nprivate System.Windows.Forms.TrackBar track;\n}\n";
		var state = await client.OpenAsync(new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = "namespace Sample; partial class Form1 : System.Windows.Forms.Form { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = designer }
			}
		}, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		static string Value(DesignerSessionState state, string name) => state.Components.Single(item => item.Name == "track").Properties.Single(item => item.Name == name).Value;
		Assert.Equal(("10", "50", "30", "5"), (Value(state, "Minimum"), Value(state, "Maximum"), Value(state, "Value"), Value(state, "TickFrequency")));

		Assert.Equal("40", Value(await client.SetPropertyAsync(1, "track", "Value", "40", timeout.Token), "Value"));
		Assert.Equal("Vertical", Value(await client.SetPropertyAsync(1, "track", "Orientation", "Vertical", timeout.Token), "Orientation"));
		state = await client.SetPropertyAsync(1, "track", "Maximum", "35", timeout.Token);
		Assert.Equal(("35", "35"), (Value(state, "Maximum"), Value(state, "Value")));
		Assert.Contains("track.Maximum = 35;", (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text);
	}
}
