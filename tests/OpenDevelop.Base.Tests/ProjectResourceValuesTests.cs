using System.Text;
using System.Xml.Linq;
using ICSharpCode.FormsDesigner.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The project's own resources and settings in the forms designer: which values a form's code names, and the assignment of one.</summary>
public sealed class ProjectResourceValuesTests
{
	const string CSharpResources = """
		namespace App.Properties {
		    internal class Resources {
		        private static global::System.Resources.ResourceManager resourceMan;
		        internal static global::System.Resources.ResourceManager ResourceManager { get { return resourceMan; } }
		        internal static System.Drawing.Bitmap my_logo {
		            get { object obj = ResourceManager.GetObject("my-logo", resourceCulture); return ((System.Drawing.Bitmap)(obj)); }
		        }
		        internal static string Greeting { get { return ResourceManager.GetString("Greeting", resourceCulture); } }
		        internal static System.Drawing.Icon app { get { return ((System.Drawing.Icon)(ResourceManager.GetObject("app", resourceCulture))); } }
		    }
		}
		""";
	const string BasicResources = """
		Namespace My.Resources
		    Friend Module Resources
		        Friend ReadOnly Property logo() As System.Drawing.Bitmap
		            Get
		                Dim obj As Object = ResourceManager.GetObject("logo", resourceCulture)
		                Return CType(obj,System.Drawing.Bitmap)
		            End Get
		        End Property
		    End Module
		End Namespace
		""";
	const string CSharpSettings = """
		namespace App.Properties {
		    internal sealed partial class Settings : global::System.Configuration.ApplicationSettingsBase {
		        public static Settings Default { get { return defaultInstance; } }
		        [global::System.Configuration.UserScopedSettingAttribute()]
		        [global::System.Configuration.DefaultSettingValueAttribute("Red")]
		        public global::System.Drawing.Color Back { get { return ((global::System.Drawing.Color)(this["Back"])); } set { this["Back"] = value; } }
		    }
		}
		""";
	const string Resx = """
		<root>
		  <data name="my-logo" type="System.Resources.ResXFileRef, System.Windows.Forms"><value>..\Resources\my logo.png;System.Drawing.Bitmap, System.Drawing</value></data>
		  <data name="logo" type="System.Resources.ResXFileRef, System.Windows.Forms"><value>"..\Resources\a;b.png";System.Drawing.Bitmap, System.Drawing</value></data>
		  <data name="app" type="System.Resources.ResXFileRef, System.Windows.Forms"><value>..\Resources\gone.ico;System.Drawing.Icon, System.Drawing</value></data>
		  <data name="Greeting" xml:space="preserve"><value>Hello</value></data>
		</root>
		""";

	static readonly string Folder = Path.Combine(Path.GetTempPath(), "app");
	static readonly string ResxFile = Path.Combine(Folder, "Properties", "Resources.resx");

