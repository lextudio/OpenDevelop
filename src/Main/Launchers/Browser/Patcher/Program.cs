using Mono.Cecil;
using OpenDevelop.Launchers.Browser.Patcher;

// Patcher ide <folder with the IDE's files> <Services assembly> <list, as blocking-calls.txt>
// Patcher methods <folder with assemblies> <list, as sdk-changes.txt>...
// Changes the assemblies of the list in place, and reports every changed method. Ends with an error, and changes nothing, when the
// list names an assembly, a method or a call that is gone.
var errors = new List<string>();
var changed = new List<(string Path, byte[] Image)>();

switch (args) {
	case ["ide", string ide, string services, string list]:
		PatchIde(ide, services, list);
		break;
	case ["methods", string folder, .. { Length: > 0 } lists]:
		PatchMethods(folder, lists);
		break;
	default:
		Console.Error.WriteLine("Patcher ide <folder with the IDE's files> <Services assembly> <list> | Patcher methods <folder with assemblies> <list>...");
		return 2;
}

foreach (string error in errors)
	Console.Error.WriteLine("error: " + error);
if (errors.Count > 0)
	return 1;
foreach (var (path, image) in changed)
	File.WriteAllBytes(path, image);
return 0;

void PatchIde(string ide, string services, string list)
{
	using var standIns = ModuleDefinition.ReadModule(services);
	var patch = new BlockingCallPatch(standIns);
	foreach (var group in ReadList(list, 3).GroupBy(entry => entry[0])) {
		string path = Path.Combine(ide, group.Key);
		if (!File.Exists(path)) {
			errors.Add($"{group.Key} is not there");
			continue;
		}
		using ModuleDefinition module = Read(path, ide);
		if (module.AssemblyReferences.Any(reference => reference.Name == standIns.Assembly.Name.Name)) {
			errors.Add($"{group.Key} is changed already: collect the files again");
			continue;
		}
		HashSet<string> methods = patch.Apply(module);
		Console.WriteLine($"{group.Key}: {methods.Count} methods");
		foreach (string method in methods.Order())
			Console.WriteLine("  " + method);
		errors.AddRange(group.Where(entry => !methods.Contains(entry[1])).Select(entry => $"{group.Key} has no blocking call in {entry[1]} ({entry[2]})"));
		Keep(path, module);
	}
}

void PatchMethods(string folder, string[] lists)
{
	foreach (var group in lists.SelectMany(list => ReadList(list, 4)).GroupBy(entry => entry[0])) {
		string[] paths = Directory.GetFiles(folder, group.Key, SearchOption.AllDirectories);
		if (paths.Length == 0)
			errors.Add($"{group.Key} is not there");
		foreach (string path in paths) {
			using ModuleDefinition module = Read(path, folder);
			if (module.Assembly.CustomAttributes.Any(attribute => attribute.AttributeType.Name == "ReferenceAssemblyAttribute"))
				continue; // It never runs, and may lack private methods.
			foreach (string[] entry in group) {
				if (MethodPatch.Apply(module, entry[1], entry[2]) is { } error)
					errors.Add($"{Path.GetRelativePath(folder, path)} {error} ({entry[3]})");
				else
					Console.WriteLine($"{Path.GetRelativePath(folder, path)}: {entry[1]}, {entry[2]}");
			}
			Keep(path, module);
		}
	}
}

static ModuleDefinition Read(string path, string folder)
{
	var resolver = new DefaultAssemblyResolver();
	foreach (string searched in new[] { Path.GetDirectoryName(path)!, folder, Path.GetDirectoryName(typeof(object).Assembly.Location)! })
		resolver.AddSearchDirectory(searched);
	return ModuleDefinition.ReadModule(path, new ReaderParameters { InMemory = true, AssemblyResolver = resolver });
}

void Keep(string path, ModuleDefinition module)
{
	using var image = new MemoryStream();
	module.Write(image);
	changed.Add((path, image.ToArray()));
}

static IEnumerable<string[]> ReadList(string path, int columns)
{
	foreach (string line in File.ReadLines(path)) {
		if (line.Length == 0 || line.StartsWith('#'))
			continue;
		string[] entry = line.Split('|', StringSplitOptions.TrimEntries);
		if (entry.Length != columns)
			throw new FormatException($"{path}: not {columns} columns: {line}");
		yield return entry;
	}
}
