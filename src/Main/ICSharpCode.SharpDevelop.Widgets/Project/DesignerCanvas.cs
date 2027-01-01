// Shared visual-designer canvas shell. Every designer backend (WinForms, WPF, WinUI/Uno, GTK 4,
// MewUI) hosts
// its rendered design surface in this control so the surrounding chrome - the toolbar (zoom,
// design-size preset, fit, gridlines, design theme), the empty-canvas edge pattern, and the
// toolbar theme - looks and behaves identically across all five. The backend-specific surface
// (frame + selection + gestures) goes into <see cref="ContentHost"/>.
//
// Two themes are in play:
//  - the IDE theme (ApplyIdeTheme) drives the empty-canvas edge color around the design bitmap;
//  - the design theme (ApplyDesignTheme) drives the toolbar chrome (the designer can render its
//    page Light or Dark independently of the IDE).
//
// The design theme is chosen from a combo box that starts with the universal Light/Dark pair
// and can be replaced by the backend with the themes the design actually carries - for WinUI/Uno
// that is the set of ResourceDictionary.ThemeDictionaries keys hoisted from the app's App.xaml
// (see AppResourceBuilder), so the designer's theme list always mirrors the app under design
// instead of hardcoding two entries.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Automation;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Designer.Presentation;

namespace ICSharpCode.SharpDevelop.Widgets
{
	[Flags]
	public enum DesignerCanvasCapabilities
	{
		None = 0,
		Zoom = 1,
		Fit = 2,
		Gridlines = 4,
		Theme = 8,
		ShowNames = 16,
		DesignSize = 32,
		StatusBar = 64,
		VisualStates = 128,
		ComponentTray = 256,
		/// <summary>Raster/snapline placement toggles and raster width. Deliberately not part of
		/// <see cref="All"/>: a designer opts in only once its drag path honors them.</summary>
		Snapping = 512,
		/// <summary>The renderer's own live window can be shown over the canvas (native-live).
		/// Deliberately not part of <see cref="All"/>: only a runtime that hosts the design in a real
		/// window offers it, and the designer opts in when its runtime reports the capability.</summary>
		NativeLive = 1024,
		/// <summary>The preview can show the app's design-time binding values instead of placeholders.
		/// Deliberately not part of <see cref="All"/>: only a runtime whose renderer can evaluate
		/// bindings offers it, and the designer opts in when its runtime reports the capability.</summary>
		LiveBindings = 2048,
		All = Zoom | Fit | Gridlines | Theme | ShowNames | DesignSize | StatusBar | VisualStates | ComponentTray
	}

	public class DesignerCanvas : ContentControl
	{
		/// <summary>Bounds for absolute design zoom.  The state belongs to the shared canvas so
		/// every designer presents the same Fit/absolute-zoom contract.</summary>
		public const double MinZoom = 0.1;
		public const double MaxZoom = 16.0;
		static readonly double[] ZoomPresets = { 0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 4.0 };
		static readonly string[] ZoomLabels = { "Fit", "25%", "50%", "75%", "100%", "125%", "150%", "200%", "400%" };
		readonly GridlineOverlay gridlineOverlay = new();
		readonly GridlineOverlay rasterOverlay = new() { MinimumSpacing = 16, LineBrush = new SolidColorBrush(Color.FromRgb(0x37, 0x8A, 0xDD)) };
		bool showRaster;
		bool showsRasterWhileDragging;
		(double Width, double Height, double Scale) gridlineArea;
		bool syncingZoomCombo;
		// Fit is a mode, not a scale.  Outside Fit, zoomScale is absolute: 1.0 is 100%.
		protected bool fitMode;
		protected double zoomScale = 1.0;
		protected double panX;
		protected double panY;
		bool showGridlines;
		readonly Grid root = new Grid();
		readonly StackPanel toolbar = new StackPanel { Orientation = Orientation.Horizontal };
		readonly Button fitButton;
		readonly ToggleButton gridButton;
		readonly ComboBox themeCombo;
		readonly ToggleButton namesButton;
		readonly ToggleButton rasterButton;
		readonly ToggleButton snaplinesButton;
		readonly ToggleButton nativeLiveButton;
		readonly ToggleButton liveBindingsButton;
		readonly ComboBox rasterWidthCombo;
		bool syncingNativeLive;
		bool syncingLiveBindings;
		bool syncingRasterWidth;
		// At most one non-preset width (e.g. a persisted custom value) is shown alongside the presets.
		int? customRasterWidth;
		static readonly int[] RasterWidthPresets = { 4, 5, 8, 10, 12, 16, 20 };
		/// <summary>Holds one combo per VisualStateGroup; collapsed whenever the document declares
		/// none, which is the overwhelmingly common case.</summary>
		readonly StackPanel statesPanel = new StackPanel { Orientation = Orientation.Horizontal };
		bool syncingStates;
		// True while the overlay below belongs to a VisualState switch rather than a design load,
		// so the switch's own snapshot can end it without disturbing a load in progress.
		bool loadingForVisualState;
		// Monotonic count of VisualState-switch overlays shown. A switch can complete between two
		// status polls, but this counter can never be missed - see VisualStateLoadingShownCount.
		int visualStateLoadingShown;
		readonly TextBlock backendLabel;
		// A TextBox (not a TextBlock) so a long diagnostic message can be selected/copied out of
		// the app - the same reasoning WinUIXamlDesignerViewContent's own status control used to
		// have before every backend's status bar was unified into this shared control.
		// Background is NOT Transparent (as it once was): this row shares `root`'s Grid cell
		// stack with the empty-canvas EdgePattern (see the constructor's own comment on
		// SetResourceReference(Panel.BackgroundProperty, "EdgePattern") below), which now that it
		// actually renders (see wpf-designer.md's 2026-09-14 EdgePattern entry) would otherwise show
		// its dot pattern straight through this status strip - IDE chrome, not part of the design
		// canvas, so it should look like the toolbar above it, not like the canvas backdrop.
		//
		// The 8/4px spacing is Padding, NOT Margin: a Margin sits OUTSIDE the TextBox's own
		// rendered bounds (and therefore outside its Background), leaving a thin strip of the
		// Grid cell - still row 2, still painted by `root`'s EdgePattern behind it - uncovered
		// around every edge of the text. Padding is drawn inside the control's own Border/
		// Background, so the TextBox (Stretch-aligned by default, same as any Control) now fully
		// covers its Grid cell edge to edge with no gap left for the pattern to show through.
		readonly TextBox statusBar = new() {
			Padding = new Thickness(8, 4, 8, 4), TextWrapping = TextWrapping.Wrap,
			IsReadOnly = true, IsReadOnlyCaretVisible = true, BorderThickness = new Thickness(0),
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			MaxHeight = 200, FontSize = 11
		};
		readonly Border componentTray = new() { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(6, 4, 6, 4) };
		readonly WrapPanel componentTrayItems = new() { Orientation = Orientation.Horizontal };
		IReadOnlyList<(string Id, string Name, string Type)> trayItems = Array.Empty<(string Id, string Name, string Type)>();
		// Shared "please wait" chrome for the async acquire/open/update round-trip every
		// out-of-process designer backend performs (see doc/technotes/designer-common.md's
		// Design-tab-activation convention) - lets a backend show feedback immediately instead of
		// blocking the dispatcher until the child host responds, without each one building its own
		// overlay control.
		readonly TextBlock loadingText = new TextBlock {
			Foreground = Brushes.White, FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxWidth = 320,
			HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
		};
		readonly Border loadingOverlay;
		bool syncingTheme;

