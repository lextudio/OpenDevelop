using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Workspaces
{
	/// <summary>How a <see cref="CustomTool"/> is named in a project item's <c>Generator</c> metadata and which files it accepts.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class CustomToolConfiguration
	{
		static readonly Regex NamePattern = new(@"^[A-Za-z_][A-Za-z0-9_.]*$", RegexOptions.CultureInvariant);
		static readonly Regex ExtensionPattern = new(@"^\.[A-Za-z0-9_+\-]+$", RegexOptions.CultureInvariant);

		/// <param name="name">The generator name a project item names in its <c>Generator</c> metadata, such as <c>SettingsSingleFileGenerator</c>.</param>
		/// <param name="extensions">The input file name extensions with their dot; none: any file.</param>
		public CustomToolConfiguration(string name, params string[] extensions)
		{
			if (name == null || !NamePattern.IsMatch(name))
				throw new ArgumentException("A custom tool needs a name made of letters, digits, '_' and '.': " + name, nameof(name));
			if (extensions == null || extensions.Any(e => e == null || !ExtensionPattern.IsMatch(e)))
				throw new ArgumentException("A custom tool's extensions must start with a dot, such as \".settings\".", nameof(extensions));
			Name = name;
			Extensions = extensions.ToArray();
		}

		public string Name { get; }

		public IReadOnlyList<string> Extensions { get; }

		/// <summary>
		/// When set, a file with one of <see cref="Extensions"/> that the New File dialog adds to a project gets this tool as
		/// its <c>Generator</c> (as Visual Studio's item templates set it). Needs <see cref="Extensions"/>.
		/// </summary>
		public bool DefaultForNewFiles { get; init; }
	}

	/// <summary>What the IDE gives a custom tool: the input file as saved, and where its output goes.</summary>
	/// <param name="InputFilePath">The input file's full path.</param>
	/// <param name="InputText">The input file's text.</param>
	/// <param name="Namespace">The namespace for generated code: the item's <c>CustomToolNamespace</c>, else the project's default namespace for the file's folder.</param>
	/// <param name="ProjectLanguage">The project's language as the IDE names it, such as <c>C#</c> or <c>VB</c>.</param>
	/// <param name="CodeFileExtension">The extension of the project's code files, with its dot, such as <c>.cs</c>.</param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record CustomToolInput(string InputFilePath, string InputText, string Namespace, string ProjectLanguage, string CodeFileExtension)
	{
		/// <summary>The item's own <c>CustomToolNamespace</c> metadata; empty when it has none (<see cref="Namespace"/> then falls back).</summary>
		public string CustomToolNamespace { get; init; } = string.Empty;

		/// <summary>The full path of the project file that contains the input.</summary>
		public string ProjectFilePath { get; init; } = string.Empty;

		/// <summary>The full path of the open solution's file; empty when the project is not in one.</summary>
		public string SolutionFilePath { get; init; } = string.Empty;
	}

	/// <summary>
	/// What a custom tool generated. The IDE writes it beside the input as <c>input name + FileNameSuffix</c>, adds it to the
	/// project as a dependent, auto-generated item and records it as the item's <c>LastGenOutput</c>.
	/// </summary>
	/// <param name="FileNameSuffix">Appended to the input's name without its extension, such as <c>.Designer.cs</c>.</param>
	/// <param name="Text">The generated text, written as UTF-8.</param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record CustomToolOutput(string FileNameSuffix, string Text)
	{
		static readonly Regex SuffixPattern = new(@"^[A-Za-z0-9_.+\-]*\.[A-Za-z0-9_+\-]+$", RegexOptions.CultureInvariant);

		/// <summary>Throws when the output cannot be written beside its input.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public void Validate()
		{
			if (FileNameSuffix == null || !SuffixPattern.IsMatch(FileNameSuffix))
				throw new ArgumentException("A custom tool's output suffix must be a file name ending such as \".Designer.cs\": " + FileNameSuffix);
			if (Text == null)
				throw new ArgumentException("A custom tool's output text cannot be null.");
		}
	}

	/// <summary>
	/// A single-file generator (Visual Studio's "custom tool"): the IDE runs it when a project item whose <c>Generator</c>
	/// metadata names it is saved or "Run custom tool" is chosen, and writes what it returns. <see cref="GenerateAsync"/> runs
	/// on a background thread, in process or in the add-in host process.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public abstract class CustomTool : ExtensionPart
	{
		public abstract CustomToolConfiguration CustomToolConfiguration { get; }

		public abstract Task<CustomToolOutput> GenerateAsync(CustomToolInput input, CancellationToken cancellationToken);
	}
}
