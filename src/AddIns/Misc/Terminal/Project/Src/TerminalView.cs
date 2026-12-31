using System.Globalization;
using System.Text;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;
using G = LibGhostty.GhosttyNativeLibrary;

namespace OpenDevelop.Terminal
{
	/// <summary>Draws a <see cref="TerminalSnapshot"/> cell by cell and turns keys into PTY input.</summary>
	sealed class TerminalView : FrameworkElement
	{
		Typeface typeface = MakeTypeface(FontWeights.Normal);
		Typeface boldTypeface = MakeTypeface(FontWeights.Bold);
		Typeface italicTypeface = MakeTypeface(FontWeights.Normal, true);
		Typeface boldItalicTypeface = MakeTypeface(FontWeights.Bold, true);

		static Typeface MakeTypeface(FontWeight weight, bool italic = false)
			=> new Typeface(new FontFamily(FontService.RenderingFamilyName(TerminalSettings.FontFamily)), italic ? FontStyles.Italic : FontStyles.Normal, weight, FontStretches.Normal);
		double fontSize = TerminalSettings.FontSize;
		readonly Dictionary<uint, Brush> brushes = new Dictionary<uint, Brush>();
		readonly DispatcherTimer refreshTimer;
		readonly TerminalInputMethod inputMethod;
		TerminalSession session;
		TerminalSnapshot snapshot;
		volatile bool dirty;
		double cellWidth, cellHeight;
		(int column, int row)? selectionStart, selectionEnd;
		bool selecting;
		((int column, int row) start, (int column, int row) end)? replacedSelection; // what the last left press took away
		static readonly Brush SelectionBrush = MakeSelectionBrush();

		static Brush MakeSelectionBrush()
		{
			var brush = new SolidColorBrush(Color.FromArgb(110, 70, 130, 230));
			brush.Freeze();
			return brush;
		}

		public TerminalView()
		{
			Focusable = true;
			AllowDrop = true;
			FocusVisualStyle = null;
			ClipToBounds = true;
			ContextMenu = new ContextMenu();
			inputMethod = new TerminalInputMethod(this);
			MeasureCell();
			TerminalSettings.Changed += OnSettingsChanged;
			// Coalesce redraws: the PTY thread only sets `dirty`; the UI thread repaints at most every 16 ms.
			refreshTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
			themeSignature = TerminalTheme.Current().Signature;
			refreshTimer.Tick += (_, _) => {
				CheckBell();
				Refresh();
				if (++themeTicks >= 60) { // about once a second: the IDE theme can change at any time
					themeTicks = 0;
					CheckTheme();
					inputMethod.Update(); // the pad may have moved without a repaint
				}
			};
			refreshTimer.Start();
		}

		/// <summary>The user pressed the find shortcut (Cmd+F, Ctrl+Shift+F) in this view.</summary>
		public event Action FindRequested;

		/// <summary>The shell has ended and the user pressed a key: the owner should close this pane.</summary>
		public event Action CloseRequested;

		/// <summary>Raised on the UI thread after the view repainted from a fresh snapshot (title and size may have changed).</summary>
		public event Action Updated;

		int seenBells;
		DateTime flashUntil;
		static readonly Brush FlashBrush = Frozen(Color.FromArgb(90, 255, 255, 255));

		/// <summary>How many times the view has flashed for the bell (only counted while the visual bell is on).</summary>
		public int FlashCount { get; private set; }

		/// <summary>A bell rang since the last tick: flash the view briefly, if the setting asks for it.</summary>
		void CheckBell()
		{
			if (session == null)
				return;
			int bells = session.BellCount;
			if (bells != seenBells) {
				seenBells = bells;
				if (TerminalSettings.VisualBell) {
					FlashCount++;
					flashUntil = DateTime.UtcNow.AddMilliseconds(180);
					dirty = true;
				}
			}
			if (flashUntil != default && DateTime.UtcNow >= flashUntil) {
				flashUntil = default;
				dirty = true; // repaint without the flash
			}
		}

		TerminalLinkHit hoveredLink;
		IReadOnlyList<TerminalMatch> matches = Array.Empty<TerminalMatch>();
		int currentMatch = -1;
		static readonly Brush MatchBrush = Frozen(Color.FromArgb(120, 255, 210, 0));
		static readonly Brush CurrentMatchBrush = Frozen(Color.FromArgb(170, 255, 120, 0));

		static Brush Frozen(Color color)
		{
			var brush = new SolidColorBrush(color);
			brush.Freeze();
			return brush;
		}

		public int MatchCount => matches.Count;
		public int CurrentMatchIndex => currentMatch;
		public TerminalMatch? CurrentMatch => currentMatch >= 0 && currentMatch < matches.Count ? matches[currentMatch] : null;

		/// <summary>Searches the screen and scrollback; matches are highlighted where visible. Returns how many there are.</summary>
		public int RunFind(string query, bool matchCase)
		{
			matches = session == null ? Array.Empty<TerminalMatch>() : session.Search(query, matchCase);
			currentMatch = -1;
			dirty = true;
			InvalidateVisual();
			return matches.Count;
		}

		/// <summary>Selects the first match (<paramref name="step"/> 0) or the next (+1) / previous (-1) one, wrapping around, and scrolls it into view.</summary>
		public TerminalMatch? MoveToMatch(int step)
		{
			if (matches.Count == 0 || session == null)
				return null;
			currentMatch = step == 0 ? 0
				: currentMatch < 0 ? (step > 0 ? 0 : matches.Count - 1)
				: ((currentMatch + step) % matches.Count + matches.Count) % matches.Count;
			ClearSelection();
			session.ScrollToRow(matches[currentMatch].AbsoluteRow);
			dirty = true;
			return matches[currentMatch];
		}

