using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project.Publishing;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The Cancel button of the toolkit's wizard does not take Escape by itself.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class WizardEscapeTests : IDisposable
{
	public WizardEscapeTests() => AddInTestSupport.InitializeServices();

	public void Dispose() => SD.TearDownForUnitTests();

	/// <summary>In a process of its own and on one thread: a picture belongs to the thread that showed it first, and every test has
	/// a thread of its own.</summary>
	[Fact]
	public void TheWizardsCloseWithEscape() => WpfTestChild.Run("-method", "*" + nameof(WizardEscapeTests) + "." + nameof(TheWizardsCloseWithEscape) + "_Child");

	[UIFact]
	public void TheWizardsCloseWithEscape_Child()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by the test of the same name, in a fresh process.");
		ClosesWithEscape(typeof(ICSharpCode.Publishing.PublishWindow), null, Array.Empty<PublishFormat>());
		ClosesWithEscape(typeof(Debugger.AddIn.Ios.Signing.AddSigningTeamWindow));
		ClosesWithEscape(typeof(Debugger.AddIn.Ios.Signing.SignInXcodeWindow));
		ClosesWithEscape(typeof(Debugger.AddIn.Ios.Signing.MacNotarizationWindow));
	}

	static void ClosesWithEscape(Type type, params object?[] arguments)
	{
		var window = (Window)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic, null, arguments, null)!;
		bool isClosed = false;
		window.Closed += (_, _) => isClosed = true;
		var escape = Assert.Single(window.InputBindings.OfType<KeyBinding>(), binding => binding.Key == Key.Escape && binding.Modifiers == ModifierKeys.None);
		// The binding to the wizard gets its value when the dispatcher comes to it, in a real window before it is shown.
		Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
		Assert.Same(window.Content, escape.CommandTarget);
		((RoutedCommand)escape.Command).Execute(escape.CommandParameter, escape.CommandTarget);
		Assert.True(isClosed);
	}
}
