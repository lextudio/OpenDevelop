// Copyright (c) 2026 AlphaSierraPapa for the SharpDevelop Team
// This code is distributed under the MIT license (for details please see \doc\license.txt)

using System;
using System.IO;

namespace ICSharpCode.SharpDevelop.Util
{
	/// <summary>
	/// The folder for files with a fixed name that can be written anew at any time: logs, manifests, copies.
	/// The temp folder of Windows and macOS belongs to the user. On Linux all users share <c>/tmp</c>: a fixed name there
	/// belongs to whoever ran the IDE first, the next user cannot write it, and another user could put a file of theirs in
	/// its place. The user's cache folder takes its place there. Files with a unique name can stay in the temp folder.
	/// </summary>
	public static class UserTempFolder
	{
		/// <summary>The folder. On Linux it exists only once something was written below it with its folders created, see <see cref="Create"/>.</summary>
		public static string Location { get; } = OperatingSystem.IsLinux()
			? ForLinux(Environment.GetEnvironmentVariable("XDG_CACHE_HOME"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify))
			: Path.GetTempPath();

		/// <summary>Creates the folder when it is missing and returns the path of <paramref name="fileName"/> in it.</summary>
		public static string Create(string fileName)
		{
			Directory.CreateDirectory(Location);
			return Path.Combine(Location, fileName);
		}

		/// <summary>The XDG rules: a relative XDG_CACHE_HOME is ignored. Without a home folder only the temp folder is left.</summary>
		public static string ForLinux(string cacheHome, string home)
		{
			if (!string.IsNullOrEmpty(cacheHome) && Path.IsPathRooted(cacheHome))
				return Path.Combine(cacheHome, "OpenDevelop");
			return string.IsNullOrEmpty(home) ? Path.GetTempPath() : Path.Combine(home, ".cache", "OpenDevelop");
		}
	}
}
