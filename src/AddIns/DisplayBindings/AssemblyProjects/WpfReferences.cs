#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.ILSpyX;
using ICSharpCode.SharpDevelop.Project.Sdk;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// WPF for documents of BAML on a computer without it. The names of properties and events are only right with the assemblies of WPF at hand, and
	/// macOS and Linux have none. A WPF project builds there all the same: the .NET SDK restores Microsoft's reference assemblies from NuGet
	/// (EnableWindowsTargeting). This asks the SDK for the references of such a project; it finds, or downloads, what belongs to the framework.
	/// </summary>
	public static class WpfReferences
	{
		static readonly TimeSpan Limit = TimeSpan.FromMinutes(3), RetryAfter = TimeSpan.FromMinutes(5);
		static readonly Dictionary<string, (IReadOnlyDictionary<string, Lazy<MetadataFile?>>? Files, DateTime At)> known = new();

		/// <summary>What <paramref name="inner"/> finds, and else the reference assemblies of WPF for a framework as assemblies name it. For BAML only.</summary>
		/// <param name="frameworkId">The one the user set for the assembly, as for all its references, or else its own.</param>
		public static IAssemblyResolver Behind(IAssemblyResolver inner, string? frameworkId) => new Resolver(inner, TargetFramework(frameworkId));

		/// <summary>For an assembly in ILSpy's list, which knows the framework the user set.</summary>
		public static IAssemblyResolver Behind(LoadedAssembly assembly) => Behind(assembly.GetAssemblyResolver(), assembly.GetTargetFrameworkIdAsync().GetAwaiter().GetResult());

		/// <summary>The target frameworks whose references were looked for. For tests.</summary>
		internal static IReadOnlyList<string> Asked {
			get {
				lock (known)
					return known.Keys.ToArray();
			}
		}

		/// <summary>The target framework of a WPF project for a framework as assemblies name it; null for one that has no WPF.</summary>
		internal static string? TargetFramework(string? frameworkId)
		{
			if (string.IsNullOrEmpty(frameworkId))
				return null;
			FrameworkName name;
			try {
				name = new FrameworkName(frameworkId);
			} catch (ArgumentException) {
				return null;
			}
			Version version = name.Version;
			return name.Identifier switch {
				".NETCoreApp" when version.Major >= 5 => $"net{version.Major}.{version.Minor}-windows",
				".NETCoreApp" when version.Major == 3 => $"netcoreapp3.{version.Minor}",
				".NETFramework" when version.Major == 4 => "net4" + version.Minor + (version.Build > 0 ? version.Build : ""),
				_ => null
			};
		}

		/// <summary>Whether the SDK is worth asking for an assembly: not for a library of somebody else that is missing.</summary>
		static bool IsOfTheFramework(string name) => name is "mscorlib" or "WindowsBase" or "PresentationCore" or "ReachFramework" or "System"
			|| name.StartsWith("PresentationFramework", StringComparison.Ordinal) || name.StartsWith("UIAutomation", StringComparison.Ordinal)
			|| name.StartsWith("System.", StringComparison.Ordinal);

		static IReadOnlyDictionary<string, Lazy<MetadataFile?>>? FilesFor(string framework)
		{
			// One at a time: two documents of one assembly want the same answer.
			lock (known) {
				if (known.TryGetValue(framework, out var entry) && (entry.Files != null || DateTime.UtcNow - entry.At < RetryAfter))
					return entry.Files;
				// Without an SDK nothing was asked, and one can be chosen in the options at any time.
				var sdk = DotNetSdkService.ResolveEffectiveSdk();
				if (sdk == null || string.IsNullOrEmpty(sdk.DotnetExecutablePath))
					return null;
				IReadOnlyDictionary<string, Lazy<MetadataFile?>>? files = null;
				try {
					files = AskSdk(sdk, framework).DistinctBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
						.ToDictionary(file => Path.GetFileNameWithoutExtension(file), file => new Lazy<MetadataFile?>(() => Open(file)), StringComparer.OrdinalIgnoreCase);
				} catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or JsonException or KeyNotFoundException or PlatformNotSupportedException) {
					LoggingService.Warn("The reference assemblies of WPF for " + framework + " were not found", e);
				}
				known[framework] = (files, DateTime.UtcNow);
				return files;
			}
		}

		static MetadataFile? Open(string file)
		{
			try {
				return new PEFile(file, PEStreamOptions.PrefetchMetadata);
			} catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException or MetadataFileNotSupportedException) {
				LoggingService.Warn("Cannot read " + file, e);
				return null;
			}
		}

		/// <summary>The files that a WPF project for <paramref name="framework"/> is compiled against.</summary>
		static IReadOnlyList<string> AskSdk(DotNetSdkInfo sdk, string framework)
		{
			string folder = Directory.CreateTempSubdirectory("opendevelop-wpf-references-").FullName;
			try {
				string project = Path.Combine(folder, "References.csproj");
				File.WriteAllText(project, $"""
					<Project Sdk="Microsoft.NET.Sdk">
					  <PropertyGroup>
					    <TargetFramework>{framework}</TargetFramework>
					    <UseWPF>true</UseWPF>
					    <EnableWindowsTargeting>true</EnableWindowsTargeting>
					    <DisableTransitiveFrameworkReferenceDownloads>true</DisableTransitiveFrameworkReferenceDownloads>
					  </PropertyGroup>
					</Project>
					""");
				var info = new ProcessStartInfo(sdk.DotnetExecutablePath) {
					WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
				};
				foreach (string argument in new[] { "msbuild", project, "-restore", "-t:ResolveAssemblyReferences", "-getItem:ReferencePath", "-nodeReuse:false" })
					info.ArgumentList.Add(argument);
				foreach (var variable in DotNetSdkService.GetEnvironmentVariablesFor(sdk))
					info.Environment[variable.Key] = variable.Value;
				// The IDE's own folder of resolvers serves projects of add-ins; this project needs only what the SDK has.
				info.Environment["MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET"] = Path.Combine(sdk.RootPath, "sdk", sdk.HighestSdkVersion, "SdkResolvers");
				using var process = Process.Start(info) ?? throw new InvalidOperationException("dotnet msbuild did not start.");
				var output = process.StandardOutput.ReadToEndAsync();
				var error = process.StandardError.ReadToEndAsync();
				if (!process.WaitForExit(Limit)) {
					process.Kill(entireProcessTree: true);
					throw new InvalidOperationException("dotnet msbuild gave no answer in time.");
				}
				string answer = output.GetAwaiter().GetResult();
				if (process.ExitCode != 0)
					throw new InvalidOperationException("dotnet msbuild failed: " + answer.Trim() + error.GetAwaiter().GetResult().Trim());
				using var json = JsonDocument.Parse(answer);
				return json.RootElement.GetProperty("Items").GetProperty("ReferencePath").EnumerateArray()
					.Select(item => item.GetProperty("FullPath").GetString()).OfType<string>().Where(File.Exists).ToArray();
			} finally {
				try {
					Directory.Delete(folder, recursive: true);
				} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
					LoggingService.Debug("Cannot delete " + folder + ": " + e.Message);
				}
			}
		}

		sealed class Resolver(IAssemblyResolver inner, string? framework) : IAssemblyResolver
		{
			MetadataFile? Reference(IAssemblyReference name)
				=> framework != null && IsOfTheFramework(name.Name) && FilesFor(framework)?.GetValueOrDefault(name.Name) is { } file ? file.Value : null;

			public MetadataFile? Resolve(IAssemblyReference reference) => inner.Resolve(reference) ?? Reference(reference);

			public async Task<MetadataFile?> ResolveAsync(IAssemblyReference reference)
				=> await inner.ResolveAsync(reference).ConfigureAwait(false) ?? await Task.Run(() => Reference(reference)).ConfigureAwait(false);

			public MetadataFile? ResolveModule(MetadataFile mainModule, string moduleName) => inner.ResolveModule(mainModule, moduleName);

			public Task<MetadataFile?> ResolveModuleAsync(MetadataFile mainModule, string moduleName) => inner.ResolveModuleAsync(mainModule, moduleName);

			public IDisposable? BeginSnapshot() => inner.BeginSnapshot();
		}
	}
}
