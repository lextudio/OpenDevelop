using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using OpenDevelop.Launchers.Browser.Build;
using OpenDevelop.Launchers.Browser.Build.Debugging;

namespace OpenDevelop.Launchers.iPad.Programs;

/// <summary>Changes a program and its libraries for a run in the IDE's process, see <see cref="ProgramRun"/>.</summary>
static class ProgramWeaver
{
	/// <summary>By type, name and number of parameters.</summary>
	static readonly Dictionary<(string, string, int), MethodInfo> replacements = typeof(ProcessMembers).GetMethods()
		.Where(method => method.IsDefined(typeof(ReplacesAttribute)))
		.ToDictionary(method => (method.GetCustomAttribute<ReplacesAttribute>()!.Type.FullName!, method.GetCustomAttribute<ReplacesAttribute>()!.Name, method.GetParameters().Length));

	/// <returns>The file as it is, if there is nothing to change.</returns>
	public static (byte[] Image, byte[]? Symbols) Weave(string file)
	{
		using var resolver = new DefaultAssemblyResolver();
		resolver.AddSearchDirectory(Path.GetDirectoryName(file)!);
		using var module = ModuleDefinition.ReadModule(file, new ReaderParameters {
			InMemory = true,
			ReadSymbols = true,
			SymbolReaderProvider = new DefaultSymbolReaderProvider(throwIfNoSymbol: false),
			AssemblyResolver = resolver,
		});
		if (!Replace(module) && !module.HasSymbols)
			return (File.ReadAllBytes(file), null);
		if (module.HasSymbols)
			AddChecks(module); // Only the user's own code: a loop in another library comes to an end.
		using MemoryStream image = new(), symbols = new();
		module.Write(image, module.HasSymbols ? new WriterParameters { WriteSymbols = true, SymbolWriterProvider = new PortablePdbWriterProvider(), SymbolStream = symbols } : new());
		return (image.ToArray(), module.HasSymbols ? symbols.ToArray() : null);
	}

	/// <summary>Puts <see cref="ProcessMembers"/> in place of the members they stand for.</summary>
	public static bool Replace(ModuleDefinition module)
	{
		var wanted = module.GetMemberReferences().OfType<MethodReference>()
			.Where(method => FindReplacement(method) != null).Select(method => method.MetadataToken).ToHashSet();
		if (wanted.Count == 0)
			return false;
		foreach (MethodDefinition method in GetMethods(module)) {
			foreach (Instruction instruction in method.Body.Instructions) {
				if (instruction.Operand is not MethodReference called || !wanted.Contains(called.MetadataToken))
					continue;
				if (instruction.OpCode == OpCodes.Callvirt)
					instruction.OpCode = OpCodes.Call;
				if (instruction.OpCode == OpCodes.Call || instruction.OpCode == OpCodes.Ldftn && !called.HasThis)
					instruction.Operand = module.ImportReference(FindReplacement(called));
			}
		}
		return true;
	}

	static MethodInfo? FindReplacement(MethodReference method)
		=> replacements.GetValueOrDefault((method.DeclaringType.FullName, method.Name, method.Parameters.Count + (method.HasThis ? 1 : 0)));

	static void AddChecks(ModuleDefinition module)
	{
		MethodReference check = module.ImportReference(typeof(ProcessMembers).GetMethod(nameof(ProcessMembers.CheckEnd)));
		foreach (MethodDefinition method in GetMethods(module)) {
			var body = method.Body;
			body.SimplifyMacros();
			var places = body.Instructions.SelectMany(instruction => GetTargets(instruction).Where(target => target.Offset <= instruction.Offset)).Append(body.Instructions[0]).ToHashSet();
			ILProcessor il = body.GetILProcessor();
			foreach (Instruction place in places)
				il.InsertInPlaceOf(place, [il.Create(OpCodes.Call, check)]);
			body.OptimizeMacros();
		}
	}

	static IEnumerable<Instruction> GetTargets(Instruction instruction) => instruction.Operand switch {
		Instruction target => [target],
		Instruction[] targets => targets,
		_ => [],
	};

	static List<MethodDefinition> GetMethods(ModuleDefinition module) => [.. module.GetTypes().SelectMany(type => type.Methods).Where(method => method.HasBody && method.Body.Instructions.Count > 0)];
}
