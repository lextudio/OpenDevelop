using System;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;

using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.AddIn.OutOfProcess;
using ICSharpCode.WpfDesign.XamlDom;

using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class WpfRichTextTests
{
	static void RunSta(Action action)
	{
		ExceptionDispatchInfo? failure = null;
		var thread = new Thread(() => {
			try { action(); } catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
		});
		if (OperatingSystem.IsWindows())
			thread.SetApartmentState(ApartmentState.STA);
		thread.Start();
		thread.Join();
		failure?.Throw();
	}

	static string TextOf(RichTextBox editor) => string.Concat(((Paragraph)editor.Document.Blocks.FirstBlock).Inlines.OfType<Run>().Select(run => run.Text));

	[Fact]
	public void CompleteTyping_BringsTheLastLetterIntoTheDocument() => RunSta(() => {
		var editor = new RichTextBox { Document = new FlowDocument(new Paragraph(new Run("ab"))) };
		editor.CaretPosition = editor.Document.ContentEnd;
		editor.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, editor, "c")) {
			RoutedEvent = UIElement.TextInputEvent
		});
		// The letter waits for the dispatcher, which does not run here.
		Assert.Equal("ab", TextOf(editor));
		RichTextRuns.CompleteTyping(editor);
		Assert.Equal("abc", TextOf(editor));
	});

	[Fact]
	public void WithoutEmpty_LeavesOneRunAtLeast()
	{
		Assert.Equal("a", Assert.Single(RichTextRuns.WithoutEmpty([new DesignerRichTextRun { Text = "a" }, new DesignerRichTextRun()])).Text);
		Assert.Single(RichTextRuns.WithoutEmpty([new DesignerRichTextRun()]));
	}

	static readonly DependencyPropertyKey stateKey = DependencyProperty.RegisterAttachedReadOnly("StateOfTheMouse", typeof(bool), typeof(WpfRichTextTests), new PropertyMetadata(false));

	/// <summary>Microsoft WPF keeps such a value on the text that the mouse was over.</summary>
	[Fact]
	public void AReadOnlyValue_DoesNotKeepATextFromBeingSaved() => RunSta(() => {
		var run = new Run("a") { FontWeight = FontWeights.Bold };
		run.SetValue(stateKey, true);
		Assert.False(RichTextRuns.HasUnsupportedLocalValue(run));
		run.Background = System.Windows.Media.Brushes.Red;
		Assert.True(RichTextRuns.HasUnsupportedLocalValue(run));
	});

	/// <summary>The box of the dialog in the Properties pad gives back what it was opened with.</summary>
	[Fact]
	public void TheDialogBox_CanBeSaved() => RunSta(() => {
		DesignerRichTextRun[] runs = [new() { Text = "Hello " }, new() { Text = "World", Bold = true, Underline = true }];
		var editor = WpfRichTextEditor.CreateBox(runs);
		Assert.True(WpfRichTextEditor.TryExtract(editor, out var saved));
		Assert.True(RichTextRuns.AreEqual(runs, saved));
	});

	/// <summary>Enter makes a paragraph, which is saved as a line; an empty one at the end is not saved.</summary>
	[Theory]
	[InlineData(new[] { "one", "" }, "one")]
	[InlineData(new[] { "one", "", "" }, "one")]
	[InlineData(new[] { "one", "two" }, "one|two")]
	[InlineData(new[] { "one", "", "two", "" }, "one||two")]
	[InlineData(new[] { "" }, "")]
	public void ParagraphsOfTheDialogBox_AreSavedAsLines(string[] paragraphs, string expected) => RunSta(() => {
		var editor = WpfRichTextEditor.CreateBox([new() { Text = paragraphs[0], Bold = true }]);
		foreach (var text in paragraphs.Skip(1))
			editor.Document.Blocks.Add(text == "" ? new Paragraph() : new Paragraph(new Run(text)));
		Assert.True(WpfRichTextEditor.TryExtract(editor, out var saved));
		Assert.Equal(expected, string.Concat(saved.Select(run => run.Text)).Replace(Environment.NewLine, "|"));
		Assert.Equal(paragraphs[0] != "", saved[0].Bold);
	});

	/// <summary>The designer shows the same text as the program, which WPF's own reader loads.</summary>
	[Theory]
	[InlineData("Hello <Run FontWeight='Bold'>World</Run>", "Hello World")]
	[InlineData("See <Hyperlink>this link</Hyperlink> now ", "See this link now")]
	[InlineData("\n  Hello\n  <Bold>big </Bold>\n  world\n", "Hello big world")]
	[InlineData("one <LineBreak/> two", "one|two")]
	[InlineData("w<Run>or</Run>d", "word")]
	[InlineData("<TextBlock.Foreground>Red</TextBlock.Foreground> Hello <!-- c --> <Run>World</Run>", "Hello World")]
	[InlineData("\n  <Run>one</Run>\n  <Run>two</Run>\n", "one two")]
	[InlineData("<Run>one</Run><Run>two</Run> <Bold>three</Bold>", "onetwo three")]
	[InlineData("<Run>one</Run>\n<!-- c -->\n<Run>two</Run>", "one two")]
	[InlineData("<Run>one</Run>\n<LineBreak/>\n<Run>two</Run>", "one|two")]
	[InlineData("<Bold>\n <Run>one</Run>\n <Run>two</Run>\n</Bold>", "one two")]
	[InlineData("<Run>one</Run> <Button/> <Button/>", "one ? ?")]
	[InlineData("<TextBlock.Inlines>\n <Run>one</Run>\n <Run>two</Run>\n</TextBlock.Inlines>", "one two")]
	public void SpacesBesideInlines_AreThoseOfTheProgram(string content, string expected) => RunSta(() => {
		var xaml = "<TextBlock xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" + content + "</TextBlock>";
		Assert.Equal(expected, TextOf((TextBlock)XamlReader.Parse(xaml)));
		Assert.Equal(expected, TextOf((TextBlock)XamlParser.Parse(new StringReader(xaml)).RootInstance));
	});

	static string TextOf(TextBlock block) => string.Concat(block.Inlines.Select(TextOf));

	static string TextOf(Inline inline) => inline switch {
		Run run => run.Text,
		LineBreak => "|",
		Span span => string.Concat(span.Inlines.Select(TextOf)),
		_ => "?"
	};
}
