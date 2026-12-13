using System;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>
	/// The persisted user choice for the macOS window integration: a fused title bar (traffic lights over the
	/// window content) and AppKit's native menu bar instead of the in-window one. LibreWPF implements both as
	/// attached properties (<c>System.Windows.Platform.MacOS.MacWindow</c> / <c>MacMenu</c>); this type only owns
	/// the setting, and the workbench applies it. Everywhere except macOS it is unsupported and off.
	/// </summary>
	public static class MacWindowIntegration
	{
		/// <summary>
		/// The persisted property. On by default: a macOS build fuses the title bar and uses the native menu bar
		/// unless the user turns it off in Tools &gt; Options.
		/// </summary>
		public const string PropertyName = "CoreProperties.MacWindowIntegration";

		public static bool IsSupported => OperatingSystem.IsMacOS();

		public static bool IsEnabled {
			get {
				if (!IsSupported)
					return false;
				var properties = SD.GetService<IPropertyService>();
				return properties != null && properties.Get(PropertyName, true);
			}
		}

		public static void SetEnabled(bool enabled)
		{
			SD.GetService<IPropertyService>()?.Set(PropertyName, enabled);
		}

		/// <summary>
		/// The persisted property for the translucent window: the macOS material behind the title bar, the
		/// toolbars, the docking frame and the tool pads. On by default; part of the integration above.
		/// </summary>
		public const string BackdropPropertyName = "CoreProperties.MacWindowBackdrop";

		/// <summary>
		/// Whether the translucent window is wanted. The host can only add the material to a window created
		/// with it, so turning it on takes effect at the next start; turning it off applies immediately.
		/// </summary>
		public static bool IsBackdropEnabled => IsEnabled && IsBackdropPreferred;

		/// <summary>The stored choice for the translucent window, whether or not the integration is on.</summary>
		public static bool IsBackdropPreferred {
			get {
				var properties = SD.GetService<IPropertyService>();
				return properties != null && properties.Get(BackdropPropertyName, true);
			}
		}

		public static void SetBackdropEnabled(bool enabled)
		{
			SD.GetService<IPropertyService>()?.Set(BackdropPropertyName, enabled);
		}

		/// <summary>
		/// The persisted property for which material the translucent window shows. The names are the Windows
		/// ones (LibreWPF's <c>MacBackdrop</c> has a value of the same name for each, shown with the nearest
		/// macOS material), from the least to the most see-through.
		/// </summary>
		public const string BackdropMaterialPropertyName = "CoreProperties.MacWindowBackdropMaterial";

		/// <summary>The materials the user can choose, in the order the option lists them.</summary>
		public static readonly string[] BackdropMaterials = { "Mica", "MicaAlt", "Acrylic", "ThinAcrylic" };

		public const string DefaultBackdropMaterial = "MicaAlt";

		/// <summary>The stored material; anything else that was stored reads as the default.</summary>
		public static string BackdropMaterial {
			get {
				var properties = SD.GetService<IPropertyService>();
				return NormalizeBackdropMaterial(properties?.Get(BackdropMaterialPropertyName, DefaultBackdropMaterial));
			}
		}

		public static string NormalizeBackdropMaterial(string material)
		{
			return Array.IndexOf(BackdropMaterials, material) >= 0 ? material : DefaultBackdropMaterial;
		}

		public static void SetBackdropMaterial(string material)
		{
			SD.GetService<IPropertyService>()?.Set(BackdropMaterialPropertyName, NormalizeBackdropMaterial(material));
		}

		/// <summary>
		/// Whether text is drawn by macOS itself (CoreText), so it has the weight and smoothing of other Mac apps,
		/// instead of LibreWPF's own glyph rasterizer. On by default; independent of the window integration above.
		/// </summary>
		public const string NativeTextPropertyName = "CoreProperties.MacNativeTextRendering";

		public static bool IsNativeTextEnabled {
			get {
				if (!IsSupported)
					return false;
				var properties = SD.GetService<IPropertyService>();
				return properties == null || properties.Get(NativeTextPropertyName, true);
			}
		}

		public static void SetNativeTextEnabled(bool enabled)
		{
			SD.GetService<IPropertyService>()?.Set(NativeTextPropertyName, enabled);
		}

		/// <summary>
		/// Mirrors the persisted choice onto LibreWPF. Open windows pick it up on their next frame, so the option
		/// takes effect without a restart. No-op off macOS.
		/// </summary>
		public static void ApplyNativeText()
		{
			if (!IsSupported)
				return;
			System.Windows.Media.ProGPU.ProGpuWpfTextRendering.UseNativeGlyphRasterization = IsNativeTextEnabled;
			LoggingService.Info("macOS native text rendering: " + System.Windows.Media.ProGPU.ProGpuWpfTextRendering.UseNativeGlyphRasterization);
		}
	}
}
