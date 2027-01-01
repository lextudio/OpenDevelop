using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// Journeys of user projects that live outside this repository, each in an IDE process of its own: the step the migration
/// guide asks for (changing the project SDK in the editor, then building), and debugging through a symbolic link.
/// </summary>
public sealed class SdkMigrationIntegrationTests
{
    /// <summary>
    /// The errors the editor shows before the change must go away after the build without closing anything (issue 49), and
    /// InitializeComponent, which is declared in a file the build generates, must not be reported either (issue 50).
    /// </summary>
    [Theory]
    [InlineData("wpf")]
    [InlineData("winforms")]
    public async Task ChangingTheSdkAndBuilding_ClearsTheEditorErrors(string kind)
    {
        // On Windows the original project already has its references, so there is no error to clear.
        if (OperatingSystem.IsWindows())
            Assert.Skip("The editor has no errors before the SDK change on Windows.");

        using var work = new WorkFolder();
        string version = OpenAvalonSdkVersion();
        const string sdkName = "OpenAvalon.Sdk";
        WritePackageSources(work.Path, version);
        string project = Path.Combine(work.Path, "App.csproj");
        string framework = kind == "wpf" ? "net10.0-windows" : "net10.0";
        string useProperty = kind == "wpf" ? "UseWPF" : "UseWindowsForms";
        await File.WriteAllTextAsync(project, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>WinExe</OutputType>
                <TargetFramework>{framework}</TargetFramework>
                <{useProperty}>true</{useProperty}>
                <EnableWindowsTargeting>true</EnableWindowsTargeting>
              </PropertyGroup>
            </Project>
            """);
        string code = kind == "wpf" ? await WriteWpfSourcesAsync(work.Path) : await WriteWinFormsSourcesAsync(work.Path);

        using var ide = await IsolatedIde.StartAsync(work.CreateConfigDirectory());
        AssertSuccess(await ide.InvokeAsync("od.open-solution", project));
        await ide.InvokeAsync("od.open-file", code);
        // The restore brings the reference assemblies of WPF, so only the Windows Forms project, which is not for Windows, has errors.
        if (kind == "winforms")
            await WaitForErrorTagsAsync(ide, "CS0246", expected: true);
        else
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => Task.FromResult(File.Exists(Path.Combine(work.Path, "obj", "project.assets.json"))),
                TimeSpan.FromSeconds(90)), "The project was not restored.");

        // The user's way: edit the first line of the project file in the editor and save it.
        await ide.InvokeAsync("od.open-file", project);
        AssertSuccess(await ide.InvokeAsync("od.file.replace-text", project, "Sdk=\"Microsoft.NET.Sdk\"", $"Sdk=\"{sdkName}/{version}\""));
        AssertSuccess(await ide.InvokeAsync("od.file.save", project));

        JsonElement build = await ide.InvokeAsync(TimeSpan.FromMinutes(6), "od.build-solution");
        Assert.True(build.GetProperty("result").GetString() == "Success", build.ToString());

        await ide.InvokeAsync("od.open-file", code);
        await WaitForErrorTagsAsync(ide, "CS0", expected: false);
        if (kind == "wpf")
        {
            // It had no error to clear: a new one must be the only one, so the editor does report them.
            AssertSuccess(await ide.InvokeAsync("od.file.replace-text", code, "\"Changed\"", "MissingName"));
            await WaitForErrorTagsAsync(ide, "MissingName", expected: true);
            await WaitForErrorTagsAsync(ide, "InitializeComponent", expected: false);
            await WaitForErrorTagsAsync(ide, "Greeting", expected: false);
        }
    }

    /// <summary>The debug information has the real path, the IDE the one with the link: the breakpoint must still be hit (issue 48).</summary>
    [Fact]
    public async Task Breakpoint_InAProjectOpenedThroughASymbolicLink_IsHit()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("Creating a symbolic link needs a privilege on Windows.");

        using var work = new WorkFolder();
        string real = Directory.CreateDirectory(Path.Combine(work.Path, "real")).FullName;
        string link = Path.Combine(work.Path, "link");
        Directory.CreateSymbolicLink(link, real);
        await File.WriteAllTextAsync(Path.Combine(real, "App.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(Path.Combine(real, "Program.cs"), """
            int value = 41;
            value++;
            System.Console.WriteLine(value);
            """);

        using var ide = await IsolatedIde.StartAsync(work.CreateConfigDirectory());
        string project = Path.Combine(link, "App.csproj");
        string code = Path.Combine(link, "Program.cs");
        AssertSuccess(await ide.InvokeAsync("od.open-solution", project));
        AssertSuccess(await ide.InvokeAsync("od.debug.set-breakpoint", code, 2));
        JsonElement build = await ide.InvokeAsync(TimeSpan.FromMinutes(4), "od.build-solution");
        Assert.True(build.GetProperty("result").GetString() == "Success", build.ToString());

        JsonElement started = await ide.InvokeAsync("od.debug.start", project, true, 60);
        try
        {
            Assert.True(started.GetProperty("stopped").GetBoolean(), started.ToString());
            Assert.Equal(2, started.GetProperty("currentLine").GetInt32());
            // The document that is already open, not a second one under the real path.
            Assert.Equal(code, started.GetProperty("currentFile").GetString());
        }
        finally
        {
            await ide.InvokeAsync("od.debug.stop");
        }
    }

    /// <summary>Waits until the active editor underlines an error whose text contains the code, or no longer does.</summary>
    static async Task WaitForErrorTagsAsync(IsolatedIde ide, string code, bool expected)
    {
        JsonElement last = default;
        bool reached = await OpenDevelopAppFixture.PollUntilAsync(async () => {
            last = await ide.InvokeAsync("od.editor.error-tags");
            if (!last.TryGetProperty("tags", out JsonElement tags))
                return false;
            bool found = tags.EnumerateArray().Any(tag => (tag.GetProperty("toolTip").GetString() ?? "").Contains(code, StringComparison.Ordinal));
            return found == expected;
        }, TimeSpan.FromSeconds(90));
        Assert.True(reached, $"{code} {(expected ? "did not appear" : "stayed")}: {last}");
    }

    static void AssertSuccess(JsonElement result) => Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());

    static async Task<string> WriteWpfSourcesAsync(string folder)
    {
        const string namespaces = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";
        await File.WriteAllTextAsync(Path.Combine(folder, "App.xaml"), $"<Application x:Class=\"Sample.App\" {namespaces} StartupUri=\"MainWindow.xaml\" />");
        await File.WriteAllTextAsync(Path.Combine(folder, "App.xaml.cs"), "namespace Sample;\npublic partial class App : System.Windows.Application { }\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "MainWindow.xaml"), $"<Window x:Class=\"Sample.MainWindow\" {namespaces}><TextBlock x:Name=\"Greeting\" Text=\"Hello\" /></Window>");
        string code = Path.Combine(folder, "MainWindow.xaml.cs");
        await File.WriteAllTextAsync(code, """
            using System.Windows;

            namespace Sample;

            public partial class MainWindow : Window
            {
                public MainWindow()
                {
                    InitializeComponent();
                    Greeting.Text = "Changed";
                }
            }
            """);
        return code;
    }

    static async Task<string> WriteWinFormsSourcesAsync(string folder)
    {
        await File.WriteAllTextAsync(Path.Combine(folder, "Program.cs"), """
            using System;
            using System.Windows.Forms;

            static class Program
            {
                [STAThread]
                static void Main() => Application.Run(new MainForm());
            }
            """);
        string code = Path.Combine(folder, "MainForm.cs");
        await File.WriteAllTextAsync(code, """
            using System.Windows.Forms;

            public class MainForm : Form
            {
                readonly Button button = new Button();

                public MainForm() => Controls.Add(button);
            }
            """);
        return code;
    }

    static string RepositoryRoot() => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(OpenDevelopAppFixture.LocateOpenDevelopProject())!, "..", "..", ".."));

    static string OpenAvalonSdkVersion()
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "global.json")));
        return json.RootElement.GetProperty("msbuild-sdks").GetProperty("OpenAvalon.Sdk").GetString()!;
    }

    /// <summary>The synchronized local feed, or on CI (which has no such folder) GitHub Packages with the workflow's token.</summary>
    static void WritePackageSources(string folder, string version)
    {
        string feed = Path.Combine(RepositoryRoot(), "artifacts", "openavalon-feed");
        bool local = File.Exists(Path.Combine(feed, $"OpenAvalon.Sdk.{version}.nupkg"));
        if (!local && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NuGetPackageSourceCredentials_lextudio_github")))
        {
            const string reason = "The OpenAvalon packages are neither in artifacts/openavalon-feed (pwsh ./sync-openavalon-feed.ps1) nor reachable with a GitHub Packages token.";
            Assert.False(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", reason);
            Assert.Skip(reason);
        }
        static XElement Source(string key, string value) => new("add", new XAttribute("key", key), new XAttribute("value", value));
        new XDocument(new XElement("configuration", new XElement("packageSources",
            new XElement("clear"),
            local ? Source("openavalon", feed) : Source("lextudio_github", "https://nuget.pkg.github.com/lextudio/index.json"),
            Source("nuget.org", "https://api.nuget.org/v3/index.json")))).Save(Path.Combine(folder, "NuGet.config"));
    }

    sealed class WorkFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "opendevelop-migration-" + Guid.NewGuid().ToString("N"));

        public WorkFolder() => Directory.CreateDirectory(Path);

        public string CreateConfigDirectory() => Directory.CreateDirectory(System.IO.Path.Combine(Path, "config")).FullName;

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (IOException) { /* a lingering handle; the temp folder is swept eventually */ }
            catch (UnauthorizedAccessException) { }
        }
    }
}
