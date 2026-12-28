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
		foreach (var (key, text) in new[] { ("CommonControls", "Common WPF Controls"), ("AllControls", "All WPF Controls"), ("ProjectControls", "{0} Controls") })
			AddInTestSupport.KeyEchoingResourceService.Overrides["WpfDesign.Toolbox." + key] = text;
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
			Assert.Equal(["ToolboxPageA Controls", "ToolboxPageZ Controls"], Groups());
			// As in Visual Studio: the controls of the project, a few common ones, and all.
			var groups = SharedToolbox.Instance.VisibleItems.GroupBy(item => item.CategoryName).ToList();
			Assert.Equal(["ToolboxPageA Controls", "ToolboxPageZ Controls", "Common WPF Controls", "All WPF Controls"], groups.Select(group => group.Key));
			foreach (var group in groups.Skip(2))
			{
				var names = group.Select(item => item.DisplayName).ToList();
				Assert.Equal("Pointer", names[0]);
				Assert.Equal(names.Skip(1).OrderBy(name => name, StringComparer.OrdinalIgnoreCase), names.Skip(1));
			}
			Assert.Equal(15, groups[2].Count() - 1);
			Assert.Empty(groups[2].Select(item => item.DisplayName).Except(groups[3].Select(item => item.DisplayName)));
			Assert.Equal("Pointer", SharedToolbox.Instance.SelectedItem.DisplayName);

			toolbox.ShowFor(secondPage, []);
			Assert.Empty(Groups());
			// The answer for a page that is not in front any more.
			toolbox.Update(firstPage, firstScopes);
			Assert.Empty(Groups());
			toolbox.Update(secondPage, await toolbox.AddProjectControlsAsync(second, "", []));
			Assert.Equal(["ToolboxPageY Controls"], Groups());

			toolbox.ShowFor(firstPage, firstScopes);
			Assert.Equal(["ToolboxPageA Controls", "ToolboxPageZ Controls"], Groups());
			Assert.Contains(SharedToolbox.Instance.VisibleItems, item => item.DisplayName == "StackPanel");

			// A form takes no WPF controls. Its groups are those of Visual Studio, after the project's.
			foreach (var (key, text) in new[] { ("AllWindowsForms", "All Windows Forms"), ("CommonControls", "Common Controls"), ("Containers", "Containers"),
				("MenusAndToolbars", "Menus & Toolbars"), ("Data", "Data"), ("Components", "Components"), ("Printing", "Printing"), ("Dialogs", "Dialogs") })
				AddInTestSupport.KeyEchoingResourceService.Overrides["FormsDesigner.Toolbox." + key] = text;
			ICSharpCode.SharpDevelop.SD.Services.AddService(typeof(System.Drawing.Design.IToolboxService),
				FileChangeWatcherTests.Answering<System.Drawing.Design.IToolboxService>.Create((_, _) => null));
			toolbox.GetToolboxControl([]);
			SharedToolbox.Instance.AddItems([new SharedToolboxItem("ToolboxForms Components", "ToolboxGauge", "winforms")]);
			toolbox.GetToolboxControl([]);
			Assert.Equal(["ToolboxForms Components"], Groups());
			Assert.All(SharedToolbox.Instance.VisibleItems, item => Assert.Equal("winforms", item.Scope));
			groups = SharedToolbox.Instance.VisibleItems.GroupBy(item => item.CategoryName).ToList();
			Assert.Equal(["ToolboxForms Components", "All Windows Forms", "Common Controls", "Containers", "Menus & Toolbars", "Data", "Components", "Printing", "Dialogs"],
				groups.Select(group => group.Key));
			var all = groups[1].Select(item => item.DisplayName).ToList();
			foreach (var group in groups.Skip(1))
			{
				var names = group.Select(item => item.DisplayName).ToList();
				Assert.Equal("Pointer", names[0]);
				Assert.Equal(names.Skip(1).OrderBy(name => name, StringComparer.OrdinalIgnoreCase), names.Skip(1));
				Assert.Empty(names.Except(all));
			}
			Assert.Contains("SplitContainer", groups[3].Select(item => item.DisplayName));
			Assert.Contains("SerialPort", groups[6].Select(item => item.DisplayName));
			Assert.Equal("Pointer", SharedToolbox.Instance.SelectedItem.DisplayName);
			Assert.Equal(["Common Controls"], groups.Select(group => group.Key).Where(SharedToolbox.Instance.IsGroupOpen));
			Assert.Equal("Common Controls", SharedToolbox.Instance.SelectedItem.CategoryName);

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
