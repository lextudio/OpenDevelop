using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>Property values between the designer source and the child host: what Visual Studio writes must load, and what the
/// Properties pad sets must be written as source that compiles, keeps its meaning and loads again.</summary>
public sealed class DesignerSourceValueTests
{
	const string Controls = "button1:Button upDown1:NumericUpDown folder1:FolderBrowserDialog bar1:TrackBar";

	static DesignerDocumentSnapshot Snapshot(bool vb, params string[] statements)
	{
		var (me, end, create) = vb ? ("Me", "", "New") : ("this", ";", "new");
		var controls = Controls.Split(' ').Select(item => item.Split(':')).ToArray();
		var body = string.Join("\n", controls.Select(c => $"{me}.{c[0]} = {create} System.Windows.Forms.{c[1]}(){end}")
			.Concat(statements.Select(statement => $"{me}.{statement}{end}"))
			.Concat(controls.Where(c => c[0] != "folder1").Select(c => $"{me}.Controls.Add({me}.{c[0]}){end}")));
		var text = vb
			? "Partial Class Form1\nInherits System.Windows.Forms.Form\nPrivate Sub InitializeComponent()\n" + body + "\nEnd Sub\n"
				+ string.Join("\n", controls.Select(c => $"Friend WithEvents {c[0]} As System.Windows.Forms.{c[1]}")) + "\nEnd Class\n"
			: "namespace Sample;\npartial class Form1\n{\nprivate void InitializeComponent()\n{\n" + body + "\n}\n"
				+ string.Join("\n", controls.Select(c => $"private System.Windows.Forms.{c[1]} {c[0]};")) + "\n}\n";
		var extension = vb ? ".vb" : ".cs";
		return new() {
			Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension,
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1" + extension, Kind = "Source",
					Text = vb ? "Public Class Form1\nEnd Class\n" : "namespace Sample; partial class Form1 : System.Windows.Forms.Form { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer" + extension, Kind = "Designer", Text = text }
			}
		};
	}

	static async Task<FormsDesignerHostClient> StartAsync(CancellationToken cancellation)
		=> await FormsDesignerHostClient.StartAsync("", "", cancellation, FormsDesignerHostClientTests.HostDll());

	static string Value(DesignerSessionState state, string element, string property)
		=> state.Components.Single(component => component.Name == element).Properties.Single(item => item.Name == property).Value;

	/// <summary>The statements Visual Studio generates, and what the pad must then show.</summary>
	static readonly (string Statement, string Element, string Property, string Shown)[] VisualStudioCSharp = {
		("button1.BackColor = System.Drawing.SystemColors.Highlight", "button1", "BackColor", "Highlight"),
		("button1.ForeColor = System.Drawing.Color.Red", "button1", "ForeColor", "Red"),
		("button1.Cursor = System.Windows.Forms.Cursors.Hand", "button1", "Cursor", "Hand"),
		("button1.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Right)))", "button1", "Anchor", "Bottom, Right"),
		("button1.Font = new System.Drawing.Font(\"Arial\", 12F, ((System.Drawing.FontStyle)((System.Drawing.FontStyle.Bold | System.Drawing.FontStyle.Italic))), System.Drawing.GraphicsUnit.Pixel, ((byte)(0)))", "button1", "Font", "Arial, 12px, Bold, Italic"),
		("upDown1.Increment = new decimal(new int[] { 5, 0, 0, 65536 })", "upDown1", "Increment", "0.5"),
		("upDown1.Minimum = new decimal(new int[] { 100, 0, 0, -2147483648 })", "upDown1", "Minimum", "-100"),
		("folder1.RootFolder = System.Environment.SpecialFolder.MyDocuments", "folder1", "RootFolder", "MyDocuments"),
		("button1.Text = \"one \" +\n    \"two\"", "button1", "Text", "one two"),
	};
	static readonly (string Statement, string Element, string Property, string Shown)[] VisualStudioVisualBasic = {
		("button1.Text = \"one \" & _\n    \"two\"", "button1", "Text", "one two"),
		("button1.BackColor = System.Drawing.SystemColors.Highlight", "button1", "BackColor", "Highlight"),
		("button1.ForeColor = System.Drawing.Color.Red", "button1", "ForeColor", "Red"),
		("button1.Cursor = System.Windows.Forms.Cursors.Hand", "button1", "Cursor", "Hand"),
		("button1.Anchor = CType((System.Windows.Forms.AnchorStyles.Bottom Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)", "button1", "Anchor", "Bottom, Right"),
		("button1.Font = New System.Drawing.Font(\"Arial\", 12.0!, CType((System.Drawing.FontStyle.Bold Or System.Drawing.FontStyle.Italic), System.Drawing.FontStyle), System.Drawing.GraphicsUnit.Pixel, CType(0, Byte))", "button1", "Font", "Arial, 12px, Bold, Italic"),
		("upDown1.Increment = New Decimal(New Integer() {5, 0, 0, 65536})", "upDown1", "Increment", "0.5"),
		("upDown1.Minimum = New Decimal(New Integer() {100, 0, 0, -2147483648})", "upDown1", "Minimum", "-100"),
		("folder1.RootFolder = System.Environment.SpecialFolder.MyDocuments", "folder1", "RootFolder", "MyDocuments"),
	};

	[Theory, InlineData(false), InlineData(true)]
	public async Task AComponentMadeInACast_IsLoaded_AndAValueNobodyKnows_StaysInTheSource(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var unknown = vb ? "button1.Text = \"a\" & Texts.Of(1)" : "button1.Text = \"a\" + Texts.Of(1)";
		var state = await client.OpenAsync(Snapshot(vb, unknown,
			vb ? "column1 = CType(New System.Windows.Forms.ColumnHeader(), System.Windows.Forms.ColumnHeader)" : "column1 = ((System.Windows.Forms.ColumnHeader)(new System.Windows.Forms.ColumnHeader()))",
			// The line breaks as Visual Studio writes them, and as users do.
			"column1.Text = " + (vb ? "\"a\" & Global.Microsoft.VisualBasic.ChrW(13) & Global.Microsoft.VisualBasic.ChrW(10) & \"b\" & vbTab & \"c\" & Microsoft.VisualBasic.ControlChars.Lf & vbCrLf" : "\"a\\r\\nb\\tc\\n\\r\\n\"")), timeout.Token);
		Assert.Equal("a\r\nb\tc\n\r\n", Value(state, "column1", "Text"));
		await client.SetPropertyAsync(1, "button1", "Enabled", "False", timeout.Token);
		await client.SetBoundsAsync(1, "button1", 10, 10, 90, 30, timeout.Token);
		Assert.Contains(unknown, (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text);
	}

	/// <summary>Properties of an object that a control has, such as its FlatAppearance.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task PropertiesOfPartsOfAControl_AreLoaded_AndARefusedOneDoesNotStopTheForm(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var state = await client.OpenAsync(Snapshot(vb,
			"button1.FlatStyle = System.Windows.Forms.FlatStyle.Flat",
			vb ? "button1.AutoSize = True" : "button1.AutoSize = true",
			"button1.FlatAppearance.BorderSize = 30",
			"button1.FlatAppearance.BorderColor = System.Drawing.Color.Transparent",
			"NoSuchThing.Part.Value = 1",
			vb ? "grid1 = New System.Windows.Forms.DataGridView()" : "grid1 = new System.Windows.Forms.DataGridView()",
			"grid1.DefaultCellStyle.BackColor = System.Drawing.Color.Red",
			"button1.Text = \"Go\""), timeout.Token);

		Assert.True(state.Accepted, state.Error);
		Assert.Contains("Red", Value(state, "grid1", "DefaultCellStyle"));
		Assert.Equal("Go", Value(state, "button1", "Text"));
		// The border has its width on both sides.
		var height = state.Components.Single(component => component.Name == "button1").Height;
		Assert.True(height > 60, $"{height}");
	}

	/// <summary>Other casts of Visual Basic, names from the root of all namespaces, and the line break of the system.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task CastsAndLineBreaks_AreLoaded(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var state = await client.OpenAsync(vb ? Snapshot(true,
			"button1.Anchor = DirectCast((System.Windows.Forms.AnchorStyles.Bottom Or System.Windows.Forms.AnchorStyles.Right), System.Windows.Forms.AnchorStyles)",
			"button1.Text = \"a\" & Environment.NewLine & \"b\" & Global.System.Environment.NewLine",
			"column1 = TryCast(New Global.System.Windows.Forms.ColumnHeader(), System.Windows.Forms.ColumnHeader)",
			"column1.Text = TryCast(\"c\", String)")
			: Snapshot(false,
			"button1.Anchor = System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Right",
			"button1.Text = \"a\" + Environment.NewLine + \"b\" + global::System.Environment.NewLine",
			"column1 = new System.Windows.Forms.ColumnHeader()",
			"column1.Text = \"c\""), timeout.Token);

		Assert.True(state.Accepted, state.Error);
		Assert.Equal(("Bottom, Right", "a" + Environment.NewLine + "b" + Environment.NewLine, "c"),
			(Value(state, "button1", "Anchor"), Value(state, "button1", "Text"), Value(state, "column1", "Text")));
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task TheStatementsOfVisualStudio_AreLoaded(bool vb)
	{
		var statements = vb ? VisualStudioVisualBasic : VisualStudioCSharp;
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var opened = await client.OpenAsync(Snapshot(vb, statements.Select(item => item.Statement).ToArray()), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.Equal(statements.Select(item => (item.Property, item.Shown)), statements.Select(item => (item.Property, Value(opened, item.Element, item.Property))));
	}

	/// <summary>A form often names a font that this machine lacks. The pad shows that name, not the substitute's, and changing
	/// another part of the font keeps it in the source.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task AFontThatIsNotInstalled_KeepsItsName(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var opened = await client.OpenAsync(Snapshot(vb, vb ? "button1.Font = New System.Drawing.Font(\"No Such Family\", 12.0!)"
			: "button1.Font = new System.Drawing.Font(\"No Such Family\", 12F)"), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var shown = Value(opened, "button1", "Font");

		// As the pad does: the shown value with one part changed.
		var edited = await client.SetPropertyAsync(1, "button1", "Font", shown.Replace("Regular", "Bold"), timeout.Token);
		var text = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
		Assert.Contains("System.Drawing.Font(\"No Such Family\", 12", text);
		Assert.Equal("No Such Family, 12, Regular", shown);
		Assert.Equal("No Such Family, 12, Bold", Value(edited, "button1", "Font"));
	}

	/// <summary>Both names get the same substitute, so the two fonts are equal to the control.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task AnotherFontThatIsNotInstalled_ReplacesTheFirst(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var opened = await client.OpenAsync(Snapshot(vb, vb ? "button1.Font = New System.Drawing.Font(\"No Such Family\", 12.0!)"
			: "button1.Font = new System.Drawing.Font(\"No Such Family\", 12F)"), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		var shown = Value(await client.SetPropertyAsync(1, "button1", "Font", "Another Missing Family, 12, Regular", timeout.Token), "button1", "Font");
		// As the pad does: the next edit starts from the shown value.
		var edited = await client.SetPropertyAsync(1, "button1", "Font", shown.Replace("12", "14"), timeout.Token);
		var text = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
		Assert.Contains("System.Drawing.Font(\"Another Missing Family\", 14", text);
		Assert.Equal("Another Missing Family, 12, Regular", shown);
		Assert.Equal("Another Missing Family, 14, Regular", Value(edited, "button1", "Font"));
	}

	/// <summary>The culture of the code is another object than the one that the converter knows.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task AnEmptyCulture_IsShownAsDefault_AlsoAfterLoading(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb);
		using (var client = await StartAsync(timeout.Token)) {
			Assert.True((await client.OpenAsync(Snapshot(vb), timeout.Token)).Accepted);
			Assert.True((await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.MaskedTextBox" }, "masked1", 5, 5, cancellationToken: timeout.Token)).Accepted);
			Assert.Equal("(Default)", Value(await client.SetPropertyAsync(1, "masked1", "Culture", "", timeout.Token), "masked1", "Culture"));
			snapshot.Files.Single(file => file.Kind == "Designer").Text = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
		}
		using var second = await StartAsync(timeout.Token);
		Assert.Equal("(Default)", Value(await second.OpenAsync(snapshot, timeout.Token), "masked1", "Culture"));
	}

	/// <summary>The live browser has no address in the designer.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task TheAddressOfABrowser_IsShownAsTheCodeSays(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		string text;
		using (var client = await StartAsync(timeout.Token)) {
			Assert.True((await client.OpenAsync(Snapshot(vb), timeout.Token)).Accepted);
			foreach (var name in new[] { "browser1", "browser2" })
				Assert.True((await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.WebBrowser" }, name, 5, 5, cancellationToken: timeout.Token)).Accepted);
			Assert.Equal("https://example.com/a", Value(await client.SetPropertyAsync(1, "browser1", "Url", "https://example.com/a", timeout.Token), "browser1", "Url"));
			await client.SetPropertyAsync(1, "browser2", "Url", "https://example.com/b", timeout.Token);
			Assert.Equal("", Value(await client.ResetPropertyAsync(1, "browser2", "Url", timeout.Token), "browser2", "Url"));
			text = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
		}
		Assert.Contains((vb ? "New" : "new") + " System.Uri(\"https://example.com/a\", System.UriKind.Absolute)", text);
		Assert.DoesNotContain("example.com/b", text);

		var snapshot = Snapshot(vb);
		snapshot.Files.Single(file => file.Kind == "Designer").Text = text;
		using var second = await StartAsync(timeout.Token);
		var loaded = await second.OpenAsync(snapshot, timeout.Token);
		Assert.Equal(("https://example.com/a", ""), (Value(loaded, "browser1", "Url"), Value(loaded, "browser2", "Url")));
	}

	static readonly (string Element, string Property, string Value, string CSharp, string VisualBasic)[] Edits = {
		("upDown1", "DecimalPlaces", "1", "1", "1"),
		("upDown1", "Increment", "0.5", "0.5M", "0.5D"),
		("upDown1", "Minimum", "-2.5", "-2.5M", "-2.5D"),
		("button1", "BackColor", "Highlight", "System.Drawing.SystemColors.Highlight", "System.Drawing.SystemColors.Highlight"),
		("button1", "ForeColor", "Red", "System.Drawing.Color.Red", "System.Drawing.Color.Red"),
		("upDown1", "ForeColor", "1, 2, 3", "System.Drawing.Color.FromArgb(255, 1, 2, 3)", "System.Drawing.Color.FromArgb(255, 1, 2, 3)"),
		("button1", "Cursor", "Hand", "System.Windows.Forms.Cursors.Hand", "System.Windows.Forms.Cursors.Hand"),
		("button1", "Font", "Arial, 12px, Bold, Italic", "new System.Drawing.Font(\"Arial\", 12F, System.Drawing.FontStyle.Bold | System.Drawing.FontStyle.Italic, System.Drawing.GraphicsUnit.Pixel)",
			"New System.Drawing.Font(\"Arial\", 12!, System.Drawing.FontStyle.Bold Or System.Drawing.FontStyle.Italic, System.Drawing.GraphicsUnit.Pixel)"),
		("upDown1", "Font", "Arial, 9.5", "new System.Drawing.Font(\"Arial\", 9.5F, System.Drawing.FontStyle.Regular)", "New System.Drawing.Font(\"Arial\", 9.5!, System.Drawing.FontStyle.Regular)"),
		("folder1", "RootFolder", "Desktop", "System.Environment.SpecialFolder.Desktop", "System.Environment.SpecialFolder.Desktop"),
		("button1", "Dock", "Top", "System.Windows.Forms.DockStyle.Top", "System.Windows.Forms.DockStyle.Top"),
		// A value without a name.
		("bar1", "Anchor", "17", "(System.Windows.Forms.AnchorStyles)17", "CType(17, System.Windows.Forms.AnchorStyles)"),
		("upDown1", "Anchor", "Top, Bottom, Right", "System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Right",
			"System.Windows.Forms.AnchorStyles.Top Or System.Windows.Forms.AnchorStyles.Bottom Or System.Windows.Forms.AnchorStyles.Right"),
	};

	[Theory, InlineData(false), InlineData(true)]
	public async Task AnEditedValue_IsWrittenAsSourceThatKeepsItAndLoadsAgain(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var expected = new List<string>();
		var failures = new List<string>();
		var shown = new Dictionary<string, string>();
		string text;
		using (var client = await StartAsync(timeout.Token)) {
			Assert.True((await client.OpenAsync(Snapshot(vb), timeout.Token)).Accepted);
			foreach (var (element, property, value, csharp, visualBasic) in Edits) {
				try {
					var state = await client.SetPropertyAsync(1, element, property, value, timeout.Token);
					shown[element + "." + property] = Value(state, element, property);
				} catch (Exception e) when (e is not OperationCanceledException) { failures.Add($"{element}.{property}: {e.Message}"); }
				expected.Add($"{element}.{property} = {(vb ? visualBasic : csharp)}{(vb ? "" : ";")}");
			}
			text = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
		}
		var lines = text.ReplaceLineEndings("\n").Split('\n');
		failures.AddRange(expected.Where(line => !lines.Any(actual => actual.Trim().EndsWith(line, StringComparison.Ordinal))).Select(line => "not written: " + line));
		Assert.True(failures.Count == 0, string.Join("\n", failures) + "\n" + text);

		var snapshot = Snapshot(vb);
		snapshot.Files.Single(file => file.Kind == "Designer").Text = text;
		using var reopened = await StartAsync(timeout.Token);
		var loaded = await reopened.OpenAsync(snapshot, timeout.Token);
		Assert.True(loaded.Accepted, loaded.Error);
		foreach (var (element, property, _, _, _) in Edits)
			Assert.Equal((property, shown[element + "." + property]), (property, Value(loaded, element, property)));
	}

	/// <summary>Values that only fit when others are there before, or that the root cannot take on a design surface.</summary>
	[Fact]
	public async Task AForm_Opens_WithValuesThatNeedAnOrder()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		const string designer = """
			namespace Sample;
			partial class Form1
			{
				private void InitializeComponent()
				{
					System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(Form1));
					this.table = new System.Windows.Forms.TableLayoutPanel();
					this.one = new System.Windows.Forms.Button();
					this.two = new System.Windows.Forms.Button();
					this.split = new System.Windows.Forms.SplitContainer();
					this.table.SuspendLayout();
					this.table.ColumnCount = 1;
					this.table.Controls.Add(this.one, 0, 0);
					this.table.Controls.Add(this.two, 0, 1);
					this.table.GrowStyle = System.Windows.Forms.TableLayoutPanelGrowStyle.FixedSize;
					this.table.Name = "table";
					this.table.RowCount = 2;
					this.table.Size = new System.Drawing.Size(200, 60);
					this.one.Size = new System.Drawing.Size(80, 20);
					this.two.Size = new System.Drawing.Size(80, 20);
					resources.ApplyResources(this.split, "split");
					this.split.Panel1MinSize = 160;
					this.split.Panel2MinSize = 160;
					this.AutoScaleDimensions = new System.Drawing.Size(6, 13);
					this.Controls.Add(this.split);
					this.Controls.Add(this.table);
					this.TopLevel = true;
					this.table.ResumeLayout(false);
				}
				private System.Windows.Forms.TableLayoutPanel table;
				private System.Windows.Forms.Button one;
				private System.Windows.Forms.Button two;
				private System.Windows.Forms.SplitContainer split;
			}
			""";
		const string resources = """
			<root>
			<data name="split.Orientation" type="System.Windows.Forms.Orientation, System.Windows.Forms"><value>Horizontal</value></data>
			<data name="split.Size" type="System.Drawing.Size, System.Drawing"><value>538, 480</value></data>
			<data name="split.SplitterDistance" type="System.Int32, mscorlib"><value>299</value></data>
			</root>
			""";
		var snapshot = Snapshot(vb: false);
		snapshot.Files.Single(file => file.Kind == "Designer").Text = designer;
		snapshot.Files.Add(new DesignerSourceFileSnapshot { FileName = "/project/Form1.resx", Kind = "Resource", Base64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(resources)) });
		var state = await client.OpenAsync(snapshot, timeout.Token);

		Assert.True(state.Accepted, state.Error);
		Assert.Equal(("538, 480", "299"), (Value(state, "split", "Size"), Value(state, "split", "SplitterDistance")));
		// The table has laid out its rows in the end.
		var (one, two) = (state.Components.Single(component => component.Name == "one"), state.Components.Single(component => component.Name == "two"));
		Assert.True(two.SurfaceY >= one.SurfaceY + 20, $"{one.SurfaceY}, {two.SurfaceY}");
	}
}
