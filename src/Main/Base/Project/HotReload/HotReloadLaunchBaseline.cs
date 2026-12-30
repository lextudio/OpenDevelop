#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using ProtocolHotReloadDeltaStatus = ICSharpCode.SharpDevelop.LanguageServices.Protocol.HotReloadDeltaStatus;

namespace ICSharpCode.SharpDevelop.Project.HotReload;

/// <summary>
/// Copies the exact PE and portable PDB selected for launch before the target process starts.
/// This deliberately lives on the IDE side of the protocol: the Roslyn host owns compilations,
/// while only the IDE knows which output file the launch path will execute.
/// </summary>
public static class HotReloadLaunchBaseline
{
	/// <summary>Copies the launch inputs synchronously, before the caller starts the debuggee.</summary>
	public static bool TrySnapshot(HotReloadProjectId project, string assemblyPath,
		out HotReloadBaselineRequest? request, out string diagnostic)
	{
		if (project is null)
			throw new ArgumentNullException(nameof(project));
		request = null;
		if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath)) {
			diagnostic = "The selected launch assembly does not exist: " + assemblyPath;
			return false;
		}
		// An apphost launch: the baseline is the application's managed assembly beside it.
		assemblyPath = ManagedModuleFor(assemblyPath) ?? assemblyPath;
		var pdbPath = Path.ChangeExtension(assemblyPath, ".pdb");
		if (!File.Exists(pdbPath)) {
			diagnostic = "The selected launch portable PDB does not exist: " + pdbPath;
			return false;
		}
		try {
			request = new HotReloadBaselineRequest(project, File.ReadAllBytes(assemblyPath), File.ReadAllBytes(pdbPath));
			diagnostic = string.Empty;
			return true;
		} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is BadImageFormatException) {
			diagnostic = "Could not snapshot the launch assembly and PDB: " + ex.Message;
			return false;
		}
	}

	/// <summary>
	/// The managed module a launch runs. An SDK project normally launches its apphost (a native
	/// executable: no extension on macOS/Linux, .exe on Windows), which carries no metadata; the
	/// application's code is the same-named .dll beside it. Null when neither is managed.
	/// </summary>
	public static string? ManagedModuleFor(string launchPath)
	{
		if (IsManagedAssembly(launchPath))
			return launchPath;
		// Extension-less apphost (macOS/Linux) first: for "Foo.Bar" the assembly is "Foo.Bar.dll", and
		// ChangeExtension would find an unrelated "Foo.dll". Then the Windows "Foo.exe" -> "Foo.dll".
		var beside = launchPath + ".dll";
		if (IsManagedAssembly(beside))
			return beside;
		beside = Path.ChangeExtension(launchPath, ".dll");
		return !string.Equals(beside, launchPath, StringComparison.OrdinalIgnoreCase) && IsManagedAssembly(beside) ? beside : null;
	}

	static bool IsManagedAssembly(string path)
	{
		try {
			if (!File.Exists(path))
				return false;
			using var stream = File.OpenRead(path);
			using var reader = new System.Reflection.PortableExecutable.PEReader(stream);
			return reader.HasMetadata;
		} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is BadImageFormatException) {
			return false;
		}
	}

	/// <summary>Sends the baseline, once more when the host ends meanwhile, as it does when the solution is opened again: the
	/// protocol starts another host for the next request, and a baseline that is sent twice only replaces itself.</summary>
	public static async Task<HotReloadDeltaResponse> SendAsync(IRoslynLanguageProtocol protocol,
		HotReloadBaselineRequest request, CancellationToken cancellationToken)
	{
		if (protocol is null)
			throw new ArgumentNullException(nameof(protocol));
		if (request is null)
			throw new ArgumentNullException(nameof(request));
		try {
			return await protocol.RoslynHotReloadCaptureBaselineAsync(request, cancellationToken).ConfigureAwait(false);
		} catch (IOException ex) when (!cancellationToken.IsCancellationRequested) {
			LoggingService.Info("Hot Reload: the baseline is sent once more: " + ex.Message);
			return await protocol.RoslynHotReloadCaptureBaselineAsync(request, cancellationToken).ConfigureAwait(false);
		}
	}

	public static async Task<HotReloadDeltaResponse> CaptureAsync(IRoslynLanguageProtocol protocol,
		HotReloadProjectId project, string assemblyPath, CancellationToken cancellationToken)
	{
		if (protocol is null)
			throw new ArgumentNullException(nameof(protocol));
		if (project is null)
			throw new ArgumentNullException(nameof(project));
		if (!TrySnapshot(project, assemblyPath, out var request, out var diagnostic))
			return Failed(diagnostic);
		return await SendAsync(protocol, request!, cancellationToken).ConfigureAwait(false);
	}

	static HotReloadDeltaResponse Failed(string message) =>
		new(ProtocolHotReloadDeltaStatus.Failed, null, message);
}
