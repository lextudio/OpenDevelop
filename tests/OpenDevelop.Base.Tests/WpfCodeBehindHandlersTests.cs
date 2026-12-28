using System;
using System.IO;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.WpfDesign.AddIn;

using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class WpfCodeBehindHandlersTests
{
	const string CodeBehind = """
		namespace sample
		{
		    public partial class Helper { }

		    public partial class MainWindow : System.Windows.Window
		    {
		        public MainWindow()   {   InitializeComponent();   }
		    }
		}
		""";

	[Fact]
	public void ReadsTheSimpleClassNameFromXClass()
	{
		Assert.Equal("MainWindow", WpfCodeBehindHandlers.ClassNameOf("<Window x:Class=\"sample.MainWindow\" />"));
		Assert.Equal("MainWindow", WpfCodeBehindHandlers.ClassNameOf("<Window x:Class='sample.MainWindow' />"));
		Assert.Null(WpfCodeBehindHandlers.ClassNameOf("<Window />"));
	}

	[Fact]
	public void AddsTheHandlerToTheXClassClassAndReportsItsLine()
	{
		var updated = WpfCodeBehindHandlers.AddHandler(CodeBehind, "MainWindow", "owner_Click", "global::System.Windows.RoutedEventArgs", out var line);
		Assert.NotNull(updated);
		Assert.Contains("private void owner_Click(object sender, System.Windows.RoutedEventArgs e)", updated, StringComparison.Ordinal);
		var lines = updated!.Replace("\r\n", "\n").Split('\n');
		Assert.Contains("owner_Click", lines[line - 1], StringComparison.Ordinal);
		// The handler lands in MainWindow, not in the first class of the file.
		Assert.True(updated.IndexOf("owner_Click", StringComparison.Ordinal) > updated.IndexOf("class MainWindow", StringComparison.Ordinal));
		// Only the inserted member is formatted: the user's own odd spacing is untouched.
		Assert.Contains("public MainWindow()   {   InitializeComponent();   }", updated, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("Part.cs", "namespace sample;\npartial class MainWindow {\n void Go() { } }", 3)]
	[InlineData("Part.cs", "namespace sample.Other { partial class MainWindow { void Go() { } } }", 0)]
	[InlineData("Part.cs", "namespace sample; class Helper { void Go() { } }", 0)]
	[InlineData("Part.vb", "Partial Class MainWindow\n Sub go()\n End Sub\nEnd Class", 2)]
	public void FindsTheHandlerInAnotherPartOfTheClass(string file, string source, int line)
		=> Assert.Equal(line, WpfCodeBehindHandlers.FindHandler(file, source, "sample.MainWindow", "Go"));

	[Theory]
	[InlineData("ok_Click", ".cs", true)]
	[InlineData("1st", ".cs", false)]
	[InlineData("class", ".cs", false)]
	[InlineData("Class", ".cs", true)]
	[InlineData("class", ".vb", false)]
	[InlineData("member", ".cs", true)]
	[InlineData("member", ".fs", false)]
	public void KnowsTheNamesAMethodCanHave(string name, string language, bool valid)
		=> Assert.Equal(valid, WpfCodeBehindHandlers.IsMethodName(name, language));

	[Theory]
	[InlineData("\n")]
	[InlineData("\r\n")]
	public void AHandlerHasTheLineEndingsOfItsFile(string newLine)
	{
		string With(string source) => source.Replace("\r\n", "\n").Replace("\n", newLine);
		foreach (var updated in new[] {
			WpfCodeBehindHandlers.AddHandler(With(CodeBehind), "MainWindow", "h", "global::System.EventArgs", out _),
			WpfCodeBehindHandlers.AddVisualBasicHandler(With("Partial Class MainWindow\n    Sub New()\n    End Sub\nEnd Class\n"), "MainWindow", "h", "global::System.EventArgs", out _),
			FSharpCodeBehind.AddHandler(With("module Program\ntype Main() = inherit MainWindow()\nlet x = 1\n"), "sample.MainWindow", "h", "global::System.EventArgs", out _)
		}) {
			Assert.NotNull(updated);
			Assert.Contains("h(", updated);
			Assert.Equal(With(updated), updated);
		}
	}

	[Fact]
	public void AnExistingHandlerIsFoundNotDuplicated()
	{
		var once = WpfCodeBehindHandlers.AddHandler(CodeBehind, "MainWindow", "owner_Click", "global::System.EventArgs", out _)!;
		var twice = WpfCodeBehindHandlers.AddHandler(once, "MainWindow", "owner_Click", "global::System.EventArgs", out var line);
		Assert.Null(twice);
		Assert.Contains("owner_Click", once.Replace("\r\n", "\n").Split('\n')[line - 1], StringComparison.Ordinal);
	}

	[Fact]
	public void AMissingClassGetsNoHandler()
	{
		const string visualBasic = "Class Helper\nEnd Class\n";
		foreach (var name in new[] { "Missing", null }) {
			Assert.Null(WpfCodeBehindHandlers.AddHandler(CodeBehind, name, "h", "global::System.EventArgs", out var line));
			Assert.Equal(0, line);
			Assert.Null(WpfCodeBehindHandlers.AddVisualBasicHandler(visualBasic, name, "h", "global::System.EventArgs", out line));
			Assert.Equal(0, line);
		}
	}

	[Fact]
	public void VisualBasicNamesAreFoundWhateverTheirCapitals()
	{
		const string source = "Class Helper\nEnd Class\nClass mainwindow\n    Private Sub button1_click(sender As Object, e As EventArgs)\n    End Sub\nEnd Class\n";
		Assert.Null(WpfCodeBehindHandlers.AddVisualBasicHandler(source, "MainWindow", "Button1_Click", "global::System.EventArgs", out var line));
		Assert.Equal(4, line);
		Assert.DoesNotContain("button1_click", WpfCodeBehindHandlers.RemoveEmptyVisualBasicHandler(source, "MainWindow", "Button1_Click"));
	}

	[Theory]
	[InlineData("MainWindow.xaml.vb", "SaveButton_Click")] // the name that a double click makes
	[InlineData("MainWindow.xaml.vb", "savebutton_click")] // a typed name
	[InlineData("Part.vb", "SaveButton_Click")]
	public void AnEventGetsTheExistingVisualBasicMethodInItsOwnSpelling(string codeFile, string asked)
	{
		const string xaml = "<Window x:Class=\"Sample.MainWindow\" />";
		const string code = "Class MainWindow\n    Private Sub saveButton_Click(sender As Object, e As EventArgs)\n    End Sub\nEnd Class\n";
		var directory = Directory.CreateTempSubdirectory("od-wpf-handlers");
		SD.InitializeForUnitTests();
		try {
			var xamlPath = Path.Combine(directory.FullName, "MainWindow.xaml");
			var codePath = Path.Combine(directory.FullName, codeFile);
			File.WriteAllText(xamlPath + ".vb", "Class MainWindow\nEnd Class\n");
			File.WriteAllText(codePath, code);
			var item = new SimpleModelCollection<ProjectItem>();
			var project = FileChangeWatcherTests.Answering<IProject>.Create((name, _) => name switch {
				"get_FileName" => FileName.Create(Path.Combine(directory.FullName, "Sample.vbproj")),
				"get_Directory" => DirectoryName.Create(directory.FullName),
				"get_Items" => item,
				"get_SyncRoot" => directory,
				_ => null
			});
			if (codeFile == "Part.vb")
				item.Add(new FileProjectItem(project, ItemType.Compile, codeFile));
			SD.Services.AddService(typeof(IProjectService), FileChangeWatcherTests.Answering<IProjectService>.Create((name, _) => name == "FindProjectContainingFile" ? project : null));
			SD.Services.AddService(typeof(IFileService), FileChangeWatcherTests.Answering<IFileService>.Create((name, _) => name == "IsOpen" ? false : null));

			var result = WpfCodeBehindHandlers.Ensure(xamlPath, xaml, asked, "global::System.EventArgs");
			Assert.Equal((codePath, "saveButton_Click", 2), (result.CodePath, result.Name, result.Line));
			Assert.Null(result.Generated);
			Assert.Equal(code, File.ReadAllText(codePath));
		} finally {
			SD.TearDownForUnitTests();
			directory.Delete(true);
		}
	}

	[Fact]
	public void AMethodInAClosedFile_IsAnUnsavedChangeOfItsEditor()
	{
		const string code = "partial class MainWindow\n{\n}\n";
		var directory = Directory.CreateTempSubdirectory("od-wpf-handlers");
		SD.InitializeForUnitTests();
		try {
			var xamlPath = Path.Combine(directory.FullName, "MainWindow.xaml");
			File.WriteAllText(xamlPath + ".cs", code);
			var document = new ICSharpCode.AvalonEdit.Document.TextDocument(code);
			var editor = FileChangeWatcherTests.Answering<ITextEditor>.Create((name, _) => name == "get_Document" ? document : null);
			var view = FileChangeWatcherTests.Answering<IViewContent>.Create((name, _) => name == "GetService" ? editor : null);
			var open = false;
			SD.Services.AddService(typeof(IProjectService), FileChangeWatcherTests.Answering<IProjectService>.Create((_, _) => null));
			SD.Services.AddService(typeof(IFileService), FileChangeWatcherTests.Answering<IFileService>.Create((name, arguments) => {
				if (name == "OpenFile") {
					// The designer stays in front.
					Assert.Equal(false, arguments[1]);
					open = true;
				}
				return name == "IsOpen" ? open : name is "OpenFile" or "GetOpenFile" ? view : null;
			}));

			var result = WpfCodeBehindHandlers.Ensure(xamlPath, "<Window x:Class=\"MainWindow\" />", "Go", "global::System.EventArgs");
			Assert.Contains("void Go(object sender, System.EventArgs e)", document.Text, StringComparison.Ordinal);
			Assert.Equal(code, File.ReadAllText(xamlPath + ".cs"));
			document.UndoStack.Undo();
			Assert.Equal(code, document.Text);
			Assert.True(result.Generated!.Redo());
			Assert.True(result.Generated.Undo());
			Assert.Equal(code, document.Text);
		} finally {
			SD.TearDownForUnitTests();
			directory.Delete(true);
		}
	}

	[Theory]
	[InlineData("()", 3, 7)]
	[InlineData("\n    \n    ()", 4, 5)]
	[InlineData("\r\n    \r\n    ()", 4, 5)]
	[InlineData("\n    ()", 4, 5)]
	[InlineData("\n\n    // note = 1\n    this.Close()", 6, 5)]
	[InlineData("\n    \"text\" |> printfn \"%s\"", 4, 5)]
	[InlineData("\n    \"\"\"text\"\"\" |> ignore", 4, 5)]
	public void TheCaretGoesIntoTheFSharpMember(string body, int line, int column)
		=> Assert.Equal((line, column), FSharpCodeBehind.FindPlace("type Main() =\n  member this.Go(sender: obj, [<A(B = 1)>] e: C (* = *))\n    = " + body, 2));

	[Fact]
	public void AnFSharpMemberIsRemovedOnlyWhileItIsEmpty()
	{
		const string source = "type Main() =\n  inherit MainWindow()\n\nlet x = 1\n";
		var added = FSharpCodeBehind.AddHandler(source, "sample.MainWindow", "Go", "global::System.EventArgs", out var line)!;
		Assert.Equal("type Main() =\n  inherit MainWindow()\n  member this.Go(sender: obj, e: System.EventArgs) =\n      \n      ()\n\nlet x = 1\n", added);
		Assert.Equal((4, 7), FSharpCodeBehind.FindPlace(added, line));
		Assert.Equal(source, FSharpCodeBehind.RemoveEmptyHandler(added, "Go", "global::System.EventArgs"));
		foreach (var written in new[] { added.Replace("      \n", "      this.Close()\n"), added.Replace("      \n", "      // note\n"), added.Replace("      ()\n", "      ()\n\n      this.Close()\n") }) {
			Assert.NotEqual(added, written);
			Assert.Null(FSharpCodeBehind.RemoveEmptyHandler(written, "Go", "global::System.EventArgs"));
		}
	}

	[Theory]
	[InlineData(".cs", "class MainWindow\n{\n}\n", 5, 9)] // a new method: its empty line
	[InlineData(".vb", "Class MainWindow\nEnd Class\n", 3, 9)]
	[InlineData(".cs", "class MainWindow\n{\n    void Go(object sender, System.EventArgs e)\n    {\n        Close();\n    }\n}\n", 5, 9)] // one with code: its first statement
	[InlineData(".vb", "Class MainWindow\n    Sub go(sender As Object, e As EventArgs)\n        Close()\n    End Sub\nEnd Class\n", 3, 9)]
	public void TheCaretGoesIntoTheMethod(string language, string code, int line, int column)
	{
		var directory = Directory.CreateTempSubdirectory("od-wpf-handlers");
		SD.InitializeForUnitTests();
		try {
			var xamlPath = Path.Combine(directory.FullName, "MainWindow.xaml");
			File.WriteAllText(xamlPath + language, code);
			var document = new ICSharpCode.AvalonEdit.Document.TextDocument(code);
			object[] place = null;
			var editor = FileChangeWatcherTests.Answering<ITextEditor>.Create((name, arguments) => {
				if (name == "JumpTo")
					place = arguments;
				return name == "get_Document" ? document : null;
			});
			var view = FileChangeWatcherTests.Answering<IViewContent>.Create((name, _) => name == "GetService" ? editor : null);
			SD.Services.AddService(typeof(IProjectService), FileChangeWatcherTests.Answering<IProjectService>.Create((_, _) => null));
			SD.Services.AddService(typeof(IFileService), FileChangeWatcherTests.Answering<IFileService>.Create((name, _) =>
				name == "IsOpen" ? true : name is "OpenFile" or "GetOpenFile" ? view : null));

			WpfCodeBehindHandlers.Ensure(xamlPath, "<Window x:Class=\"MainWindow\" />", "Go", "global::System.EventArgs").Navigate();
			Assert.True(place != null && (int)place[0] == line && (int)place[1] == column, string.Join(",", place ?? []) + " in\n" + document.Text);
		} finally {
			SD.TearDownForUnitTests();
			directory.Delete(true);
		}
	}

	[Theory]
	[InlineData("using System.Windows;\n", "", "RoutedEventArgs")]
	[InlineData("", "using System.Windows;\n", "RoutedEventArgs")]
	[InlineData("using System;\n", "", "System.Windows.RoutedEventArgs")]
	[InlineData("using static System.Windows;\n", "", "System.Windows.RoutedEventArgs")]
	[InlineData("using W = System.Windows;\n", "", "System.Windows.RoutedEventArgs")]
	[InlineData("using System.Windows;\nusing System.Windows.Forms;\n", "", "System.Windows.RoutedEventArgs")]
	public void TheTypeIsWrittenAsTheFileAllows(string usings, string innerUsings, string type)
	{
		var updated = WpfCodeBehindHandlers.AddHandler(usings + "namespace sample\n{\n" + innerUsings + "class MainWindow\n{\n}\n}\n", "MainWindow", "Go", "global::System.Windows.RoutedEventArgs", out _);
		Assert.Contains("(object sender, " + type + " e)", updated, StringComparison.Ordinal);
	}

	[Fact]
	public void AVisualBasicFileWithImports_GetsTheShortTypeName()
	{
		var updated = WpfCodeBehindHandlers.AddVisualBasicHandler("Imports System.Windows\nClass MainWindow\nEnd Class\n", "MainWindow", "Go", "global::System.Windows.RoutedPropertyChangedEventArgs<global::System.Double>", out _);
		Assert.Contains("e As RoutedPropertyChangedEventArgs(Of System.Double)", updated, StringComparison.Ordinal);
	}

	[Fact]
	public void AddsAndFindsAVisualBasicHandler()
	{
		const string source = "Namespace sample\n    Public Partial Class MainWindow\n    End Class\nEnd Namespace\n";
		var updated = WpfCodeBehindHandlers.AddVisualBasicHandler(source, "MainWindow", "owner_Click", "global::System.EventArgs", out var line);
		Assert.NotNull(updated);
		Assert.Contains("Private Sub owner_Click(sender As Object, e As System.EventArgs)", updated, StringComparison.Ordinal);
		Assert.Contains("owner_Click", updated!.Replace("\r\n", "\n").Split('\n')[line - 1], StringComparison.Ordinal);
		Assert.Null(WpfCodeBehindHandlers.AddVisualBasicHandler(updated, "MainWindow", "owner_Click", "global::System.EventArgs", out var existingLine));
		Assert.True(existingLine > 0);
	}

	[Fact]
	public void AddsAVisualBasicHandlerWithGenericEventArgs()
	{
		const string source = "Public Partial Class MainWindow\nEnd Class\n";
		var updated = WpfCodeBehindHandlers.AddVisualBasicHandler(source, "MainWindow", "owner_Changed", "global::System.Windows.RoutedPropertyChangedEventArgs<global::System.Double>", out _);
		Assert.Contains("e As System.Windows.RoutedPropertyChangedEventArgs(Of System.Double)", updated, StringComparison.Ordinal);
	}

	[Fact]
	public void RemovingAnEmptyGeneratedHandlerRestoresTheFileExactly()
	{
		var added = WpfCodeBehindHandlers.AddHandler(CodeBehind, "MainWindow", "owner_Click", "global::System.EventArgs", out _)!;
		var removed = WpfCodeBehindHandlers.RemoveEmptyHandler(added, "MainWindow", "owner_Click");
		Assert.Equal(CodeBehind, removed);
	}

	[Fact]
	public void AHandlerTheUserHasStartedWritingIsNeverRemoved()
	{
		var added = WpfCodeBehindHandlers.AddHandler(CodeBehind, "MainWindow", "owner_Click", "global::System.EventArgs", out _)!;
		var body = System.Text.RegularExpressions.Regex.Replace(added, @"(owner_Click\([^)]*\)\s*\{)", "$1 System.Console.WriteLine();");
		Assert.NotEqual(added, body);
		Assert.Null(WpfCodeBehindHandlers.RemoveEmptyHandler(body, "MainWindow", "owner_Click"));
		var commented = System.Text.RegularExpressions.Regex.Replace(added, @"(owner_Click\([^)]*\)\s*\{)", "$1 // TODO");
		Assert.Null(WpfCodeBehindHandlers.RemoveEmptyHandler(commented, "MainWindow", "owner_Click"));
	}

	[Fact]
	public void RemovingAMissingHandlerOrOneInAnotherClassDoesNothing()
	{
		Assert.Null(WpfCodeBehindHandlers.RemoveEmptyHandler(CodeBehind, "MainWindow", "owner_Click"));
		Assert.Null(WpfCodeBehindHandlers.RemoveEmptyHandler("namespace empty { }", "MainWindow", "owner_Click"));
	}

	[Fact]
	public void RemovesAnEmptyVisualBasicHandlerAndKeepsOneWithCode()
	{
		const string source = "Namespace sample\n    Public Partial Class MainWindow\n    End Class\nEnd Namespace\n";
		var added = WpfCodeBehindHandlers.AddVisualBasicHandler(source, "MainWindow", "owner_Click", "global::System.EventArgs", out _)!;
		var removed = WpfCodeBehindHandlers.RemoveEmptyVisualBasicHandler(added, "MainWindow", "owner_Click");
		Assert.NotNull(removed);
		Assert.DoesNotContain("owner_Click", removed, StringComparison.Ordinal);
		var withCode = added.Replace("End Sub", "    Console.WriteLine()\n    End Sub", StringComparison.Ordinal);
		Assert.Null(WpfCodeBehindHandlers.RemoveEmptyVisualBasicHandler(withCode, "MainWindow", "owner_Click"));
		var commented = added.Replace("End Sub", "    ' note\n    End Sub", StringComparison.Ordinal);
		Assert.Null(WpfCodeBehindHandlers.RemoveEmptyVisualBasicHandler(commented, "MainWindow", "owner_Click"));
	}
}
