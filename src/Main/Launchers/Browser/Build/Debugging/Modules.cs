using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>The program's own assemblies, woven when they are loaded.</summary>
static class Modules
{
	static readonly Lock loading = new();
	/// <summary>Replaced, never changed.</summary>
	static Module[] loaded = [];

	sealed record Module(string File, Assembly Assembly, JsonObject Description);

	/// <summary>The class of Main, once the program is loaded.</summary>
	public static Type ProgramType => loaded.Select(module => module.Assembly.EntryPoint?.DeclaringType).FirstOrDefault(type => type != null) ?? typeof(object);

	public static JsonNode[] Descriptions => [.. loaded.Select(module => module.Description.DeepClone())];

	public static bool IsOfProgram(Assembly assembly) => loaded.Any(module => module.Assembly == assembly);

	/// <summary>Loads the program and its libraries, so that breakpoints find their places. The libraries come first: the runtime would find them beside the program without asking.</summary>
	public static void LoadProgram(string file)
	{
		foreach (string library in Directory.GetFiles(Path.GetDirectoryName(file)!, "*.dll").Where(library => library != file && File.Exists(Path.ChangeExtension(library, ".pdb")))) {
			try {
				Load(library);
			} catch (Exception e) {
				DebugAdapter.SendMessage(isError: true, $"{Path.GetFileName(library)} cannot be loaded: {e.Message}\n");
			}
		}
		Load(file);
	}

	public static Assembly Load(string file)
	{
		lock (loading) {
			if (loaded.FirstOrDefault(module => module.File == file) is { } known)
				return known.Assembly;
			byte[]? woven = Weave(file);
			Assembly assembly = woven == null ? AssemblyLoadContext.Default.LoadFromAssemblyPath(file) : LoadInPlaceOf(file, woven);
			AssemblyName name = assembly.GetName();
			var description = new JsonObject {
				["id"] = name.Name,
				["name"] = Path.GetFileName(file),
				["path"] = file,
				["isUserCode"] = woven != null,
				["isOptimized"] = false,
				["symbolStatus"] = woven != null ? "Symbols loaded" : "No symbols loaded",
				["version"] = name.Version?.ToString(),
			};
			loaded = [.. loaded, new Module(file, assembly, description)];
			DebugAdapter.SendEvent("module", new JsonObject { ["reason"] = "new", ["module"] = description.DeepClone() });
			return assembly;
		}
	}

	static byte[]? Weave(string file)
	{
		try {
			byte[]? woven = Weaver.Weave(file);
			if (woven != null)
				Breakpoints.BindToNewStatements(); // Before the code can run.
			return woven;
		} catch (Exception e) {
			DebugAdapter.SendMessage(isError: true, $"{Path.GetFileName(file)} runs without the debugger: {e.GetType().Name}: {e.Message}\n");
			return null;
		}
	}

	/// <summary>The program may ask for the path of its assembly, so it is loaded from there. The file is put back at once.</summary>
	static Assembly LoadInPlaceOf(string file, byte[] woven)
	{
		byte[] original = File.ReadAllBytes(file);
		DateTime time = File.GetLastWriteTimeUtc(file);
		try {
			File.WriteAllBytes(file, woven);
			return AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
		} finally {
			File.WriteAllBytes(file, original);
			File.SetLastWriteTimeUtc(file, time);
		}
	}
}
