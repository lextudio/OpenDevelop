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
using System.ComponentModel;
using System.Runtime.Serialization;
using System.Windows.Data;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using LeXtudio.OpenDevelop.VSEditor;

namespace ICSharpCode.AvalonEdit.AddIn.Options
{
	[Serializable]
	public class CodeEditorOptions : TextEditorOptions, ITextEditorOptions, ICodeEditorOptions
	{
		static readonly Lazy<CodeEditorOptions> instance = new Lazy<CodeEditorOptions>(Load);

		// True while the stored settings are being read. Every property that changes persists the whole object, and the
		// default instance handed to PropertyService.Get is built (HighlightCurrentLine = true changes a property) before
		// Get reads the stored value: persisting then replaced the stored settings with the defaults, so the stored settings
		// never loaded. Nothing is persisted until loading is over.
		static bool loadingStoredSettings;

		static CodeEditorOptions Load()
		{
			loadingStoredSettings = true;
			try {
				// The indentation settings live in the editor option registry (see IndentationOptionsFacade); this IDE's
				// own defaults go in first so that stored settings, loaded next, override them.
				IndentationOptionsFacade.SeedDefaults(
					AvalonEditorOptionsFactoryService.Default.GlobalOptions,
					convertTabsToSpaces: false, indentationSize: 4, useSmartIndentation: true);
				ViewToggleOptionsFacade.SeedDefaults(AvalonEditorOptionsFactoryService.Default.GlobalOptions, showLineNumbers: true);
				var options = SD.PropertyService.Get("CodeEditorOptions", new CodeEditorOptions());
				// Profiles written before OpenMono store the old default explicitly, so a changed
				// compiled-in default would never reach them. A stored Consolas/Menlo is
				// indistinguishable from a deliberate choice; the migration treats it as unset.
				if (FontService.IsLegacyPlatformDefault(options.FontFamily)) {
					options.FontFamily = FontService.DefaultCodeEditorFamily;
					// The object is fully loaded at this point (Get returned before the migration),
					// so writing it back is safe and stops the migration from repeating every start.
					SD.PropertyService.Set("CodeEditorOptions", options);
				}
				return options;
			} finally {
				loadingStoredSettings = false;
			}
		}

		public CodeEditorOptions()
		{
			HighlightCurrentLine = true;
		}
		
		public static CodeEditorOptions Instance {
			get { return instance.Value; }
		}
		
		protected override void OnPropertyChanged(PropertyChangedEventArgs e)
		{
			base.OnPropertyChanged(e);
			if (!loadingStoredSettings)
				SD.PropertyService.Set("CodeEditorOptions", this);
		}
		
		// always support scrolling below the end of the document - it's better when folding is enabled
		[DefaultValue(true)]
		public override bool AllowScrollBelowDocument {
			get { return true; }
			set {
				if (value == false)
					throw new NotSupportedException();
			}
		}
		
		// ConvertTabsToSpaces, IndentationSize and UseSmartIndentation are not stored here: they are values of the editor
		// option registry, which the editor's own code (and any extension written against the VS editor API) reads. This
		// class keeps their names, the serialized form and the change notification for the editor control.
		[NonSerialized]
		IndentationOptionsFacade indentation;

		IndentationOptionsFacade Indentation {
			get {
				if (indentation == null) {
					var facade = new IndentationOptionsFacade(AvalonEditorOptionsFactoryService.Default.GlobalOptions);
					facade.PropertyChanged += (sender, e) => OnPropertyChanged(e);
					indentation = facade;
				}
				return indentation;
			}
		}

		[NonSerialized]
		ViewToggleOptionsFacade viewToggles;

		ViewToggleOptionsFacade ViewToggles {
			get {
				if (viewToggles == null) {
					var facade = new ViewToggleOptionsFacade(AvalonEditorOptionsFactoryService.Default.GlobalOptions);
					facade.PropertyChanged += (sender, e) => OnPropertyChanged(e);
					viewToggles = facade;
				}
				return viewToggles;
			}
		}

		[DefaultValue(false)]
		public override bool ConvertTabsToSpaces {
			get { return Indentation.ConvertTabsToSpaces; }
			set { Indentation.ConvertTabsToSpaces = value; }
		}

		[DefaultValue(4)]
		public override int IndentationSize {
			get { return Indentation.IndentationSize; }
			set { Indentation.IndentationSize = value; }
		}

