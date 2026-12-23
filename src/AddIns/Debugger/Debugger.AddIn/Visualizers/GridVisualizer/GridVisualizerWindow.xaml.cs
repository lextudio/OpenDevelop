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
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Data;

using Debugger.AddIn.Service.Dap;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Services;

namespace Debugger.AddIn.Visualizers.GridVisualizer
{
	/// <summary>
	/// The collection visualizer: a row per item and a column per member (<see cref="GridTable"/>), which the user can filter,
	/// sort by a column header click and export to CSV, as in Visual Studio's IEnumerable visualizer.
	/// </summary>
	public partial class GridVisualizerWindow : Window
	{
		readonly Func<Task<IEnumerable<DapVariableInfo>>> getChildren;
		GridTable table;
		int sortColumn = -1;
		bool sortDescending;

		public GridVisualizerWindow(string valueName, Func<Task<IEnumerable<DapVariableInfo>>> getChildren)
		{
			InitializeComponent();

			this.Title = valueName;
			this.getChildren = getChildren;

			Reading = ReadAsync();
		}

		/// <summary>Ends when the rows are there; for tests.</summary>
		internal Task Reading { get; }

		/// <summary>The table; for tests.</summary>
		internal GridTable Table => table;

		/// <summary>The filter text; for tests.</summary>
		internal string Filter {
			get => filterBox.Text;
			set => filterBox.Text = value;
		}

		/// <summary>The column headers as shown.</summary>
		internal IReadOnlyList<string> Headers => table?.Columns.Select(Header).ToList() ?? new List<string>();

		/// <summary>The rows as shown: filtered and sorted.</summary>
		internal IReadOnlyList<string[]> ShownRows => listView.Items.OfType<string[]>().ToList();

		/// <summary>What the bar says about the rows.</summary>
		internal string Status => status.Text;

		async Task ReadAsync()
		{
			try {
				table = await GridTable.BuildAsync(await getChildren().ConfigureAwait(true), ChildrenOfAsync).ConfigureAwait(true);
			} catch (Exception ex) {
				SD.MessageService.ShowMessage(ex.Message);
				return;
			}
			var gridView = (GridView)listView.View;
			gridView.Columns.Clear();
			for (int i = 0; i < table.Columns.Count; i++) {
				int index = i;
				var header = new GridViewColumnHeader { Content = Header(table.Columns[i]) };
				header.Click += (_, _) => SortBy(index);
				gridView.Columns.Add(new GridViewColumn {
					Header = header,
					Width = table.Columns[i].Kind == GridColumnKind.Index ? 80 : 160,
					DisplayMemberBinding = new Binding("[" + i + "]"),
				});
			}
			ShowRows();
		}

		static async Task<IEnumerable<DapVariableInfo>> ChildrenOfAsync(int reference)
		{
			var session = WindowsDebugger.CurrentSession;
			if (session == null || !session.IsPaused)
				return Enumerable.Empty<DapVariableInfo>();
			return await session.GetVariablesAsync(reference).ConfigureAwait(true);
		}

		static string Header(GridColumn column) => column.Kind switch {
			GridColumnKind.Index => StringParser.Parse("${res:MainWindow.Windows.Debug.LocalVariables.NameColumn}"),
			GridColumnKind.Value => StringParser.Parse("${res:MainWindow.Windows.Debug.LocalVariables.ValueColumn}"),
			GridColumnKind.Type => StringParser.Parse("${res:MainWindow.Windows.Debug.LocalVariables.TypeColumn}"),
			_ => column.Key,
		};

		void SortBy(int column)
		{
			sortDescending = column == sortColumn && !sortDescending;
			sortColumn = column;
			ShowRows();
		}

		void ShowRows()
		{
			if (table == null)
				return;
			IEnumerable<string[]> rows = table.Rows.Where(row => GridTable.RowMatches(row, filterBox.Text));
			if (sortColumn >= 0) {
				var comparer = Comparer<string>.Create(GridTable.CompareCells);
				rows = sortDescending ? rows.OrderByDescending(row => row[sortColumn], comparer) : rows.OrderBy(row => row[sortColumn], comparer);
			}
			var shown = rows.ToList();
			listView.ItemsSource = shown;
			string count = string.Format(StringParser.Parse("${res:Debugger.Visualizer.Collection.Items}"), shown.Count);
			status.Text = table.Truncated
				? count + " (" + string.Format(StringParser.Parse("${res:Debugger.Visualizer.Collection.Truncated}"), GridTable.MaxRows) + ")"
				: count;
		}

		void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ShowRows();

		void ExportButton_Click(object sender, RoutedEventArgs e)
		{
			var dialog = new Microsoft.Win32.SaveFileDialog {
				Filter = StringParser.Parse("${res:Debugger.Visualizer.Collection.CsvFiles}") + " (*.csv)|*.csv",
				DefaultExt = ".csv",
				FileName = MakeFileName(Title) + ".csv",
			};
			if (dialog.ShowDialog(this) == true)
				ExportCsv(dialog.FileName);
		}

		static string MakeFileName(string title)
		{
			var invalid = Path.GetInvalidFileNameChars();
			string name = new string((title ?? string.Empty).Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
			return name.Length > 0 ? name : "items";
		}

		/// <summary>Writes the rows as shown (filtered and sorted) to a CSV file, UTF-8 with a byte order mark for spreadsheets.</summary>
		internal void ExportCsv(string path)
		{
			try {
				File.WriteAllText(path, GridTable.ToCsv(Headers, ShownRows), new UTF8Encoding(true));
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				SD.MessageService.ShowError(ex.Message);
			}
		}
	}
}
