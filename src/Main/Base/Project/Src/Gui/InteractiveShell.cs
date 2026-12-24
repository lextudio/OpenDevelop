#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Project.Sdk;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// A language's interactive shell, such as F# Interactive: one session in the Terminal pad, a program that the <c>dotnet</c> of the SDK
/// selected in Options runs. The members are called on the main thread.
/// </summary>
public abstract class InteractiveShell
{
	/// <summary>The title of its terminal, and what messages call it.</summary>
	public abstract string Name { get; }

	/// <summary>The arguments of <c>dotnet</c> that start it.</summary>
	protected abstract IReadOnlyList<string> Arguments { get; }

	/// <summary>What to type into the program to run <paramref name="code"/> (its lines end with \n), without the last Enter (\r).</summary>
	protected abstract string ToEntry(string code);

	string SessionKey => "interactive:" + Name;

	/// <summary>Shows the session and gives it the keyboard; starts it when it does not run.</summary>
	public Task<bool> ShowAsync() => OpenAsync(activate: true);

	/// <summary>
	/// Runs the editor's selection. Without one, runs the caret's line and moves the caret to the next, so that repeating the command walks
	/// through a file. The keyboard stays in the editor.
	/// </summary>
	public async Task ExecuteAsync(ITextEditor editor)
	{
		string code = editor.SelectedText;
		if (editor.SelectionLength == 0) {
			var line = editor.Document.GetLineByNumber(editor.Caret.Line);
			code = editor.Document.GetText(line);
			if (line.LineNumber < editor.Document.LineCount)
				editor.JumpTo(line.LineNumber + 1, 1);
		}
		code = Normalize(code);
		if (code.Length > 0 && await OpenAsync(activate: false))
			SD.GetService<ITerminalHost>()?.SendText(SessionKey, ToEntry(code) + "\r");
	}

	async Task<bool> OpenAsync(bool activate)
	{
		if (!WorkspaceTrust.Demand(TrustCapability.RunProgram)) {
			SD.MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.RunProgram));
			return false;
		}
		if (SD.GetService<ITerminalHost>() is not { } terminal) {
			SD.MessageService.ShowError($"{Name} runs in the Terminal, and the Terminal add-in is not available.");
			return false;
		}
		if (DotNetSdkService.ResolveEffectiveSdk() is not { } sdk) {
			SD.MessageService.ShowError($"No supported .NET SDK (10 or later) is selected in Tools > Options > .NET SDK, so {Name} cannot start.");
			return false;
		}
		try {
			await terminal.OpenTerminalAsync(new TerminalLaunchRequest {
				Executable = sdk.DotnetExecutablePath,
				Arguments = Arguments,
				WorkingDirectory = WorkingDirectory,
				Title = Name,
				SessionKey = SessionKey,
				Environment = DotNetSdkService.GetEnvironmentVariablesFor(sdk),
				Activate = activate,
			});
			return true;
		} catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) {
			SD.MessageService.ShowError($"{Name} could not be started: {ex.Message}");
			return false;
		}
	}

	/// <summary>The folder of the solution, or the open folder; else that of the active file.</summary>
	static string? WorkingDirectory
		=> SD.ProjectService.CurrentSolution?.Directory.ToString() ?? Path.GetDirectoryName(SD.Workbench.ActiveViewContent?.PrimaryFileName?.ToString());

	/// <summary>With \n for every line end, without blank lines around it and without the indentation that all lines share.</summary>
	internal static string Normalize(string code)
	{
		var lines = code.ReplaceLineEndings("\n").Split('\n').SkipWhile(string.IsNullOrWhiteSpace).ToList();
		while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
			lines.RemoveAt(lines.Count - 1);
		if (lines.Count == 0)
			return "";
		// A selection often starts behind the indentation of its first line.
		var rest = lines.Skip(1).Where(line => !string.IsNullOrWhiteSpace(line)).Select(Indentation).ToList();
		int first = Indentation(lines[0]);
		int shared = first > 0 ? rest.Append(first).Min() : 0;
		return string.Join("\n", lines.Select(line => line[Math.Min(shared, Indentation(line))..].TrimEnd()));

		static int Indentation(string line) => Regex.Match(line, @"^[ \t]*").Length;
	}
}
