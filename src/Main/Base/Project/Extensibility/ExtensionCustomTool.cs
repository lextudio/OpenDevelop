using System;
using System.IO;
using System.Text;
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
			context.Run(() => {
				CustomToolOutput output = run(toolType, input, CancellationToken.None).GetAwaiter().GetResult();
				SD.MainThread.InvokeAsyncAndForget(() => {
					try {
						Write(item, context, output);
					} catch (Exception ex) {
						LoggingService.Error(ex);
						context.MessageView.AppendLine("Custom tool '" + item.CustomTool + "' failed: " + ex.Message);
					}
				});
			});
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
			string outputFileName = GetOutputFileName(item.FileName, item.GetEvaluatedMetadata("LastGenOutput"), output.FileNameSuffix);
			FileProjectItem existing = context.Project.FindFile(FileName.Create(outputFileName));
			if (existing != null && !string.Equals(existing.DependentUpon, Path.GetFileName(item.FileName), StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException(outputFileName + " already belongs to the project and was not generated from " + item.FileName + ".");
			FileUtility.ObservedSave(fileName => File.WriteAllText(fileName, output.Text, Encoding.UTF8), FileName.Create(outputFileName), FileErrorPolicy.Inform);
			context.EnsureOutputFileIsInProject(item, outputFileName);
			SD.ParserService.ParseAsync(FileName.Create(outputFileName), new StringTextSource(output.Text)).FireAndForget();
		}
	}
}
