using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>What a control from the Toolbox shows at first.</summary>
public sealed class NewControlTextTests
{
	[Fact]
	public async Task AControlThatShowsItsText_GetsItsName()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var opened = await client.OpenAsync(new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs", Language = "CSharp",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = "partial class Form1 : System.Windows.Forms.Form { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = "partial class Form1\n{\n    void InitializeComponent()\n    {\n        this.ClientSize = new System.Drawing.Size(400, 300);\n    }\n}\n" }
			}
		}, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		foreach (var type in new[] { "Button", "CheckBox", "RadioButton", "Label", "LinkLabel", "GroupBox", "TextBox", "RichTextBox", "MaskedTextBox", "ComboBox", "ListBox", "NumericUpDown", "DomainUpDown", "Panel", "PictureBox" }) {
			var name = "new" + type;
			var state = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms." + type }, name, 10, 10, cancellationToken: timeout.Token);
			Assert.True(state.Accepted, state.Error);
			var hasText = type is "Button" or "CheckBox" or "RadioButton" or "Label" or "LinkLabel" or "GroupBox";
			var text = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
			Assert.True(hasText == text.Contains($"{name}.Text = \"{name}\";"), type + "\n" + text);
		}
	}
}
