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

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("OpenDevelop.Base.Tests,PublicKey=002400000480000094000000060200000024000052534131000400000100010063d5db5957250f41969c79e88cbd8806165ca7d96d468a9d60f11704a8b0698684b5acc16fc82e6cede459e1d6ed7384b044c47a67d68bae1e08182473168e2ad92c6fabe32b9217ea59d05bb9a101318aeec9f767991d2ae8d987b60c591b6020d2816c395db7f3045a1c77c2b074c508c2b4f25dcd969688da94ebc83f5f9b")]

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// Opens an assembly as a project to read, one C# file per type, beside the open solution or without one.
	/// </summary>
	[Contribution]
	public sealed class AssemblyProjectsExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("OpenDevelop.AssemblyProjects", new Version(1, 0), "LeXtudio Inc.", "Decompiler",
				"Opens a .NET assembly as a read-only project with one C# file per type."),
			RequiresInProcessHosting = true,
		};

		[Contribution]
		public static FileType Assemblies { get; } = new("OpenDevelop.Assemblies", "${res:AssemblyProjects.Assemblies}", ".dll", ".exe", ".winmd");

		[Contribution]
		public static FileType Packages { get; } = new("OpenDevelop.NuGetPackages", "${res:AssemblyProjects.Packages}", NuGetPackage.Extension);

		/// <summary>Symbols for modules without any, so that the debugger steps and stops in their decompiled code.</summary>
		[Contribution]
		public static HostContribution SymbolProvider { get; } = HostContribution.Service(typeof(DecompiledSymbolProvider), HostService.DecompiledSymbolProvider);

		/// <summary>Code of a stack frame, and Go To Definition of a symbol, when there is no source.</summary>
		[Contribution]
		public static HostContribution CodeNavigator { get; } = HostContribution.Service(typeof(DecompiledCodeNavigator), HostService.DecompiledSourceNavigator);

#pragma warning disable OD0001 // Not an editor: the assembly opens in the Projects pad.
		[Contribution]
		public static HostContribution AssemblyView { get; } = HostContribution.DisplayBinding(typeof(AssemblyProjectDisplayBinding),
			@"\.(dll|exe|winmd|nupkg)$", secondary: false, "Assembly as a project");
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
			OpenAssemblies.SetExtensibility(Extensibility);
			await SD.MainThread.InvokeAsync(() => {
				// A decompiled file is opened without its assembly by the debugger, a bookmark, a breakpoint or the documents of the last session. Only when it
				// is opened: the user may close the assembly and keep a tab.
				SD.Workbench.ViewOpened += (_, e) => OpenAssemblyOf(e.Content);
				foreach (var view in SD.Workbench.ViewContentCollection)
					OpenAssemblyOf(view);
				DecompilerOptions.Changed += OpenAssemblies.ReloadWithNewOptions;
			});
			OpenAssemblies.RestoreAsync().FireAndForget();
		}

		static void OpenAssemblyOf(IViewContent view)
		{
			if (view.PrimaryFileName is { } fileName)
				OpenAssemblies.OpenAssemblyOfAsync(fileName).FireAndForget();
		}
	}

	public sealed class AssemblyProjectDisplayBinding : IDisplayBinding
	{
		/// <summary>Only packages, managed assemblies and programs with their assemblies inside.</summary>
		public bool IsPreferredBindingForFile(FileName fileName) => NuGetPackage.IsPackage(fileName) || OpenAssemblies.IsAssembly(fileName) || IsBundle(fileName);
		/// <summary>Also a native library or a damaged assembly, to say that it is none.</summary>
		public bool CanCreateContentForFile(FileName fileName) => true;
		static bool IsBundle(FileName fileName) => fileName.HasExtension(".exe") && SingleFileApp.IsBundle(fileName);
		public double AutoDetectFileContent(FileName fileName, Stream fileContent, string detectedMimeType) => IsPreferredBindingForFile(fileName) ? 1 : 0.05; // more than the text editor for what is no text, less than an editor for any file, such as the hex editor

		public IViewContent CreateContentForFile(OpenedFile file)
		{
			// The assembly opens in the Projects pad, not in a tab; the caller accepts null.
			if (!IsPreferredBindingForFile(file.FileName)) {
				OpenAssemblies.ShowNoAssembliesAsync(file.FileName).FireAndForget();
				return null!;
			}
			(NuGetPackage.IsPackage(file.FileName) ? OpenAssemblies.OpenPackageAsync(file.FileName)
				: IsBundle(file.FileName) ? OpenAssemblies.OpenModuleAsync(file.FileName, remember: true)
				: OpenAssemblies.OpenAsync(file.FileName, remember: true)).FireAndForget();
			return null!;
		}
	}
}
