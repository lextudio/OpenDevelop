// Copyright (c) 2025 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.GitAddIn.Repositories;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Editor;

namespace ICSharpCode.GitAddIn
{
	/// <summary>
	/// "Author, N days ago" lens (doc/technotes/openlens.md §10.4) on the types and members of a file in a Git working copy.
	/// A file's labels share one cached <c>git blame</c> of the whole file (<see cref="GitBlame"/>); a lens is still created
	/// only when its element is shown.
	/// </summary>
	[Contribution]
	public sealed class GitHistoryCodeLensProvider : ExtensionPart, ICodeLensProvider
	{
		public CodeLensProviderConfiguration CodeLensProviderConfiguration => new("Git history") {
			Priority = 4,
			CreateWhenVisible = true,
		};

		public Task<CodeLens> TryCreateCodeLensAsync(CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken cancellationToken)
		{
			bool hasHistory = IsHistoryKind(codeElement.Kind) && Git.IsInWorkingCopy(codeElementContext.Document.FilePath);
			return Task.FromResult<CodeLens>(hasHistory ? new GitHistoryCodeLens() : null);
		}

		internal static bool IsHistoryKind(CodeElementKind kind)
			=> kind == CodeElementKind.KnownValues.Type || kind == CodeElementKind.KnownValues.Method
				|| kind == CodeElementKind.KnownValues.Constructor || kind == CodeElementKind.KnownValues.Property
				|| kind == CodeElementKind.KnownValues.Indexer || kind == CodeElementKind.KnownValues.Event;

		sealed class GitHistoryCodeLens : InvokableCodeLens
		{
			public override async Task<CodeLensLabel> GetLabelAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken)
			{
				int line = codeElementContext.Document.GetLineNumberFromPosition(codeElementContext.Range.Start) + 1;
				var blame = await GitBlame.GetLastEditAsync(codeElementContext.Document.FilePath, line, cancellationToken).ConfigureAwait(false);
				if (blame == null)
					return new CodeLensLabel { Text = Texts.L("Blame.NoHistory") };
				return new CodeLensLabel {
					Text = blame.IsUncommitted ? Texts.L("Blame.Uncommitted") : blame.Author + ", " + Texts.Ago(blame.AuthorTime, DateTimeOffset.Now),
					Tooltip = blame.Summary,
				};
			}

			public override Task ExecuteAsync(CodeElementContext codeElementContext, IClientContext clientContext, CancellationToken cancellationToken)
			{
				// Starts git in the background and writes to the Git output channel; no thread of its own needed.
				GitGuiWrapper.Log(codeElementContext.Document.FilePath, null);
				return Task.CompletedTask;
			}
		}
	}
}
