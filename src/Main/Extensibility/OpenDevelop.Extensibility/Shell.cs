using System.Diagnostics.CodeAnalysis;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Shell
{
	/// <summary>
	/// A choice of a prompt: its text. A string converts to one, as in VisualStudio.Extensibility's ChoiceDescription.
	/// </summary>
	public readonly struct ChoiceDescription : IEquatable<ChoiceDescription>
	{
		public ChoiceDescription(string text)
		{
			if (string.IsNullOrWhiteSpace(text))
				throw new ArgumentException("A choice needs text.", nameof(text));
			Text = text;
		}

		public string Text { get; }

		public static ChoiceDescription FromString(string text) => new ChoiceDescription(text);

		public static implicit operator ChoiceDescription(string text) => new ChoiceDescription(text);

		public bool Equals(ChoiceDescription other) => string.Equals(Text, other.Text, StringComparison.Ordinal);

		public override bool Equals(object? obj) => obj is ChoiceDescription other && Equals(other);

		public override int GetHashCode() => Text?.GetHashCode() ?? 0;

		public static bool operator ==(ChoiceDescription left, ChoiceDescription right) => left.Equals(right);

		public static bool operator !=(ChoiceDescription left, ChoiceDescription right) => !left.Equals(right);

		public override string ToString() => Text ?? "";
	}

	/// <summary>
	/// The choices of a prompt in order, each mapped to the result it returns, as VisualStudio.Extensibility's
	/// ChoiceResultCollection. Supports collection initializers: <c>{ { "Save", Choice.Save }, ... }</c>.
	/// </summary>
	public sealed class ChoiceResultCollection<TResult> : IReadOnlyList<KeyValuePair<ChoiceDescription, TResult>>, IEquatable<ChoiceResultCollection<TResult>>
		where TResult : struct
	{
		readonly List<KeyValuePair<ChoiceDescription, TResult>> items = new();

		public ChoiceResultCollection()
		{
		}

		public ChoiceResultCollection(IEnumerable<KeyValuePair<ChoiceDescription, TResult>> choices)
		{
			ArgumentNullException.ThrowIfNull(choices);
			foreach (var choice in choices)
				Add(choice.Key, choice.Value);
		}

		public int Count => items.Count;

		public KeyValuePair<ChoiceDescription, TResult> this[int index] => items[index];

		public void Add(ChoiceDescription choice, TResult result)
		{
			if (choice.Text == null)
				throw new ArgumentException("A choice needs text.", nameof(choice));
			items.Add(new KeyValuePair<ChoiceDescription, TResult>(choice, result));
		}

		public IEnumerator<KeyValuePair<ChoiceDescription, TResult>> GetEnumerator() => items.GetEnumerator();

		System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

		/// <summary>Sequence equality.</summary>
		public bool Equals(ChoiceResultCollection<TResult>? other)
		{
			if (other is null || other.Count != Count)
				return false;
			for (int i = 0; i < Count; i++) {
				if (items[i].Key != other.items[i].Key || !EqualityComparer<TResult>.Default.Equals(items[i].Value, other.items[i].Value))
					return false;
			}
			return true;
		}

		public override bool Equals(object? obj) => Equals(obj as ChoiceResultCollection<TResult>);

		public override int GetHashCode()
		{
			var hash = new HashCode();
			foreach (var item in items) {
				hash.Add(item.Key);
				hash.Add(item.Value);
			}
			return hash.ToHashCode();
		}
	}

	/// <summary>
	/// What a prompt shows, as VisualStudio.Extensibility's PromptOptions: <see cref="PromptOptions{TResult}"/> for choices,
	/// <see cref="InputPromptOptions"/> for text. The common choice prompts are the static members.
	/// </summary>
	public abstract record PromptOptions
	{
		/// <summary>The prompt window's title; the IDE's name when null.</summary>
		public string? Title { get; init; }

		/// <summary>
		/// The icon beside the message; none when null. VS takes an <c>ImageMoniker</c>; OpenDevelop offers the standard
		/// prompt icons.
		/// </summary>
		public PromptIcon? Icon { get; init; }

		/// <summary>An OK choice; <c>true</c> when chosen, <c>false</c> when dismissed.</summary>
		public static PromptOptions<bool> OK => new() { Choices = { { "OK", true } }, DismissedReturns = false };

		/// <summary>OK (the default) and Cancel; <c>true</c> for OK, <c>false</c> for Cancel or when dismissed.</summary>
		public static PromptOptions<bool> OKCancel => new PromptOptions<bool> { Choices = { { "OK", true } }, DismissedReturns = false }.WithCancel(false);

		/// <summary>Retry (the default) and Cancel; <c>true</c> for Retry, <c>false</c> for Cancel or when dismissed.</summary>
		public static PromptOptions<bool> RetryCancel => new PromptOptions<bool> { Choices = { { "Retry", true } }, DismissedReturns = false }.WithCancel(false);

		/// <summary>An OK choice with the alert icon; <c>true</c> when chosen, <c>false</c> when dismissed.</summary>
		public static PromptOptions<bool> AlertConfirm => OK with { Icon = PromptIcon.Alert };

		/// <summary>An OK choice with the error icon; <c>true</c> when chosen, <c>false</c> when dismissed.</summary>
		public static PromptOptions<bool> ErrorConfirm => OK with { Icon = PromptIcon.Error };

		/// <summary>An OK choice with the help icon; <c>true</c> when chosen, <c>false</c> when dismissed.</summary>
		public static PromptOptions<bool> HelpConfirm => OK with { Icon = PromptIcon.Help };

		/// <summary>An OK choice with the information icon; <c>true</c> when chosen, <c>false</c> when dismissed.</summary>
		public static PromptOptions<bool> InformationConfirm => OK with { Icon = PromptIcon.Information };

		/// <summary>An OK choice with the warning icon; <c>true</c> when chosen, <c>false</c> when dismissed.</summary>
		public static PromptOptions<bool> WarningConfirm => OK with { Icon = PromptIcon.Warning };
	}

	/// <summary>The icon a prompt shows beside its message (<see cref="PromptOptions.Icon"/>).</summary>
	public enum PromptIcon
	{
		Information,
		Warning,
		Error,
		/// <summary>Something that needs the user's attention; shown with the warning icon.</summary>
		Alert,
		/// <summary>A question or help topic.</summary>
		Help,
	}

	/// <summary>
	/// A prompt that offers <see cref="Choices"/> and returns the result mapped to the one the user picks, as
	/// VisualStudio.Extensibility's PromptOptions&lt;TResult&gt;.
	/// </summary>
	public record PromptOptions<TResult> : PromptOptions where TResult : struct
	{
		public PromptOptions()
		{
		}

		public PromptOptions(ChoiceResultCollection<TResult> choices, int defaultChoiceIndex, TResult dismissedReturns)
		{
			Choices = choices ?? throw new ArgumentNullException(nameof(choices));
			DefaultChoiceIndex = defaultChoiceIndex;
			DismissedReturns = dismissedReturns;
		}

		/// <summary>The choices, in order, and their results.</summary>
		public ChoiceResultCollection<TResult> Choices { get; init; } = new();

		/// <summary>The index of the choice selected when the prompt opens.</summary>
		public int DefaultChoiceIndex { get; init; }

		/// <summary>The result when the user closes the prompt without choosing.</summary>
		public TResult DismissedReturns { get; init; }

		/// <summary>The index of the choice Escape picks (the Cancel choice), or -1.</summary>
		internal int CancelChoiceIndex { get; init; } = -1;

		/// <summary>
		/// A copy with a "Cancel" choice added after the others, returning <paramref name="cancelResult"/> (which Escape
		/// also picks); the default choice when <paramref name="isDefault"/>.
		/// </summary>
		public PromptOptions<TResult> WithCancel(TResult cancelResult, bool isDefault = false)
		{
			var choices = new ChoiceResultCollection<TResult>(Choices) { { "Cancel", cancelResult } };
			return this with {
				Choices = choices,
				CancelChoiceIndex = choices.Count - 1,
				DefaultChoiceIndex = isDefault ? choices.Count - 1 : DefaultChoiceIndex,
			};
		}
	}

	/// <summary>A prompt that asks for a line of text, as VisualStudio.Extensibility's InputPromptOptions.</summary>
	public record InputPromptOptions : PromptOptions
	{
		/// <summary>Empty text and the IDE's title.</summary>
		public static InputPromptOptions Default => new();

		/// <summary>The text the field starts with.</summary>
		public string? DefaultText { get; init; }

		/// <summary>A regular expression the whole text must match before the prompt returns it.</summary>
		public InputValidation? Validation { get; init; }

		/// <summary>
		/// Checks the text before the prompt returns it: null accepts it, a message rejects it. Runs after
		/// <see cref="Validation"/> passes.
		/// </summary>
		public InputValidationCallback? ValidationCallback { get; init; }
	}

	/// <summary>
	/// A rule for <see cref="InputPromptOptions.Validation"/>, as VisualStudio.Extensibility's InputValidation: the entered
	/// text must match <see cref="Pattern"/> as a whole, else the prompt shows <see cref="ErrorMessage"/> and asks again.
	/// </summary>
	public record InputValidation(string Pattern, string ErrorMessage)
	{
		internal System.Text.RegularExpressions.Regex Compile()
		{
			if (string.IsNullOrEmpty(Pattern))
				throw new ArgumentException("An input validation needs a pattern.");
			if (string.IsNullOrEmpty(ErrorMessage))
				throw new ArgumentException("An input validation needs an error message.");
			try {
				return new System.Text.RegularExpressions.Regex("^(?:" + Pattern + ")$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
			} catch (ArgumentException ex) {
				throw new ArgumentException("Not a regular expression: " + Pattern, ex);
			}
		}
	}

	/// <summary>
	/// Checks the text of an input prompt (<see cref="InputPromptOptions.ValidationCallback"/>): returns null to accept it
	/// or the message to show when rejecting it.
	/// </summary>
	public delegate Task<string?> InputValidationCallback(string input, CancellationToken cancellationToken);

	/// <summary>The IDE could not show a prompt, as VisualStudio.Extensibility's PromptException.</summary>
	public class PromptException : Exception
	{
		public PromptException()
		{
		}

		public PromptException(string message) : base(message)
		{
		}

		public PromptException(string message, Exception innerException) : base(message, innerException)
		{
		}
	}

	/// <summary>The buttons of a dialog.</summary>
	public enum DialogOption
	{
		/// <summary>A Close button; the result is <see cref="DialogResult.None"/>.</summary>
		Close,
		/// <summary>OK and Cancel; closing the window counts as Cancel.</summary>
		OKCancel,
	}

	/// <summary>How the user closed a dialog.</summary>
	public enum DialogResult
	{
		None,
		OK,
		Cancel,
	}

	/// <summary>IDE commands an extension can run, each as its menu item does.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public enum IdeCommand
	{
		/// <summary>File &gt; Open &gt; Solution: asks the user for a solution and opens it.</summary>
		OpenSolution,
		/// <summary>File &gt; New &gt; Solution: the new-solution dialog.</summary>
		NewSolution,
		/// <summary>Tools &gt; Options: the IDE's options dialog, which also lists every extension's options pages.</summary>
		ShowOptions,
	}

	/// <summary>
	/// A program to start in the IDE's integrated terminal: its arguments, working directory, the tab's title, and a
	/// stable key the IDE uses to reuse the same terminal (distinct from the title).
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record TerminalRequest(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory, string? Title = null, string? SessionKey = null)
	{
		/// <summary>Variables added to the program's environment, on top of the IDE's; null or empty adds none.</summary>
		public IReadOnlyDictionary<string, string>? Environment { get; init; }
	}

	/// <summary>
	/// A Debug Adapter Protocol adapter for <see cref="ShellExtensibility.StartDebugAdapterAsync"/>. Paths are paths on the
	/// workspace machine, where the adapter runs.
	/// </summary>
	/// <param name="Name">The session's name, shown in the Output pad, such as <c>Python: app.py</c>.</param>
	/// <param name="Executable">The adapter program's full path, such as a Python interpreter.</param>
	/// <param name="Arguments">Its arguments, such as <c>-m debugpy.adapter</c>.</param>
	/// <param name="Configuration">
	/// The arguments of the DAP <c>launch</c> or <c>attach</c> request as a JSON object, in the adapter's own terms (a VS
	/// Code launch configuration without <c>name</c>, <c>type</c> and <c>request</c>), such as
	/// <c>{"program":"/w/app.py","cwd":"/w"}</c>.
	/// </param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record DebugAdapterLaunch(string Name, string Executable, IReadOnlyList<string> Arguments, string Configuration)
	{
		/// <summary>The DAP request that starts the debuggee: <c>launch</c> (the default) or <c>attach</c>.</summary>
		public string Request { get; init; } = "launch";

		/// <summary>The <c>adapterID</c> of the DAP <c>initialize</c> request, such as <c>python</c>.</summary>
		public string AdapterId { get; init; } = "opendevelop";

		/// <summary>The folder the adapter starts in (a full path); null for the IDE's choice.</summary>
		public string? WorkingDirectory { get; init; }

		/// <summary>Variables added to the adapter's environment, on top of the IDE's; null or empty adds none.</summary>
		public IReadOnlyDictionary<string, string>? Environment { get; init; }

		/// <summary>
		/// The extensions, with their dot, of the source files whose breakpoints the adapter is given, such as <c>.py</c>;
		/// null for every file.
		/// </summary>
		public IReadOnlyList<string>? BreakpointExtensions { get; init; }

		internal void Validate()
		{
			if (string.IsNullOrWhiteSpace(Name))
				throw new ArgumentException("A debug session needs a name.");
			if (string.IsNullOrWhiteSpace(Executable) || !System.IO.Path.IsPathFullyQualified(Executable))
				throw new ArgumentException("A debug adapter's executable must be a full path: " + Executable);
			if (Arguments == null || Arguments.Any(a => a == null))
				throw new ArgumentException("A debug adapter's arguments cannot be null.");
			if (Request != "launch" && Request != "attach")
				throw new ArgumentException("A debug adapter is started with \"launch\" or \"attach\", not " + Request + ".");
			if (string.IsNullOrWhiteSpace(AdapterId))
				throw new ArgumentException("A debug adapter needs an adapter id.");
			if (WorkingDirectory != null && !System.IO.Path.IsPathFullyQualified(WorkingDirectory))
				throw new ArgumentException("A debug adapter's working directory must be a full path: " + WorkingDirectory);
			if (BreakpointExtensions != null && BreakpointExtensions.Any(e => string.IsNullOrEmpty(e) || e[0] != '.' || e.Length < 2))
				throw new ArgumentException("Breakpoint extensions start with a dot, such as \".py\".");
			try {
				using var configuration = System.Text.Json.JsonDocument.Parse(Configuration ?? "");
				if (configuration.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
					throw new ArgumentException("A debug configuration must be a JSON object.");
			} catch (System.Text.Json.JsonException ex) {
				throw new ArgumentException("A debug configuration is not JSON: " + ex.Message);
			}
		}
	}

	/// <summary>
	/// A .NET program to debug in another environment than the IDE's, such as a Linux container, for
	/// <see cref="ShellExtensibility.StartDotNetDebuggingAsync"/>. The IDE's .NET debug adapter runs in that environment, on its
	/// .NET 11 or later runtime, and starts the program there. The program must have been built on this machine: its symbols name
	/// the source files the IDE has open.
	/// </summary>
	/// <param name="Name">The program's name in the Processes pad and the Output pad.</param>
	/// <param name="Executable">The full path, on this machine, of the program that runs a command in the environment, such as <c>container</c>.</param>
	/// <param name="Arguments">
	/// Its arguments up to the command to run, such as <c>run -i --rm -v ... image</c>. The IDE adds the adapter's command
	/// (<see cref="DotNetHost"/> and its arguments) and speaks with the adapter over the standard input and output, so the
	/// program must pass both on unchanged. <see cref="AdapterFolderVariable"/> in an argument stands for the adapter's folder
	/// on this machine.
	/// </param>
	/// <param name="AdapterFolder">Where the environment sees the adapter's folder, such as <c>/opt/opendevelop/debugger</c>.</param>
	/// <param name="Program">The path, in the environment, of the program's managed assembly.</param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record DotNetDebugLaunch(string Name, string Executable, IReadOnlyList<string> Arguments, string AdapterFolder, string Program)
	{
		/// <summary>In <see cref="Arguments"/>, the full path of the debug adapter's folder on this machine.</summary>
		public const string AdapterFolderVariable = "${adapterFolder}";

		/// <summary>The <c>dotnet</c> command of the environment, which runs the adapter and the program.</summary>
		public string DotNetHost { get; init; } = "dotnet";

		/// <summary>The program's arguments; null or empty for none.</summary>
		public IReadOnlyList<string>? ProgramArguments { get; init; }

		/// <summary>The program's working directory in the environment; null for the folder of <see cref="Program"/>.</summary>
		public string? WorkingDirectory { get; init; }

		/// <summary>Variables set for the program on top of the environment's own; null or empty for none.</summary>
		public IReadOnlyDictionary<string, string>? Environment { get; init; }

		/// <summary>
		/// The full path, on this machine, of the open solution's project whose current build output <see cref="Program"/> is; null for
		/// none. With it, code edits can be applied to the running program (Hot Reload), where the project and the user's options allow it.
		/// </summary>
		public string? ProjectPath { get; init; }

		/// <summary>
		/// Variables for <see cref="Executable"/> itself, on this machine and on top of the IDE's own, such as <c>DOCKER_HOST</c>; null or
		/// empty for none. The program that is debugged does not get them.
		/// </summary>
		public IReadOnlyDictionary<string, string>? ToolEnvironment { get; init; }

		internal void Validate()
		{
			if (string.IsNullOrWhiteSpace(Name))
				throw new ArgumentException("A debug session needs a name.");
			if (string.IsNullOrWhiteSpace(Executable) || !System.IO.Path.IsPathFullyQualified(Executable))
				throw new ArgumentException("The program that runs the debug adapter must be a full path: " + Executable);
			if (Arguments == null || Arguments.Any(a => a == null) || ProgramArguments?.Any(a => a == null) == true)
				throw new ArgumentException("Arguments cannot be null.");
			if (string.IsNullOrWhiteSpace(AdapterFolder) || string.IsNullOrWhiteSpace(Program) || string.IsNullOrWhiteSpace(DotNetHost))
				throw new ArgumentException("A .NET debug session needs the adapter's folder, the program and the dotnet command of its environment.");
			if (ProjectPath != null && !System.IO.Path.IsPathFullyQualified(ProjectPath))
				throw new ArgumentException("A project must be a full path: " + ProjectPath);
			if (Environment != null && Environment.Any(e => string.IsNullOrEmpty(e.Key) || e.Value == null))
				throw new ArgumentException("A program's environment has an empty name or a null value.");
			if (ToolEnvironment != null && ToolEnvironment.Any(e => string.IsNullOrEmpty(e.Key) || e.Key.Contains('=') || e.Value == null))
				throw new ArgumentException("The environment of the program that runs the debug adapter has an invalid name or a null value.");
		}
	}

	/// <summary>
	/// A .NET program that already runs in another environment than the IDE's, such as a Linux container, for
	/// <see cref="ShellExtensibility.AttachDotNetDebuggerAsync"/>. The IDE's .NET debug adapter runs in that environment, on its .NET 10
	/// or later runtime, from a copy of <see cref="ShellExtensibility.PrepareDotNetDebugAdapterAsync"/>'s folder.
	/// </summary>
	/// <param name="Name">The program's name in the Processes pad and the Output pad.</param>
	/// <param name="Executable">The full path, on this machine, of the program that runs a command in the environment, such as <c>container</c>.</param>
	/// <param name="Arguments">
	/// Its arguments up to the command to run, such as <c>exec -i -u 1654 app</c>. The command must run as the program's user, or the
	/// program's runtime does not answer the debugger. The IDE adds the adapter's command and speaks with the adapter over the standard
	/// input and output, so the program must pass both on unchanged.
	/// </param>
	/// <param name="AdapterFolder">The folder in the environment that has the adapter's files.</param>
	/// <param name="ProcessId">The program's process id in the environment.</param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record DotNetDebugAttach(string Name, string Executable, IReadOnlyList<string> Arguments, string AdapterFolder, int ProcessId)
	{
		/// <summary>The <c>dotnet</c> command of the environment, which runs the adapter.</summary>
		public string DotNetHost { get; init; } = "dotnet";

		/// <summary>
		/// Variables for <see cref="Executable"/> itself, on this machine and on top of the IDE's own, such as <c>DOCKER_HOST</c>; null or
		/// empty for none. The program that is debugged does not get them.
		/// </summary>
		public IReadOnlyDictionary<string, string>? ToolEnvironment { get; init; }

		internal void Validate()
		{
			if (string.IsNullOrWhiteSpace(Name))
				throw new ArgumentException("A debug session needs a name.");
			if (string.IsNullOrWhiteSpace(Executable) || !System.IO.Path.IsPathFullyQualified(Executable))
				throw new ArgumentException("The program that runs the debug adapter must be a full path: " + Executable);
			if (Arguments == null || Arguments.Any(a => a == null))
				throw new ArgumentException("Arguments cannot be null.");
			if (string.IsNullOrWhiteSpace(AdapterFolder) || string.IsNullOrWhiteSpace(DotNetHost))
				throw new ArgumentException("A .NET debug session needs the adapter's folder and the dotnet command of its environment.");
			if (ProcessId <= 0)
				throw new ArgumentException("Not a process id: " + ProcessId);
			if (ToolEnvironment != null && ToolEnvironment.Any(e => string.IsNullOrEmpty(e.Key) || e.Key.Contains('=') || e.Value == null))
				throw new ArgumentException("The environment of the program that runs the debug adapter has an invalid name or a null value.");
		}
	}

	/// <summary>The files of the IDE's .NET debug adapter for another environment.</summary>
	/// <param name="Folder">The full path, on this machine, of a folder that has these files and nothing else.</param>
	/// <param name="Version">Letters and digits that change with the files, to tell whether an environment already has them.</param>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record DotNetDebugAdapter(string Folder, string Version);

	/// <summary>The IDE's name, version (as About shows it) and copyright notice.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record ProductInfo(string Name, string Version, string Copyright);

	/// <summary>One entry of a file dialog's type list, as VisualStudio.Extensibility's DialogFilter: a name and its extensions.</summary>
	public sealed class DialogFilter
	{
		/// <param name="name">The text the list shows (<c>C# files</c>).</param>
		/// <param name="extensions">Extensions with or without the dot or a wildcard: <c>.cs</c>, <c>cs</c> and <c>*.cs</c> are the same.</param>
		public DialogFilter(string name, params string[] extensions)
		{
			if (string.IsNullOrWhiteSpace(name) || name.Contains('|'))
				throw new ArgumentException("A filter needs a name without '|'.", nameof(name));
			if (extensions == null || extensions.Length == 0)
				throw new ArgumentException("A filter needs at least one extension.", nameof(extensions));
			var patterns = new List<string>(extensions.Length);
			foreach (string extension in extensions) {
				string trimmed = extension?.Trim() ?? "";
				if (trimmed.StartsWith("*.", StringComparison.Ordinal))
					trimmed = trimmed.Substring(2);
				else if (trimmed.StartsWith(".", StringComparison.Ordinal))
					trimmed = trimmed.Substring(1);
				if (trimmed.Length == 0 || trimmed.IndexOfAny(new[] { '|', ';', '/', '\\' }) >= 0)
					throw new ArgumentException("Not a file extension: " + extension, nameof(extensions));
				patterns.Add("*." + trimmed);
			}
			Name = name;
			Extensions = patterns;
		}

		public string Name { get; }

		/// <summary>The extensions as wildcard patterns (<c>*.cs</c>); <c>*.*</c> for every file.</summary>
		public IReadOnlyList<string> Extensions { get; }
	}

	/// <summary>The type list of a file dialog, as VisualStudio.Extensibility's DialogFilters.</summary>
	public sealed class DialogFilters
	{
		public DialogFilters(params DialogFilter[] filters)
		{
			if (filters == null || filters.Length == 0)
				throw new ArgumentException("At least one filter is required.", nameof(filters));
			foreach (DialogFilter filter in filters)
				ArgumentNullException.ThrowIfNull(filter, nameof(filters));
			Filters = filters;
		}

		public IReadOnlyList<DialogFilter> Filters { get; }

		/// <summary>The filter selected when the dialog opens (0-based).</summary>
		public int DefaultFilterIndex { get; init; }
	}

	/// <summary>What an open or save dialog starts with, as VisualStudio.Extensibility's FileDialogOptions; every part is optional.</summary>
	public sealed class FileDialogOptions
	{
		public string? Title { get; init; }

		public string? InitialDirectory { get; init; }

		/// <summary>The file name the dialog proposes.</summary>
		public string? InitialFileName { get; init; }

		/// <summary>The type list; every file when null.</summary>
		public DialogFilters? Filters { get; init; }
	}

	/// <summary>What a folder dialog starts with, as VisualStudio.Extensibility's FolderDialogOptions.</summary>
	public sealed class FolderDialogOptions
	{
		public string? Title { get; init; }

		public string? InitialDirectory { get; init; }
	}

	/// <summary>How background work reports progress, as VisualStudio.Extensibility's ProgressReporterOptions.</summary>
	public sealed class ProgressReporterOptions
	{
		/// <param name="isWorkCancellable">Whether the user may cancel the work; see <see cref="ProgressReporter.CancellationToken"/>.</param>
		public ProgressReporterOptions(bool isWorkCancellable = false)
		{
			IsWorkCancellable = isWorkCancellable;
		}

		public bool IsWorkCancellable { get; }
	}

	/// <summary>One progress update, as VisualStudio.Extensibility's ProgressStatus.</summary>
	public sealed class ProgressStatus
	{
		/// <param name="percentComplete">0 to 100, or null when the amount done is unknown.</param>
		/// <param name="description">What the work is doing now; optional.</param>
		public ProgressStatus(int? percentComplete, string? description = null)
		{
			if (percentComplete is < 0 or > 100)
				throw new ArgumentOutOfRangeException(nameof(percentComplete), "A percentage is between 0 and 100.");
			PercentComplete = percentComplete;
			Description = description;
		}

		public int? PercentComplete { get; }

		public string? Description { get; }
	}

	/// <summary>
	/// The IDE's progress entry for one piece of background work (its status bar), as VisualStudio.Extensibility's
	/// ProgressReporter. Dispose it when the work ends. May be used from any thread.
	/// </summary>
	public sealed class ProgressReporter : IProgress<ProgressStatus>, IDisposable
	{
		readonly CancellationTokenSource canceled = new();
		Hosting.IProgressSink? sink;

		internal ProgressReporter()
		{
		}

		internal void Attach(Hosting.IProgressSink progressSink) => sink = progressSink;

		/// <summary>Canceled when the user cancels the work (only for cancellable work); the work should then stop.</summary>
		public CancellationToken CancellationToken => canceled.Token;

		internal void Cancel()
		{
			try {
				canceled.Cancel();
			} catch (ObjectDisposedException) {
			}
		}

		public void Report(ProgressStatus value)
		{
			ArgumentNullException.ThrowIfNull(value);
			Volatile.Read(ref sink)?.Report(value.PercentComplete, value.Description);
		}

		/// <summary>Ends the IDE's progress entry; later reports are ignored.</summary>
		public void Dispose() => Interlocked.Exchange(ref sink, null)?.Dispose();
	}

	/// <summary>
	/// An entry an extension shows in the IDE's status bar (<see cref="ShellExtensibility.SetStatusBarItemAsync"/>): a short
	/// text, such as the interpreter a language uses, and the extension command a click runs.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record StatusBarItem(string Id, string Text)
	{
		/// <summary>Shown when the pointer rests on the entry.</summary>
		public string? Tooltip { get; init; }

		/// <summary>The extension's <see cref="Commands.Command"/> class a click runs; none when null.</summary>
		public Type? Command { get; init; }
		/// <summary>An icon drawn before <see cref="Text"/>; none when null. With an icon the text may be short or empty.</summary>
		public ImageMoniker? Icon { get; init; }
	}

	/// <summary>The shell area: prompts and other IDE-wide UI.</summary>
	public sealed class ShellExtensibility
	{
		readonly OpenDevelopExtensibility extensibility;

		internal ShellExtensibility(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>
		/// Shows a modal prompt with <paramref name="options"/>'s choices and returns the result of the one the user picks,
		/// or <see cref="PromptOptions{TResult}.DismissedReturns"/> when they close it. Cancelling the token closes the
		/// prompt; the result is then meaningless. Mirrors VisualStudio.Extensibility's ShowPromptAsync&lt;TResult&gt;;
		/// <c>PromptOptions.OKCancel</c> and the like give a <c>bool</c>.
		/// </summary>
		public Task<TResult> ShowPromptAsync<TResult>(string message, PromptOptions<TResult> options, CancellationToken cancellationToken)
			where TResult : struct
		{
			ArgumentNullException.ThrowIfNull(message);
			ArgumentNullException.ThrowIfNull(options);
			if (options.Choices == null || options.Choices.Count == 0)
				throw new ArgumentException("A prompt needs at least one choice.", nameof(options));
			if (options.DefaultChoiceIndex < 0 || options.DefaultChoiceIndex >= options.Choices.Count)
				throw new ArgumentOutOfRangeException(nameof(options), "DefaultChoiceIndex is outside the choices.");
			cancellationToken.ThrowIfCancellationRequested();
			var choices = new List<string>(options.Choices.Count);
			foreach (var choice in options.Choices)
				choices.Add(choice.Key.Text);
			if (options.Icon is { } icon && !Enum.IsDefined(icon))
				throw new ArgumentOutOfRangeException(nameof(options), "Not a prompt icon: " + icon);
			var request = new Hosting.PromptRequest(message, options.Title, choices, options.DefaultChoiceIndex, options.CancelChoiceIndex) { Icon = options.Icon };
			return MapAsync(extensibility.Host.ShowPromptAsync(request, cancellationToken), options, cancellationToken);
		}

		static async Task<TResult> MapAsync<TResult>(Task<int> chosen, PromptOptions<TResult> options, CancellationToken cancellationToken) where TResult : struct
		{
			int index = await Prompted(chosen, cancellationToken).ConfigureAwait(false);
			return index >= 0 && index < options.Choices.Count ? options.Choices[index].Value : options.DismissedReturns;
		}

		// A prompt the IDE failed to show surfaces as PromptException; cancellation stays cancellation.
		static async Task<T> Prompted<T>(Task<T> shown, CancellationToken cancellationToken)
		{
			try {
				return await shown.ConfigureAwait(false);
			} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
				throw;
			} catch (Exception ex) when (ex is not PromptException and not OperationCanceledException) {
				throw new PromptException("The IDE could not show the prompt: " + ex.Message, ex);
			}
		}

		/// <summary>
		/// Asks the user for a line of text; null when they dismiss the prompt. Mirrors VisualStudio.Extensibility's
		/// ShowPromptAsync with InputPromptOptions. Text that fails <see cref="InputPromptOptions.Validation"/> or
		/// <see cref="InputPromptOptions.ValidationCallback"/> is not returned: the prompt opens again with the text and the
		/// error message under the original message.
		/// </summary>
		public Task<string?> ShowPromptAsync(string message, InputPromptOptions options, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(message);
			ArgumentNullException.ThrowIfNull(options);
			System.Text.RegularExpressions.Regex? pattern = options.Validation?.Compile();
			cancellationToken.ThrowIfCancellationRequested();
			return PromptForTextAsync(message, options, pattern, cancellationToken);
		}

		async Task<string?> PromptForTextAsync(string message, InputPromptOptions options, System.Text.RegularExpressions.Regex? pattern, CancellationToken cancellationToken)
		{
			string? error = null;
			string? text = options.DefaultText;
			while (true) {
				text = await Prompted(extensibility.Host.ShowInputPromptAsync(new Hosting.InputPromptRequest(message, options.Title, text) { Error = error }, cancellationToken), cancellationToken).ConfigureAwait(false);
				if (text == null)
					return null;
				error = pattern != null && !pattern.IsMatch(text) ? options.Validation!.ErrorMessage : null;
				if (error == null && options.ValidationCallback != null)
					error = await options.ValidationCallback(text, cancellationToken).ConfigureAwait(false);
				if (error == null)
					return text;
			}
		}

		/// <summary>
		/// The instance of the tool window <typeparamref name="T"/> this extension created (the IDE creates one when the
		/// window is first shown), or null when none exists yet or it was closed. Mirrors VisualStudio.Extensibility's
		/// GetToolWindow&lt;T&gt;.
		/// </summary>
		public T? GetToolWindow<T>() where T : ToolWindows.ToolWindow
			=> extensibility.LiveToolWindows.TryGetValue(typeof(T), out var window) ? (T)window : null;

		/// <summary>
		/// Shows a modal dialog owned by the IDE whose body is <paramref name="content"/> (rendered and bound like a tool
		/// window's, in or out of process) and returns how the user closed it. The caller keeps ownership of the content.
		/// Cancelling the token closes the dialog.
		/// </summary>
		public Task<DialogResult> ShowDialogAsync(ToolWindows.RemoteUserControl content, string title, DialogOption options, CancellationToken cancellationToken)
		{
			if (content == null)
				throw new ArgumentNullException(nameof(content));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ShowDialogAsync(content.DataContext, content.Xaml, title ?? "", options, cancellationToken);
		}

		/// <summary>
		/// Shows <paramref name="item"/> in the IDE's status bar, or updates the entry with its <see cref="StatusBarItem.Id"/>,
		/// until <see cref="RemoveStatusBarItemAsync"/> or the end of the session. Clicking it runs its
		/// <see cref="StatusBarItem.Command"/>. Visual Studio's extensibility has no status bar entries.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task SetStatusBarItemAsync(StatusBarItem item, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(item);
			if (string.IsNullOrEmpty(item.Id))
				throw new ArgumentException("A status bar entry needs an id.", nameof(item));
			if (item.Command != null && !typeof(Commands.Command).IsAssignableFrom(item.Command))
				throw new ArgumentException("A status bar entry runs an extension command: " + item.Command.FullName, nameof(item));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SetStatusBarItemAsync(
				new Hosting.StatusBarItemInfo(item.Id, item.Text ?? "", item.Tooltip, item.Command?.FullName) { IconName = item.Icon?.Name }, cancellationToken);
		}

		/// <summary>Removes the status bar entry with this id (see <see cref="SetStatusBarItemAsync"/>); nothing happens when there is none.</summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task RemoveStatusBarItemAsync(string id, CancellationToken cancellationToken)
		{
			ArgumentException.ThrowIfNullOrEmpty(id);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.RemoveStatusBarItemAsync(id, cancellationToken);
		}

		/// <summary>Runs an IDE command as its menu item does; completes when the command (and any dialog it shows) is done.</summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task ExecuteCommandAsync(IdeCommand command, CancellationToken cancellationToken)
		{
			if (!Enum.IsDefined(command))
				throw new ArgumentOutOfRangeException(nameof(command));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ExecuteIdeCommandAsync(command, cancellationToken);
		}

		/// <summary>
		/// Closes the extension tool window whose type has this full name, as VS's CloseToolWindowAsync: one in the
		/// document area (<c>ToolWindowPlacement.DocumentWell</c>) is closed, a docked one (a pad) is hidden.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task CloseToolWindowAsync(string toolWindowType, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(toolWindowType))
				throw new ArgumentException("A tool window type name is required.", nameof(toolWindowType));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.CloseToolWindowAsync(toolWindowType, cancellationToken);
		}

		/// <summary>Puts <paramref name="text"/> on the system clipboard.</summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(text);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SetClipboardTextAsync(text, cancellationToken);
		}

		/// <summary>
		/// Shows the Terminal pad and starts <paramref name="request"/>'s program in it.
		/// <see cref="InvalidOperationException"/> when the IDE has no integrated terminal.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task OpenTerminalAsync(TerminalRequest request, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(request);
			if (string.IsNullOrEmpty(request.Executable))
				throw new ArgumentException("An executable is required.", nameof(request));
			if (string.IsNullOrEmpty(request.WorkingDirectory) || !System.IO.Path.IsPathFullyQualified(request.WorkingDirectory))
				throw new ArgumentException("The working directory must be fully qualified: " + request.WorkingDirectory, nameof(request));
			ArgumentNullException.ThrowIfNull(request.Arguments);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.OpenTerminalAsync(request, cancellationToken);
		}

		/// <summary>
		/// Types <paramref name="text"/> into the running terminal that <see cref="OpenTerminalAsync"/> started with
		/// <see cref="TerminalRequest.SessionKey"/> <paramref name="sessionKey"/>, as if the user had typed it (use <c>\r</c>
		/// for Enter), without showing or focusing its tab. Returns false when no such terminal is running, such as after
		/// its program has ended or the user has closed it. <see cref="InvalidOperationException"/> when the IDE has no
		/// integrated terminal.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task<bool> SendTerminalTextAsync(string sessionKey, string text, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(sessionKey))
				throw new ArgumentException("A terminal's session key is required.", nameof(sessionKey));
			ArgumentNullException.ThrowIfNull(text);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SendTerminalTextAsync(sessionKey, text, cancellationToken);
		}

		/// <summary>
		/// Attaches the IDE's debugger to the running process <paramref name="processId"/>, as Debug &gt; Attach to Process does.
		/// Returns when the debugger has attached. <see cref="InvalidOperationException"/> when the IDE already debugs the process or has
		/// no debugger.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task AttachDebuggerAsync(int processId, CancellationToken cancellationToken)
		{
			if (processId <= 0)
				throw new ArgumentOutOfRangeException(nameof(processId), processId, "A process id is positive.");
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.AttachDebuggerAsync(processId, cancellationToken);
		}

		/// <summary>
		/// Starts a debug session through a Debug Adapter Protocol adapter, such as debugpy for Python: the IDE starts
		/// <see cref="DebugAdapterLaunch.Executable"/>, speaks DAP with it over its standard input and output, sends it the
		/// user's breakpoints in files of <see cref="DebugAdapterLaunch.BreakpointExtensions"/> and the launch or attach
		/// configuration, and then runs the session as its own: Continue, the Step commands and Stop, the current line, and
		/// the Call Stack, Locals, Watch and Console pads. Returns once the adapter has accepted the configuration.
		/// <see cref="InvalidOperationException"/> when another such session is running, the workspace may not run programs,
		/// or the adapter refuses the configuration (its message says why).
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task StartDebugAdapterAsync(DebugAdapterLaunch launch, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(launch);
			launch.Validate();
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.StartDebugAdapterAsync(launch, cancellationToken);
		}

		/// <summary>
		/// Starts a debug session as <see cref="StartDebugAdapterAsync"/> does, and returns when it has ended: the program ended,
		/// the user stopped it, or the adapter ended. Another session can start then. For work that needs the whole run, such as
		/// reading the report of a test program.
		/// </summary>
		/// <param name="cancellationToken">Stops the session; the task is canceled when it has ended.</param>
		/// <returns>The program's exit code, or null when the adapter did not tell one, as for a session that the user stopped.</returns>
		/// <exception cref="InvalidOperationException">The session could not start, as for <see cref="StartDebugAdapterAsync"/>.</exception>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task<int?> RunDebugAdapterAsync(DebugAdapterLaunch launch, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(launch);
			launch.Validate();
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.RunDebugAdapterAsync(launch, cancellationToken);
		}

		/// <summary>
		/// Runs or debugs one file that needs no project, as Ctrl+F5 and F5 do in a folder workspace, also when a solution or
		/// nothing is open: a C# file-based app, or a file an extension's <see cref="FileRunner"/> takes, with the launch profile
		/// the user chose for it. The IDE saves the documents first and tells the user when the file cannot start. Completes
		/// when the IDE has taken the request. <see cref="InvalidOperationException"/> when nothing runs files of this kind.
		/// </summary>
		/// <param name="filePath">The file's full path.</param>
		/// <param name="debug">Whether to debug it or only run it.</param>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task StartFileAsync(string filePath, bool debug, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(filePath) || !System.IO.Path.IsPathFullyQualified(filePath))
				throw new ArgumentException("A full path is needed.", nameof(filePath));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.StartFileAsync(filePath, debug, cancellationToken);
		}

		/// <summary>
		/// Debugs a .NET program in another environment, such as a Linux container, with the IDE's own .NET debugger: every
		/// debugger window, breakpoint kind and step works as for a program on this machine, except what needs its process or
		/// its files here (Hot Reload, dumps, symbols found or decompiled by the IDE). A program that is started while others
		/// are debugged joins them. Returns once the program runs. <see cref="InvalidOperationException"/> when it could not be
		/// started; the message says why, with what the command wrote to its standard error.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task StartDotNetDebuggingAsync(DotNetDebugLaunch launch, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(launch);
			launch.Validate();
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.StartDotNetDebuggingAsync(launch, cancellationToken);
		}

		/// <summary>
		/// Attaches the IDE's .NET debugger to a program that runs in another environment. Stopping the session, or closing the IDE, leaves
		/// the program running. Source files are found in the open solution, also when the program was built elsewhere, as by a Dockerfile.
		/// Completes once the program's runtime has answered; fails with the reason when it does not.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task AttachDotNetDebuggerAsync(DotNetDebugAttach attach, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(attach);
			attach.Validate();
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.AttachDotNetDebuggerAsync(attach, cancellationToken);
		}

		/// <summary>
		/// The IDE's .NET debug adapter for Linux on an architecture, in a folder to copy into a running container before
		/// <see cref="AttachDotNetDebuggerAsync"/>. It has what images with either C library (glibc, musl) need.
		/// </summary>
		/// <param name="architecture"><c>arm64</c> or <c>x64</c>.</param>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task<DotNetDebugAdapter> PrepareDotNetDebugAdapterAsync(string architecture, CancellationToken cancellationToken)
		{
			if (architecture is not ("arm64" or "x64"))
				throw new ArgumentException("There is no debug adapter for the architecture '" + architecture + "'.", nameof(architecture));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.PrepareDotNetDebugAdapterAsync(architecture, cancellationToken);
		}

		/// <summary>Asks the user for an existing file; null when they cancel. Mirrors VisualStudio.Extensibility's ShowOpenFileDialogAsync.</summary>
		public Task<string?> ShowOpenFileDialogAsync(FileDialogOptions options, CancellationToken cancellationToken)
			=> First(ShowFileDialogAsync(Hosting.FileDialogKind.Open, options, cancellationToken));

		/// <summary>Asks the user for one or more existing files; null when they cancel.</summary>
		public Task<IReadOnlyList<string>?> ShowOpenMultipleFilesDialogAsync(FileDialogOptions options, CancellationToken cancellationToken)
			=> ShowFileDialogAsync(Hosting.FileDialogKind.OpenMultiple, options, cancellationToken);

		/// <summary>Asks the user where to save a file (confirming an overwrite); null when they cancel.</summary>
		public Task<string?> ShowSaveAsFileDialogAsync(FileDialogOptions options, CancellationToken cancellationToken)
			=> First(ShowFileDialogAsync(Hosting.FileDialogKind.Save, options, cancellationToken));

		/// <summary>Asks the user for a folder; null when they cancel. Mirrors VisualStudio.Extensibility's ShowOpenFolderDialogAsync.</summary>
		public Task<string?> ShowOpenFolderDialogAsync(FolderDialogOptions options, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(options);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ShowFolderPickerAsync(options.Title ?? "", options.InitialDirectory, cancellationToken);
		}

		// Validates synchronously, as the other members do; only the dialog itself is awaited.
		Task<IReadOnlyList<string>?> ShowFileDialogAsync(Hosting.FileDialogKind kind, FileDialogOptions options, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(options);
			var request = Hosting.FileDialogRequest.Create(kind, options);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ShowFileDialogAsync(request, cancellationToken);
		}

		static async Task<string?> First(Task<IReadOnlyList<string>?> files)
			=> await files.ConfigureAwait(false) is { Count: > 0 } chosen ? chosen[0] : null;

		/// <summary>
		/// Starts the IDE's progress entry for background work named <paramref name="workDisplayName"/>; it is not
		/// cancellable by the user. Mirrors VisualStudio.Extensibility's StartProgressReportingAsync.
		/// </summary>
		public Task<ProgressReporter> StartProgressReportingAsync(string workDisplayName, CancellationToken cancellationToken)
			=> StartProgressReportingAsync(workDisplayName, new ProgressReporterOptions(), cancellationToken);

		/// <summary>Starts the IDE's progress entry for background work, with <paramref name="options"/>.</summary>
		public Task<ProgressReporter> StartProgressReportingAsync(string workDisplayName, ProgressReporterOptions options, CancellationToken cancellationToken)
		{
			if (string.IsNullOrWhiteSpace(workDisplayName))
				throw new ArgumentException("The work needs a display name.", nameof(workDisplayName));
			ArgumentNullException.ThrowIfNull(options);
			cancellationToken.ThrowIfCancellationRequested();
			return StartAsync(workDisplayName, options, cancellationToken);
		}

		async Task<ProgressReporter> StartAsync(string workDisplayName, ProgressReporterOptions options, CancellationToken cancellationToken)
		{
			var reporter = new ProgressReporter();
			Hosting.IProgressSink sink = await extensibility.Host.StartProgressAsync(workDisplayName, options.IsWorkCancellable, reporter.Cancel, cancellationToken).ConfigureAwait(false);
			reporter.Attach(sink);
			return reporter;
		}

		/// <summary>
		/// Shows a new set of results in the Search Results window, the one Find References uses, as Find in Files does:
		/// add the matches as they are found, then dispose the writer. The window groups them by file (and project), shows
		/// each match's line highlighted, and opens the file at a match the user picks. When the user stops the search,
		/// <see cref="SearchResultsWriter.StopRequested"/> is cancelled.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public async Task<SearchResultsWriter> ShowSearchResultsAsync(string title, CancellationToken cancellationToken)
		{
			if (string.IsNullOrWhiteSpace(title))
				throw new ArgumentException("Search results need a title.", nameof(title));
			cancellationToken.ThrowIfCancellationRequested();
			var writer = new SearchResultsWriter();
			writer.Attach(await extensibility.Host.ShowSearchResultsAsync(title, writer.Stop, cancellationToken).ConfigureAwait(false));
			return writer;
		}

		/// <summary>
		/// <paramref name="text"/> with each <c>${res:Name}</c> replaced by the IDE's string resource of that name in the
		/// user's language, as command and tool window titles are; text without such tags comes back as it is.
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task<string> LocalizeAsync(string text, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(text);
			cancellationToken.ThrowIfCancellationRequested();
			return text.Contains("${", StringComparison.Ordinal) ? extensibility.Host.LocalizeAsync(text, cancellationToken) : Task.FromResult(text);
		}

		/// <summary>
		/// Calls <paramref name="changeHandler"/> on the thread pool after the user switched the IDE's UI language, until
		/// the result is disposed, so an extension that keeps texts it read with <see cref="LocalizeAsync"/> can read them
		/// again. Visual Studio has no such event: its UI language takes a restart, OpenDevelop's does not. A view model
		/// behind Remote UI must then raise PropertyChanged for each property that changed: the proxy does not pass on an
		/// all-properties (empty name) notification. Texts in XAML with <c>{core:Localize}</c> follow the switch by themselves.
		/// The notification travels on the host's setting-change channel (<c>IExtensibilityHost.UILanguageChangedId</c>).
		/// </summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public async Task<IDisposable> SubscribeUILanguageChangedAsync(Action changeHandler, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(changeHandler);
			cancellationToken.ThrowIfCancellationRequested();
			return await extensibility.Host.SubscribeSettingChangesAsync(id => {
				if (id == OpenDevelop.Extensibility.Hosting.IExtensibilityHost.UILanguageChangedId)
					_ = Task.Run(changeHandler);
			}, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>The IDE's name, version and copyright notice, for an extension that shows them (a start page, an About box).</summary>
		[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public Task<ProductInfo> GetProductInfoAsync(CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.GetProductInfoAsync(cancellationToken);
		}

		/// <summary>
		/// Hides the extension tool window whose type has this full name: a pad is hidden (showing it again brings back
		/// the same content), a document-area tool window is closed. Nothing happens when it is not shown.
		/// </summary>
		public Task HideToolWindowAsync(string toolWindowType, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(toolWindowType))
				throw new ArgumentException("A tool window type name is required.", nameof(toolWindowType));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.HideToolWindowAsync(toolWindowType, cancellationToken);
		}

		/// <summary>Shows the extension tool window whose type has this full name (see <c>ShowToolWindowAsync&lt;T&gt;</c>).</summary>
		public Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(toolWindowType))
				throw new ArgumentException("A tool window type name is required.", nameof(toolWindowType));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ShowToolWindowAsync(toolWindowType, activate, cancellationToken);
		}
	}
	/// <summary>
	/// A match to show in the Search Results window: <see cref="Length"/> characters at <see cref="Offset"/> in the text of
	/// <see cref="FilePath"/> as the IDE reads it (the open editor's text, or else the file on disk).
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record SearchMatch(string FilePath, int Offset, int Length);

	/// <summary>Adds matches to a set of search results; see <see cref="ShellExtensibility.ShowSearchResultsAsync"/>.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class SearchResultsWriter : IDisposable
	{
		readonly CancellationTokenSource stop = new();
		readonly CancellationToken stopToken;
		Hosting.ISearchResultsSink? sink;
		int disposed;

		internal SearchResultsWriter()
		{
			stopToken = stop.Token; // still usable after Dispose
		}

		internal void Attach(Hosting.ISearchResultsSink sink) => this.sink = sink;

		internal void Stop()
		{
			try {
				stop.Cancel();
			} catch (ObjectDisposedException) {
			}
		}

		/// <summary>Cancelled when the user stops the search in the Search Results window.</summary>
		public CancellationToken StopRequested => stopToken;

		/// <summary>Adds <paramref name="matches"/>; any thread. Matches added after <see cref="Dispose"/> are dropped.</summary>
		public void Add(IReadOnlyList<SearchMatch> matches)
		{
			ArgumentNullException.ThrowIfNull(matches);
			foreach (SearchMatch match in matches) {
				if (match == null || string.IsNullOrEmpty(match.FilePath) || !System.IO.Path.IsPathFullyQualified(match.FilePath))
					throw new ArgumentException("A match needs a full file path.", nameof(matches));
				if (match.Offset < 0 || match.Length < 0)
					throw new ArgumentOutOfRangeException(nameof(matches), "A match's offset and length cannot be negative.");
			}
			if (matches.Count > 0 && Volatile.Read(ref disposed) == 0)
				sink?.Add(matches);
		}

		/// <summary>Marks the results complete.</summary>
		public void Dispose()
		{
			if (Interlocked.Exchange(ref disposed, 1) != 0)
				return;
			sink?.Dispose();
			stop.Dispose();
		}
	}
}

namespace OpenDevelop.Extensibility
{
	using OpenDevelop.Extensibility.Shell;

	public static class ShellExtensibilityExtensions
	{
		/// <summary>The shell area of the IDE API.</summary>
		public static ShellExtensibility Shell(this OpenDevelopExtensibility extensibility)
		{
			if (extensibility == null)
				throw new ArgumentNullException(nameof(extensibility));
			return new ShellExtensibility(extensibility);
		}
	}

}
