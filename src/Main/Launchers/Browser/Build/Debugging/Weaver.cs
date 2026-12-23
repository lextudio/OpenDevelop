using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>A statement of the source, before which the program can stop.</summary>
/// <param name="Locals">The variables in scope, by their numbers in the method.</param>
/// <param name="KeptLocals">Those that an asynchronous method or iterator keeps in fields, by the numbers in the names of the fields; null in any other method.</param>
sealed record Statement(int Id, int Method, string File, int Line, int Column, int EndLine, int EndColumn, int Offset, int[] Locals, int[]? KeptLocals);

/// <param name="CaughtType">Null for a filter, which may catch anything.</param>
/// <param name="IsOfTask">The compiler's own, which hands the exception to the task.</param>
sealed record TryBlock(int Start, int End, string? CaughtType, bool IsOfTask);

sealed class WovenMethod
{
	public required string Name { get; init; }
	/// <summary>As Cecil writes it: a slash before a nested type.</summary>
	public required string Type { get; init; }
	public required string Module { get; init; }
	public required int FirstStatement { get; init; }
	public required int StatementCount { get; init; }
	/// <summary>The names in the source; null for a variable of the compiler.</summary>
	public required string?[] Locals { get; init; }
	public required bool HasThis { get; init; }
	/// <summary>A property, operator or a method that asks for it: "step into" passes it by.</summary>
	public required bool IsSteppedOver { get; init; }
	public required bool IsAsynchronous { get; init; }
	/// <summary>Goes on where it left when it is called again.</summary>
	public required bool Resumes { get; init; }
	public required TryBlock[] TryBlocks { get; init; }

	public IEnumerable<Statement> Statements => Weaver.Statements.AsSpan(FirstStatement, StatementCount).ToArray();
}

/// <summary>
/// Writes calls into a copy of an assembly, so that it can be debugged: a browser's .NET has no debugger that a page could use. At its start a method
/// hands over the addresses of its variables (<see cref="Hook.Enter"/>), before each statement it says where it is (<see cref="Hook.At"/>), and at its
/// end that it is gone (<see cref="Hook.Leave"/>).
/// </summary>
static class Weaver
{
	/// <summary>Of all assemblies. The arrays are replaced, never changed: other threads read them.</summary>
	public static WovenMethod[] Methods { get; private set; } = [];
	public static Statement[] Statements { get; private set; } = [];

	/// <summary>One call at a time.</summary>
	/// <returns>The changed assembly, or null when it has no symbols.</returns>
	public static byte[]? Weave(string file)
	{
		using var resolver = new DefaultAssemblyResolver();
		resolver.AddSearchDirectory(Path.GetDirectoryName(file)!);
		using var module = ModuleDefinition.ReadModule(file, new ReaderParameters {
			InMemory = true,
			ReadSymbols = true,
			SymbolReaderProvider = new DefaultSymbolReaderProvider(throwIfNoSymbol: false),
			AssemblyResolver = resolver,
		});
		if (!module.HasSymbols)
			return null;
		var hooks = new HookReferences(module);
		List<WovenMethod> methods = [.. Methods];
		List<Statement> statements = [.. Statements];
		foreach (MethodDefinition method in module.GetTypes().SelectMany(type => type.Methods).Where(IsOfSource).ToList())
			new MethodWeaver(hooks, method, methods, statements).Weave();
		if (statements.Count == Statements.Length)
			return null;
		using var result = new MemoryStream();
		module.Write(result);
		Statements = [.. statements];
		Methods = [.. methods];
		return result.ToArray();
	}

	static bool IsOfSource(MethodDefinition method)
	{
		if (!method.HasBody || !method.DebugInformation.HasSequencePoints)
			return false;
		// The compiler puts these on the state machines of the user's own methods as well.
		if (method.Name != "MoveNext" && HasAttribute(method, "DebuggerHiddenAttribute", "DebuggerNonUserCodeAttribute"))
			return false;
		return method.Name.StartsWith('<') || !HasAttribute(method, "CompilerGeneratedAttribute");
	}

	public static bool HasAttribute(ICustomAttributeProvider provider, params string[] names)
		=> provider.CustomAttributes.Any(attribute => names.Contains(attribute.AttributeType.Name));
}

sealed class HookReferences(ModuleDefinition module)
{
	public MethodReference Enter { get; } = Import(module, nameof(Hook.Enter));
	public MethodReference At { get; } = Import(module, nameof(Hook.At));
	public MethodReference Leave { get; } = Import(module, nameof(Hook.Leave));
	public MethodReference Break { get; } = Import(module, nameof(Hook.Break));
	public MethodReference IsAttached { get; } = Import(module, nameof(Hook.IsAttached));
	public TypeReference Frame { get; } = module.ImportReference(typeof(ProgramFrame));

	static MethodReference Import(ModuleDefinition module, string name) => module.ImportReference(typeof(Hook).GetMethod(name)!);
}