	static byte[] Read(string file)
	{
		if (file == ResxFile) return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Resx)).ToArray();
		if (file == Path.Combine(Folder, "Resources", "my logo.png")) return [1, 2, 3];
		if (file == Path.Combine(Folder, "Resources", "a;b.png")) return [4, 5];
		throw new FileNotFoundException(file);
	}

	static Dictionary<string, XElement> Collect(string code, bool visualBasic, params ProjectResourceClass?[] classes)
		=> ProjectResourceValues.Collect(code, visualBasic, classes.Select(type => type!), Read)
			.SelectMany(file => XDocument.Parse(Encoding.UTF8.GetString(file.Resx)).Root!.Elements("data")).ToDictionary(data => data.Attribute("name")!.Value);

	[Fact]
	public void TheValuesThatTheCodeNamesAreSentUnderTheirExpressions()
	{
		var values = Collect("""
			partial class Form1 { void InitializeComponent() {
				this.box.Image = global::App.Properties.Resources.my_logo;
				this.Icon = global::App.Properties.Resources.app;
				this.Text = Properties.Resources.Greeting;
				this.BackColor = global::App.Properties.Settings.Default.Back;
				this.Tag = Other.Resources.Greeting;
			} }
			""", false, ProjectResourceClass.Read(ResxFile, CSharpResources, false),
			ProjectResourceClass.Read(Path.Combine(Folder, "Properties", "Settings.settings"), CSharpSettings, false));

		Assert.Equal(["Properties.Resources.Greeting", "global::App.Properties.Resources.my_logo", "global::App.Properties.Settings.Default.Back"], values.Keys.Order(StringComparer.Ordinal));
		Assert.Equal("AQID", values["global::App.Properties.Resources.my_logo"].Element("value")!.Value);
		Assert.Equal("System.Drawing.Bitmap", values["global::App.Properties.Resources.my_logo"].Attribute("type")!.Value);
		Assert.Equal("Hello", values["Properties.Resources.Greeting"].Element("value")!.Value);
		Assert.Equal(("System.Drawing.Color", "Red"), (values["global::App.Properties.Settings.Default.Back"].Attribute("type")!.Value, values["global::App.Properties.Settings.Default.Back"].Element("value")!.Value));
	}

	[Theory]
	[InlineData("Global.App.My.Resources.Resources.logo")]
	[InlineData("My.Resources.logo")]
	[InlineData("my.resources.resources.LOGO")]
	public void VisualBasicNamesAResourceWithOrWithoutTheRootNamespaceAndTheModule(string expression)
	{
		var values = Collect($"Partial Class Form1\n Sub InitializeComponent()\n  Me.box.Image = {expression}\n End Sub\nEnd Class", true, ProjectResourceClass.Read(ResxFile, BasicResources, true));

		Assert.Equal("BAU=", Assert.Single(values).Value.Element("value")!.Value);
	}

	[Fact]
	public void AFormHasNoResourceClass()
		=> Assert.Null(ProjectResourceClass.Read("/app/Form1.resx", "partial class Form1 { void InitializeComponent() { this.Icon = (Icon)resources.GetObject(\"$this.Icon\"); } }", false));

	[Fact]
	public void ThePickerOffersOnlyWhatThePropertyCanShow()
	{
		var type = ProjectResourceClass.Read(ResxFile, CSharpResources, false)!;

		var image = Assert.Single(ProjectResourceValues.Images(type, "System.Drawing.Image", "App", Read));
		Assert.Equal(("my_logo", "Resources.resx", "global::App.Properties.Resources.my_logo"), (image.Name, image.FileName, image.Expression));
		Assert.Empty(ProjectResourceValues.Images(type, "System.Drawing.Icon", "App", Read));
		Assert.Equal("Global.App.My.Resources.Resources.logo", Assert.Single(ProjectResourceValues.Images(ProjectResourceClass.Read(ResxFile, BasicResources, true)!, "System.Drawing.Image", "App", Read)).Expression);
	}

	[Theory]
	[InlineData("this.", "this.box")]
	[InlineData("", "box")]
	public void AnAssignmentIsAddedReplacedAndRemovedWithoutAnyOtherChange(string prefix, string box)
	{
		var source = "partial class Form1\r\n{\r\n    void InitializeComponent()\r\n    {\r\n        " + box + " = new PictureBox();\r\n        // box\r\n        " + box + ".Name = \"box\";\r\n        "
			+ prefix + "ClientSize = new Size(1, 2);\r\n        " + prefix + "Controls.Add(" + box + ");\r\n    }\r\n}\r\n";

		var added = ResourceImageSourceBinding.SetAssignment(source, false, "box", "Image", "global::A.logo");
		Assert.Equal(source.Replace(".Name = \"box\";\r\n", ".Name = \"box\";\r\n        " + box + ".Image = global::A.logo;\r\n"), added);
		Assert.Equal(added.Replace("A.logo", "A.other"), ResourceImageSourceBinding.SetAssignment(added, false, "box", "Image", "global::A.other"));
		Assert.Equal(source, ResourceImageSourceBinding.SetAssignment(added, false, "box", "Image", ""));
		Assert.Equal(source, ResourceImageSourceBinding.SetAssignment(source, false, "box", "Image", ""));
		Assert.Contains("ClientSize = new Size(1, 2);\r\n        " + prefix + "Icon = global::A.app;\r\n", ResourceImageSourceBinding.SetAssignment(source, false, "", "Icon", "global::A.app"));
	}

	[Fact]
	public void VisualBasicAssignmentsAreChangedToo()
	{
		const string source = "Partial Class Form1\n    Private Sub InitializeComponent()\n        Me.box = New PictureBox()\n        Me.box.Name = \"box\"\n    End Sub\nEnd Class\n";

		var added = ResourceImageSourceBinding.SetAssignment(source, true, "box", "Image", "Global.A.logo");
		Assert.Equal(source.Replace("\"box\"\n", "\"box\"\n        Me.box.Image = Global.A.logo\n"), added);
		Assert.Equal(source, ResourceImageSourceBinding.SetAssignment(added, true, "box", "Image", ""));
	}
}
