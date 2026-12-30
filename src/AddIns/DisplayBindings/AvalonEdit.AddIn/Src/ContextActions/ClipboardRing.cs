// Copyright (c) AlphaSierraPapa for the SharpDevelop Team (for details please see \doc\copyright.txt)
// This code is distributed under the GNU LGPL (for details please see \doc\license.txt)

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.ContextActions;
using ICSharpCode.SharpDevelop.Refactoring;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.AvalonEdit.AddIn.ContextActions
{
	// Never actually used its resolved symbol - just needed an editor - so this is a plain
	// Command now instead of a ResolveResultMenuCommand (see doc/technotes/csharp-roslyn.md).
	[Contribution]
	public sealed class ClipboardRing : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:SharpDevelop.Refactoring.ClipboardRingCommand}") {
			Placements = [CommandPlacement.KnownPlacements.EditInsertMenu],
			SeparatorBefore = true,
			EnabledWhen = AvalonEditExtension.EditorWriteable,
			Shortcut = new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "V"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> AvalonEditExtension.OnMainThread(Run);

		void Run()
		{
			ITextEditor editor = SD.GetActiveViewContentService<ITextEditor>();
			if(editor == null)
				return;
			
			EditorRefactoringContext context = new EditorRefactoringContext(editor);
			MakePopupWithClipboardOptions(context).OpenAtCaretAndFocus();
		}
		
		static ContextActionsPopup MakePopupWithClipboardOptions(EditorRefactoringContext context)
		{
			var popupViewModel = new ContextActionsPopupViewModel();
			var actions = BuildClipboardRingData(context);
			
			string labelSource = "${res:SharpDevelop.SideBar.ClipboardRing}";
			if (actions == null || actions.Count == 0) 
				labelSource = "${res:SharpDevelop.Refactoring.ClipboardRingEmpty}";
			
			popupViewModel.Title = MenuService.ConvertLabel(StringParser.Parse(labelSource));
			popupViewModel.Actions = actions;
			return new ClipboardRingPopup { Actions = popupViewModel };
		}
		
		static ObservableCollection<ContextActionViewModel> BuildClipboardRingData(EditorRefactoringContext context)
		{
			var clipboardRingItems = ClipboardRingService.GetClipboardRingItems();
			
			var list = new ObservableCollection<ContextActionViewModel>();
			foreach (var item in clipboardRingItems) {
				list.Add(new ContextActionViewModel(new ClipboardRingAction(item), context));
			}
			
			return list;
		}
	}
}
