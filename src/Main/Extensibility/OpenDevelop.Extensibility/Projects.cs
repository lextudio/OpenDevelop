using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System.Linq;

namespace OpenDevelop.Extensibility.Projects
{
	/// <summary>
	/// A project file for a folder: when a folder workspace has one of <see cref="Markers"/> at its top level, and neither a
	/// solution nor a project file of the language, the Projects pad's Switch Views offers to create <c>&lt;folder name&gt;&lt;extension&gt;</c>
	/// holding only <c>&lt;Project Sdk="<see cref="Sdk"/>" /&gt;</c>, and opens it. The marker (pyproject.toml, package.json)
	/// stays what the language's own tools read; the project file adds what a solution needs, and its SDK's defaults take the
	/// folder's files.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class FolderProjectFile
	{
		/// <param name="sdk">The MSBuild SDK the project file names, such as <c>OpenDevelop.Python.Sdk</c>.</param>
		/// <param name="markers">The file names, such as <c>pyproject.toml</c>, that make a folder one to offer it.</param>
		public FolderProjectFile(string sdk, params string[] markers)
		{
			if (string.IsNullOrWhiteSpace(sdk) || sdk.IndexOfAny(['"', '<', '>', '&', ';']) >= 0)
				throw new ArgumentException("An MSBuild SDK name, such as \"OpenDevelop.Python.Sdk\".", nameof(sdk));
			if (markers == null || markers.Length == 0 || markers.Any(n => string.IsNullOrWhiteSpace(n) || n != System.IO.Path.GetFileName(n) || n is "." or ".." || n.IndexOf(';') >= 0))
				throw new ArgumentException("At least one file name, such as \"pyproject.toml\".", nameof(markers));
			Sdk = sdk;
			Markers = markers.ToArray();
		}

		/// <summary>The MSBuild SDK the project file names.</summary>
		public string Sdk { get; }

		/// <summary>The file names that make a folder one to offer the project file.</summary>
		public IReadOnlyList<string> Markers { get; }
	}

