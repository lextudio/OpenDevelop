// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// Shared npm-installed-LSP-binary resolution helpers, used by each language addin's own
// Register*LanguageServiceCommand (TypeScriptBinding, CssBinding, HtmlBinding, ...) to find its
// own server binary and register it directly via LspServiceManager.RegisterExtension -
// LspServerRegistry.CreateDefault (in this same project) deliberately does NOT know about any
// npm-installed language server: that per-language binary-resolution knowledge belongs in each
// language's own addin, not in the shared Base IDE-semantic-service layer (see
// doc/technotes/language-services.md's layering rules) - a user who disables/removes e.g.
// CssBinding should mean Base never even tries to resolve vscode-css-language-server.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ICSharpCode.SharpDevelop.LanguageServices.Lsp
{
	public static class NpmLanguageServerLocator
	{
		/// <summary>
		/// Candidate npm global roots (where package bin links and platform packages live):
		/// Homebrew and /usr/local installs, the user's .npm-global prefix, every nvm node
		/// version directory, and the prefix implied by `node` found on PATH. Distinct roots
		/// are returned in that order. On Windows: %APPDATA%\npm, which the Node installer sets,
		/// and the folder of each node.exe on PATH, npm's own default (nvm-windows).
		/// </summary>
		public static IEnumerable<string> NpmGlobalRoots()
			=> OperatingSystem.IsWindows()
				? WindowsGlobalRoots(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetEnvironmentVariable("PATH"))
				: UnixGlobalRoots();

		internal static IEnumerable<string> WindowsGlobalRoots(string applicationData, string pathVariable)
			=> (pathVariable ?? string.Empty).Split(';')
				.Where(directory => directory.Length > 0 && File.Exists(Path.Combine(directory, "node.exe")))
				.Prepend(Path.Combine(applicationData, "npm"))
				.Select(prefix => Path.Combine(prefix, "node_modules"))
				.Distinct(StringComparer.OrdinalIgnoreCase);

		static IEnumerable<string> UnixGlobalRoots()
		{
			var roots = new List<string>
			{
				"/opt/homebrew/lib/node_modules",
				"/usr/local/lib/node_modules",
				Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".npm-global", "lib", "node_modules")
			};
			try
			{
				var nvmVersions = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nvm", "versions", "node");
				if (Directory.Exists(nvmVersions))
					foreach (var versionDirectory in Directory.GetDirectories(nvmVersions))
						roots.Add(Path.Combine(versionDirectory, "lib", "node_modules"));
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
			try
			{
				var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
				foreach (var directory in pathVariable.Split(Path.PathSeparator))
				{
					if (string.IsNullOrEmpty(directory) || !File.Exists(Path.Combine(directory, "node")))
						continue;
					var prefix = Directory.GetParent(directory)?.FullName;
					if (prefix != null)
						roots.Add(Path.Combine(prefix, "lib", "node_modules"));
				}
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
			return roots.Distinct(StringComparer.Ordinal);
		}

		/// <summary>
		/// Locates a plain npm bin shim (a <c>#!/usr/bin/env node</c> script, or its Windows
		/// <c>.cmd</c> proxy) that Process.Start can run directly - e.g.
		/// vscode-css-language-server, vscode-html-language-server. Checks the given environment
		/// variable override first, then PATH (the common case: npm's global bin directory is
		/// already on PATH after a global install), then walks <see cref="NpmGlobalRoots"/>
		/// directly for a global install whose bin symlink was never added to PATH. Returns null
		/// when never installed.
		/// </summary>
		public static string TryFindBinShim(string envVarName, string npmPackageName, string binaryBaseName)
		{
			var envBin = Environment.GetEnvironmentVariable(envVarName);
			if (!string.IsNullOrEmpty(envBin) && File.Exists(envBin))
				return envBin;

			var binaryName = binaryBaseName + (OperatingSystem.IsWindows() ? ".cmd" : string.Empty);
			var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
			foreach (var directory in pathVariable.Split(Path.PathSeparator))
			{
				if (string.IsNullOrEmpty(directory))
					continue;
				var candidate = Path.Combine(directory, binaryName);
				if (File.Exists(candidate))
					return candidate;
			}
			foreach (var globalRoot in NpmGlobalRoots())
			{
				var candidate = GlobalShim(globalRoot, npmPackageName, binaryName);
				if (File.Exists(candidate))
					return candidate;
			}
			return null;
		}

		/// <summary>npm puts the .cmd proxies beside node_modules; the package itself only has the script, which Windows cannot start.</summary>
		static string GlobalShim(string globalRoot, string npmPackageName, string binaryName)
			=> OperatingSystem.IsWindows()
				? Path.Combine(Path.GetDirectoryName(globalRoot), binaryName)
				: Path.Combine(globalRoot, npmPackageName, "bin", binaryName);

		/// <summary>
		/// Locates a native program that an npm package brings in a package per platform, as
		/// <c>lib/&lt;name&gt;</c> of that package. npm nests the platform package in the main one
		/// or puts it beside it, so <paramref name="candidates"/> name the folder below a global root to
		/// search and the program's name without extension. The first root that has a candidate wins, and
		/// in a root the first candidate. Scripts of the same name (<c>bin/&lt;name&gt;</c>) need Node and
		/// are not taken. Returns null when there is none.
		/// </summary>
		public static string TryFindNativeBinary(IEnumerable<string> globalRoots, params (string Folder, string Name)[] candidates)
		{
			foreach (var globalRoot in globalRoots)
			{
				foreach (var (folder, name) in candidates)
				{
					var directory = Path.Combine(globalRoot, folder);
					try
					{
						if (!Directory.Exists(directory))
							continue;
						var found = Directory.EnumerateFiles(directory, name + (OperatingSystem.IsWindows() ? ".exe" : string.Empty), SearchOption.AllDirectories)
							.FirstOrDefault(path => Path.GetFileName(Path.GetDirectoryName(path)) == "lib");
						if (found != null)
							return found;
					}
					catch (IOException)
					{
					}
					catch (UnauthorizedAccessException)
					{
					}
				}
			}
			return null;
		}
	}
}
