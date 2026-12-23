using Mono.Cecil;
using Mono.Cecil.Cil;
using OpenDevelop.Launchers.Browser.Patcher;

// Patcher <folder with the IDE's files> <Services assembly> <list>
// Changes the assemblies of the list in place, and reports every changed method. Ends with an error, and changes nothing, when the
// list names an assembly or a method that is gone.
if (args is not [string ide, string services, string list]) {
	Console.Error.WriteLine("Patcher <folder with the IDE's files> <Services assembly> <list>");
	return 2;
}

using var standIns = ModuleDefinition.ReadModule(services);
var patch = new BlockingCallPatch(standIns);
var errors = new List<string>();
var changed = new List<(string Path, byte[] Image)>();

foreach (var group in ReadList(list).GroupBy(entry => entry.Assembly)) {
	string path = Path.Combine(ide, group.Key);
	if (!File.Exists(path)) {
		errors.Add($"{group.Key} is not there");
		continue;
	}
	using var resolver = new DefaultAssemblyResolver();
	foreach (string folder in new[] { Path.GetDirectoryName(path)!, ide, Path.GetDirectoryName(typeof(object).Assembly.Location)! })
		resolver.AddSearchDirectory(folder);
	using var module = ModuleDefinition.ReadModule(path, new ReaderParameters { InMemory = true, AssemblyResolver = resolver });
	if (module.AssemblyReferences.Any(reference => reference.Name == standIns.Assembly.Name.Name)) {
		errors.Add($"{group.Key} is changed already: collect the files again");
		continue;
	}
	HashSet<string> methods = patch.Apply(module);
	Console.WriteLine($"{group.Key}: {methods.Count} methods");
	foreach (string method in methods.Order())
		Console.WriteLine("  " + method);
	errors.AddRange(group.Where(entry => !methods.Contains(entry.Method)).Select(entry => $"{group.Key} has no blocking call in {entry.Method} ({entry.Reason})"));
	using var image = new MemoryStream();
	module.Write(image);
	changed.Add((path, image.ToArray()));
}

foreach (string error in errors)
	Console.Error.WriteLine("error: " + error);
if (errors.Count > 0)
	return 1;
foreach (var (path, image) in changed)
	File.WriteAllBytes(path, image);
return 0;

static IEnumerable<(string Assembly, string Method, string Reason)> ReadList(string path)
{
	foreach (string line in File.ReadLines(path)) {
		if (line.Length == 0 || line.StartsWith('#'))
			continue;
		if (line.Split('|', StringSplitOptions.TrimEntries) is not [string assembly, string method, string reason])
			throw new FormatException($"{path}: not \"assembly | method | reason\": {line}");
		yield return (assembly, method, reason);
	}
}
