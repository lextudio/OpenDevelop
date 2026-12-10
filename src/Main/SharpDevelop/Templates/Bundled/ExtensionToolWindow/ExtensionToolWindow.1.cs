using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ExtensionNamespace;

/// <summary>A tool window, listed in the View menu.</summary>
[Contribution]
public sealed class ExtensionToolWindow__1 : ToolWindow
{
	public override ToolWindowConfiguration ToolWindowConfiguration => new("ExtensionToolWindow.1") {
		Placement = ToolWindowPlacement.Right,
	};

	public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		=> Task.FromResult(new RemoteUserControl(new ExtensionToolWindow__1Data(), Xaml));

	// The IDE renders this XAML in its own process; it can bind to the view model but has no code-behind.
	const string Xaml = """
		<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Margin="8">
		  <TextBlock Text="{Binding Message}" />
		  <Button Content="Click me" Command="{Binding ClickCommand}" Margin="0,8,0,0" HorizontalAlignment="Left" />
		</StackPanel>
		""";
}

/// <summary>The view model of <see cref="ExtensionToolWindow__1"/>.</summary>
public sealed class ExtensionToolWindow__1Data : NotifyPropertyChangedObject
{
	int clicks;
	string message = "Not clicked yet";

	public ExtensionToolWindow__1Data()
	{
		ClickCommand = new AsyncCommand((_, _) => {
			Message = "Clicked " + ++clicks + " time(s)";
			return Task.CompletedTask;
		});
	}

	public AsyncCommand ClickCommand { get; }

	public string Message {
		get => message;
		set => SetProperty(ref message, value);
	}
}
