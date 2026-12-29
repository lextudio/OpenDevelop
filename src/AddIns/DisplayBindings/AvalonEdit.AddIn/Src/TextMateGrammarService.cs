// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.TextMate;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Workbench;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;
using OpenDevelop.Extensibility;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Creates TextMate registries from built-in grammars plus explicitly declared AddIn packages.
	/// AddIn registrations win for their declared extensions; this makes an override intentional
	/// and prevents a grammar package from unexpectedly claiming every extension in the editor.
	/// </summary>
	static class TextMateGrammarService
	{
		static readonly Dictionary<CacheKey, Cache> caches = new Dictionary<CacheKey, Cache>();
		static IReadOnlyList<TextMateGrammarRegistration> registrations;

		static IReadOnlyList<TextMateGrammarRegistration> LoadRegistrations()
		{
			var all = TextMateGrammarRegistrations.Create();
			// The first registration in list order wins an extension; make shadowing visible.
			var claimed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var registration in all) {
				foreach (var extension in registration.Extensions) {
					if (claimed.TryGetValue(extension, out var winner))
						AddInLog.Log.Warn($"TextMate grammar '{registration.Id}' also claims '{extension}', which '{winner}' already handles; '{winner}' is used.");
					else
						claimed[extension] = registration.Id;
				}
			}
			return all;
		}

		/// <summary>
		/// The TextMate language id registered for a file name or extension (for example "csharp" for ".cs"), or null when
		/// no grammar claims it. This is the editor's language identity: it does not depend on any XSHD definition.
		/// </summary>
		public static string GetLanguageId(string fileNameOrExtension)
		{
			if (string.IsNullOrEmpty(fileNameOrExtension))
				return null;
			try {
				return FindRegistration(fileNameOrExtension)?.LanguageId;
			} catch (Exception ex) {
				AddInLog.Log.Warn($"Failed to resolve the language of '{fileNameOrExtension}': {ex}");
				return null;
			}
		}

		internal static TextMateGrammarRegistration FindRegistration(string fileNameOrExtension)
		{
			registrations ??= LoadRegistrations();
			// Test-only fixtures (id ending ".IntegrationFixture...") are honoured only under OD_TEST_MODE.
			bool testMode = Environment.GetEnvironmentVariable("OD_TEST_MODE") == "1";
			return Select(registrations.Where(registration => testMode || !registration.Id.Contains(".IntegrationFixture")), fileNameOrExtension);
		}

		/// <summary>The registration that claims the file's extension, else the first whose file name pattern matches it.</summary>
		internal static TextMateGrammarRegistration Select(IEnumerable<TextMateGrammarRegistration> registrations, string fileNameOrExtension)
		{
			string extension = Path.GetExtension(fileNameOrExtension);
			return registrations.FirstOrDefault(registration => registration.HandlesExtension(extension))
				?? registrations.FirstOrDefault(registration => registration.FileNamePattern != null
					&& ICSharpCode.SharpDevelop.Editor.TextEditorExtensionDoozer.CanAttach(Array.Empty<string>(), registration.FileNamePattern, fileNameOrExtension));
		}

		public static TextMateHighlightingColorizer TryCreate(IDocument document, TextView textView)
		{
			if (!(document is TextDocument textDocument) || string.IsNullOrEmpty(document.FileName))
				return null;

			var colorizer = TryCreate(textDocument, textView, document.FileName);
			if (colorizer != null)
				colorizer.Failed += (sender, e) => AddInLog.Log.Warn($"TextMate tokenization failed for '{document.FileName}': {e.Exception}");
			return colorizer;
		}

		public static TextMateHighlightingColorizer TryCreate(TextDocument document, TextView textView, string fileNameOrExtension)
		{
			try {
				var matched = FindRegistration(fileNameOrExtension);
				if (matched == null)
					return null;

				SyntaxThemeSelection theme = TextMateThemes.Current;
				var key = new CacheKey(theme.Key, matched.Id);
				if (!caches.TryGetValue(key, out var cache)) {
					var options = new RegistryOptions(theme.BaseTheme);
					// No package directory: the grammar is one of TextMateSharp's built-in languages.
					if (matched.PackageDirectory != null) {
						try {
							string packageJson = Path.Combine(matched.PackageDirectory, "package.json");
							if (!File.Exists(packageJson)) {
								AddInLog.Log.Warn($"TextMate grammar '{matched.Id}' was ignored because '{packageJson}' does not exist.");
								return null;
							}
							options.LoadFromLocalFile(matched.Id, packageJson);
						} catch (Exception ex) {
							AddInLog.Log.Warn($"Failed to load TextMate grammar package '{matched.Id}': {ex}");
							return null;
						}
					}
					var registry = new Registry(options);
					// A custom theme is its base theme flattened with the user's rules (CustomSyntaxThemes.Flatten).
					if (theme.CustomTheme != null)
						registry.SetTheme(theme.CustomTheme);
					cache = new Cache(options, matched, registry);
					// An edited custom theme gets a new key (it carries the file time): drop the registries of its older versions.
					foreach (var stale in caches.Keys.Where(k => k.IsOlderVersionOf(key)).ToList())
						caches.Remove(stale);
					caches.Add(key, cache);
				}

				// Packages bundled by TextMateSharp are dependencies for registered packages;
				// they do not opt the whole editor into TextMate. Only an AddIn declaration
				// may claim an extension, leaving existing AvalonEdit definitions authoritative.
				// A package's own grammar comes before a bundled one for the same language: TextMateSharp has a VBScript/ASP
				// grammar for "vb".
				string scope = GetPackageScope(cache.Registration) ?? cache.Options.GetScopeByLanguageId(cache.Registration.LanguageId);
				if (string.IsNullOrEmpty(scope))
					return null;

				var grammar = cache.Registry.LoadGrammar(scope);
				return grammar == null ? null : new TextMateHighlightingColorizer(document, textView, grammar, cache.Registry.GetTheme());
			} catch (Exception ex) {
				AddInLog.Log.Warn($"Failed to create TextMate highlighting for '{fileNameOrExtension}': {ex}");
				return null;
			}
		}

		static string GetPackageScope(TextMateGrammarRegistration registration)
		{
			if (registration.PackageDirectory == null)
				return null;
			using var package = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(registration.PackageDirectory, "package.json")));
			if (!package.RootElement.TryGetProperty("contributes", out var contributes) || !contributes.TryGetProperty("grammars", out var grammars))
				return null;
			foreach (var grammar in grammars.EnumerateArray()) {
				if (grammar.TryGetProperty("language", out var language) && language.GetString() == registration.LanguageId
					&& grammar.TryGetProperty("scopeName", out var scope))
					return scope.GetString();
			}
			return null;
		}

		/// <summary>The TextMate theme of <paramref name="selection"/>, for colours outside the grammar (semantic tokens).</summary>
		internal static TextMateSharp.Themes.Theme GetTheme(SyntaxThemeSelection selection)
		{
			var registry = new Registry(new RegistryOptions(selection.BaseTheme));
			if (selection.CustomTheme != null)
				registry.SetTheme(selection.CustomTheme);
			return registry.GetTheme();
		}

		sealed class Cache {
			public Cache(RegistryOptions options, TextMateGrammarRegistration registration, Registry registry) { Options = options; Registration = registration; Registry = registry; }
			public RegistryOptions Options { get; }
			public TextMateGrammarRegistration Registration { get; }
			public Registry Registry { get; }
		}

		readonly struct CacheKey : IEquatable<CacheKey>
		{
			public CacheKey(string theme, string registrationId) { Theme = theme; RegistrationId = registrationId; }
			readonly string Theme;
			readonly string RegistrationId;
			public bool Equals(CacheKey other) => Theme == other.Theme && RegistrationId == other.RegistrationId;
			// Same registration and the same custom theme ("custom:<id>@<ticks>"), another file time.
			public bool IsOlderVersionOf(CacheKey other)
			{
				int at = Theme.IndexOf('@'), otherAt = other.Theme.IndexOf('@');
				return at > 0 && at == otherAt && RegistrationId == other.RegistrationId && Theme != other.Theme
					&& string.CompareOrdinal(Theme, 0, other.Theme, 0, at) == 0;
			}
			public override bool Equals(object obj) => obj is CacheKey other && Equals(other);
			public override int GetHashCode() => (Theme.GetHashCode() * 397) ^ RegistrationId.GetHashCode();
		}
	}
}
