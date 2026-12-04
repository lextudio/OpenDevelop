using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;
using ICSharpCode.SharpDevelop.Project.Sdk;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>Registers the deployed Razor co-host without probing user SDK directories.</summary>
public sealed class RegisterRazorLanguageServiceCommand : AbstractCommand, IDisposable
{
	IDisposable registration;
	readonly System.Collections.Concurrent.ConcurrentDictionary<string, LspLanguageService> services = new(StringComparer.OrdinalIgnoreCase);
	readonly System.Collections.Concurrent.ConcurrentDictionary<string, LspServerLaunchSpec> specs = new(StringComparer.OrdinalIgnoreCase);
	internal static string GetRuntimeIdentifier(bool isWindows, bool isOsx, Architecture architecture)
		=> isWindows ? (architecture == Architecture.Arm64 ? "win-arm64" : "win-x64") : isOsx ? (architecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64") : (architecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64");
	internal static string FindWorkspaceRoot(string fileName)
	{
		var directory = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(fileName)) ?? AppDomain.CurrentDomain.BaseDirectory);
		while (directory != null) {
			if (directory.EnumerateFiles("*.slnx").Any() || directory.EnumerateFiles("*.sln").Any() || directory.EnumerateFiles("*.csproj").Any()) return directory.FullName;
			directory = directory.Parent;
		}
		return Path.GetDirectoryName(Path.GetFullPath(fileName)) ?? AppDomain.CurrentDomain.BaseDirectory;
	}
	public override void Run()
	{
		var rid = GetRuntimeIdentifier(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), RuntimeInformation.IsOSPlatform(OSPlatform.OSX), RuntimeInformation.OSArchitecture);
		var root = FindDeployedPayload(AppContext.BaseDirectory, Environment.CurrentDirectory);
		if (root == null) { LoggingService.Info("Razor language service disabled: deployed payload was not found."); return; }
		if (!RazorLanguageServerPayload.TryLoad(root, rid, out var payload, out var reason)) {
			LoggingService.Info("Razor language service disabled: " + reason);
			return;
		}
		var sdk = DotNetSdkService.SelectedSdkRootPath;
		var dotnet = string.IsNullOrWhiteSpace(sdk) ? DotNetSdkService.ResolveStartupSdkForInProcessHosting()?.DotnetExecutablePath : Path.Combine(sdk, "dotnet" + (OperatingSystem.IsWindows() ? ".exe" : string.Empty));
		if (string.IsNullOrWhiteSpace(dotnet) || !File.Exists(dotnet)) { LoggingService.Warn("Razor language service disabled: selected SDK host is unavailable."); return; }
		var bridge = new RazorHtmlBridge();
		bridgeInstance = bridge;
		var registry = SD.GetRequiredService<LanguageServiceRegistry>();
		Func<string, ICSharpCode.SharpDevelop.LanguageServices.ILanguageService> create = fileName => {
			var workspace = FindWorkspaceRoot(fileName);
			var spec = specs.GetOrAdd(workspace, key => RazorLanguageServerLaunch.Create(payload, dotnet, key, Path.Combine(Path.GetTempPath(), "OpenDevelop", "Razor"), bridge));
			var service = LspServiceManager.GetService(fileName, spec);
			services[new Uri(Path.GetFullPath(fileName)).AbsoluteUri] = service;
			return service;
		};
		bridge.SetRazorServiceResolver(fileName => services.TryGetValue(fileName, out var service) ? service : null);
		registration = registry.RegisterExtension(".razor", create);
		var cshtmlRegistration = registry.RegisterExtension(".cshtml", create);
		registration = new CompositeDisposable(registration, cshtmlRegistration);
	}
	internal static string FindDeployedPayload(params string[] starts)
	{
		foreach (var start in starts) {
			for (var directory = new DirectoryInfo(start); directory != null; directory = directory.Parent) {
				var candidate = Path.Combine(directory.FullName, "AddIns", "LanguageServices", "RazorLanguageServer");
				if (File.Exists(Path.Combine(candidate, RazorLanguageServerPayload.ManifestFileName))) return candidate;
			}
		}
		return null;
	}
	RazorHtmlBridge bridgeInstance;
	public void Dispose() { registration?.Dispose(); bridgeInstance?.Dispose(); foreach (var service in services.Values.Distinct()) _ = service.DisposeAsync(); services.Clear(); specs.Clear(); }

	sealed class CompositeDisposable : IDisposable
	{
		readonly IDisposable first, second;
		public CompositeDisposable(IDisposable first, IDisposable second) { this.first = first; this.second = second; }
		public void Dispose() { first.Dispose(); second.Dispose(); }
	}
}
