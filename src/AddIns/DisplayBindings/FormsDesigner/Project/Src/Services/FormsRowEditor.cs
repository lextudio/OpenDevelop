using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using OpenDevelop.Extensibility;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>What the rows of the Properties pad with a "\u2026" button and a dialog have in common.</summary>
	static class FormsRowEditor
	{
		internal const string ButtonName = "EditInDialogButton";
		/// <summary>Fills in the dialog instead of showing it, for the DevFlow action; false cancels.</summary>
		internal static Func<Window, bool> TestDialog;
		/// <summary>The edit that the last click started; it ends when the design host has answered.</summary>
		internal static Task LastEdit = Task.CompletedTask;

		public static FrameworkElement Create(FrameworkElement value, Func<Window, Task> edit)
		{
			var panel = new DockPanel { LastChildFill = true };
			var button = new Button { Name = ButtonName, Content = "\u2026", MinWidth = 22, Padding = new Thickness(3, 0, 3, 0) };
			button.Click += (_, _) => Run(edit, Window.GetWindow(button));
			DockPanel.SetDock(button, Dock.Right);
			panel.Children.Add(button);
			panel.Children.Add(value);
			return panel;
		}

		/// <summary>Starts an edit, and shows the message of one that fails.</summary>
		public static void Run(Func<Window, Task> edit, Window owner) => LastEdit = EditAsync(edit, owner);

		static async Task EditAsync(Func<Window, Task> edit, Window owner)
		{
			var test = TestDialog != null;
			try {
				await edit(owner);
			} catch (Exception exception) when (!test) {
				AddInLog.Log.Error("Forms designer: the edit of a property failed", exception);
				SD.MessageService.ShowError(exception.Message);
			}
		}

		public static bool Show(Window dialog, Window owner)
		{
			if (TestDialog != null) return TestDialog(dialog);
			dialog.Owner = DialogOwner.ActiveOr(owner);
			dialog.Loaded += (_, _) => {
				if (dialog.IsKeyboardFocused || !dialog.IsKeyboardFocusWithin) dialog.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
			};
			return dialog.ShowDialog() == true;
		}

		/// <summary>The content with the buttons below it, which Tab reaches last.</summary>
		public static FrameworkElement Body(FrameworkElement content, FrameworkElement footer)
		{
			Grid.SetRow(footer, 1);
			return new Grid {
				Margin = new Thickness(10),
				RowDefinitions = { new RowDefinition(), new RowDefinition { Height = GridLength.Auto } },
				Children = { content, footer }
			};
		}

		public static FrameworkElement Footer(Window dialog, out Button ok)
		{
			ok = new Button { Content = DesignerText.Get("Global.OKButtonText", "OK"), IsDefault = true, MinWidth = 75, Margin = new Thickness(0, 0, 6, 0) };
			ok.Click += (_, _) => dialog.DialogResult = true;
			var cancel = new Button { Content = DesignerText.Get("Global.CancelButtonText", "Cancel"), IsCancel = true, MinWidth = 75 };
			return new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0), Children = { ok, cancel } };
		}
	}
}
