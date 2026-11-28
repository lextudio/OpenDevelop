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
		/// <summary>The persisted property: false (the in-window menu and the system title bar) by default.</summary>
		public const string PropertyName = "CoreProperties.MacWindowIntegration";

		public static bool IsSupported => OperatingSystem.IsMacOS();

		public static bool IsEnabled {
			get {
				if (!IsSupported)
					return false;
				var properties = SD.GetService<IPropertyService>();
				return properties != null && properties.Get(PropertyName, false);
			}
		}

		public static void SetEnabled(bool enabled)
		{
			SD.GetService<IPropertyService>()?.Set(PropertyName, enabled);
		}
	}
}
