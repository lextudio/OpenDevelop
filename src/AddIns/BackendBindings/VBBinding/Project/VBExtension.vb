Imports System.Threading
Imports System.Threading.Tasks
Imports ICSharpCode.SharpDevelop
Imports ICSharpCode.SharpDevelop.Gui.OptionPanels
Imports OpenDevelop.Extensibility
Imports OpenDevelop.Extensibility.Commands
Imports OpenDevelop.Extensibility.Documents
Imports OpenDevelop.Extensibility.Projects

''' <summary>
''' Visual Basic projects and source files, written against OpenDevelop.Extensibility. It runs in the IDE's process: its
''' project binding loads .vbproj files, and the IDE's Roslyn workspace serves .vb files. The WinForms designer for .vb
''' files belongs to the Forms Designer add-in.
''' </summary>
<Contribution>
Public NotInheritable Class VBExtension
	Inherits Extension

	Public Overrides ReadOnly Property ExtensionConfiguration As ExtensionConfiguration
		Get
			Return New ExtensionConfiguration() With {
				.Metadata = New ExtensionMetadata("ICSharpCode.VBBinding", New Version(1, 0), "Siegfried Pammer", "VB Binding", "Backend binding for VB"),
				.RequiresInProcessHosting = True
			}
		End Get
	End Property

	''' <summary>VB source: AvalonEdit's built-in VB highlighting, and the Roslyn parser, completion and code actions.</summary>
	<Contribution>
	Public Shared ReadOnly Property VisualBasicSource As FileType = New FileType("ICSharpCode.VBBinding.VB", "VB", ".vb") With {
		.MimeType = "text/plain",
		.Icon = "VB.FileIcon",
		.UsesRoslyn = True
	}

	<Contribution>
	Public Shared ReadOnly Property VisualBasicProjects As ProjectLanguage = New ProjectLanguage("VB", "${res:SharpDevelop.FileFilter.VBNetPrjFiles}",
		New Guid("F184B08F-C81C-45F6-A57F-5ABD9991F28F"), ".vbproj", GetType(VBProjectBinding), ".vb") With {
		.ProjectIcon = "VB.ProjectIcon",
		.CompileTaskNames = New String() {"vbc"},
		.OptionsTabs = New ProjectOptionsTab() {
			New ProjectOptionsTab(GetType(ApplicationSettings), "${res:Dialog.ProjectOptions.ApplicationSettings}"),
			New ProjectOptionsTab(GetType(ReferencePaths), "${res:Dialog.ProjectOptions.ReferencePaths}"),
			New ProjectOptionsTab(GetType(Signing), "${res:Dialog.ProjectOptions.Signing}"),
			New ProjectOptionsTab(GetType(BuildEvents), "${res:Dialog.ProjectOptions.BuildEvents}"),
			New ProjectOptionsTab(GetType(OptionPanels.BuildOptions), "${res:Dialog.ProjectOptions.BuildOptions}"),
			New ProjectOptionsTab(GetType(DebugOptions), "${res:Dialog.ProjectOptions.DebugOptions}")
		},
		.TemplateLanguages = New String() {"VB", "VBv3.5", "VisualBasic"},
		.TemplateOutputExtensions = New String() {".vb"},
		.TemplateSyntaxHighlighting = "VB"
	}

	''' <summary>Fixes the encoding of vbc's messages while it runs.</summary>
	<Contribution>
	Public Shared ReadOnly Property EncodingFixingLogger As HostContribution = HostContribution.MSBuildLoggerFilter(GetType(VbcEncodingFixingLogger), "vbc")
End Class

''' <summary>Registers the VB language service and the "open" lens providers.</summary>
<Contribution>
Public NotInheritable Class VBStartupCommand
	Inherits Command

	Public Overrides ReadOnly Property CommandConfiguration As CommandConfiguration
		Get
			Return New CommandConfiguration("Load the VB Binding") With {.RunAtStartup = True}
		End Get
	End Property

	Public Overrides Function ExecuteCommandAsync(context As IClientContext, cancellationToken As CancellationToken) As Task
		Return SD.MainThread.InvokeAsync(Sub()
			                                 Call New RegisterVisualBasicLanguageServiceCommand().Run()
			                                 Call New RegisterVisualBasicOpenLensProvidersCommand().Run()
		                                 End Sub)
	End Function
End Class
