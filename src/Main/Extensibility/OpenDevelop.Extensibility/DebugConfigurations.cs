using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Extensibility.Shell
{
	/// <summary>The launch.json configuration types (<c>"type"</c>) a <see cref="DebugConfigurationProvider"/> debugs.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class DebugConfigurationProviderConfiguration
	{
		/// <param name="types">The values of <c>"type"</c>, such as <c>firefox</c>, compared exactly as VS Code does.</param>
		public DebugConfigurationProviderConfiguration(params string[] types)
		{
			if (types == null || types.Length == 0 || types.Any(t => string.IsNullOrWhiteSpace(t) || t.IndexOf(';') >= 0))
				throw new ArgumentException("A debug configuration provider needs the configuration types it debugs.", nameof(types));
			Types = types.ToArray();
		}

		public System.Collections.Generic.IReadOnlyList<string> Types { get; }
	}

	/// <summary>A launch.json configuration the user started with F5.</summary>
	/// <param name="WorkspaceFolder">The folder workspace's full path (<c>${workspaceFolder}</c>).</param>
	/// <param name="Name">The configuration's <c>name</c>.</param>
	/// <param name="Type">Its <c>type</c>, one of the provider's.</param>
	/// <param name="Request">Its <c>request</c>, such as <c>launch</c> or <c>attach</c>; null when missing.</param>
	/// <param name="Configuration">
	/// The whole configuration as a JSON object, with the variables of VS Code the IDE knows (<c>${workspaceFolder}</c>,
	/// <c>${workspaceFolderBasename}</c>, <c>${env:NAME}</c>, <c>${/}</c>) expanded in every string.
	/// </param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record DebugConfigurationContext(string WorkspaceFolder, string Name, string Type, string? Request, string Configuration);

	/// <summary>
	/// Debugs the launch.json configurations of some types when the user presses F5 in a folder workspace, like a VS Code
	/// extension's <c>debuggers</c> contribution. The IDE reads launch.json, picks the configuration and checks the workspace
	/// is trusted to run programs; the provider usually starts a debug adapter with
	/// <see cref="ShellExtensibility.StartDebugAdapterAsync"/>.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public abstract class DebugConfigurationProvider : ExtensionPart
	{
		public abstract DebugConfigurationProviderConfiguration DebugConfigurationProviderConfiguration { get; }

		/// <summary>
		/// Starts debugging the configuration; completes when the session was started, not when it ends. An exception is shown
		/// to the user as the reason why nothing was started.
		/// </summary>
		public abstract Task LaunchAsync(DebugConfigurationContext context, CancellationToken cancellationToken);
	}
}
