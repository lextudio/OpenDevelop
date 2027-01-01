using System.Windows;
using System.Windows.Documents;
using ICSharpCode.AvalonEdit;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.Commands;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class RenameInEditorTests : IDisposable
{
	public RenameInEditorTests() => AddInTestSupport.InitializeServices();

	public void Dispose() => SD.TearDownForUnitTests();

	const string Source = "class Sample\n{\n\tint count = 1;\n}";
	static readonly int Name = Source.IndexOf("count", StringComparison.Ordinal);

	static RenameInput Input(Func<string, Task<bool>>? isValid = null, bool overloads = false)
		=> new("count", Name + 2, overloads, isValid ?? (_ => Task.FromResult(true)));

	[Fact]
	public async Task EnterTakesTheNewNameAndKeepsTheOffset()
	{
		var input = Input();
		input.NewName = "total";
		await input.AcceptAsync();
		Assert.True(await input.Completion);
		Assert.Equal(Name + 2, input.Offset);
		Assert.False(input.RenameOverloads || input.RenameInComments || input.RenameInStrings);
	}

	[Theory]
	[InlineData("")]
	[InlineData("1st")]
	[InlineData("a b")]
	public async Task ANameOfAWrongShapeIsRefusedWhileTyping(string name)
	{
		var input = Input(_ => throw new InvalidOperationException("asked at a key"));
		input.NewName = name;
		Assert.Equal("SharpDevelop.Refactoring.InvalidName", input.Error);
		await input.AcceptAsync();
		Assert.False(input.Completion.IsCompleted);
		input.NewName = "count";
		Assert.Null(input.Error);
	}

	[Fact]
	public async Task AKeywordIsRefusedAtEnterAndTheInputGoesOn()
	{
		var asked = new List<string>();
		var input = Input(name => { asked.Add(name); return Task.FromResult(name != "class"); });
		input.NewName = "class";
		Assert.Null(input.Error);
		await input.AcceptAsync();
		await input.AcceptAsync();
		Assert.Equal("SharpDevelop.Refactoring.InvalidIdentifier", input.Error);
		Assert.False(input.Completion.IsCompleted);
		input.NewName = "classes";
		Assert.Null(input.Error);
		await input.AcceptAsync();
		Assert.True(await input.Completion);
		Assert.Equal(["class", "classes"], asked);
	}

	[Fact]
	public async Task TheOldNameAndEscapeRenameNothing()
	{
		var same = Input(_ => throw new InvalidOperationException("asked"));
		await same.AcceptAsync();
		Assert.False(await same.Completion);

		var answer = new TaskCompletionSource<bool>();
		var input = Input(_ => answer.Task);
		input.NewName = "total";
		Task accept = input.AcceptAsync();
		Assert.True(input.IsChecking);
		input.Cancel();
		answer.SetResult(true);
		await accept;
		Assert.False(await input.Completion);
	}

	[Fact]
	public async Task AFailureOfTheLanguageEndsTheInput()
	{
		var input = Input(_ => Task.FromException<bool>(new IOException()));
		input.NewName = "total";
		await input.AcceptAsync();
		await Assert.ThrowsAsync<IOException>(() => input.Completion);
	}

	[Theory]
	[InlineData("int |count;", "count", "count")]
	[InlineData("int count|;", "count", "count")]
	[InlineData("Dim Co|unt", "count", "Count")]
	[InlineData(".my-na|me {", "my-name", "my-name")]
	[InlineData("[Obso|lete]", "ObsoleteAttribute", "Obsolete")]
	[InlineData("a => |", "b", "")]
	public void TheBoxStandsOverTheName(string text, string name, string expected)
	{
		int offset = text.IndexOf('|');
		text = text.Remove(offset, 1);
		var (start, length) = RenameInput.FindName(text, offset, name);
		Assert.Equal(expected, text.Substring(start, length));
	}

	[UITheory]
	[InlineData(true, Visibility.Visible)]
	[InlineData(false, Visibility.Collapsed)]
	public void TheChoiceOfOverloadsIsOnlyThereWhenItIsAsked(bool overloads, Visibility expected)
	{
		var editor = new TextEditor { Text = Source };
		Assert.Equal(expected, new RenameBox(editor.TextArea, Input(overloads: overloads), Name, 5).OverloadsCheckBox.Visibility);
	}

	[UIFact]
	public void TheBoxLiesOnTheNameAndFollowsIt()
	{
		var (place, editor, input, box) = Open();
		Point name = NameIn(editor);
		Rect first = box.NameBox.GetRectFromCharacterIndex(0);
		Point shown = box.NameBox.TranslatePoint(first.TopLeft, editor.TextArea.TextView);
		Assert.Equal(name.X, shown.X, 1.5);
		Assert.Equal(name.Y, shown.Y, 1.5);
		Assert.Equal(TextElement.GetFontSize(place), box.NameBox.FontSize);
		Assert.Equal(Visibility.Collapsed, box.ErrorArea.Visibility);

		TextElement.SetFontSize(place, 28);
		Layout(place);
		Assert.Equal(TextElement.GetFontSize(place), box.NameBox.FontSize);
		shown = box.NameBox.TranslatePoint(box.NameBox.GetRectFromCharacterIndex(0).TopLeft, editor.TextArea.TextView);
		Assert.Equal(NameIn(editor).X, shown.X, 1.5);
		Assert.Equal(NameIn(editor).Y, shown.Y, 1.5);

		box.NameBox.Text = "1";
		Assert.Equal("1", input.NewName);
		Assert.Equal(Visibility.Visible, box.ErrorArea.Visibility);
	}

	[UIFact]
	public void AChangeOfTheTextClosesTheBox()
	{
		var (place, editor, input, box) = Open();
		Assert.Same(box, RenameBox.Of(editor.TextArea));
		editor.Document.Insert(0, " ");
		Assert.True(input.Completion is { IsCompletedSuccessfully: true, Result: false });
		Assert.Null(RenameBox.Of(editor.TextArea));
		Assert.Null(System.Windows.Media.VisualTreeHelper.GetParent(box));
	}

	static (AdornerDecorator, TextEditor, RenameInput, RenameBox) Open()
	{
		var editor = new TextEditor { Text = Source };
		// An editor gets no template here: the decorator has the adorner layer of its scroll viewer.
		var place = new AdornerDecorator { Child = editor.TextArea.TextView };
		TextElement.SetFontSize(place, 14);
		Layout(place);
		var input = Input();
		var box = new RenameBox(editor.TextArea, input, Name, 5);
		Assert.True(box.Open());
		Layout(place);
		return (place, editor, input, box);
	}

	static Point NameIn(TextEditor editor)
		=> editor.TextArea.TextView.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(Name)), ICSharpCode.AvalonEdit.Rendering.VisualYPosition.TextTop)
			- editor.TextArea.TextView.ScrollOffset;

	static void Layout(UIElement place)
	{
		place.Measure(new Size(600, 400));
		place.Arrange(new Rect(0, 0, 600, 400));
		place.UpdateLayout();
	}

	[Theory]
	[InlineData("Run", true)]
	[InlineData("value", false)]
	[InlineData("local", false)]
	[InlineData("Sample", false)]
	public async Task OnlyAMemberCanHaveOverloads(string name, bool expected)
	{
		const string source = "class Sample { int Run(int value) { int local = value; return local; } }";
		string directory = Directory.CreateTempSubdirectory("RenameInEditor").FullName;
		try {
			var id = new DocumentId(Path.Combine(directory, "Sample.cs"));
			File.WriteAllText(id.FileName, source);
			using var service = new CSharpVBLanguageService();
			await service.UpsertDocumentAsync(id, source, TestContext.Current.CancellationToken);
			var kind = await service.GetSymbolKindAsync(id, source.IndexOf(name, StringComparison.Ordinal), TestContext.Current.CancellationToken);
			Assert.NotNull(kind);
			Assert.Equal(expected, RenameSymbolCommand.CanHaveOverloads(kind));
		} finally {
			Directory.Delete(directory, recursive: true);
		}
	}

	[Theory]
	[InlineData("Sample", true)]
	[InlineData("Run", true)]
	[InlineData("local", true)]
	[InlineData("String", false)]
	[InlineData("Format", false)]
	[InlineData("System", false)]
	public async Task ANameOfTheFrameworkCannotBeRenamed(string name, bool expected)
	{
		const string source = "class Sample { void Run() { var local = System.String.Format(\"\"); } }";
		string directory = Directory.CreateTempSubdirectory("RenameInEditor").FullName;
		try {
			var token = TestContext.Current.CancellationToken;
			var id = new DocumentId(Path.Combine(directory, "Sample.cs"));
			File.WriteAllText(id.FileName, source);
			using var service = new CSharpVBLanguageService();
			await service.LoadProjectAsync(new LanguageServiceProjectSnapshot(Path.Combine(directory, "Sample.csproj"), "C#", [id.FileName],
				ManagedReferences.TrustedPlatform().ToArray(), [], [], null, null), token);
			await service.UpsertDocumentAsync(id, source, token);
			int offset = source.IndexOf(name, StringComparison.Ordinal);
			Assert.Equal(name, await service.GetSymbolNameAsync(id, offset, token));
			var kind = await service.GetSymbolKindAsync(id, offset, token);
			Assert.NotNull(kind);
			Assert.Equal(expected, RenameSymbolCommand.CanRename(kind));
		} finally {
			Directory.Delete(directory, recursive: true);
		}
	}

	[Fact]
	public void ANameOfAnUnknownKindCanBeRenamed() => Assert.True(RenameSymbolCommand.CanRename(null));

	/// <summary>A language server tells no kinds, and does not take this choice.</summary>
	[Fact]
	public void ASymbolOfAnUnknownKindHasNoChoice() => Assert.False(RenameSymbolCommand.CanHaveOverloads(null));
}