sealed class MethodWeaver(HookReferences hooks, MethodDefinition method, List<WovenMethod> methods, List<Statement> statements)
{
	const int PointerSize = 4;

	readonly MethodBody body = method.Body;
	readonly ILProcessor il = method.Body.GetILProcessor();
	readonly VariableDefinition frame = new(hooks.Frame);

	public void Weave()
	{
		int id = methods.Count, localCount = body.Variables.Count;
		body.SimplifyMacros();
		body.InitLocals = true; // The debugger may look before the program has set a variable.
		Dictionary<Instruction, int> places = AddStatements(id, out string?[] localNames, out int firstStatement);
		methods.Add(Describe(localNames, firstStatement));
		body.Variables.Add(frame);
		foreach (Instruction instruction in body.Instructions.ToList())
			Change(instruction, places);
		InsertStart(id, localCount);
		body.OptimizeMacros();
	}

	/// <summary>Adds the method's statements, and gets the instructions they start with.</summary>
	Dictionary<Instruction, int> AddStatements(int id, out string?[] localNames, out int first)
	{
		first = statements.Count;
		var names = localNames = new string?[body.Variables.Count];
		var ranges = new (int Start, int End)[names.Length];
		AddScope(method.DebugInformation.Scope);
		var kept = method.CustomDebugInformations.Concat(method.DebugInformation.CustomDebugInformations)
			.OfType<StateMachineScopeDebugInformation>().FirstOrDefault()?.Scopes;

		var instructions = body.Instructions.ToDictionary(instruction => instruction.Offset);
		var places = new Dictionary<Instruction, int>();
		foreach (SequencePoint point in method.DebugInformation.SequencePoints.Where(point => !point.IsHidden).OrderBy(point => point.Offset)) {
			int offset = point.Offset;
			if (!instructions.TryGetValue(offset, out Instruction? instruction) || !places.TryAdd(instruction, statements.Count))
				continue;
			int[] locals = [.. Enumerable.Range(0, names.Length).Where(n => names[n] != null && offset >= ranges[n].Start && offset < ranges[n].End)];
			int[]? keptLocals = kept == null ? null
				: [.. Enumerable.Range(0, kept.Count).Where(n => offset >= kept[n].Start.Offset && offset < EndOf(kept[n].End))];
			statements.Add(new Statement(statements.Count, id, point.Document.Url, point.StartLine, point.StartColumn, point.EndLine, point.EndColumn, offset, locals, keptLocals));
		}
		return places;

		void AddScope(ScopeDebugInformation? scope)
		{
			if (scope == null)
				return;
			foreach (VariableDebugInformation variable in scope.Variables.Where(variable => variable.Index < names.Length)) {
				names[variable.Index] = variable.Name;
				ranges[variable.Index] = (scope.Start.Offset, EndOf(scope.End));
			}
			foreach (ScopeDebugInformation inner in scope.Scopes)
				AddScope(inner);
		}

		static int EndOf(InstructionOffset end) => end.IsEndOfMethod ? int.MaxValue : end.Offset;
	}

	WovenMethod Describe(string?[] localNames, int firstStatement)
	{
		TypeDefinition type = method.DeclaringType;
		bool isMoveNext = method.Name == "MoveNext";
		return new WovenMethod {
			Name = method.Name,
			Type = type.FullName,
			Module = type.Module.Assembly.Name.Name,
			FirstStatement = firstStatement,
			StatementCount = statements.Count - firstStatement,
			Locals = localNames,
			HasThis = method.HasThis,
			IsSteppedOver = method.IsGetter || method.IsSetter || method.Name.StartsWith("op_")
				|| Weaver.HasAttribute(method, "DebuggerStepThroughAttribute") || Weaver.HasAttribute(type, "DebuggerStepThroughAttribute"),
			IsAsynchronous = isMoveNext && type.Interfaces.Any(implemented => implemented.InterfaceType.Name == "IAsyncStateMachine"),
			Resumes = isMoveNext && type.Name.StartsWith('<') && !type.IsValueType,
			TryBlocks = [.. body.ExceptionHandlers
				.Where(handler => handler.HandlerType is ExceptionHandlerType.Catch or ExceptionHandlerType.Filter)
				.Select(handler => new TryBlock(handler.TryStart.Offset, handler.TryEnd.Offset,
					handler.HandlerType == ExceptionHandlerType.Filter ? null : handler.CatchType.FullName.Replace('/', '+'),
					isMoveNext && type.Name.StartsWith('<') && SetsException(handler)))],
		};
	}

	static bool SetsException(ExceptionHandler handler)
	{
		for (Instruction? instruction = handler.HandlerStart; instruction != null && instruction != handler.HandlerEnd; instruction = instruction.Next) {
			if (instruction.Operand is MethodReference { Name: "SetException" })
				return true;
		}
		return false;
	}

