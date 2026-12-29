#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Languages;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>
/// Serves .razor and .cshtml from the Razor language server through the new API's language servers, run by the .NET SDK
/// chosen in Options. Its HTML parts go to the HTML language server through <see cref="RazorHtmlBridge"/>.
/// </summary>
public static class RegisterRazorLanguageServiceCommand
{
	static readonly System.Diagnostics.TraceSource Log = ExtensionLog.For(typeof(RegisterRazorLanguageServiceCommand).Assembly);
	static RazorHtmlBridge? bridgeInstance;
	static IDisposable? htmlNotifications;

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

	public static async Task RegisterAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
	{
		var rid = GetRuntimeIdentifier(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), RuntimeInformation.IsOSPlatform(OSPlatform.OSX), RuntimeInformation.OSArchitecture);
		var root = FindDeployedPayload(AppContext.BaseDirectory, Environment.CurrentDirectory);
		if (root == null) { Log.Info("Razor language service disabled: deployed payload was not found."); return; }
		if (!RazorLanguageServerPayload.TryLoad(root, rid, out var payload, out var reason)) {
			Log.Info("Razor language service disabled: " + reason);
			return;
		}
		DotNetSdkSnapshot? sdk = await extensibility.Workspaces().GetDotNetSdkAsync(cancellationToken).ConfigureAwait(false);
		if (sdk == null || !File.Exists(sdk.DotNetPath)) { Log.Warn("Razor language service disabled: selected SDK host is unavailable."); return; }

		var languages = extensibility.Languages();
		var html = new RazorHtmlBridge.ExtensibilityHtmlLanguageService(languages);
		var bridge = new RazorHtmlBridge(_ => html);
		bridge.SetRazorDiagnosticsSink((uri, diagnostics) => {
			string path = new Uri(uri).LocalPath;
			languages.SetServerDiagnosticsAsync(path, diagnostics?.GetRawText(), CancellationToken.None)
				.ContinueWith(t => Log.Warn("Razor: could not show the HTML diagnostics of " + path, t.Exception!.GetBaseException()),
					CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
		});
		bridgeInstance?.Dispose();
		htmlNotifications?.Dispose();
		bridgeInstance = bridge;
		// The projections are .__razor.html documents of the HTML server.
		htmlNotifications = await languages.SubscribeServerNotificationsAsync(".html", bridge.OnHtmlServerNotification, cancellationToken).ConfigureAwait(false);
		var (registration, client) = RazorLanguageServerLaunch.Create(payload, sdk.DotNetPath, Path.Combine(ICSharpCode.SharpDevelop.Util.UserTempFolder.Location, "OpenDevelop", "Razor"), bridge);
		await languages.RegisterLanguageServerAsync(registration, client, cancellationToken).ConfigureAwait(false);
	}

	internal static string? FindDeployedPayload(params string[] starts)
	{
		foreach (var start in starts) {
			for (var directory = new DirectoryInfo(start); directory != null; directory = directory.Parent) {
				var candidate = Path.Combine(directory.FullName, "AddIns", "LanguageServices", "RazorLanguageServer");
				if (File.Exists(Path.Combine(candidate, RazorLanguageServerPayload.ManifestFileName))) return candidate;
			}
		}
		return null;
	}
}
