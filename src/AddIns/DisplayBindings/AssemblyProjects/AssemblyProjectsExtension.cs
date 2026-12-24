#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// Opens an assembly as a project to read, one C# file per type, beside the open solution or without one.
	/// </summary>
	[Contribution]
	public sealed class AssemblyProjectsExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("OpenDevelop.AssemblyProjects", new Version(1, 0), "LeXtudio Inc.", "Assemblies as projects",
				"Opens a .NET assembly as a read-only project with one C# file per type (experimental)."),
			RequiresInProcessHosting = true,
		};

		[Contribution]
		public static FileType Assemblies { get; } = new("OpenDevelop.Assemblies", ".NET assemblies", ".dll", ".exe", ".winmd");

		/// <summary>Code of a stack frame, and Go To Definition of a symbol, when there is no source.</summary>
		[Contribution]
		public static HostContribution CodeNavigator { get; } = HostContribution.Service(typeof(DecompiledCodeNavigator), HostService.DecompiledSourceNavigator);

#pragma warning disable OD0001 // Not an editor: the assembly opens in the Projects pad.
		[Contribution]
		public static HostContribution AssemblyView { get; } = HostContribution.DisplayBinding(typeof(AssemblyProjectDisplayBinding),
			@"\.(dll|exe|winmd)$", secondary: false, "Assembly as a project");
#pragma warning restore OD0001
	}

	/// <summary>
	/// Makes the assembly loaded at startup, as DevFlow looks for od.assembly-project.* only in loaded assemblies, and hands the
	/// extension's services to the display binding, which the IDE creates.
	/// </summary>
	[Contribution]
	public sealed class AssemblyProjectsStartupCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load assembly projects") { RunAtStartup = true };

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			OpenAssemblies.Extensibility = Extensibility;
			await SD.MainThread.InvokeAsync(() => {
				// A decompiled file is opened without its assembly by the debugger, a bookmark, a breakpoint or the documents of the last session. Only when it
				// is opened: the user may close the assembly and keep a tab.
				SD.Workbench.ViewOpened += (_, e) => OpenAssemblyOf(e.Content);
				foreach (var view in SD.Workbench.ViewContentCollection)
					OpenAssemblyOf(view);
			});
		}

		static void OpenAssemblyOf(IViewContent view)
		{
			if (view.PrimaryFileName is { } fileName)
				OpenAssemblies.OpenAssemblyOfAsync(fileName).FireAndForget();
		}
	}

	public sealed class AssemblyProjectDisplayBinding : IDisplayBinding
	{
		public bool IsPreferredBindingForFile(FileName fileName) => CanCreateContentForFile(fileName);
		/// <summary>Only managed assemblies: a native library is left to the other bindings.</summary>
		public bool CanCreateContentForFile(FileName fileName) => OpenAssemblies.IsAssembly(fileName);
		public double AutoDetectFileContent(FileName fileName, Stream fileContent, string detectedMimeType) => CanCreateContentForFile(fileName) ? 1 : 0;

		public IViewContent CreateContentForFile(OpenedFile file)
		{
			// The assembly opens in the Projects pad, not in a tab; the caller accepts null.
			OpenAssemblies.OpenAsync(file.FileName).FireAndForget();
			return null!;
		}
	}
}
