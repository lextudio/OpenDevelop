using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using AvalonDock;
using AvalonDock.Controls;
using Vs2013Keys = AvalonDock.Themes.VS2013.Themes.ResourceKeys;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// The translucent macOS workbench. When the window has a behind-window material
	/// (<c>MacWindow.Backdrop</c>, applied by the host), the surfaces between the solid parts clear their
	/// backgrounds so the material shows through: the window itself, the title-bar strip, the toolbar tray
	/// (around the strips, which then sit on the docking frame's 6 px gutter), the status bar, the docking frame
	/// and the splitters between panes. Solid parts keep
	/// their colour: every toolbar strip (<c>ToolWindowBackground</c>), every pane, empty or not, with its tabs
	/// and caption, the documents, popups (<c>PopupBackground</c>) and the boxes of standard controls
	/// (<c>ControlBackground</c>), so no button or pane title floats on its own over the material.
	/// </summary>
	/// <remarks>
	/// Overrides are scoped, never put in application resources: the chrome elements get the cleared
	/// <c>WindowBackground</c> in their own resources, and the splitters get the cleared AvalonDock background
	/// in a style derived from the theme's (that key is also the AvalonDock tooltip and context-menu background).
	/// </remarks>
	static class MacWindowGlass
	{
		const string WindowBackgroundKey = "WindowBackground";

		static readonly Brush Clear = Brushes.Transparent;
		// The docking frame's gutter: AvalonDock leaves 6 px around the panes and between them (the splitters).
		static readonly object StripMargin = new Thickness(6, 6, 0, 0);
		// What the chrome elements override, each value a single instance so it can be recognised on removal.
		// WindowBackground is the surface key; ToolWindowBackground is the toolbar strips' own background and
		// stays solid. The strip margin moves each strip onto the 6 px gutter, so the first strip starts where
		// the panes start and the gaps between strips match the gaps between panes.
		static readonly (object Key, object Value)[] ChromeOverrides = {
			(WindowBackgroundKey, Clear),
			("ToolBarStripMargin", StripMargin),
		};

		static Window window;
		static FrameworkElement[] chrome = Array.Empty<FrameworkElement>();
		static DockingManager manager;
		static bool themeHooked;

		/// <summary>Whether the chrome is currently translucent.</summary>
		public static bool IsActive { get; private set; }

		/// <summary>The workbench window and the chrome elements (outside the docking frame) to clear.</summary>
		public static void AttachWindow(Window workbenchWindow, params FrameworkElement[] chromeElements)
		{
			if (window != null && IsActive)
				ApplyToWindow(false);
			window = workbenchWindow;
			chrome = chromeElements ?? Array.Empty<FrameworkElement>();
			ApplyToWindow(IsActive);
		}

		/// <summary>The docking frame; called when the layout creates it.</summary>
		public static void AttachDockingManager(DockingManager dockingManager)
		{
			if (manager != null && IsActive)
				ApplyToManager(manager, false);
			manager = dockingManager;
			if (!themeHooked) {
				themeHooked = true;
				// A theme change replaces the splitter style the override derives from: derive it again.
				IdeThemeService.ThemeChanged += (_, _) => {
					if (manager != null && IsActive)
						ApplyToManager(manager, true);
				};
			}
			ApplyToManager(manager, IsActive);
		}

		/// <summary>Turns the translucent chrome on or off. Only on while the host reports a material.</summary>
		public static void SetActive(bool active)
		{
			if (active == IsActive)
				return;
			IsActive = active;
			ApplyToWindow(active);
			if (manager != null)
				ApplyToManager(manager, active);
		}

		static void ApplyToWindow(bool active)
		{
			if (window == null)
				return;
			if (active)
				window.Background = Clear;
			else
				window.SetResourceReference(Control.BackgroundProperty, WindowBackgroundKey);
			foreach (var element in chrome) {
				if (element != null)
					SetOverrides(element.Resources, ChromeOverrides, active);
			}
		}

		static void ApplyToManager(DockingManager dockingManager, bool active)
		{
			dockingManager.ClearValue(Control.BackgroundProperty);
			if (dockingManager.Resources[typeof(LayoutGridResizerControl)] is Style { Resources: { } own } && own.Contains(Vs2013Keys.Background))
				dockingManager.Resources.Remove(typeof(LayoutGridResizerControl));
			if (!active)
				return;

			// The manager's own Background key is also the AvalonDock tooltip and context menu background,
			// so the frame is cleared by a local value instead of by that key.
			// Panes keep the theme's solid backgrounds (TabBackground), so an empty pane is solid too.
			dockingManager.Background = Clear;
			// The splitters between panes paint the Background key; the resizer style only resolves its own.
			dockingManager.Resources[typeof(LayoutGridResizerControl)] = Derive(
				dockingManager.TryFindResource(typeof(LayoutGridResizerControl)) as Style, typeof(LayoutGridResizerControl),
				Vs2013Keys.Background);
		}

		static Style Derive(Style basedOn, Type targetType, params object[] clearedKeys)
		{
			var resources = new ResourceDictionary();
			foreach (var key in clearedKeys)
				resources[key] = Clear;
			return new Style(targetType, basedOn) { Resources = resources };
		}

		static void SetOverrides(ResourceDictionary resources, (object Key, object Value)[] overrides, bool active)
		{
			foreach (var (key, value) in overrides) {
				if (active) {
					if (!resources.Contains(key))
						resources[key] = value;
				} else if (resources.Contains(key) && ReferenceEquals(resources[key], value)) {
					resources.Remove(key);
				}
			}
		}
	}
}
