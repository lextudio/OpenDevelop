using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Projects;

namespace CSharpBinding
{
	/// <summary>
	/// C# projects and source files, written against OpenDevelop.Extensibility. It runs in the IDE's process: its project
	/// binding loads .csproj files, and the IDE's Roslyn workspace serves .cs files. The WinForms designer for .cs files
	/// belongs to the Forms Designer add-in.
	/// </summary>
	[Contribution]
	public sealed class CSharpExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.CSharpBinding", new Version(1, 0), "Mike Krueger", "C# Binding", "Backend binding for C#"),
			RequiresInProcessHosting = true,
		};

		/// <summary>C# source: highlighting, and the Roslyn parser, completion and code actions.</summary>
		[Contribution]
		public static FileType CSharpSource { get; } = new("CSharpBinding.CSharp", "C#", ".cs") {
			MimeType = "text/plain",
			Icon = "C#.FileIcon",
			SyntaxHighlighting = new("C#", "CSharpBinding.Resources.CSharp-Semantic.xshd"),
			UsesRoslyn = true,
		};

		[Contribution]
		public static ProjectLanguage CSharpProjects { get; } = new("C#", "${res:SharpDevelop.FileFilter.CSharpPrjFiles}",
			new Guid("FAE04EC0-301F-11D3-BF4B-00C04F79EFBC"), ".csproj", typeof(CSharpProjectBinding), ".cs") {
			ProjectIcon = "C#.ProjectIcon",
			CompileTaskNames = ["csc"],
			OptionsTabs = [
				new(typeof(ApplicationSettings), "${res:Dialog.ProjectOptions.ApplicationSettings}"),
				new(typeof(ReferencePaths), "${res:Dialog.ProjectOptions.ReferencePaths}"),
				new(typeof(Signing), "${res:Dialog.ProjectOptions.Signing}"),
				new(typeof(BuildEvents), "${res:Dialog.ProjectOptions.BuildEvents}"),
				new(typeof(DebugOptions), "${res:Dialog.ProjectOptions.DebugOptions}"),
			],
			// The data/templates C# templates name this subcategory; list it first.
			TemplateSubcategories = [new("${res:Templates.File.Categories.WindowsApplications}", 10)],
			TemplateLanguages = ["C#", "C#v3.5", "CSharp"],
			TemplateOutputExtensions = [".cs"],
			TemplateSyntaxHighlighting = "C#",
		};

		[Contribution]
		public static HostContribution LanguageBinding { get; } = HostContribution.LanguageBinding(typeof(CSharpLanguageBinding), ".cs");
	}

	/// <summary>Registers the C# language service and the "open" lens providers.</summary>
	[Contribution]
	public sealed class CSharpStartupCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load the C# Binding") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				new RegisterCSharpLanguageServiceCommand().Run();
				new RegisterCSharpOpenLensProvidersCommand().Run();
			});
	}
}