	/// <summary>
	/// A programming language's projects ([Contribution] on a static property): the project file type the IDE opens and
	/// creates, the class that loads it, and how the IDE presents it. A binding class implements the IDE's
	/// <c>ICSharpCode.SharpDevelop.Project.IProjectBinding</c>, so only an extension with
	/// <see cref="ExtensionConfiguration.RequiresInProcessHosting"/> may contribute one (or <see cref="OptionsTabs"/>).
	/// Without one, as in Visual Studio's Common Project System, the IDE loads the projects as plain MSBuild projects whose
	/// behaviour comes from their MSBuild SDK (an add-in may ship one, see <c>Sdks/&lt;Name&gt;/Sdk</c>), their capabilities
	/// and a <see cref="Workspaces.ProjectLauncher"/>; any extension may contribute such a language. Its source files'
	/// highlighting, filter and completion are a <see cref="Documents.FileType"/>.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class ProjectLanguage
	{
		/// <param name="id">The language id projects report (<c>IProject.Language</c>), such as <c>C#</c>.</param>
		/// <param name="displayName">The project files' name in the Open Solution dialog, such as <c>C# Project Files</c>.</param>
		/// <param name="projectTypeGuid">The project type GUID solutions name the projects with.</param>
		/// <param name="projectFileExtension">The project file's extension, with its dot, such as <c>.csproj</c>.</param>
		/// <param name="binding">The class implementing <c>IProjectBinding</c>, in the extension's assembly.</param>
		/// <param name="sourceExtensions">The source files' extensions, with their dot, such as <c>.cs</c>.</param>
		public ProjectLanguage(string id, string displayName, Guid projectTypeGuid, string projectFileExtension, Type binding, params string[] sourceExtensions)
			: this(id, displayName, projectTypeGuid, projectFileExtension, sourceExtensions, binding ?? throw new ArgumentNullException(nameof(binding)))
		{
		}

		/// <summary>
		/// A language whose projects the IDE loads as plain MSBuild projects, with no binding class of the extension's own:
		/// open to out-of-process extensions.
		/// </summary>
		/// <param name="id">The language id projects report (<c>IProject.Language</c>), such as <c>Python</c>.</param>
		/// <param name="displayName">The project files' name in the Open Solution dialog, such as <c>Python Project Files</c>.</param>
		/// <param name="projectTypeGuid">The project type GUID solutions name the projects with.</param>
		/// <param name="projectFileExtension">The project file's extension, with its dot, such as <c>.pyproj</c>.</param>
		/// <param name="sourceExtensions">The source files' extensions, with their dot, such as <c>.py</c>.</param>
		public ProjectLanguage(string id, string displayName, Guid projectTypeGuid, string projectFileExtension, params string[] sourceExtensions)
			: this(id, displayName, projectTypeGuid, projectFileExtension, sourceExtensions, null)
		{
		}

		ProjectLanguage(string id, string displayName, Guid projectTypeGuid, string projectFileExtension, string[] sourceExtensions, Type? binding)
		{
			if (string.IsNullOrWhiteSpace(id) || id.IndexOfAny(new[] { ';', '/', '"' }) >= 0)
				throw new ArgumentException("A project language needs an id without ';', '/' or quotes.", nameof(id));
			if (string.IsNullOrWhiteSpace(displayName))
				throw new ArgumentException("A project language needs a display name.", nameof(displayName));
			if (projectTypeGuid == Guid.Empty)
				throw new ArgumentException("A project language needs its project type GUID.", nameof(projectTypeGuid));
			CheckExtension(projectFileExtension, nameof(projectFileExtension));
			if (sourceExtensions == null || sourceExtensions.Length == 0)
				throw new ArgumentException("A project language needs its source file extensions.", nameof(sourceExtensions));
			foreach (string extension in sourceExtensions)
				CheckExtension(extension, nameof(sourceExtensions));
			Binding = binding;
			if (binding != null && (binding.IsAbstract || !binding.IsClass))
				throw new ArgumentException("A project binding is a concrete class: " + binding.FullName, nameof(binding));
			Id = id;
			DisplayName = displayName;
			ProjectTypeGuid = projectTypeGuid;
			ProjectFileExtension = projectFileExtension;
			SourceExtensions = (string[])sourceExtensions.Clone();
		}

		static void CheckExtension(string extension, string parameter)
		{
			if (string.IsNullOrEmpty(extension) || extension[0] != '.' || extension.IndexOfAny(new[] { ';', '*', '/', '\\' }) >= 0)
				throw new ArgumentException("A file name extension starts with a dot, such as \".cs\": " + extension, parameter);
		}

		public string Id { get; }
		public string DisplayName { get; }
		public Guid ProjectTypeGuid { get; }
		public string ProjectFileExtension { get; }
		/// <summary>The extension's <c>IProjectBinding</c> class; null when the IDE loads the projects as plain MSBuild projects.</summary>
		public Type? Binding { get; }
		public IReadOnlyList<string> SourceExtensions { get; }

		/// <summary>The image resource the Projects pad shows for the language's projects, such as <c>C#.ProjectIcon</c>.</summary>
		public ImageMoniker? ProjectIcon { get; init; }

		/// <summary>
		/// The names of the MSBuild tasks that compile the language (such as <c>csc</c>): while one runs, the IDE reports
		/// "Compiling ProjectName...".
		/// </summary>
		public IReadOnlyList<string> CompileTaskNames { get; init; } = Array.Empty<string>();

		/// <summary>
		/// File names, such as <c>pyproject.toml</c>, that make a folder holding one at its root open as a folder workspace
		/// (File &gt; Open &gt; Folder) for the language's files, without a project file.
		/// </summary>
		public IReadOnlyList<string> FolderMarkers { get; init; } = Array.Empty<string>();

		/// <summary>
		/// How a folder opened as a workspace gets a project file of the language, so that it also opens as a project; null:
		/// it does not.
		/// </summary>
		public FolderProjectFile? FolderProjectFile { get; init; }

		/// <summary>
		/// The namespace of the extension's embedded file templates for the language (the IDE's
		/// <c>/SharpDevelop/BackendBindings/Templates</c>), such as <c>FSharpBinding.Templates</c>.
		/// </summary>
		public string? TemplatesResourceNamespace { get; init; }

		/// <summary>The tabs of Project Options for the language's projects, in order, before the tabs every managed project has.</summary>
		public IReadOnlyList<ProjectOptionsTab> OptionsTabs { get; init; } = Array.Empty<ProjectOptionsTab>();

		/// <summary>
		/// The order of subcategories of the language's category in the New File and New Project dialogs (the
		/// <c>subcategory</c> templates name); the others follow, by name.
		/// </summary>
		public IReadOnlyList<TemplateSubcategory> TemplateSubcategories { get; init; } = Array.Empty<TemplateSubcategory>();
	}

	/// <summary>A subcategory of a language's templates and where it is listed.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class TemplateSubcategory
	{
		/// <param name="name">The subcategory the templates name, such as <c>${res:Templates.File.Categories.WindowsApplications}</c>.</param>
		/// <param name="sortOrder">Higher values are listed first; subcategories with equal values are sorted by name.</param>
		public TemplateSubcategory(string name, int sortOrder)
		{
			if (string.IsNullOrWhiteSpace(name))
				throw new ArgumentException("A template subcategory needs a name.", nameof(name));
			Name = name;
			SortOrder = sortOrder;
		}

		public string Name { get; }
		public int SortOrder { get; }
	}

	/// <summary>A tab of Project Options: a class deriving from the IDE's <c>ICSharpCode.SharpDevelop.Gui.OptionPanels.ProjectOptionPanel</c>.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class ProjectOptionsTab
	{
		/// <param name="panel">The panel class, in the extension's assembly or one of the IDE's (such as its Application or Build Events panels).</param>
		/// <param name="displayName">The tab's title.</param>
		public ProjectOptionsTab(Type panel, string displayName)
		{
			Panel = panel ?? throw new ArgumentNullException(nameof(panel));
			if (panel.IsAbstract || !panel.IsClass)
				throw new ArgumentException("A project options panel is a concrete class: " + panel.FullName, nameof(panel));
			if (string.IsNullOrWhiteSpace(displayName))
				throw new ArgumentException("A project options tab needs a title.", nameof(displayName));
			DisplayName = displayName;
		}

		public Type Panel { get; }
		public string DisplayName { get; }
	}
}