		public void ClearFind()
		{
			matches = Array.Empty<TerminalMatch>();
			currentMatch = -1;
			InvalidateVisual();
		}

		/// <summary>The link under a cell (file that exists, or http(s) URL), or null.</summary>
		public TerminalLinkHit FindLinkAt(int column, int row)
		{
			var snap = snapshot;
			if (snap == null || session == null || row < 0 || row >= snap.Rows || column < 0 || column >= snap.Columns)
				return null;
			var text = snap.GetRowText(row, out var columns);
			foreach (var candidate in TerminalLinks.Find(text)) {
				int start = columns[candidate.Start], end = columns[candidate.Start + candidate.Length - 1];
				if (column < start || column > end)
					continue;
				var target = TerminalLinkOpener.Resolve(candidate, session.CurrentDirectory);
				if (target != null)
					return new TerminalLinkHit(candidate, target, row, start, end);
			}
			return null;
		}

		/// <summary>Every link on the visible screen, in reading order.</summary>
		public IReadOnlyList<TerminalLinkHit> FindLinks()
		{
			var snap = snapshot;
			var hits = new List<TerminalLinkHit>();
			if (snap == null || session == null)
				return hits;
			for (int row = 0; row < snap.Rows; row++) {
				var text = snap.GetRowText(row, out var columns);
				foreach (var candidate in TerminalLinks.Find(text)) {
					var target = TerminalLinkOpener.Resolve(candidate, session.CurrentDirectory);
					if (target != null)
						hits.Add(new TerminalLinkHit(candidate, target, row, columns[candidate.Start], columns[candidate.Start + candidate.Length - 1]));
				}
			}
			return hits;
		}

		/// <summary>Follows the link under a cell as Ctrl/Cmd+click does; returns it, or null when there is none.</summary>
		public TerminalLinkHit OpenLinkAt(int column, int row, bool launchUrls)
		{
			var hit = FindLinkAt(column, row);
			if (hit != null)
				TerminalLinkOpener.Open(hit, launchUrls);
			return hit;
		}

		/// <summary>
		/// Something dropped on the terminal: files become their quoted paths separated by spaces (with a trailing space, ready
		/// for more typing), text is pasted as it is. Returns whether anything was pasted.
		/// </summary>
		public bool HandleDrop(IDataObject data)
		{
			if (session == null || session.HasExited)
				return false;
			string text = null;
			if (data.GetDataPresent(DataFormats.FileDrop) && DroppedFiles.Get(data) is string[] files && files.Length > 0)
				text = string.Join(" ", files.Select(f => TerminalQuote.Path(f, session.ShellPath))) + " ";
			else if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string dropped && dropped.Length > 0)
				text = dropped;
			if (text == null)
				return false;
			ClearSelection();
			session.Paste(text);
			return true;
		}

