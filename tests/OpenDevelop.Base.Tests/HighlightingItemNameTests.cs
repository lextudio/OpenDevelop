using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using ICSharpCode.AvalonEdit.AddIn.Options;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Every item of Tools > Options > Text Editor > Highlighting has a text; the key is made from the name the colors are saved under.</summary>
public sealed class HighlightingItemNameTests
{
	[Fact]
	public void EveryItem_HasAText()
	{
		string root = ProductCopyrightTests.RepositoryRoot(), editor = Path.Combine(root, "src", "AddIns", "DisplayBindings", "AvalonEdit.AddIn"), project = Path.Combine(root, "src", "Main", "Base", "Project");
		string page = File.ReadAllText(Path.Combine(editor, "Src", "Options", "HighlightingOptions.xaml.cs"));
		string constants = page + string.Concat(new[] {
			Path.Combine(editor, "Src", "BracketHighlightRenderer.cs"), Path.Combine(editor, "Src", "SyntaxHighlighting", "CustomizingHighlighter.cs"),
			Path.Combine(project, "Editor", "Bookmarks", "BookmarkBase.cs"), Path.Combine(project, "Src", "Services", "Tasks", "ErrorPainter.cs"),
		}.Select(File.ReadAllText));
		string[] names = Regex.Matches(page, @"new SimpleHighlightingItem\(\s*(?:\w+\.)?(\w+),").Select(m => Regex.Match(constants, "const string " + m.Groups[1].Value + " = \"([^\"]+)\"").Groups[1].Value).ToArray();
		Assert.Equal(16, names.Length);

		var texts = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(editor, ".vsextension", "string-resources.json")))!;
		Assert.All(names, name => Assert.Equal(name, texts[SimpleHighlightingItem.ResourceKey(name)]));
	}
}