		// FontService returns OpenMono only when the font stack actually loaded it (the bundled
		// family must be registered before the first font enumeration) and the platform default
		// otherwise. A bare "Consolas" is blank text outside Windows: librewpf's portable font
		// loader cannot resolve it, which disqualifies WPF's SimpleTextLine fast path (see
		// MS/internal/TextFormatting/SimpleTextLine.cs's CreateSimpleTextRun) and falls through to
		// FullTextLine, whose native Line Services are not ported to macOS/Linux yet - the result is
		// silently blank text, not an exception. Menlo is preinstalled on every Mac.
		string fontFamily = FontService.DefaultCodeEditorFamily;
		
		public string FontFamily {
			get { return fontFamily; }
			set {
				if (fontFamily != value) {
					fontFamily = value;
					OnPropertyChanged("FontFamily");
				}
			}
		}
		
		double fontSize = 13.0;
		
		[DefaultValue(13.0)]
		public double FontSize {
			get { return fontSize; }
			set {
				if (fontSize != value) {
					fontSize = value;
					OnPropertyChanged("FontSize");
				}
			}
		}

		bool enableFontLigatures;

		/// <summary>
		/// Passes Standard/Contextual ligatures and contextual alternates to the text formatter.
		/// Off by default: OpenMono's 55 calt sequences keep their cell count, but ligatures are a
		/// readability preference and some fonts draw them poorly at small sizes.
		/// </summary>
		[DefaultValue(false)]
		public bool EnableFontLigatures {
			get { return enableFontLigatures; }
			set {
				if (enableFontLigatures != value) {
					enableFontLigatures = value;
					OnPropertyChanged("EnableFontLigatures");
				}
			}
		}
		
		[DefaultValue(true)]
		public bool ShowLineNumbers {
			get { return ViewToggles.ShowLineNumbers; }
			set { ViewToggles.ShowLineNumbers = value; }
		}

		// The AppContext switch OpenAvalon reads (ProGPU.Wpf.Interop.PortablePrimarySelection.EnableSwitchName). OpenAvalon
		// registers the primary selection on Linux only, so elsewhere the switch changes nothing.
		const string PrimarySelectionSwitch = "LibreWPF.EnablePrimarySelection";

		bool middleClickPastesSelection;
		/// <summary>
		/// On Linux, selected text becomes the X11/Wayland primary selection and a middle click pastes it, in the code
		/// editor and in every other text box of the IDE. Off by default: Windows and macOS have no such behaviour.
		/// </summary>
		[DefaultValue(false)]
		public bool MiddleClickPastesSelection {
			get { return middleClickPastesSelection; }
			set {
				AppContext.SetSwitch(PrimarySelectionSwitch, value);
				if (middleClickPastesSelection != value) {
					middleClickPastesSelection = value;
					OnPropertyChanged("MiddleClickPastesSelection");
				}
			}
		}

		bool showMinimap = false;
		[DefaultValue(false)]
		public bool ShowMinimap {
			get { return showMinimap; }
			set {
				if (showMinimap != value) {
					showMinimap = value;
					OnPropertyChanged("ShowMinimap");
				}
			}
		}
		
		[DefaultValue(true)]
		public bool EnableChangeMarkerMargin {
			get { return ViewToggles.EnableChangeMarkerMargin; }
			set { ViewToggles.EnableChangeMarkerMargin = value; }
		}
		
		[DefaultValue(false)]
		public bool WordWrap {
			get { return ViewToggles.WordWrap; }
			set { ViewToggles.WordWrap = value; }
		}
		
		[DefaultValue(true)]
		public bool CtrlClickGoToDefinition {
			get { return ViewToggles.CtrlClickGoToDefinition; }
			set { ViewToggles.CtrlClickGoToDefinition = value; }
		}
		
		[DefaultValue(true)]
		public bool MouseWheelZoom {
			get { return ViewToggles.MouseWheelZoom; }
			set { ViewToggles.MouseWheelZoom = value; }
		}
		
		[DefaultValue(true)]
		public bool UnderlineErrors {
			get { return ViewToggles.UnderlineErrors; }
			set { ViewToggles.UnderlineErrors = value; }
		}
		
		[DefaultValue(true)]
		public bool HighlightBrackets {
			get { return ViewToggles.HighlightBrackets; }
			set { ViewToggles.HighlightBrackets = value; }
		}
		
		bool highlightSymbol = true;
		
