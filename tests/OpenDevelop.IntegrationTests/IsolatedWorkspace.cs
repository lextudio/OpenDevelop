using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>A throwaway folder for one isolated-IDE fact: its projects, its configuration directory, and the waits on both.</summary>
internal sealed class IsolatedWorkspace : IDisposable
{
    public IsolatedWorkspace(string prefix)
    {
        Root = RealPath(Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"))).FullName);
        Config = Directory.CreateDirectory(Path.Combine(Root, "config")).FullName;
    }

    public string Root { get; }

    /// <summary>The IDE's <c>-configdir</c>: empty, so the IDE starts as a fresh installation does.</summary>
    public string Config { get; }

    /// <summary>Writes a file under <see cref="Root"/>, creating its folders, and returns its full path.</summary>
    public string Write(string relativePath, string text)
    {
        string path = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Trusts <paramref name="folders"/> in the configuration's trust store, as a user who answered the prompt.</summary>
    public void Trust(params string[] folders)
        => File.WriteAllText(Path.Combine(Config, "workspace-trust.json"), JsonSerializer.Serialize(new {
            version = 1,
            trusted = folders.Select(path => new { path, trustedAt = DateTime.UtcNow, source = "integration test" }).ToArray(),
        }));

    /// <summary>Starts an IDE on this configuration with workspace trust on, as outside test mode.</summary>
    public Task<IsolatedIde> StartIdeAsync()
        => IsolatedIde.StartAsync(Config, new Dictionary<string, string?> { ["OD_WORKSPACE_TRUST"] = "1" });

    /// <summary>Asks <paramref name="probe"/> until <paramref name="done"/> holds or the time is up; returns the last answer.</summary>
    public static async Task<JsonElement> WaitAsync(Func<Task<JsonElement>> probe, Func<JsonElement, bool> done, int seconds = 60)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        JsonElement answer;
        while (true)
        {
            answer = await probe();
            if (done(answer) || DateTime.UtcNow > deadline)
                return answer;
            await Task.Delay(500, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// The temporary folder without the macOS /var -> /private/var link: the build reports a file by its real path, and the
    /// IDE does not match that to a document opened through the link.
    /// </summary>
    static string RealPath(string path)
    {
        const string link = "/var/";
        return OperatingSystem.IsMacOS() && path.StartsWith(link, StringComparison.Ordinal) && Directory.Exists("/private" + path)
            ? "/private" + path : path;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
