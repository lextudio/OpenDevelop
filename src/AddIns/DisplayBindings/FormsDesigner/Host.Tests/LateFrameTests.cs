using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>Not beside other tests: a host that one of them starts meanwhile would take the delay over from the environment.</summary>
[CollectionDefinition(nameof(LateFrameTests), DisableParallelization = true)]
public sealed class LateFrameCollection;

[Collection(nameof(LateFrameTests))]
public sealed class LateFrameTests
{
	/// <summary>The IDE asks again for a frame that says it is temporary, so only the replacement of a late picture may say so.</summary>
	[Fact]
	public async Task TheFrameOfASlowGpu_IsTemporary_UntilThePictureIsThere()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		FormsDesignerHostClient started;
		Environment.SetEnvironmentVariable("OPENDEVELOP_FORMS_READBACK_DELAY_MS", "15000");
		try {
			started = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		} finally {
			Environment.SetEnvironmentVariable("OPENDEVELOP_FORMS_READBACK_DELAY_MS", null);
		}
		using var client = started;
		var state = await client.OpenAsync(new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = "namespace Sample; partial class Form1 : System.Windows.Forms.Form { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = "namespace Sample;\npartial class Form1\n{\nprivate void InitializeComponent()\n{\nthis.Name = \"Form1\";\n}\n}\n" }
			}
		}, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.True(state.Render!.IsTemporary);
		var sequence = state.Render.Sequence;
		while (state.Render!.IsTemporary) {
			await Task.Delay(500, timeout.Token);
			// What the IDE does: it selects what is selected, here nothing.
			state = await client.SetSelectionAsync(1, [], timeout.Token);
		}
		Assert.NotEmpty(state.Render.PngBase64);
		Assert.True(state.Render.Sequence > sequence);
	}
}
