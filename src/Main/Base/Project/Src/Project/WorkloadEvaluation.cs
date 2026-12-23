// Copyright (c) 2026 LeXtudio Inc.
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// What only an evaluation with the .NET workloads knows about an iOS, Android, Mac or MAUI project: the platform's
	/// implicit usings (UIKit, Android.App), its symbols (__IOS__) and the platform versions it supports.
	///
	/// The IDE's own evaluation runs without the workload resolver (see MSBuildInternals.InitializeMSBuildEnvironment), so
	/// the platform SDK's props are not imported there. The dotnet process that resolves the project's references has them;
	/// it reports them in the same run, and the language service prefers them to the IDE's own.
	/// </summary>
	public sealed class WorkloadEvaluation
	{
		public sealed record Item(string Include, IReadOnlyDictionary<string, string> Metadata);

		public static readonly IReadOnlyList<string> PropertyNames = new[] { "DefineConstants", "NoWarn", "TargetPlatformVersion", "EffectiveTargetPlatformVersion" };
		public static readonly IReadOnlyList<string> ItemTypes = new[] { "Using", "SdkSupportedTargetPlatformVersion" };
		static readonly string[] metadataNames = { "Alias", "Static", "NormalizedSupportedTargetPlatformVersion" };
		static readonly string[] platforms = { "ios", "android", "maccatalyst", "macos", "tvos", "tizen" };
		static readonly ConcurrentDictionary<string, WorkloadEvaluation> byProject = new(StringComparer.OrdinalIgnoreCase);

		public Dictionary<string, string> Properties { get; set; } = new();
		public Dictionary<string, Item[]> Items { get; set; } = new();

		/// <summary>Whether a target framework's SDK comes from a workload: net11.0-ios27.2, but not net11.0-windows.</summary>
		public static bool IsWorkloadFramework(string targetFramework)
		{
			int dash = targetFramework?.IndexOf('-') ?? -1;
			if (dash < 0)
				return false;
			string platform = targetFramework.Substring(dash + 1).Trim().TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '.');
			return platforms.Contains(platform, StringComparer.OrdinalIgnoreCase);
		}

		/// <summary>Whether <paramref name="project"/> (null target framework) or one slice of it needs this evaluation.</summary>
		public static bool AppliesTo(MSBuildBasedProject project, string targetFramework)
		{
			if (!string.IsNullOrEmpty(targetFramework) && IsWorkloadFramework(targetFramework))
				return true;
			if (string.Equals(project.GetEvaluatedProperty("UseMaui")?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
				return true;
			return string.IsNullOrEmpty(targetFramework)
				&& ((project.GetEvaluatedProperty("TargetFrameworks") ?? "") + ";" + project.GetEvaluatedProperty("TargetFramework"))
					.Split(';').Any(IsWorkloadFramework);
		}

		public static void Record(string projectFile, string targetFramework, WorkloadEvaluation evaluation)
		{
			if (evaluation == null)
				byProject.TryRemove(Key(projectFile, targetFramework), out _);
			else
				byProject[Key(projectFile, targetFramework)] = evaluation;
		}

		/// <summary>What the last reference resolution of the project (slice) reported, or null.</summary>
		public static WorkloadEvaluation TryGet(string projectFile, string targetFramework)
			=> projectFile != null && byProject.TryGetValue(Key(projectFile, targetFramework), out var evaluation) ? evaluation : null;

		static string Key(string projectFile, string targetFramework) => projectFile + "|" + (targetFramework ?? string.Empty);

		/// <summary>Reads the JSON of `dotnet msbuild -getProperty -getItem`; null when it has no items.</summary>
		public static WorkloadEvaluation Parse(string msbuildJson)
		{
			if (string.IsNullOrWhiteSpace(msbuildJson))
				return null;
			using var document = JsonDocument.Parse(msbuildJson);
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Items", out var items) || !root.TryGetProperty("Properties", out var properties))
				return null;
			var result = new WorkloadEvaluation();
			foreach (string name in PropertyNames)
				if (properties.TryGetProperty(name, out var value))
					result.Properties[name] = value.GetString();
			foreach (string type in ItemTypes) {
				if (!items.TryGetProperty(type, out var entries))
					continue;
				result.Items[type] = entries.EnumerateArray().Select(entry => new Item(entry.GetProperty("Identity").GetString(),
					metadataNames.Where(name => entry.TryGetProperty(name, out _)).ToDictionary(name => name, name => entry.GetProperty(name).GetString()))).ToArray();
			}
			return result;
		}

		/// <summary><paramref name="evaluated"/>, with the properties this evaluation reported in place of its own.</summary>
		public Func<string, string> Over(Func<string, string> evaluated)
			=> name => Properties.TryGetValue(name, out var value) ? value : evaluated(name);

		/// <summary><paramref name="evaluated"/>, with the item types this evaluation reported in place of its own.</summary>
		public Func<string, IEnumerable<(string Include, Func<string, string> Metadata)>> Over(Func<string, IEnumerable<(string Include, Func<string, string> Metadata)>> evaluated)
			=> type => Items.TryGetValue(type, out var items)
				? items.Select(item => (item.Include, (Func<string, string>)(name => item.Metadata.GetValueOrDefault(name))))
				: evaluated(type);

		/// <summary>
		/// The runtime identifier <paramref name="assetsFile"/> (project.assets.json) was restored for, when it has the target
		/// framework only with one. A build for a device restores for ios-arm64 alone; resolving for the default, the simulator,
		/// then fails with NETSDK1047.
		/// </summary>
		public static string RestoredRuntimeIdentifier(string assetsFile, string targetFramework)
		{
			try {
				if (string.IsNullOrEmpty(targetFramework) || string.IsNullOrEmpty(assetsFile) || !File.Exists(assetsFile))
					return null;
				using var stream = File.OpenRead(assetsFile);
				using var document = JsonDocument.Parse(stream);
				if (!document.RootElement.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Object)
					return null;
				foreach (var target in targets.EnumerateObject()) {
					// "net11.0-ios27.2/ios-arm64"; the project may leave the platform's version out.
					int slash = target.Name.IndexOf('/');
					if (slash < 0 || !target.Name.StartsWith(targetFramework, StringComparison.OrdinalIgnoreCase))
						continue;
					string rest = target.Name.Substring(targetFramework.Length, slash - targetFramework.Length);
					if (rest.All(c => char.IsDigit(c) || c == '.'))
						return target.Name.Substring(slash + 1);
				}
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) {
			}
			return null;
		}
	}
}
