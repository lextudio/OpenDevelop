using System;
using System.Collections.Generic;
using System.IO;

namespace ICSharpCode.ContainerManager
{
	/// <summary>Finds Apple's <c>container</c> binary: OD_CONTAINER_CLI, then PATH, then the installer locations.</summary>
	public static class ContainerCliLocator
	{
		public const string OverrideVariable = "OD_CONTAINER_CLI";
		static readonly string[] KnownLocations = { "/usr/local/bin/container", "/opt/homebrew/bin/container" };

		public static string? Locate() => Locate(OperatingSystem.IsMacOS(), Environment.GetEnvironmentVariable, File.Exists);

		public static string? Locate(bool isMacOS, Func<string, string?> getEnvironmentVariable, Func<string, bool> fileExists)
		{
			if (!isMacOS)
				return null;
			var overridePath = getEnvironmentVariable(OverrideVariable);
			if (!string.IsNullOrWhiteSpace(overridePath))
				return fileExists(overridePath) ? overridePath : null;
			foreach (var dir in (getEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)) {
				var candidate = Path.Combine(dir, "container");
				if (fileExists(candidate))
					return candidate;
			}
			foreach (var candidate in KnownLocations)
				if (fileExists(candidate))
					return candidate;
			return null;
		}
	}
}
