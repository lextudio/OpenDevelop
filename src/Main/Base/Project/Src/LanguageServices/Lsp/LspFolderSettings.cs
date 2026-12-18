// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ICSharpCode.SharpDevelop.LanguageServices.Lsp
{
	/// <summary>
	/// Settings for parts of a workspace: the <c>$folders</c> member of a server's settings maps a folder's full path to the
	/// settings files in that folder get. Each such folder is a workspace folder of the server, and the server's
	/// <c>workspace/configuration</c> requests for a scope inside one are answered from its settings.
	/// </summary>
	static class LspFolderSettings
	{
		public const string Key = "$folders";

		/// <summary>The settings without <see cref="Key"/>: what a server gets for no folder of its own.</summary>
		public static JsonElement? Global(JsonElement? settings)
		{
			if (settings is not { ValueKind: JsonValueKind.Object } value || !value.TryGetProperty(Key, out _))
				return settings;
			var copy = JsonNode.Parse(value.GetRawText())!.AsObject();
			copy.Remove(Key);
			return JsonSerializer.SerializeToElement(copy);
		}

		/// <summary>The folders with settings of their own, as full paths.</summary>
		public static IReadOnlyList<string> Folders(JsonElement? settings)
			=> Entries(settings).Select(entry => entry.Folder).ToArray();

		/// <summary>The settings for <paramref name="scopeUri"/>: those of the innermost folder that holds it, else <see cref="Global"/>.</summary>
		public static JsonElement? ForScope(JsonElement? settings, string? scopeUri)
		{
			if (scopeUri != null && Uri.TryCreate(scopeUri, UriKind.Absolute, out var scope) && scope.IsFile) {
				string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(scope.LocalPath));
				var match = Entries(settings)
					.Where(entry => Contains(entry.Folder, path))
					.OrderByDescending(entry => entry.Folder.Length)
					.FirstOrDefault();
				if (match.Folder != null)
					return match.Settings;
			}
			return Global(settings);
		}

		static bool Contains(string folder, string path)
		{
			var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
			return path.Equals(folder, comparison)
				|| path.StartsWith(folder + Path.DirectorySeparatorChar, comparison)
				|| path.StartsWith(folder + Path.AltDirectorySeparatorChar, comparison);
		}

		static IEnumerable<(string Folder, JsonElement Settings)> Entries(JsonElement? settings)
		{
			if (settings is not { ValueKind: JsonValueKind.Object } value
				|| !value.TryGetProperty(Key, out var folders) || folders.ValueKind != JsonValueKind.Object)
				yield break;
			foreach (var folder in folders.EnumerateObject()) {
				if (folder.Value.ValueKind == JsonValueKind.Object && Path.IsPathFullyQualified(folder.Name))
					yield return (Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Name)), folder.Value);
			}
		}
	}
}
