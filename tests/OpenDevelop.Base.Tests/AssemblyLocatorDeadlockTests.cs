using System.Diagnostics;
using ICSharpCode.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The add-in tree's assembly resolver against threads that load the same assembly at the same time
/// (https://github.com/lextudio/OpenDevelop/issues/46).
///
/// Each scenario runs in a process of its own: a deadlock there leaves runtime load locks held for good,
/// which would hang every later assembly load of the test process. The child also needs an application
/// folder with an assembly its host manifest does not list, as only such a file reaches the resolver.
/// </summary>
public class AssemblyLocatorDeadlockTests
{
	/// <summary>Scenarios of the child process. It exits with 0 when every thread got the same assembly.</summary>
	const string Program = """
		using System;
		using System.IO;
		using System.Reflection;
		using System.Runtime.Loader;
		using System.Threading;

		static class Program
		{
			static readonly string file = Path.Combine(AppContext.BaseDirectory, "LateDependency.dll");
			static readonly ManualResetEventSlim resolving = new ManualResetEventSlim();
			static readonly ManualResetEventSlim loading = new ManualResetEventSlim();
			static readonly Barrier bothResolving = new Barrier(2);

			static int Main(string[] args)
			{
				bool twoResolvers = args[0] == "TwoResolvers";
				// Subscribed before the locator, so these run first and line the threads up.
				AppDomain.CurrentDomain.AssemblyResolve += (sender, e) => {
					if (!IsLate(e.Name))
						return null;
					if (twoResolvers) {
						bothResolving.SignalAndWait();
					} else {
						resolving.Set();
						loading.Wait();
					}
					return null;
				};
				AppDomain.CurrentDomain.AssemblyLoad += (sender, e) => {
					if (!IsLate(e.LoadedAssembly.FullName))
						return;
					// The runtime holds the load lock here. Give the resolving thread time to reach its
					// own load of the file before the locator's handler runs on this thread.
					loading.Set();
					Thread.Sleep(1000);
				};
				Assembly.Load("ICSharpCode.Core").GetType("ICSharpCode.Core.AssemblyLocator", true)
					.GetMethod("Init", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);

				Assembly first = null, second = null;
				var resolver = new Thread(() => first = Assembly.Load("LateDependency, Version=1.0.0.0"));
				var other = new Thread(() => {
					if (twoResolvers) {
						second = Assembly.Load("LateDependency, Version=1.0.0.0");
					} else {
						resolving.Wait();
						second = AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
					}
				});
				resolver.Start();
				other.Start();
				resolver.Join();
				other.Join();

				Console.WriteLine("first: " + first.Location + ", second: " + second.Location);
				return ReferenceEquals(first, second) && first.Location == file ? 0 : 1;
			}

			static bool IsLate(string name) => name.StartsWith("LateDependency,", StringComparison.Ordinal);
		}
		""";

	[Theory]
	// One thread loads the file directly while another resolves it: the startup hang of issue 46.
	[InlineData("LoadDuringResolve")]
	// Two threads resolve the same file together: both must get the one copy of the application folder.
	[InlineData("TwoResolvers")]
	public async Task ConcurrentLoadsOfOneAssembly_FinishWithTheSameAssembly(string scenario)
	{
		var token = TestContext.Current.CancellationToken;
		var directory = Directory.CreateTempSubdirectory("AssemblyLocator-").FullName;
		try {
			File.Copy(typeof(AddIn).Assembly.Location, Path.Combine(directory, "ICSharpCode.Core.dll"));
			Emit(directory, "LateDependency", OutputKind.DynamicallyLinkedLibrary,
				"[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")] public class Marker { }");
			var host = Emit(directory, "LocatorHost", OutputKind.ConsoleApplication, Program);
			// Lists the two assemblies the host may find by itself and leaves LateDependency to the resolver.
			await File.WriteAllTextAsync(Path.ChangeExtension(host, ".deps.json"), """
				{
				  "runtimeTarget": { "name": ".NETCoreApp,Version=v11.0" },
				  "targets": { ".NETCoreApp,Version=v11.0": {
				    "LocatorHost/1.0.0": { "runtime": { "LocatorHost.dll": {} } },
				    "ICSharpCode.Core/1.0.0": { "runtime": { "ICSharpCode.Core.dll": {} } }
				  } },
				  "libraries": {
				    "LocatorHost/1.0.0": { "type": "project", "serviceable": false, "sha512": "" },
				    "ICSharpCode.Core/1.0.0": { "type": "project", "serviceable": false, "sha512": "" }
				  }
				}
				""", token);
			var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
			await File.WriteAllTextAsync(Path.ChangeExtension(host, ".runtimeconfig.json"), $$"""
				{ "runtimeOptions": { "framework": { "name": "Microsoft.NETCore.App", "version": "{{Path.GetFileName(runtime)}}" } } }
				""", token);

			// <root>/shared/Microsoft.NETCore.App/<version> is the running runtime; start the child on the same one.
			var dotnet = Path.Combine(runtime, "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
			var start = new ProcessStartInfo(Path.GetFullPath(dotnet)) {
				RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
			};
			start.ArgumentList.Add(host);
			start.ArgumentList.Add(scenario);
			using var process = Process.Start(start)!;
			var output = process.StandardOutput.ReadToEndAsync(token);
			var error = process.StandardError.ReadToEndAsync(token);
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
			timeout.CancelAfter(TimeSpan.FromSeconds(30));
			var finished = true;
			try {
				await process.WaitForExitAsync(timeout.Token);
			} catch (OperationCanceledException) {
				finished = false;
				process.Kill(entireProcessTree: true);
				await process.WaitForExitAsync(CancellationToken.None);
				token.ThrowIfCancellationRequested();
			}

			Assert.True(finished, "The threads loading one assembly deadlocked: " + await error);
			Assert.True(process.ExitCode == 0, $"Exit code {process.ExitCode}: {await output}{await error}");
		} finally {
			Directory.Delete(directory, recursive: true);
		}
	}

	static string Emit(string directory, string name, OutputKind kind, string source)
	{
		var compilation = CSharpCompilation.Create(name,
			new[] { CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken) },
			ManagedReferences.TrustedPlatform().Select(path => MetadataReference.CreateFromFile(path)),
			new CSharpCompilationOptions(kind));
		var path = Path.Combine(directory, name + ".dll");
		var result = compilation.Emit(path, cancellationToken: TestContext.Current.CancellationToken);
		Assert.True(result.Success, string.Join("\n", result.Diagnostics));
		return path;
	}
}
