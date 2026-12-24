using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Project.Sdk
{
	public enum DotNetSdkOrigin
	{
		System,
		Bundled,
		Custom
	}

	/// <summary>
	/// The .NET SDK that comes with an IDE without a native "dotnet", as in a browser. The program that starts the IDE registers it with
	/// <c>SD.Services.AddService(typeof(BundledDotNetSdk), ...)</c> before the first project is opened. It is then the SDK this session
	/// started with, needs no "dotnet" file, and counts as fitting this process, so its files must be portable or built for it.
	/// </summary>
	public sealed class BundledDotNetSdk
	{
		readonly Func<string, Task> load;

		/// <param name="load">For an SDK whose files come later: ends when they are there, and throws <see cref="IOException"/> when they
		/// cannot come. Called whenever the files are needed. Until then the folder has only names, enough to list the SDK. Gets the solution or
		/// project that is about to open, or null, so that it can fetch what MSBuild would have to wait for.</param>
		public BundledDotNetSdk(string rootPath, Func<string, Task> load = null)
		{
			RootPath = rootPath ?? throw new ArgumentNullException(nameof(rootPath));
			this.load = load;
		}

		/// <summary>The folder with "sdk/", like <see cref="DotNetSdkInfo.RootPath"/>.</summary>
		public string RootPath { get; }

		/// <summary>Ends when the files of the registered SDK are there; at once if they always are, or if none is registered.</summary>
		/// <param name="solutionOrProject">What is about to open, if anything is.</param>
		public static Task WhenLoaded(string solutionOrProject = null) => SD.GetService<BundledDotNetSdk>()?.load?.Invoke(solutionOrProject) ?? Task.CompletedTask;
	}

	/// <summary>
	/// One discovered ".NET SDK root" - a DOTNET_ROOT-style folder containing a "dotnet" host
	/// executable and an "sdk/" subfolder with one or more installed SDK versions.
	/// </summary>
	public sealed class DotNetSdkInfo
	{
		public string Label { get; set; }
		public string RootPath { get; set; }
		public string DotnetExecutablePath { get; set; }
		/// <summary>Stable SDK versions in this root, ascending. Only these make it an effective SDK.</summary>
		public IReadOnlyList<string> InstalledSdkVersions { get; set; } = new List<string>();

		/// <summary>
		/// Pre-release SDK versions in this root (names with a '-', e.g. "11.0.100-rc.1.26425.128"),
		/// ascending. Never used for the IDE as a whole; only to build and run a project whose target
		/// framework no stable SDK supports (see <see cref="DotNetSdkService.ResolveSdkForProject"/>).
		/// </summary>
		public IReadOnlyList<string> PreviewSdkVersions { get; set; } = new List<string>();

		/// <summary>The highest stable version, or - for a root that holds only pre-releases - the highest pre-release.</summary>
		public string HighestSdkVersion { get; set; }
		public DotNetSdkOrigin Origin { get; set; }

		/// <summary>
		/// The processor architecture of this root's "dotnet" host executable, read straight from
		/// its PE header (see <see cref="DotNetSdkService.DetectHostArchitecture"/>) - null if it
		/// couldn't be determined. Some MSBuild-adjacent assemblies this SDK ships (notably
		/// Microsoft.Build.NuGetSdkResolver.dll) are ReadyToRun images built for this exact
		/// architecture, not AnyCPU - loading one into a process of a different architecture fails
		/// the OS loader outright ("Format of the executable (.exe) or library (.dll) is invalid"),
		/// so any in-process consumer (this IDE's own embedded MSBuild engine) must only ever pick
		/// an SDK whose Architecture matches <see cref="RuntimeInformation.ProcessArchitecture"/>.
		/// A registered <see cref="BundledDotNetSdk"/> always has this process's architecture.
		/// </summary>
		public Architecture? Architecture { get; set; }
	}
}
