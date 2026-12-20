// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.ToolWindows;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using Debugger.AddIn.Pads;
using Debugger.AddIn.Pads.Controls;
using Debugger.AddIn.TreeModel;
using ICSharpCode.Core;
using ICSharpCode.Core.WinForms;
using ICSharpCode.SharpDevelop.Gui.Pads;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;

namespace Debugger.AddIn
{
	[Contribution]
	public sealed class AddWatchCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.Watch.AddWatch}") {
			Placements = [DebuggerExtension.WatchToolBar],
			Icon = "Icons.16x16.WatchAdd",
			Order = 10,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			object owner = SDExtensibilityHost.CallerOf(context);
			return DebuggerExtension.OnMainThread(() => Run(owner));
		}

		static void Run(object owner)
		{
			if (owner is WatchPadViewModel) {
				WatchPadViewModel pad = (WatchPadViewModel)owner;
				pad.AddWatch(focus: true);
			}
		}
	}
	
	[Contribution]
	public sealed class RemoveWatchCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.Watch.RemoveWatch}") {
			Placements = [DebuggerExtension.WatchToolBar],
			Icon = "Icons.16x16.WatchDelete",
			Order = 20,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			object owner = SDExtensibilityHost.CallerOf(context);
			return DebuggerExtension.OnMainThread(() => Run(owner));
		}

		static void Run(object owner)
		{
			if (owner is WatchPadViewModel) {
				WatchPadViewModel pad = (WatchPadViewModel)owner;
				pad.Items.Remove(pad.Tree.SelectedItem as SharpTreeNodeAdapter);
				WindowsDebugger.RefreshPads();
			}
		}
	}
	
	[Contribution]
	public sealed class ClearWatchesCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.Watch.RemoveAll}") {
			Placements = [DebuggerExtension.WatchToolBar],
			Icon = "Icons.16x16.WatchesDelete",
			Order = 30,
			SeparatorBefore = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			object owner = SDExtensibilityHost.CallerOf(context);
			return DebuggerExtension.OnMainThread(() => Run(owner));
		}

		static void Run(object owner)
		{
			if (owner is WatchPadViewModel) {
				WatchPadViewModel pad = (WatchPadViewModel)owner;
				pad.Items.Clear();
			}
		}
	}

	/// <summary>
	/// Debug &gt; QuickWatch (Shift+F9): evaluates the editor's selection, or the word at the caret, in a window of its own.
	/// </summary>
	[Contribution]
	public sealed class QuickWatchCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.QuickWatch}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu, CommandPlacement.KnownPlacements.TextEditorContextMenu],
			Icon = "Icons.16x16.WatchAdd",
			Order = 29,
			VisibleWhen = DebuggerExtension.Debugging,
			EnabledWhen = DebuggerExtension.Paused,
			Shortcut = new CommandShortcut(ModifierKey.Shift, "F9"),
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var view = await Extensibility.Editor().GetActiveTextViewAsync(context, cancellationToken);
			string expression = view == null ? string.Empty : ExpressionAt(view);
			await DebuggerExtension.OnMainThread(() => QuickWatchWindow.Open(expression));
		}

		/// <summary>The view's selected text, or else the identifier at its caret (dots included, so <c>a.b</c> stays whole).</summary>
		internal static string ExpressionAt(TextViewSnapshot view)
		{
			if (!view.Selection.IsEmpty)
				return view.Selection.GetText(view.Document).Trim();
			string text = view.Document.Text;
			static bool IsPart(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '@';
			int start = view.CaretOffset, end = view.CaretOffset;
			while (start > 0 && IsPart(text[start - 1]))
				start--;
			while (end < text.Length && IsPart(text[end]))
				end++;
			return text.Substring(start, end - start).Trim('.');
		}
	}

	/// <summary>Debug &gt; Add Watch Expression: adds the editor's selected text to the Watch pad.</summary>
	[Contribution]
	public sealed class AddWatchExpressionCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.AddWatchExpression}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu],
			Icon = "Icons.16x16.WatchAdd",
			Order = 30,
			EnabledWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.IsTextSelected, "^true$"),
			Shortcut = new CommandShortcut(ModifierKey.Control, "F7"),
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var view = await Extensibility.Editor().GetActiveTextViewAsync(context, cancellationToken);
			if (view == null) return;
			string expression = view.Selection.GetText(view.Document);
			await Extensibility.Shell().ShowToolWindowAsync<WatchPad>(activate: true, cancellationToken);
			await DebuggerExtension.OnMainThread(() => WatchPadViewModel.Instance.AddWatch(expression));
		}
	}
}
