using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Text;
using System.Text.RegularExpressions;

using Debugger.AddIn.Service.Dap;

namespace Debugger.AddIn.Visualizers.GridVisualizer
{
	/// <summary>What a column of the collection visualizer shows: the item's index, its value, a member, or (for a plain object) the type.</summary>
	public enum GridColumnKind { Index, Value, Member, Type }

	public sealed record GridColumn(string Key, GridColumnKind Kind);

	/// <summary>
	/// The table of the collection visualizer, as Visual Studio's IEnumerable visualizer shows it: a row per item of a collection
	/// and a column per member of its items (one Value column for items without members). The items of long collections are
	/// read through their ranges ("[0..99]"), and those of a query through its Results. A value that is no collection gets one
	/// row per member, with its value and type.
	/// </summary>
	public sealed class GridTable
	{
		/// <summary>The items one table reads at most.</summary>
		public const int MaxRows = 1000;

		static readonly Regex Range = new(@"^\[\d+\.\.\d+\]$", RegexOptions.Compiled);
		static readonly Regex Index = new(@"^\[\d+(,\s*\d+)*\]$", RegexOptions.Compiled);

		public IReadOnlyList<GridColumn> Columns { get; }
		public IReadOnlyList<string[]> Rows { get; }
		public bool IsCollection { get; }
		/// <summary>True when the collection has more items than <see cref="MaxRows"/>.</summary>
		public bool Truncated { get; }

		GridTable(IReadOnlyList<GridColumn> columns, IReadOnlyList<string[]> rows, bool isCollection, bool truncated)
		{
			Columns = columns;
			Rows = rows;
			IsCollection = isCollection;
			Truncated = truncated;
		}

		/// <summary>
		/// The table of a value whose children are <paramref name="children"/>; <paramref name="childrenOf"/> reads the children of a
		/// variables reference (an item's members, a range's items).
		/// </summary>
		public static async Task<GridTable> BuildAsync(IEnumerable<DapVariableInfo> children, Func<int, Task<IEnumerable<DapVariableInfo>>> childrenOf, int maxRows = MaxRows)
		{
			var list = children.ToList();
			if (!list.Any(v => IsItem(v.Name)) && !list.Any(IsResults))
				return Members(list);

			var columns = new List<GridColumn> { new("Index", GridColumnKind.Index) };
			var cells = new List<Dictionary<GridColumn, string>>();
			bool truncated = false;
			await foreach (var item in ItemsAsync(list, childrenOf).ConfigureAwait(true)) {
				if (!IsItem(item.Name))
					continue;
				if (cells.Count == maxRows) {
					truncated = true;
					break;
				}
				var row = new Dictionary<GridColumn, string> { [columns[0]] = item.Name };
				var members = item.VariablesReference > 0 ? await TryReadAsync(childrenOf, item.VariablesReference).ConfigureAwait(true) : null;
				if (members == null || members.Count == 0) {
					row[Column(columns, "Value", GridColumnKind.Value)] = item.Value;
				} else {
					foreach (var member in members.Where(m => !IsSynthetic(m.Name)))
						row[Column(columns, member.Name, GridColumnKind.Member)] = member.Value;
				}
				cells.Add(row);
			}
			var rows = cells.Select(row => columns.Select(c => row.TryGetValue(c, out var text) ? text ?? string.Empty : string.Empty).ToArray()).ToList();
			return new GridTable(columns, rows, true, truncated);
		}

		static GridTable Members(List<DapVariableInfo> list)
		{
			var columns = new[] { new GridColumn("Name", GridColumnKind.Index), new GridColumn("Value", GridColumnKind.Value), new GridColumn("Type", GridColumnKind.Type) };
			var rows = list.Select(v => new[] { v.Name ?? string.Empty, v.Value ?? string.Empty, v.Type ?? string.Empty }).ToList();
			return new GridTable(columns, rows, false, false);
		}

		static GridColumn Column(List<GridColumn> columns, string key, GridColumnKind kind)
		{
			var column = columns.FirstOrDefault(c => c.Key == key && c.Kind == kind);
			if (column == null) {
				column = new GridColumn(key, kind);
				columns.Add(column);
			}
			return column;
		}

		/// <summary>The rows of the value, read only as far as they are needed: ranges and Results are opened in place.</summary>
		static async IAsyncEnumerable<DapVariableInfo> ItemsAsync(List<DapVariableInfo> list, Func<int, Task<IEnumerable<DapVariableInfo>>> childrenOf)
		{
			if (!list.Any(v => IsItem(v.Name)) && list.FirstOrDefault(IsResults) is { } results) {
				await foreach (var item in ItemsAsync(await TryReadAsync(childrenOf, results.VariablesReference).ConfigureAwait(true) ?? new List<DapVariableInfo>(), childrenOf).ConfigureAwait(true))
					yield return item;
				yield break;
			}
			foreach (var variable in list) {
				if (Range.IsMatch(variable.Name ?? string.Empty) && variable.VariablesReference > 0) {
					await foreach (var item in ItemsAsync(await TryReadAsync(childrenOf, variable.VariablesReference).ConfigureAwait(true) ?? new List<DapVariableInfo>(), childrenOf).ConfigureAwait(true))
						yield return item;
				} else {
					yield return variable;
				}
			}
		}

		static async Task<List<DapVariableInfo>> TryReadAsync(Func<int, Task<IEnumerable<DapVariableInfo>>> childrenOf, int reference)
		{
			try {
				return (await childrenOf(reference).ConfigureAwait(true))?.ToList();
			} catch (Exception) {
				// The program could not give the value (it threw or timed out): the row shows the item's own value.
				return null;
			}
		}

		static bool IsResults(DapVariableInfo variable) => variable.Name == "Results" && variable.VariablesReference > 0;

		static bool IsItem(string name) => name != null && (Index.IsMatch(name) || Range.IsMatch(name));

		/// <summary>The debugger's own rows under an item, which are no members of it.</summary>
		static bool IsSynthetic(string name) => name is "Raw View" or "Results" or "Non-Public members" or "Static members";

		/// <summary>
		/// The rows as CSV (RFC 4180): the header line, then a line per row; a cell is quoted when it holds a comma, a quote or a
		/// line break.
		/// </summary>
		public static string ToCsv(IReadOnlyList<string> headers, IEnumerable<string[]> rows)
		{
			var csv = new StringBuilder();
			void Line(IEnumerable<string> cells) => csv.Append(string.Join(",", cells.Select(Quote))).Append("\r\n");
			Line(headers);
			foreach (var row in rows)
				Line(row);
			return csv.ToString();
		}

		static string Quote(string cell)
		{
			cell ??= string.Empty;
			return cell.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + cell.Replace("\"", "\"\"") + "\"" : cell;
		}

		/// <summary>Sort order of two cells: as numbers when both are numbers, else as text ignoring case.</summary>
		public static int CompareCells(string left, string right)
		{
			if (double.TryParse(left, NumberStyles.Float, CultureInfo.InvariantCulture, out double a)
				&& double.TryParse(right, NumberStyles.Float, CultureInfo.InvariantCulture, out double b))
				return a.CompareTo(b);
			return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>Whether a row has a cell containing <paramref name="filter"/>, ignoring case; every row does for no filter.</summary>
		public static bool RowMatches(string[] row, string filter)
			=> string.IsNullOrWhiteSpace(filter) || row.Any(cell => cell != null && cell.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase));
	}
}
