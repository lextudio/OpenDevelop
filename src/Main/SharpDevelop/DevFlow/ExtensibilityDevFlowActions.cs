// Copyright (c) AlphaSierraPapa for the SharpDevelop Team (for details please see \doc\copyright.txt)
// This code is distributed under the GNU LGPL (for details please see \doc\license.txt)

using System;
using System.Linq;
using System.Text.Json;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;
using Microsoft.VisualStudio.Threading;

namespace ICSharpCode.SharpDevelop.DevFlow
{
	[DevFlowUIThread]
	public static class ExtensibilityDevFlowActions
	{
		[DevFlowAction("od.menu.invoke-path", Description = "Run the MenuItem with this id under this AddInTree path through the menu's own command creation (CommandWrapper, including the OpenDevelop.Extensibility hook). An extension command is awaited to completion with JoinableTaskFactory.Run; a legacy command is executed. Returns the kind and type of the command that ran, or ran=false with the failed condition action (Disable, Exclude) when the codon's conditions fail")]
		public static string InvokeMenuItem(string path, string id)
		{
			try {
				Codon codon = SD.AddInTree.GetTreeNode(path, throwOnNotFound: false)?.Codons.FirstOrDefault(c => c.Id == id);
				if (codon == null)
					return JsonSerializer.Serialize(new { success = false, error = "No codon '" + id + "' under " + path });
				// The codon's own conditions (for an extension command, its generated EnabledWhen/VisibleWhen) decide as
				// they do for the menu: a failed condition means the item is disabled or hidden, and nothing runs.
				ConditionFailedAction failed = Condition.GetFailedAction(codon.Conditions, null);
				if (failed != ConditionFailedAction.Nothing)
					return JsonSerializer.Serialize(new { success = true, ran = false, failedAction = failed.ToString() });
				System.Windows.Input.ICommand command = CommandWrapper.CreateLazyCommand(codon, codon.Conditions);
				if (CommandWrapper.Unwrap(command) is ExtensionCommandAdapter adapter) {
					SD.JoinableTaskFactory.Run(() => adapter.ExecuteAsync());
					return JsonSerializer.Serialize(new { success = true, ran = true, kind = "extension", type = adapter.CommandType.FullName, hosting = adapter.IsOutOfProcess ? "out-of-process" : "in-process" });
				}
				command.Execute(null);
				return JsonSerializer.Serialize(new { success = true, ran = true, kind = "legacy", type = CommandWrapper.Unwrap(command)?.GetType().FullName });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		static System.Windows.FrameworkElement ToolWindowElement(string toolWindowType, string elementName, out ExtensionToolWindowPad pad)
		{
			PadDescriptor descriptor = SD.Workbench.GetPad(toolWindowType) ?? throw new ArgumentException("No pad " + toolWindowType);
			pad = descriptor.PadContent as ExtensionToolWindowPad ?? throw new InvalidOperationException(toolWindowType + " is not shown as an extension tool window.");
			// The content loads asynchronously and its creation may need the main thread (the add-in host calls back into
			// the IDE), so never block on it here: report "still loading" and let the caller ask again.
			if (!pad.Loaded.IsCompleted)
				throw new InvalidOperationException(toolWindowType + " is still loading.");
			if (pad.Root == null)
				throw new InvalidOperationException(toolWindowType + " did not render.");
			return pad.Root.FindName(elementName) as System.Windows.FrameworkElement
				?? throw new ArgumentException("No element named " + elementName + " in " + toolWindowType);
		}

		[DevFlowAction("od.extension-tool-window.read", Description = "Read the text of the element with this x:Name in a shown OpenDevelop.Extensibility tool window (TextBlock/TextBox text, an ItemsControl's items joined with |, otherwise the content as a string), failing while the content is still loading; also reports whether the pad is floating and how often its content was created again after its add-in host process ended")]
		public static string ReadToolWindowElement(string toolWindowType, string elementName)
		{
			try {
				var element = ToolWindowElement(toolWindowType, elementName, out var pad);
				string text = element switch {
					System.Windows.Controls.TextBlock block => block.Text,
					System.Windows.Controls.TextBox box => box.Text,
					System.Windows.Controls.ContentControl content => content.Content?.ToString(),
					System.Windows.Controls.ItemsControl items => string.Join("|", items.Items.Cast<object>()),
					_ => null,
				};
				// The layout's own state: the pad's anchorable is in a floating window.
				bool? floating = ((SD.Workbench as Workbench.WpfWorkbench)?.WorkbenchLayout as Workbench.AvalonDockLayout)?.IsPadFloating(SD.Workbench.GetPad(toolWindowType));
				return JsonSerializer.Serialize(new { success = true, text, floating = floating == true, restarts = pad.Restarts });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.extension-tool-window.click", Description = "Execute the Command of the button with this x:Name in a shown OpenDevelop.Extensibility tool window, as a click would; returns once it is started")]
		public static string ClickToolWindowElement(string toolWindowType, string elementName)
		{
			try {
				var button = ToolWindowElement(toolWindowType, elementName, out _) as System.Windows.Controls.Primitives.ButtonBase
					?? throw new ArgumentException(elementName + " is not a button.");
				if (button.Command == null || !button.Command.CanExecute(button.CommandParameter))
					return JsonSerializer.Serialize(new { success = true, executed = false });
				button.Command.Execute(button.CommandParameter);
				return JsonSerializer.Serialize(new { success = true, executed = true });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.extension-tool-window.set-text", Description = "Set the text of the TextBox with this x:Name in a shown OpenDevelop.Extensibility tool window, as typing would")]
		public static string SetToolWindowText(string toolWindowType, string elementName, string text)
		{
			try {
				var box = ToolWindowElement(toolWindowType, elementName, out _) as System.Windows.Controls.TextBox
					?? throw new ArgumentException(elementName + " is not a TextBox.");
				box.Text = text;
				return JsonSerializer.Serialize(new { success = true });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}
	}
}
