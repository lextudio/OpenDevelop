using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>One BuildType, Platform or Deploy element of a project in a <c>.slnx</c> file.</summary>
	/// <param name="Kind">The element's first letter: B, P or D.</param>
	/// <param name="SolutionPattern"><c>Config|Platform</c>, where either half can be <c>*</c>.</param>
	sealed record SlnxConfigurationRule(char Kind, string SolutionPattern, string ProjectValue);

	/// <summary>The solution configurations of a <c>.slnx</c> file and how its projects map to them.</summary>
	static class SlnxConfigurations
	{
		/// <summary>What a file that lists no configurations has; it is left out of the file then.</summary>
		public static readonly string[] DefaultConfigurations = { "Debug", "Release" };
		public static readonly string[] DefaultPlatforms = { "Any CPU" };

		/// <summary>
		/// The id of a project, which the file does not name: made from its path in the solution, so it is the same at every
		/// open. It is part of what the language service's caches are keyed by; a random one made them miss every time.
		/// </summary>
		public static Guid ProjectId(string path)
			=> new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(path.Replace('\\', '/').ToUpperInvariant())).AsSpan(0, 16));

		/// <summary>The project's configuration for a solution configuration, or null when no rule applies to it.</summary>
		public static ConfigurationAndPlatform? Map(IReadOnlyCollection<SlnxConfigurationRule> rules, string config, string platform, out bool deploy)
		{
			// A project that declares no <Platform> mapping at all does not follow the solution's
			// platform - it builds as whatever it declares itself, which for anything that never
			// opted into architecture-specific builds (a netstandard2.0 analyzer or source
			// generator, say) is Any CPU. Inheriting the solution platform instead sends its
			// output to bin\<Platform>\<Config>\ while every consumer's ProjectReference
			// resolution still looks in bin\<Config>\, and the build fails with
			// "CS0006: Metadata file ... could not be found" naming a path that was never written.
			string mappedConfig = config;
			string mappedPlatform = rules.Any(r => r.Kind == 'P') ? platform : "Any CPU";
			int bestBuildTypeScore = -1;
			int bestPlatformScore = -1;
			deploy = false;
			foreach (var rule in rules) {
				if (!TryMatch(rule.SolutionPattern, config, platform, out int score))
					continue;
				switch (rule.Kind) {
					case 'B':
						if (score >= bestBuildTypeScore) { bestBuildTypeScore = score; mappedConfig = rule.ProjectValue; }
						break;
					case 'P':
						if (score >= bestPlatformScore) { bestPlatformScore = score; mappedPlatform = rule.ProjectValue; }
						break;
					case 'D':
						deploy = true;
						break;
				}
			}
			return bestBuildTypeScore >= 0 || bestPlatformScore >= 0 ? new ConfigurationAndPlatform(mappedConfig, mappedPlatform) : null;
		}

		// pattern is "Config|Platform" with either half allowed to be "*". score rewards exact
		// matches over wildcards so a specific rule (e.g. "Debug-Unpackaged|ARM64") wins over a
		// broader one (e.g. "Debug-Unpackaged|*") regardless of declaration order.
		static bool TryMatch(string pattern, string config, string platform, out int score)
		{
			var (patConfig, patPlatform) = Split(pattern);
			bool configMatch = patConfig == "*" || string.Equals(patConfig, config, StringComparison.OrdinalIgnoreCase);
			bool platformMatch = patPlatform == "*" || string.Equals(patPlatform, platform, StringComparison.OrdinalIgnoreCase);
			score = configMatch && platformMatch ? (patConfig != "*" ? 1 : 0) + (patPlatform != "*" ? 1 : 0) : 0;
			return configMatch && platformMatch;
		}

		static (string Config, string Platform) Split(string pattern)
		{
			int bar = pattern.IndexOf('|');
			return bar >= 0 ? (pattern.Substring(0, bar), pattern.Substring(bar + 1)) : (pattern, "*");
		}

		/// <summary>
		/// Makes the file list these configurations and platforms. Rules of the projects for a name that is gone are removed,
		/// and a new name, or a project that is new in the file, gets the rules that keep the mapping in
		/// <paramref name="projects"/>; what the file says about the other names stays as it is.
		/// </summary>
		public static void Update(XElement root, IReadOnlyCollection<string> configs, IReadOnlyCollection<string> platforms,
			IReadOnlyCollection<(XElement Element, ConfigurationMapping Mapping, bool IsNew)> projects)
		{
			var oldConfigs = Names(root, DefaultConfigurations, "BuildType", "SolutionConfiguration");
			var oldPlatforms = Names(root, DefaultPlatforms, "Platform");
			var comparer = StringComparer.OrdinalIgnoreCase;
			bool configsChanged = !oldConfigs.ToHashSet(comparer).SetEquals(configs);
			bool platformsChanged = !oldPlatforms.ToHashSet(comparer).SetEquals(platforms);
			if (configsChanged)
				SetNames(root, configs, "BuildType", "SolutionConfiguration");
			if (platformsChanged)
				SetNames(root, platforms, "Platform");

			foreach (var (element, mapping, isNew) in projects) {
				if (!isNew && !configsChanged && !platformsChanged)
					continue;
				foreach (XElement rule in element.Elements().Where(e => e.Attribute("Solution") != null).ToList()) {
					var (config, platform) = Split((string)rule.Attribute("Solution"));
					if ((oldConfigs.Contains(config, comparer) && !configs.Contains(config, comparer)) || (oldPlatforms.Contains(platform, comparer) && !platforms.Contains(platform, comparer)))
						rule.Remove();
				}
				foreach (string config in configs) {
					bool newConfig = isNew || !oldConfigs.Contains(config, comparer);
					var cells = platforms.Where(p => newConfig || !oldPlatforms.Contains(p, comparer)).Select(p => new ConfigurationAndPlatform(config, p)).ToArray();
					if (cells.Length == 0)
						continue;
					string[] wanted = cells.Select(c => mapping.GetProjectConfiguration(c).Configuration).Distinct(comparer).ToArray();
					if (newConfig && wanted.Length == 1 && !comparer.Equals(wanted[0], config))
						AddRule(element, "BuildType", config + "|*", wanted[0]);
					foreach (var cell in cells) {
						var target = mapping.GetProjectConfiguration(cell);
						if (!comparer.Equals(Current(element, cell, out _).Configuration, target.Configuration))
							AddRule(element, "BuildType", cell.ToString(), target.Configuration);
						// The solution platform's own name is what a project without rules gets here, whether it has that platform or not:
						// written down, it would send an Any CPU project to a platform it does not have.
						if (!comparer.Equals(Current(element, cell, out bool deploy).Platform, target.Platform) && !comparer.Equals(target.Platform, MSBuildInternals.FixPlatformNameForProject(cell.Platform)))
							AddRule(element, "Platform", cell.ToString(), MSBuildInternals.FixPlatformNameForSolution(target.Platform));
						if (mapping.IsDeployEnabled(cell) && !deploy)
							AddRule(element, "Deploy", cell.ToString(), null);
					}
				}
			}
		}

		// As the mapping has it once the file is loaded.
		static ConfigurationAndPlatform Current(XElement project, ConfigurationAndPlatform solution, out bool deploy)
		{
			var rules = project.Elements().Where(e => e.Name.LocalName is "BuildType" or "Platform" or "Deploy" && !string.IsNullOrEmpty((string)e.Attribute("Solution"))
					&& (e.Name.LocalName == "Deploy" || !string.IsNullOrEmpty((string)e.Attribute("Project"))))
				.Select(e => new SlnxConfigurationRule(e.Name.LocalName[0], (string)e.Attribute("Solution"), (string)e.Attribute("Project"))).ToArray();
			var mapped = Map(rules, solution.Configuration, solution.Platform, out deploy) ?? solution;
			return new ConfigurationAndPlatform(mapped.Configuration, MSBuildInternals.FixPlatformNameForProject(mapped.Platform));
		}

		static void AddRule(XElement project, string element, string pattern, string value)
			=> project.Add(new XElement(element, new XAttribute("Solution", pattern), value == null ? null : new XAttribute("Project", value)));

		static IEnumerable<XElement> NameElements(XElement root, string[] elements)
			=> root.Elements("Configurations").Elements().Concat(root.Elements()).Where(e => elements.Contains(e.Name.LocalName) && !string.IsNullOrEmpty((string)e.Attribute("Name")));

		static string[] Names(XElement root, string[] defaults, params string[] elements)
		{
			string[] names = NameElements(root, elements).Select(e => (string)e.Attribute("Name")).ToArray();
			return names.Length == 0 ? defaults : names;
		}

		static void SetNames(XElement root, IReadOnlyCollection<string> names, params string[] elements)
		{
			var existing = NameElements(root, elements).ToList();
			foreach (XElement element in existing.Where(e => !names.Contains((string)e.Attribute("Name"), StringComparer.OrdinalIgnoreCase)).ToList()) {
				existing.Remove(element);
				element.Remove();
			}
			XElement configurations = root.Element("Configurations");
			if (configurations == null)
				root.AddFirst(configurations = new XElement("Configurations"));
			foreach (string name in names.Where(n => !existing.Any(e => StringComparer.OrdinalIgnoreCase.Equals((string)e.Attribute("Name"), n)))) {
				var added = new XElement(elements[0], new XAttribute("Name", name));
				XElement last = configurations.Elements(elements[0]).LastOrDefault();
				if (last != null)
					last.AddAfterSelf(added);
				else if (elements[0] == "BuildType")
					configurations.AddFirst(added); // the build types come before the platforms
				else if (configurations.Elements("BuildType").LastOrDefault() is { } buildType)
					buildType.AddAfterSelf(added);
				else
					configurations.AddFirst(added);
			}
		}
	}
}
