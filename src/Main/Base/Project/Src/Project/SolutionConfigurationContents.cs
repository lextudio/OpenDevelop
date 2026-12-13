using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// The <c>CurrentSolutionConfigurationContents</c> MSBuild property: which configuration and
	/// platform each project of the solution builds with. A build of one project needs it, or
	/// MSBuild (with BuildingInsideVisualStudio) evaluates its ProjectReferences without
	/// Configuration and Platform and looks for their assemblies in the default output folder.
	/// </summary>
	public static class SolutionConfigurationContents
	{
		public const string PropertyName = "CurrentSolutionConfigurationContents";

		/// <summary>Beyond this the argument goes into a response file: a Windows command line ends at 32767 characters.</summary>
		const int LongestInlineArgument = 16000;

		/// <summary>The table of <paramref name="solution"/> when it builds as <paramref name="solutionConfiguration"/>.</summary>
		public static string For(ISolution solution, ConfigurationAndPlatform solutionConfiguration)
			=> Create(solution.Projects.Select(project => (project.IdGuid, project.FileName.ToString(),
				project.ConfigurationMapping.GetProjectConfiguration(solutionConfiguration))));

		public static string Create(IEnumerable<(Guid Id, string ProjectFile, ConfigurationAndPlatform Configuration)> projects)
		{
			var xml = new StringWriter();
			using (var writer = new XmlTextWriter(xml)) {
				writer.WriteStartElement("SolutionConfiguration");
				foreach (var project in projects) {
					writer.WriteStartElement("ProjectConfiguration");
					writer.WriteAttributeString("Project", project.Id.ToString("B").ToUpperInvariant());
					// SDK-style ProjectReferences carry no project GUID; MSBuild matches them by path.
					writer.WriteAttributeString("AbsolutePath", project.ProjectFile);
					writer.WriteValue(project.Configuration.Configuration + "|"
						+ MSBuildInternals.FixPlatformNameForProject(project.Configuration.Platform));
					writer.WriteEndElement();
				}
				writer.WriteEndElement();
			}
			return xml.ToString();
		}

		/// <summary>
		/// The command line argument that passes <paramref name="contents"/> to dotnet build, restore
		/// or msbuild: the property itself, or <c>@file</c> naming a response file that holds it.
		/// The same contents give the same argument.
		/// </summary>
		public static string ToArgument(string contents)
		{
			string argument = "-p:" + PropertyName + "=" + Escape(contents);
			if (argument.Length <= LongestInlineArgument)
				return argument;
			// Per user: MSBuild reads arguments from this file, so no one else may be able to plant it.
			string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
				Environment.SpecialFolderOption.Create), "OpenDevelop", "msbuild");
			Directory.CreateDirectory(directory);
			string file = Path.Combine(directory, "solution-"
				+ Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(argument)), 0, 16) + ".rsp");
			if (!File.Exists(file)) {
				string partial = file + "." + Guid.NewGuid().ToString("N");
				File.WriteAllText(partial, argument);
				File.Move(partial, file, overwrite: true);
			}
			return "@" + file;
		}

		/// <summary>MSBuild's %XX escaping for everything its command line could split or interpret.</summary>
		internal static string Escape(string value)
		{
			var result = new StringBuilder(value.Length * 2);
			foreach (char c in value) {
				// MSBuild reads two hex digits, so only ASCII can be escaped.
				if (c < 128 && char.IsWhiteSpace(c) || "%;,\"'<>|{}=$@*?()&^!".IndexOf(c) >= 0)
					result.Append('%').Append(((int)c).ToString("X2"));
				else
					result.Append(c);
			}
			return result.ToString();
		}
	}
}
