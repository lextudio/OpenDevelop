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
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Gui;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.PackageManagement.Scripting
{
	/// <summary>
	/// Opens the Package Manager Console as a pwsh session in the integrated Terminal, which owns the PTY, rendering and
	/// lifecycle while this extension supplies the package commands. The window itself only says so, or why it could not.
	/// </summary>
	[Contribution]
	public sealed class PackageManagementConsolePad : ToolWindow
	{
		static readonly object launchSync = new object();
		static readonly Dictionary<string, Task> pendingLaunches = new Dictionary<string, Task>();

		public override ToolWindowConfiguration ToolWindowConfiguration => new("${res:AddIns.PackageManagement.ConsolePad.Title}") {
			Placement = ToolWindowPlacement.Bottom,
			Icon = "PadIcons.Output",
			AllowAutoCreation = false,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => {
				var message = new TextBlock { Text = PackageManagementText.Get("Console.Opening", "Opening the Package Management Console in the terminal...") };
				OpenTerminalAsync(message).FireAndForget();
				return message;
			}, cancellationToken);

		static async Task OpenTerminalAsync(TextBlock message)
		{
			try {
				await OpenConsoleAsync();
			} catch (Exception ex) {
				message.Text = PackageManagementText.Format("Console.StartFailed", "Package Manager Console could not start pwsh: {0}", ex.Message);
			}
		}

		public static Task OpenConsoleAsync()
		{
			var project = (SD.ProjectService?.CurrentProject ?? SD.ProjectService?.CurrentSolution?.Projects.FirstOrDefault())?.FileName?.ToString();
			var sessionKey = "package-management:" + (string.IsNullOrWhiteSpace(project) ? "<no-project>" : Path.GetFullPath(project));
			lock (launchSync) {
				if (pendingLaunches.TryGetValue(sessionKey, out var pending) && !pending.IsCompleted)
					return pending;
				return pendingLaunches[sessionKey] = OpenConsoleCoreAsync(project, sessionKey);
			}
		}

		static async Task OpenConsoleCoreAsync(string project, string sessionKey)
		{
			var terminal = SD.Services.GetService(typeof(ITerminalHost)) as ITerminalHost;
			if (terminal == null)
				throw new InvalidOperationException("The integrated Terminal add-in is unavailable.");
			var script = Path.Combine(Path.GetDirectoryName(typeof(PackageManagementConsolePad).Assembly.Location), "Scripts", "OpenDevelop.PackageManagement.ps1");
			if (!File.Exists(script))
				throw new FileNotFoundException("Package Manager Console startup script is missing.", script);
			var environment = new Dictionary<string, string>();
			if (!string.IsNullOrWhiteSpace(project))
				environment["OPENDEVELOP_PACKAGE_PROJECT"] = project;
			await terminal.OpenTerminalAsync(new TerminalLaunchRequest {
					Executable = FindPwsh(),
					// -File runs in a child script scope, which would discard the package functions
					// before the interactive prompt appears. Dot-source them in the pwsh global
					// command scope instead.
					Arguments = new[] { "-NoLogo", "-NoExit", "-Command", ". '" + script.Replace("'", "''") + "'" },
					WorkingDirectory = string.IsNullOrWhiteSpace(project) ? SD.ProjectService?.CurrentSolution?.Directory?.ToString() : Path.GetDirectoryName(project),
					// The terminal host reuses a live named session. Include the selected project in
					// that identity so switching projects never reactivates a session with stale cwd
					// or OPENDEVELOP_PACKAGE_PROJECT.
					Title = string.IsNullOrWhiteSpace(project) ? "Package Manager Console" : "Package Manager Console — " + Path.GetFileNameWithoutExtension(project),
					SessionKey = sessionKey,
					Environment = environment,
			});
		}

		static string FindPwsh()
		{
			var candidates = OperatingSystem.IsWindows()
				? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe"), "pwsh.exe" }
				: new[] {
					// Homebrew and the Microsoft PowerShell 7 installer put pwsh in different places;
					// neither is guaranteed to be on the IDE's PATH.
					"/opt/homebrew/bin/pwsh", "/usr/local/bin/pwsh", "/usr/bin/pwsh",
					"/usr/local/microsoft/powershell/7/pwsh", "/opt/microsoft/powershell/7/pwsh",
					"pwsh"
				};
			return candidates.FirstOrDefault(File.Exists) ?? candidates.Last();
		}
	}
}
