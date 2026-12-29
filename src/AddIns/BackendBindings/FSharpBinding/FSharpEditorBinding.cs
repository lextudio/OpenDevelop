// Copyright (c) LeXtudio. Licensed under the MIT license.

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;
using ICSharpCode.TypeSystem;

using OpenDevelop.Extensibility;

namespace FSharpBinding
{
	/// <summary>The editor's rules for F#. Completion comes from the language server, not from here.</summary>
	public sealed class FSharpEditorBinding : DefaultLanguageBinding
	{
		[Contribution]
		public static HostContribution Language { get; } = HostContribution.LanguageBinding(typeof(FSharpEditorBinding), ".fs", ".fsi", ".fsx");

		public FSharpEditorBinding()
		{
			container.AddService(typeof(IFormattingStrategy), new FSharpFormattingStrategy());
		}

		public override ICodeCompletionBinding CreateCompletionBinding(string expressionToComplete, ICodeContext context) => null;
	}
}