		[DefaultValue(true)]
		public bool HighlightSymbol {
			get { return highlightSymbol; }
			set {
				if (highlightSymbol != value) {
					highlightSymbol = value;
					OnPropertyChanged("HighlightSymbol");
				}
			}
		}
		
		bool showInlayHints = true;

		/// <summary>Parameter names and types that a language server adds between the characters of the text.</summary>
		[DefaultValue(true)]
		public bool ShowInlayHints {
			get { return showInlayHints; }
			set {
				if (showInlayHints != value) {
					showInlayHints = value;
					OnPropertyChanged("ShowInlayHints");
				}
			}
		}

		bool enableAnimations = true;
		
		[DefaultValue(true)]
		public bool EnableAnimations {
			get { return enableAnimations; }
			set {
				if (enableAnimations != value) {
					enableAnimations = value;
					OnPropertyChanged("EnableAnimations");
				}
			}
		}
		
		[DefaultValue(true)]
		public bool UseSmartIndentation {
			get { return Indentation.UseSmartIndentation; }
			set { Indentation.UseSmartIndentation = value; }
		}
		
		[DefaultValue(true)]
		public bool EnableFolding {
			get { return ViewToggles.EnableFolding; }
			set { ViewToggles.EnableFolding = value; }
		}
		
		[DefaultValue(true)]
		public bool EnableQuickClassBrowser {
			get { return ViewToggles.EnableQuickClassBrowser; }
			set { ViewToggles.EnableQuickClassBrowser = value; }
		}

		bool enableOpenLens = true;

		/// <summary>OpenLens-style "N references | M implementations" annotations above declarations
		/// (doc/technotes/codelens.md). Off by user preference disables the annotation entirely -
		/// distinct from a language's Binding being disabled, which already stops it via
		/// LanguageServiceRegistry regardless of this setting.</summary>
		[DefaultValue(true)]
		public bool EnableOpenLens {
			get { return enableOpenLens; }
			set {
				if (enableOpenLens != value) {
					enableOpenLens = value;
					OnPropertyChanged("EnableOpenLens");
				}
			}
		}

		bool enableInlineCompletion = true;

		/// <summary>
		/// Grey "ghost text" suggestions from an installed inline completion source (doc/technotes/inline-completion.md):
		/// Alt+\ asks for one, Tab inserts it. Without a source installed this does nothing.
		/// </summary>
		[DefaultValue(true)]
		public bool EnableInlineCompletion {
			get { return enableInlineCompletion; }
			set {
				if (enableInlineCompletion != value) {
					enableInlineCompletion = value;
					OnPropertyChanged("EnableInlineCompletion");
				}
			}
		}

		bool automaticInlineCompletion;

		/// <summary>Also ask for a suggestion when typing pauses. Off by default: every request spends the agent's quota.</summary>
		[DefaultValue(false)]
		public bool AutomaticInlineCompletion {
			get { return automaticInlineCompletion; }
			set {
				if (automaticInlineCompletion != value) {
					automaticInlineCompletion = value;
					OnPropertyChanged("AutomaticInlineCompletion");
				}
			}
		}

		string inlineCompletionSource = string.Empty;

		/// <summary>The id of the inline completion source to use when several apply; empty for the first.</summary>
		[DefaultValue("")]
		public string InlineCompletionSource {
			get { return inlineCompletionSource; }
			set {
				value ??= string.Empty;
				if (inlineCompletionSource != value) {
					inlineCompletionSource = value;
					OnPropertyChanged("InlineCompletionSource");
				}
			}
		}

		string lightSyntaxTheme = TextMateThemes.DefaultLight;

		/// <summary>The TextMate colour theme used for syntax highlighting while the IDE is light.</summary>
		[DefaultValue(TextMateThemes.DefaultLight)]
		public string LightSyntaxTheme {
			get { return lightSyntaxTheme; }
			set {
				if (lightSyntaxTheme != value) {
					lightSyntaxTheme = value;
					OnPropertyChanged("LightSyntaxTheme");
				}
			}
		}

		/// <summary>
		/// Points a side that uses the custom theme with option value <paramref name="optionValue"/> back at that side's
		/// default. Call it when the theme is deleted: otherwise a later theme that gets the same id would be selected.
		/// </summary>
		public void ForgetSyntaxTheme(string optionValue)
		{
			if (LightSyntaxTheme == optionValue)
				LightSyntaxTheme = TextMateThemes.DefaultLight;
			if (DarkSyntaxTheme == optionValue)
				DarkSyntaxTheme = TextMateThemes.DefaultDark;
		}

