using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Debugging
{
	/// <summary>A debugger of some launch.json configuration types: built into the IDE, or an extension's (<see cref="ExtensionDebugConfigurationProvider"/>).</summary>
	public interface IDebugConfigurationProvider
	{
		/// <summary>Whether it debugs <paramref name="configuration"/>, as far as the entry itself says.</summary>
		bool CanDebug(LaunchConfiguration configuration);

		/// <summary>Starts debugging; completes when the session was started.</summary>
		Task StartAsync(LaunchConfiguration configuration, string root);
	}

	/// <summary>
	/// F5 of a folder workspace with a <c>.vscode/launch.json</c>: the debugger picks the configuration (the selected one, else
	/// the first one a provider debugs) and has its provider start it. Node (<c>node</c>) and Chrome/Edge pages
	/// (<c>chrome</c>, <c>msedge</c>) are built in; extensions add other types with a
	/// <c>DebugConfigurationProvider</c> contribution.
	/// </summary>
	public static class LaunchJsonDebugging
	{
		/// <summary>The providers of the IDE and its extensions; built-in ones first, so an extension cannot take a built-in type.</summary>
		public static IReadOnlyList<IDebugConfigurationProvider> Providers()
			=> BuiltIn.Concat(ExtensionDebugConfigurationProvider.All()).ToArray();

		static readonly IDebugConfigurationProvider[] BuiltIn = { new NodeProvider(), new BrowserProvider() };

		/// <summary>The provider that debugs <paramref name="configuration"/>; null when none does.</summary>
		public static IDebugConfigurationProvider Find(LaunchConfiguration configuration, IEnumerable<IDebugConfigurationProvider> providers)
			=> configuration == null ? null : providers.FirstOrDefault(p => p.CanDebug(configuration));

		/// <summary>The configuration F5 debugs in <paramref name="configurations"/>, and its provider; nulls when no provider debugs any of them.</summary>
		public static (LaunchConfiguration Configuration, IDebugConfigurationProvider Provider) Choose(
			IReadOnlyList<LaunchConfiguration> configurations, IReadOnlyList<IDebugConfigurationProvider> providers)
		{
			var chosen = LaunchConfigurations.Choose(configurations, c => Find(c, providers) != null);
			return (chosen, Find(chosen, providers));
		}

		/// <summary>
		/// Debugs the launch.json configuration of <paramref name="root"/> F5 should start. False when the folder has no
		/// configuration a provider debugs, so F5 falls back to the folder's own start; true once it was handled, including when
		/// the workspace is not trusted to run programs (the user is told why).
		/// </summary>
		public static bool TryStart(string root)
		{
			var configurations = LaunchConfigurations.Load(root, out string error);
			if (error != null)
				OutputChannel.Write("Build", error);
			if (configurations.Count == 0)
				return false;
			var (configuration, provider) = Choose(configurations, Providers());
			if (provider == null) {
				string types = string.Join(", ", configurations.Select(c => c.Type ?? "(none)").Distinct());
				OutputChannel.Write("Build", "launch.json has no configuration the IDE can debug (types: " + types + "); an add-in can add a debugger for a type.");
				return false;
			}
			if (!WorkspaceTrust.Demand(TrustCapability.RunProgram)) {
				SD.MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.RunProgram));
				return true;
			}
			OutputChannel.ShowBuild();
			StartAndReportAsync(provider, configuration, root).FireAndForget();
			return true;
		}

		static async Task StartAndReportAsync(IDebugConfigurationProvider provider, LaunchConfiguration configuration, string root)
		{
			try {
				await provider.StartAsync(configuration, root).ConfigureAwait(false);
			} catch (Exception ex) {
				LoggingService.Warn("Could not debug '" + configuration.Name + "'.", ex);
				SD.MainThread.InvokeAsync(() => SD.MessageService.ShowErrorFormatted("${res:FileBasedApp.DebugError}",
					configuration.Name, Extensibility.ExtensionCustomTool.GetFailureMessage(ex))).FireAndForget();
			}
		}

		// "node": the program under the inspector, with the TypeScript add-in's Node debugger.
		sealed class NodeProvider : IDebugConfigurationProvider
		{
			public bool CanDebug(LaunchConfiguration c) => c.IsNode && c.IsLaunch && !string.IsNullOrEmpty(c.Program) && NodeDebug.Starter != null;

			public Task StartAsync(LaunchConfiguration c, string root)
			{
				var request = NodeScriptRunner.CreateLaunchRequest(root, c)
					?? throw new InvalidOperationException("Node was not found. Put it on PATH or set OD_NODE_BIN.");
				return NodeDebug.Starter(request);
			}
		}

		// "chrome" and "msedge": the page in an isolated Chromium-family browser, over the Chrome DevTools Protocol.
		sealed class BrowserProvider : IDebugConfigurationProvider
		{
			public bool CanDebug(LaunchConfiguration c) => c.IsBrowser && c.IsLaunch && (!string.IsNullOrEmpty(c.Url) || !string.IsNullOrEmpty(c.File))
				&& BrowserDebug.Starter != null;

			public Task StartAsync(LaunchConfiguration c, string root) => BrowserDebug.Starter(c, root);
		}
	}

	/// <summary>An extension's <see cref="OpenDevelop.Extensibility.Shell.DebugConfigurationProvider"/>, which may run in the extension's own process.</summary>
	public sealed class ExtensionDebugConfigurationProvider : IDebugConfigurationProvider
	{
		/// <summary>The AddIn tree path of the DebugConfigurationProvider codons.</summary>
		public const string AddInPath = "/SharpDevelop/Workbench/DebugConfigurationProviders";

		/// <summary>Has a provider debug a configuration; installed at startup next to the project launcher factory.</summary>
		public static Func<Type, OpenDevelop.Extensibility.Shell.DebugConfigurationContext, CancellationToken, Task> LaunchFactory { get; set; }

		readonly Func<Type> findType;
		readonly string[] types;

		public ExtensionDebugConfigurationProvider(Func<Type> findType, string types)
		{
			this.findType = findType ?? throw new ArgumentNullException(nameof(findType));
			this.types = (types ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries);
		}

		/// <summary>The configuration types it debugs.</summary>
		public IReadOnlyList<string> Types => types;

		/// <summary>The extensions' providers.</summary>
		public static IReadOnlyList<ExtensionDebugConfigurationProvider> All()
			=> AddInTree.BuildItems<ExtensionDebugConfigurationProvider>(AddInPath, null, false);

		// The type decides alone, as in VS Code: the request and the other properties are the provider's to check.
		public bool CanDebug(LaunchConfiguration configuration) => configuration.Type != null && types.Contains(configuration.Type, StringComparer.Ordinal);

		public Task StartAsync(LaunchConfiguration configuration, string root)
		{
			var factory = LaunchFactory ?? throw new InvalidOperationException("The IDE cannot run extensions' debuggers.");
			return factory(findType(), CreateContext(configuration, root), CancellationToken.None);
		}

		/// <summary>What the provider is given: the whole entry, its variables expanded.</summary>
		public static OpenDevelop.Extensibility.Shell.DebugConfigurationContext CreateContext(LaunchConfiguration configuration, string root)
		{
			string folder = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root));
			return new(folder, configuration.Name, configuration.Type, configuration.Request,
				LaunchConfigurations.ExpandJson(configuration.Json ?? "{}", folder));
		}
	}

	/// <summary>Creates the IDE's view of an extension's debug configuration provider.</summary>
	/// <attribute name="class" use="required">Name of the DebugConfigurationProvider class.</attribute>
	/// <attribute name="types" use="required">Semicolon-separated launch.json configuration types it debugs.</attribute>
	/// <usage>Only in /SharpDevelop/Workbench/DebugConfigurationProviders</usage>
	/// <returns>An ExtensionDebugConfigurationProvider.</returns>
#pragma warning disable OD0001 // The IDE's own codon, written by the manifest generator.
	public sealed class DebugConfigurationProviderDoozer : IDoozer
#pragma warning restore OD0001
	{
		public bool HandleConditions => false;

		public object BuildItem(BuildItemArgs args)
		{
			Codon codon = args.Codon;
			return new ExtensionDebugConfigurationProvider(
				() => codon.AddIn.FindType(codon["class"]) ?? throw new InvalidOperationException("Cannot find the class of debug configuration provider " + codon.Id),
				codon.Properties["types"]);
		}
	}
}
