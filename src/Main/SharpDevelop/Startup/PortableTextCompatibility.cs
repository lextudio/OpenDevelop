using System.Windows.Media.ProGPU;
using ProGPU.Wpf.Interop;

namespace ICSharpCode.SharpDevelop.Startup;

/// <summary>Registers LibreWPF's portable text formatter before the first WPF element is measured.</summary>
internal static class PortableTextCompatibility
{
    static bool initialized;
    static readonly object gate = new();

    public static void Initialize()
    {
        lock (gate) {
            if (initialized)
                return;

            // Only the portable media backend uses the portable formatter. On Windows the SDK
            // bootstrap keeps Windows MIL and registers no portable window host, so selecting
            // portable media here would make every Window.Show throw PlatformNotSupportedException.
            if (PortableWpfRuntime.ConfiguredMediaBackend != PortableWpfMediaBackend.Portable) {
                initialized = true;
                return;
            }

            // Registers the portable text formatter. Display-mode text needs no adaptation: LibreWPF
            // formats it through the provider's complete Ideal path when it has no Display provider
            // (0.1.0-preview.69.108.1 and later), so themes keep their own TextFormattingMode.
            ProGpuWpfNativeMediaServices.Initialize();
            initialized = true;
        }
    }
}
