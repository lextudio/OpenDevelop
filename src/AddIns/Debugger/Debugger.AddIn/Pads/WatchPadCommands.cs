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
			// The toolbar is hosted by the migrated WatchPadViewModel now (legacy Pad migration,
			// 2026-08-09), so the command Owner is the model, not the legacy WatchPad shim.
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

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(Run);

		static void Run()
		{
			var editor = SD.GetActiveViewContentService<ITextEditor>();
			if (editor == null) return;
			var pad = SD.Workbench.GetPad(typeof(WatchPad));
			if (pad == null) return;
			pad.BringPadToFront();
			((WatchPad)pad.PadContent).AddWatch(editor.SelectedText);
		}
	}
}
