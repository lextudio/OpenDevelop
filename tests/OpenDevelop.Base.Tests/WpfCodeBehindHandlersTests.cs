using System;

using ICSharpCode.WpfDesign.AddIn;

using Xunit;

namespace OpenDevelop.Base.Tests;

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
		Assert.Null(WpfCodeBehindHandlers.ClassNameOf("<Window />"));
	}

	[Fact]
	public void AddsTheHandlerToTheXClassClassAndReportsItsLine()
	{
		var updated = WpfCodeBehindHandlers.AddHandler(CodeBehind, "MainWindow", "owner_Click", "global::System.Windows.RoutedEventArgs", out var line);
		Assert.NotNull(updated);
		Assert.Contains("private void owner_Click(object sender, global::System.Windows.RoutedEventArgs e)", updated, StringComparison.Ordinal);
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
	public void AnUnknownClassFallsBackToTheFirstClassAndNoClassDoesNothing()
	{
		var updated = WpfCodeBehindHandlers.AddHandler(CodeBehind, "Missing", "h", "global::System.EventArgs", out var line);
		Assert.True(updated!.IndexOf("void h(", StringComparison.Ordinal) < updated.IndexOf("class MainWindow", StringComparison.Ordinal));
		Assert.True(line > 0);
		Assert.Null(WpfCodeBehindHandlers.AddHandler("namespace empty { }", "MainWindow", "h", "global::System.EventArgs", out var none));
		Assert.Equal(0, none);
	}

	[Fact]
	public void AddsAndFindsAVisualBasicHandler()
	{
		const string source = "Namespace sample\n    Public Partial Class MainWindow\n    End Class\nEnd Namespace\n";
		var updated = WpfCodeBehindHandlers.AddVisualBasicHandler(source, "MainWindow", "owner_Click", "global::System.EventArgs", out var line);
		Assert.NotNull(updated);
		Assert.Contains("Private Sub owner_Click(sender As Object, e As Global.System.EventArgs)", updated, StringComparison.Ordinal);
		Assert.Contains("owner_Click", updated!.Replace("\r\n", "\n").Split('\n')[line - 1], StringComparison.Ordinal);
		Assert.Null(WpfCodeBehindHandlers.AddVisualBasicHandler(updated, "MainWindow", "owner_Click", "global::System.EventArgs", out var existingLine));
		Assert.True(existingLine > 0);
	}

	[Fact]
	public void AddsAVisualBasicHandlerWithGenericEventArgs()
	{
		const string source = "Public Partial Class MainWindow\nEnd Class\n";
		var updated = WpfCodeBehindHandlers.AddVisualBasicHandler(source, "MainWindow", "owner_Changed", "global::System.Windows.RoutedPropertyChangedEventArgs<global::System.Double>", out _);
		Assert.Contains("e As Global.System.Windows.RoutedPropertyChangedEventArgs(Of Global.System.Double)", updated, StringComparison.Ordinal);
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
