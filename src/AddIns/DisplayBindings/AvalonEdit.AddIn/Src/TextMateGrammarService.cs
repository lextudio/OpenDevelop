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
			var all = AddInTree.BuildItems<TextMateGrammarRegistration>(TextMateGrammarDoozer.Path, null, false).Where(registration => registration != null).ToArray();
			// The first registration in AddIn-tree order wins an extension; make shadowing visible.
			var claimed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var registration in all) {
				foreach (var extension in registration.Extensions) {
					if (claimed.TryGetValue(extension, out var winner))
						LoggingService.Warn($"TextMate grammar '{registration.Id}' also claims '{extension}', which '{winner}' already handles; '{winner}' is used.");
					else
						claimed[extension] = registration.Id;
				}
			}
			return all;
		}

		/// <summary>
		/// The TextMate language id registered for a file extension (for example "csharp" for ".cs"), or null when
		/// no grammar claims it. This is the editor's language identity: it does not depend on any XSHD definition.
		/// </summary>
		public static string GetLanguageId(string extension)
		{
			if (string.IsNullOrEmpty(extension))
				return null;
			try {
				var allRegistrations = registrations ?? (registrations = LoadRegistrations());
				bool testMode = Environment.GetEnvironmentVariable("OD_TEST_MODE") == "1";
				return allRegistrations.FirstOrDefault(registration =>
					registration.HandlesExtension(extension) && (testMode || !registration.Id.Contains(".IntegrationFixture")))?.LanguageId;
			} catch (Exception ex) {
				LoggingService.Warn($"Failed to resolve the language of '{extension}': {ex}");
				return null;
			}
		}

		public static TextMateHighlightingColorizer TryCreate(IDocument document, TextView textView)
		{
			if (!(document is TextDocument textDocument) || string.IsNullOrEmpty(document.FileName))
				return null;

			var colorizer = TryCreate(textDocument, textView, Path.GetExtension(document.FileName));
			if (colorizer != null)
				colorizer.Failed += (sender, e) => LoggingService.Warn($"TextMate tokenization failed for '{document.FileName}': {e.Exception}");
			return colorizer;
		}

		public static TextMateHighlightingColorizer TryCreate(TextDocument document, TextView textView, string extension)
		{
			try {
				var allRegistrations = registrations ?? (registrations = LoadRegistrations());
				// Test-only fixtures (id ending ".IntegrationFixture...") are honoured only under OD_TEST_MODE.
				bool testMode = Environment.GetEnvironmentVariable("OD_TEST_MODE") == "1";
				var registrationForExtension = allRegistrations.FirstOrDefault(registration =>
					registration.HandlesExtension(extension) && (testMode || !registration.Id.Contains(".IntegrationFixture")));
				if (registrationForExtension == null)
					return null;

				ThemeName theme = TextMateThemes.Current;
				var key = new CacheKey(theme, registrationForExtension.Id);
				if (!caches.TryGetValue(key, out var cache)) {
					var options = new RegistryOptions(theme);
					// No package directory: the grammar is one of TextMateSharp's built-in languages.
					if (registrationForExtension.PackageDirectory != null) {
						try {
							string packageJson = Path.Combine(registrationForExtension.PackageDirectory, "package.json");
							if (!File.Exists(packageJson)) {
								LoggingService.Warn($"TextMate grammar '{registrationForExtension.Id}' was ignored because '{packageJson}' does not exist.");
								return null;
							}
							options.LoadFromLocalFile(registrationForExtension.Id, packageJson);
						} catch (Exception ex) {
							LoggingService.Warn($"Failed to load TextMate grammar package '{registrationForExtension.Id}': {ex}");
							return null;
						}
					}
					cache = new Cache(options, registrationForExtension, new Registry(options));
					caches.Add(key, cache);
				}

				// Packages bundled by TextMateSharp are dependencies for registered packages;
				// they do not opt the whole editor into TextMate. Only an AddIn declaration
				// may claim an extension, leaving existing AvalonEdit definitions authoritative.
				string scope = cache.Options.GetScopeByLanguageId(cache.Registration.LanguageId);
				if (string.IsNullOrEmpty(scope))
					return null;

				var grammar = cache.Registry.LoadGrammar(scope);
				return grammar == null ? null : new TextMateHighlightingColorizer(document, textView, grammar, cache.Registry.GetTheme());
			} catch (Exception ex) {
				LoggingService.Warn($"Failed to create TextMate highlighting for '{extension}': {ex}");
				return null;
			}
		}

		sealed class Cache {
			public Cache(RegistryOptions options, TextMateGrammarRegistration registration, Registry registry) { Options = options; Registration = registration; Registry = registry; }
			public RegistryOptions Options { get; }
			public TextMateGrammarRegistration Registration { get; }
			public Registry Registry { get; }
		}

		readonly struct CacheKey : IEquatable<CacheKey>
		{
			public CacheKey(ThemeName theme, string registrationId) { Theme = theme; RegistrationId = registrationId; }
			readonly ThemeName Theme;
			readonly string RegistrationId;
			public bool Equals(CacheKey other) => Theme == other.Theme && RegistrationId == other.RegistrationId;
			public override bool Equals(object obj) => obj is CacheKey other && Equals(other);
			public override int GetHashCode() => ((int)Theme * 397) ^ RegistrationId.GetHashCode();
		}
	}
}
