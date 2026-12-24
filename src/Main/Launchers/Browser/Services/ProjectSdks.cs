using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenDevelop.Launchers.Browser;

/// <summary>MSBuild downloads a project's SDK, such as OpenAvalon.Sdk/1.0, while it reads the project, and waits for it. The page's thread cannot
/// wait for the network, so a build worker reads such a project first and leaves the package among the user's files.</summary>
static partial class ProjectSdks
{
	static readonly string packages = Path.Combine(Environment.GetEnvironmentVariable("HOME")!, ".nuget/packages");

	/// <summary>For a solution or a project that is about to open. When a download fails, MSBuild says so when it opens.</summary>
	public static async Task Download(string file)
	{
		foreach (string project in ProjectsOf(file)) {
			if (!NeedsPackage(project))
				continue;
			var run = new DotnetRun {
				Arguments = ["msbuild", project, "-getProperty:MSBuildProjectName"],
				Folder = Path.GetDirectoryName(project)!,
				RedirectsOutput = true,
				CombinesErrors = true,
			};
			Dotnet.Start(run);
			if (await run.Exit != 0)
				Console.WriteLine($"[dotnet] {run.Id} {await new StreamReader(run.Output).ReadToEndAsync()}");
		}
	}

	static IEnumerable<string> ProjectsOf(string file)
	{
		if (!File.Exists(file))
			return [];
		if (Path.GetExtension(file).EndsWith("proj", StringComparison.OrdinalIgnoreCase))
			return [file];
		string folder = Path.GetDirectoryName(file)!;
		return ProjectPath().Matches(File.ReadAllText(file))
			.Select(match => Path.GetFullPath(Path.Combine(folder, match.Groups[1].Value.Replace(@"\\", "/").Replace('\\', '/'))))
			.Distinct().Where(File.Exists);
	}

	static bool NeedsPackage(string project)
	{
		string text = File.ReadAllText(project);
		var sdks = SdkAttribute().Matches(text).SelectMany(match => match.Groups[1].Value.Split(';')).Select(sdk => sdk.Trim().Split('/'))
			.Concat(SdkElement().Matches(text).Select(match => new[] { match.Groups[1].Value, match.Groups[2].Value }));
		Dictionary<string, string> pins = PinsFor(project);
		return sdks.Any(sdk => (sdk.Length > 1 ? sdk[1] : pins.GetValueOrDefault(sdk[0])) is { Length: > 0 } version
			&& !Directory.Exists(Path.Combine(packages, sdk[0].ToLowerInvariant(), version.ToLowerInvariant())));
	}

	/// <summary>The versions in the nearest global.json.</summary>
	static Dictionary<string, string> PinsFor(string project)
	{
		for (string? folder = Path.GetDirectoryName(project); folder != null; folder = Path.GetDirectoryName(folder)) {
			string file = Path.Combine(folder, "global.json");
			if (!File.Exists(file))
				continue;
			try {
				using var json = JsonDocument.Parse(File.ReadAllText(file), new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
				if (json.RootElement.TryGetProperty("msbuild-sdks", out JsonElement sdks))
					return sdks.EnumerateObject().ToDictionary(sdk => sdk.Name, sdk => sdk.Value.GetString() ?? "", StringComparer.OrdinalIgnoreCase);
			} catch (Exception e) when (e is JsonException or InvalidOperationException) {
				Console.WriteLine($"[dotnet] {file}: {e.Message}"); // MSBuild reports it.
			}
			break;
		}
		return [];
	}

	[GeneratedRegex("""["']([^"'<>|]+\.(?:cs|vb|fs)proj)["']""", RegexOptions.IgnoreCase)]
	private static partial Regex ProjectPath();

	[GeneratedRegex("""<(?:Project|Import)\b[^>]*\bSdk\s*=\s*["']([^"']+)["']""")]
	private static partial Regex SdkAttribute();

	[GeneratedRegex("""<Sdk\b[^>]*\bName\s*=\s*["']([^"']+)["'][^>]*\bVersion\s*=\s*["']([^"']+)["']""")]
	private static partial Regex SdkElement();
}
