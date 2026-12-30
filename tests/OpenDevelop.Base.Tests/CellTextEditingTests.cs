using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.Translations;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The translation list edits its cells from the keyboard as a text column does.</summary>
public sealed class CellTextEditingTests
{
	[Fact]
	public void A_cell_is_edited_from_the_keyboard()
		=> WpfTestChild.Run("-method", "*CellTextEditingChildTests.A_cell_is_edited_from_the_keyboard");
}

public sealed class CellTextEditingChildTests
{
	public sealed class Row
	{
		public string Translation { get; set; } = "old text";
		public bool IsReadOnly { get; init; }
	}

	const string Xaml = """
		<DataGrid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" AutoGenerateColumns="False" CanUserAddRows="False">
		  <DataGrid.Columns>
		    <DataGridTemplateColumn Header="Translation" Width="200">
		      <DataGridTemplateColumn.CellTemplate><DataTemplate><TextBlock Text="{Binding Translation, Mode=OneWay}" /></DataTemplate></DataGridTemplateColumn.CellTemplate>
		      <DataGridTemplateColumn.CellEditingTemplate>
		        <DataTemplate><TextBox Text="{Binding Translation, UpdateSourceTrigger=LostFocus}" AcceptsReturn="True" IsReadOnly="{Binding IsReadOnly, Mode=OneWay}" /></DataTemplate>
		      </DataGridTemplateColumn.CellEditingTemplate>
		    </DataGridTemplateColumn>
		  </DataGrid.Columns>
		</DataGrid>
		""";

	[UIFact]
	public void A_cell_is_edited_from_the_keyboard()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by CellTextEditingTests in a fresh process.");
		var grid = (DataGrid)XamlReader.Parse(Xaml);
		CellTextEditing.Attach(grid);
		var rows = new[] { new Row(), new Row { IsReadOnly = true } };
		grid.ItemsSource = rows;
		var window = new WalkthroughViewChildTests.NoWindow { RootVisual = grid };
		try {
			Layout(grid);

			// F2: the caret is behind the text, which stays.
			DataGridCell cell = Select(grid, 0);
			Assert.True(grid.BeginEdit());
			TextBox box = Box(grid, cell);
			Assert.Equal(("old text", 8, 0), (box.Text, box.CaretIndex, box.SelectionLength));

			// Typing replaces the text, Escape brings it back.
			Assert.True(grid.CancelEdit(DataGridEditingUnit.Cell));
			LeaveBox(grid);
			Assert.True(Type(cell, "é"));
			box = Box(grid, cell);
			Assert.Equal(("é", 1), (box.Text, box.CaretIndex));
			Assert.True(grid.CancelEdit(DataGridEditingUnit.Cell));
			LeaveBox(grid);
			Assert.Equal("old text", rows[0].Translation);

			// Backspace empties the text, once: the text event of the key starts nothing. Escape brings the text back.
			Assert.False(Type(cell, "\b"));
			Assert.False(cell.IsEditing);
			Assert.True(Press(window, cell, Key.Back));
			Assert.Equal("", Box(grid, cell).Text);
			Assert.True(grid.CancelEdit(DataGridEditingUnit.Cell));
			LeaveBox(grid);
			Assert.Equal("old text", rows[0].Translation);

			// Several letters of an input method arrive at once; what Escape or Enter send as text starts nothing.
			Assert.False(Type(cell, "\u001b"));
			Assert.False(cell.IsEditing);
			Assert.True(Type(cell, "你好"));
			box = Box(grid, cell);
			Assert.Equal("你好", box.Text);
			LeaveBox(grid);
			Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, true));
			Assert.Equal("你好", rows[0].Translation);

			// A save writes the text and leaves the cell open, with the caret where it was.
			cell = Select(grid, 0);
			Assert.True(grid.BeginEdit());
			box = Box(grid, cell);
			box.Text = "saved text";
			box.CaretIndex = 5;
			Assert.Null(PendingEdits.Finish([new GridView(grid)]));
			Assert.Equal("saved text", rows[0].Translation);
			Assert.Same(box, Box(grid, cell));
			Assert.Equal(("saved text", 5), (box.Text, box.CaretIndex));
			box.Text = "saved again";
			box.CaretIndex = 3;
			CellTextEditing.Write(grid);
			Assert.Equal("saved again", rows[0].Translation);
			Assert.Same(box, Box(grid, cell));
			Assert.Equal(3, box.CaretIndex);
			LeaveBox(grid);
			Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, true));

			// A row that cannot be translated keeps its text.
			cell = Select(grid, 1);
			Type(cell, "x");
			Assert.Equal("old text", Box(grid, cell).Text);
			Assert.True(grid.CancelEdit());
			LeaveBox(grid);
			Press(window, cell, Key.Back);
			Assert.Equal("old text", Box(grid, cell).Text);

			// Another table still ends the edit of the row.
			PendingEdits.SetKeepsCellOpen(grid, false);
			Assert.Null(PendingEdits.Finish([new GridView(grid)]));
			Assert.False(cell.IsEditing);
		} finally {
			window.RootVisual = null;
		}
	}

	sealed class GridView(DataGrid grid) : AbstractViewContent
	{
		public override object Control => grid;
	}

	static DataGridCell Select(DataGrid grid, int row)
	{
		grid.CurrentCell = new DataGridCellInfo(grid.Items[row], grid.Columns[0]);
		Layout(grid);
		return WalkthroughViewChildTests.All<DataGridCell>(grid).Single(c => c.DataContext == grid.Items[row]);
	}

	static bool Type(DataGridCell cell, string text)
	{
		var e = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, cell, text)) { RoutedEvent = UIElement.TextInputEvent };
		cell.RaiseEvent(e);
		return e.Handled;
	}

	static bool Press(PresentationSource source, DataGridCell cell, Key key)
	{
		var e = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent };
		cell.RaiseEvent(e);
		return e.Handled;
	}

	/// <summary>The box of the cell; it has the focus.</summary>
	static TextBox Box(DataGrid grid, DataGridCell cell)
	{
		Assert.True(cell.IsEditing);
		Layout(grid);
		TextBox box = Assert.Single(WalkthroughViewChildTests.All<TextBox>(cell));
		// Without a window the keyboard has no focus, but the focus scope knows the element that asked for it.
		Assert.Same(box, FocusManager.GetFocusedElement(FocusManager.GetFocusScope(box)));
		return box;
	}

	/// <summary>The keyboard would move the focus back to the cell; the box writes its text then.</summary>
	static void LeaveBox(DataGrid grid) => FocusManager.SetFocusedElement(FocusManager.GetFocusScope(grid), null);

	static void Layout(DataGrid grid)
	{
		grid.Measure(new Size(400, 200));
		grid.Arrange(new Rect(0, 0, 400, 200));
		grid.UpdateLayout();
		Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
	}
}
