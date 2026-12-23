using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>The variables of a call, read and written where they are on the stack.</summary>
static class FrameVariables
{
	static readonly ConcurrentDictionary<Type, Accessor> accessors = [];

	#region Slots

	abstract class Accessor
	{
		public abstract object? Read(nint address);
		public abstract void Write(nint address, object? value);
	}

	sealed unsafe class Accessor<T> : Accessor
	{
		public override object? Read(nint address) => Unsafe.Read<T>((void*)address);
		public override void Write(nint address, object? value) => Unsafe.Write((void*)address, (T)value!);
	}

	static unsafe Variable ReadSlot(ProgramFrame frame, int index, Type type, string name)
	{
		nint address = ((nint*)frame.Slots)[index];
		if (type.IsByRef) {
			type = type.GetElementType()!;
			address = *(nint*)address;
			if (address == 0)
				return new Variable(name, null, type, Error: "not set yet");
		}
		if (type.IsPointer || type.IsFunctionPointer)
			return new Variable(name, *(nint*)address, typeof(nint), Path: name);
		if (type.IsByRefLike)
			return new Variable(name, null, type, Error: $"{{{ValueFormat.GetName(type)}}}");
		Accessor accessor = accessors.GetOrAdd(type.IsValueType ? type : typeof(object),
			slotType => (Accessor)Activator.CreateInstance(typeof(Accessor<>).MakeGenericType(slotType), nonPublic: true)!);
		return new Variable(name, accessor.Read(address), type, value => accessor.Write(address, value), Path: name);
	}

	public static object? GetThis(ProgramFrame frame)
	{
		if (!frame.Method.HasThis)
			return null;
		Type type = frame.MethodBase.DeclaringType!;
		return ReadSlot(frame, 0, type.IsValueType ? type.MakeByRefType() : type, "this").Value;
	}

	#endregion

	static bool IsMadeByCompiler(Type type) => type.Name.StartsWith('<') || type.Name.StartsWith("VB$");

	/// <summary>What a name in the source of the frame means. Null: outside of any frame.</summary>
	public static EvaluationScope GetScope(ProgramFrame? frame)
	{
		List<Variable> variables = frame == null ? [] : GetVariables(frame);
		if (Execution.CurrentException is { } exception)
			variables.Add(new Variable("$exception", exception, exception.GetType()));
		if (frame == null)
			return new EvaluationScope(variables, null, null);
		Type? type = frame.MethodBase.DeclaringType;
		while (type is { DeclaringType: { } outer } && IsMadeByCompiler(type))
			type = outer;
		object? self = variables.FirstOrDefault(variable => variable.Name == "this")?.Value;
		return new EvaluationScope(variables, self, self != null && type is { IsGenericTypeDefinition: true } ? self.GetType() : type);
	}

	/// <summary>For the IDE's list: $exception, `this`, then in the order of the source.</summary>
	public static List<Variable> GetVariablesInOrder(ProgramFrame frame)
	{
		List<Variable> variables = GetVariables(frame);
		if (frame.Thread == Execution.StoppedThread && Execution.CurrentException is { } exception)
			variables.Add(new Variable("$exception", exception, exception.GetType(), Path: "$exception"));
		return [.. variables.OrderBy(variable => variable.Name switch {
			"$exception" => -3,
			"this" => -2,
			_ => Array.IndexOf(frame.Method.Locals, variable.Name), // -1: a parameter
		})];
	}

	static List<Variable> GetVariables(ProgramFrame frame)
	{
		List<Variable> variables = [];
		MethodBase method = frame.MethodBase;
		int slot = 0;
		if (frame.Method.HasThis) {
			object? self = GetThis(frame);
			if (IsMadeByCompiler(method.DeclaringType!))
				AddFields(self, isStateMachine: true);
			else
				Add(new Variable("this", self, method.DeclaringType, Path: "this"));
			slot++;
		}
		foreach (ParameterInfo parameter in method.GetParameters()) {
			if (parameter.Name?.StartsWith('<') == false)
				Add(ReadSlot(frame, slot, parameter.ParameterType, parameter.Name));
			slot++;
		}
		IList<LocalVariableInfo> locals = method.GetMethodBody()!.LocalVariables;
		foreach (int index in frame.Statement.Locals.Reverse()) { // Of two with the same name the inner one counts.
			string name = frame.Method.Locals[index]!;
			Variable local = ReadSlot(frame, slot + index, locals[index].LocalType, name);
			if (name.StartsWith("CS$<>8__"))
				AddFields(local.Value, isStateMachine: false);
			else if (!name.Contains('<') && !name.StartsWith("CS$"))
				Add(local);
		}
		return variables;

		void Add(Variable variable)
		{
			if (variables.All(known => known.Name != variable.Name))
				variables.Add(variable);
		}

		// The compiler keeps what lambdas, iterators and asynchronous methods use in the fields of classes of its own.
		void AddFields(object? closure, bool isStateMachine)
		{
			if (closure == null)
				return;
			foreach (FieldInfo field in closure.GetType().GetFields(MemberLookup.AllDeclared).Where(field => !field.IsStatic)) {
				if (field.Name.Contains("<>8__") || field.Name.Contains("<>4__this") && IsMadeByCompiler(field.FieldType)) {
					AddFields(field.GetValue(closure), isStateMachine: false);
				} else if (GetSourceName(field.Name) is { } name && !(isStateMachine && IsOutOfScope(field.Name))) {
					Add(new Variable(name, field.GetValue(closure), field.FieldType, name == "this" ? null : value => field.SetValue(closure, value), Path: name));
				}
			}
		}

		// <name>5__3 is the third variable that is kept.
		bool IsOutOfScope(string field) => frame.Statement.KeptLocals is { } kept && field.IndexOf(">5__") is > 1 and var mark
			&& int.TryParse(field[(mark + 4)..], out int number) && !kept.Contains(number - 1);

		static string? GetSourceName(string field)
		{
			if (field.EndsWith("__this"))
				return "this";
			if (field.StartsWith('<'))
				return field.IndexOf(">5__") is > 1 and var end ? field[1..end] : null;
			return field.Contains('$') && field.Contains('<') ? null : field;
		}
	}
}
