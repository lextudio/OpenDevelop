using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ICSharpCode.AspNetCore
{
	/// <summary>
	/// Resolves the standalone Blazor WebAssembly development server from NuGet's assets file.
	/// Restore and build are intentionally left to the IDE's normal build-before-run pipeline.
	/// </summary>
	public static class BlazorWebAssemblyDevServer
	{
		const string PackageId = "microsoft.aspnetcore.components.webassembly.devserver";

		public static bool TryCreate(string projectFileName, string applicationPath, AspNetCoreLaunchProfile profile, out ProcessStartInfo startInfo)
		{
			startInfo = null;
			if (string.IsNullOrWhiteSpace(projectFileName) || string.IsNullOrWhiteSpace(applicationPath))
				return false;

			var projectDirectory = Path.GetDirectoryName(Path.GetFullPath(projectFileName))!;
			var assetsFile = Path.Combine(projectDirectory, "obj", "project.assets.json");
			if (!File.Exists(assetsFile))
				return false;

			var server = ResolveServer(assetsFile);
			if (server == null) {
				// SDK 10 and later: a standalone WebAssembly project has no DevServer package; `dotnet run` itself serves the built app.
				if (!IsStandaloneWebAssemblyProject(projectFileName))
					return false;
				var runInfo = new ProcessStartInfo {
					FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } runHost ? runHost : "dotnet",
					WorkingDirectory = projectDirectory,
					UseShellExecute = false
				};
				runInfo.ArgumentList.Add("run");
				runInfo.ArgumentList.Add("--no-build");
				runInfo.ArgumentList.Add("--project");
				runInfo.ArgumentList.Add(Path.GetFullPath(projectFileName));
				foreach (var variable in profile.EnvironmentVariables)
					runInfo.Environment[variable.Key] = variable.Value;
				if (!runInfo.Environment.ContainsKey("ASPNETCORE_URLS") && !string.IsNullOrWhiteSpace(profile.ApplicationUrl))
					runInfo.Environment["ASPNETCORE_URLS"] = profile.ApplicationUrl;
				startInfo = runInfo;
				return true;
			}

			var applicationAssembly = ResolveApplicationAssembly(applicationPath)
				?? throw new InvalidOperationException($"The Blazor WebAssembly application has not been built: '{applicationPath}'.");

			var info = new ProcessStartInfo {
				FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet",
				WorkingDirectory = projectDirectory,
				UseShellExecute = false
			};
			info.ArgumentList.Add(server);
			info.ArgumentList.Add("--applicationpath");
			info.ArgumentList.Add(Path.GetFullPath(applicationAssembly));
			foreach (var variable in profile.EnvironmentVariables)
				info.Environment[variable.Key] = variable.Value;
			if (!info.Environment.ContainsKey("ASPNETCORE_URLS") && !string.IsNullOrWhiteSpace(profile.ApplicationUrl))
				info.Environment["ASPNETCORE_URLS"] = profile.ApplicationUrl;
			startInfo = info;
			return true;
		}

		/// <summary>
		/// A Blazor WebAssembly project produces only a managed <c>.dll</c>, but the project system reports its output with the
		/// platform's executable name (no extension on macOS and Linux, <c>.exe</c> on Windows). Returns the existing assembly or null.
		/// </summary>
		static string ResolveApplicationAssembly(string applicationPath)
		{
			var extension = Path.GetExtension(applicationPath);
			var assembly = string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase) ? applicationPath
				: string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) ? Path.ChangeExtension(applicationPath, ".dll")
				: applicationPath + ".dll";
			return File.Exists(assembly) ? assembly : null;
		}

		/// <summary>True when the project file's SDK is <c>Microsoft.NET.Sdk.BlazorWebAssembly</c> (a standalone app, not a hosted client).</summary>
		public static bool IsStandaloneWebAssemblyProject(string projectFileName)
		{
			try {
				var text = File.ReadAllText(projectFileName);
				return text.Contains("Microsoft.NET.Sdk.BlazorWebAssembly", StringComparison.OrdinalIgnoreCase);
			} catch (IOException) {
				return false;
			}
		}

		public static string ResolveServer(string assetsFile)
		{
			using var document = JsonDocument.Parse(File.ReadAllText(assetsFile));
			var root = document.RootElement;
			if (!root.TryGetProperty("libraries", out var libraries) || !root.TryGetProperty("packageFolders", out var packageFolders))
				return null;

			var library = libraries.EnumerateObject().FirstOrDefault(p =>
				p.Name.StartsWith(PackageId + "/", StringComparison.OrdinalIgnoreCase));
			if (library.Equals(default(JsonProperty)) || !library.Value.TryGetProperty("path", out var pathValue))
				return null;

			var relativePackagePath = pathValue.GetString();
			if (string.IsNullOrWhiteSpace(relativePackagePath))
				return null;
			foreach (var folder in packageFolders.EnumerateObject()) {
				var candidate = Path.Combine(folder.Name, relativePackagePath.Replace('/', Path.DirectorySeparatorChar), "tools", "blazor-devserver.dll");
				if (File.Exists(candidate))
					return Path.GetFullPath(candidate);
			}
			return null;
		}
	}
}
