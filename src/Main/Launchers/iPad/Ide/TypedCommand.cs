using System.IO;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Launchers.Browser;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>`dotnet build` and its relatives in a terminal.</summary>
sealed class TypedCommand : IRun
{
	readonly IProgramProcess command;

	/// <param name="receive">Called on any thread. The exit code comes last.</param>
	public TypedCommand(DotnetRun run, Action<RunMessage, string> receive)
	{
		command = DotnetInProcess.StartCommand(new ProgramProcessStart {
			Executable = "dotnet",
			Arguments = run.Arguments,
			WorkingDirectory = run.Folder,
			Environment = run.Environment.Select(variable => variable.Split('=', 2)).Select(parts => KeyValuePair.Create(parts[0], parts[1])),
			Output = ProgramOutput.Separate,
		});
		Task.Run(async () => {
			await Task.WhenAll(Show(command.StandardOutput!, RunMessage.Output), Show(command.StandardError!, RunMessage.Error));
			receive(RunMessage.Exit, (await command.Exit).ToString());
		});

		async Task Show(Stream stream, RunMessage kind)
		{
			using var reader = new StreamReader(stream);
			var buffer = new char[4096];
			while (await reader.ReadAsync(buffer) is > 0 and var length)
				receive(kind, new string(buffer, 0, length));
		}
	}

	public void Input(string? text) { }

	public void Debug(string message) { }

	public void Kill() => command.Kill(entireProcessTree: true);
}
