using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>Windows Forms controls in a WPF page.</summary>
public sealed class WindowsFormsHostTests
{
	const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

	static DesignerDocumentSnapshot Page(string content)
	{
#if MICROSOFT_WPF_DESIGNER_HOST
		// Windows Forms is in the runtime, whatever the project is.
		var project = WpfSurfaceHostRpcTests.CustomControlFixtureDll();
#else
		var project = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../WpfDesign.SurfaceHost.Tests/Fixtures/WindowsFormsFixture/bin/Debug/net11.0-windows/WindowsFormsFixture.dll"));
#endif
		var snapshot = WpfSurfaceHostRpcTests.Snapshot(1, $"""
			<Canvas xmlns="{Presentation}" xmlns:wf="clr-namespace:System.Windows.Forms;assembly=System.Windows.Forms" Width="300" Height="200" Background="White">{content}</Canvas>
			""", project);
		snapshot.ReferencedAssemblyPaths.AddRange(DesignerReferencePaths.Find(snapshot.ProjectAssemblyPath, "", []));
		return snapshot;
	}

	[Fact]
	public async Task AControlWrittenByHand_IsShown()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var state = await client.OpenAsync(Page("""
			<WindowsFormsHost Canvas.Left="150" Canvas.Top="10" Width="120" Height="80"><wf:Panel BackColor="Red" /></WindowsFormsHost>
			<WindowsFormsHost Canvas.Left="10" Canvas.Top="110" Width="120" Height="30" />
			"""), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.DoesNotContain(state.Diagnostics, item => item.Severity == "Error");
		var hosts = state.Tree!.Children;
		Assert.Equal(["WindowsFormsHost", "WindowsFormsHost"], hosts.Select(node => node.Type));
		Assert.Equal("Panel", hosts[0].Children.Single().Type);
		Assert.Equal((150d, 10d, 120d, 80d), (hosts[0].X, hosts[0].Y, hosts[0].Width, hosts[0].Height));
		// Without a control it draws nothing, but has its place, so that the designer can outline it.
		Assert.Equal((10d, 110d, 120d, 30d), (hosts[1].X, hosts[1].Y, hosts[1].Width, hosts[1].Height));

#if !MICROSOFT_WPF_DESIGNER_HOST
		// Microsoft's is a window of its own and is not drawn in a page without a window; the designer outlines it.
		if (state.Diagnostics.Any(item => item.Message.Contains("software fallback frame", StringComparison.Ordinal)))
			return; // no GPU
		var pixels = DesignerFrameCodec.DecodeDeflateBase64(state.Render!.Data);
		var at = (50 * state.Render.Width + 210) * 4;
		Assert.Equal((0, 0, 255), (pixels[at], pixels[at + 1], pixels[at + 2]));
#endif
	}

	[Fact]
	public async Task ADrop_WritesWindowsFormsHostWithoutAPrefix()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(Page(""), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var added = await client.AddElementAsync(1, opened.Tree!.Id, new DesignerToolboxItemInfo {
			Name = "WindowsFormsHost", DisplayName = "WindowsFormsHost", TypeName = "WindowsFormsHost", XamlNamespace = Presentation
		}, "", 20, 30, cancellationToken: timeout.Token);
		Assert.True(added.Accepted, added.Error);
		var text = (await client.FlushAsync(1, timeout.Token)).Files.Single().Text;
		Assert.Contains("<WindowsFormsHost ", text, StringComparison.Ordinal);
		Assert.DoesNotContain("WindowsFormsIntegration", text, StringComparison.Ordinal);
		var node = added.Tree!.Children.Single();
		Assert.Equal((20d, 30d), (node.X, node.Y));
		Assert.True(node.Width > 0 && node.Height > 0);
	}
}