		string darkSyntaxTheme = TextMateThemes.DefaultDark;

		/// <summary>The TextMate colour theme used for syntax highlighting while the IDE is dark.</summary>
		[DefaultValue(TextMateThemes.DefaultDark)]
		public string DarkSyntaxTheme {
			get { return darkSyntaxTheme; }
			set {
				if (darkSyntaxTheme != value) {
					darkSyntaxTheme = value;
					OnPropertyChanged("DarkSyntaxTheme");
				}
			}
		}

		string disabledOpenLensProviders = string.Empty;

		/// <summary>
		/// Comma-separated <see cref="ICSharpCode.SharpDevelop.LanguageServices.OpenLens.IOpenLensProvider.Id"/>
		/// values to suppress (doc/technotes/openlens.md §16 "Provider-specific options are
		/// contributed by their AddIns"). Stored as a plain string, not a collection, because the
		/// set of registered provider ids is only known at runtime (each AddIn registers its own),
		/// so this property alone can't offer a checkbox list at options-panel-XAML-authoring time -
		/// <see cref="IsOpenLensProviderEnabled"/> is the data-layer piece a future options panel
		/// would enumerate <c>OpenLensProviderRegistry</c> and bind to; no such panel exists yet.
		/// </summary>
		[DefaultValue("")]
		public string DisabledOpenLensProviders {
			get { return disabledOpenLensProviders; }
			set {
				value = value ?? string.Empty;
				if (disabledOpenLensProviders != value) {
					disabledOpenLensProviders = value;
					OnPropertyChanged("DisabledOpenLensProviders");
				}
			}
		}

		public bool IsOpenLensProviderEnabled(string providerId)
		{
			foreach (var id in disabledOpenLensProviders.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
				if (string.Equals(id, providerId, StringComparison.OrdinalIgnoreCase))
					return false;
			}
			return true;
		}

		bool showHiddenDefinitions = false;
		
		[DefaultValue(false)]
		public bool ShowHiddenDefinitions {
			get { return showHiddenDefinitions; }
			set {
				if (showHiddenDefinitions != value) {
					showHiddenDefinitions = value;
					OnPropertyChanged("ShowHiddenDefinitions");
				}
			}
		}
		
		public void BindToTextEditor(TextEditor editor)
		{
			editor.Options = this;
			editor.SetBinding(TextEditor.FontFamilyProperty, new Binding("FontFamily") { Source = this, Converter = FontFamilyRenderingConverter.Instance });
			editor.SetBinding(TextEditor.FontSizeProperty, new Binding("FontSize") { Source = this });
			editor.SetBinding(TextEditor.ShowLineNumbersProperty, new Binding("ShowLineNumbers") { Source = this });
			editor.SetBinding(EditorMinimap.IsShownProperty, new Binding("ShowMinimap") { Source = this });
			editor.SetBinding(TextEditor.WordWrapProperty, new Binding("WordWrap") { Source = this });

			editor.TextArea.TextView.LineTransformers.Add(new FontLigatureTransformer(this));
			PropertyChangedEventHandler ligatureChanged = (_, e) => {
				if (e.PropertyName == nameof(EnableFontLigatures))
					editor.TextArea.TextView.Redraw();
			};
			// Editors can be unloaded and loaded again when their pane is rearranged.
			// Reattach on load without retaining an unloaded editor through this singleton.
			editor.Loaded += (_, _) => {
				PropertyChanged -= ligatureChanged;
				PropertyChanged += ligatureChanged;
				editor.TextArea.TextView.Redraw();
			};
			editor.Unloaded += (_, _) => PropertyChanged -= ligatureChanged;
			if (editor.IsLoaded)
				PropertyChanged += ligatureChanged;
		}
		
		bool autoInsertBlockEnd = true;
		
		[DefaultValue(true)]
		public bool AutoInsertBlockEnd {
			get { return autoInsertBlockEnd; }
			set {
				if (autoInsertBlockEnd != value) {
					autoInsertBlockEnd = value;
					OnPropertyChanged("AutoInsertBlockEnd");
				}
			}
		}
		
		int ITextEditorOptions.VerticalRulerColumn {
			get { return ColumnRulerPosition; }
		}
	}
}
