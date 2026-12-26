using Mono.Cecil;
using Mono.Cecil.Cil;

namespace OpenDevelop.Launchers.Browser.Patcher;

/// <summary>Makes one change of sdk-changes.txt or shared-changes.txt.</summary>
static class MethodPatch
{
	/// <returns>What is wrong, or null.</returns>
	public static string? Apply(ModuleDefinition module, string name, string change)
	{
		var methods = module.GetTypes().SelectMany(type => type.Methods).Where(method => $"{method.DeclaringType.FullName}::{method.Name}" == name).ToList();
		if (methods.Count == 0)
			return $"has no {name}";
		if (change == "return 0") {
			methods.ForEach(ReturnZero);
			return null;
		}
		if (change.StartsWith("call ")) {
			string[] called = change["call ".Length..].Split("::");
			foreach (MethodDefinition method in methods)
				if (!HandOver(method, called[0], called[1]))
					return $"has no reference to the library of {called[0]}";
			return null;
		}
		if (!change.StartsWith("without "))
			return $"cannot be changed: \"{change}\" is no change";
		string setter = change["without ".Length..];
		return methods.Sum(method => LeaveOut(method, setter)) > 0 ? null : $"has no call of {setter} in {name}";
	}

	static void ReturnZero(MethodDefinition method)
	{
		if (method.IsPInvokeImpl) {
			method.PInvokeInfo = null;
			method.IsPInvokeImpl = false;
			method.IsPreserveSig = false;
			method.IsIL = true;
		}
		method.Body = new MethodBody(method);
		ILProcessor code = method.Body.GetILProcessor();
		if (method.ReturnType.MetadataType != MetadataType.Void)
			code.Emit(OpCodes.Ldc_I4_0);
		code.Emit(OpCodes.Ret);
	}

	/// <summary>Calls the static method with the method's own parameters. Its library is that of the other types of its namespace.</summary>
	static bool HandOver(MethodDefinition method, string type, string name)
	{
		int dot = type.LastIndexOf('.');
		TypeReference? neighbor = method.Module.GetTypeReferences().FirstOrDefault(reference => reference.Namespace == type[..dot]);
		if (neighbor == null)
			return false;
		var called = new MethodReference(name, method.ReturnType, new TypeReference(type[..dot], type[(dot + 1)..], method.Module, neighbor.Scope));
		method.Body = new MethodBody(method);
		ILProcessor code = method.Body.GetILProcessor();
		foreach (ParameterDefinition parameter in method.Parameters) {
			called.Parameters.Add(new ParameterDefinition(parameter.ParameterType));
			code.Emit(OpCodes.Ldarg, parameter);
		}
		code.Emit(OpCodes.Call, called);
		code.Emit(OpCodes.Ret);
		return true;
	}

	/// <summary>Takes the object and the value from the stack instead. The first instruction stays the same one, as a jump may lead to it.</summary>
	static int LeaveOut(MethodDefinition method, string setter)
	{
		var calls = method.Body.Instructions.Where(instruction => instruction.Operand is MethodReference { HasThis: true, Parameters.Count: 1 } called
			&& $"{called.DeclaringType.FullName}::{called.Name}" == setter).ToList();
		foreach (Instruction call in calls) {
			call.OpCode = OpCodes.Pop;
			call.Operand = null;
			method.Body.GetILProcessor().InsertAfter(call, Instruction.Create(OpCodes.Pop));
		}
		return calls.Count;
	}
}
