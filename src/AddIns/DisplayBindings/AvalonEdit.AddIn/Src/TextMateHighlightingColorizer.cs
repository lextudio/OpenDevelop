// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Workbench;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;
using TextMateSharp.Themes;
using TextMateFontStyle = TextMateSharp.Themes.FontStyle;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Applies TextMate grammar tokens to AvalonEdit visual lines.  The TextMate rule stack is
	/// retained per document line, so multi-line comments and strings are colored correctly even
	/// when AvalonEdit asks to render a later, virtualized line first.
	/// </summary>
	sealed class TextMateHighlightingColorizer : DocumentColorizingTransformer, IDisposable
	{
		readonly TextDocument document;
		readonly TextView textView;
		readonly IGrammar grammar;
		readonly Theme theme;
		readonly SortedDictionary<int, LineTokens> lines = new SortedDictionary<int, LineTokens>();
		const int MaximumCachedLines = 2000;
		const int MaximumLinesTokenizedPerRender = 512;
		static readonly TimeSpan MaximumTokenizeTimePerRender = TimeSpan.FromMilliseconds(100);
		bool failed;
		// One tokenization budget per render pass. A pass is the run of ColorizeLine calls with
		// no more than PassGap between them; every line of the pass shares the same budget.
		static readonly TimeSpan PassGap = TimeSpan.FromMilliseconds(50);
		readonly System.Diagnostics.Stopwatch passBudget = new System.Diagnostics.Stopwatch();
		long lastActivityTicks;
		bool redrawScheduled;

		/// <summary>Raised once, on the UI thread, after tokenization failed and the colorizer disabled itself.</summary>
		public event EventHandler Failed;

		internal TextMateHighlightingColorizer(TextDocument document, TextView textView, IGrammar grammar, Theme theme)
		{
			this.document = document;
			this.textView = textView;
			this.grammar = grammar;
			this.theme = theme;
			document.Changed += DocumentChanged;
		}

		public static TextMateHighlightingColorizer TryCreate(IDocument document, TextView textView)
		{
			if (!(document is TextDocument textDocument) || string.IsNullOrEmpty(document.FileName))
				return null;

			return TextMateGrammarService.TryCreate(textDocument, textView, Path.GetExtension(document.FileName));
		}

		void DocumentChanged(object sender, DocumentChangeEventArgs e)
		{
			int firstChangedLine = document.GetLineByOffset(Math.Min(e.Offset, document.TextLength)).LineNumber;
			foreach (int lineNumber in lines.Keys.Where(lineNumber => lineNumber >= firstChangedLine).ToArray())
				lines.Remove(lineNumber);
		}

		public void Dispose()
		{
			document.Changed -= DocumentChanged;
			lines.Clear();
		}

		protected override void ColorizeLine(DocumentLine line)
		{
			if (failed)
				return;
			try {
				var tokens = GetTokens(line.LineNumber);
				foreach (var token in tokens.Tokens) {
					var style = GetStyle(token.Scopes);
					var rule = style.Rule;
					if (rule == null || (rule.foreground == 0 && rule.fontStyle == TextMateFontStyle.NotSet))
						continue;

					int start = line.Offset + Math.Min(token.StartIndex, line.Length);
					int end = line.Offset + Math.Min(token.EndIndex, line.Length);
					if (end <= start)
						continue;

					var brush = style.Brush;
					ChangeLinePart(start, end, element => ApplyTheme(element, rule, brush));
				}
			} catch (Exception ex) {
				Fail(ex);
			}
		}

		// ITokenizeLineResult does not expose StoppedEarly; the public property sits on the
		// package's internal implementation, so read it reflectively (false when absent).
		static System.Reflection.PropertyInfo stoppedEarlyProperty;
		static bool StoppedEarly(ITokenizeLineResult result)
		{
			var property = stoppedEarlyProperty ?? (stoppedEarlyProperty = result.GetType().GetProperty("StoppedEarly"));
			return property != null && property.GetValue(result) is true;
		}

		void Fail(Exception ex)
		{
			if (failed)
				return;
			failed = true;
			LoggingService.Warn($"TextMate tokenization failed for '{document.FileName}': {ex}");
			document.Changed -= DocumentChanged;
			lines.Clear();
			// ColorizeLine runs inside rendering: change the transformer list afterwards.
			textView.Dispatcher.BeginInvoke(new Action(() => {
				textView.LineTransformers.Remove(this);
				Failed?.Invoke(this, EventArgs.Empty);
			}));
		}

		/// <summary>Test hook: behaves as if tokenization had thrown.</summary>
		internal void SimulateFailure() => Fail(new InvalidOperationException("Simulated TextMate failure."));

		LineTokens GetTokens(int lineNumber)
		{
			if (lines.TryGetValue(lineNumber, out var result))
				return result;

			IStateStack state = StateStack.NULL;
			int firstMissingLine = 1;
			foreach (var cachedLine in lines.Reverse()) {
				if (cachedLine.Key >= lineNumber)
					continue;
				state = cachedLine.Value.NextState;
				firstMissingLine = cachedLine.Key + 1;
				break;
			}

			// Rendering is on the UI thread. Do not synchronously walk an entire large file
			// merely because a virtualized line is first requested near its end.
			int lastLineToTokenize = Math.Min(lineNumber, firstMissingLine + MaximumLinesTokenizedPerRender - 1);
			long now = System.Diagnostics.Stopwatch.GetTimestamp();
			if (!passBudget.IsRunning || TimeSpan.FromSeconds((now - lastActivityTicks) / (double)System.Diagnostics.Stopwatch.Frequency) > PassGap)
				passBudget.Restart();
			for (int current = firstMissingLine; current <= lastLineToTokenize; current++) {
				if (passBudget.Elapsed > MaximumTokenizeTimePerRender) {
					lastActivityTicks = System.Diagnostics.Stopwatch.GetTimestamp();
					ScheduleRedraw();
					return LineTokens.Empty;
				}
				var line = document.GetLineByNumber(current);
				var resultForLine = grammar.TokenizeLine(document.GetText(line), state, TimeSpan.FromMilliseconds(50));
				// A line cut short by the timeout carries truncated tokens and a mid-line rule
				// stack; caching it would mis-color every later line. Treat it as a failure.
				if (StoppedEarly(resultForLine))
					throw new TimeoutException($"TextMate tokenization of line {current} exceeded its time limit.");
				state = resultForLine.RuleStack;
				lines[current] = new LineTokens(resultForLine.Tokens, state);
			}
			// Trim the entries farthest from the requested line, never the one just computed.
			while (lines.Count > MaximumCachedLines) {
				int first = lines.Keys.First(), last = lines.Keys.Last();
				lines.Remove(Math.Abs(lineNumber - first) >= Math.Abs(last - lineNumber) ? first : last);
			}
			lastActivityTicks = System.Diagnostics.Stopwatch.GetTimestamp();
			if (lastLineToTokenize != lineNumber) {
				ScheduleRedraw();
				return LineTokens.Empty;
			}
			return lines[lineNumber];
		}

		// Lines left untokenized by the budget are retried in a later pass.
		void ScheduleRedraw()
		{
			if (redrawScheduled || failed)
				return;
			redrawScheduled = true;
			textView.Dispatcher.BeginInvoke(new Action(() => {
				redrawScheduled = false;
				// The next pass must get a fresh budget even though it starts within PassGap
				// of the last activity; otherwise an exhausted budget would repost forever.
				passBudget.Reset();
				if (!failed)
					textView.Redraw();
			}), System.Windows.Threading.DispatcherPriority.Background);
		}

		internal IEnumerable<TokenColor> GetTokenColors(int lineNumber)
		{
			var line = document.GetLineByNumber(lineNumber);
			return GetTokens(lineNumber).Tokens.Select(token => {
				var rule = GetThemeRule(token.Scopes);
				return new TokenColor(
					document.GetText(line.Offset + token.StartIndex, Math.Max(0, Math.Min(token.EndIndex, line.Length) - token.StartIndex)),
					rule == null || rule.foreground == 0 ? null : theme.GetColor(rule.foreground));
			});
		}

		sealed class TokenStyle
		{
			public TokenStyle(ThemeTrieElementRule rule, Brush brush) { Rule = rule; Brush = brush; }
			public ThemeTrieElementRule Rule { get; }
			public Brush Brush { get; }
		}

		// Theme matching and brush creation are per scope stack, not per token occurrence.
		readonly Dictionary<string, TokenStyle> styles = new Dictionary<string, TokenStyle>();

		// Resolves colours here, inside ColorizeLine's try, so an unparsable theme colour fails
		// (and disables the colorizer) rather than surfacing later in AvalonEdit's render pass.
		TokenStyle GetStyle(IList<string> scopes)
		{
			string key = string.Join(" ", scopes);
			if (!styles.TryGetValue(key, out var style)) {
				var rule = GetThemeRule(scopes);
				style = new TokenStyle(rule, rule == null ? null : CreateBrush(rule));
				styles[key] = style;
			}
			return style;
		}

		ThemeTrieElementRule GetThemeRule(IList<string> scopes)
		{
			var matches = theme.Match(scopes);
			// Theme.Match returns rules in descending specificity, beginning with the
			// innermost scope.  The first rule is therefore the VS Code/TextMate rule
			// which actually colors this token.
			return matches.Count == 0 ? null : matches[0];
		}

		Brush CreateBrush(ThemeTrieElementRule rule)
		{
			if (rule.foreground == 0)
				return null;
			string color = theme.GetColor(rule.foreground);
			if (string.IsNullOrEmpty(color))
				return null;
			var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
			brush.Freeze();
			return brush;
		}

		static void ApplyTheme(VisualLineElement element, ThemeTrieElementRule rule, Brush brush)
		{
			var properties = element.TextRunProperties;
			if (brush != null)
				properties.SetForegroundBrush(brush);
			if ((rule.fontStyle & TextMateFontStyle.Italic) != 0)
				properties.SetTypeface(new Typeface(properties.Typeface.FontFamily, FontStyles.Italic, properties.Typeface.Weight, properties.Typeface.Stretch));
			if ((rule.fontStyle & TextMateFontStyle.Bold) != 0)
				properties.SetTypeface(new Typeface(properties.Typeface.FontFamily, properties.Typeface.Style, FontWeights.Bold, properties.Typeface.Stretch));
		}

		sealed class LineTokens
		{
			public static readonly LineTokens Empty = new LineTokens(Array.Empty<IToken>(), StateStack.NULL);
			public LineTokens(IToken[] tokens, IStateStack nextState)
			{
				Tokens = tokens;
				NextState = nextState;
			}

			public IToken[] Tokens { get; }
			public IStateStack NextState { get; }
		}

		internal sealed class TokenColor
		{
			public TokenColor(string text, string foreground) { Text = text; Foreground = foreground; }
			public string Text { get; }
			public string Foreground { get; }
		}
	}

	/// <summary>
	/// Creates TextMate registries from built-in grammars plus explicitly declared AddIn packages.
	/// AddIn registrations win for their declared extensions; this makes an override intentional
	/// and prevents a grammar package from unexpectedly claiming every extension in the editor.
	/// </summary>
	static class TextMateGrammarService
	{
		static readonly Dictionary<CacheKey, Cache> caches = new Dictionary<CacheKey, Cache>();
		static IReadOnlyList<TextMateGrammarRegistration> registrations;

		static IReadOnlyList<TextMateGrammarRegistration> LoadRegistrations()
		{
			var all = AddInTree.BuildItems<TextMateGrammarRegistration>(TextMateGrammarDoozer.Path, null, false).Where(registration => registration != null).ToArray();
			// The first registration in AddIn-tree order wins an extension; make shadowing visible.
			var claimed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var registration in all) {
				foreach (var extension in registration.Extensions) {
					if (claimed.TryGetValue(extension, out var winner))
						LoggingService.Warn($"TextMate grammar '{registration.Id}' also claims '{extension}', which '{winner}' already handles; '{winner}' is used.");
					else
						claimed[extension] = registration.Id;
				}
			}
			return all;
		}

		public static TextMateHighlightingColorizer TryCreate(TextDocument document, TextView textView, string extension)
		{
			try {
				var allRegistrations = registrations ?? (registrations = LoadRegistrations());
				// Test-only fixtures (id ending ".IntegrationFixture...") are honoured only under OD_TEST_MODE.
				bool testMode = Environment.GetEnvironmentVariable("OD_TEST_MODE") == "1";
				var registrationForExtension = allRegistrations.FirstOrDefault(registration =>
					registration.HandlesExtension(extension) && (testMode || !registration.Id.Contains(".IntegrationFixture")));
				if (registrationForExtension == null)
					return null;

				ThemeName theme = IdeThemeService.CurrentTheme == IdeThemeService.Dark ? ThemeName.DarkPlus : ThemeName.LightPlus;
				var key = new CacheKey(theme, registrationForExtension.Id);
				if (!caches.TryGetValue(key, out var cache)) {
					var options = new RegistryOptions(theme);
					try {
						string packageJson = Path.Combine(registrationForExtension.PackageDirectory, "package.json");
					if (!File.Exists(packageJson)) {
						LoggingService.Warn($"TextMate grammar '{registrationForExtension.Id}' was ignored because '{packageJson}' does not exist.");
						return null;
					}
						options.LoadFromLocalFile(registrationForExtension.Id, packageJson);
					} catch (Exception ex) {
						LoggingService.Warn($"Failed to load TextMate grammar package '{registrationForExtension.Id}': {ex}");
						return null;
					}
					cache = new Cache(options, registrationForExtension, new Registry(options));
					caches.Add(key, cache);
				}

				// Packages bundled by TextMateSharp are dependencies for registered packages;
				// they do not opt the whole editor into TextMate. Only an AddIn declaration
				// may claim an extension, leaving existing AvalonEdit definitions authoritative.
				string scope = cache.Options.GetScopeByLanguageId(cache.Registration.LanguageId);
				if (string.IsNullOrEmpty(scope))
					return null;

				var grammar = cache.Registry.LoadGrammar(scope);
				return grammar == null ? null : new TextMateHighlightingColorizer(document, textView, grammar, cache.Registry.GetTheme());
			} catch (Exception ex) {
				LoggingService.Warn($"Failed to create TextMate highlighting for '{extension}': {ex}");
				return null;
			}
		}

		sealed class Cache {
			public Cache(RegistryOptions options, TextMateGrammarRegistration registration, Registry registry) { Options = options; Registration = registration; Registry = registry; }
			public RegistryOptions Options { get; }
			public TextMateGrammarRegistration Registration { get; }
			public Registry Registry { get; }
		}

		readonly struct CacheKey : IEquatable<CacheKey>
		{
			public CacheKey(ThemeName theme, string registrationId) { Theme = theme; RegistrationId = registrationId; }
			readonly ThemeName Theme;
			readonly string RegistrationId;
			public bool Equals(CacheKey other) => Theme == other.Theme && RegistrationId == other.RegistrationId;
			public override bool Equals(object obj) => obj is CacheKey other && Equals(other);
			public override int GetHashCode() => ((int)Theme * 397) ^ RegistrationId.GetHashCode();
		}
	}
}
