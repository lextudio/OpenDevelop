using Debugger.AddIn.Service.Dap;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What debugging a program in a running container needs on this side: its source paths and the adapter's files.</summary>
public sealed class ElsewhereDebuggingTests : IDisposable
{
	readonly string root = Directory.CreateTempSubdirectory("od-elsewhere-").FullName;

	public void Dispose() => Directory.Delete(root, true);

	string Write(string relative, string text = "")
	{
		string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, text);
		return path;
	}

	[Fact]
	public void AProjectBuiltByADockerfile_IsFoundByItsAssemblyInfo()
	{
		string app = Write("App/App.csproj"), program = Write("App/Program.cs"), library = Write("Lib/Lib.csproj"), other = Write("Lib/Program.cs"), shared = Write("Shared/Common.cs");
		var map = new ElsewhereSourceMap(new[] { app, library });
		Assert.Null(map.ToHere("/src/App/Program.cs"));
		map.Learn(new[] { "/src/App/Program.cs", "/src/Shared/Common.cs", "/src/App/obj/Release/net10.0/App.AssemblyInfo.cs", "/libs/x/Program.cs", "/libs/x/obj/Release/net10.0/Lib.AssemblyInfo.cs" });

		Assert.Equal(program, map.ToHere("/src/App/Program.cs"));
		Assert.Equal(other, map.ToHere("/libs/x/Program.cs"));
		Assert.Equal(shared, map.ToHere("/src/Shared/Common.cs"));
		Assert.Equal("/src/App/Program.cs", map.ToThere(program));
		Assert.Equal("/libs/x/Program.cs", map.ToThere(other));
		Assert.Equal("/src/Shared/Common.cs", map.ToThere(shared));
		// Not the program's, or not on this machine
		Assert.Null(map.ToThere(Write("App/New.cs")));
		Assert.Null(map.ToHere("/src/App/Gone.cs"));
		Assert.Null(map.ToHere("/_/src/Library/Program.cs"));
	}

	[Fact]
	public void AProjectCopiedIntoAFolderOfAnotherName_KeepsItsNeighboursApart()
	{
		string app = Write("App/App.csproj"), program = Write("App/Program.cs");
		Write("Shared/Common.cs");
		var map = new ElsewhereSourceMap(new[] { app });
		map.Learn(new[] { "/src/obj/Release/net10.0/App.AssemblyInfo.cs", "/src/Program.cs" });
		Assert.Equal(program, map.ToHere("/src/Program.cs"));
		Assert.Equal("/src/Program.cs", map.ToThere(program));
		Assert.Null(map.ToHere("/Shared/Common.cs"));
	}

	[Fact]
	public void ProjectsOfTheSameName_AndUnknownOnes_AreNotGuessed()
	{
		var map = new ElsewhereSourceMap(new[] { Write("A/App.csproj"), Write("B/App.csproj") });
		Write("A/Program.cs");
		map.Learn(new[] { "/src/obj/Debug/net10.0/App.AssemblyInfo.cs", "/src/obj/Debug/net10.0/Else.AssemblyInfo.cs", "/src/Program.cs" });
		Assert.Null(map.ToHere("/src/Program.cs"));
	}

	string WriteAdapter()
	{
		string adapter = Write("ide/Adapter.dll", "adapter");
		Write("ide/Adapter.runtimeconfig.json", "{}");
		Write("ide/Adapter.deps.json", """
			{ "targets": { "net10.0": {
				"Adapter/1.0": { "runtime": { "Adapter.dll": {} } },
				"Lib/1.0": { "runtime": { "lib/net10.0/Lib.dll": {} } },
				"Shim/1.0": { "runtimeTargets": {
					"runtimes/linux-arm64/native/libdbgshim.so": { "rid": "linux-arm64" },
					"runtimes/linux-musl-arm64/native/libdbgshim.so": { "rid": "linux-musl-arm64" },
					"runtimes/linux-x64/native/libdbgshim.so": { "rid": "linux-x64" },
					"runtimes/win-x64/native/dbgshim.dll": { "rid": "win-x64" } } } } } }
			""");
		foreach (string file in new[] { "Lib.dll", "Unrelated.dll", "runtimes/linux-arm64/native/libdbgshim.so", "runtimes/linux-musl-arm64/native/libdbgshim.so", "runtimes/win-x64/native/dbgshim.dll" })
			Write("ide/" + file, file);
		return adapter;
	}

	[Fact]
	public void TheAdaptersFolderForLinux_HasItsFilesAndNothingElse()
	{
		string adapter = WriteAdapter(), cache = Path.Combine(root, "cache");
		var (folder, version) = LinuxAdapterFiles.Prepare(adapter, "arm64", cache);
		Assert.Equal(new[] { "Adapter.deps.json", "Adapter.dll", "Adapter.runtimeconfig.json", "Lib.dll", "runtimes/linux-arm64/native/libdbgshim.so", "runtimes/linux-musl-arm64/native/libdbgshim.so" },
			Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
		Assert.Matches("^[0-9a-f]{12}$", version);

		// The same files are not copied again, and a damaged folder is put right.
		File.Delete(Path.Combine(folder, "Lib.dll"));
		Assert.Equal((folder, version), LinuxAdapterFiles.Prepare(adapter, "arm64", cache));
		Assert.True(File.Exists(Path.Combine(folder, "Lib.dll")));
		Assert.Single(Directory.GetDirectories(cache));

		Write("ide/Lib.dll", "newer");
		Assert.NotEqual(version, LinuxAdapterFiles.Prepare(adapter, "arm64", cache).Version);
	}

	[Fact]
	public void AnArchitectureWithoutNativeFiles_IsRefused()
		=> Assert.Contains("x64", Assert.Throws<InvalidOperationException>(() => LinuxAdapterFiles.Prepare(WriteAdapter(), "x64", Path.Combine(root, "cache"))).Message);
}