		public DesignerCanvas()
		{
			loadingOverlay = new Border {
				Background = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)),
				Visibility = Visibility.Collapsed,
				Child = loadingText
			};
			AutomationProperties.SetName(this, "Designer canvas");
			AutomationProperties.SetName(toolbar, "Designer toolbar");
			fitButton = CreateIconButton("Icons.16x16.FitToScreen", "Designer.Canvas.Fit");
			gridButton = CreateIconToggle("Icons.16x16.GridGuide", "Designer.Canvas.Gridlines");
			themeCombo = new ComboBox {
				Width = 84,
				Margin = new Thickness(0, 2, 4, 2)
			};
			SetToolTip(themeCombo, "Designer.Canvas.Theme");
			themeCombo.Items.Add("Light");
			themeCombo.Items.Add("Dark");
			themeCombo.SelectedIndex = 0;
			namesButton = CreateIconToggle("Icons.16x16.DisplayName", "Designer.Canvas.Names");
			nativeLiveButton = CreateIconToggle("Icons.16x16.Run", "Designer.Canvas.NativeLive");
			liveBindingsButton = CreateIconToggle("Icons.16x16.Property", "Designer.Canvas.LiveBindings");
			rasterButton = CreateIconToggle("Icons.16x16.SnapToGrid", "Designer.Canvas.SnapToRaster");
			snaplinesButton = CreateIconToggle("Icons.16x16.ToggleGuides", "Designer.Canvas.SnapToGuides");
			rasterWidthCombo = new ComboBox {
				Width = 48,
				Margin = new Thickness(0, 2, 4, 2)
			};
			SetToolTip(rasterWidthCombo, "Designer.Canvas.RasterWidth");
			SetToolTip(DesignSizeCombo, "Designer.Canvas.DesignSize");
			themeCombo.ItemTemplate = ZoomCombo.ItemTemplate = DesignSizeCombo.ItemTemplate = WordTemplate;
			foreach (var width in RasterWidthPresets)
				rasterWidthCombo.Items.Add(width);
			backendLabel = new TextBlock {
				Margin = new Thickness(6, 0, 4, 0),
				VerticalAlignment = VerticalAlignment.Center,
				FontSize = 11,
				FontWeight = FontWeights.SemiBold
			};
			AutomationProperties.SetName(ZoomCombo, "Zoom");
			AutomationProperties.SetName(fitButton, "Fit");
			AutomationProperties.SetName(gridButton, "Gridlines");
			AutomationProperties.SetName(themeCombo, "Theme");
			AutomationProperties.SetName(namesButton, "Show Names");
			AutomationProperties.SetName(nativeLiveButton, "Native Live");
			AutomationProperties.SetName(liveBindingsButton, "Live Bindings");
			AutomationProperties.SetName(rasterButton, "Snap to Raster");
			AutomationProperties.SetName(snaplinesButton, "Snap to Guides");
			AutomationProperties.SetName(rasterWidthCombo, "Raster Width");
			AutomationProperties.SetName(DesignSizeCombo, "Design Size");
			AutomationProperties.SetName(componentTray, "Component tray");
			componentTray.Child = componentTrayItems;
			rasterOverlay.Visual.Opacity = 0;

			toolbar.Children.Add(backendLabel);
			toolbar.Children.Add(ZoomCombo);
			toolbar.Children.Add(fitButton);
			toolbar.Children.Add(gridButton);
			// Placement aids sit beside the gridlines toggle, as in the in-process WPF designer's
			// zoom bar (raster, its width, then snaplines).
			toolbar.Children.Add(rasterButton);
			toolbar.Children.Add(rasterWidthCombo);
			toolbar.Children.Add(snaplinesButton);
			toolbar.Children.Add(themeCombo);
			// Next to the theme combo on purpose: both answer "which variant of this design am I
			// looking at". Starts collapsed - SetVisualStateGroups shows it only when there is
			// something to show.
			AutomationProperties.SetName(statesPanel, "Visual States");
			statesPanel.Visibility = Visibility.Collapsed;
			toolbar.Children.Add(statesPanel);
			toolbar.Children.Add(namesButton);
			// Sits beside Show Names: both answer "how is the design presented", and a backend
			// without a live renderer window never shows it (capability off).
			toolbar.Children.Add(nativeLiveButton);
			// Beside native live: both are "what does the design show" switches, and a backend whose
			// renderer cannot evaluate bindings never shows it (capability off).
			toolbar.Children.Add(liveBindingsButton);
			// The design-size preset combo sits on its own at the far right.
			toolbar.Children.Add(DesignSizeCombo);

			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			Grid.SetRow(toolbar, 0);
			Grid.SetRow(ContentHost, 1);
			Grid.SetRow(loadingOverlay, 1);
			Grid.SetRow(componentTray, 2);
			Grid.SetRow(statusBar, 3);
			root.Children.Add(toolbar);
			root.Children.Add(ContentHost);
			// Added after ContentHost so it paints on top of it (WPF Grid z-orders same-cell
			// children by insertion order).
			root.Children.Add(loadingOverlay);
			root.Children.Add(componentTray);
			root.Children.Add(statusBar);
			Content = root;
			statusBar.Visibility = Visibility.Collapsed;
			componentTray.Visibility = Visibility.Collapsed;