	void Change(Instruction instruction, Dictionary<Instruction, int> places)
	{
		if (instruction.OpCode == OpCodes.Tail) {
			instruction.OpCode = OpCodes.Nop; // Leave comes between the call and the return.
			return;
		}
		if (instruction.Operand is MethodReference { DeclaringType.FullName: "System.Diagnostics.Debugger" } called) {
			instruction.Operand = called.Name switch {
				"Break" => hooks.Break,
				"get_IsAttached" => hooks.IsAttached,
				_ => called,
			};
		}
		List<Instruction> added = [];
		if (places.TryGetValue(instruction, out int statement))
			added.AddRange([il.Create(OpCodes.Ldloc, frame), il.Create(OpCodes.Ldc_I4, statement), il.Create(OpCodes.Call, hooks.At)]);
		if (instruction.OpCode == OpCodes.Ret)
			added.AddRange([il.Create(OpCodes.Ldloc, frame), il.Create(OpCodes.Call, hooks.Leave)]);
		if (added.Count > 0)
			InsertBefore(instruction, added);
	}

	/// <summary>The instruction stays the target of jumps and the edge of try blocks: it becomes the first of the added ones, and what it did comes after them.</summary>
	void InsertBefore(Instruction instruction, List<Instruction> added)
	{
		Instruction moved = Instruction.Create(OpCodes.Nop);
		(moved.OpCode, moved.Operand) = (instruction.OpCode, instruction.Operand);
		Instruction last = instruction;
		foreach (Instruction next in added.Skip(1).Append(moved)) {
			il.InsertAfter(last, next);
			last = next;
		}
		(instruction.OpCode, instruction.Operand) = (added[0].OpCode, added[0].Operand);
	}

	/// <summary>frame = Hook.Enter(id, the addresses of `this`, the parameters and the variables, the address of `frame`, the method, its type)</summary>
	void InsertStart(int id, int localCount)
	{
		var slots = new VariableDefinition(method.Module.TypeSystem.IntPtr);
		body.Variables.Add(slots);
		List<Instruction> addresses = [];
		if (method.HasThis)
			addresses.Add(il.Create(OpCodes.Ldarga, body.ThisParameter));
		addresses.AddRange(method.Parameters.Select(parameter => il.Create(OpCodes.Ldarga, parameter)));
		addresses.AddRange(body.Variables.Take(localCount).Select(variable => il.Create(OpCodes.Ldloca, variable)));

		List<Instruction> start = [
			il.Create(OpCodes.Ldc_I4, Math.Max(1, addresses.Count) * PointerSize),
			il.Create(OpCodes.Conv_U),
			il.Create(OpCodes.Localloc),
			il.Create(OpCodes.Stloc, slots),
		];
		for (int n = 0; n < addresses.Count; n++) {
			start.AddRange([
				il.Create(OpCodes.Ldloc, slots),
				il.Create(OpCodes.Ldc_I4, n * PointerSize),
				il.Create(OpCodes.Add),
				addresses[n],
				il.Create(OpCodes.Conv_U),
				il.Create(OpCodes.Stind_I4),
			]);
		}
		(MethodReference self, TypeReference type) = MakeReference();
		start.AddRange([
			il.Create(OpCodes.Ldc_I4, id),
			il.Create(OpCodes.Ldloc, slots),
			il.Create(OpCodes.Ldloca, frame),
			il.Create(OpCodes.Conv_U),
			il.Create(OpCodes.Ldtoken, self),
			il.Create(OpCodes.Ldtoken, type),
			il.Create(OpCodes.Call, hooks.Enter),
			il.Create(OpCodes.Stloc, frame),
		]);
		for (int n = start.Count; n-- > 0;)
			body.Instructions.Insert(0, start[n]);
	}

	/// <summary>The method and its type with their own type parameters as arguments, as the code in the method has to name them.</summary>
	(MethodReference Method, TypeReference Type) MakeReference()
	{
		TypeReference type = method.DeclaringType;
		MethodReference self = method;
		if (type.HasGenericParameters) {
			var instance = new GenericInstanceType(type);
			foreach (GenericParameter parameter in type.GenericParameters)
				instance.GenericArguments.Add(parameter);
			type = instance;
			self = new MethodReference(method.Name, method.ReturnType, instance) {
				HasThis = method.HasThis,
				ExplicitThis = method.ExplicitThis,
				CallingConvention = method.CallingConvention,
			};
			foreach (ParameterDefinition parameter in method.Parameters)
				self.Parameters.Add(new ParameterDefinition(parameter.ParameterType));
			foreach (GenericParameter parameter in method.GenericParameters)
				self.GenericParameters.Add(new GenericParameter(parameter.Name, self));
		}
		if (method.HasGenericParameters) {
			var instance = new GenericInstanceMethod(self);
			foreach (GenericParameter parameter in method.GenericParameters)
				instance.GenericArguments.Add(parameter);
			self = instance;
		}
		return (self, type);
	}
}
