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
		/// <summary>What the user called a strip of their own.</summary>
		public string Name;
	}

	List<Strip> strips = [];
	List<List<Strip>> shown = [];

	/// <param name="ids">The strips there are, in the order for those that <paramref name="saved"/> does not name.</param>
	public ToolBarRows(IEnumerable<string> ids, XElement saved)
	{
		var present = ids.ToList();
		foreach (var element in saved?.Elements("Strip") ?? []) {
			string id = (string)element.Attribute("id");
			if (string.IsNullOrWhiteSpace(id) || Find(strips, id) != null || !present.Contains(id, StringComparer.OrdinalIgnoreCase))
				continue;
			// 6.0.0 wrote the id only.
			strips.Add(new Strip(id) {
				StartsRow = (string)element.Attribute("startsRow") == "true",
				Visible = (string)element.Attribute("visible") != "false",
				Name = (string)element.Attribute("name")
			});
		}
		strips.AddRange(present.Where(id => Find(strips, id) == null).Select(id => new Strip(id)).ToList());
	}

	static Strip Find(IEnumerable<Strip> list, string id) => list.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

	static XElement Find(XElement saved, string id) => saved?.Elements("Strip").FirstOrDefault(e => string.Equals((string)e.Attribute("id"), id, StringComparison.OrdinalIgnoreCase));

	static XElement Element(Strip strip) => new("Strip", new XAttribute("id", strip.Id), strip.Name == null ? null : new XAttribute("name", strip.Name),
		strip.StartsRow ? new XAttribute("startsRow", "true") : null, strip.Visible ? null : new XAttribute("visible", "false"));

	/// <summary>
	/// The order and the rows of this window. All else comes from <paramref name="saved"/>, which another window can have written since: hidden strips,
	/// names, and the strips this window does not have, such as those of a disabled add-in.
	/// </summary>
	public XElement SaveRows(XElement saved)
	{
		var result = new XElement("Strips");
		foreach (var strip in strips) {
			var element = Find(saved, strip.Id) is { } known ? new XElement(known) : Element(strip);
			// Another window has deleted it.
			if (saved != null && strip.Name != null && Find(saved, strip.Id) == null)
				continue;
			element.SetAttributeValue("startsRow", strip.StartsRow ? "true" : null);
			result.Add(element);
		}
		result.Add(saved?.Elements().Where(e => Find(strips, (string)e.Attribute("id")) == null));
		return result;
	}

	/// <summary><paramref name="saved"/> with only this strip shown or hidden as here.</summary>
	public XElement SaveVisible(XElement saved, string id)
	{
		if (saved == null)
			return SaveRows(null);
		var result = new XElement(saved);
		if (Find(result, id) is { } known)
			known.SetAttributeValue("visible", IsVisible(id) ? null : "false");
		else
			result.Add(Element(Find(strips, id)));
		return result;
	}

	public bool IsVisible(string id) => Find(strips, id).Visible;

	/// <summary>What the user called a strip of their own; null for a strip of an add-in.</summary>
	public string NameOf(string id) => Find(strips, id).Name;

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

	/// <summary>
	/// The order of a row in which a strip was dropped: before the first other strip whose middle, at its full width, is right of the place. The tray
	/// itself narrows the strips on the way and never puts one before the first, because the pointer would have to leave the tray for that.
	/// </summary>
	public static IReadOnlyList<string> Drop(IEnumerable<string> row, string dragged, double place, Func<string, double> width)
	{
		var others = row.Where(id => !string.Equals(id, dragged, StringComparison.OrdinalIgnoreCase)).ToList();
		double left = 0;
		int index = others.FindIndex(id => {
			double middle = left + width(id) / 2;
			left += width(id);
			return middle > place;
		});
		others.Insert(index < 0 ? others.Count : index, dragged);
		return others;
	}

	/// <summary>Takes over the rows after the user has dragged a strip; false when nothing changed.</summary>
	public bool Moved(string dragged, IEnumerable<IEnumerable<string>> rows)
	{
		var before = strips.Select(s => (s, s.StartsRow)).ToList();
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
		return !strips.Select(s => (s, s.StartsRow)).SequenceEqual(before);
	}
}
