using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenDevelop.Chat.Providers;

/// <summary>
/// Finds an agent's CLI. In order: the environment variable that names it, a CLI the user installed (the agent's own
/// install locations, then PATH and the usual bin folders, which an IDE started from the Dock or Start menu may not
/// have on PATH), and last the copy a desktop app of the agent ships. Falls back to the bare command, which fails
/// with the provider's install hint when the CLI is nowhere.
/// </summary>
internal static class ChatExecutableLocator
{
	public static string Resolve(
		string environmentVariable,
		string command,
		IEnumerable<string> installed,
		IEnumerable<string> desktop)
	{
		var configured = Environment.GetEnvironmentVariable(environmentVariable);
		if (!string.IsNullOrWhiteSpace(configured))
			return configured;
		return installed.FirstOrDefault(IsExecutableFile)
			?? FindOnSearchPath(command)
			?? desktop.FirstOrDefault(IsExecutableFile)
			?? command;
	}

	/// <summary>The command in PATH or in the usual per-user and package-manager bin folders.</summary>
	internal static string? FindOnSearchPath(string command)
	{
		string[] names = OperatingSystem.IsWindows()
			? new[] { command + ".exe", command + ".cmd", command + ".bat" }
			: new[] { command };
		foreach (var directory in SearchDirectories()) {
			foreach (var name in names) {
				string candidate;
				try {
					candidate = Path.Combine(directory, name);
				} catch (ArgumentException) {
					continue;
				}
				if (IsExecutableFile(candidate))
					return candidate;
			}
		}
		return null;
	}

	static IEnumerable<string> SearchDirectories()
	{
		var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
		foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			yield return directory;
		var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		if (OperatingSystem.IsWindows()) {
			yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
			yield break;
		}
		yield return Path.Combine(home, ".local", "bin");
		yield return Path.Combine(home, ".npm-global", "bin");
		yield return Path.Combine(home, ".bun", "bin");
		yield return Path.Combine(home, ".opencode", "bin");
		// nvm's bin folders are on PATH only in an interactive shell.
		foreach (var bin in Versioned(Path.Combine(home, ".nvm", "versions", "node"), node => new[] { Path.Combine(node, "bin") }))
			yield return bin;
		yield return "/opt/homebrew/bin";
		yield return "/usr/local/bin";
		yield return "/usr/bin";
	}

	/// <summary>
	/// The newest of several versioned copies: <paramref name="root"/>/&lt;version&gt;/... matched by
	/// <paramref name="relative"/>, newest version first. Used for a desktop app that keeps one CLI per version.
	/// </summary>
	internal static IEnumerable<string> Versioned(string root, Func<string, IEnumerable<string>> relative)
	{
		if (!Directory.Exists(root))
			return Array.Empty<string>();
		IEnumerable<string> directories;
		try {
			directories = Directory.GetDirectories(root);
		} catch (IOException) {
			return Array.Empty<string>();
		} catch (UnauthorizedAccessException) {
			return Array.Empty<string>();
		}
		return directories
			.Select(directory => (directory, version: Version.TryParse(Path.GetFileName(directory).TrimStart('v'), out var v) ? v : null))
			.Where(entry => entry.version != null)
			.OrderByDescending(entry => entry.version)
			.SelectMany(entry => relative(entry.directory))
			.ToArray();
	}

	internal static IEnumerable<string> Subdirectories(string directory)
	{
		try {
			return Directory.Exists(directory) ? Directory.GetDirectories(directory) : Array.Empty<string>();
		} catch (IOException) {
			return Array.Empty<string>();
		} catch (UnauthorizedAccessException) {
			return Array.Empty<string>();
		}
	}

	static bool IsExecutableFile(string path)
	{
		try {
			if (!File.Exists(path))
				return false;
			if (OperatingSystem.IsWindows())
				return true;
			return (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
		} catch (IOException) {
			return false;
		} catch (UnauthorizedAccessException) {
			return false;
		}
	}
}
