using Microsoft.Build.Framework;

namespace OpenDevelop.Launchers.Build;

/// <summary>The SDK's Csc task, with the compiler run in this process.</summary>
public sealed class Csc : Microsoft.CodeAnalysis.BuildTasks.Csc
{
	protected override int ExecuteTool(string pathToTool, string responseFileCommands, string commandLineCommands)
		// Without a compilation the SDK's task starts nothing either; it gives the command line, which the XAML language server asks for.
		=> SkipCompilerExecution ? base.ExecuteTool(pathToTool, responseFileCommands, commandLineCommands)
			: InProcessCompiler.Run("csc.dll", responseFileCommands, line => LogEventsFromTextOutput(line, MessageImportance.High));
}
