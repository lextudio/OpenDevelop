using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace ICSharpCode.Core.Presentation
{
	/// <summary>
	/// A keyboard shortcut: one key stroke (<c>Ctrl+Shift+F8</c>) or a chord of two (<c>Ctrl+K, Ctrl+C</c>, as in Visual Studio). WPF's
	/// <see cref="KeyGesture"/> is a single stroke, so the chord is this type. doc/technotes/keyboard-shortcuts.md.
	/// </summary>
	public sealed class ShortcutGesture
	{
		public ShortcutGesture(IEnumerable<KeyGesture> strokes)
		{
			if (strokes == null)
				throw new ArgumentNullException("strokes");
			Strokes = strokes.ToList();
			if (Strokes.Count < 1 || Strokes.Count > 2)
				throw new ArgumentException("A shortcut has one or two key strokes.", "strokes");
		}

		public IReadOnlyList<KeyGesture> Strokes { get; private set; }

		public bool IsChord { get { return Strokes.Count == 2; } }

		public KeyGesture First { get { return Strokes[0]; } }

		public KeyGesture Second { get { return Strokes.Count > 1 ? Strokes[1] : null; } }

		/// <summary>Parses <c>Ctrl+K, Ctrl+C</c> or <c>Control|K, Control|C</c> (strokes separated by a comma); false for text that is not a shortcut.</summary>
		public static bool TryParse(string text, out ShortcutGesture gesture)
		{
			gesture = null;
			if (string.IsNullOrWhiteSpace(text))
				return false;
			var strokes = new List<KeyGesture>();
			foreach (string part in text.Split(',')) {
				try {
					// an empty stroke ("Ctrl+K,") converts to null, which is not a stroke
					KeyGesture stroke = string.IsNullOrWhiteSpace(part) ? null : MenuService.ParseShortcut(part.Trim());
					if (stroke == null)
						return false;
					strokes.Add(stroke);
				} catch (Exception ex) when (ex is NotSupportedException || ex is FormatException || ex is ArgumentException) {
					return false;
				}
			}
			if (strokes.Count > 2)
				return false;
			gesture = new ShortcutGesture(strokes);
			return true;
		}

		/// <summary>What separates the shortcuts of a command that has several (<c>Ctrl+Y; Ctrl+Shift+Z</c>), in the normal form.</summary>
		public const string ListSeparator = "; ";

		/// <summary>
		/// Parses the shortcuts of a command: one shortcut (see <see cref="TryParse"/>) or several separated by ';' (<c>Ctrl+Y; Ctrl+Shift+Z</c>), as a
		/// manifest's <c>shortcut</c> attribute and KeyBindings.xml write them. A repeated shortcut is kept once. False when any part is not a shortcut,
		/// for an empty part, and for empty text.
		/// </summary>
		public static bool TryParseList(string text, out IReadOnlyList<ShortcutGesture> gestures)
		{
			gestures = null;
			if (string.IsNullOrWhiteSpace(text))
				return false;
			var list = new List<ShortcutGesture>();
			foreach (string part in text.Split(';')) {
				ShortcutGesture gesture;
				if (!TryParse(part, out gesture))
					return false;
				if (!list.Any(g => g.SameAs(gesture)))
					list.Add(gesture);
			}
			gestures = list;
			return true;
		}

		/// <summary>The shortcuts in the normal form, separated by <see cref="ListSeparator"/>.</summary>
		public static string ToInvariantText(IEnumerable<ShortcutGesture> gestures)
		{
			return string.Join(ListSeparator, gestures.Select(g => g.ToInvariantText()));
		}

		/// <summary>Whether the other shortcut has the same strokes.</summary>
		public bool SameAs(ShortcutGesture other)
		{
			return other != null && Strokes.Count == other.Strokes.Count && Strokes.Zip(other.Strokes, SameStroke).All(same => same);
		}

		/// <summary>The text in the normal form (<c>Ctrl+K, Ctrl+C</c>), what KeyBindings.xml stores.</summary>
		public string ToInvariantText()
		{
			return string.Join(", ", Strokes.Select(s => new KeyGestureConverter().ConvertToInvariantString(s)));
		}

		/// <summary>The text for a menu item: each stroke in the platform's display form.</summary>
		public string ToDisplayText()
		{
			return string.Join(", ", Strokes.Select(s => MenuService.GetDisplayStringForShortcut(s)));
		}

		/// <summary>Whether the other shortcut starts with the same stroke: a single stroke and a chord that begins with it cannot both work, and neither can two chords with the same two strokes.</summary>
		public bool Overlaps(ShortcutGesture other)
		{
			if (other == null)
				return false;
			if (!SameStroke(First, other.First))
				return false;
			if (IsChord && other.IsChord)
				return SameStroke(Second, other.Second);
			return true; // the first stroke would be taken by one of them
		}

		public static bool SameStroke(KeyGesture a, KeyGesture b)
		{
			return a != null && b != null && a.Key == b.Key && a.Modifiers == b.Modifiers;
		}
	}
}
