using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>A component of the Toolbox whose type is not there or whose constructor fails is refused with the reason. A form with components of types that are not there opens without them, says so, and keeps their code.</summary>
public sealed class MissingComponentTests
{
	[Fact]
	public async Task ARefusedComponent_SaysWhy()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		Assert.True((await client.OpenAsync(new() {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.cs",
			Files = { new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Designer", Text = "partial class Form1 : System.Windows.Forms.Form\n{\nprivate void InitializeComponent()\n{\n}\n}\n" } }
		}, timeout.Token)).Accepted);
		async Task<string> RefusalOf(string type)
			=> (await Assert.ThrowsAnyAsync<Exception>(() => client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = type }, "added1", 5, 5, cancellationToken: timeout.Token))).Message;

		foreach (var (type, package) in new[] { ("System.IO.Ports.SerialPort", "System.IO.Ports"), ("System.Diagnostics.PerformanceCounter", "System.Diagnostics.PerformanceCounter") }) {
			var refused = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = type }, "added1", 5, 5, cancellationToken: timeout.Token);
			Assert.False(refused.Accepted);
			var reason = Assert.Single(refused.Diagnostics);
			Assert.Equal(("FormsDesigner.MissingPackage", package), (reason.ResourceKey, reason.Message));
			Assert.Contains($"{type} is in the NuGet package {package}.", refused.Error);
		}
		Assert.Contains("Missing.Gauge was not found. Add the package or reference", await RefusalOf("Missing.Gauge"));
		// This one exists only on Windows; elsewhere its constructor fails.
		if (!OperatingSystem.IsWindows()) {
			var reason = await RefusalOf("System.Diagnostics.EventLog");
			Assert.Contains("System.Diagnostics.EventLog", reason);
			Assert.DoesNotContain("target of an invocation", reason);
		}
		var saved = (await client.FlushAsync(1, timeout.Token)).Files.Single().Text;
		Assert.DoesNotContain("added1", saved);
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task TheFormNamesThem_AndKeepsTheirCode(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var fileName = "/project/Form1" + (vb ? ".vb" : ".cs");
		// "Tag" is a property of the form, so its value is no component.
		var text = vb
			? "Partial Class Form1\nInherits System.Windows.Forms.Form\nPrivate Sub InitializeComponent()\nMe.gauge1 = New Missing.Controls.Gauge()\nMe.port1 = New Missing.Port(Me.components)\n"
				+ "Me.button1 = New System.Windows.Forms.Button()\nMe.gauge1.Value = 5\nMe.Tag = New Missing.Info()\nMe.Controls.Add(Me.gauge1)\nMe.Controls.Add(Me.button1)\nEnd Sub\n"
				+ "Friend WithEvents gauge1 As Missing.Controls.Gauge\nFriend WithEvents port1 As Missing.Port\nFriend WithEvents button1 As System.Windows.Forms.Button\nEnd Class\n"
			: "partial class Form1 : System.Windows.Forms.Form\n{\nprivate void InitializeComponent()\n{\nthis.gauge1 = new global::Missing.Controls.Gauge();\nthis.port1 = new Missing.Port(this.components);\n"
				+ "this.button1 = new System.Windows.Forms.Button();\nthis.gauge1.Value = 5;\nthis.Tag = new Missing.Info();\nthis.Controls.Add(this.gauge1);\nthis.Controls.Add(this.button1);\n}\n"
				+ "private Missing.Controls.Gauge gauge1;\nprivate Missing.Port port1;\nprivate System.Windows.Forms.Button button1;\n}\n";
		var state = await client.OpenAsync(new() {
			Version = 1, PrimaryFileName = fileName, DesignerFileName = fileName, Files = { new DesignerSourceFileSnapshot { FileName = fileName, Kind = "Designer", Text = text } }
		}, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var warning = Assert.Single(state.Diagnostics, item => item.FileName != "");
		Assert.Equal(("FormsDesigner.MissingComponents", "gauge1 (Missing.Controls.Gauge), port1 (Missing.Port)"), (warning.ResourceKey, warning.Message));

		var changed = await client.SetPropertyAsync(1, "button1", "Text", "OK", timeout.Token);
		Assert.True(changed.Accepted, changed.Error);
		Assert.Single(changed.Diagnostics, item => item.ResourceKey == "FormsDesigner.MissingComponents");
		var saved = (await client.FlushAsync(1, timeout.Token)).Files.Single().Text.Replace(vb ? "Me." : "this.", "");
		foreach (var kept in new[] { "Missing.Controls.Gauge()", "Missing.Port(", "gauge1.Value = 5", "Controls.Add(gauge1)" })
			Assert.Contains(kept, saved);
	}
}
