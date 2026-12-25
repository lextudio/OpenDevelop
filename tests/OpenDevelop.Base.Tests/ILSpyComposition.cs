using System.IO;
using System.Windows;
using ICSharpCode.ILSpy;
using ICSharpCode.SharpDevelop;
using TomsToolbox.Wpf.Composition;

namespace OpenDevelop.Base.Tests;

/// <summary>The decompiler's services without the IDE. A process can register them only once, so the tests share them.</summary>
static class ILSpyComposition
{
	static bool started;

	/// <summary>Call it on the thread of a UI test, and SD.TearDownForUnitTests when the test is over.</summary>
	public static void Start()
	{
		SD.InitializeForUnitTests(); // the decompiler's options are among the IDE's properties
		if (Application.Current == null)
			_ = new Application(); // ILSpy's themes are part of its resources
		if (started)
			return;
		started = true;
		// ILSpy reads and saves its settings, the list of assemblies too, in the user's profile unless a file is named.
		App.CommandLineArguments.ConfigFile = Path.Combine(AppContext.BaseDirectory, "ILSpyMenuTests.xml");
		ExportProviderLocator.Register(App.Initialize());
	}
}
