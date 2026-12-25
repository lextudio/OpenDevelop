using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.SharpDevelop.Designer;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The rename of a designer's element in the project's code.</summary>
public sealed class MemberRenameTests
{
	const string Window = """
		namespace Sample;
		public partial class MainWindow : Window
		{
			public MainWindow() { InitializeComponent(); panel.Loaded += (s, e) => this.panel.Tag = "panel"; }
			void Local() { var panel = 1; panel.ToString(); }
			void Hidden(int board) => panel.Width = board; // panel
			int taken;
		}
		""";

	static IReadOnlyDictionary<string, string> Rename(string oldName, string newName, bool generated, bool visualBasic, string className, params string[] sources)
		=> MemberRename.Rename(sources.Select((text, index) => (text, index)).ToDictionary(source => source.index.ToString(), source => source.text),
			visualBasic, className, oldName, newName, generated);

	[Fact]
	public void RenamesAMemberOfANestedClass()
	{
		var changed = Rename("run", "start", generated: false, visualBasic: false, "Sample.Outer+Inner",
			"namespace Sample; class Outer { int run; class Inner { int run; int Get() => run; } }");
		Assert.Equal("namespace Sample; class Outer { int run; class Inner { int start; int Get() => start; } }", Assert.Single(changed).Value);
	}

	/// <summary>The field is in no source, as before the first build and after an earlier rename.</summary>
	[Fact]
	public void RenamesTheUsesOfAGeneratedField()
	{
		const string other = """
			using Sample;
			class Other
			{
				MainWindow window;
				int panel;
				void Use(MainWindow given) { window.panel.Focus(); given?.panel.Focus(); panel = 1; }
			}
			""";
		var changed = Rename("panel", "board", true, false, "Sample.MainWindow", Window, other, "class Nothing { }");
		Assert.Equal(new[] { "0", "1" }, changed.Keys.Order());
		Assert.Equal(Window.Replace("panel.Loaded", "board.Loaded").Replace("this.panel", "this.board").Replace("=> panel.Width", "=> this.board.Width"), changed["0"]);
		Assert.Equal(other.Replace("window.panel", "window.board").Replace("given?.panel", "given?.board"), changed["1"]);

		// Back again, without a build in between.
		Assert.Equal(other, Rename("board", "panel", true, false, "Sample.MainWindow", changed["0"], changed["1"])["1"]);
	}

	[Theory]
	[InlineData("taken")]
	[InlineData("class")]
	[InlineData("two words")]
	public void RefusesANameThatCannotBeUsed(string name)
		=> Assert.Throws<ArgumentException>(() => Rename("panel", name, true, false, "Sample.MainWindow", Window));

	/// <summary>The element of that name is in a template then, and has no field.</summary>
	[Fact]
	public void LeavesAMemberOfTheUserAlone()
		=> Assert.Empty(Rename("taken", "free", true, false, "Sample.MainWindow", Window));

	[Fact]
	public void RenamesADeclaredFieldWithItsDeclaration()
	{
		var changed = Rename("run", "start", false, false, "MyWindow", """
			class MyWindow { [Gtk.Connect("run")] private readonly Gtk.Button run = null!; void Use() => run.Hide(); }
			""");
		Assert.Equal("""
			class MyWindow { [Gtk.Connect("run")] private readonly Gtk.Button start = null!; void Use() => start.Hide(); }
			""", changed["0"]);
	}

	[Fact]
	public void RenamesInVisualBasicWithoutCase()
	{
		var changed = Rename("panel", "board", true, true, "MainWindow", """
			Class MainWindow
				Sub Done(sender As Object, e As EventArgs) Handles Panel.Loaded
					Me.panel.Tag = "panel"
				End Sub
				Sub Hidden(board As Integer)
					panel.Width = board
				End Sub
			End Class
			""");
		Assert.Equal("""
			Class MainWindow
				Sub Done(sender As Object, e As EventArgs) Handles board.Loaded
					Me.board.Tag = "panel"
				End Sub
				Sub Hidden(board As Integer)
					Me.board.Width = board
				End Sub
			End Class
			""", changed["0"]);
	}
}
