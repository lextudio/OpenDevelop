using System.Linq;

using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Gui;

using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class EventHandlerMethodsTests
{
	const string CSharp = """
		using System.Windows;
		namespace sample
		{
		    class Other { void Elsewhere(object sender, RoutedEventArgs e) { } }
		    public partial class MainWindow : Window
		    {
		        void Save_Click(object sender, RoutedEventArgs e) { }
		        private async void Load(object? sender, global::System.Windows.RoutedEventArgs args) { }
		        void Plain(System.Object sender, System.EventArgs e) { }
		        void Slide(object sender, RoutedPropertyChangedEventArgs<double> e) { }
		        void Names(object sender, RoutedPropertyChangedEventArgs<string> e) { }
		        void OneParameter(RoutedEventArgs e) { }
		        int Result(object sender, RoutedEventArgs e) => 0;
		        static void Shared(object sender, RoutedEventArgs e) { }
		        void Generic<T>(object sender, RoutedEventArgs e) { }
		        void ByReference(object sender, ref RoutedEventArgs e) { }
		        void Wrong(string sender, RoutedEventArgs e) { }
		    }
		}
		""";

	const string VisualBasic = """
		Class Other
		    Sub Elsewhere(sender As Object, e As RoutedEventArgs)
		    End Sub
		End Class
		Partial Class MainWindow
		    Private Sub Save_Click(ByVal sender As Object, e As RoutedEventArgs) Handles Me.Loaded
		    End Sub
		    Private Async Sub Load(sender, e As Global.System.Windows.routedeventargs)
		    End Sub
		    Sub Plain(sender As System.Object, e As EventArgs)
		    End Sub
		    Sub Slide(sender As Object, e As RoutedPropertyChangedEventArgs(Of Double))
		    End Sub
		    Function Result(sender As Object, e As RoutedEventArgs) As Integer
		        Return 0
		    End Function
		    Shared Sub Common(sender As Object, e As RoutedEventArgs)
		    End Sub
		    Sub ByReference(sender As Object, ByRef e As RoutedEventArgs)
		    End Sub
		End Class
		""";

	[Theory]
	[InlineData("System.Windows.RoutedEventHandler", "Save_Click,Load")]
	[InlineData("System.EventHandler", "Plain")]
	[InlineData("System.Windows.RoutedPropertyChangedEventHandler`1[[System.Double, System.Private.CoreLib, Version=11.0.0.0]]", "Slide")]
	[InlineData("System.Windows.Input.MouseEventHandler", "")]
	public void ListsTheMethodsThatFitTheEvent(string handlerType, string expected)
	{
		var argsType = EventHandlerSignature.KnownEventArgsTypeName(handlerType)!;
		Assert.Equal(expected, string.Join(",", EventHandlerMethods.Find("Page.xaml.cs", CSharp, "sample.MainWindow", argsType)));
		Assert.Equal(expected, string.Join(",", EventHandlerMethods.Find("Page.xaml.vb", VisualBasic, "sample.MainWindow", argsType)));
	}

	[Fact]
	public void OnlyTheClassOfTheDesignCounts()
	{
		var argsType = EventHandlerSignature.KnownEventArgsTypeName("System.Windows.RoutedEventHandler")!;
		Assert.Equal("sample.MainWindow", EventHandlerMethods.ClassWithMethod("Form1.cs", CSharp, "Save_Click"));
		Assert.Equal("MainWindow", EventHandlerMethods.ClassWithMethod("Form1.vb", VisualBasic, "save_click"));
		Assert.Null(EventHandlerMethods.ClassWithMethod("Form1.cs", CSharp, "InitializeComponent"));
		Assert.Empty(EventHandlerMethods.Find("Page.xaml.cs", CSharp, "other.MainWindow", argsType));
	}

	[Theory]
	[InlineData("System.EventHandler", "global::System.EventArgs")]
	[InlineData("System.EventHandler`1[[System.EventArgs, System.Private.CoreLib]]", "global::System.EventArgs")]
	[InlineData("System.Windows.Forms.MouseEventHandler", "global::System.Windows.Forms.MouseEventArgs")]
	[InlineData("System.Action", null)]
	[InlineData("", null)]
	public void ADelegateOutsideTheConventionHasNoKnownArguments(string handlerType, string? argsType)
		=> Assert.Equal(argsType, EventHandlerSignature.KnownEventArgsTypeName(handlerType));
}
