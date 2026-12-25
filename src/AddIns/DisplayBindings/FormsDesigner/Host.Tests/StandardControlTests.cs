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
#if MICROSOFT_FORMS_DESIGNER_HOST
		{ "TrackBar", "" }, { "TrackBar", "Value = 5" },
#else
		new TheoryDataRow<string, string>("TrackBar", "Value = 5") { Skip = "LibreWinForms: TrackBar sends messages to the native control, so a form with one cannot be created." },
#endif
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
		Assert.Empty(state.Diagnostics);
		Assert.Contains(state.Components, component => component.Name == "item1");
		Assert.NotNull(state.Render);
	}
}
