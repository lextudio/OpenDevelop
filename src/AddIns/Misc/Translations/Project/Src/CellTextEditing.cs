using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.Translations;

/// <summary>
/// Edits the text of a template column as a DataGridTextColumn does: the box in its CellEditingTemplate gets the keyboard focus,
/// and typing on the selected cell starts the edit with what is typed. WPF does neither for a template column.
/// </summary>
static class CellTextEditing
{
	public static void Attach(DataGrid grid)
	{
		PendingEdits.SetKeepsCellOpen(grid, true);
		grid.PreparingCellForEdit += (_, e) => {
			if (Find(e.EditingElement) is { } box) Prepare(box, e.EditingEventArgs);
		};
		// WPF restores the text of its own text columns only; the box would write what was typed when it loses the focus.
		grid.CellEditEnding += (_, e) => {
			if (e.EditAction == DataGridEditAction.Cancel && Find(e.EditingElement) is { } box)
				BindingOperations.GetBindingExpression(box, TextBox.TextProperty)?.UpdateTarget();
		};
		grid.TextInput += (_, e) => {
			if (!e.Handled && e.Text.Any(c => !char.IsControl(c)) && CanBegin(grid, e.OriginalSource))
				e.Handled = grid.BeginEdit(e);
		};
		grid.PreviewKeyDown += (_, e) => {
			// Backspace empties the text. Not every system sends it as text; Windows sends none for a key that is handled here.
			if (e.Key == Key.Back && (e.KeyboardDevice.Modifiers & ~ModifierKeys.Shift) == 0 && CanBegin(grid, e.OriginalSource))
				e.Handled = grid.BeginEdit(e);
			// An input method begins with this key: the box must have the focus before it composes the first letter.
			if (e.Key == Key.ImeProcessed && CanBegin(grid, e.OriginalSource) && grid.BeginEdit(e))
				grid.Dispatcher.Invoke(() => { }, DispatcherPriority.Background); // the box meets the input method at this priority
		};
	}

	/// <summary>Writes the text of the cell that is being edited, for a save. The box stays, with its caret; an edit without a box ends.</summary>
	public static void Write(DataGrid grid)
	{
		var content = grid.CurrentCell is { IsValid: true, Column: { } column, Item: { } item } ? column.GetCellContent(item) : null;
		if (content?.Parent is DataGridCell { IsEditing: true } && Find(content) is { } box)
			BindingOperations.GetBindingExpression(box, TextBox.TextProperty)?.UpdateSource();
		else
			grid.CommitEdit(DataGridEditingUnit.Row, true);
	}

	/// <summary>The keyboard is on a cell of a column with an editing template, not in a control inside a cell.</summary>
	static bool CanBegin(DataGrid grid, object source)
		=> source is DataGridCell { IsEditing: false, IsReadOnly: false, Column: DataGridTemplateColumn { CellEditingTemplate: not null } } cell && grid.CurrentColumn == cell.Column;

	static void Prepare(TextBox box, RoutedEventArgs start)
	{
		box.Focus();
		if (start is TextCompositionEventArgs typed && !box.IsReadOnly) {
			box.Text = typed.Text;
			box.CaretIndex = box.Text.Length;
		} else if (start is KeyEventArgs { Key: Key.Back } && !box.IsReadOnly)
			box.Text = "";
		else if (start is KeyEventArgs { Key: Key.ImeProcessed })
			box.SelectAll(); // what is composed replaces the text, as typing does
		else {
			int index = start is MouseButtonEventArgs ? box.GetCharacterIndexFromPoint(Mouse.GetPosition(box), false) : -1;
			box.CaretIndex = index >= 0 ? index : box.Text.Length;
		}
	}

	static TextBox? Find(DependencyObject? element)
	{
		if (element is null or TextBox) return element as TextBox;
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
			if (Find(VisualTreeHelper.GetChild(element, i)) is { } box) return box;
		return null;
	}
}
