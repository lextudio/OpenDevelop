// LibreWPF lazily creates process-wide default objects (templates, styles) on whichever thread first
// needs them; the tests build UI on a fresh STA thread each, so running test classes in parallel
// intermittently fails with "a different thread owns it". Run them one at a time.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace OpenDevelop.XamlDom.Tests;

/// <summary>Which WPF implementation this host runs the shared tests against.</summary>
static class TestHost
{
	public const string Name = "LibreWPF";
	public const bool IsLibreWpf = true;
	public static bool IsWindows => OperatingSystem.IsWindows();
}
