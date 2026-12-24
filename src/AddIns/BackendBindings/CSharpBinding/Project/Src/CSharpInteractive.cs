using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project.Sdk;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace CSharpBinding
{
	/// <summary>C# Interactive: OpenDevelop.CSharpInteractive in the Terminal pad.</summary>
	public sealed class CSharpInteractive : InteractiveShell
	{
		/// <summary>A terminal keeps no more than about 1000 characters of a line until the program reads it.</summary>
		const int LongestTypedEntry = 500;

		/// <summary>Tells OpenDevelop.CSharpInteractive that the rest is the path of a file with the entry.</summary>
		const char FileEntry = '\u2028';

		public static CSharpInteractive Instance { get; } = new();

		public override string Name => "C# Interactive";

		/// <summary>
		/// The program, and the folder where it finds Roslyn. It runs on the .NET of the selected SDK, as <c>dotnet fsi</c> does: by its own
		/// configuration it would run on the oldest .NET that is installed beside that SDK.
		/// </summary>
		protected override IReadOnlyList<string> Arguments => [
			.. RuntimeOf(DotNetSdkService.ResolveEffectiveSdk()),
			Path.Combine(Path.GetDirectoryName(typeof(CSharpInteractive).Assembly.Location), "Interactive", "OpenDevelop.CSharpInteractive.dll"),
			Path.GetDirectoryName(Assembly.Load("Microsoft.CodeAnalysis").Location),
		];

		static IReadOnlyList<string> RuntimeOf(DotNetSdkInfo sdk)
		{
			if (sdk?.HighestSdkVersion == null)
				return [];
			string configuration = Path.Combine(sdk.RootPath, "sdk", sdk.HighestSdkVersion, "dotnet.runtimeconfig.json");
			return File.Exists(configuration) ? ["exec", "--runtimeconfig", configuration] : [];
		}

		/// <summary>Typed, several lines would run as soon as the first of them are complete.</summary>
		protected override string ToEntry(string code)
		{
			if (code.Length <= LongestTypedEntry && !code.Contains('\n') && !code.Contains('\t'))
				return code;
			string file = Path.Combine(Path.GetTempPath(), "opendevelop-" + Guid.NewGuid().ToString("N") + ".csx");
			File.WriteAllText(file, code);
			return FileEntry + file;
		}
	}

	/// <summary>View &gt; C# Interactive.</summary>
	[Contribution]
	public sealed class ShowCSharpInteractiveCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("C# Interactive") {
			Placements = [CommandPlacement.KnownPlacements.ViewMenu],
			InsertBefore = "ViewItemsSeparator",
			Icon = "C#.ProjectIcon",
			Order = 19,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => CSharpInteractive.Instance.ShowAsync().FireAndForget());
	}

	/// <summary>Runs the selection, or the caret's line, of a C# file in C# Interactive.</summary>
	[Contribution]
	public sealed class SendToCSharpInteractiveCommand : Command
	{
		static readonly ActivationConstraint CSharpFile = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"(?i)\.(cs|csx)$");

		public override CommandConfiguration CommandConfiguration => new("${res:Edit.SendToCSharpInteractive}") {
			Placements = [CommandPlacement.KnownPlacements.EditMenu, CommandPlacement.KnownPlacements.EditorContextMenu],
			Shortcut = new CommandShortcut(ModifierKey.Alt, "Enter"),
			VisibleWhen = CSharpFile,
			EnabledWhen = CSharpFile,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				if (SD.GetActiveViewContentService<ITextEditor>() is { } editor)
					CSharpInteractive.Instance.ExecuteAsync(editor).FireAndForget();
			});
	}
}
