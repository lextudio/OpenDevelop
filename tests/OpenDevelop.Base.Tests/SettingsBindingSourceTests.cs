using ICSharpCode.FormsDesigner.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Properties that a form takes from the project's settings: the code that binds, changes and releases them.</summary>
public sealed class SettingsBindingSourceTests
{
	static readonly ProjectResourceClass CSharp = ProjectResourceClass.Read("/app/Properties/Settings.settings", """
		namespace App.Properties {
		    internal sealed partial class Settings {
		        [global::System.Configuration.DefaultSettingValueAttribute("Ann")]
		        public string User { get { return ((string)(this["User"])); } }
		        [global::System.Configuration.DefaultSettingValueAttribute("Red")]
		        public global::System.Drawing.Color Back { get { return ((global::System.Drawing.Color)(this["Back"])); } }
		    }
		}
		""", visualBasic: false)!;
	static readonly ProjectResourceClass Basic = ProjectResourceClass.Read("/app/My Project/Settings.settings", """
		Namespace My
		    Partial Friend NotInheritable Class MySettings
		        <Global.System.Configuration.DefaultSettingValueAttribute("7")> _
		        Public Property Count() As Integer
		            Get
		                Return CType(Me("Count"),Integer)
		            End Get
		        End Property
		    End Class
		End Namespace
		""", visualBasic: true)!;

	const string CSharpForm = """
		partial class Form1 {
		    void InitializeComponent() {
		        this.box = new System.Windows.Forms.TextBox();
		        this.box.DataBindings.Add(new System.Windows.Forms.Binding("Tag", this.people, "Id", true));
		        this.box.Name = "box";
		        this.box.Text = "old";
		        this.ClientSize = new System.Drawing.Size(200, 100);
		    }
		}
		""";
	const string BasicForm = """
		Partial Class Form1
		    Private Sub InitializeComponent()
		        Me.bar = New System.Windows.Forms.ProgressBar()
		        Me.bar.Name = "bar"
		    End Sub
		End Class
		""";

	[Fact]
	public void TheSettingsHaveTheirFullTypes_AndTheExpressionOfTheirLanguage()
	{
		Assert.Equal([("User", "System.String", "global::App.Properties.Settings.Default.User"), ("Back", "System.Drawing.Color", "global::App.Properties.Settings.Default.Back")],
			SettingsBindingSource.Settings(CSharp, "App").Select(item => (item.Name, item.TypeName, item.Expression)));
		Assert.Equal([("Count", "System.Int32", "Global.App.My.MySettings.Default.Count")],
			SettingsBindingSource.Settings(Basic, "App").Select(item => (item.Name, item.TypeName, item.Expression)));
	}

	[Fact]
	public void BindingAndReleasing_ChangeOnlyThatProperty()
	{
		var user = SettingsBindingSource.Settings(CSharp, null).First();
		var bound = SettingsBindingSource.Set(CSharpForm, false, "box", "Text", user, bindable: true);
		Assert.Equal(CSharpForm.Replace("""
			        this.box.Text = "old";
			""", """
			        this.box.DataBindings.Add(new System.Windows.Forms.Binding("Text", global::App.Properties.Settings.Default, "User", true, System.Windows.Forms.DataSourceUpdateMode.OnPropertyChanged));
			        this.box.Text = global::App.Properties.Settings.Default.User;
			"""), bound);
		Assert.Equal([new(("box", "Text"), "User")], SettingsBindingSource.Read(bound, false, [CSharp]));
		// The same choice again, or another one, leaves one binding.
		Assert.Equal(bound, SettingsBindingSource.Set(bound, false, "box", "Text", user, bindable: true));
		var newLine = CSharpForm.Contains("\r\n") ? "\r\n" : "\n"; // of this file, as it was checked out
		Assert.Equal(CSharpForm.Replace("        this.box.Text = \"old\";" + newLine, ""), SettingsBindingSource.Set(bound, false, "box", "Text", null, bindable: true));
	}

	[Fact]
	public void ASettingTakesThePlaceOfAnotherBinding_AndAComponentThatCannotBeBoundGetsOnlyTheValue()
	{
		var user = SettingsBindingSource.Settings(CSharp, null).First();
		var changed = SettingsBindingSource.Set(CSharpForm, false, "box", "Tag", user, bindable: false);
		Assert.DoesNotContain("DataBindings", changed);
		Assert.Contains("this.box.Tag = global::App.Properties.Settings.Default.User;", changed);
	}

	[Fact]
	public void TheFormItself()
	{
		var back = SettingsBindingSource.Settings(CSharp, null).Last();
		var bound = SettingsBindingSource.Set(CSharpForm, false, "", "BackColor", back, bindable: true);
		Assert.Contains("this.DataBindings.Add(new System.Windows.Forms.Binding(\"BackColor\", global::App.Properties.Settings.Default, \"Back\", true,", bound);
		Assert.Equal([new(("", "BackColor"), "Back")], SettingsBindingSource.Read(bound, false, [CSharp]));
		Assert.Equal(CSharpForm, SettingsBindingSource.Set(bound, false, "", "BackColor", null, bindable: true));
	}

	[Fact]
	public void VisualBasic()
	{
		var count = SettingsBindingSource.Settings(Basic, "App").Single();
		var bound = SettingsBindingSource.Set(BasicForm, true, "bar", "Value", count, bindable: true);
		Assert.Contains("""
			        Me.bar.DataBindings.Add(New System.Windows.Forms.Binding("Value", Global.App.My.MySettings.Default, "Count", True, System.Windows.Forms.DataSourceUpdateMode.OnPropertyChanged))
			        Me.bar.Value = Global.App.My.MySettings.Default.Count
			""", bound);
		Assert.Equal([new(("bar", "Value"), "Count")], SettingsBindingSource.Read(bound, true, [Basic]));
		Assert.Equal(BasicForm, SettingsBindingSource.Set(bound, true, "bar", "Value", null, bindable: true));
	}
}
