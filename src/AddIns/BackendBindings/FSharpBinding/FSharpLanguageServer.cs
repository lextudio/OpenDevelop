// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Languages;
using OpenDevelop.Extensibility.Workspaces;

namespace FSharpBinding
{
	/// <summary>
	/// Serves .fs and .fsi from fsautocomplete through the new API's language servers: the IDE starts
	/// <c>dotnet tool run fsautocomplete</c> with the .NET SDK chosen in Options, in the folder whose tool manifest
	/// (<c>.config/dotnet-tools.json</c>) pins it.
	/// </summary>
	static class FSharpLanguageServer
	{
		public static async Task RegisterAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
		{
			DotNetSdkSnapshot sdk = await extensibility.Workspaces().GetDotNetSdkAsync(cancellationToken);
			if (sdk == null) {
				ExtensionLog.For(typeof(FSharpLanguageServer).Assembly).Warn("No .NET SDK: the F# language server is not started.");
				return;
			}
			await extensibility.Languages().RegisterLanguageServerAsync(
				new LanguageServerRegistration("fsharp", new[] { ".fs", ".fsi" }, sdk.DotNetPath, new[] { "tool", "run", "fsautocomplete", "--" }) {
					WorkingDirectory = FindToolManifestDirectory(),
					// fsautocomplete loads no project unless told to (documentSymbol etc. then fail with "Couldn't find <file>
					// in LoadedProjects"); AutomaticWorkspaceInit makes it discover the workspace itself, the documented
					// option for clients without a workspace-selection UI.
					InitializationOptions = "{\"AutomaticWorkspaceInit\":true}",
				}, cancellationToken);
		}

		/// <summary>The nearest folder above this add-in (else the current folder) with a tool manifest that lists fsautocomplete.</summary>
		static string FindToolManifestDirectory()
		{
			foreach (string start in new[] { Path.GetDirectoryName(typeof(FSharpLanguageServer).Assembly.Location), AppContext.BaseDirectory, Environment.CurrentDirectory }) {
				for (var directory = string.IsNullOrEmpty(start) ? null : new DirectoryInfo(start); directory != null; directory = directory.Parent) {
					string manifest = Path.Combine(directory.FullName, ".config", "dotnet-tools.json");
					try {
						if (File.Exists(manifest) && File.ReadAllText(manifest).Contains("\"fsautocomplete\"", StringComparison.Ordinal))
							return directory.FullName;
					} catch (IOException) {
					}
				}
			}
			return null;
		}
	}
}
