using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The badge of Restricted Mode in the status bar.</summary>
public sealed class TrustBadgeTests
{
	[Fact]
	public void The_badge_can_be_read_under_the_pointer()
		=> WpfTestChild.Run("-method", "*TrustBadgeChildTests.Hover_Child");
}

public sealed class TrustBadgeChildTests
{
	[UITheory]
	[InlineData("Light")]
	[InlineData("Dark")]
	public void Hover_Child(string theme)
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by TrustBadgeTests in a fresh process.");
		AddInTestSupport.InitializeServices();
		try {
			const BindingFlags hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
			var type = Assembly.Load("OpenDevelop").GetType("ICSharpCode.SharpDevelop.Workbench.SDStatusBar", throwOnError: true)!;
			var bar = Activator.CreateInstance(type, nonPublic: true)!;
			var badge = (Button)type.GetField("trustBadge", hidden)!.GetValue(bar)!;
			((ContentControl)badge.Parent).Content = null;

			var root = new Border { Child = badge };
			root.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/OpenDevelop;component/Themes/Theme.{theme}.xaml", UriKind.Relative) });
			badge.ApplyTemplate();
			root.Measure(new Size(300, 30));
			root.Arrange(new Rect(0, 0, 300, 30));
			var ground = Assert.IsType<Border>(badge.Template.FindName("Bd", badge));
			Assert.Equal(Colors.DarkOrange, ((SolidColorBrush)ground.Background).Color);

			var pointer = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey", hidden)!.GetValue(null)!;
			badge.SetValue(pointer, true);

			Assert.Equal(Colors.Chocolate, ((SolidColorBrush)ground.Background).Color);
			Assert.Equal(Colors.White, ((SolidColorBrush)badge.Foreground).Color);
		} finally {
			ICSharpCode.SharpDevelop.SD.TearDownForUnitTests();
		}
	}
}
