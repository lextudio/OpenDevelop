using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>A form with the AutoScaleDimensions of an older .NET is scaled on the surface, and its new numbers are written with the first edit.</summary>
public sealed class AutoScaleTests
{
	const string Old = "this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 13F);";
	const string FontMode = "this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;";

	static string Code(params string[] formLines) => """
		partial class Form1
		{
			private void InitializeComponent()
			{
				this.panel1 = new System.Windows.Forms.Panel();
				this.inner = new System.Windows.Forms.Button();
				this.button1 = new System.Windows.Forms.Button();
				this.table = new System.Windows.Forms.TableLayoutPanel();
				this.panel1.SuspendLayout();
				this.SuspendLayout();
				//
				// panel1
				//
				this.panel1.Controls.Add(this.inner);
				this.panel1.Location = new System.Drawing.Point(20, 20);
				this.panel1.Name = "panel1";
				this.panel1.Size = new System.Drawing.Size(200, 100);
				//
				// inner
				//
				this.inner.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Right)));
				this.inner.Location = new System.Drawing.Point(30, 40);
				this.inner.Name = "inner";
				this.inner.Size = new System.Drawing.Size(75, 23);
				//
				// button1
				//
				this.button1.Location = new System.Drawing.Point(100, 200);
				this.button1.MinimumSize = new System.Drawing.Size(60, 20);
				this.button1.Name = "button1";
				this.button1.Size = new System.Drawing.Size(75, 23);
				//
				// table
				//
				this.table.ColumnCount = 2;
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 60F));
				this.table.Location = new System.Drawing.Point(300, 20);
				this.table.Name = "table";
				this.table.Size = new System.Drawing.Size(200, 100);
				//
				// Form1
				//
		@
				this.ClientSize = new System.Drawing.Size(800, 450);
				this.Controls.Add(this.table);
				this.Controls.Add(this.button1);
				this.Controls.Add(this.panel1);
				this.Name = "Form1";
				this.panel1.ResumeLayout(false);
				this.ResumeLayout(false);
			}
			private System.Windows.Forms.Panel panel1;
			private System.Windows.Forms.Button inner;
			private System.Windows.Forms.Button button1;
			private System.Windows.Forms.TableLayoutPanel table;
		}
		""".Replace("@", String.Join("\n", formLines.Select(line => "\t\t" + line)));

	static DesignerDocumentSnapshot Snapshot(string code, long version = 1, string framework = "net10.0-windows", string defaultFont = "") => new() {
		Version = version, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs", Language = "CSharp",
		TargetFramework = framework, ApplicationDefaultFont = defaultFont,
		Files = {
			new() { FileName = "/project/Form1.cs", Kind = "Source", Text = "public partial class Form1 : System.Windows.Forms.Form { }\n" },
			new() { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = code }
		}
	};

