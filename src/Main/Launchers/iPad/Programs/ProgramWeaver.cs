using System.Reflection;
using System.Runtime.ExceptionServices;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using OpenDevelop.Launchers.Browser.Build;
using OpenDevelop.Launchers.Browser.Build.Debugging;

namespace OpenDevelop.Launchers.iPad.Programs;

/// <summary>Changes a program and its libraries for a run in the IDE's process, see <see cref="ProgramRun"/>.</summary>
static class ProgramWeaver
{
	/// <summary>The name of a global method that each module of the user gets.</summary>
	public const string Rethrow = "Rethrow";

	/// <summary>By type, name and number of parameters.</summary>
	static readonly Dictionary<(string, string, int), MethodInfo> replacements = typeof(ProcessMembers).GetMethods()
		.Where(method => method.IsDefined(typeof(ReplacesAttribute)))
		.ToDictionary(method => (method.GetCustomAttribute<ReplacesAttribute>()!.Type.FullName!, method.GetCustomAttribute<ReplacesAttribute>()!.Name, method.GetParameters().Length));

	/// <summary>Writes the changed program, and its symbols beside it, where a debugger looks for them.</summary>
	/// <returns>The new file.</returns>
	public static string Weave(string file, string folder)
	{
		using var resolver = new DefaultAssemblyResolver();
		resolver.AddSearchDirectory(Path.GetDirectoryName(file)!);
		using var module = ModuleDefinition.ReadModule(file, new ReaderParameters {
			InMemory = true,
			ReadSymbols = true,
			SymbolReaderProvider = new DefaultSymbolReaderProvider(throwIfNoSymbol: false),
			AssemblyResolver = resolver,
		});
		string copy = Path.Combine(folder, Path.GetFileName(file));
		if (!Replace(module) && !module.HasSymbols) {
			File.Copy(file, copy);
			return copy;
		}
		if (module.HasSymbols) {
			AddChecks(module); // Only the user's own code: a loop in another library comes to an end.
			AddRethrow(module);
		}
		module.Write(copy, module.HasSymbols ? new WriterParameters { WriteSymbols = true, SymbolWriterProvider = new PortablePdbWriterProvider() } : new());
		return copy;
	}

	/// <summary>Puts <see cref="ProcessMembers"/> in place of the members they stand for.</summary>
	static bool Replace(ModuleDefinition module)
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

	/// <summary>For <see cref="ProgramRun.ShowToDebugger"/>: code of the user, as far as a debugger knows.</summary>
	static void AddRethrow(ModuleDefinition module)
	{
		var method = new MethodDefinition(Rethrow, Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Void);
		method.Parameters.Add(new ParameterDefinition(module.ImportReference(typeof(ExceptionDispatchInfo))));
		ILProcessor il = method.Body.GetILProcessor();
		il.Emit(OpCodes.Ldarg_0);
		il.Emit(OpCodes.Callvirt, module.ImportReference(typeof(ExceptionDispatchInfo).GetMethod(nameof(ExceptionDispatchInfo.Throw), [])));
		il.Emit(OpCodes.Ret);
		module.GetType("<Module>").Methods.Add(method);
	}

	static IEnumerable<Instruction> GetTargets(Instruction instruction) => instruction.Operand switch {
		Instruction target => [target],
		Instruction[] targets => targets,
		_ => [],
	};

	static List<MethodDefinition> GetMethods(ModuleDefinition module) => [.. module.GetTypes().SelectMany(type => type.Methods).Where(method => method.HasBody && method.Body.Instructions.Count > 0)];
}
