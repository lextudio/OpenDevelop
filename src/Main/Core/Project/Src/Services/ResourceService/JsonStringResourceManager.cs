using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Text.Json;

namespace ICSharpCode.Core
{
	/// <summary>
	/// String resources in VisualStudio.Extensibility's layout: a neutral <c>string-resources.json</c> (an object of
	/// key/string pairs) and translations in culture folders beside it (<c>zh-Hans/string-resources.json</c>). A lookup
	/// follows the IDE's current language (<see cref="IResourceService.Language"/>), falling back through its parent
	/// cultures to the neutral file.
	/// </summary>
	public sealed class JsonStringResourceManager : ResourceManager
	{
		readonly string neutralFile;
		readonly Func<string> language;
		readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> files = new ConcurrentDictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

		public JsonStringResourceManager(string neutralFile)
			: this(neutralFile, () => (ServiceSingleton.ServiceProvider.GetService(typeof(IResourceService)) as IResourceService)?.Language)
		{
		}

		public JsonStringResourceManager(string neutralFile, Func<string> language)
		{
			this.neutralFile = neutralFile ?? throw new ArgumentNullException(nameof(neutralFile));
			this.language = language ?? throw new ArgumentNullException(nameof(language));
		}

		public override string GetString(string name) => GetString(name, null);

		public override string GetString(string name, CultureInfo culture)
		{
			if (name == null)
				return null;
			string current = culture != null && !culture.Equals(CultureInfo.InvariantCulture) ? culture.Name : language();
			string directory = Path.GetDirectoryName(neutralFile), fileName = Path.GetFileName(neutralFile);
			if (!string.IsNullOrEmpty(current)) {
				foreach (string candidate in ResourceServiceImpl.GetLanguageFallbacks(current)) {
					if (Read(Path.Combine(directory, candidate, fileName)).TryGetValue(name, out string localized))
						return localized;
				}
			}
			return Read(neutralFile).TryGetValue(name, out string neutral) ? neutral : null;
		}

		IReadOnlyDictionary<string, string> Read(string path) => files.GetOrAdd(path, Load);

		/// <summary>The file's strings; none when it is missing or cannot be read (non-string values are skipped).</summary>
		static IReadOnlyDictionary<string, string> Load(string path)
		{
			var strings = new Dictionary<string, string>(StringComparer.Ordinal);
			if (!File.Exists(path))
				return strings;
			try {
				using (JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })) {
					if (document.RootElement.ValueKind == JsonValueKind.Object) {
						foreach (JsonProperty property in document.RootElement.EnumerateObject()) {
							if (property.Value.ValueKind == JsonValueKind.String)
								strings[property.Name] = property.Value.GetString();
						}
					}
				}
			} catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException) {
				LoggingService.Warn("Cannot read string resources " + path + ": " + ex.Message);
			}
			return strings;
		}
	}
}
