// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Projects;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;

namespace TypeScriptBinding
{
	/// <summary>
	/// Node projects (<c>.nodeproj</c> with <c>Sdk="OpenDevelop.Node.Sdk"</c>): a package.json folder built with npm, pnpm, yarn
	/// or bun, in a solution next to .NET projects. They load as plain MSBuild projects whose SDK, shipped in this add-in's
	/// <c>Sdks</c> folder (from the opendevelop-node-sdk repository), gives their items, Build and Clean; F5 is
	/// <see cref="NodeProjectLauncher"/>. See doc/technotes/nodeproj-sdk.md.
	/// </summary>
	public static class NodeProjects
	{
		[Contribution]
		public static ProjectLanguage Language { get; } = new("Node", "Node project files", NodeProjectStart.ProjectTypeGuid, ".nodeproj",
			".js", ".mjs", ".cjs", ".jsx", ".ts", ".mts", ".cts", ".tsx") {
			// Visual Studio's Node.js project glyph (Resources/VS2026/NodejsProject).
			ProjectIcon = "Icons.16x16.NodejsProject",
		};

		static IDisposable fileListRegistration;

		/// <summary>Shows every file of a Node project in the Projects pad; called once at startup.</summary>
		internal static void RegisterFileList() => fileListRegistration ??= ProjectFileNestingProviderRegistry.Register(new NodeProjectFileList());
	}

	/// <summary>
	/// The Projects pad lists only the file kinds it knows (.cs, .json, .md, ...) unless a provider admits others. A Node
	/// project's items are already the files that belong to it - the SDK leaves out node_modules, the build output, obj and
	/// tool folders - so every one of them is shown, nothing nested.
	/// </summary>
	sealed class NodeProjectFileList : IProjectFileNestingProvider
	{
		public bool AppliesToProject(string projectFilePath)
			=> string.Equals(Path.GetExtension(projectFilePath), NodeProjects.Language.ProjectFileExtension, StringComparison.OrdinalIgnoreCase);

		public bool IsSupportedProjectItem(string projectFilePath, string physicalPath) => true;

		public string GetParentDisplayPath(string projectFilePath, string displayPath, IReadOnlySet<string> projectDisplayPaths) => null;
	}

	/// <summary>
	/// F5 on a Node project debugs what can be debugged (launch.json, the "main" file or a plain node script); otherwise, and on
	/// Ctrl+F5, its StartupCommand runs in the integrated terminal.
	/// </summary>
	[Contribution]
	public sealed class NodeProjectLauncher : ProjectLauncher
	{
		public override ProjectLauncherConfiguration ProjectLauncherConfiguration => new(NodeProjectStart.SdkName);

		public override async Task<bool> LaunchAsync(ProjectLaunchContext context, CancellationToken cancellationToken)
		{
			var shell = Extensibility.Shell();
			if (!WorkspaceTrust.IsAllowed(TrustCapability.RunProgram)) {
				await shell.ShowPromptAsync(WorkspaceTrust.DescribeDenial(TrustCapability.RunProgram), PromptOptions.OK, cancellationToken);
				return true;
			}
			var properties = await Extensibility.Workspaces().GetProjectPropertiesAsync(context.ProjectPath,
				new[] { "StartupCommand", NodeProjectStart.NodeToolsPathName }, cancellationToken);
			string Get(string name) => properties.TryGetValue(name, out string value) ? value : null;
			string folder = Path.GetDirectoryName(Path.GetFullPath(context.ProjectPath));
			IReadOnlyList<LaunchConfiguration> configurations = Array.Empty<LaunchConfiguration>();
			if (context.Debug) {
				configurations = LaunchConfigurations.Load(folder, out string launchError);
				if (launchError != null)
					OutputChannel.Write("Build", launchError);
			}
			string node = NodeRuntimeLocator.TryFindNode();
			var plan = NodeProjectStart.Plan(folder, Get("StartupCommand"), Get(NodeProjectStart.NodeToolsPathName), context.Debug,
				configurations, NodeProject.Load(folder), NodeDebug.Starter != null, BrowserDebug.Starter != null, node, OperatingSystem.IsWindows());
			switch (plan.Kind) {
				case NodeProjectStartKind.DebugBrowser:
					await BrowserDebug.Starter(plan.Browser, folder);
					return true;
				case NodeProjectStartKind.DebugNode:
					await NodeDebug.Starter(plan.Debug);
					return true;
				case NodeProjectStartKind.Terminal:
					if (plan.Message != null)
						OutputChannel.Write("Build", plan.Message);
					var command = plan.Terminal;
					await shell.OpenTerminalAsync(new TerminalRequest(command.Executable, command.Arguments, command.WorkingDirectory, command.Title,
						SessionKey: "nodeproj:" + context.ProjectPath) {
						Environment = command.Environment.Count == 0 ? null : command.Environment,
					}, cancellationToken);
					return true;
				default:
					await shell.ShowPromptAsync(plan.Message, PromptOptions.OK, cancellationToken);
					return true;
			}
		}
	}
}
