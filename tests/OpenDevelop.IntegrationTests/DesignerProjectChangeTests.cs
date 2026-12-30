using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// An open design view follows its project: when the project file on disk moves to another Windows Forms or WPF, the design is
/// loaded again by the design host of that one. Off Windows the Microsoft ones can only be reported as unavailable.
/// </summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class DesignerProjectChangeTests(OpenDevelopAppFixture app)
{
	[Fact]
	public async Task WpfDesign_FollowsTheProjectToAnotherWpf_AndKeepsUnsavedEdits()
	{
		var directory = CopySample(Path.GetDirectoryName(app.MicrosoftWpfSampleSolutionPath)!, Path.GetDirectoryName(app.MicrosoftWpfSampleSolutionPath)!);
		var projectPath = Path.Combine(directory, "MicrosoftWpfSample.csproj");
		// The version that both can use, so that only the first line changes.
		var microsoft = (await File.ReadAllTextAsync(projectPath)).Replace("net10.0-windows", "net11.0-windows");
		await File.WriteAllTextAsync(projectPath, microsoft);
		var openAvalon = microsoft.Replace("Microsoft.NET.Sdk", "OpenAvalon.Sdk");
		var xamlPath = Path.Combine(directory, "MainWindow.xaml");
		await OpenAsync(Path.Combine(directory, "MicrosoftWpfSample.slnx"), xamlPath);
		await WaitForDesignAsync("od.wpf-designer.status", RuntimeCell.WpfBackendName(RuntimeCell.MicrosoftWpf), available: OperatingSystem.IsWindows());

		await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(projectPath, openAvalon);
		var loaded = await WaitForDesignAsync("od.wpf-designer.status", RuntimeCell.WpfBackendName(RuntimeCell.LibreWpf), available: true);

		await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
		await SelectButtonAsync();
		Assert.True((await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Content", "Unsaved")).GetProperty("success").GetBoolean());
		Assert.True((await app.InvokeAsync("od.wpf-designer.flush-pending-transaction")).ValueKind == JsonValueKind.Object);

		// The same WPF as before: the session goes on, with its undo.
		await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(projectPath, openAvalon.Replace("</PropertyGroup>", "<Product>Other</Product></PropertyGroup>"));
		await Task.Delay(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
		var same = await app.InvokeAsync("od.wpf-designer.status");
		Assert.True(same.GetProperty("designerLoaded").GetBoolean(), same.ToString());
		Assert.Equal(loaded.GetProperty("hostProcessId").GetInt32(), same.GetProperty("hostProcessId").GetInt32());
		Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
		Assert.True((await app.InvokeAsync("od.wpf-designer.redo")).GetProperty("success").GetBoolean());

		await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(projectPath, microsoft);
		await WaitForDesignAsync("od.wpf-designer.status", RuntimeCell.WpfBackendName(RuntimeCell.MicrosoftWpf), available: OperatingSystem.IsWindows());
		await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(projectPath, openAvalon);
		await WaitForDesignAsync("od.wpf-designer.status", RuntimeCell.WpfBackendName(RuntimeCell.LibreWpf), available: true);
		await SelectButtonAsync();
		var content = await app.InvokeAsync("od.wpf-designer.properties-pad.get", "Content");
		Assert.Contains("Unsaved", content.ToString());
		Assert.DoesNotContain("Unsaved", await File.ReadAllTextAsync(xamlPath));
		Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
		Assert.Contains("Unsaved", await File.ReadAllTextAsync(xamlPath));

		async Task SelectButtonAsync()
			=> Assert.True((await app.InvokeAsync("od.wpf-designer.select", "NativeButton")).GetProperty("success").GetBoolean());
	}

	[Fact]
	public async Task FormsDesign_FollowsTheProjectToAnotherWindowsForms()
	{
		var directory = CopySample(Path.GetDirectoryName(app.WinFormsSampleSolutionPath)!, Path.GetDirectoryName(app.LibreWinFormsSampleSolutionPath)!);
		var projectPath = Path.Combine(directory, "WinFormsSample.csproj");
		var microsoft = await File.ReadAllTextAsync(projectPath);
		var openAvalon = microsoft.Replace("Microsoft.NET.Sdk", "OpenAvalon.Sdk")
			.Replace("<UseMicrosoftDesktopRuntime>true</UseMicrosoftDesktopRuntime>", "")
			.Replace("</Project>", $"<ItemGroup><None Include=\"{app.WinFormsSampleSolutionPath}\" Link=\"OnlyOpenAvalon.txt\" /></ItemGroup></Project>");
		await OpenAsync(Path.Combine(directory, "WinFormsSample.slnx"), Path.Combine(directory, "Form1.cs"));
		await WaitForDesignAsync("od.forms-designer.status", RuntimeCell.WinFormsBackendName(RuntimeCell.MicrosoftWinForms), available: OperatingSystem.IsWindows());

		await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(projectPath, openAvalon);
		await WaitForDesignAsync("od.forms-designer.status", RuntimeCell.WinFormsBackendName(RuntimeCell.LibreWinForms), available: true);
		await WaitForLinkedNodeAsync(shown: true);
		await CheckEventAsync(Path.Combine(directory, "Form1.cs"));
		await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(projectPath, microsoft);
		await WaitForDesignAsync("od.forms-designer.status", RuntimeCell.WinFormsBackendName(RuntimeCell.MicrosoftWinForms), available: OperatingSystem.IsWindows());
		await WaitForLinkedNodeAsync(shown: false);

		// The Projects pad follows, too: only one of the two project files has this link.
		async Task WaitForLinkedNodeAsync(bool shown)
		{
			JsonElement node = default;
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				node = await app.InvokeAsync("od.project-browser.node", "LinkedFile", "OnlyOpenAvalon.txt");
				return node.GetProperty("found").GetBoolean() == shown;
			}, TimeSpan.FromSeconds(20)), node.ToString());
		}
	}

	/// <summary>A new event changes the designer file and the code. Both wait for a save, and the code knows the unsaved control.</summary>
	async Task CheckEventAsync(string codePath)
	{
		var designerPath = Path.ChangeExtension(codePath, ".Designer.cs");
		var code = await File.ReadAllTextAsync(codePath);
		var designer = await File.ReadAllTextAsync(designerPath);
		foreach (var edit in new object[][] {
			["od.forms-designer.add-control", "Form1", "System.Windows.Forms.Label", "farLabel", 30, 70],
			["od.forms-designer.set-event", "farLabel", "Click", "farLabel_Click"]
		}) {
			var result = await app.InvokeAsync((string)edit[0], edit[1..]);
			Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
		}
		Assert.Contains("AvalonEdit", (await app.InvokeAsync("od.active-view")).ToString());
		Assert.Equal(designer, await File.ReadAllTextAsync(designerPath));
		Assert.Equal(code, await File.ReadAllTextAsync(codePath));

		const string constructor = "InitializeComponent();";
		await app.InvokeAsync("od.editor.type-text", " farLa", code.IndexOf(constructor, StringComparison.Ordinal) + constructor.Length);
		JsonElement completion = default;
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
			completion = await app.InvokeAsync("od.editor.completion-status");
			return completion.ToString().Contains("farLabel", StringComparison.Ordinal);
		}, TimeSpan.FromSeconds(15)), completion.ToString());
		await app.InvokeAsync("od.editor.type-text", "bel.Show();");

		// The design comes back with what is not saved.
		await app.InvokeAsync("od.forms-designer.activate-design");
		var status = await WaitForDesignAsync("od.forms-designer.status", RuntimeCell.WinFormsBackendName(RuntimeCell.LibreWinForms), available: true);
		Assert.Contains("farLabel", status.GetProperty("controlNames").ToString());
		Assert.Equal(designer, await File.ReadAllTextAsync(designerPath));
		await app.InvokeAsync("od.file.save-all");
		Assert.Contains("farLabel_Click(", await File.ReadAllTextAsync(codePath));
		Assert.Contains("farLabel.Click += farLabel_Click;", await File.ReadAllTextAsync(designerPath));
	}

	/// <summary>Copies the sample to the ignored obj folder of <paramref name="parent"/>: the settings of this repository apply there.</summary>
	string CopySample(string source, string parent)
	{
		var directory = app.RegisterRunArtifactDirectory(
			Directory.CreateDirectory(Path.Combine(parent, "obj", "project-change-" + Guid.NewGuid().ToString("N"))).FullName);
		foreach (var file in Directory.GetFiles(source))
			File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
		return directory;
	}

	async Task OpenAsync(string solution, string document)
	{
		Assert.True((await app.ReopenSolutionAsync(solution)).GetProperty("success").GetBoolean());
		await app.InvokeAsync("od.open-file", document);
	}

	async Task<JsonElement> WaitForDesignAsync(string statusAction, string backend, bool available)
	{
		JsonElement status = default, canvas = default;
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
			status = await app.InvokeAsync(statusAction);
			canvas = await app.InvokeAsync("od.designer-canvas.status");
			return available
				? status.TryGetProperty("designerLoaded", out var loaded) && loaded.GetBoolean() && status.GetProperty("backend").GetString() == backend
				: canvas.GetProperty("unavailable").GetBoolean();
		}, TimeSpan.FromSeconds(120)), $"Not the design of {backend}: {status} {canvas}");
		return status;
	}
}
