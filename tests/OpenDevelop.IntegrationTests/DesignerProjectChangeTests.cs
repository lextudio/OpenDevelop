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
			.Replace("<UseMicrosoftDesktopRuntime>true</UseMicrosoftDesktopRuntime>", "");
		await OpenAsync(Path.Combine(directory, "WinFormsSample.slnx"), Path.Combine(directory, "Form1.cs"));
		await WaitForDesignAsync("od.forms-designer.status", RuntimeCell.WinFormsBackendName(RuntimeCell.MicrosoftWinForms), available: OperatingSystem.IsWindows());

		await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(projectPath, openAvalon);
		await WaitForDesignAsync("od.forms-designer.status", RuntimeCell.WinFormsBackendName(RuntimeCell.LibreWinForms), available: true);
		await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(projectPath, microsoft);
		await WaitForDesignAsync("od.forms-designer.status", RuntimeCell.WinFormsBackendName(RuntimeCell.MicrosoftWinForms), available: OperatingSystem.IsWindows());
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
