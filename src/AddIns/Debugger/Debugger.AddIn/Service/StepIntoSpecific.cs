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
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace Debugger.AddIn.Service
{
	/// <summary>
	/// Step Into Specific: when the current statement makes several calls, asks which one to step into. With one call, or an adapter that
	/// cannot list them, it steps into at once.
	/// </summary>
	[Contribution]
	public sealed class StepIntoSpecificCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.StepIntoSpecific}") {
			Placements = [
				CommandPlacement.KnownPlacements.DebugMenu.WithPriority(155),
				CommandPlacement.KnownPlacements.TextEditorContextMenu,
			],
			Icon = "Icons.16x16.Debug.StepInto",
			Order = 15,
			VisibleWhen = DebuggerExtension.Paused,
			Shortcut = new CommandShortcut(ModifierKey.Shift | ModifierKey.Alt, "F11"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(() => RunAsync().FireAndForget());

		static async Task RunAsync()
		{
			var external = ExternalDebugSessions.Current;
			if (ExternalDebugSessions.HandlesExecutionCommands(external, SD.Debugger.IsDebugging)) {
				if (external.IsPaused)
					external.StepInto();
				return;
			}
			if (SD.Debugger is not WindowsDebugger debugger || WindowsDebugger.CurrentSession is not { IsPaused: true } session)
				return;
			int stop = debugger.CurrentStopSequence;
			var targets = await debugger.GetStepInTargetsAsync().ConfigureAwait(true);
			if (targets == null || !IsStillAt(debugger, session, stop))
				return;
			switch (targets.Count) {
				case 0:
					debugger.StepInto();
					break;
				case 1:
					debugger.StepInto(targets[0]);
					break;
				default:
					StepIntoMenu.Show(targets, target => {
						if (IsStillAt(debugger, session, stop))
							debugger.StepInto(target);
					});
					break;
			}
		}

		/// <summary>Whether the program is still where the targets were read: they mean nothing once it has run.</summary>
		static bool IsStillAt(WindowsDebugger debugger, DapSession session, int stop)
			=> ReferenceEquals(WindowsDebugger.CurrentSession, session) && session.IsPaused && debugger.CurrentStopSequence == stop;
	}

	/// <summary>The list of calls Step Into Specific shows below the current statement.</summary>
	static class StepIntoMenu
	{
		/// <summary>The menu that is open now, for the DevFlow "od.debug.step-into-menu" test action: a menu is a window of its own, outside the main UI tree.</summary>
		internal static ContextMenu Current { get; private set; }

		public static void Show(IReadOnlyList<DapStepInTarget> targets, Action<DapStepInTarget> chosen)
		{
			var menu = new ContextMenu();
			foreach (var target in targets) {
				// Without the doubling, a single underscore would mark an access key.
				var item = new MenuItem { Header = target.Label.Replace("_", "__"), Tag = target };
				item.Click += (_, _) => chosen(target);
				menu.Items.Add(item);
			}
			menu.PlacementTarget = SD.Workbench.MainWindow;
			var frame = WindowsDebugger.CurrentStackFrame;
			var editor = SD.GetActiveViewContentService<ITextEditor>();
			if (frame != null && frame.Line > 0 && editor?.FileName != null && FileUtility.IsEqualFileName(editor.FileName, frame.FilePath)
				&& editor.GetService(typeof(IEditorUIService)) is IEditorUIService ui) {
				Point at = ui.GetScreenPosition(frame.Line, Math.Max(1, frame.Column));
				menu.Placement = PlacementMode.AbsolutePoint;
				menu.HorizontalOffset = at.X;
				menu.VerticalOffset = at.Y;
			} else {
				menu.Placement = PlacementMode.Center;
			}
			menu.Closed += delegate {
				if (Current == menu)
					Current = null;
			};
			Current = menu;
			menu.IsOpen = true;
			// So the arrow keys and Enter choose at once.
			(menu.Items[0] as MenuItem)?.Focus();
		}
	}
}
