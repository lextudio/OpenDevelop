using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>A built project loads the assemblies of its packages for this system, and a component that cannot be created does not keep the form from opening.</summary>
public sealed class DependencyLoadTests
{
	[Theory, InlineData(false), InlineData(true)]
	public async Task ASerialPortOpens_AndAFailingComponentIsNamed(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var output = FormsDesignerHostClientTests.CustomControlFixtureDll();
		var fileName = "/project/Form1" + (vb ? ".vb" : ".cs");
		var text = vb
			? "Partial Class Form1\nInherits System.Windows.Forms.Form\nPrivate Sub InitializeComponent()\nMe.components = New System.ComponentModel.Container()\nMe.port1 = New System.IO.Ports.SerialPort(Me.components)\n"
				+ "Me.failing1 = New FormsDesigner.CustomControlFixture.FailingComponent()\nMe.button1 = New System.Windows.Forms.Button()\nMe.port1.BaudRate = 19200\nMe.failing1.Speed = 5\nMe.Controls.Add(Me.button1)\nEnd Sub\n"
				+ "Private components As System.ComponentModel.IContainer\nFriend WithEvents port1 As System.IO.Ports.SerialPort\nFriend WithEvents failing1 As FormsDesigner.CustomControlFixture.FailingComponent\nFriend WithEvents button1 As System.Windows.Forms.Button\nEnd Class\n"
			: "partial class Form1 : System.Windows.Forms.Form\n{\nprivate void InitializeComponent()\n{\nthis.components = new System.ComponentModel.Container();\nthis.port1 = new System.IO.Ports.SerialPort(this.components);\n"
				+ "this.failing1 = new FormsDesigner.CustomControlFixture.FailingComponent();\nthis.button1 = new System.Windows.Forms.Button();\nthis.port1.BaudRate = 19200;\nthis.failing1.Speed = 5;\nthis.Controls.Add(this.button1);\n}\n"
				+ "private System.ComponentModel.IContainer components;\nprivate System.IO.Ports.SerialPort port1;\nprivate FormsDesigner.CustomControlFixture.FailingComponent failing1;\nprivate System.Windows.Forms.Button button1;\n}\n";
		var snapshot = new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = fileName, DesignerFileName = fileName, ProjectAssemblyPath = output,
			Files = { new DesignerSourceFileSnapshot { FileName = fileName, Kind = "Designer", Text = text } }
		};
		// As the IDE lists them.
		snapshot.ReferencedAssemblyPaths.AddRange(Directory.EnumerateFiles(Path.GetDirectoryName(output)!, "*.dll").Where(path => path != output));
		Assert.Contains(snapshot.ReferencedAssemblyPaths, path => Path.GetFileName(path) == "System.IO.Ports.dll");
		var state = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var warning = Assert.Single(state.Diagnostics, item => item.FileName != "");
		Assert.Equal(("FormsDesigner.FailedComponents", "failing1 (FormsDesigner.CustomControlFixture.FailingComponent): No device."), (warning.ResourceKey, warning.Message));
		Assert.Equal("19200", state.Components.Single(component => component.Name == "port1").Properties.Single(property => property.Name == "BaudRate").Value);

		// From the Toolbox, too.
		state = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.IO.Ports.SerialPort" }, "port2", 5, 5, cancellationToken: timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var saved = (await client.FlushAsync(1, timeout.Token)).Files.Single().Text;
		Assert.Contains("failing1.Speed = 5", saved);
		Assert.Contains("port2", saved);
	}
}
