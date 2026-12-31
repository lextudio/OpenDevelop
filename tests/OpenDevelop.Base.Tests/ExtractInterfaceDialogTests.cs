using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop.Editor.Dialogs;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The dialog proposed the name of an interface that exists, and OK wrote a second one.</summary>
public sealed class ExtractInterfaceDialogTests
{
	[Fact]
	public void The_name_proposed_is_free()
	{
		Assert.Equal("IFoo", ExtractInterfaceDialog.FreeName("IFoo", new HashSet<string> { "Foo" }));
		Assert.Equal("IFoo2", ExtractInterfaceDialog.FreeName("IFoo", new HashSet<string> { "IFoo", "IFoo1" }));
	}

	[Fact]
	public void OK_is_grey_while_the_name_exists() => WpfTestChild.Run("-method", "*ExtractInterfaceDialogChildTests.OK_Child");
}

public sealed class ExtractInterfaceDialogChildTests
{
	[UIFact]
	public void OK_Child()
	{
		Assert.SkipUnless(Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") == "1", "Run only by ExtractInterfaceDialogTests in a fresh process.");
		AddInTestSupport.InitializeServices();
		var dialog = new ExtractInterfaceDialog { TakenNames = new HashSet<string> { "IFoo" }, InterfaceName = "IFoo", NewFileName = "IBar.cs" };
		var name = (TextBox)dialog.FindName("interfaceNameTextBox");
		var ok = (Button)dialog.FindName("okButton");
		var problem = (TextBlock)dialog.FindName("nameProblemText");

		Assert.Equal((false, Visibility.Visible), State());
		Assert.NotEmpty(problem.Text);
		name.Text = "IFoo1";
		Assert.Equal((true, Visibility.Collapsed), State());
		name.Text = "IFoo";
		Assert.Equal((false, Visibility.Visible), State());

		(bool, Visibility) State()
		{
			Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
			return (ok.IsEnabled, problem.Visibility);
		}
	}
}
