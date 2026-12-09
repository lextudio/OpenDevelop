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
	}
}
