using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Automation.Text;

namespace OpenDevelop.Terminal
{
	/// <summary>
	/// The terminal for UI Automation: a document with the text on the screen, which takes typing. A screen reader reads it through this, and
	/// OpenAvalon on a phone or tablet opens the on-screen keyboard for an element that has a text and a value that can be changed.
	/// </summary>
	sealed class TerminalAutomationPeer : FrameworkElementAutomationPeer, ITextProvider, IValueProvider
	{
		public TerminalAutomationPeer(TerminalView owner) : base(owner) { }

		TerminalView View => (TerminalView)Owner;
		internal IRawElementProviderSimple Provider => ProviderFromPeer(this);

		protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;
		protected override string GetClassNameCore() => nameof(TerminalView);
		protected override string GetNameCore() => base.GetNameCore() is { Length: > 0 } name ? name : "Terminal";
		protected override bool IsKeyboardFocusableCore() => true;

		public override object GetPattern(PatternInterface pattern)
			=> pattern is PatternInterface.Text or PatternInterface.Value ? this : base.GetPattern(pattern);

		public bool IsReadOnly => View.Session is not { HasExited: false };
		public string Value => View.ScreenText;
		/// <summary>Types the text: what is on the screen belongs to the program and cannot be replaced.</summary>
		public void SetValue(string value)
		{
			if (IsReadOnly)
				throw new InvalidOperationException("The program of this terminal has ended.");
			View.TypeText(value);
		}

		public ITextRangeProvider DocumentRange => Range(0, int.MaxValue);
		public SupportedTextSelection SupportedTextSelection => SupportedTextSelection.None;
		public ITextRangeProvider[] GetSelection() => Array.Empty<ITextRangeProvider>();
		public ITextRangeProvider[] GetVisibleRanges() => new[] { DocumentRange };
		public ITextRangeProvider RangeFromChild(IRawElementProviderSimple childElement) => DocumentRange;
		public ITextRangeProvider RangeFromPoint(Point screenLocation) => Range(0, 0);

		TerminalTextRange Range(int start, int end)
		{
			var text = View.ScreenText;
			return new TerminalTextRange(this, text, Math.Min(start, text.Length), Math.Min(end, text.Length));
		}

		internal void Focus() => View.Focus();
	}

	/// <summary>A part of the screen's text as it was when the range was asked for.</summary>
	sealed class TerminalTextRange : ITextRangeProvider
	{
		readonly TerminalAutomationPeer peer;
		readonly string text;
		int start, end;

		public TerminalTextRange(TerminalAutomationPeer peer, string text, int start, int end)
		{
			this.peer = peer;
			this.text = text;
			this.start = start;
			this.end = end;
		}

		public ITextRangeProvider Clone() => new TerminalTextRange(peer, text, start, end);
		public bool Compare(ITextRangeProvider range) => range is TerminalTextRange other && other.text == text && other.start == start && other.end == end;
		int this[TextPatternRangeEndpoint endpoint] => endpoint == TextPatternRangeEndpoint.Start ? start : end;
		public int CompareEndpoints(TextPatternRangeEndpoint endpoint, ITextRangeProvider targetRange, TextPatternRangeEndpoint targetEndpoint)
			=> this[endpoint].CompareTo(((TerminalTextRange)targetRange)[targetEndpoint]);

		public string GetText(int maxLength) => text.Substring(start, maxLength < 0 ? end - start : Math.Min(maxLength, end - start));

		public ITextRangeProvider FindText(string value, bool backward, bool ignoreCase)
		{
			if (string.IsNullOrEmpty(value))
				return null;
			var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			var part = text.Substring(start, end - start);
			int index = backward ? part.LastIndexOf(value, comparison) : part.IndexOf(value, comparison);
			return index < 0 ? null : new TerminalTextRange(peer, text, start + index, start + index + value.Length);
		}

		public void ExpandToEnclosingUnit(TextUnit unit)
		{
			if (!IsBoundary(start, unit))
				start = Previous(start, unit);
			end = Next(start, unit);
		}

		public int Move(TextUnit unit, int count)
		{
			bool empty = start == end;
			if (!empty)
				ExpandToEnclosingUnit(unit);
			int moved = 0;
			for (; moved < count && Next(start, unit) is var next && next < text.Length; moved++)
				start = next;
			for (; moved > count && start > 0; moved--)
				start = Previous(start, unit);
			end = empty ? start : Next(start, unit);
			return moved;
		}

		public int MoveEndpointByUnit(TextPatternRangeEndpoint endpoint, TextUnit unit, int count)
		{
			int position = this[endpoint], moved = 0;
			for (; moved < count && position < text.Length; moved++)
				position = Next(position, unit);
			for (; moved > count && position > 0; moved--)
				position = Previous(position, unit);
			Set(endpoint, position);
			return moved;
		}

		public void MoveEndpointByRange(TextPatternRangeEndpoint endpoint, ITextRangeProvider targetRange, TextPatternRangeEndpoint targetEndpoint)
			=> Set(endpoint, ((TerminalTextRange)targetRange)[targetEndpoint]);

		void Set(TextPatternRangeEndpoint endpoint, int position)
		{
			if (endpoint == TextPatternRangeEndpoint.Start) {
				start = position;
				end = Math.Max(end, start);
			} else {
				end = position;
				start = Math.Min(start, end);
			}
		}

		// Units: characters, words (with the blanks after them), lines, and the whole screen for everything larger.
		bool IsBoundary(int position, TextUnit unit)
		{
			if (position <= 0 || position >= text.Length)
				return true;
			return unit switch {
				TextUnit.Character => !char.IsLowSurrogate(text[position]),
				TextUnit.Format or TextUnit.Word => text[position - 1] == '\n' || (char.IsWhiteSpace(text[position - 1]) && !char.IsWhiteSpace(text[position])),
				TextUnit.Line or TextUnit.Paragraph => text[position - 1] == '\n',
				_ => false,
			};
		}

		int Next(int position, TextUnit unit)
		{
			if (position < text.Length)
				do position++; while (!IsBoundary(position, unit));
			return position;
		}

		int Previous(int position, TextUnit unit)
		{
			if (position > 0)
				do position--; while (!IsBoundary(position, unit));
			return position;
		}

		public IRawElementProviderSimple GetEnclosingElement() => peer.Provider;
		public IRawElementProviderSimple[] GetChildren() => Array.Empty<IRawElementProviderSimple>();
		public object GetAttributeValue(int attribute) => AutomationElementIdentifiers.NotSupported;
		public ITextRangeProvider FindAttribute(int attribute, object value, bool backward) => null;
		public double[] GetBoundingRectangles() => Array.Empty<double>();
		public void Select() => peer.Focus(); // the terminal's selection is made with the pointer only
		public void AddToSelection() => throw new InvalidOperationException();
		public void RemoveFromSelection() => throw new InvalidOperationException();
		public void ScrollIntoView(bool alignToTop) { } // the text is what the screen shows
	}
}
