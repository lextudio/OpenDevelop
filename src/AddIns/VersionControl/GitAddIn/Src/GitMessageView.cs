// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Views;

namespace ICSharpCode.GitAddIn
{
	/// <summary>The Git category of the Output window, through the new API's output channel.</summary>
	public static class GitMessageView
	{
		static OutputChannel channel;
		static string exitedWithCode = "Exited with code:";

		/// <summary>Opens the channel; until then git still runs, without output. Called once at startup.</summary>
		public static async Task InitializeAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
		{
			exitedWithCode = await extensibility.Shell().LocalizeAsync("${res:XML.MainMenu.ToolMenu.ExternalTools.ExitedWithCode}", cancellationToken);
			channel = await extensibility.Views().Output.CreateOutputChannelAsync("Git", cancellationToken);
		}

		/// <summary>
		/// Runs <paramref name="program"/> and writes its command line, its output and error (as they come) and its exit
		/// code to the channel, as the Output window shows external tools; returns the exit code.
		/// </summary>
		public static async Task<int> RunAsync(string workingDirectory, string program, string[] arguments)
		{
			var info = new ProcessStartInfo(program) {
				WorkingDirectory = workingDirectory,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			foreach (string argument in arguments)
				info.ArgumentList.Add(argument);
			using Process process = Process.Start(info);
			await WriteLineAsync(workingDirectory + "> " + program + " " + string.Join(" ", arguments.Select(Quote)));
			await Task.WhenAll(PumpAsync(process.StandardOutput), PumpAsync(process.StandardError));
			await process.WaitForExitAsync();
			await WriteLineAsync(exitedWithCode + " " + process.ExitCode);
			return process.ExitCode;
		}

		static string Quote(string argument) => argument.Length == 0 || argument.Any(char.IsWhiteSpace) ? "\"" + argument + "\"" : argument;

		static async Task PumpAsync(StreamReader reader)
		{
			string line;
			while ((line = await reader.ReadLineAsync()) != null)
				await WriteLineAsync(line);
		}

		static Task WriteLineAsync(string text) => channel?.WriteLineAsync(text) ?? Task.CompletedTask;
	}
}
