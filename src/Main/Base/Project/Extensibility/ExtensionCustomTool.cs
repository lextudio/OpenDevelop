using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The legacy <see cref="ICustomTool"/> side of an OpenDevelop.Extensibility <see cref="CustomTool"/>
	/// (doc/technotes/extensibility-v2-design.md): reads the saved input, runs the tool off the main thread (in process or
	/// in the add-in host process) and writes its output beside the input as a dependent, auto-generated project item.
	/// </summary>
	public sealed class ExtensionCustomTool : ICustomTool
	{
		readonly Type toolType;
		readonly Func<Type, CustomToolInput, CancellationToken, Task<CustomToolOutput>> run;

		public ExtensionCustomTool(Type toolType, Func<Type, CustomToolInput, CancellationToken, Task<CustomToolOutput>> run)
		{
			this.toolType = toolType ?? throw new ArgumentNullException(nameof(toolType));
			this.run = run ?? throw new ArgumentNullException(nameof(run));
		}

		public static bool IsCustomTool(Type type) => ExtensionCommandFactory.IsCustomTool(type);

		public void GenerateCode(FileProjectItem item, CustomToolContext context)
		{
			SD.MainThread.VerifyAccess();
			string extension = GetCodeFileExtension(context.Project.FileName, context.Project.CreateCodeDomProvider()?.FileExtension);
			var input = new CustomToolInput(item.FileName, File.ReadAllText(item.FileName), context.OutputNamespace ?? string.Empty,
				context.Project.Language ?? string.Empty, extension) {
				CustomToolNamespace = item.GetEvaluatedMetadata("CustomToolNamespace") ?? string.Empty,
				ProjectFilePath = context.Project.FileName?.ToString() ?? string.Empty,
				SolutionFilePath = context.Project.ParentSolution?.FileName?.ToString() ?? string.Empty,
			};
			ClearReportedErrors(item.FileName);
			context.RunAsync(async () => {
				CustomToolOutput output;
				try {
					output = await run(toolType, input, CancellationToken.None).ConfigureAwait(false);
				} catch (Exception ex) {
					// A tool fails by throwing; from the add-in host it arrives as a remote invocation exception whose
					// message is the tool's. Report it where a build error would be, not only in the log.
					LoggingService.Warn(ex);
					string message = GetFailureMessage(ex);
					SD.MainThread.InvokeAsyncAndForget(() => ReportFailure(item, context, message));
					return;
				}
				SD.MainThread.InvokeAsyncAndForget(() => {
					try {
						Write(item, context, output);
					} catch (Exception ex) {
						LoggingService.Error(ex);
						ReportFailure(item, context, ex.Message);
					}
				});
			});
		}

		// The Error List tasks shown for each input file's last failed run, replaced by its next run.
		static readonly Dictionary<string, List<SDTask>> reportedErrors = new(StringComparer.OrdinalIgnoreCase);

		static void ClearReportedErrors(string inputFileName)
		{
			if (!reportedErrors.Remove(inputFileName, out var tasks))
				return;
			// TaskService.Remove ignores a task a build already cleared from the list.
			foreach (var task in tasks)
				TaskService.Remove(task);
		}

		static void ReportFailure(FileProjectItem item, CustomToolContext context, string message)
		{
			context.MessageView.AppendLine("Custom tool '" + item.CustomTool + "' failed for " + item.FileName + ":");
			context.MessageView.AppendLine(message);
			ClearReportedErrors(item.FileName);
			var tasks = ParseErrors(message, item.FileName)
				.Select(e => new SDTask(FileName.Create(e.FileName), e.Text, e.Column, e.Line, e.IsWarning ? TaskType.Warning : TaskType.Error) { Tag = item.CustomTool })
				.ToList();
			TaskService.AddRange(tasks);
			reportedErrors[item.FileName] = tasks;
			SD.Workbench.GetPad("ICSharpCode.SharpDevelop.Gui.ErrorListPad")?.BringPadToFront();
		}

		/// <summary>The tool's own message: without the wrappers a task, a synchronous wait or the remote call add.</summary>
		public static string GetFailureMessage(Exception exception)
		{
			while (exception is AggregateException { InnerExceptions.Count: 1 } aggregate)
				exception = aggregate.InnerExceptions[0];
			while (exception is System.Reflection.TargetInvocationException { InnerException: not null } invocation)
				exception = invocation.InnerException;
			return string.IsNullOrWhiteSpace(exception.Message) ? exception.GetType().Name : exception.Message.Trim();
		}

		/// <summary>One reported problem of a failed run.</summary>
		public readonly record struct CustomToolError(string FileName, int Line, int Column, string Text, bool IsWarning);

		static readonly Regex errorLine = new(@"^(?<file>.+?)\((?<line>\d+),(?<column>\d+)\):\s*(?<kind>error|warning)\s*:\s*(?<text>.*)$",
			RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

		/// <summary>
		/// The problems in a failed run's message: every <c>file(line,column): error: text</c> line (the compiler format T4
		/// and most tools use) at its place, a relative file name taken beside the input; a message with none of them is one
		/// error on the input file.
		/// </summary>
		public static IReadOnlyList<CustomToolError> ParseErrors(string message, string inputFileName)
		{
			var errors = new List<CustomToolError>();
			string directory = Path.GetDirectoryName(inputFileName) ?? string.Empty;
			foreach (string rawLine in (message ?? string.Empty).Split('\n')) {
				Match match = errorLine.Match(rawLine.TrimEnd('\r'));
				if (!match.Success)
					continue;
				string file = match.Groups["file"].Value.Trim();
				if (!Path.IsPathRooted(file))
					file = Path.GetFullPath(Path.Combine(directory, file));
				errors.Add(new CustomToolError(file, int.Parse(match.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture),
					int.Parse(match.Groups["column"].Value, System.Globalization.CultureInfo.InvariantCulture), match.Groups["text"].Value.Trim(),
					string.Equals(match.Groups["kind"].Value, "warning", StringComparison.OrdinalIgnoreCase)));
			}
			if (errors.Count == 0)
				errors.Add(new CustomToolError(inputFileName, 0, 0, string.IsNullOrWhiteSpace(message) ? "The custom tool failed." : message.Trim(), false));
			return errors;
		}

		/// <summary>The project's code file extension with its dot: its CodeDom provider's, else the one its project file names, else empty.</summary>
		public static string GetCodeFileExtension(string projectFileName, string codeDomExtension)
		{
			if (!string.IsNullOrEmpty(codeDomExtension))
				return codeDomExtension.StartsWith(".", StringComparison.Ordinal) ? codeDomExtension : "." + codeDomExtension;
			string projectExtension = Path.GetExtension(projectFileName ?? string.Empty);
			return projectExtension.EndsWith("proj", StringComparison.OrdinalIgnoreCase) && projectExtension.Length > ".proj".Length
				? projectExtension.Substring(0, projectExtension.Length - "proj".Length).ToLowerInvariant()
				: string.Empty;
		}

		/// <summary>The output's path: the item's recorded <c>LastGenOutput</c>, else the input's name with the output's suffix.</summary>
		public static string GetOutputFileName(string inputFileName, string lastGenOutput, string fileNameSuffix)
		{
			string directory = Path.GetDirectoryName(inputFileName);
			// Only a file name: a project's metadata never sends the output out of the input's folder.
			lastGenOutput = string.IsNullOrEmpty(lastGenOutput) ? null : Path.GetFileName(lastGenOutput.Replace('\\', '/'));
			if (!string.IsNullOrEmpty(lastGenOutput) && lastGenOutput.EndsWith(fileNameSuffix, StringComparison.OrdinalIgnoreCase))
				return Path.Combine(directory, lastGenOutput);
			return Path.Combine(directory, Path.GetFileNameWithoutExtension(inputFileName) + fileNameSuffix);
		}

		static void Write(FileProjectItem item, CustomToolContext context, CustomToolOutput output)
		{
			string lastGenOutput = item.GetEvaluatedMetadata("LastGenOutput");
			string outputFileName = GetOutputFileName(item.FileName, lastGenOutput, output.FileNameSuffix);
			FileProjectItem existing = context.Project.FindFile(FileName.Create(outputFileName));
			if (existing != null && !string.Equals(existing.DependentUpon, Path.GetFileName(item.FileName), StringComparison.OrdinalIgnoreCase)
				&& !string.Equals(lastGenOutput, Path.GetFileName(outputFileName), StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException(outputFileName + " already belongs to the project and was not generated from " + item.FileName + ".");
			FileUtility.ObservedSave(fileName => File.WriteAllText(fileName, output.Text, Encoding.UTF8), FileName.Create(outputFileName), FileErrorPolicy.Inform);
			context.EnsureOutputFileIsInProject(item, outputFileName);
			SD.ParserService.ParseAsync(FileName.Create(outputFileName), new StringTextSource(output.Text)).FireAndForget();
		}
	}
}
