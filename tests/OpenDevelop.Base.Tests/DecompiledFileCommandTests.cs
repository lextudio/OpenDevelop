// Copyright (c) LeXtudio. Licensed under the MIT license.

using System.IO;
using System.Reflection;
using System.Windows;
using ICSharpCode.AvalonEdit.AddIn.Commands;
using ICSharpCode.AvalonEdit.AddIn.ContextActions;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.Commands;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.LanguageServices;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Decompiled code is only there to read: no command offers to change it. Find References shows its lines.</summary>
public sealed class DecompiledFileCommandTests
{
	static bool ChangesText(Type type) => (bool)typeof(MainThreadCommand).GetProperty("ChangesText", BindingFlags.Instance | BindingFlags.NonPublic)!
		.GetValue(Activator.CreateInstance(type))!;

	[Fact]
	public void ACommandThatChangesTheText_IsDisabledInDecompiledCode()
	{
		var types = typeof(MainThreadCommand).Assembly.GetTypes()
			.Where(t => t.IsSubclassOf(typeof(MainThreadCommand)) && t is { IsAbstract: false, ContainsGenericParameters: false } && t.GetConstructor(Type.EmptyTypes) != null)
			.Where(ChangesText).Concat([typeof(SortSelectionCommand), typeof(SurroundWithCommand), typeof(ClipboardRing)]).ToArray();
		Assert.Contains(typeof(RenameSymbolCommand), types);
		Assert.True(types.Length >= 13, string.Join(", ", types.Select(t => t.Name)));
		foreach (var type in types) {
			var enabledWhen = ((Command)Activator.CreateInstance(type)!).CommandConfiguration.EnabledWhen;
			Assert.True(enabledWhen != null, type.Name);
			Assert.True(Holds(enabledWhen!, "clean"), type.Name);
			Assert.True(Holds(enabledWhen!, "dirty"), type.Name);
			Assert.False(Holds(enabledWhen!, "decompiled"), type.Name);
			Assert.False(Holds(enabledWhen!, "viewonly;decompiled"), type.Name);
		}
	}

	/// <summary>As the counts above a member ask for it: the open file may hold text that is not saved.</summary>
	[Fact]
	public void AReferenceInTheOpenFile_HasTheTextOfTheEditor()
	{
		string file = Path.GetTempFileName();
		try {
			File.WriteAllText(file, "saved");
			var target = new NavigationTarget(file, new TextPosition(1, 1), new TextSpan(new TextPosition(1, 1), new TextPosition(1, 4)));
			Assert.Equal("Run();", FindReferencesCommand.ToSearchResultMatch(target, FileName.Create(file), () => "Run();").DisplayText.Text);
			Assert.Equal("saved", FindReferencesCommand.ToSearchResultMatch(target, FileName.Create(file + ".other"), () => "Run();").DisplayText.Text);
		} finally {
			File.Delete(file);
		}
	}

	/// <summary>In a C# editor whose document has <paramref name="state"/>; every other key is true.</summary>
	static bool Holds(ActivationConstraint c, string state) => c.Key != null
		? ExtensionClientContextConditionEvaluator.Matches(c.Key, c.Pattern!, key => key == ShellContextKey.ActiveDocumentState.Name ? state : "true")
		: c.Kind switch {
			ActivationConstraintKind.And => c.Operands.All(o => Holds(o, state)),
			ActivationConstraintKind.Or => c.Operands.Any(o => Holds(o, state)),
			_ => !Holds(c.Operands.Single(), state),
		};

	[Theory]
	[InlineData("class A {\r\n\tvoid Run() { }\r\n}", 2, 7, 10, "\tvoid Run() { }", 6, 9)]
	[InlineData("Run();", 1, 1, 4, "Run();", 0, 3)]
	[InlineData("a\nRun", 2, 1, 4, "Run", 0, 3)]
	[InlineData("a\n\nb", 2, 1, 1, "", 0, 0)]
	public void AReferenceHasTheTextOfItsLine(string text, int line, int from, int to, string expected, int boldFrom, int boldTo)
	{
		string file = Path.GetTempFileName();
		try {
			File.WriteAllText(file, text);
			var editor = FileChangeWatcherTests.Answering<ITextEditor>.Create((name, _) => name == "get_FileName" ? FileName.Create(file + ".other") : null);
			var target = new NavigationTarget(file, new TextPosition(line, from), new TextSpan(new TextPosition(line, from), new TextPosition(line, to)));
			var match = FindReferencesCommand.ToSearchResultMatch(target, editor);
			Assert.Equal(new TextLocation(line, from), match.StartLocation);
			Assert.Equal(expected, match.DisplayText.Text);
			var model = match.DisplayText.ToRichTextModel();
			for (int i = 0; i < expected.Length; i++)
				Assert.Equal(i >= boldFrom && i < boldTo, model.GetHighlightingAt(i).FontWeight == FontWeights.Bold);
		} finally {
			File.Delete(file);
		}
	}
}
