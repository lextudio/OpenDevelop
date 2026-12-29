// Copyright (c) LeXtudio. Licensed under the MIT license.

using System.Reflection;
using ICSharpCode.AvalonEdit.AddIn;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The class and method icons in the margin stand on the lines of the text they were asked for.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class IconBarOutlineTests : IDisposable
{
	public IconBarOutlineTests()
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IMessageLoop), DispatchProxy.Create<IMessageLoop, RunsAtOnce>());
	}

	/// <summary>A message loop that runs what it is given at once.</summary>
	public class RunsAtOnce : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			(args?.FirstOrDefault() as Action)?.Invoke();
			Type type = targetMethod!.ReturnType;
			return type == typeof(Task) ? Task.CompletedTask : type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);
		}
	}

	public void Dispose() => SD.TearDownForUnitTests();

	static DocumentOutlineNode ClassOnLine(int line)
	{
		var span = new TextSpan(new TextPosition(line, 1), new TextPosition(line, 8));
		return new DocumentOutlineNode("A", "Class", span, Array.Empty<DocumentOutlineNode>());
	}

	[UIFact]
	public async Task AnAnswerForAnOlderTextIsNotShown()
	{
		var service = new FakeLanguageService { Outline = [ClassOnLine(1)] };
		var registry = new LanguageServiceRegistry();
		using var registration = registry.RegisterExtension(".cs", service);
		SD.Services.AddService(typeof(LanguageServiceRegistry), registry);
		var file = FileName.Create("/tmp/A.cs");
		var document = new TextDocument("class A { }\n");
		var icons = new IconBarManager();

		await icons.UpdateLanguageServiceBookmarksAsync(file, document);
		Assert.Equal(1, Assert.Single(icons.Bookmarks).LineNumber);

		service.Outline = [ClassOnLine(2)];
		service.BeforeOutline = () => document.Insert(0, "\n");
		await icons.UpdateLanguageServiceBookmarksAsync(file, document);
		Assert.Equal(1, Assert.Single(icons.Bookmarks).LineNumber);

		service.BeforeOutline = null;
				await icons.UpdateLanguageServiceBookmarksAsync(file, document);
		Assert.Equal(2, Assert.Single(icons.Bookmarks).LineNumber);
	}
}
