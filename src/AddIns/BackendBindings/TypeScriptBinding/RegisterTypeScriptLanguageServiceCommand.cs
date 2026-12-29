// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// TypeScript/JavaScript LSP registration, mirroring the F# addin's pattern
// (RegisterFSharpLanguageServiceCommand). This addin owns ALL of its own LSP wiring: it resolves
// the TypeScript 7 (Go) server binary itself (TryFindTypeScriptGoBinary, using the shared
// NpmLanguageServerLocator) and registers its own LspServerLaunchSpecs directly via
// LspServiceManager.RegisterExtension - LspServerRegistry.CreateDefault (Base) does not know
// TypeScript exists at all. Then it binds the same extensions to LspServiceManager.GetService
// on LanguageServiceRegistry so a .ts/.tsx/.js/.jsx document is actually served by the language
// service instead of falling back to lexical-only highlighting.
//
// Lives in its own addin (TypeScriptBinding), not AvalonEdit.AddIn, so a user who doesn't do
// web development can disable/remove TypeScript support without touching the text editor
// itself - the same reasoning FSharpBinding/VBBinding/XamlBinding already follow for their own
// languages.

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Languages;

namespace TypeScriptBinding
{
	[Contribution]
	public sealed class TypeScriptExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.TypeScriptBinding", new Version(1, 0), "LeXtudio", "TypeScript Binding",
				"TypeScript/JavaScript syntax highlighting and LSP language service (TypeScript 7 Go), see doc/technotes/typescript.md"),
			// The Node and browser debug sessions plug into the IDE's debugger and the AspNetCore add-in's CDP client.
			RequiresInProcessHosting = true,
		};

		/// <summary>TypeScript and JavaScript: highlighted, and served by the TypeScript 7 (Go) server once it is found.</summary>
		[Contribution]
		public static FileType Scripts { get; } = new("TypeScript", "TypeScript and JavaScript Files", ".ts", ".tsx", ".js", ".jsx") {
			UsesLanguageServer = true,
		};
	}

	/// <summary>
	/// At startup: plugs the Node and browser debug sessions into F5, and registers the TypeScript 7 (Go) server for
	/// TS/JS when npm installed it (it is never replaced by the old Node-based shim).
	/// </summary>
	[Contribution]
	public sealed class RegisterTypeScriptLanguageServiceCommand : Command
	{
		static readonly System.Diagnostics.TraceSource Log = ExtensionLog.For(typeof(RegisterTypeScriptLanguageServiceCommand).Assembly);

		public override CommandConfiguration CommandConfiguration => new("Register the TypeScript language service") {
			RunAtStartup = true,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			// F5 in a Node/TypeScript folder workspace debugs through this add-in's CDP session.
			ICSharpCode.SharpDevelop.Project.NodeDebug.Starter = ScriptDebugSession.StartAsync;
			ICSharpCode.SharpDevelop.Project.BrowserDebug.Starter = ScriptDebugSession.StartBrowserAsync;
			// Node projects build through their SDK's npm commands: a GUI app started from the Dock has no shell PATH (nvm,
			// Homebrew), so name the Node the IDE found. MSBuild reads the variable as the NodeToolsPath property, in this
			// process's evaluations and in the builds it starts, which inherit it; a value the user set wins.
			string nodeToolsPath = ICSharpCode.SharpDevelop.Project.NodeProjectStart.NodeToolsPathToPublish(
				Environment.GetEnvironmentVariable(ICSharpCode.SharpDevelop.Project.NodeProjectStart.NodeToolsPathName),
				ICSharpCode.SharpDevelop.Project.NodeRuntimeLocator.TryFindNode());
			if (nodeToolsPath != null)
				Environment.SetEnvironmentVariable(ICSharpCode.SharpDevelop.Project.NodeProjectStart.NodeToolsPathName, nodeToolsPath);
			NodeProjects.RegisterFileList();
			var tsGo = TryFindTypeScriptGoBinary();
			if (tsGo == null) {
				Log.Info("TypeScript: the TypeScript 7 (Go) server was not found (set OD_TSGO_BIN or run npm install -g typescript); TS/JS files are highlighted only.");
				return;
			}
			var languages = Extensibility.Languages();
			await languages.RegisterLanguageServerAsync(new LanguageServerRegistration("typescript", new[] { ".ts", ".tsx" }, tsGo, new[] { "--lsp", "--stdio" }), cancellationToken);
			await languages.RegisterLanguageServerAsync(new LanguageServerRegistration("javascript", new[] { ".js", ".jsx" }, tsGo, new[] { "--lsp", "--stdio" }), cancellationToken);
			Log.Debug("TypeScript: registered the TS/JS language server (" + tsGo + ").");
		}

		/// <summary>
		/// Locates the TypeScript 7 (Go) LSP executable that npm installed globally: lib/tsc of
		/// @typescript/typescript-&lt;platform&gt;, which the package typescript brings from version 7 on
		/// (an older one is a script and has no server), or lib/tsgo of @typescript/native-preview. It
		/// is a native program, not a node shim, so Process.Start can run it. Overridable via the
		/// OD_TSGO_BIN environment variable. Returns null when npm has never installed it - the caller
		/// then leaves the TS/JS extensions unregistered rather than falling back to the old
		/// Node-based typescript-language-server shim.
		/// </summary>
		static string TryFindTypeScriptGoBinary()
		{
			var envBin = Environment.GetEnvironmentVariable("OD_TSGO_BIN");
			if (!string.IsNullOrEmpty(envBin) && File.Exists(envBin))
				return envBin;
			return NpmLanguageServerLocator.TryFindNativeBinary(NpmLanguageServerLocator.NpmGlobalRoots(),
				("typescript", "tsc"), ("@typescript", "tsgo"), ("@typescript", "tsc"));
		}
	}
}
