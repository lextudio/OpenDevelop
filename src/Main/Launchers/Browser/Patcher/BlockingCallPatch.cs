using Mono.Cecil;
using Mono.Cecil.Cil;

namespace OpenDevelop.Launchers.Browser.Patcher;

/// <summary>Sends calls that block their thread until a task ends to the methods of Services/BlockingCalls.cs.</summary>
sealed class BlockingCallPatch(ModuleDefinition standIns)
{
	const string Tasks = "System.Threading.Tasks.", Compiler = "System.Runtime.CompilerServices.";

	static readonly Dictionary<string, string> standInOf = new() {
		[Tasks + "Task::Wait"] = "TaskWait",
		[Tasks + "Task::WaitAll"] = "TaskWait",
		[Tasks + "Task`1::Wait"] = "TaskWait",
		[Tasks + "Task`1::get_Result"] = "TaskResult`1",
		[Compiler + "TaskAwaiter::GetResult"] = "AwaiterWait",
		[Compiler + "TaskAwaiter`1::GetResult"] = "AwaiterResult`1",
		[Compiler + "ConfiguredTaskAwaitable/ConfiguredTaskAwaiter::GetResult"] = "AwaiterWait",
		[Compiler + "ConfiguredTaskAwaitable`1/ConfiguredTaskAwaiter::GetResult"] = "AwaiterResult`1",
	};

	/// <returns>The changed methods, as "Namespace.Type::Method".</returns>
	public HashSet<string> Apply(ModuleDefinition module)
	{
		var changed = new HashSet<string>();
		foreach (TypeDefinition type in module.GetTypes().Where(type => !IsAsync(type))) {
			foreach (MethodDefinition method in type.Methods.Where(method => method.HasBody)) {
				foreach (Instruction instruction in method.Body.Instructions) {
					if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt) || instruction.Operand is not MethodReference called)
						continue;
					if (!standInOf.TryGetValue($"{called.DeclaringType.GetElementType().FullName}::{called.Name}", out string? name))
						continue;
					instruction.OpCode = OpCodes.Call;
					instruction.Operand = Import(module, FindStandIn(name, called), called.DeclaringType);
					changed.Add($"{type.FullName}::{method.Name}");
				}
			}
		}
		return changed;
	}

	/// <summary>The code of an async method asks an awaiter for its result only when there is one.</summary>
	static bool IsAsync(TypeDefinition type) => type.Interfaces.Any(implemented => implemented.InterfaceType.FullName == Compiler + "IAsyncStateMachine");

	MethodDefinition FindStandIn(string typeName, MethodReference called)
	{
		TypeDefinition type = standIns.Types.First(candidate => candidate.Name == typeName && candidate.Namespace.EndsWith(".BlockingCalls"));
		// The object comes first. Task<T> is a Task there.
		int offset = called.HasThis ? 1 : 0;
		string awaiter = called.DeclaringType.GetElementType().FullName;
		return type.Methods.FirstOrDefault(method => method.Name == called.Name
			&& method.Parameters.Count == called.Parameters.Count + offset
			&& (type.Methods.Count(other => other.Name == called.Name && other.Parameters.Count == method.Parameters.Count) == 1
				|| !awaiter.StartsWith(Compiler)
				|| method.Parameters[0].ParameterType.GetElementType().GetElementType().FullName == awaiter)
			&& called.Parameters.Select(parameter => parameter.ParameterType.FullName).SequenceEqual(method.Parameters.Skip(offset).Select(parameter => parameter.ParameterType.FullName)))
			?? throw new NotSupportedException($"Services has no {typeName}.{called.Name} for {called.FullName}");
	}

	static MethodReference Import(ModuleDefinition module, MethodDefinition standIn, TypeReference calledOn)
	{
		MethodReference imported = module.ImportReference(standIn);
		if (calledOn is not GenericInstanceType arguments || !standIn.DeclaringType.HasGenericParameters)
			return imported;
		var type = new GenericInstanceType(imported.DeclaringType);
		foreach (TypeReference argument in arguments.GenericArguments)
			type.GenericArguments.Add(argument);
		var method = new MethodReference(imported.Name, imported.ReturnType, type);
		foreach (ParameterDefinition parameter in imported.Parameters)
			method.Parameters.Add(new ParameterDefinition(parameter.ParameterType));
		return method;
	}
}
