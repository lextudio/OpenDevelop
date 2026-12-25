#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;

namespace Debugger.AddIn.Service.Dap
{
	/// <summary>What tells whether edits can be applied to a program that runs in another Linux environment, such as a container.</summary>
	/// <param name="AcceptsEdits">Whether it was started with <c>DOTNET_MODIFIABLE_ASSEMBLIES=debug</c>, which cannot be set later.</param>
	/// <param name="Assembly">The path of its main assembly there.</param>
	/// <param name="Mvid">The build that assembly is; null when it could not be read.</param>
	public sealed record ElsewhereProgram(bool AcceptsEdits, string Assembly, Guid? Mvid)
	{
		/// <summary>
		/// Run by <c>sh</c> as the program's user, who alone may read its environment. Of that only the one variable is passed on.
		/// Prints it, the executable, the working directory and the command line, one per line. Argument: the process id.
		/// </summary>
		public const string Script = """
			p=/proc/$1
			e=$(tr '\0\n' '\n ' < "$p/environ") || exit 1
			m=
			while read -r l; do case "$l" in DOTNET_MODIFIABLE_ASSEMBLIES=*) m=${l#*=};; esac; done <<END
			$e
			END
			echo "$m"
			readlink "$p/exe" || exit 1
			readlink "$p/cwd" || exit 1
			tr '\0\n' '\n ' < "$p/cmdline"
			""";

		static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
		const int LargestAssembly = 64 * 1024 * 1024;

		/// <summary>Reads it through <paramref name="arguments"/> of <paramref name="executable"/>, which run a command there. Throws when that fails.</summary>
		public static async Task<ElsewhereProgram> ReadAsync(IProgramProcessStarter starter, string executable, IReadOnlyList<string> arguments, int processId, CancellationToken cancellationToken = default,
			IReadOnlyDictionary<string, string>? toolEnvironment = null)
		{
			var environment = DapSession.WithToolEnvironment(toolEnvironment);
			var text = await RunAsync("sh", "-c", Script.ReplaceLineEndings("\n"), "sh", processId.ToString(System.Globalization.CultureInfo.InvariantCulture)).ConfigureAwait(false);
			var (acceptsEdits, assembly) = Parse(Encoding.UTF8.GetString(text));
			Guid? mvid = null;
			try {
				mvid = ReadMvid(new MemoryStream(await RunAsync("cat", assembly).ConfigureAwait(false)));
			} catch (Exception ex) when (ex is IOException or BadImageFormatException or InvalidOperationException) {
				// Such as a program published as a single file
			}
			return new ElsewhereProgram(acceptsEdits, assembly, mvid);

			async Task<byte[]> RunAsync(params string[] command)
			{
				using var process = starter.Start(new ProgramProcessStart { Executable = executable, Arguments = arguments.Concat(command).ToArray(), Environment = environment, RedirectInput = true, Output = ProgramOutput.OutputOnly });
				using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				limit.CancelAfter(Timeout);
				try {
					process.StandardInput!.Dispose();
					var output = new MemoryStream();
					var buffer = new byte[81920];
					int read;
					while ((read = await process.StandardOutput!.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0) {
						output.Write(buffer, 0, read);
						if (output.Length > LargestAssembly)
							throw new IOException("The answer is too long.");
					}
					int code = await process.Exit.WaitAsync(limit.Token).ConfigureAwait(false);
					return code == 0 ? output.ToArray() : throw new IOException($"{command[0]} ended with code {code}.");
				} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
					throw new IOException($"{command[0]} did not answer in {Timeout.TotalSeconds:0} seconds.");
				} finally {
					if (!process.WaitForExit(0))
						process.Kill(entireProcessTree: true);
				}
			}
		}

		public static (bool AcceptsEdits, string Assembly) Parse(string output)
		{
			var lines = output.Split('\n');
			if (lines.Length < 4)
				throw new IOException("The program's state could not be read.");
			string program = lines[1];
			if (program.EndsWith("/dotnet", StringComparison.Ordinal))
				program = lines.Skip(4).FirstOrDefault(a => a.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) ?? throw new IOException("The program's assembly is not on its command line.");
			else
				program += ".dll";
			return (AreEditsAllowed(lines[0]), program.StartsWith('/') ? program : lines[2].TrimEnd('/') + "/" + program);
		}

		public const string NotStartedForEdits = "the program was not started with DOTNET_MODIFIABLE_ASSEMBLIES=debug in its environment.";

		/// <param name="modifiableAssemblies">The value of DOTNET_MODIFIABLE_ASSEMBLIES; the runtime compares it without regard to case.</param>
		public static bool AreEditsAllowed(string? modifiableAssemblies) => string.Equals(modifiableAssemblies, "debug", StringComparison.OrdinalIgnoreCase);

		static Guid ReadMvid(Stream assembly)
		{
			using var reader = new PEReader(assembly);
			var metadata = reader.GetMetadataReader();
			return metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
		}

		/// <summary>The one of <paramref name="outputs"/>, assemblies on this machine, that is the same build; otherwise why there is none, or why it takes no edits.</summary>
		public string? FindOutput(IEnumerable<string> outputs, out string? reason)
		{
			reason = null;
			string name = Assembly.Substring(Assembly.LastIndexOf('/') + 1);
			var built = outputs.Where(o => string.Equals(Path.GetFileName(o), name, StringComparison.OrdinalIgnoreCase)).ToList();
			if (built.Count == 0)
				reason = $"no project of the open solution builds {name}.";
			else if (!AcceptsEdits)
				reason = NotStartedForEdits;
			else if (Mvid == null)
				reason = $"{Assembly} could not be read there.";
			else if (built.FirstOrDefault(IsSameBuild) is { } output)
				return output;
			else
				reason = $"{Assembly} is not the build that is in the project's output folder here.";
			return null;
		}

		bool IsSameBuild(string output)
		{
			try {
				using var file = File.OpenRead(output);
				return ReadMvid(file) == Mvid;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException) {
				return false;
			}
		}
	}
}
