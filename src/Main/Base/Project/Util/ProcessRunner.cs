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
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

using System.Threading.Tasks;
using ICSharpCode.Core;
using Microsoft.Win32.SafeHandles;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Util;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop
{
	[Flags]
	public enum ProcessCreationFlags
	{
		None = 0,
		/// <summary>
		/// Creates a new console instead of inheriting the parent console.
		/// </summary>
		CreateNewConsole = 0x00000010,
		/// <summary>
		/// Launches a console application without a console window.
		/// </summary>
		CreateNoWindow = 0x08000000
	}
	
	public interface IProcessRunner : IDisposable
	{
		Task<int> RunInOutputPadAsync(IOutputCategory outputCategory, string program, params string[] arguments);
		string WorkingDirectory { get; set; }
		ProcessCreationFlags CreationFlags { get; set; }
		IDictionary<string, string> EnvironmentVariables { get; }
		bool RedirectStandardOutput { get; set; }
		bool RedirectStandardError { get; set; }
		bool RedirectStandardOutputAndErrorToSingleStream { get; set; }
		
		void Start(string program, params string[] arguments);
		void StartCommandLine(string commandLine);
		void Kill();
		Task WaitForExitAsync();
		
		Stream StandardOutput { get; }
		Stream StandardError { get; }
		StreamReader OpenStandardOutputReader();
		StreamReader OpenStandardErrorReader();
	}
	
	/// <summary>
	/// Class for starting external processes.
	/// Very similar to System.Diagnostics.Process, but supports binary stdout/stderr (not only text),
	/// and allows using the same pipe for both stdout and stderr.
	/// 
	/// Also, implements an interface to support mocking in unit tests.
	/// </summary>
	public class ProcessRunner : IProcessRunner, IDisposable
	{
	public static Encoding OemEncoding {
		get {
			if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
				return Encoding.UTF8;
			return NativeMethods.OemEncoding;
		}
	}

	static bool IsWindowsPlatform {
		get { return RuntimeInformation.IsOSPlatform(OSPlatform.Windows); }
	}

		#region Native methods
		[DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
		static extern unsafe char** CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string lpCmdLine, out int pNumArgs);
		
		[DllImport("kernel32.dll")]
		static extern IntPtr LocalFree(IntPtr hMem);
		#endregion
		
		#region CommandLine <-> Argument Array
		/// <summary>
		/// Decodes a command line into an array of arguments according to the CommandLineToArgvW rules.
		/// </summary>
		/// <remarks>
		/// Command line parsing rules:
		/// - 2n backslashes followed by a quotation mark produce n backslashes, and the quotation mark is considered to be the end of the argument.
		/// - (2n) + 1 backslashes followed by a quotation mark again produce n backslashes followed by a quotation mark.
		/// - n backslashes not followed by a quotation mark simply produce n backslashes.
		/// </remarks>
		public static unsafe string[] CommandLineToArgumentArray(string commandLine)
		{
			if (string.IsNullOrEmpty(commandLine))
				return new string[0];

			if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
				return ManagedCommandLineToArgumentArray(commandLine);

			int numberOfArgs;
			char** arr = CommandLineToArgvW(commandLine, out numberOfArgs);
			if (arr == null)
				throw new Win32Exception();
			try {
				string[] result = new string[numberOfArgs];
				for (int i = 0; i < numberOfArgs; i++) {
					result[i] = new string(arr[i]);
				}
				return result;
			} finally {
				// Free memory obtained by CommandLineToArgW.
				LocalFree(new IntPtr(arr));
			}
		}

		static string[] ManagedCommandLineToArgumentArray(string commandLine)
		{
			// Replicates CommandLineToArgvW parsing rules in managed code:
			// - Arguments separated by whitespace
			// - Quotes group arguments
			// - 2n backslashes + " → n backslashes + end quote
			// - (2n+1) backslashes + " → n backslashes + literal "
			var args = new List<string>();
			var sb = new System.Text.StringBuilder();
			int i = 0;
			while (i < commandLine.Length)
			{
				// Skip whitespace
				if (char.IsWhiteSpace(commandLine[i]))
				{
					i++;
					continue;
				}
				sb.Clear();
				bool inQuotes = false;
				bool hasArgument = false;
				while (i < commandLine.Length)
				{
					char c = commandLine[i];
					if (c == '"')
					{
						int backslashCount = 0;
						int j = i - 1;
						while (j >= 0 && commandLine[j] == '\\')
						{
							backslashCount++;
							j--;
						}
						// The backslashes are in the argument already; half of them (rounded down) stay.
						sb.Length -= backslashCount - backslashCount / 2;
						if (backslashCount % 2 == 0)
						{
							// Even backslashes: quote is a delimiter, and "" is an empty argument
							hasArgument = true;
							inQuotes = !inQuotes;
						}
						else
						{
							// Odd backslashes: quote is literal
							sb.Append('"');
						}
						i++;
					}
					else if (!inQuotes && char.IsWhiteSpace(c))
					{
						break;
					}
					else
					{
						sb.Append(c);
						i++;
					}
				}
				if (hasArgument || sb.Length > 0)
					args.Add(sb.ToString());
			}
			return args.ToArray();
		}
		
		static readonly char[] charsNeedingQuoting = { ' ', '\t', '\n', '\v', '"' };
		
		/// <summary>
		/// Escapes a set of arguments according to the CommandLineToArgvW rules.
		/// </summary>
		/// <remarks>
		/// Command line parsing rules:
		/// - 2n backslashes followed by a quotation mark produce n backslashes, and the quotation mark is considered to be the end of the argument.
		/// - (2n) + 1 backslashes followed by a quotation mark again produce n backslashes followed by a quotation mark.
		/// - n backslashes not followed by a quotation mark simply produce n backslashes.
		/// </remarks>
		public static string ArgumentArrayToCommandLine(params string[] arguments)
		{
			if (arguments == null)
				return null;
			StringBuilder b = new StringBuilder();
			for (int i = 0; i < arguments.Length; i++) {
				if (i > 0)
					b.Append(' ');
				AppendArgument(b, arguments[i]);
			}
			return b.ToString();
		}
		
		static void AppendArgument(StringBuilder b, string arg)
		{
			if (arg.Length > 0 && arg.IndexOfAny(charsNeedingQuoting) < 0) {
				b.Append(arg);
			} else {
				b.Append('"');
				for (int j = 0; ; j++) {
					int backslashCount = 0;
					while (j < arg.Length && arg[j] == '\\') {
						backslashCount++;
						j++;
					}
					if (j == arg.Length) {
						b.Append('\\', backslashCount * 2);
						break;
					} else if (arg[j] == '"') {
						b.Append('\\', backslashCount * 2 + 1);
						b.Append('"');
					} else {
						b.Append('\\', backslashCount);
						b.Append(arg[j]);
					}
				}
				b.Append('"');
			}
		}
		#endregion
		
		#region RunInOutputPad
		public async Task<int> RunInOutputPadAsync(IOutputCategory outputCategory, string program, params string[] arguments)
		{
			RedirectStandardOutputAndErrorToSingleStream = true;
			Start(program, arguments);
			StringBuilder printedCommandLine = new StringBuilder();
			if (WorkingDirectory != null) {
				printedCommandLine.Append(WorkingDirectory);
				printedCommandLine.Append("> ");
			}
			printedCommandLine.Append(CommandLine);
			outputCategory.AppendLine(printedCommandLine.ToString());
			
			using (TextReader reader = OpenStandardOutputReader()) {
				var writer = new MessageViewCategoryTextWriter(outputCategory);
				var buffer = new char[4096];
				int read;
				while ((read = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
					await writer.WriteAsync(buffer, 0, read);
			}
			await WaitForExitAsync();
			outputCategory.AppendLine(StringParser.Parse("${res:XML.MainMenu.ToolMenu.ExternalTools.ExitedWithCode} " + this.ExitCode));
			return this.ExitCode;
		}
		#endregion
		
		#region Start Info Properties
		/// <summary>
		/// Gets or sets the process's working directory.
		/// </summary>
		public string WorkingDirectory { get; set; }
		
		ProcessCreationFlags creationFlags = ProcessCreationFlags.CreateNoWindow;
		
		public ProcessCreationFlags CreationFlags {
			get { return creationFlags; }
			set { creationFlags = value; }
		}
		
		IDictionary<string, string> environmentVariables;
		
		public IDictionary<string, string> EnvironmentVariables {
			get {
				if (environmentVariables == null) {
					environmentVariables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
					foreach (DictionaryEntry e in Environment.GetEnvironmentVariables()) {
						environmentVariables.Add((string)e.Key, (string)e.Value);
					}
				}
				return environmentVariables;
			}
		}
		
		public string CommandLine { get; private set; }
		
		public bool RedirectStandardOutput { get; set; }
		public bool RedirectStandardError { get; set; }
		
		/// <summary>
		/// Gets whether to use a single stream for both stdout and stderr.
		/// </summary>
		public bool RedirectStandardOutputAndErrorToSingleStream { get; set; }
		#endregion
		
	#region Start
	bool wasStarted;
	Process process;
	
	public void Start(string program, params string[] arguments)
		{
			StringBuilder commandLine = new StringBuilder();
			AppendArgument(commandLine, program);
			if (arguments != null) {
				for (int i = 0; i < arguments.Length; i++) {
					commandLine.Append(' ');
					AppendArgument(commandLine, arguments[i]);
				}
			}
			StartCommandLine(commandLine.ToString());
		}
		
		public void StartCommandLine(string commandLine)
		{
			lock (lockObj) {
				if (wasStarted)
					throw new InvalidOperationException();
				DoStart(commandLine);
			}
		}
		
		/// <summary>
		/// Starts the process through <see cref="Process"/> on every platform. A handle of our own pipe must never be
		/// inheritable while some other process may start: that process would inherit it, and the reader would wait for the
		/// end of the output until that unrelated process ended too. <see cref="Process"/> makes the handles inheritable
		/// only inside the lock that all its starts share, so nothing else started here can pick them up.
		/// </summary>
		protected virtual void DoStart(string commandLine)
		{
			this.CommandLine = commandLine;

			var startInfo = new ProcessStartInfo {
				UseShellExecute = false,
				// A GUI process has no console to share, so a console program gets a window of its own without this flag.
				CreateNoWindow = (this.CreationFlags & ProcessCreationFlags.CreateNoWindow) == ProcessCreationFlags.CreateNoWindow,
				WorkingDirectory = this.WorkingDirectory,
			};
			SetCommand(startInfo, commandLine);
			if (environmentVariables != null) {
				// The dictionary is the whole environment, so a variable the caller removed stays removed.
				startInfo.Environment.Clear();
				foreach (var pair in environmentVariables)
					startInfo.Environment[pair.Key] = pair.Value;
			}

			if (!RedirectStandardOutputAndErrorToSingleStream) {
				startInfo.RedirectStandardOutput = this.RedirectStandardOutput;
				startInfo.RedirectStandardError = this.RedirectStandardError;
				process = Process.Start(startInfo);
				if (RedirectStandardOutput)
					standardOutput = process.StandardOutput.BaseStream;
				if (RedirectStandardError)
					standardError = process.StandardError.BaseStream;
			} else {
				SafeFileHandle.CreateAnonymousPipe(out SafeFileHandle read, out SafeFileHandle write);
				try {
					startInfo.StandardOutputHandle = write;
					startInfo.StandardErrorHandle = write;
					process = Process.Start(startInfo);
				} catch {
					read.Dispose();
					throw;
				} finally {
					// The process has its own copies; the reader sees the end only when ours is closed too.
					write.Dispose();
				}
				standardOutput = standardError = new FileStream(read, FileAccess.Read);
			}
			wasStarted = true;
		}

		static void SetCommand(ProcessStartInfo startInfo, string commandLine)
		{
			if (IsWindowsPlatform) {
				// A Windows program parses its command line itself, so it gets the text as it was given.
				string text = commandLine.TrimStart();
				int end = text.StartsWith('"') ? text.IndexOf('"', 1) : text.IndexOfAny(new[] { ' ', '\t' }) - 1;
				if (end < 0)
					end = text.Length - 1;
				startInfo.FileName = text.Substring(0, end + 1).Trim('"');
				startInfo.Arguments = text.Substring(end + 1).TrimStart();
			} else {
				string[] args = CommandLineToArgumentArray(commandLine);
				startInfo.FileName = args.FirstOrDefault();
				foreach (string argument in args.Skip(1))
					startInfo.ArgumentList.Add(argument);
			}
			if (string.IsNullOrEmpty(startInfo.FileName))
				throw new InvalidOperationException("No program specified");
		}
		#endregion
		
		public void Dispose()
		{
			standardOutput?.Dispose();
			standardError?.Dispose();
			process?.Dispose();
		}
		
		#region HasExited / ExitCode / Kill
		public bool HasExited {
			get { return WaitForExit(0); }
		}
		
		/// <summary>
		/// Gets the process exit code.
		/// </summary>
		public int ExitCode {
			get {
				if (!WaitForExit(0))
					throw new InvalidOperationException("Process has not yet exited");
				return exitCode; // WaitForExit has the side effect of setting exitCode
			}
		}
		
		/// <summary>
		/// Sends the kill signal to the process.
		/// Does not wait for the process to complete to exit after being killed.
		/// </summary>
		public void Kill()
		{
			if (!wasStarted)
				throw new InvalidOperationException("Process was not started");
			process.Kill();
		}
		#endregion
		
		#region WaitForExit
		bool hasExited;
		int exitCode;
		
		public void WaitForExit()
		{
			WaitForExit(Timeout.Infinite);
		}
		
		public bool WaitForExit(int millisecondsTimeout)
		{
			if (hasExited)
				return true;
			if (!wasStarted)
				throw new InvalidOperationException("Process was not yet started");
			if (process.WaitForExit(millisecondsTimeout)) {
				exitCode = process.ExitCode;
				hasExited = true;
			}
			return hasExited;
		}

		readonly object lockObj = new object();
		
		/// <summary>
		/// Asynchronously waits for the process to exit.
		/// </summary>
		public async Task WaitForExitAsync()
		{
			if (hasExited)
				return;
			if (!wasStarted)
				throw new InvalidOperationException("Process was not yet started");
			await process.WaitForExitAsync().ConfigureAwait(false);
			exitCode = process.ExitCode;
			hasExited = true;
		}
		#endregion
		
		#region StandardOutput/StandardError
		Stream standardOutput;
		Stream standardError;
		
		public Stream StandardOutput {
			get { return standardOutput ?? throw new InvalidOperationException(wasStarted ? "stdout was not redirected" : "Process not yet started"); }
		}

		public Stream StandardError {
			get { return standardError ?? throw new InvalidOperationException(wasStarted ? "stderr was not redirected" : "Process not yet started"); }
		}
		
		/// <summary>
		/// Opens a text reader around the standard output.
		/// </summary>
		public StreamReader OpenStandardOutputReader()
		{
			return new StreamReader(this.StandardOutput, OemEncoding);
		}
		
		/// <summary>
		/// Opens a text reader around the standard error.
		/// </summary>
		public StreamReader OpenStandardErrorReader()
		{
			return new StreamReader(this.StandardError, OemEncoding);
		}
		#endregion
	}
}
