using System.Windows;

namespace BamlFixture;

public partial class MainWindow : Window
{
	public MainWindow() => InitializeComponent();

	void OnGreet(object sender, RoutedEventArgs e) => Greeting.Text = "Greeted";
}