			foreach (var label in ZoomLabels)
				ZoomCombo.Items.Add(label);
			// Start at VS's 100% default rather than a window-dependent Fit scale.
			ZoomCombo.SelectedIndex = 4;
			ZoomCombo.SelectionChanged += OnZoomSelectionChanged;
			DesignSizeCombo.SelectionChanged += (_, e) => {
				if (e.AddedItems.Count > 0 && e.AddedItems[0] is string label && DesignSizeCombo.SelectedIndex > 0)
					DesignSizeSelected?.Invoke(this, label);
			};
			fitButton.Click += (_, _) => { FitView(); FitRequested?.Invoke(this, EventArgs.Empty); };
			// Checked/Unchecked must also refresh the button's OWN highlight: ApplyDesignTheme
			// only runs once at construction (and whenever the IDE/design theme switches), so
			// without this a real click toggled the underlying behavior correctly but the button
			// never looked pressed - which is exactly why "the grid button doesn't work" was
			// reported: SetGridlines(true) WAS running, the button just never lit up to show it.
			gridButton.Checked += (_, _) => { UpdateButtonHighlight(gridButton); if (!showsRasterWhileDragging) SetGridlines(true); GridRequested?.Invoke(this, true); };
			gridButton.Unchecked += (_, _) => { UpdateButtonHighlight(gridButton); if (!showsRasterWhileDragging) SetGridlines(false); GridRequested?.Invoke(this, false); };
			themeCombo.SelectionChanged += (_, _) => {
				if (syncingTheme)
					return;
				if (themeCombo.SelectedItem is string theme)
					ThemeRequested?.Invoke(this, theme);
			};
			namesButton.Checked += (_, _) => { UpdateButtonHighlight(namesButton); ShowNamesRequested?.Invoke(this, true); };
			namesButton.Unchecked += (_, _) => { UpdateButtonHighlight(namesButton); ShowNamesRequested?.Invoke(this, false); };
			// SetNativeLive reflects a backend-initiated change; only a real press asks the backend.
			nativeLiveButton.Checked += (_, _) => {
				UpdateButtonHighlight(nativeLiveButton);
				if (!syncingNativeLive)
					NativeLiveRequested?.Invoke(this, true);
			};
			nativeLiveButton.Unchecked += (_, _) => {
				UpdateButtonHighlight(nativeLiveButton);
				if (!syncingNativeLive)
					NativeLiveRequested?.Invoke(this, false);
			};
			// Same contract for live bindings: SetLiveBindings reflects, a press asks.
			liveBindingsButton.Checked += (_, _) => {
				UpdateButtonHighlight(liveBindingsButton);
				if (!syncingLiveBindings)
					LiveBindingsRequested?.Invoke(this, true);
			};
			liveBindingsButton.Unchecked += (_, _) => {
				UpdateButtonHighlight(liveBindingsButton);
				if (!syncingLiveBindings)
					LiveBindingsRequested?.Invoke(this, false);
			};
			rasterButton.Checked += (_, _) => { UpdateButtonHighlight(rasterButton); SnapToGridRequested?.Invoke(this, true); };
			rasterButton.Unchecked += (_, _) => { UpdateButtonHighlight(rasterButton); SnapToGridRequested?.Invoke(this, false); };
			snaplinesButton.Checked += (_, _) => { UpdateButtonHighlight(snaplinesButton); SnapToGuidesRequested?.Invoke(this, true); };
			snaplinesButton.Unchecked += (_, _) => { UpdateButtonHighlight(snaplinesButton); SnapToGuidesRequested?.Invoke(this, false); };
			rasterWidthCombo.SelectionChanged += (_, _) => {
				if (!syncingRasterWidth && rasterWidthCombo.SelectedItem is int width)
					RasterWidthRequested?.Invoke(this, width);
			};

