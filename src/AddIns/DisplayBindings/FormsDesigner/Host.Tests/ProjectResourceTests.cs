using System.Text;
using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>Values that the code takes from the project's own resources and settings. The IDE sends them; the project is not built here.</summary>
public sealed class ProjectResourceTests
{
	// 1 x 1, red.
	const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==";
	const string ResxFile = "/project/Properties/Resources.resx";

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task AForm_ShowsTheValuesOfTheProjectsResourcesAndSettings(bool visualBasic)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var (me, end, logo, greeting, title, color, extension) = visualBasic
			? ("Me.", "", "Global.App.My.Resources.Resources.logo", "Global.App.My.Resources.Resources.Greeting", "Global.App.My.MySettings.Default.Title", "Global.App.My.MySettings.Default.Back", ".vb")
			: ("this.", ";", "global::App.Properties.Resources.logo", "global::App.Properties.Resources.Greeting", "global::App.Properties.Settings.Default.Title", "global::App.Properties.Settings.Default.Back", ".cs");
		var body = String.Concat(new[] {
			$"{me}box = {(visualBasic ? "New" : "new")} System.Windows.Forms.PictureBox()", $"{me}box.Name = \"box\"", $"{me}box.Image = {logo}",
			$"{me}label = {(visualBasic ? "New" : "new")} System.Windows.Forms.Label()", $"{me}label.Name = \"label\"", $"{me}label.Text = {greeting}", $"{me}label.BackColor = {color}",
			$"{me}Controls.Add({me}box)", $"{me}Controls.Add({me}label)", $"{me}Text = {title}"
		}.Select(line => "        " + line + end + "\n"));
		var code = visualBasic
			? "Partial Class Form1\n    Inherits System.Windows.Forms.Form\n    Private Sub InitializeComponent()\n" + body + "    End Sub\n    Friend WithEvents box As System.Windows.Forms.PictureBox\n    Friend WithEvents label As System.Windows.Forms.Label\nEnd Class\n"
			: "namespace App;\npartial class Form1\n{\n    private void InitializeComponent()\n    {\n" + body + "    }\n    private System.Windows.Forms.PictureBox box;\n    private System.Windows.Forms.Label label;\n}\n";

		var state = await client.OpenAsync(new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension, Language = visualBasic ? "VisualBasic" : "CSharp",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1" + extension, Kind = "Source", Text = visualBasic ? "Public Class Form1\nEnd Class\n" : "namespace App; partial class Form1 : System.Windows.Forms.Form { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer" + extension, Kind = "Designer", Text = code },
				Values(ResxFile, $"<data name=\"{logo}\" type=\"System.Drawing.Bitmap\" mimetype=\"application/x-microsoft.net.object.bytearray.base64\"><value>{Png}</value></data>"
					+ $"<data name=\"{greeting}\"><value>Hello</value></data>"),
				Values("/project/Properties/Settings.settings", $"<data name=\"{title}\" type=\"System.String\"><value>My title</value></data><data name=\"{color}\" type=\"System.Drawing.Color\"><value>Red</value></data>")
			}
		}, timeout.Token);

		Assert.True(state.Accepted, state.Error);
		var image = Property(state, "box", "Image");
		Assert.Equal(("[binary]", "ResourceImage", ResxFile, logo), (image.Value, image.EditorKind, image.ResourceFileName, image.ResourceKey));
		Assert.Equal("Hello", Property(state, "label", "Text").Value);
		Assert.Equal("Red", Property(state, "label", "BackColor").Value);
		Assert.Equal("My title", Property(state, "Form1", "Text").Value);

		// Another edit keeps the expressions, and the files of the project do not come back as changed.
		Assert.True((await client.SetPropertyAsync(1, "box", "Visible", "False", timeout.Token)).Accepted);
		var files = (await client.FlushAsync(1, timeout.Token)).Files;
		Assert.Equal(["Source", "Designer"], files.Select(file => file.Kind));
		Assert.All(new[] { logo, greeting, title, color }, expression => Assert.Contains(expression, files[1].Text));
	}

	/// <summary>A property bound to a setting, as the Properties pad and Visual Studio write it, stays bound through edits in the designer.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ABindingToASetting_IsLoaded_AndKeptByOtherEdits(bool visualBasic)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var (me, end, create, yes, settings, extension) = visualBasic
			? ("Me.", "", "New", "True", "Global.App.My.MySettings.Default", ".vb") : ("this.", ";", "new", "true", "global::App.Properties.Settings.Default", ".cs");
		var binding = $"        {me}box.DataBindings.Add({create} System.Windows.Forms.Binding(\"Text\", {settings}, \"User\", {yes}, System.Windows.Forms.DataSourceUpdateMode.OnPropertyChanged)){end}\n        {me}box.Text = {settings}.User{end}\n";
		var body = $"        {me}box = {create} System.Windows.Forms.TextBox(){end}\n{binding}        {me}box.Name = \"box\"{end}\n        {me}box.Location = {create} System.Drawing.Point(10, 10){end}\n        {me}box.Size = {create} System.Drawing.Size(100, 23){end}\n        {me}Controls.Add({me}box){end}\n";
		var state = await client.OpenAsync(new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension, Language = visualBasic ? "VisualBasic" : "CSharp",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1" + extension, Kind = "Source", Text = visualBasic ? "Public Class Form1\nEnd Class\n" : "namespace App; partial class Form1 : System.Windows.Forms.Form { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer" + extension, Kind = "Designer", Text = visualBasic
					? "Partial Class Form1\n    Inherits System.Windows.Forms.Form\n    Private Sub InitializeComponent()\n" + body + "    End Sub\n    Friend WithEvents box As System.Windows.Forms.TextBox\nEnd Class\n"
					: "namespace App;\npartial class Form1\n{\n    private void InitializeComponent()\n    {\n" + body + "    }\n    private System.Windows.Forms.TextBox box;\n}\n" },
				Values("/project/Properties/Settings.settings", $"<data name=\"{settings}.User\" type=\"System.String\"><value>Ann</value></data>")
			}
		}, timeout.Token);

		Assert.True(state.Accepted, state.Error);
		Assert.Equal("Ann", Property(state, "box", "Text").Value);
		state = await client.SetBoundsAsync(state.Version, "box", 30, 40, 120, 23, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		state = await client.SetPropertyAsync(state.Version, "box", "Visible", "False", timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var written = (await client.FlushAsync(state.Version, timeout.Token)).Files[1].Text.WithoutSelf();
		// The designer writes the names without this or Me.
		Assert.Contains(binding.Replace("        " + me, "        "), written);
	}

	static DesignerSourceFileSnapshot Values(string fileName, string data)
		=> new() { FileName = fileName, Kind = "ProjectResource", Base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("<root>" + data + "</root>")) };

	static DesignerPropertyInfo Property(DesignerSessionState state, string component, string property)
		=> state.Components.Single(item => item.Name == component).Properties.Single(item => item.Name == property);
}
