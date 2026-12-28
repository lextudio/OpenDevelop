using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using RoslynProjectId = Microsoft.CodeAnalysis.ProjectId;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
	/// <summary>
	/// The names in a WPF XAML file are fields of its class, which only a build writes. A control named, renamed or removed
	/// since is taken from the XAML itself, so its code shows no error that the next build would not have.
	/// </summary>
	public sealed partial class CSharpVBLanguageService
	{
		// The text of the XAML files that are open with other names than on disk, by path. Guarded by _documentLock.
		readonly Dictionary<string, string> _openXaml = new(StringComparer.OrdinalIgnoreCase);

		static bool IsXaml(string fileName) => fileName.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);

		/// <summary>Takes the text of an open XAML file; an empty one when it is closed.</summary>
		void UpsertXaml(string fileName, string text)
		{
			lock (_documentLock) {
				if (text.Length == 0)
					_openXaml.Remove(fileName);
				else
					_openXaml[fileName] = text;
				foreach (var (key, snapshot) in _projectSnapshots.ToArray())
					if (_projectsByKey.TryGetValue(key, out var projectId) && snapshot.GeneratedFileNames.Any(generated => string.Equals(XamlOf(generated, snapshot), fileName, StringComparison.OrdinalIgnoreCase)))
						SyncBuildGeneratedDocuments(projectId, snapshot);
				AdvanceWorkspaceRevision();
			}
		}

		/// <summary>The XAML file that <paramref name="generated"/> (obj/Debug/net11.0-windows/Pages/Home.g.cs) comes from: Pages/Home.xaml below the project's folder.</summary>
		static string? XamlOf(string generated, LanguageServiceProjectSnapshot snapshot)
		{
			var name = Path.ChangeExtension(generated, null);
			// WinUI's compiler (.g.i.cs beside .g.cs) is another one.
			if (!name.EndsWith(".g", StringComparison.OrdinalIgnoreCase) || snapshot.GeneratedFileNames.Contains(name + ".i" + Path.GetExtension(generated), StringComparer.OrdinalIgnoreCase))
				return null;
			name = Path.ChangeExtension(name, null);
			var project = Path.GetDirectoryName(snapshot.ProjectFileName) ?? "";
			var parts = Path.GetRelativePath(project, name).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
			for (int i = 0; i < parts.Length; i++) {
				var xaml = Path.Combine(project, Path.Combine(parts[i..])) + ".xaml";
				if (File.Exists(xaml))
					return xaml;
			}
			return null;
		}

		/// <summary>The code of the last build, brought up to the XAML when that is newer; null without either. Callers hold _documentLock.</summary>
		string? ReadGeneratedCode(string path, LanguageServiceProjectSnapshot snapshot)
		{
			var built = File.Exists(path) ? File.ReadAllText(path) : null;
			try {
				var xaml = XamlOf(path, snapshot);
				if (xaml == null)
					return built;
				if (!_openXaml.TryGetValue(xaml, out var text)) {
					if (built != null && File.GetLastWriteTimeUtc(xaml) <= File.GetLastWriteTimeUtc(path))
						return built;
					text = File.ReadAllText(xaml);
				}
				return XamlCodeNames.Parse(text) is { } names
					? XamlGeneratedCode.Update(built, names, path.EndsWith(".vb", StringComparison.OrdinalIgnoreCase), new XamlElementTypes(snapshot.MetadataReferenceFileNames).TypeOf)
					: built;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				return built;
			}
		}

		/// <summary>The project as the running program has it: hot reload compares with what the build wrote, not with the XAML of now.</summary>
		Project WithBuiltXaml(Project project)
		{
			KeyValuePair<string, Microsoft.CodeAnalysis.DocumentId>[] generated;
			lock (_documentLock)
				generated = _buildGeneratedDocuments.TryGetValue(project.Id, out var documents) ? documents.ToArray() : [];
			var solution = project.Solution;
			foreach (var (path, id) in generated) {
				try {
					var document = solution.GetDocument(id);
					if (document == null)
						continue;
					if (!File.Exists(path)) {
						solution = solution.RemoveDocument(id);
						continue;
					}
					var text = SourceText.From(File.ReadAllText(path), Encoding.UTF8);
					if (!document.TryGetText(out var known) || !known.ContentEquals(text))
						solution = solution.WithDocumentText(id, text);
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				}
			}
			return solution.GetProject(project.Id)!;
		}
	}
}
