#nullable enable
using System;
using System.IO;
using System.Linq;

using ICSharpCode.SharpDevelop;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>The file with ILSpy's own settings. The user's ILSpy.xml, unless the IDE was started with another place for its settings.</summary>
	static class ILSpySettingsFile
	{
		/// <summary>The file of an integration run, or the one in the folder given with <c>-configdir:</c>; null when neither is given.</summary>
		internal static string? Isolated {
			get {
				if (Environment.GetEnvironmentVariable("OD_TEST_MODE") == "1" && Environment.GetEnvironmentVariable("OD_TEST_ILSPY_SETTINGS_FILE") is { } file
					&& !string.IsNullOrWhiteSpace(file))
					return file;
				return Environment.GetCommandLineArgs().Any(argument => argument.TrimStart('-', '/').StartsWith("configdir:", StringComparison.OrdinalIgnoreCase))
					? Path.Combine(SD.PropertyService.ConfigDirectory, "ILSpy.xml") : null;
			}
		}

		internal static string OfTheUser => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
			"ICSharpCode", "ILSpy.xml");
	}
}
