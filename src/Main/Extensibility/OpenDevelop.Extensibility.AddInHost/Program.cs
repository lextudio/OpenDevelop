using System;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Remoting;

// Usage: OpenDevelop.Extensibility.AddInHost --pipe <name> --assembly <full path of the extension assembly>
// Exit codes: 0 the IDE disconnected, 2 bad arguments, 3 the extension or the connection failed.
string? pipeName = null, assemblyPath = null;
for (int i = 0; i + 1 < args.Length; i += 2) {
	switch (args[i]) {
		case "--pipe": pipeName = args[i + 1]; break;
		case "--assembly": assemblyPath = args[i + 1]; break;
	}
}
if (string.IsNullOrEmpty(pipeName) || string.IsNullOrEmpty(assemblyPath) || !Path.IsPathFullyQualified(assemblyPath)) {
	Console.Error.WriteLine("Usage: OpenDevelop.Extensibility.AddInHost --pipe <name> --assembly <full path>");
	return 2;
}

try {
	// The contracts (OpenDevelop.Extensibility) and their dependencies come from this host's folder, so the extension
	// and the host share one copy; the extension's own dependencies resolve from its folder.
	var resolver = new AssemblyDependencyResolver(assemblyPath);
	AssemblyLoadContext.Default.Resolving += (context, name) =>
		resolver.ResolveAssemblyToPath(name) is { } path ? context.LoadFromAssemblyPath(path) : null;
	Assembly extension = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);

	await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
	await pipe.ConnectAsync(30_000);
	await ExtensionProcess.RunAsync(pipe, extension);
	return 0;
} catch (Exception ex) {
	Console.Error.WriteLine(ex);
	return 3;
}