			Capabilities = DesignerCanvasCapabilities.All;
			// Unpressed = names hidden by default (the user found the always-on labels noisy on
			// a crowded surface); toggle the button to opt back in.
			IsShowingNames = false;
			// The toolbar chrome follows the IDE theme (not the design theme): toolbar background
			// and the combo/button text use the semantic ToolWindowBackground/Foreground keys so
			// they switch with the IDE. The design theme only drives the checked-button highlight
			// below (ApplyDesignTheme).
			toolbar.SetResourceReference(Panel.BackgroundProperty, "ToolWindowBackground");
			statusBar.SetResourceReference(Control.BackgroundProperty, "ToolWindowBackground");
			backendLabel.SetResourceReference(TextBlock.ForegroundProperty, "Foreground");
			ZoomCombo.SetResourceReference(Control.ForegroundProperty, "Foreground");
			DesignSizeCombo.SetResourceReference(Control.ForegroundProperty, "Foreground");
			fitButton.SetResourceReference(Control.ForegroundProperty, "Foreground");
			gridButton.SetResourceReference(Control.ForegroundProperty, "Foreground");
			themeCombo.SetResourceReference(Control.ForegroundProperty, "Foreground");
			namesButton.SetResourceReference(Control.ForegroundProperty, "Foreground");
			rasterButton.SetResourceReference(Control.ForegroundProperty, "Foreground");
			snaplinesButton.SetResourceReference(Control.ForegroundProperty, "Foreground");
			rasterWidthCombo.SetResourceReference(Control.ForegroundProperty, "Foreground");
			statusBar.SetResourceReference(Control.ForegroundProperty, "Foreground");
			componentTray.SetResourceReference(Border.BackgroundProperty, "ToolWindowBackground");
			componentTray.SetResourceReference(Border.BorderBrushProperty, "ToolWindowBorder");
			ApplyDesignTheme(false);
			// The empty-canvas edge follows the IDE theme via the semantic theme's "EdgePattern"
			// key (Themes/Theme.Light.xaml / Theme.Dark.xaml each define their own), so a theme
			// switch is picked up automatically by the DynamicResource.
			//
			// Set on `root` (the actual Grid), NOT on `this.Background` - DesignerCanvas is a plain
			// ContentControl with no ControlTemplate of its own, so it renders with WPF's built-in
			// default template (essentially just a bare ContentPresenter, no Border reading
			// Background via TemplateBinding). Control.Background only has any visual effect when
			// some template element is actually bound to it; the default one isn't, so setting it on
			// `this` was a silent no-op - the resource resolved fine, nothing ever painted it. A
			// Panel's own Background (Grid included) is drawn directly by the panel itself, template
			// or not, which is why moving the same reference here actually shows the pattern.
			//
			// The graph paper itself is drawn by GraphPaperBackdrop in the content row, behind ContentHost:
			// LibreWPF paints no TileBrush background (DrawingBrush or ImageBrush, tiled or not), so
			// the EdgePattern DrawingBrush this used to set here left the document pane's flat
			// background showing in both themes.
			root.SetResourceReference(Panel.BackgroundProperty, "EdgePatternBackground");
			backdrop.SetResourceReference(GraphPaperBackdrop.BackgroundProperty, "EdgePatternBackground");
			backdrop.SetResourceReference(GraphPaperBackdrop.LineBrushProperty, "EdgePatternLine");
			backdrop.SetResourceReference(GraphPaperBackdrop.StrongLineBrushProperty, "EdgePatternStrongLine");
			Grid.SetRow(backdrop, 1);
			root.Children.Insert(0, backdrop);
		}

		readonly GraphPaperBackdrop backdrop = new GraphPaperBackdrop();

		/// <summary>Where the upper left corner of the design is in the content area: two strong lines of the graph paper cross there.</summary>
		protected Point PaperOrigin {
			get => backdrop.Origin;
			set => backdrop.Origin = value;
		}

		/// <summary>Where the backend mounts its rendered surface (frame + selection + gestures).</summary>
		public ContentControl ContentHost { get; } = new ContentControl();

		/// <summary>Raised when the shared component tray selects a non-visual object. Backends use
		/// the item's normal DDP identity to synchronize their existing selection model.</summary>
		public event EventHandler<string> ComponentTraySelectionRequested;

		/// <summary>The source/backend items currently materialized in the visible component tray.
		/// Exposed as data for automation; callers must select through the tray rather than assuming
		/// an item has a design-surface rectangle.</summary>
		public IReadOnlyList<(string Id, string Name, string Type)> ComponentTrayItems => trayItems;

		/// <summary>Invokes the same selection path as a component-tray button. The identity is
		/// checked against the currently materialized items so automation cannot select a stale
		/// source path after a document refresh.</summary>
		public bool SelectComponentTrayItem(string id)
		{
			if (string.IsNullOrEmpty(id) || !trayItems.Any(item => item.Id == id))
				return false;
			ComponentTraySelectionRequested?.Invoke(this, id);
			return true;
		}

		/// <summary>Replaces the non-visual component tray. An empty list removes the row completely,
		/// preserving the canvas size for designers that do not expose non-visual objects.</summary>
		public void SetComponentTray(IEnumerable<(string Id, string Name, string Type)> items)
		{
			componentTrayItems.Children.Clear();
			var materialized = (items ?? Enumerable.Empty<(string Id, string Name, string Type)>())
				.Where(item => !string.IsNullOrEmpty(item.Id)).ToArray();
			if (!capabilities.HasFlag(DesignerCanvasCapabilities.ComponentTray) || materialized.Length == 0)
			{
				trayItems = Array.Empty<(string Id, string Name, string Type)>();
				componentTray.Visibility = Visibility.Collapsed;
				return;
			}
			trayItems = materialized;
			foreach (var item in materialized)
			{
				// The object's Document Outline glyph before its name.
				var content = new StackPanel { Orientation = Orientation.Horizontal };
				var icon = DesignerTypeIcons.GetIcon(item.Type, DesignerTypeIcons.ComponentFallbackIconName);
				if (icon != null)
					content.Children.Add(new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
				content.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(item.Name) ? item.Type : item.Name, VerticalAlignment = VerticalAlignment.Center });
				var button = new Button { Content = content,
					ToolTip = string.IsNullOrEmpty(item.Type) ? item.Name : item.Type,
					Tag = item.Id, Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(6, 2, 6, 2) };
				AutomationProperties.SetName(button, "Component " + (string.IsNullOrEmpty(item.Name) ? item.Type : item.Name));
				button.Click += (_, _) => SelectComponentTrayItem(item.Id);
				componentTrayItems.Children.Add(button);
			}
			componentTray.Visibility = Visibility.Visible;
		}

		/// <summary>Raised when the user picks a state to preview. The second item is null for the
		/// "(none)" entry, meaning "stop forcing a state in this group".</summary>
		public event EventHandler<(string Group, string? State)> VisualStateRequested;

		/// <summary>The label used for "do not force a state in this group".</summary>
		public const string NoVisualState = "(none)";

		/// <summary>
		/// Rebuilds the states panel: one combo per group, because groups are orthogonal - a page
		/// can be in WideLayout AND NoResultsFound at once, so a single combo for the whole
		/// document could not express the real model. Passing an empty list collapses the panel,
		/// which is what keeps the toolbar unchanged for the documents (most of them) that declare
		/// no visual states at all.
		/// </summary>
		public void SetVisualStateGroups(IReadOnlyList<(string Name, IReadOnlyList<string> States, string? CurrentState)> groups)
		{
			syncingStates = true;
			try
			{
				statesPanel.Children.Clear();
				foreach (var group in groups ?? Array.Empty<(string, IReadOnlyList<string>, string?)>())
				{
					if (group.States == null || group.States.Count == 0)
						continue;
					var combo = new ComboBox {
						Width = 132,
						Margin = new Thickness(0, 2, 4, 2),
						ToolTip = string.Format(DesignerText.Get("Designer.Canvas.VisualState", "Preview a state from visual state group '{0}'"), group.Name),
						ItemTemplate = StateTemplate,
						Tag = group.Name
					};
					AutomationProperties.SetName(combo, "Visual State " + group.Name);
					combo.Items.Add(NoVisualState);
					foreach (var state in group.States)
						combo.Items.Add(state);
					combo.SelectedItem = group.CurrentState is { } current && group.States.Contains(current)
						? current
						: NoVisualState;
					combo.SetResourceReference(Control.ForegroundProperty, "Foreground");
					combo.SelectionChanged += OnVisualStateComboChanged;
					statesPanel.Children.Add(combo);
				}
				statesPanel.Visibility = statesPanel.Children.Count > 0 && capabilities.HasFlag(DesignerCanvasCapabilities.VisualStates)
					? Visibility.Visible
					: Visibility.Collapsed;
			}
			finally
			{
				syncingStates = false;
				// The snapshot a state switch produced has arrived (its groups are what we just
				// rebuilt), so the "please wait" chrome has done its job.
				EndVisualStateLoading();
			}
		}

		void OnVisualStateComboChanged(object sender, SelectionChangedEventArgs e)
		{
			if (syncingStates || sender is not ComboBox combo || combo.Tag is not string group)
				return;
			var state = combo.SelectedItem as string;
			VisualStateRequested?.Invoke(this, (group, state == NoVisualState ? null : state));
		}

		/// <summary>The state each group's combo currently shows, for tests/DevFlow.</summary>
		public IReadOnlyList<(string Group, string? State)> VisualStateSelection =>
			statesPanel.Children.OfType<ComboBox>()
				.Select(c => ((string)c.Tag, c.SelectedItem as string is { } s && s != NoVisualState ? s : null))
				.ToList();

		/// <summary>Zoom preset labels ("Fit", "100%", ...). Index 0 is "Fit".</summary>
		public ComboBox ZoomCombo { get; } = new ComboBox { Width = 84, Margin = new Thickness(4, 2, 4, 2) };

		/// <summary>Current effective designer state. In Fit mode <see cref="ViewportZoom"/>
		/// is supplied by the host layout; otherwise it is the absolute zoom.</summary>
		public bool IsFitMode => fitMode;
		public double ViewportZoom => zoomScale;
		public (double X, double Y) ViewportPan => (panX, panY);

		/// <summary>The grid overlay belongs to the canvas, while a concrete surface decides where
		/// its visual sits in its viewport.</summary>
		protected Canvas GridlineVisual => gridlineOverlay.Visual;

		/// <summary>Shows or hides design-space gridlines. A surface redraws the shared brush from
		/// its actual dimensions in <see cref="OnGridlinesChanged"/>.</summary>
		public bool Gridlines => showGridlines;

		/// <summary>The raster shown during a drag, beside <see cref="GridlineVisual"/>.</summary>
		protected Canvas RasterVisual => rasterOverlay.Visual;

		/// <summary>True for a designer that can snap to the raster. The grid button is then pressed at first and decides whether
		/// a drag that snaps shows the raster. False: the button shows and hides the gridlines.</summary>
		public bool ShowsRasterWhileDragging
		{
			get => showsRasterWhileDragging;
			set {
				showsRasterWhileDragging = value;
				SetToolTip(gridButton, value ? "Designer.Canvas.RasterWhileDragging" : "Designer.Canvas.Gridlines");
				IsGridEnabled = value;
			}
		}

		/// <summary>Whether the raster is shown at this moment.</summary>
		public bool IsRasterShown => showRaster;

		/// <summary>A surface calls this when a drag of an element begins and ends.</summary>
		protected void ShowRaster(bool dragging)
		{
			var show = dragging && showsRasterWhileDragging && IsGridEnabled && IsSnappingToGrid;
			if (showRaster == show)
				return;
			showRaster = show;
			if (show)
				DrawRaster();
			var fade = new DoubleAnimation(show ? 0.35 : 0, new Duration(TimeSpan.FromMilliseconds(200)));
			fade.Completed += (_, _) => {
				if (!showRaster)
					DrawRaster();
			};
			rasterOverlay.Visual.BeginAnimation(OpacityProperty, fade);
		}

		void DrawRaster()
		{
			rasterOverlay.CellSize = gridlineOverlay.CellSize;
			rasterOverlay.Visual.Width = gridlineArea.Width;
			rasterOverlay.Visual.Height = gridlineArea.Height;
			rasterOverlay.Update(gridlineArea.Width, gridlineArea.Height, gridlineArea.Scale, showRaster);
		}

		public virtual double GridCellSize => gridlineOverlay.CellSize;
		public void SetGridlines(bool show)
		{
			if (showGridlines == show)
				return;
			showGridlines = show;
			OnGridlinesChanged();
		}

		public void SetGridCellSize(double cellSize)
		{
			if (cellSize <= 0 || gridlineOverlay.CellSize == cellSize)
				return;
			gridlineOverlay.CellSize = cellSize;
			OnGridlinesChanged();
		}

		/// <summary>Sets absolute zoom and pan, leaving Fit mode.</summary>
		public void SetViewport(double zoom, double panX, double panY)
		{
			fitMode = false;
			zoomScale = Math.Clamp(zoom, MinZoom, MaxZoom);
			this.panX = panX;
			this.panY = panY;
			SyncZoomCombo();
			OnViewportStateChanged();
		}

		/// <summary>Resets the shared canvas to a fitted, centered view.</summary>
		public void FitView()
		{
			fitMode = true;
			panX = 0;
			panY = 0;
			SyncZoomCombo();
			OnViewportStateChanged();
			OnFitView();
		}

		/// <summary>Pans without changing whether the canvas is fitted or absolutely zoomed.</summary>
		protected void PanViewport(double dx, double dy)
		{
			panX += dx;
			panY += dy;
			OnViewportStateChanged();
		}

		/// <summary>Lets a concrete surface redraw its grid with the dimensions and effective
		/// scale it owns, without duplicating the grid brush or its state.</summary>
		protected void UpdateGridlines(double width, double height, double scale)
		{
			gridlineOverlay.Visual.Width = width;
			gridlineOverlay.Visual.Height = height;
			gridlineOverlay.Update(width, height, scale, showGridlines);
			gridlineArea = (width, height, scale);
			if (showRaster)
				DrawRaster();
		}

		protected virtual void OnViewportStateChanged() { }
		protected virtual void OnFitView() { }
		protected virtual void OnGridlinesChanged() { }

		void OnZoomSelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			if (syncingZoomCombo || ZoomCombo.SelectedIndex < 0)
				return;
			if (ZoomCombo.SelectedIndex == 0)
				FitView();
			else
				SetViewport(ZoomPresets[ZoomCombo.SelectedIndex - 1], panX, panY);
			ZoomChanged?.Invoke(this, EventArgs.Empty);
		}

		void SyncZoomCombo()
		{
			if (ZoomCombo.Items.Count == 0)
				return;
			syncingZoomCombo = true;
			if (fitMode)
				ZoomCombo.SelectedIndex = 0;
			else {
				var best = 0;
				for (var i = 1; i < ZoomPresets.Length; i++)
					if (Math.Abs(ZoomPresets[i] - zoomScale) < Math.Abs(ZoomPresets[best] - zoomScale))
						best = i;
				ZoomCombo.SelectedIndex = best + 1;
			}
			syncingZoomCombo = false;
		}

		/// <summary>Design-size preset labels ("Auto", "Phone 390x844", ...).</summary>
		public ComboBox DesignSizeCombo { get; } = new ComboBox {
			Width = 150,
			Margin = new Thickness(0, 2, 4, 2)
		};

		DesignerCanvasCapabilities capabilities;
		public DesignerCanvasCapabilities Capabilities
		{
			get => capabilities;
			set
			{
				capabilities = value;
				ZoomCombo.Visibility = value.HasFlag(DesignerCanvasCapabilities.Zoom) ? Visibility.Visible : Visibility.Collapsed;
				fitButton.Visibility = value.HasFlag(DesignerCanvasCapabilities.Fit) ? Visibility.Visible : Visibility.Collapsed;
				gridButton.Visibility = value.HasFlag(DesignerCanvasCapabilities.Gridlines) ? Visibility.Visible : Visibility.Collapsed;
				themeCombo.Visibility = value.HasFlag(DesignerCanvasCapabilities.Theme) ? Visibility.Visible : Visibility.Collapsed;
				namesButton.Visibility = value.HasFlag(DesignerCanvasCapabilities.ShowNames) ? Visibility.Visible : Visibility.Collapsed;
				nativeLiveButton.Visibility = value.HasFlag(DesignerCanvasCapabilities.NativeLive) ? Visibility.Visible : Visibility.Collapsed;
				liveBindingsButton.Visibility = value.HasFlag(DesignerCanvasCapabilities.LiveBindings) ? Visibility.Visible : Visibility.Collapsed;
				var snapping = value.HasFlag(DesignerCanvasCapabilities.Snapping) ? Visibility.Visible : Visibility.Collapsed;
				rasterButton.Visibility = snapping;
				rasterWidthCombo.Visibility = snapping;
				snaplinesButton.Visibility = snapping;
				// Never shown on capability alone: the panel also needs the current document to
				// actually declare a group (see SetVisualStateGroups).
				statesPanel.Visibility = value.HasFlag(DesignerCanvasCapabilities.VisualStates) && statesPanel.Children.Count > 0
					? Visibility.Visible
					: Visibility.Collapsed;
				DesignSizeCombo.Visibility = value.HasFlag(DesignerCanvasCapabilities.DesignSize) ? Visibility.Visible : Visibility.Collapsed;
				showStatusBarCapability = value.HasFlag(DesignerCanvasCapabilities.StatusBar);
				if (!value.HasFlag(DesignerCanvasCapabilities.ComponentTray))
					componentTray.Visibility = Visibility.Collapsed;
				UpdateStatusBarVisibility();
			}
		}
		bool showStatusBarCapability;

		public IReadOnlyList<string> VisibleToolbarItems
		{
			get
			{
				var result = new List<string>();
				if (capabilities.HasFlag(DesignerCanvasCapabilities.Zoom)) result.Add("Zoom");
				if (capabilities.HasFlag(DesignerCanvasCapabilities.Fit)) result.Add("Fit");
				if (capabilities.HasFlag(DesignerCanvasCapabilities.Gridlines)) result.Add("Gridlines");
				if (capabilities.HasFlag(DesignerCanvasCapabilities.Theme)) result.Add("Theme");
				if (capabilities.HasFlag(DesignerCanvasCapabilities.ShowNames)) result.Add("Show Names");
				if (capabilities.HasFlag(DesignerCanvasCapabilities.NativeLive)) result.Add("Native Live");
				if (capabilities.HasFlag(DesignerCanvasCapabilities.LiveBindings)) result.Add("Live Bindings");
				if (capabilities.HasFlag(DesignerCanvasCapabilities.Snapping)) result.Add("Snapping");
				if (capabilities.HasFlag(DesignerCanvasCapabilities.VisualStates) && statesPanel.Children.Count > 0) result.Add("Visual States");
				if (capabilities.HasFlag(DesignerCanvasCapabilities.DesignSize)) result.Add("Design Size");
				return result;
			}
		}

		public bool ShowZoom { get => capabilities.HasFlag(DesignerCanvasCapabilities.Zoom); set => SetCapability(DesignerCanvasCapabilities.Zoom, value); }
		public bool ShowDesignSize { get => capabilities.HasFlag(DesignerCanvasCapabilities.DesignSize); set => SetCapability(DesignerCanvasCapabilities.DesignSize, value); }
		public bool ShowFit { get => capabilities.HasFlag(DesignerCanvasCapabilities.Fit); set => SetCapability(DesignerCanvasCapabilities.Fit, value); }
		public bool ShowGrid { get => capabilities.HasFlag(DesignerCanvasCapabilities.Gridlines); set => SetCapability(DesignerCanvasCapabilities.Gridlines, value); }
		public bool ShowTheme { get => capabilities.HasFlag(DesignerCanvasCapabilities.Theme); set => SetCapability(DesignerCanvasCapabilities.Theme, value); }
		public bool ShowNames { get => capabilities.HasFlag(DesignerCanvasCapabilities.ShowNames); set => SetCapability(DesignerCanvasCapabilities.ShowNames, value); }
		public bool ShowNativeLive { get => capabilities.HasFlag(DesignerCanvasCapabilities.NativeLive); set => SetCapability(DesignerCanvasCapabilities.NativeLive, value); }
		public bool ShowLiveBindings { get => capabilities.HasFlag(DesignerCanvasCapabilities.LiveBindings); set => SetCapability(DesignerCanvasCapabilities.LiveBindings, value); }
		public bool ShowStatusBar { get => capabilities.HasFlag(DesignerCanvasCapabilities.StatusBar); set => SetCapability(DesignerCanvasCapabilities.StatusBar, value); }
		void SetCapability(DesignerCanvasCapabilities capability, bool enabled) => Capabilities = enabled ? capabilities | capability : capabilities & ~capability;

		/// <summary>
		/// One-line (wrapping) diagnostic/feedback text shared by every backend's status bar -
		/// host lifecycle ("Starting…"/"X ready"/"X failed to start"), the last render result
		/// ("Rendered by X (WxH)"), and transient action feedback (copy/paste/undo/redo/drop
		/// results). Collapsed (no row space) while empty or while <see cref="ShowStatusBar"/>
		/// is off, so a backend that never sets it costs nothing.
		/// </summary>
		public string StatusText
		{
			get => statusBar.Text ?? "";
			set { statusBar.Text = value ?? ""; UpdateStatusBarVisibility(); }
		}

		void UpdateStatusBarVisibility() =>
			statusBar.Visibility = showStatusBarCapability && !string.IsNullOrEmpty(statusBar.Text)
				? Visibility.Visible : Visibility.Collapsed;

		/// <summary>
		/// Shows or hides a semi-transparent "please wait" overlay over the design surface.
		/// Every out-of-process designer backend's ViewContent must call this immediately before
		/// starting an async acquire/open/update round-trip and clear it once the round-trip
		/// completes (or fails) - see doc/technotes/designer-common.md's Design-tab-activation
		/// convention. Doing this here means the loading experience is identical across backends
		/// instead of each one building its own overlay control.
		/// </summary>
		public void SetLoading(bool isLoading, string message = null)
		{
			IsUnavailable = false;
			loadingText.Text = string.IsNullOrEmpty(message) ? DesignerText.Get("Designer.Canvas.Loading", "Loading design surface…") : message;
			loadingOverlay.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
		}

		/// <summary>True while <see cref="SetLoading"/> is showing the overlay.</summary>
		public bool IsLoading => loadingOverlay.Visibility == Visibility.Visible && !IsUnavailable;

		/// <summary>True after <see cref="ShowUnavailable"/>: this document cannot be designed here.</summary>
		public bool IsUnavailable { get; private set; }

		/// <summary>
		/// Replaces the design surface with a single explanation of why this document cannot be
		/// designed here (e.g. <see cref="UnsupportedOnThisOSMessage"/>), shown over the surface.
		/// No design host is started for such a document.
		/// </summary>
		public void ShowUnavailable(string message)
		{
			IsUnavailable = true;
			loadingText.Text = message;
			loadingOverlay.Visibility = Visibility.Visible;
			// The overlay is the single explanation, deliberately not mirrored into the status bar
			// as well: the status bar is a separate row, so the same sentence stayed visible below
			// the overlay, and a view content that also mirrors its host's status turned that into
			// three copies. Only the TEXT is cleared - an empty text collapses the bar whatever
			// capability the backend enabled (see UpdateStatusBarVisibility) - because clearing the
			// StatusBar capability itself would also strip the status bar from a later normal load
			// that reuses this canvas.
			StatusText = string.Empty;
		}

		/// <summary>The shared wording for a project whose runtime cannot run on this OS: every
		/// designer serves a project only with its own runtime and never substitutes the portable one
		/// (<paramref name="runtimeName"/> "Microsoft WPF" vs <paramref name="portableRuntimeName"/>
		/// "OpenAvalon", Microsoft WinForms vs OpenAvalon, WinUI vs Uno Platform).</summary>
		public static string UnsupportedOnThisOSMessage(string runtimeName, string portableRuntimeName)
			=> string.Format(ResourceService.GetString("Global.Designer.UnsupportedOnThisOS"), runtimeName, portableRuntimeName);

		/// <summary>Shows the shared "please wait" chrome for a VisualState switch. The switch is an
		/// async round-trip to the out-of-process child, so without this the canvas would keep
		/// showing the previous frame and then snap to the new one with no sign anything happened.
		/// Deliberately the same overlay the first design load shows, so the two read alike.</summary>
		public void BeginVisualStateLoading(string group, string? state)
		{
			loadingForVisualState = true;
			visualStateLoadingShown++;
			SetLoading(true, state is null
				? string.Format(DesignerText.Get("Designer.Canvas.RestoringState", "Restoring the default '{0}' state…"), group)
				: string.Format(DesignerText.Get("Designer.Canvas.SwitchingState", "Switching to '{0}'…"), state));
		}

		/// <summary>Ends the VisualState switch overlay. Called when the switch's snapshot has been
		/// applied (see <see cref="SetVisualStateGroups"/>) or when it failed and no snapshot is
		/// coming. A no-op when no VisualState switch is in flight, so it can never clear the
		/// design-load overlay a backend set for its own Open/Update round-trip.</summary>
		public void EndVisualStateLoading()
		{
			if (!loadingForVisualState)
				return;
			loadingForVisualState = false;
			SetLoading(false);
		}

		/// <summary>Monotonic count of VisualState-switch overlays shown. Exposed for tests/DevFlow,
		/// which cannot screenshot: a switch usually completes between two status polls, so
		/// <see cref="IsLoading"/> alone is racy, while this count never is.</summary>
		public int VisualStateLoadingShownCount => visualStateLoadingShown;

		/// <summary>Short backend label shown on the toolbar (e.g. "WinForms", "Uno", "LibreWPF").</summary>
		public string BackendName
		{
			get => backendLabel.Text ?? "";
			set
			{
				backendLabel.Text = value;
				backendLabel.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
			}
		}

		/// <summary>State of the grid button; see <see cref="ShowsRasterWhileDragging"/> for what it shows.</summary>
		public bool IsGridEnabled { get { return gridButton.IsChecked == true; } set { gridButton.IsChecked = value; } }

		/// <summary>Currently selected design-theme name.</summary>
		public string DesignTheme
		{
			get => themeCombo.SelectedItem as string ?? "Light";
			set
			{
				syncingTheme = true;
				var index = themeCombo.Items.IndexOf(value);
				themeCombo.SelectedIndex = index >= 0 ? index : 0;
				syncingTheme = false;
			}
		}

		/// <summary>Design-theme state as a boolean: true = Dark. Read for state inspection;
		/// write only to sync the combo from outside (does not raise <see cref="ThemeRequested"/>).</summary>
		public bool IsDarkTheme
		{
			get => string.Equals(DesignTheme, "Dark", StringComparison.OrdinalIgnoreCase);
			set => DesignTheme = value ? "Dark" : "Light";
		}

		/// <summary>Replaces the theme list with the themes the design actually carries (for
		/// WinUI/Uno: the app's ResourceDictionary.ThemeDictionaries keys). Keeps the current
		/// selection when the new list still contains it.</summary>
		public void SetDesignThemes(IEnumerable<string> themes)
		{
			var current = DesignTheme;
			syncingTheme = true;
			themeCombo.Items.Clear();
			foreach (var theme in themes)
			{
				themeCombo.Items.Add(theme);
			}
			var index = themeCombo.Items.IndexOf(current);
			themeCombo.SelectedIndex = index >= 0 ? index : 0;
			syncingTheme = false;
		}

		/// <summary>Selection-name-label toggle state: pressed (checked) shows the control name
		/// above every selection outline (today's existing behavior, the default); released
		/// (unchecked) shows only the selection outline itself.</summary>
		public bool IsShowingNames { get { return namesButton.IsChecked == true; } set { namesButton.IsChecked = value; } }

		public event EventHandler ZoomChanged;
		public event EventHandler<string> DesignSizeSelected;
		public event EventHandler FitRequested;
		public event EventHandler<bool> GridRequested;
		public event EventHandler<string> ThemeRequested;
		public event EventHandler<bool> ShowNamesRequested;

		/// <summary>Raised when the user presses the native-live toolbar toggle. The backend applies
		/// the mode and then calls <see cref="SetNativeLive"/> with the state it actually reached, so
		/// a failed start visibly unchecks the button.</summary>
		public event EventHandler<bool> NativeLiveRequested;

		/// <summary>Raised when the user presses the live-bindings toolbar toggle. The backend applies
		/// the mode and then calls <see cref="SetLiveBindings"/> with the state it actually reached, so
		/// a failed change visibly unchecks the button.</summary>
		public event EventHandler<bool> LiveBindingsRequested;

		/// <summary>Whether the backend's own live window is currently presented over the canvas
		/// (the toolbar toggle's state).</summary>
		public bool IsNativeLive => nativeLiveButton.IsChecked == true;

		/// <summary>Reflects a backend-initiated native-live change on the toolbar WITHOUT raising
		/// <see cref="NativeLiveRequested"/>, so the backend never echoes its own change back.</summary>
		public void SetNativeLive(bool native)
		{
			if (nativeLiveButton.IsChecked == native)
				return;
			syncingNativeLive = true;
			try {
				nativeLiveButton.IsChecked = native;
			} finally {
				syncingNativeLive = false;
			}
			UpdateButtonHighlight(nativeLiveButton);
		}

		/// <summary>Whether the preview is showing the app's design-time binding values (the toolbar
		/// toggle's state).</summary>
		public bool IsLiveBindings => liveBindingsButton.IsChecked == true;

		/// <summary>Reflects a backend-initiated live-bindings change on the toolbar WITHOUT raising
		/// <see cref="LiveBindingsRequested"/>, so the backend never echoes its own change back.</summary>
		public void SetLiveBindings(bool live)
		{
			if (liveBindingsButton.IsChecked == live)
				return;
			syncingLiveBindings = true;
			try {
				liveBindingsButton.IsChecked = live;
			} finally {
				syncingLiveBindings = false;
			}
			UpdateButtonHighlight(liveBindingsButton);
		}

		/// <summary>Raster placement toggle state; setting it raises <see cref="SnapToGridRequested"/>
		/// exactly as a click does.</summary>
		public bool IsSnappingToGrid { get => rasterButton.IsChecked == true; set => rasterButton.IsChecked = value; }

		/// <summary>Snapline placement toggle state; setting it raises <see cref="SnapToGuidesRequested"/>.</summary>
		public bool IsSnappingToGuides { get => snaplinesButton.IsChecked == true; set => snaplinesButton.IsChecked = value; }

		/// <summary>Selected raster width. Setting it does not raise <see cref="RasterWidthRequested"/>,
		/// so an owner can restore a preference without echoing it back; a width outside the
		/// presets replaces any earlier custom entry so the combo shows the effective value without
		/// accumulating items.</summary>
		public int RasterWidth
		{
			get => rasterWidthCombo.SelectedItem is int width ? width : 0;
			set {
				syncingRasterWidth = true;
				if (customRasterWidth is { } previous && previous != value) {
					rasterWidthCombo.Items.Remove(previous);
					customRasterWidth = null;
				}
				if (Array.IndexOf(RasterWidthPresets, value) < 0 && value > 0 && customRasterWidth != value) {
					rasterWidthCombo.Items.Add(value);
					customRasterWidth = value;
				}
				rasterWidthCombo.SelectedItem = value;
				syncingRasterWidth = false;
			}
		}

		/// <summary>Selects a raster width as the user would, raising <see cref="RasterWidthRequested"/>.</summary>
		public bool SelectRasterWidth(int width)
		{
			if (!rasterWidthCombo.Items.Contains(width))
				return false;
			rasterWidthCombo.SelectedItem = width;
			return true;
		}

		/// <summary>Presses the native-live toggle as a user would, raising
		/// <see cref="NativeLiveRequested"/>; false when this backend does not offer it.</summary>
		public bool RequestNativeLive(bool native)
		{
			if (!capabilities.HasFlag(DesignerCanvasCapabilities.NativeLive))
				return false;
			nativeLiveButton.IsChecked = native;
			return true;
		}

		/// <summary>Presses the live-bindings toggle as a user would, raising
		/// <see cref="LiveBindingsRequested"/>; false when this backend does not offer it.</summary>
		public bool RequestLiveBindings(bool live)
		{
			if (!capabilities.HasFlag(DesignerCanvasCapabilities.LiveBindings))
				return false;
			liveBindingsButton.IsChecked = live;
			return true;
		}

		/// <summary>Screen bounds of a visible toolbar item, by the name
		/// <see cref="VisibleToolbarItems"/> reports, for synthetic pointer input. Empty when the
		/// item is not offered or not on screen (a real click at these coordinates reaches the same
		/// button a user presses).</summary>
		public Rect ToolbarItemBounds(string item)
		{
			FrameworkElement element = item switch {
				"Zoom" => ZoomCombo,
				"Fit" => fitButton,
				"Gridlines" => gridButton,
				"Theme" => themeCombo,
				"Show Names" => namesButton,
				"Native Live" => nativeLiveButton,
				"Live Bindings" => liveBindingsButton,
				"Snapping" => rasterButton,
				"Visual States" => statesPanel,
				"Design Size" => DesignSizeCombo,
				_ => null
			};
			if (element == null || element.Visibility != Visibility.Visible || !element.IsVisible)
				return Rect.Empty;
			return new Rect(element.PointToScreen(new Point(0, 0)), element.RenderSize);
		}

		/// <summary>Presses the toolbar's Fit button, as a user would; false when this canvas
		/// does not offer Fit.</summary>
		public bool RequestFit()
		{
			if (!capabilities.HasFlag(DesignerCanvasCapabilities.Fit))
				return false;
			fitButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
			return true;
		}

		public event EventHandler<bool> SnapToGridRequested;
		public event EventHandler<bool> SnapToGuidesRequested;
		public event EventHandler<int> RasterWidthRequested;

		/// <summary>Switches the checked-button highlight between the Light and Dark design
		/// themes. The toolbar background/text follow the IDE theme (DynamicResource), so only
		/// the checked (active) button state is design-theme-dependent here.</summary>
		public void ApplyDesignTheme(bool dark)
		{
			UpdateButtonHighlight(gridButton);
			UpdateButtonHighlight(namesButton);
			UpdateButtonHighlight(rasterButton);
			UpdateButtonHighlight(snaplinesButton);
		}

		static void UpdateButtonHighlight(ToggleButton button) =>
			button.Background = button.IsChecked == true ? CheckedBackground : null;

		/// <summary>The text follows a change of the language while the designer is open.</summary>
		static void SetToolTip(FrameworkElement element, string resource)
			=> element.SetValueToExtension(ToolTipProperty, new LocalizeExtension(resource) { UsesAccessors = false });

		/// <summary>Shows the fixed entries of the tool bar's lists in the language of the IDE; code, commands and tests keep the English text.
		/// Every other theme keeps its name, and so do all visual states.</summary>
		sealed class WordConverter(bool forStates) : System.Windows.Data.IValueConverter
		{
			public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => value switch {
				NoVisualState => ResourceReferenceEntries.NoneEntry,
				_ when forStates => value,
				"Light" => DesignerText.Get("Designer.Canvas.Light", "Light"),
				"Dark" => DesignerText.Get("Designer.Canvas.Dark", "Dark"),
				"Fit" => DesignerText.Get("Designer.Canvas.ZoomFit", "Fit"),
				"Auto" => DesignerText.Get("Designer.Canvas.AutoSize", "Auto"),
				_ => value
			};

			public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
		}

		static readonly DataTemplate WordTemplate = CreateWordTemplate(false), StateTemplate = CreateWordTemplate(true);

		static DataTemplate CreateWordTemplate(bool forStates)
		{
			var text = new FrameworkElementFactory(typeof(TextBlock));
			text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding { Converter = new WordConverter(forStates) });
			var template = new DataTemplate { VisualTree = text };
			template.Seal();
			return template;
		}

		static Button CreateIconButton(string iconKey, string toolTipResource)
		{
			var button = new Button {
				Content = CreateIcon(iconKey),
				Margin = new Thickness(0, 2, 4, 2),
				Padding = new Thickness(4, 2, 4, 2)
			};
			SetToolTip(button, toolTipResource);
			return button;
		}

		static ToggleButton CreateIconToggle(string iconKey, string toolTipResource)
		{
			var button = new ToggleButton {
				Content = CreateIcon(iconKey),
				Margin = new Thickness(0, 2, 4, 2),
				Padding = new Thickness(4, 2, 4, 2)
			};
			SetToolTip(button, toolTipResource);
			return button;
		}

		static Image CreateIcon(string iconKey)
		{
			var image = new Image { Width = 16, Height = 16, Stretch = Stretch.Uniform };
			try {
				image.Source = PresentationResourceService.GetImageSource(iconKey);
			} catch {
				image.Source = null;
			}
			return image;
		}

		static readonly Brush CheckedBackground = new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4));

	}
}
