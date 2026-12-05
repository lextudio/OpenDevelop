using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.ContainerManager
{
	public sealed class ProcessCommandRunner : ICommandRunner
	{
		public async Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
		{
			var psi = new ProcessStartInfo(executable) {
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				RedirectStandardInput = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			foreach (var a in arguments)
				psi.ArgumentList.Add(a);
			using var process = new Process { StartInfo = psi };
			try {
				process.Start();
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) {
				throw new ContainerOperationException($"Cannot start '{executable}': {ex.Message}");
			}
			process.StandardInput.Close();
			var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
			var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
			try {
				await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
				throw;
			}
			return new CommandResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
		}
	}
}
