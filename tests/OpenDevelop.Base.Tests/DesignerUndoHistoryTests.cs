using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.AddIn;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A designer beside the code takes the text over and hands it back each time the user goes from one to the other.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class DesignerUndoHistoryTests : IDisposable
{
	readonly string path = Path.Combine(Path.GetTempPath(), "od-undo-" + Guid.NewGuid().ToString("N") + ".cs");

	public DesignerUndoHistoryTests()
	{
		SD.InitializeForUnitTests();
		SD.Services.RemoveService(typeof(IAddInTree));
		SD.Services.AddService(typeof(IAddInTree), DispatchProxy.Create<IAddInTree, Nothing>());
		((SharpDevelopServiceContainer)SD.Services).AddFallbackProvider(new Silent());
	}

	public void Dispose()
	{
		SD.TearDownForUnitTests();
		File.Delete(path);
	}

	/// <summary>The parser, the bookmarks, the status bar and so on: they are there, and know of nothing.</summary>
	sealed class Silent : IServiceProvider
	{
		public object? GetService(Type type) => type.IsInterface && type.Namespace?.StartsWith("ICSharpCode.SharpDevelop", StringComparison.Ordinal) == true
			? DispatchProxy.Create(type, typeof(Nothing)) : null;
	}

	public class Nothing : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? method, object?[]? args)
		{
			var type = method!.ReturnType;
			if (type == typeof(void)) return null;
			if (type == typeof(Encoding)) return Encoding.UTF8;
			if (type == typeof(Task)) return Task.CompletedTask;
			// A file type that is known: IconService, which is asked otherwise, needs the real add-in tree.
			if (type.IsAssignableFrom(typeof(FileFilterDescriptor[])) && type != typeof(object))
				return new[] { new FileFilterDescriptor { Extensions = "*.cs" } };
			if (type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type))
				return Array.CreateInstance(type.GetGenericArguments()[0], 0);
			if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>)) {
				var result = type.GetGenericArguments()[0];
				return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(result).Invoke(null, new[] { result.IsValueType ? Activator.CreateInstance(result) : null });
			}
			// The language of the file, how it is formatted, how its brackets are found.
			if (type.IsInterface && type.Assembly == typeof(ILanguageBinding).Assembly)
				return DispatchProxy.Create(type, typeof(Nothing));
			return type.IsValueType ? Activator.CreateInstance(type) : null;
		}
	}

	sealed class Design : AbstractViewContent
	{
		public string Text = "";
		public override object Control => null!;
		public override void Load(OpenedFile file, Stream stream) => Text = new StreamReader(stream).ReadToEnd();
		public override void Save(OpenedFile file, Stream stream) => stream.Write(Encoding.UTF8.GetBytes(Text));
	}

	[UIFact]
	public void WhatWasTyped_CanBeUndone_AfterTheDesignerWasShown()
	{
		const string saved = "class Form1\n{\n}\n", typed = "// typed\n" + saved;
		File.WriteAllText(path, saved);
		var file = new SimpleOpenedFile(path);
		var code = new AvalonEditViewContent(file);
		try {
			var document = code.GetRequiredService<ITextEditor>().Document;
			var undo = ((CodeEditor)code.Control).Document.UndoStack;
			Assert.False(undo.CanUndo); // Undo does not empty a file that was only opened.
			document.Insert(0, "// typed\n");
			var design = new Design();

			// A double click on a control whose handler exists: the designer changes nothing and shows the code.
			file.SwitchedToView(design);
			file.SwitchedToView(code);
			Assert.True(file.IsDirty);
			Assert.True(undo.CanUndo);

			// One that has none yet.
			file.SwitchedToView(design);
			Assert.Equal(typed, design.Text);
			design.Text = typed.Replace("}", "\tvoid button1_Click() { }\n}");
			file.SwitchedToView(code);
			Assert.Equal(design.Text, document.Text);
			file.SwitchedToView(design);
			file.SwitchedToView(code);

			undo.Undo();
			Assert.Equal(typed, document.Text);
			Assert.True(file.IsDirty);
			undo.Undo();
			Assert.Equal(saved, document.Text);
			Assert.False(file.IsDirty);
			Assert.False(undo.CanUndo);

			// Another program changed the file: a new history, as before.
			document.Insert(0, "// typed\n");
			File.WriteAllText(path, typed + "// more\n");
			file.ReloadFromDisk();
			Assert.False(undo.CanUndo);
			Assert.False(file.IsDirty);
		} finally {
			code.Dispose();
		}
	}
}