		protected override void OnDragOver(DragEventArgs e)
		{
			base.OnDragOver(e);
			e.Effects = session != null && !session.HasExited && (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText))
				? DragDropEffects.Copy : DragDropEffects.None;
			e.Handled = true;
		}

		protected override void OnDrop(DragEventArgs e)
		{
			base.OnDrop(e);
			if (HandleDrop(e.Data)) {
				Focus();
				e.Handled = true;
			}
		}

		/// <summary>The right-click menu for a click at <paramref name="position"/>: Copy (when something is selected), Paste, Select All, Clear, Find, and Open Link when the click is on one.</summary>
		public IReadOnlyList<(string Header, bool Enabled, Action Run)> ContextMenuItems(Point position)
		{
			var cell = CellAt(position);
			var link = FindLinkAt(cell.column, cell.row);
			var items = new List<(string, bool, Action)> {
				("Copy", HasSelection, () => CopySelection()),
				("Paste", true, PasteFromClipboard),
				("Select All", snapshot != null, () => { if (snapshot != null) SelectRange(0, 0, snapshot.Columns - 1, snapshot.Rows - 1); }),
				("Clear", true, () => session?.Clear()),
				("Find...", true, () => FindRequested?.Invoke()),
			};
			if (link != null)
				items.Add((link.Candidate.Kind == TerminalLinkKind.Url ? "Open Link" : "Open File", true, () => TerminalLinkOpener.Open(link, launchUrls: true)));
			return items;
		}

		/// <summary>Runs the context-menu entry with this header (as a click on it would); false when there is no such enabled entry.</summary>
		public bool InvokeContextMenuItem(Point position, string header)
		{
			foreach (var item in ContextMenuItems(position)) {
				if (item.Header == header && item.Enabled) {
					item.Run();
					return true;
				}
			}
			return false;
		}

		protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
		{
			base.OnMouseRightButtonUp(e);
			if (ProgramOwnsMouse(Keyboard.Modifiers))
				e.Handled = true; // no menu, also when the program has not seen the press
		}

		// The menu is the view's ContextMenu, also while it is empty: hosts with a touch screen turn a long press into a right click
		// only where they find one.
		protected override void OnContextMenuOpening(ContextMenuEventArgs e)
		{
			base.OnContextMenuOpening(e);
			if (session == null) {
				e.Handled = true;
				return;
			}
			ContextMenu.Items.Clear();
			var items = ContextMenuItems(Mouse.GetPosition(this));
			for (int i = 0; i < items.Count; i++) {
				if (i == 1 || i == 3 || i == 5)
					ContextMenu.Items.Add(new Separator());
				var item = items[i];
				var entry = new MenuItem { Header = item.Header, IsEnabled = item.Enabled };
				entry.Click += (_, _) => item.Run();
				ContextMenu.Items.Add(entry);
			}
		}

		/// <summary>The headers of the right-click menu while it is open (empty when it is not): what a pointer test can observe of a popup.</summary>
		public IReadOnlyList<string> OpenContextMenuHeaders()
		{
			var menu = ContextMenu;
			if (menu == null || !menu.IsOpen)
				return Array.Empty<string>();
			var headers = new List<string>();
			foreach (var entry in menu.Items)
				if (entry is MenuItem item)
					headers.Add(item.Header as string);
			return headers;
		}

		public void CloseContextMenu()
		{
			ContextMenu.IsOpen = false;
		}

		static bool IsLinkModifier(ModifierKeys modifiers) => (modifiers & (ModifierKeys.Control | ModifierKeys.Windows)) != 0;

		void UpdateHoveredLink(Point position)
		{
			TerminalLinkHit hit = null;
			if (IsLinkModifier(Keyboard.Modifiers) && session != null && !session.MouseTrackingEnabled) {
				var cell = CellAt(position);
				hit = FindLinkAt(cell.column, cell.row);
			}
			if (Equals(hit, hoveredLink))
				return;
			hoveredLink = hit;
			Cursor = hit == null ? null : Cursors.Hand;
			InvalidateVisual();
		}

		protected override void OnMouseLeave(MouseEventArgs e)
		{
			base.OnMouseLeave(e);
			UpdateHoveredLink(new Point(-1, -1));
		}

		string themeSignature;
		int themeTicks;

		void CheckTheme()
		{
			var colors = TerminalTheme.Current();
			if (colors.Signature == themeSignature)
				return;
			themeSignature = colors.Signature;
			session?.ApplyColors(colors);
			dirty = true;
		}

		void OnSettingsChanged()
		{
			fontSize = TerminalSettings.FontSize;
			typeface = MakeTypeface(FontWeights.Normal);
			boldTypeface = MakeTypeface(FontWeights.Bold);
			italicTypeface = MakeTypeface(FontWeights.Normal, true);
			boldItalicTypeface = MakeTypeface(FontWeights.Bold, true);
			MeasureCell();
			FitSession();
			dirty = true;
		}

		public void Dispose()
		{
			TerminalSettings.Changed -= OnSettingsChanged;
			refreshTimer.Stop();
			Session = null;
		}

		public TerminalSession Session {
			get => session;
			set {
				if (session != null)
					session.Changed -= OnSessionChanged;
				session = value;
				snapshot = null;
				if (session != null) {
					session.Changed += OnSessionChanged;
					FitSession();
				}
				dirty = true;
				Refresh();
			}
		}

		/// <summary>Whether the last paint drew the starting notice, for the integration-test probes.</summary>
		public bool StartingNoticePainted { get; private set; }

		/// <summary>True while the shell has printed nothing yet, so the view says it is starting instead of showing a blank screen.</summary>
		public bool ShowsStartingNotice => session != null && !isUsersProgram && !session.HasOutput && !session.HasExited;

		bool isUsersProgram;

		/// <summary>The terminal runs the user's program: it runs from the beginning, and may print nothing for long or wait at a breakpoint.</summary>
		public void SetUsersProgram()
		{
			isUsersProgram = true;
			InvalidateVisual();
		}

		public double CellWidth => cellWidth;
		public double CellHeight => cellHeight;
		internal Typeface TextTypeface => typeface;
		internal int CellMeasureCount { get; private set; }
		/// <summary>False until the first layout pass: a PTY must not start at the 2x1 the fit maths would give then.</summary>
		public bool IsLaidOut => ActualWidth >= cellWidth * 2 && ActualHeight >= cellHeight;
		public int ColumnsFit => Math.Max(2, (int)(ActualWidth / cellWidth));
		public int RowsFit => Math.Max(1, (int)(ActualHeight / cellHeight));

		void OnSessionChanged() => dirty = true;

		void Refresh()
		{
			if (!dirty)
				return;
			dirty = false;
			snapshot = session?.GetSnapshot();
			if (hoveredLink != null) {
				hoveredLink = null; // the text under the pointer may have changed; the next mouse move finds the link again
				Cursor = null;
			}
			InvalidateVisual();
			inputMethod.Update();
			Updated?.Invoke();
		}

		void MeasureCell()
		{
			CellMeasureCount++;
			var ft = new FormattedText("M", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, fontSize, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
			cellWidth = Math.Max(1, Math.Round(ft.WidthIncludingTrailingWhitespace, 2));
			cellHeight = Math.Max(1, Math.Ceiling(ft.Height));
		}

		protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
		{
			base.OnDpiChanged(oldDpi, newDpi);
			MeasureCell();
			FitSession();
			InvalidateVisual();
		}

		protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
		{
			base.OnRenderSizeChanged(sizeInfo);
			FitSession();
		}

		void FitSession()
		{
			if (session == null || ActualWidth < cellWidth || ActualHeight < cellHeight)
				return;
			int columns = session.Columns, rows = session.Rows;
			var dpi = VisualTreeHelper.GetDpi(this);
			session.Resize(ColumnsFit, RowsFit, (int)Math.Round(cellWidth * dpi.DpiScaleX), (int)Math.Round(cellHeight * dpi.DpiScaleY));
			if (session.Columns != columns || session.Rows != rows)
				ClearSelection(); // cell coordinates of the old grid mean something else (or nothing) in the new one
			dirty = true;
		}

		protected override Size MeasureOverride(Size availableSize)
			=> new Size(double.IsInfinity(availableSize.Width) ? 640 : availableSize.Width,
			            double.IsInfinity(availableSize.Height) ? 240 : availableSize.Height);

		Brush BrushFor(uint color)
		{
			if (!brushes.TryGetValue(color, out var brush)) {
				brush = new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color));
				brush.Freeze();
				brushes[color] = brush;
			}
			return brush;
		}

		protected override void OnRender(DrawingContext dc)
		{
			var snap = snapshot;
			var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
			uint defaultBg = snap?.DefaultBackground ?? (TerminalCell.ColorSet | 0x1e1e1e);
			uint defaultFg = snap?.DefaultForeground ?? (TerminalCell.ColorSet | 0xcccccc);
			dc.DrawRectangle(BrushFor(defaultBg), null, new Rect(0, 0, ActualWidth, ActualHeight));
			// A login shell reads its profile and rc files before it prints a prompt, which can take seconds; say so. Keys typed
			// meanwhile are already written to the PTY and run once the shell reads them.
			StartingNoticePainted = ShowsStartingNotice;
			if (StartingNoticePainted) {
				var notice = new FormattedText("Starting " + session.ShellName + "…", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
					typeface, fontSize, BrushFor(defaultFg), pixelsPerDip) { };
				dc.PushOpacity(0.55);
				dc.DrawText(notice, new Point(cellWidth, cellHeight * 0.25));
				dc.Pop();
			}
			if (snap == null)
				return;

			for (int y = 0; y < snap.Rows; y++) {
				int x = 0;
				while (x < snap.Columns) {
					var first = snap[x, y];
					if ((first.Flags & CellFlags.Spacer) != 0) {
						x++;
						continue;
					}
					(uint fg, uint bg) = ResolveColors(first, defaultFg, defaultBg);
					bool wide = (first.Flags & CellFlags.Wide) != 0;
					// A wide character is drawn on its own so its two cells stay aligned whatever the font's advance is.
					int end = wide ? Math.Min(snap.Columns, x + 2) : x + 1;
					while (!wide && end < snap.Columns && SameStyle(first, snap[end, y]) && (snap[end, y].Flags & (CellFlags.Wide | CellFlags.Spacer)) == 0)
						end++;
					double left = x * cellWidth, top = y * cellHeight;
					if (bg != defaultBg)
						dc.DrawRectangle(BrushFor(bg), null, new Rect(left, top, (end - x) * cellWidth, cellHeight));
					var text = new StringBuilder(end - x);
					bool any = false;
					for (int i = x; i < (wide ? x + 1 : end); i++) {
						var t = snap[i, y].Text;
						if (t == null) { text.Append(' '); } else { text.Append(t); any = true; }
					}
					if (any && (first.Flags & CellFlags.Invisible) == 0) {
						TerminalTextRenderer.Draw(dc, text.ToString(), new Point(left, top), first.Flags,
							typeface, boldTypeface, italicTypeface, boldItalicTypeface, fontSize, BrushFor(fg), pixelsPerDip);
					}
					x = end;
				}
			}

			if (matches.Count > 0) {
				ulong top = snap.ScrollbackOffset;
				for (int i = 0; i < matches.Count; i++) {
					var m = matches[i];
					if (m.AbsoluteRow < top || m.AbsoluteRow >= top + (ulong)snap.Rows)
						continue;
					int row = (int)(m.AbsoluteRow - top);
					int left = Math.Clamp(m.StartColumn, 0, snap.Columns - 1), right = Math.Clamp(m.EndColumn, 0, snap.Columns - 1);
					if (right >= left)
						dc.DrawRectangle(i == currentMatch ? CurrentMatchBrush : MatchBrush, null, new Rect(left * cellWidth, row * cellHeight, (right - left + 1) * cellWidth, cellHeight));
				}
			}

			if (flashUntil != default && DateTime.UtcNow < flashUntil)
				dc.DrawRectangle(FlashBrush, null, new Rect(0, 0, ActualWidth, ActualHeight));

			if (hoveredLink != null && hoveredLink.Row < snap.Rows) {
				dc.DrawRectangle(BrushFor(defaultFg), null,
					new Rect(hoveredLink.StartColumn * cellWidth, (hoveredLink.Row + 1) * cellHeight - 1.5, (hoveredLink.EndColumn - hoveredLink.StartColumn + 1) * cellWidth, 1));
			}

			if (selectionStart is { } a && selectionEnd is { } b) {
				var (from, to) = Order(a, b);
				for (int y = Math.Max(0, from.row); y <= Math.Min(snap.Rows - 1, to.row); y++) {
					int left = Math.Clamp(y == from.row ? from.column : 0, 0, snap.Columns - 1);
					int right = Math.Clamp(y == to.row ? to.column : snap.Columns - 1, 0, snap.Columns - 1);
					if (right < left)
						continue;
					dc.DrawRectangle(SelectionBrush, null, new Rect(left * cellWidth, y * cellHeight, (right - left + 1) * cellWidth, cellHeight));
				}
			}

			if (snap.CursorVisible && snap.CursorColumn < snap.Columns && snap.CursorRow < snap.Rows) {
				double left = snap.CursorColumn * cellWidth, top = snap.CursorRow * cellHeight;
				var style = IsKeyboardFocused ? snap.CursorStyle : TerminalCursorStyle.BlockHollow; // an unfocused terminal shows a hollow box whatever the program asked for
				switch (style) {
					case TerminalCursorStyle.Bar:
						dc.DrawRectangle(BrushFor(defaultFg), null, new Rect(left, top, 2, cellHeight));
						break;
					case TerminalCursorStyle.Underline:
						dc.DrawRectangle(BrushFor(defaultFg), null, new Rect(left, top + cellHeight - 2, cellWidth, 2));
						break;
					case TerminalCursorStyle.Block:
						// A solid block with the character under it drawn in the background colour so it stays readable.
						dc.DrawRectangle(BrushFor(defaultFg), null, new Rect(left, top, cellWidth, cellHeight));
						var under = snap[snap.CursorColumn, snap.CursorRow].Text;
						if (!string.IsNullOrWhiteSpace(under)) {
							dc.DrawText(new FormattedText(under, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, fontSize, BrushFor(defaultBg), pixelsPerDip), new Point(left, top));
						}
						break;
					default:
						dc.DrawRectangle(null, new Pen(BrushFor(defaultFg), 1), new Rect(left + 0.5, top + 0.5, cellWidth - 1, cellHeight - 1));
						break;
				}
			}

			if (inputMethod.Composition.Length > 0) {
				var composed = new FormattedText(inputMethod.Composition, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, fontSize, BrushFor(defaultFg), pixelsPerDip);
				double width = composed.WidthIncludingTrailingWhitespace;
				var cursor = CursorBounds;
				double left = Math.Max(0, Math.Min(cursor.X, ActualWidth - width)); // at the end of a line it moves back rather than out of the view
				dc.DrawRectangle(BrushFor(defaultBg), null, new Rect(left, cursor.Y, width, cellHeight));
				dc.DrawText(composed, new Point(left, cursor.Y));
				dc.DrawRectangle(BrushFor(defaultFg), null, new Rect(left, cursor.Y + cellHeight - 1, width, 1));
			}
		}

		/// <summary>The cell of the cursor, also while the program hides it.</summary>
		public Rect CursorBounds => new Rect(
			Math.Min(snapshot?.CursorColumn ?? 0, Math.Max(0, (snapshot?.Columns ?? 1) - 1)) * cellWidth,
			Math.Min(snapshot?.CursorRow ?? 0, Math.Max(0, (snapshot?.Rows ?? 1) - 1)) * cellHeight, cellWidth, cellHeight);

		static bool SameStyle(TerminalCell a, TerminalCell b) => a.Foreground == b.Foreground && a.Background == b.Background && a.Flags == b.Flags;

		static (uint fg, uint bg) ResolveColors(TerminalCell cell, uint defaultFg, uint defaultBg)
		{
			uint fg = cell.Foreground != 0 ? cell.Foreground : defaultFg;
			uint bg = cell.Background != 0 ? cell.Background : defaultBg;
			return (cell.Flags & CellFlags.Inverse) != 0 ? (bg, fg) : (fg, bg);
		}

		protected override void OnMouseDown(MouseButtonEventArgs e)
		{
			base.OnMouseDown(e);
			Focus();
			// The left button also selects and follows links: HandleLeftDown.
			if (e.ChangedButton is MouseButton.Right or MouseButton.Middle
			    && PressButton(GhosttyButton(e.ChangedButton), e.GetPosition(this), Keyboard.Modifiers))
				e.Handled = true;
		}

		protected override void OnMouseUp(MouseButtonEventArgs e)
		{
			base.OnMouseUp(e);
			if (e.ChangedButton is MouseButton.Right or MouseButton.Middle
			    && ReleaseButton(GhosttyButton(e.ChangedButton), e.GetPosition(this), Keyboard.Modifiers))
				e.Handled = true;
		}

		protected override void OnLostMouseCapture(MouseEventArgs e)
		{
			base.OnLostMouseCapture(e);
			if (Mouse.LeftButton == MouseButtonState.Pressed && (selecting || reportedButtons.Contains(G.MouseButtonLeft))) {
				// A host with a touch screen makes a right click of a long press: it takes the capture away and sends the right
				// button in the same call, before anything else runs here.
				longPress = true;
				Dispatcher.BeginInvoke(new Action(() => longPress = false));
			}
			// The buttons go up elsewhere now; without a release the program would see them held for ever.
			while (reportedButtons.Count > 0)
				ReleaseButton(reportedButtons[^1], e.GetPosition(this), Keyboard.Modifiers);
			if (longPress) {
				// The press was no selection of its own, and the menu's Copy needs the one it took away.
				selecting = false;
				selectionStart = replacedSelection?.start;
				selectionEnd = replacedSelection?.end;
				InvalidateVisual();
			}
		}

		(int column, int row) CellAt(Point p)
			=> (Math.Max(0, (int)(p.X / cellWidth)), Math.Max(0, (int)(p.Y / cellHeight)));

		static ((int column, int row) from, (int column, int row) to) Order((int column, int row) a, (int column, int row) b)
			=> (a.row < b.row || (a.row == b.row && a.column <= b.column)) ? (a, b) : (b, a);

		public bool HasSelection => selectionStart != null && selectionEnd != null && selectionStart != selectionEnd;

		public string SelectedText {
			get {
				if (!HasSelection || snapshot == null)
					return "";
				var (from, to) = Order(selectionStart.Value, selectionEnd.Value);
				return snapshot.GetText(from.column, from.row, to.column, to.row);
			}
		}

		public void SelectRange(int startColumn, int startRow, int endColumn, int endRow)
		{
			selectionStart = (startColumn, startRow);
			selectionEnd = (endColumn, endRow);
			InvalidateVisual();
		}

		public void ClearSelection()
		{
			if (selectionStart == null && selectionEnd == null)
				return;
			selectionStart = selectionEnd = null;
			InvalidateVisual();
		}

		/// <summary>Puts the selection on the clipboard; returns its text ("" and no clipboard change without a selection).</summary>
		public string CopySelection()
		{
			var text = SelectedText;
			if (text.Length > 0)
				SD.Clipboard.SetText(text);
			return text;
		}

		public void PasteFromClipboard()
		{
			if (session != null && SD.Clipboard.GetText() is { Length: > 0 } text) {
				ClearSelection();
				session.Paste(text);
			}
		}

		/// <summary>The buttons whose press the program was told and whose release it still has to get, in the order of their presses.</summary>
		readonly List<int> reportedButtons = new List<int>();
		int wheelRemainder;

		public Point CellCenter(int column, int row) => new Point((column + 0.5) * cellWidth, (row + 0.5) * cellHeight);

		static ushort GhosttyMods(ModifierKeys modifiers)
		{
			ushort mods = 0;
			if ((modifiers & ModifierKeys.Shift) != 0) mods |= 1;
			if ((modifiers & ModifierKeys.Control) != 0) mods |= 2;
			if ((modifiers & ModifierKeys.Alt) != 0) mods |= 4;
			return mods;
		}

		static int GhosttyButton(MouseButton button) => button switch {
			MouseButton.Left => G.MouseButtonLeft,
			MouseButton.Right => G.MouseButtonRight,
			MouseButton.Middle => G.MouseButtonMiddle,
			_ => G.MouseButtonNone
		};

		bool longPress;

		/// <summary>True while a program tracks the mouse; Shift gives it back to the view, as in xterm, and so does a long press,
		/// because a finger has no Shift.</summary>
		bool ProgramOwnsMouse(ModifierKeys modifiers)
			=> !longPress && session != null && session.MouseTrackingEnabled && (modifiers & ModifierKeys.Shift) == 0;

		/// <summary>Reports a pressed button to a program that tracks the mouse; false when the view keeps it.</summary>
		public bool PressButton(int button, Point position, ModifierKeys modifiers)
		{
			if (button == G.MouseButtonLeft) // every left press comes here first, whoever gets it
				replacedSelection = HasSelection ? (selectionStart.Value, selectionEnd.Value) : null;
			if (!ProgramOwnsMouse(modifiers))
				return false;
			reportedButtons.Remove(button);
			reportedButtons.Add(button);
			ReportMouse(G.MouseEventActionPress, button, position, modifiers);
			CaptureMouse(); // the release belongs to the program too, wherever it happens
			return true;
		}

		/// <summary>Reports the release of a button whose press was reported; false for any other.</summary>
		public bool ReleaseButton(int button, Point position, ModifierKeys modifiers)
		{
			if (!reportedButtons.Contains(button))
				return false;
			ReportMouse(G.MouseEventActionRelease, button, position, modifiers);
			reportedButtons.Remove(button);
			if (reportedButtons.Count == 0 && !selecting)
				ReleaseMouseCapture();
			return true;
		}

		/// <summary>Sends a mouse event to the program (position in view pixels); false when the terminal's mode wants none.</summary>
		public bool ReportMouse(int action, int button, Point position, ModifierKeys modifiers)
		{
			if (session == null)
				return false;
			// The encoder works in whole-pixel cells; the view's cells are fractional DIPs. Find the cell first, then
			// express the position in the encoder's cell size so both agree on which cell was hit.
			int cw = Math.Max(1, (int)Math.Round(cellWidth)), ch = Math.Max(1, (int)Math.Round(cellHeight));
			double fx = Math.Max(0, position.X) / cellWidth, fy = Math.Max(0, position.Y) / cellHeight;
			var bytes = session.EncodeMouse(action, button, GhosttyMods(modifiers), (float)(fx * cw), (float)(fy * ch),
				cw, ch, reportedButtons.Count > 0);
			if (bytes == null || bytes.Length == 0)
				return false;
			session.WriteBytes(bytes);
			return true;
		}

		void WheelReport(bool up, Point position, ModifierKeys modifiers)
		{
			ReportMouse(G.MouseEventActionPress, up ? G.MouseButtonFour : G.MouseButtonFive, position, modifiers);
		}

		public void Scroll(int lines)
		{
			if (session == null)
				return;
			ClearSelection();
			session.ScrollBy(lines);
		}

		protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
		{
			base.OnMouseLeftButtonDown(e);
			if (HandleLeftDown(e.GetPosition(this), e.ClickCount, Keyboard.Modifiers))
				e.Handled = true;
		}

		/// <summary>Left button pressed at <paramref name="position"/> (view pixels): report it to a mouse-aware program, else start a selection (double click: word, triple click: line).</summary>
		public bool HandleLeftDown(Point position, int clickCount, ModifierKeys modifiers)
		{
			if (session == null)
				return false;
			if (IsLinkModifier(modifiers) && !session.MouseTrackingEnabled) {
				var linkCell = CellAt(position);
				if (OpenLinkAt(linkCell.column, linkCell.row, launchUrls: true) != null)
					return true; // Ctrl/Cmd+click on a link follows it instead of selecting
			}
			if (PressButton(G.MouseButtonLeft, position, modifiers))
				return true;
			var cell = CellAt(position);
			if (clickCount >= 3 && snapshot != null && cell.row < snapshot.Rows) {
				SelectRange(0, cell.row, snapshot.Columns - 1, cell.row);
				return false;
			}
			if (clickCount == 2 && snapshot != null && cell.row < snapshot.Rows) {
				int from = Math.Min(cell.column, snapshot.Columns - 1), to = from;
				bool Blank(int x) => string.IsNullOrWhiteSpace(snapshot[x, cell.row].Text);
				if (!Blank(from)) {
					while (from > 0 && !Blank(from - 1)) from--;
					while (to < snapshot.Columns - 1 && !Blank(to + 1)) to++;
					SelectRange(from, cell.row, to, cell.row);
				}
				return false;
			}
			selectionStart = selectionEnd = cell;
			selecting = true;
			CaptureMouse();
			InvalidateVisual();
			return false;
		}

		protected override void OnMouseMove(MouseEventArgs e)
		{
			base.OnMouseMove(e);
			UpdateHoveredLink(e.GetPosition(this));
			if (session != null && session.MouseTrackingEnabled && (reportedButtons.Count > 0 || Mouse.LeftButton != MouseButtonState.Pressed)) {
				ReportMouse(G.MouseEventActionMotion, reportedButtons.Count > 0 ? reportedButtons[^1] : G.MouseButtonNone, e.GetPosition(this), Keyboard.Modifiers);
				return;
			}
			if (!selecting)
				return;
			var cell = CellAt(e.GetPosition(this));
			if (snapshot != null)
				cell = (Math.Min(cell.column, snapshot.Columns - 1), Math.Min(cell.row, snapshot.Rows - 1));
			selectionEnd = cell;
			InvalidateVisual();
		}

		protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
		{
			base.OnMouseLeftButtonUp(e);
			if (HandleLeftUp(e.GetPosition(this), Keyboard.Modifiers))
				e.Handled = true;
		}

		public bool HandleLeftUp(Point position, ModifierKeys modifiers)
		{
			if (ReleaseButton(G.MouseButtonLeft, position, modifiers))
				return true;
			if (!selecting)
				return false;
			selecting = false;
			if (reportedButtons.Count == 0)
				ReleaseMouseCapture();
			if (!HasSelection)
				ClearSelection(); // a plain click
			return false;
		}

		protected override void OnMouseWheel(MouseWheelEventArgs e)
		{
			base.OnMouseWheel(e);
			if (HandleWheel(e.Delta, e.GetPosition(this), Keyboard.Modifiers))
				e.Handled = true;
		}

		/// <summary>Wheel movement (positive = up, 120 per notch): mouse report, arrow keys on the alternate screen, else scrollback.</summary>
		public bool HandleWheel(int delta, Point position, ModifierKeys modifiers)
		{
			if (session == null)
				return false;
			if ((modifiers & ModifierKeys.Control) != 0 && !session.MouseTrackingEnabled) {
				TerminalSettings.Zoom(delta > 0 ? 1 : -1); // Ctrl+wheel zooms the font, as in the editor
				return true;
			}
			int notches = Math.Max(1, Math.Abs(delta) / 120);
			if (session.MouseTrackingEnabled) {
				for (int i = 0; i < notches; i++)
					WheelReport(delta > 0, position, modifiers);
			} else if (session.IsAlternateScreen) {
				for (int i = 0; i < 3 * notches; i++) // xterm "alternate scroll": the wheel is the arrow keys on the alternate screen
					HandleKey(delta > 0 ? Key.Up : Key.Down, ModifierKeys.None);
			} else {
				// 3 lines per notch (120); precision devices send small deltas, so keep the remainder until it adds up to a line.
				wheelRemainder += delta;
				int lines = wheelRemainder / 40;
				wheelRemainder -= lines * 40;
				if (lines != 0)
					Scroll(-lines); // wheel up scrolls back
			}
			return true;
		}

		protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); dirty = true; inputMethod.Enter(); }
		protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); dirty = true; inputMethod.Leave(); }

		protected override void OnTextInput(TextCompositionEventArgs e)
		{
			base.OnTextInput(e);
			if (TypeText(e.Text))
				e.Handled = true;
		}

		char pendingSurrogate;

		/// <summary>The key row's waiting Ctrl and Alt, for the key that is pressed now; null without a key row.</summary>
		public Func<ModifierKeys> TakeLatchedModifiers { get; set; }

		/// <summary>Sends typed text to the program. False when there is none to send.</summary>
		public bool TypeText(string text)
		{
			if (session == null || string.IsNullOrEmpty(text))
				return false;
			// On-screen keyboards type an emoji as two events; half of it cannot be sent.
			if (pendingSurrogate != 0) {
				text = pendingSurrogate + text;
				pendingSurrogate = '\0';
			}
			if (char.IsHighSurrogate(text[^1])) {
				pendingSurrogate = text[^1];
				text = text[..^1];
				if (text.Length == 0)
					return true;
			}
			session.ScrollToBottom();
			ClearSelection();
			session.Send(TerminalKeyBar.Apply(TakeLatchedModifiers?.Invoke() ?? ModifierKeys.None, text));
			return true;
		}

		/// <summary>The text on the screen.</summary>
		public string ScreenText => snapshot?.GetText() ?? "";

		protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new TerminalAutomationPeer(this);

		protected override void OnKeyDown(KeyEventArgs e)
		{
			base.OnKeyDown(e);
			var key = e.Key == Key.System ? e.SystemKey : e.Key;
			// A key without a character (Enter, Backspace); a character takes the waiting modifiers when its text arrives.
			var latched = TerminalKeys.TryMap(key, out _, out _, out bool isText) && !isText ? TakeLatchedModifiers?.Invoke() ?? ModifierKeys.None : ModifierKeys.None;
			if (HandleKey(key, Keyboard.Modifiers | latched))
				e.Handled = true;
		}

		/// <summary>
		/// Sends a key to the shell if it is one the terminal owns: non-text keys always, text keys only
		/// with Ctrl/Alt (plain typing and AltGr characters arrive through <see cref="OnTextInput"/>). Cmd/Windows combinations
		/// stay with the IDE, and so do F5 and Ctrl+F5 (<see cref="TerminalShortcuts.IsLeftToIde"/>).
		/// </summary>
		public bool HandleKey(Key key, ModifierKeys modifiers)
		{
			if (session == null)
				return false;
			bool command = (modifiers & ModifierKeys.Windows) != 0;
			switch (TerminalShortcuts.Match(key, modifiers, OperatingSystem.IsMacOS(), ICSharpCode.Core.Presentation.KeyBindingService.Default.Overrides)) {
				case TerminalShortcut.Copy:
					CopySelection();
					return HasSelection || command;
				case TerminalShortcut.ZoomIn:
					TerminalSettings.Zoom(1);
					return true;
				case TerminalShortcut.ZoomOut:
					TerminalSettings.Zoom(-1);
					return true;
				case TerminalShortcut.ZoomReset:
					TerminalSettings.Zoom(0);
					return true;
				case TerminalShortcut.Find:
					FindRequested?.Invoke();
					return true;
				case TerminalShortcut.Paste:
					PasteFromClipboard();
					return true;
				case TerminalShortcut.SelectAll: // selects the whole screen, as the menu's Select All does
					if (snapshot != null)
						SelectRange(0, 0, snapshot.Columns - 1, snapshot.Rows - 1);
					return true;
				case TerminalShortcut.Clear: // as in VS Code on macOS
					session.Clear();
					ClearSelection();
					return true;
				case TerminalShortcut.ScrollPageUp: // page through the scrollback; on the alternate screen the key goes to the program
					if (!session.IsAlternateScreen) {
						Scroll(-Math.Max(1, session.Rows - 1));
						return true;
					}
					break;
				case TerminalShortcut.ScrollPageDown:
					if (!session.IsAlternateScreen) {
						Scroll(Math.Max(1, session.Rows - 1));
						return true;
					}
					break;
				case TerminalShortcut.ScrollToTop: // jump to the top of the scrollback
					if (!session.IsAlternateScreen) {
						Scroll(-int.MaxValue);
						return true;
					}
					break;
				case TerminalShortcut.ScrollToBottom:
					if (!session.IsAlternateScreen) {
						ClearSelection();
						session.ScrollToBottom();
						return true;
					}
					break;
			}
			if (TerminalShortcuts.IsLeftToIde(key, modifiers, session.IsAlternateScreen && !session.HasExited))
				return false;
			if (session.HasExited) {
				// Nothing is listening any more: a key (other than a bare modifier) dismisses the finished terminal.
				if (key is not (Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System))
					CloseRequested?.Invoke();
				return true;
			}
			if (OperatingSystem.IsMacOS() && TerminalKeys.MacLineEditing(key == Key.System ? Key.None : key, modifiers) is { } macSequence) {
				session.ScrollToBottom();
				ClearSelection();
				session.Send(macSequence);
				return true;
			}
			if (command || !TerminalKeys.TryMap(key, out int ghosttyKey, out string text, out bool isText))
				return false;
			bool ctrlOrAlt = (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0;
			// Windows reports AltGr as Ctrl+Alt; its character arrives as text only if this key press is not handled.
			if (isText && (!ctrlOrAlt || ICSharpCode.Core.Presentation.KeyBindingService.IsTypedWithAltGr(key, modifiers)))
				return false;
			session.ScrollToBottom();
			ClearSelection();
			ushort mods = 0;
			if ((modifiers & ModifierKeys.Shift) != 0) mods |= 1;
			if ((modifiers & ModifierKeys.Control) != 0) mods |= 2;
			if ((modifiers & ModifierKeys.Alt) != 0) mods |= 4;
			if (isText && (modifiers & ModifierKeys.Shift) != 0)
				text = text.ToUpperInvariant();
			var bytes = session.EncodeKey(ghosttyKey, mods, text, text != null ? char.ToLowerInvariant(text[0]) : 0u);
			if (bytes == null || bytes.Length == 0)
				return false;
			// libghostty leaves Option as a composing key on macOS; shells expect Alt to be an ESC prefix.
			if (isText && (modifiers & ModifierKeys.Alt) != 0 && bytes[0] != 0x1b)
				bytes = new byte[] { 0x1b }.Concat(bytes).ToArray();
			session.WriteBytes(bytes);
			return true;
		}
	}
}
