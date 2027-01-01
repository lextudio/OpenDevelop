using System.Reflection;
using System.Windows;
using System.Windows.Input;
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

	[WpfFact]
	public void PublishWindow_ClosesWithEscape() => ClosesWithEscape(typeof(ICSharpCode.Publishing.PublishWindow), null, Array.Empty<PublishFormat>());

	[WpfTheory]
	[InlineData(typeof(Debugger.AddIn.Ios.Signing.AddSigningTeamWindow))]
	[InlineData(typeof(Debugger.AddIn.Ios.Signing.SignInXcodeWindow))]
	[InlineData(typeof(Debugger.AddIn.Ios.Signing.MacNotarizationWindow))]
	public void SigningWindow_ClosesWithEscape(Type type) => ClosesWithEscape(type);

	static void ClosesWithEscape(Type type, params object?[] arguments)
	{
		var window = (Window)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic, null, arguments, null)!;
		bool isClosed = false;
		window.Closed += (_, _) => isClosed = true;
		var escape = Assert.Single(window.InputBindings.OfType<KeyBinding>(), binding => binding.Key == Key.Escape && binding.Modifiers == ModifierKeys.None);
		Assert.Same(window.Content, escape.CommandTarget);
		((RoutedCommand)escape.Command).Execute(escape.CommandParameter, escape.CommandTarget);
		Assert.True(isClosed);
	}
}
