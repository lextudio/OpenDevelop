#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>The decompiled C# files of an assembly as one ZIP file.</summary>
	static class SourceArchive
	{
		/// <summary>As that of a NuGet package, with the version that people know.</summary>
		internal static string FileNameFor(DecompiledAssembly assembly) => WholeProjectDecompiler.CleanUpFileName(assembly.Name + "." + assembly.DisplayVersion, ".zip");

		/// <summary>Decompiles what is not decompiled yet, and packs all files into a folder named after the assembly.</summary>
		/// <returns>The archive, and the files that could not be decompiled, each with the reason: they are not in it.</returns>
		internal static async Task<(byte[] Content, IReadOnlyDictionary<string, string> Failures)> CreateAsync(DecompiledAssembly assembly, int threads, IProgress<DecompileProgress>? progress, CancellationToken cancellationToken)
		{
			var failures = await assembly.DecompileAllAsync(threads, progress, cancellationToken).ConfigureAwait(false);
			var content = new MemoryStream();
			string folder = WholeProjectDecompiler.CleanUpDirectoryName(assembly.Name);
			await Task.Run(() => {
				using var archive = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true);
				foreach (var file in assembly.Files.Where(file => !failures.ContainsKey(file.RelativePath))) {
					cancellationToken.ThrowIfCancellationRequested();
					// Not CreateEntryFromFile: the files in the cache are read-only, and the entry would be too.
					using var target = archive.CreateEntry(folder + "/" + file.RelativePath.Replace('\\', '/')).Open();
					using var source = File.OpenRead(assembly.FullPath(file));
					source.CopyTo(target);
				}
			}, cancellationToken).ConfigureAwait(false);
			return (content.ToArray(), failures);
		}
	}

	/// <summary>In the menu of an open assembly's Source node, where the user cannot reach the IDE's files otherwise.</summary>
	[Contribution]
	public sealed class DownloadSourceCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AssemblyProjects.DownloadSource}") {
			Placements = [CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ReadOnlySourceNode")],
			// ShellContextKey.OwnerActions: "download" with an IFileDownload.
			VisibleWhen = ActivationConstraint.ClientContext("OpenDevelop.OwnerActions", "(^|;)download(;|$)"),
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await OpenAssemblyNode.GetSelectedAsync(context, cancellationToken) is not { Assembly: var assembly } entry || SD.GetService<IFileDownload>() is not { } download)
				return;
			string message;
			try {
				byte[] content;
				IReadOnlyDictionary<string, string> failures;
				using (var reporter = await Extensibility.Shell().StartProgressReportingAsync(assembly.Name, new ProgressReporterOptions(isWorkCancellable: true), cancellationToken)) {
					using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, reporter.CancellationToken, entry.Closing.Token);
					(content, failures) = await SourceArchive.CreateAsync(assembly, OpenAssemblies.Threads, new Progress(reporter), linked.Token);
				}
				await SD.MainThread.InvokeAsync(() => download.Download(SourceArchive.FileNameFor(assembly), content));
				if (failures.Count == 0)
					return;
				foreach (var (file, reason) in failures)
					LoggingService.Warn($"Not in the download of {assembly.AssemblyFile}: {file}: {reason}");
				message = StringParser.Parse("${res:AssemblyProjects.DownloadedWithout}", new StringTagPair("Count", failures.Count.ToString()));
			} catch (OperationCanceledException) {
				return;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				message = ex.Message;
			}
			await Extensibility.Shell().ShowPromptAsync(message, PromptOptions.ErrorConfirm, cancellationToken);
		}

		sealed class Progress(ProgressReporter reporter) : IProgress<DecompileProgress>
		{
			int percent = -1;

			public void Report(DecompileProgress value)
			{
				int now = (int)(100L * value.Done / Math.Max(1, value.Total));
				if (Interlocked.Exchange(ref percent, now) != now)
					reporter.Report(new ProgressStatus(now, $"{value.Done} / {value.Total}"));
			}
		}
	}
}
