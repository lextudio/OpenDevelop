using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.WpfDesign.AddIn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The Toolbox of the WPF designer. In a child process: there is one Toolbox, which belongs to the thread that asks first.</summary>
public sealed class WpfToolboxTests
{
	[Fact]
	public void Toolbox() => WpfTestChild.Run("-method", "*WpfToolboxChildTests." + nameof(WpfToolboxChildTests.TheToolboxHasOnlyTheControlsThatTheProjectOfThePageCanUse));
}

public sealed class WpfToolboxChildTests
{
	/// <summary>Two projects with a control of the same name, whose pages are opened one after the other.</summary>
	[UIFact]
	public async Task TheToolboxHasOnlyTheControlsThatTheProjectOfThePageCanUse()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by WpfToolboxTests in a fresh process.");
		if (Application.Current == null)
			_ = new Application();
		AddInTestSupport.InitializeServices();
		var folder = Directory.CreateTempSubdirectory("wpf-toolbox-pages").FullName;
		try
		{
			string Project(string name)
			{
				var path = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, name)).FullName, name + ".dll");
				WpfProjectControlFinderTests.Compile(path, $"namespace {name} {{ public class ToolboxGauge : System.Windows.Controls.Control {{ }} }}");
				return path;
			}
			var (first, second, library) = (Project("ToolboxPageZ"), Project("ToolboxPageY"), Project("ToolboxPageA"));
			var toolbox = WpfToolbox.Instance;
			string[] Groups() => SharedToolbox.Instance.VisibleItems.Where(item => item.DisplayName == "ToolboxGauge").Select(item => item.CategoryName).ToArray();

			object firstPage = new(), secondPage = new();
			toolbox.ShowFor(firstPage, []);
			var firstScopes = await toolbox.AddProjectControlsAsync(first, "", [library]);
			toolbox.Update(firstPage, firstScopes);
			Assert.Equal(["ToolboxPageA", "ToolboxPageZ"], Groups());
			Assert.Equal("Pointer", SharedToolbox.Instance.VisibleItems.First().DisplayName);

			toolbox.ShowFor(secondPage, []);
			Assert.Empty(Groups());
			// The answer for a page that is not in front any more.
			toolbox.Update(firstPage, firstScopes);
			Assert.Empty(Groups());
			toolbox.Update(secondPage, await toolbox.AddProjectControlsAsync(second, "", []));
			Assert.Equal(["ToolboxPageY"], Groups());

			toolbox.ShowFor(firstPage, firstScopes);
			Assert.Equal(["ToolboxPageA", "ToolboxPageZ"], Groups());
			Assert.Contains(SharedToolbox.Instance.VisibleItems, item => item.DisplayName == "StackPanel");

			// A form takes no WPF controls.
			SharedToolbox.Instance.AddItems([new SharedToolboxItem("Windows Forms", "ToolboxGauge", "winforms")]);
			toolbox.GetToolboxControl([]);
			Assert.Equal(["Windows Forms"], Groups());
			Assert.All(SharedToolbox.Instance.VisibleItems, item => Assert.Equal("winforms", item.Scope));

			toolbox.ShowFor(firstPage, firstScopes);
			Assert.Contains(SharedToolbox.Instance.VisibleItems, item => item.DisplayName == "StackPanel");
			// A page takes no Windows Forms controls, only what can hold them.
			Assert.DoesNotContain(SharedToolbox.Instance.VisibleItems, item => item.Scope == "winforms");
			var host = Assert.IsType<DesignerToolboxItemInfo>(SharedToolbox.Instance.FindVisibleItem("WindowsFormsHost").Payload);
			Assert.Equal("http://schemas.microsoft.com/winfx/2006/xaml/presentation", host.XamlNamespace);
		}
		finally
		{
			SharedToolbox.Instance.RemoveItems(item => item.DisplayName == "ToolboxGauge");
			Directory.Delete(folder, recursive: true);
		}
	}
}
