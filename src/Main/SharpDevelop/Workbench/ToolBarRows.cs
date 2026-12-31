using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace ICSharpCode.SharpDevelop.Workbench;

/// <summary>
/// The strips of the main window's tool bar area in the order and the rows the user gave them, and which of them are hidden.
/// A row that is too long for the window is wrapped; that is not kept, so its strips come back together in a wider window.
/// </summary>
sealed class ToolBarRows
{
	sealed class Strip(string id)
	{
		public readonly string Id = id;
		/// <summary>The user began a row here. Not set where a row was only wrapped.</summary>
		public bool StartsRow;
		public bool Visible = true;
	}

	List<Strip> strips = [];
	/// <summary>Strips of the saved layout that this start does not have, such as those of a disabled add-in.</summary>
	readonly List<Strip> absent = [];
	List<List<Strip>> shown = [];

	/// <param name="ids">The strips there are, in the order for those that <paramref name="saved"/> does not name.</param>
	public ToolBarRows(IEnumerable<string> ids, XElement saved)
	{
		var present = ids.ToList();
		foreach (var element in saved?.Elements("Strip") ?? []) {
			string id = (string)element.Attribute("id");
			if (string.IsNullOrWhiteSpace(id) || Find(strips, id) != null || Find(absent, id) != null)
				continue;
			// 6.0.0 wrote the id only.
			(present.Contains(id, StringComparer.OrdinalIgnoreCase) ? strips : absent).Add(new Strip(id) {
				StartsRow = (string)element.Attribute("startsRow") == "true",
				Visible = (string)element.Attribute("visible") != "false"
			});
		}
		strips.AddRange(present.Where(id => Find(strips, id) == null).Select(id => new Strip(id)).ToList());
	}

	static Strip Find(IEnumerable<Strip> list, string id) => list.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

	public XElement Save() => new("ToolBarLayout", strips.Concat(absent).Select(s => new XElement("Strip", new XAttribute("id", s.Id),
		s.StartsRow ? new XAttribute("startsRow", "true") : null, s.Visible ? null : new XAttribute("visible", "false"))));

	public bool IsVisible(string id) => Find(strips, id).Visible;

	public void SetVisible(string id, bool visible) => Find(strips, id).Visible = visible;

	/// <summary>The rows for a window of this width: those of the user, wrapped where they do not fit.</summary>
	public IReadOnlyList<IReadOnlyList<string>> Wrap(double available, Func<string, double> width)
	{
		shown = [];
		double used = 0;
		foreach (var strip in strips) {
			double needed = strip.Visible ? width(strip.Id) : 0;
			if (shown.Count == 0 || strip.StartsRow || used > 0 && used + needed > available) {
				shown.Add([]);
				used = 0;
			}
			shown[^1].Add(strip);
			used += needed;
		}
		return shown.Select(row => row.Select(s => s.Id).ToList()).ToList();
	}

	/// <summary>Takes over the rows after the user has dragged a strip.</summary>
	public void Moved(string dragged, IEnumerable<IEnumerable<string>> rows)
	{
		var moved = Find(strips, dragged);
		var now = rows.Select(row => row.Select(id => Find(strips, id)).ToList()).ToList();
		var startedRow = shown.Select((row, index) => index == 0 || row[0].StartsRow).ToList();
		int RowBefore(Strip strip) => shown.FindIndex(row => row.Contains(strip));

		var starts = now.Select((row, index) => {
			// The row a strip was dragged to is the user's own from now on; the others stay what they were.
			bool isNewPlace = row.Contains(moved) && (RowBefore(moved) != index || !row.ToHashSet().SetEquals(shown[index]));
			return isNewPlace || startedRow[RowBefore(row.FirstOrDefault(s => s != moved) ?? moved)];
		}).ToList();
		for (int i = 0; i < now.Count; i++) {
			foreach (var strip in now[i])
				strip.StartsRow = false;
			now[i][0].StartsRow = i > 0 && starts[i];
		}
		shown = now;
		strips = now.SelectMany(row => row).ToList();
	}
}
