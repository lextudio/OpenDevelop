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
	/// Serves .fs, .fsi and .fsx from fsautocomplete through the new API's language servers, run by the .NET SDK chosen in
	/// Options. The add-in ships lextudio's build of the server in its <c>fsautocomplete</c> folder (the
	/// <c>LeXtudio.FsAutoComplete</c> package), which adds what upstream lacks, such as reporting the code that
	/// <c>#if</c> switches off. A build without that package falls back to <c>dotnet tool run fsautocomplete</c> in
	/// the folder whose tool manifest (<c>.config/dotnet-tools.json</c>) pins it.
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
			string bundled = BundledServerPath();
			string[] arguments = bundled != null ? new[] { bundled } : new[] { "tool", "run", "fsautocomplete", "--" };
			await extensibility.Languages().RegisterLanguageServerAsync(
				new LanguageServerRegistration("fsharp", new[] { ".fs", ".fsi", ".fsx" }, sdk.DotNetPath, arguments) {
					WorkingDirectory = bundled != null ? Path.GetDirectoryName(bundled) : FindToolManifestDirectory(),
					// fsautocomplete loads no project unless told to (documentSymbol etc. then fail with "Couldn't find <file>
					// in LoadedProjects"); AutomaticWorkspaceInit makes it discover the workspace itself, the documented
					// option for clients without a workspace-selection UI.
					// Without the keywords in the list, Enter behind "with" would take the nearest name, withNull.
					// The server's light bulb entries for unknown names, missing cases and members, and its grey for what is not
					// used, are off unless asked for. They come after the errors and do not delay them.
					InitializationOptions = "{\"AutomaticWorkspaceInit\":true,\"KeywordsAutocomplete\":true,\"ResolveNamespaces\":true,\"UnionCaseStubGeneration\":true,\"RecordStubGeneration\":true,\"InterfaceStubGeneration\":true,\"AbstractClassStubGeneration\":true,\"UnusedOpensAnalyzer\":true,\"UnusedDeclarationsAnalyzer\":true}",
				}, cancellationToken);
		}

		/// <summary>The fsautocomplete.dll shipped beside this add-in, or null when this build has none.</summary>
		static string BundledServerPath()
		{
			string addInDirectory = Path.GetDirectoryName(typeof(FSharpLanguageServer).Assembly.Location);
			if (string.IsNullOrEmpty(addInDirectory))
				return null;
			string server = Path.Combine(addInDirectory, "fsautocomplete", "fsautocomplete.dll");
			return File.Exists(server) ? server : null;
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