	static async Task WithHost(Func<FormsDesignerHostClient, CancellationToken, Task> test)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		await test(client, timeout.Token);
	}

	static async Task<string> Flushed(FormsDesignerHostClient client, long version, CancellationToken token)
		=> (await client.FlushAsync(version, token)).Files.Single(file => file.Kind == "Designer").Text;

	static string BoundsOf(DesignerSessionState state, string name)
	{
		var component = state.Components.Single(item => item.Name == name);
		return $"{component.X}, {component.Y}, {component.Width}, {component.Height}";
	}

	static async Task<string> ChangedAsync(string code, string framework = "net10.0-windows", string defaultFont = "")
	{
		var result = "";
		await WithHost(async (client, token) => {
			var state = await client.OpenAsync(Snapshot(code, framework: framework, defaultFont: defaultFont), token);
			Assert.True(state.Accepted, state.Error);
			state = await client.SetPropertyAsync(1, "button1", "Text", "Hi", token);
			Assert.True(state.Accepted, state.Error);
			result = await Flushed(client, 1, token);
			Assert.Contains("this.button1.Text = \"Hi\";", result);
		});
		return result;
	}

	[Fact]
	public Task AnOldFormIsScaledAndWrittenWithTheFirstEdit() => WithHost(async (client, token) => {
		var code = Code(Old, FontMode);
		var state = await client.OpenAsync(Snapshot(code), token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal((933, 519), (state.Components.Single(item => item.Name == "Form1").Width, state.Components.Single(item => item.Name == "Form1").Height));
		Assert.Equal("23, 23, 233, 115", BoundsOf(state, "panel1"));
		Assert.Equal("35, 46, 88, 27", BoundsOf(state, "inner"));
		Assert.Equal("117, 231, 88, 27", BoundsOf(state, "button1"));
		Assert.Empty(state.Diagnostics);
		// Nobody has changed anything yet.
		Assert.Equal(code, await Flushed(client, 1, token));

		state = await client.SetPropertyAsync(1, "button1", "Text", "Hi", token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal(("FormsDesigner.Scaled", "(6, 13) → (7, 15)"), state.Diagnostics.Select(item => (item.ResourceKey, item.Message)).Single());
		var changed = await Flushed(client, 1, token);
		foreach (var line in new[] {
			"this.AutoScaleDimensions = new System.Drawing.SizeF(7F, 15F);", "this.ClientSize = new System.Drawing.Size(933, 519);",
			"this.panel1.Location = new System.Drawing.Point(23, 23);", "this.panel1.Margin = new System.Windows.Forms.Padding(4, 3, 4, 3);",
			"this.panel1.Size = new System.Drawing.Size(233, 115);", "this.inner.Location = new System.Drawing.Point(35, 46);",
			"this.button1.MinimumSize = new System.Drawing.Size(70, 23);", "this.button1.Size = new System.Drawing.Size(88, 27);",
			"new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F)", "new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 70F)"
		})
			Assert.Contains(line, changed);
		Assert.True(changed.IndexOf("panel1.Location") < changed.IndexOf("panel1.Margin") && changed.IndexOf("panel1.Margin") < changed.IndexOf("panel1.Name"));

		// Opened again, there is nothing left to do.
		Assert.Empty((await client.SetPropertyAsync(1, "button1", "Text", "Hi", token)).Diagnostics);
		state = await client.UpdateAsync(Snapshot(changed + "\n", 2), token);
		Assert.Equal("117, 231, 88, 27", BoundsOf(state, "button1"));
		state = await client.SetPropertyAsync(2, "button1", "Text", "Ho", token);
		Assert.Equal((changed + "\n").Replace("\"Hi\"", "\"Ho\""), await Flushed(client, 2, token));

		// Undo gives the host the old file: scaled again, and again not written by itself.
		state = await client.UpdateAsync(Snapshot(code, 3), token);
		Assert.Equal("117, 231, 88, 27", BoundsOf(state, "button1"));
		Assert.Equal(code, await Flushed(client, 3, token));
	});

	[Fact]
	public Task AnUpdateThatKeepsTheSurfaceKeepsTheNewNumbers() => WithHost(async (client, token) => {
		var code = Code(Old, FontMode);
		await client.OpenAsync(Snapshot(code), token);
		var next = Snapshot(code, 2);
		next.Files[0].Text += "// typed\n";
		var state = await client.UpdateAsync(next, token);
		Assert.Equal("117, 231, 88, 27", BoundsOf(state, "button1"));
		Assert.Equal(code, await Flushed(client, 2, token));
		await client.SetPropertyAsync(2, "button1", "Text", "Hi", token);
		var changed = await Flushed(client, 2, token);
		Assert.Contains("SizeF(7F, 15F)", changed);
		Assert.Contains("this.ClientSize = new System.Drawing.Size(933, 519);", changed);
	});

	[Theory]
	[InlineData("net10.0-windows", "", Old, "this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.None;")]
	[InlineData("net10.0-windows", "", Old, "this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Inherit;")]
	[InlineData("net10.0-windows", "", Old, FontMode, "this.Font = new System.Drawing.Font(\"Microsoft Sans Serif\", 8.25F);")]
	[InlineData("net10.0-windows", "", "this.AutoScaleDimensions = new System.Drawing.SizeF(7F, 15F);", FontMode)]
	[InlineData("net10.0-windows", "", "this.AutoScaleDimensions = new System.Drawing.SizeF(96F, 96F);", "this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Dpi;")]
	[InlineData("net10.0-windows", "", "this.Text = \"no mode\";")]
	[InlineData("net10.0-windows", "Microsoft Sans Serif, 8.25pt", Old, FontMode)]
	[InlineData("net48", "", Old, FontMode)]
	[InlineData("", "", Old, FontMode)]
	public async Task OtherFormsKeepTheirNumbers(string framework, string defaultFont, params string[] lines)
	{
		var code = Code(lines);
		var changed = await ChangedAsync(code, framework, defaultFont);
		var added = changed.Split('\n').Except(code.Split('\n'));
		Assert.Equal("this.button1.Text = \"Hi\";", Assert.Single(added).Trim());
		Assert.Equal(code.Split('\n').Length + 1, changed.Split('\n').Length);
	}

	/// <summary>As the designer of Visual Studio does it: without the line the program would not scale the form on a screen of high resolution.</summary>
	[Fact]
	public async Task AFormWithoutTheLineGetsItAndKeepsItsSizes()
	{
		var code = Code(FontMode);
		var added = (await ChangedAsync(code)).Split('\n').Except(code.Split('\n')).Select(line => line.Trim());
		Assert.Equal(["this.button1.Text = \"Hi\";", "this.AutoScaleDimensions = new System.Drawing.SizeF(7F, 15F);"], added);
	}

	/// <summary>Visual Studio scales these two. Here all their numbers stay, and never only some of them.</summary>
	[Theory]
	[InlineData("FormsDesigner.CustomControlFixture.BaseForm")]
	[InlineData("Missing.BaseForm")]
	public Task ADerivedFormKeepsAllItsNumbers(string baseName) => WithHost(async (client, token) => {
		var snapshot = InheritedFormTests.Snapshot(false, baseName, "", "", "AutoScaleDimensions = new System.Drawing.SizeF(6F, 13F)",
			"AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font", "ClientSize = new System.Drawing.Size(400, 300)");
		snapshot.TargetFramework = "net10.0-windows";
		await OnlyTheMoveIsWritten(client, snapshot, "okButton", "this.okButton.Location = new System.Drawing.Point(30, 210);", token);
	});

	[Fact]
	public Task ALocalizableFormKeepsAllItsNumbers() => WithHost(async (client, token) => {
		var resources = """
			<root><data name="button1.Location" type="System.Drawing.Point, System.Drawing"><value>10, 20</value></data>
			<data name="button1.Size" type="System.Drawing.Size, System.Drawing"><value>75, 23</value></data>
			<data name="$this.AutoScaleDimensions" type="System.Drawing.SizeF, System.Drawing"><value>6, 13</value></data>
			<data name="$this.ClientSize" type="System.Drawing.Size, System.Drawing"><value>800, 450</value></data></root>
			""";
		var snapshot = Snapshot("""
			partial class Form1
			{
				private void InitializeComponent()
				{
					System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(Form1));
					this.button1 = new System.Windows.Forms.Button();
					resources.ApplyResources(this.button1, "button1");
					this.button1.Name = "button1";
					resources.ApplyResources(this, "$this");
					this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
					this.Controls.Add(this.button1);
				}
				private System.Windows.Forms.Button button1;
			}
			""");
		snapshot.Files.Add(new() { FileName = "/project/Form1.resx", Kind = "Resource", Base64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(resources)) });
		var code = snapshot.Files[1].Text;
		var state = await client.OpenAsync(snapshot, token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal("10, 20, 75, 23", BoundsOf(state, "button1"));
		state = await client.SetPropertyAsync(1, "button1", "Location", "30, 40", token);
		Assert.True(state.Accepted, state.Error);
		var edits = await client.FlushAsync(1, token);
		Assert.Equal(code, edits.Files.Single(file => file.Kind == "Designer").Text);
		var written = System.Xml.Linq.XDocument.Parse(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(edits.Files.Single(file => file.Kind == "Resource").Base64)).TrimStart('\uFEFF'))
			.Root!.Elements("data").Select(data => (string?)data.Attribute("name") + "=" + (string?)data.Element("value"));
		Assert.Equal(["button1.Location=30, 40", "button1.Size=75, 23", "$this.AutoScaleDimensions=6, 13", "$this.ClientSize=800, 450"], written);
	});

	static async Task OnlyTheMoveIsWritten(FormsDesignerHostClient client, DesignerDocumentSnapshot snapshot, string name, string expected, CancellationToken token)
	{
		var code = snapshot.Files.Single(file => file.Kind == "Designer").Text;
		var state = await client.OpenAsync(snapshot, token);
		Assert.True(state.Accepted, state.Error);
		state = await client.SetPropertyAsync(1, name, "Location", "30, 210", token);
		Assert.True(state.Accepted, state.Error);
		var changed = await Flushed(client, 1, token);
		Assert.Equal(expected, Assert.Single(changed.Split('\n').Except(code.Split('\n'))).Trim());
		Assert.Equal(code.Split('\n').Length, changed.Split('\n').Length);
	}

	/// <summary>What is in the user control belongs to its own file.</summary>
	[Fact]
	public Task AUserControlOnTheFormIsScaledOnceFromOutside() => WithHost(async (client, token) => {
		const string type = "FormsDesigner.CustomControlFixture.GreetingPanel";
		var code = Code(Old, FontMode).Replace("this.button1 = new System.Windows.Forms.Button()", $"this.button1 = new {type}()").Replace("System.Windows.Forms.Button button1", type + " button1");
		var snapshot = Snapshot(code);
		snapshot.ProjectAssemblyPath = FormsDesignerHostClientTests.CustomControlFixtureDll();
		var state = await client.OpenAsync(snapshot, token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal("117, 231, 88, 27", BoundsOf(state, "button1"));
		await client.SetPropertyAsync(1, "inner", "Text", "Hi", token);
		var changed = await Flushed(client, 1, token);
		var lines = changed.Split('\n').Where(line => line.Trim().StartsWith("this.button1.")).Select(line => line.Trim());
		Assert.Equal(["this.button1.Location = new System.Drawing.Point(117, 231);", "this.button1.Margin = new System.Windows.Forms.Padding(4, 3, 4, 3);",
			"this.button1.MinimumSize = new System.Drawing.Size(70, 23);", "this.button1.Name = \"button1\";", "this.button1.Size = new System.Drawing.Size(88, 27);"], lines);
	});

	[Fact]
	public async Task DpiModeScalesTo96()
	{
		var changed = await ChangedAsync(Code("this.AutoScaleDimensions = new System.Drawing.SizeF(120F, 120F);", "this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Dpi;"));
		Assert.Contains("SizeF(96F, 96F)", changed);
		Assert.Contains("this.ClientSize = new System.Drawing.Size(640, 360);", changed);
		Assert.Contains("this.button1.Location = new System.Drawing.Point(80, 160);", changed);
	}

	/// <summary>Half a form would be worse than one that is not scaled.</summary>
	[Fact]
	public async Task AFormThatCannotBeScaledAsAWholeStaysAsItIs()
	{
		var code = Code(Old, FontMode).Replace("this.table.Name =", "this.table.ColumnStyles[1].Width = 60F;\n\t\tthis.table.Name =");
		var changed = await ChangedAsync(code);
		Assert.Contains("SizeF(6F, 13F)", changed);
		Assert.Contains("this.button1.Location = new System.Drawing.Point(100, 200);", changed);
	}

	[Fact]
	public Task AVisualBasicFormIsScaled() => WithHost(async (client, token) => {
		var snapshot = new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.vb", DesignerFileName = "/project/Form1.Designer.vb", Language = "VisualBasic", TargetFramework = "net8.0-windows",
			Files = {
				new() { FileName = "/project/Form1.vb", Kind = "Source", Text = "Public Class Form1\nEnd Class\n" },
				new() { FileName = "/project/Form1.Designer.vb", Kind = "Designer", Text = """
					Partial Class Form1
						Inherits System.Windows.Forms.Form
						Private Sub InitializeComponent()
							Me.Button1 = New System.Windows.Forms.Button()
							Me.SuspendLayout()
							Me.Button1.Location = New System.Drawing.Point(100, 200)
							Me.Button1.Name = "Button1"
							Me.Button1.Size = New System.Drawing.Size(75, 23)
							Me.AutoScaleDimensions = New System.Drawing.SizeF(6.0!, 13.0!)
							Me.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font
							Me.ClientSize = New System.Drawing.Size(800, 450)
							Me.Controls.Add(Me.Button1)
							Me.Name = "Form1"
							Me.ResumeLayout(False)
						End Sub
						Friend WithEvents Button1 As System.Windows.Forms.Button
					End Class
					""" }
			}
		};
		var state = await client.OpenAsync(snapshot, token);
		Assert.True(state.Accepted, state.Error);
		await client.SetPropertyAsync(1, "Button1", "Text", "Hi", token);
		var changed = await Flushed(client, 1, token);
		Assert.Contains("Me.AutoScaleDimensions = New System.Drawing.SizeF(7!, 15!)", changed);
		Assert.Contains("Me.ClientSize = New System.Drawing.Size(933, 519)", changed);
		Assert.Contains("Me.Button1.Location = New System.Drawing.Point(117, 231)", changed);
		Assert.Contains("Me.Button1.Margin = New System.Windows.Forms.Padding(4, 3, 4, 3)", changed);
	});
}
