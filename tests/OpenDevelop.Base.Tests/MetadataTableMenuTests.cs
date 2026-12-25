using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.ILSpy;
using ICSharpCode.ILSpy.Metadata;
using ICSharpCode.ILSpy.Properties;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.ILSpy.ViewModels;
using TomsToolbox.Wpf.Composition;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The context menu of the decompiler's metadata tables, without the IDE and without a mouse: the real entries, the real
/// grid of a real table, and the event a right click raises. An entry that throws here ends the IDE there.
/// </summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class MetadataTableMenuTests : IDisposable
{
	readonly Window window = new();

	public MetadataTableMenuTests()
	{
		if (Application.Current == null)
			_ = new Application(); // ILSpy's themes are part of its resources
		// ILSpy reads and saves its settings, the list of assemblies too, in the user's profile unless a file is named.
		App.CommandLineArguments.ConfigFile = Path.Combine(AppContext.BaseDirectory, "ILSpyMenuTests.xml");
		ExportProviderLocator.Register(App.Initialize());
	}

	public void Dispose() => window.Close();

	/// <summary>Every column of every table: "Go to token" is offered on tokens, and "Copy" on cells with text.</summary>
	[UIFact]
	public void RightClickOnAnyCell_OffersWhatTheCellHas()
	{
		string location = typeof(ICSharpCode.Core.AddIn).Assembly.Location;
		MetadataFile assembly = App.ExportProvider.GetExportedValue<SettingsService>().AssemblyListManager.CreateList("menu tests")
			.OpenAssembly(location).GetMetadataFileOrNull();
		using var symbols = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(Path.ChangeExtension(location, ".pdb")));
		var pdb = new MetadataFile(MetadataFile.MetadataFileKind.ProgramDebugDatabase, location, symbols);

		int tokens = 0, texts = 0;
		foreach (MetadataFile file in new[] { assembly, pdb })
		foreach (TableIndex table in Enum.GetValues<TableIndex>().Where(t => file.Metadata.GetTableRowCount(t) > 0)) {
			DataGrid? grid = Show(MetadataTablesTreeNode.CreateTableTreeNode(table, file));
			if (grid == null)
				continue; // a table ILSpy shows as text
			object item = grid.Items[0];
			grid.ScrollIntoView(item);
			grid.UpdateLayout();
			// By its index: a row is a struct that keeps the text of its tooltip, so it does not stay equal to itself.
			var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
			foreach (DataGridColumn column in grid.Columns) {
				string where = $"{table}.{column.Header}";
				grid.CurrentCell = new DataGridCellInfo(item, column); // the click does it by the focus, which a window that is not shown has not
				string[] menu = RightClick(grid, Cell(row, column, where), where);
				PropertyInfo property = item.GetType().GetProperty((string)column.Header)!;
				bool isToken = property.PropertyType == typeof(int) && property.GetCustomAttribute<ColumnInfoAttribute>()?.Kind == ColumnKind.Token;
				bool hasText = column.OnCopyingCellClipboardContent(item) != null;
				Assert.True(isToken == menu.Contains(Resources.GoToToken), $"{where}: {string.Join(", ", menu)}");
				Assert.True(hasText == menu.Contains(Resources.Copy), $"{where}: {string.Join(", ", menu)}");
				tokens += isToken ? 1 : 0;
				texts += hasText ? 1 : 0;
			}
		}
		Assert.True(tokens > 10 && texts > 50, $"{tokens} columns of tokens, {texts} columns of text");
	}

	DataGrid? Show(MetadataTableTreeNode node)
	{
		var page = new TabPageModel(App.ExportProvider);
		if (!node.View(page) || page.Content is not DataGrid grid)
			return null;
		window.Content = grid;
		grid.Measure(new Size(5000, 400));
		grid.Arrange(new Rect(0, 0, 5000, 400));
		grid.UpdateLayout();
		return grid;
	}

	static DataGridCell Cell(DataGridRow row, DataGridColumn column, string where)
	{
		FrameworkElement? content = column.GetCellContent(row);
		Assert.True(content != null, $"{where}: no cell");
		DependencyObject? parent = content;
		while (parent is not (null or DataGridCell))
			parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
		return Assert.IsType<DataGridCell>(parent);
	}

	/// <summary>Raises the event of a right click, and returns the headers of the menu; empty when none is shown.</summary>
	static string[] RightClick(DataGrid grid, UIElement clicked, string where)
	{
		var e = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs), BindingFlags.Instance | BindingFlags.NonPublic,
			null, [clicked, true, 0d, 0d], null)!;
		try {
			clicked.RaiseEvent(e);
		} catch (Exception ex) {
			throw new InvalidOperationException("Right click on " + where, ex);
		}
		return e.Handled ? [] : grid.ContextMenu.Items.OfType<MenuItem>().Select(i => (string)i.Header).ToArray();
	}
}
