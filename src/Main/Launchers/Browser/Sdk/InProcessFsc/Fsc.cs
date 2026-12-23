using System.Reflection;
using FSharp.Compiler.CodeAnalysis;
using FSharp.Compiler.Diagnostics;
using Microsoft.Build.Framework;
using Microsoft.FSharp.Control;

namespace OpenDevelop.Launchers.Build;

/// <summary>The SDK's Fsc task, with the compiler run in this process through its service: fsc.dll itself ends the process when a program has errors.</summary>
public sealed class Fsc : FSharp.Build.Fsc
{
	public override int ExecuteTool(string pathToTool, string responseFileCommands, string commandLineCommands)
	{
		string[] arguments = ["fsc.dll", .. ReadResponseFile(responseFileCommands)];
		MethodInfo create = typeof(FSharpChecker).GetMethod(nameof(FSharpChecker.Create))!; // All of its many parameters are optional.
		var checker = (FSharpChecker)create.Invoke(null, new object?[create.GetParameters().Length])!;
		var (messages, failure) = FSharpAsync.RunSynchronously(checker.Compile(arguments, null), null, null);
		foreach (FSharpDiagnostic message in messages)
			Report(message);
		if (failure != null && !Log.HasLoggedErrors)
			Log.LogError("{0}", failure.Value);
		return failure == null && !messages.Any(message => message.Severity.IsError) ? 0 : 1;
	}

	/// <summary>An argument a line, some in quotation marks, as fsc reads it.</summary>
	static IEnumerable<string> ReadResponseFile(string text)
	{
		foreach (string line in text.Split('\n').Select(line => line.Trim('\r', ' ')).Where(line => line.Length > 0))
			yield return line.Length > 1 && line[0] == '"' && line[^1] == '"' ? line[1..^1] : line;
	}

	void Report(FSharpDiagnostic message)
	{
		if (message.Severity.IsError)
			Log.LogError(null, message.ErrorNumberText, null, message.FileName, message.StartLine, message.StartColumn + 1, message.EndLine, message.EndColumn + 1, "{0}", message.Message);
		else if (message.Severity.IsWarning)
			Log.LogWarning(null, message.ErrorNumberText, null, message.FileName, message.StartLine, message.StartColumn + 1, message.EndLine, message.EndColumn + 1, "{0}", message.Message);
		else
			Log.LogMessage(MessageImportance.Normal, "{0}", message.Message);
	}
}
