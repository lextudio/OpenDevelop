using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TextTemplating;
using Mono.TextTemplating;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.TextTemplating
{
	[Contribution]
	public sealed class TextTemplatingExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.TextTemplating", new Version(1, 0), "Matt Ward", "Text Templating", "Adds support for T4 templates."),
		};

		/// <summary>.tt/.t4 in the file dialogs; .tt/.t4/.ttinclude with the T4 icon and highlighting (the editor mixes in the template's languages).</summary>
		[Contribution]
		public static FileType TextTemplates { get; } = new("ICSharpCode.TextTemplating.TextTemplate", "Text Template Files", ".tt", ".t4", ".ttinclude") {
			MimeType = "text/plain",
			Icon = "TextTemplate.ProjectBrowser.File",
		};
	}

	/// <summary>Tools &gt; Process T4 Templates: runs the custom tool of every .tt/.t4 file in the solution's projects.</summary>
	[Contribution]
	public sealed class GenerateT4Command : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:TextTemplating.Menu.Title}") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var templates = new List<(string Project, string File)>();
			// One project after the other: a copy of all files of a large solution at once would block the window.
			foreach (string path in await Extensibility.Workspaces().QueryProjectsAsync(projects => projects.Select(project => project.Path), cancellationToken)) {
				if (string.IsNullOrEmpty(path))
					continue;
				var files = await Extensibility.Workspaces().QueryProjectByPathAsync(projects => projects.SelectMany(project => project.Files), path, cancellationToken);
				templates.AddRange(files.Where(file => TextTemplatingTool.IsTemplate(file.FilePath)).Select(file => (path, file.FilePath)));
			}
			if (templates.Count == 0) {
				await Extensibility.Shell().ShowPromptAsync("${res:TextTemplating.NoTemplates}", PromptOptions.OK, cancellationToken);
				return;
			}
			// The host skips a template whose item names no Generator, and says so in the Output pad.
			await Extensibility.Workspaces().UpdateAsync(batch => {
				foreach (var (project, file) in templates)
					batch.RunCustomTool(project, file);
			}, cancellationToken);
		}
	}

	/// <summary>The TextTemplatingFileGenerator custom tool: runs the template and writes what it outputs.</summary>
	[Contribution]
	public sealed class TextTemplatingFileGenerator : CustomTool
	{
		public override CustomToolConfiguration CustomToolConfiguration => new("TextTemplatingFileGenerator", ".tt", ".t4") {
			DefaultForNewFiles = true,
		};

		public override async Task<CustomToolOutput> GenerateAsync(CustomToolInput input, CancellationToken cancellationToken)
			=> await TextTemplatingTool.GenerateAsync(input, await TextTemplatingTool.FindTargetPathAsync(this, input, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
	}

	/// <summary>The TextTemplatingFilePreprocessor custom tool: writes the template as a class that produces its text at run time.</summary>
	[Contribution]
	public sealed class TextTemplatingFilePreprocessor : CustomTool
	{
		public override CustomToolConfiguration CustomToolConfiguration => new("TextTemplatingFilePreprocessor", ".tt", ".t4");

		public override async Task<CustomToolOutput> GenerateAsync(CustomToolInput input, CancellationToken cancellationToken)
		{
			string? targetPath = await TextTemplatingTool.FindTargetPathAsync(this, input, cancellationToken).ConfigureAwait(false);
			return await Task.Run(() => TextTemplatingTool.Preprocess(input, targetPath), cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>The two custom tools' work, on Mono.TextTemplating; text in, text out, nothing written here.</summary>
	public static class TextTemplatingTool
	{
		public static bool IsTemplate(string fileName) =>
			fileName.EndsWith(".tt", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".t4", StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// The assembly the project builds in its active configuration, for $(TargetDir) and $(TargetPath); null when the template
		/// cannot need it or the IDE does not know it. An included file may name them too, so a template with an include asks as well.
		/// </summary>
		public static async Task<string?> FindTargetPathAsync(CustomTool tool, CustomToolInput input, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(input.ProjectFilePath) ||
				!input.InputText.Contains("$(Target", StringComparison.OrdinalIgnoreCase) && !input.InputText.Contains("include", StringComparison.OrdinalIgnoreCase))
				return null;
			try {
				var configuration = await tool.Extensibility.Workspaces().GetProjectConfigurationAsync(input.ProjectFilePath, null, null, null, [], cancellationToken).ConfigureAwait(false);
				return configuration.OutputGroups.FirstOrDefault(group => group.Name == "Built")?.KeyOutput;
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				// Not a reason to fail a template that may not use it: one that does fails with the placeholder in its message.
				return null;
			}
		}

		public static async Task<CustomToolOutput> GenerateAsync(CustomToolInput input, string? targetPath, CancellationToken cancellationToken)
		{
			var host = new ProjectTemplatingHost(input, targetPath);
			if (!string.IsNullOrEmpty(input.Namespace)) {
				var sessionHost = (ITextTemplatingSessionHost)host;
				sessionHost.Session ??= sessionHost.CreateSession();
				sessionHost.Session["NamespaceHint"] = input.Namespace;
			}
			// Without an <#@ output extension #> directive the output takes the project's code file extension.
			string defaultOutput = Path.ChangeExtension(input.InputFilePath, string.IsNullOrEmpty(input.CodeFileExtension) ? ".cs" : input.CodeFileExtension);
			var (outputFileName, content, success) = await host.ProcessTemplateAsync(input.InputFilePath, input.InputText, defaultOutput, cancellationToken).ConfigureAwait(false);
			ThrowOnErrors(host.Errors, success, SourceFiles(input, host));
			return new CustomToolOutput(OutputSuffix(outputFileName), content ?? string.Empty);
		}

		public static CustomToolOutput Preprocess(CustomToolInput input, string? targetPath)
		{
			var host = new ProjectTemplatingHost(input, targetPath);
			ParsedTemplate template = host.ParseTemplate(input.InputFilePath, input.InputText);
			ThrowOnErrors(template.Errors, true, SourceFiles(input, host));
			TemplateSettings settings = TemplatingEngine.GetSettings(host, template);
			ThrowOnErrors(template.Errors, true, SourceFiles(input, host));
			settings.Name = settings.Provider.CreateValidIdentifier(Path.GetFileNameWithoutExtension(input.InputFilePath));
			settings.Namespace = string.IsNullOrEmpty(input.Namespace) ? "T4Template" : input.Namespace;
			settings.IncludePreprocessingHelpers = string.IsNullOrEmpty(settings.Inherits);
			settings.IsPreprocessed = true;
			string content = host.PreprocessTemplate(template, input.InputFilePath, input.InputText, settings, out _);
			ThrowOnErrors(template.Errors, content != null, SourceFiles(input, host));
			ThrowOnErrors(host.Errors, true, SourceFiles(input, host));
			string extension = settings.Provider.FileExtension;
			return new CustomToolOutput(extension.StartsWith(".", StringComparison.Ordinal) ? extension : "." + extension, content!);
		}

		/// <summary>The output's suffix: its extension (T4 replaces the input's extension with the output's).</summary>
		static string OutputSuffix(string outputFileName)
		{
			string extension = Path.GetExtension(outputFileName ?? string.Empty);
			return string.IsNullOrEmpty(extension) ? ".cs" : extension;
		}

		/// <summary>Fails the run with the template's errors (file, line and column), which the IDE reports.</summary>
		static void ThrowOnErrors(CompilerErrorCollection errors, bool success, IReadOnlyDictionary<string, string> sourceFiles)
		{
			List<CompilerError> failures = errors.Cast<CompilerError>().Where(e => !e.IsWarning).ToList();
			if (failures.Count == 0 && success)
				return;
			string text = failures.Count == 0 ? "The template could not be processed." : string.Join(Environment.NewLine, failures.Select(e => Format(e, sourceFiles)));
			throw new InvalidOperationException(text);
		}

		/// <summary>The template and the includes it loaded, by file name, at their project paths.</summary>
		static IReadOnlyDictionary<string, string> SourceFiles(CustomToolInput input, ProjectTemplatingHost host)
		{
			var files = new Dictionary<string, string>(host.IncludeLocations, StringComparer.OrdinalIgnoreCase);
			if (!string.IsNullOrEmpty(input.InputFilePath))
				files[Path.GetFileName(input.InputFilePath)] = input.InputFilePath;
			return files;
		}

		/// <summary>One error as <c>file(line,column): error: text</c>, the template's own errors at the template's project path.</summary>
		public static string Format(CompilerError error, string inputFilePath) =>
			Format(error, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Path.GetFileName(inputFilePath ?? string.Empty)] = inputFilePath ?? string.Empty });

		/// <summary>
		/// One error as <c>file(line,column): error: text</c>. Mono.TextTemplating compiles the template and its includes from copies in a
		/// temporary folder; an error in such a copy names the template or include it was made from (<paramref name="sourceFiles"/>, by
		/// file name), because the IDE lists the error at the file the line names.
		/// </summary>
		public static string Format(CompilerError error, IReadOnlyDictionary<string, string> sourceFiles)
		{
			string fileName = error.FileName;
			if (!string.IsNullOrEmpty(fileName) && (IsInTemporaryFolder(fileName) || !File.Exists(fileName)) &&
				sourceFiles.TryGetValue(Path.GetFileName(fileName), out string? source) && !string.IsNullOrEmpty(source))
				fileName = source;
			return (string.IsNullOrEmpty(fileName) ? string.Empty : $"{fileName}({error.Line},{error.Column}): ") + "error: " + error.ErrorText;
		}

		static bool IsInTemporaryFolder(string fileName)
		{
			if (string.IsNullOrEmpty(fileName))
				return false;
			string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
			return Path.GetFullPath(fileName).StartsWith(temp, StringComparison.OrdinalIgnoreCase);
		}
	}

	/// <summary>A T4 host for one project item: resolves the Visual Studio project and solution placeholders in its paths.</summary>
	sealed class ProjectTemplatingHost : UnoTextTemplatingHost
	{
		readonly Dictionary<string, string> placeholders;

		public ProjectTemplatingHost(CustomToolInput input, string? targetPath)
		{
			string projectFile = string.IsNullOrEmpty(input.ProjectFilePath) ? input.InputFilePath : input.ProjectFilePath;
			string projectDir = Path.GetDirectoryName(projectFile) ?? string.Empty;
			string projectName = Path.GetFileNameWithoutExtension(projectFile);
			string solutionFile = string.IsNullOrEmpty(input.SolutionFilePath) ? projectFile : input.SolutionFilePath;
			placeholders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
				["ProjectDir"] = WithSeparator(projectDir),
				["ProjectFileName"] = projectFile,
				["ProjectName"] = projectName,
				["SolutionDir"] = WithSeparator(Path.GetDirectoryName(solutionFile) ?? projectDir),
				["SolutionFileName"] = solutionFile,
				["SolutionName"] = Path.GetFileNameWithoutExtension(solutionFile),
				["SolutionExt"] = Path.GetExtension(solutionFile),
			};
			// Left alone when unknown: the error then shows the placeholder, not a file in a folder that is not the output's.
			if (!string.IsNullOrEmpty(targetPath)) {
				placeholders["TargetPath"] = targetPath;
				placeholders["TargetDir"] = WithSeparator(Path.GetDirectoryName(targetPath) ?? string.Empty);
			}
		}

		// MSBuild's directory properties end with a separator, so "$(ProjectDir)file" works as in Visual Studio.
		static string WithSeparator(string directory) =>
			directory.Length == 0 || directory.EndsWith(Path.DirectorySeparatorChar) ? directory : directory + Path.DirectorySeparatorChar;

		protected override string SubstitutePlaceholders(string value)
		{
			if (string.IsNullOrEmpty(value))
				return value;
			foreach (var (name, replacement) in placeholders)
				value = value.Replace("$(" + name + ")", replacement, StringComparison.OrdinalIgnoreCase);
			return value;
		}

		protected override string ResolveAssemblyReference(string assemblyReference)
			=> base.ResolveAssemblyReference(SubstitutePlaceholders(assemblyReference));
	}
}
