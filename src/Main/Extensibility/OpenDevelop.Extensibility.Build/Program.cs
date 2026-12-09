using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace OpenDevelop.Extensibility.Build
{
	/// <summary>
	/// <c>OpenDevelop.Extensibility.Build &lt;extension assembly&gt; &lt;output .addin&gt; [name=value;...]</c>: run after the
	/// extension's build by OpenDevelop.Extensibility.Build.targets. The optional third argument adds attributes to the
	/// root <c>AddIn</c> element (<c>$(OpenDevelopAddInAttributes)</c>), such as a built-in add-in's
	/// <c>addInManagerHidden="preinstalled"</c>.
	/// </summary>
	static class Program
	{
		static int Main(string[] args)
		{
			if (args.Length is < 2 or > 3) {
				Console.Error.WriteLine("usage: OpenDevelop.Extensibility.Build <extension assembly> <output .addin> [name=value;...]");
				return 2;
			}
			try {
				string assemblyPath = Path.GetFullPath(args[0]);
				var context = new ExtensionLoadContext(assemblyPath);
				// $(OpenDevelopAddInImports), passed by the build targets: other add-ins' assemblies this one uses.
				string[] imports = (Environment.GetEnvironmentVariable("OPENDEVELOP_ADDIN_IMPORTS") ?? string.Empty)
					// '|'-separated: MSBuild's Exec separates its environment variables with ';'.
					.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				var document = AddInManifestGenerator.Generate(context.LoadFromAssemblyPath(assemblyPath),
					args.Length == 3 ? AddInManifestGenerator.ParseAttributes(args[2]) : null, imports,
					// $(OpenDevelopAddInHostAssembly): one of the IDE's own assemblies, loaded from beside the IDE.
					isHostAssembly: string.Equals(Environment.GetEnvironmentVariable("OPENDEVELOP_HOST_ASSEMBLY"), "true", StringComparison.OrdinalIgnoreCase));
				string output = Path.GetFullPath(args[1]);
				Directory.CreateDirectory(Path.GetDirectoryName(output)!);
				string text = document.ToString() + Environment.NewLine;
				// Leave an unchanged file alone so incremental builds and file watchers see no change.
				if (!File.Exists(output) || File.ReadAllText(output) != text)
					File.WriteAllText(output, text);
				return 0;
			} catch (Exception ex) {
				// MSBuild shows "error XXX:" lines from Exec as build errors.
				// A contribution's static initializer fails inside reflection: report the cause, not the invocation wrapper.
				var cause = ex is System.Reflection.TargetInvocationException or TypeInitializationException ? ex.GetBaseException() : ex;
				Console.Error.WriteLine("error ODEXT001: " + cause.Message);
				return 1;
			}
		}

		/// <summary>
		/// Loads the extension and its private dependencies from its output folder, but shares the contracts (and
		/// anything else this tool already has) with the default context, so the extension's types derive from the
		/// same <see cref="Extension"/> and <see cref="Commands.Command"/> the generator inspects.
		/// </summary>
		sealed class ExtensionLoadContext(string assemblyPath) : AssemblyLoadContext(isCollectible: true)
		{
			readonly AssemblyDependencyResolver resolver = new(assemblyPath);
			readonly string directory = Path.GetDirectoryName(assemblyPath)!;
			// The build passes the project's compile references: the IDE assemblies an in-process extension uses
			// without copying them to its output folder.
			readonly Dictionary<string, string> references = (Environment.GetEnvironmentVariable("OPENDEVELOP_EXTENSION_REFERENCES") ?? string.Empty)
				.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.GroupBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(g => g.Key!, g => g.First(), StringComparer.OrdinalIgnoreCase);

			protected override Assembly? Load(AssemblyName assemblyName)
			{
				if (File.Exists(Path.Combine(AppContext.BaseDirectory, assemblyName.Name + ".dll")))
					return null;
				string? path = resolver.ResolveAssemblyToPath(assemblyName);
				if (path is null) {
					string local = Path.Combine(directory, assemblyName.Name + ".dll");
					path = File.Exists(local) ? local
						: references.TryGetValue(assemblyName.Name!, out var reference) && File.Exists(reference) ? reference
						: null;
				}
				return path is null ? null : LoadFromAssemblyPath(path);
			}
		}
	}
}
