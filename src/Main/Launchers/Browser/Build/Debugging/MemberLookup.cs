using System.Collections.Concurrent;
using System.Reflection;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>A type as an expression writes it.</summary>
/// <param name="Ranks">The number of its [].</param>
sealed record TypeName(string Name, TypeName[]? Arguments = null, bool IsNullable = false, int Ranks = 0)
{
	public bool IsKeyword => ValueFormat.TypeKeywords.ContainsKey(Name);

	public Type Resolve(EvaluationScope scope)
	{
		string name = Arguments == null ? Name : $"{Name}`{Arguments.Length}";
		Type type = MemberLookup.FindType(name, scope.Type) ?? throw new EvaluationException($"There is no type '{Name}'.");
		if (Arguments != null)
			type = type.MakeGenericType([.. Arguments.Select(argument => argument.Resolve(scope))]);
		if (IsNullable && type.IsValueType)
			type = typeof(Nullable<>).MakeGenericType(type);
		for (int i = 0; i < Ranks; i++)
			type = type.MakeArrayType();
		return type;
	}
}

sealed record Namespace(string Name);

/// <summary>Finds what a name means, also when it is private.</summary>
static class MemberLookup
{
	public const BindingFlags AllDeclared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

	/// <summary>The debugger does not know those of a file.</summary>
	static readonly string[] usings = [
		"System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Threading", "System.Threading.Tasks", "System.Text", "System.Globalization", "System.Diagnostics",
	];
	/// <summary>By the name and the type near it. Only those that were found: more assemblies may come.</summary>
	static readonly ConcurrentDictionary<(string Name, Type? Near), Type> types = [];

	public static IEnumerable<Type> WithBaseTypes(Type? type)
	{
		for (; type != null; type = type.BaseType)
			yield return type;
	}

	static IEnumerable<Type> WithOuterTypes(Type? type)
	{
		for (; type != null; type = type.DeclaringType)
			yield return type;
	}

	public static IEnumerable<Type> GetTypes(Assembly assembly)
	{
		try {
			return assembly.GetTypes();
		} catch (ReflectionTypeLoadException e) {
			return e.Types.OfType<Type>();
		}
	}

	#region Types

	/// <param name="name">With `1 for a generic one; a dot also before a nested one.</param>
	public static Type? FindType(string name, Type? near)
	{
		if (ValueFormat.TypeKeywords.TryGetValue(name, out Type? keyword))
			return keyword;
		if (types.TryGetValue((name, near), out Type? known))
			return known;
		Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
		Type? found = GetPrefixes(near).SelectMany(prefix => GetFullNames(prefix, name))
			.SelectMany(fullName => assemblies.Select(assembly => assembly.GetType(fullName, throwOnError: false)))
			.FirstOrDefault(type => type != null);
		if (found == null && !name.Contains('.'))
			found = assemblies.Where(Modules.IsOfProgram).SelectMany(GetTypes).FirstOrDefault(type => type.Name == name);
		if (found != null)
			types[(name, near)] = found;
		return found;
	}

	/// <summary>What a name may stand behind: the types and namespaces around, nothing, a using.</summary>
	static IEnumerable<string> GetPrefixes(Type? near)
	{
		foreach (Type outer in WithOuterTypes(near))
			yield return (outer.IsConstructedGenericType ? outer.GetGenericTypeDefinition() : outer).FullName + "+";
		for (string? space = near?.Namespace; !string.IsNullOrEmpty(space); space = space.Contains('.') ? space[..space.LastIndexOf('.')] : null)
			yield return space + ".";
		yield return "";
		foreach (string space in usings)
			yield return space + ".";
	}

	static IEnumerable<string> GetFullNames(string prefix, string name)
	{
		yield return prefix + name;
		// Nested types: every dot from the last one on may be a plus.
		for (int dot = name.LastIndexOf('.'); dot >= 0; dot = dot == 0 ? -1 : name.LastIndexOf('.', dot - 1)) {
			name = $"{name[..dot]}+{name[(dot + 1)..]}";
			yield return prefix + name;
		}
	}

	static bool IsNamespace(string name) => AppDomain.CurrentDomain.GetAssemblies().SelectMany(GetTypes)
		.Any(type => type.Namespace is { } space && (space == name || space.StartsWith(name + ".")));

	#endregion

	#region Members

	/// <summary>A variable, member, type or namespace.</summary>
	public static Operand? Find(string name, EvaluationScope scope)
	{
		if (scope.Variables.FirstOrDefault(variable => variable.Name == name) is { } variable)
			return variable.Error != null ? throw new EvaluationException(variable.Error) : new Operand(variable.Value, Set: variable.Set, Type: variable.Type);
		if (scope.This != null && Read(scope.This, scope.This.GetType(), name) is { } member)
			return member;
		foreach (Type type in WithOuterTypes(scope.Type)) {
			if (Read(null, type, name) is { } staticMember)
				return staticMember;
		}
		if (FindType(name, scope.Type) is { } found)
			return new Operand(found, IsType: true);
		return IsNamespace(name) ? new Operand(new Namespace(name), IsType: true) : null;
	}

	/// <summary>A field, property or, without an object, nested type.</summary>
	public static Operand? Read(object? target, Type type, string name)
	{
		foreach (Type declaring in WithBaseTypes(type).Concat(type.IsInterface ? type.GetInterfaces() : [])) {
			foreach (MemberInfo member in declaring.GetMember(name, MemberTypes.Field | MemberTypes.Property | MemberTypes.NestedType, AllDeclared)) {
				switch (member) {
					case FieldInfo field when field.IsStatic || target != null:
						return new Operand(field.GetValue(target), Set: field.IsLiteral ? null : value => field.SetValue(target, value), Type: field.FieldType);
					case PropertyInfo property when property.GetIndexParameters().Length == 0 && property.GetGetMethod(true) is { } getter && (getter.IsStatic || target != null):
						return new Operand(property.GetValue(target), Set: property.GetSetMethod(true) == null ? null : value => property.SetValue(target, value), Type: property.PropertyType);
					case Type nested when target == null:
						return new Operand(nested, IsType: true);
				}
			}
		}
		return null;
	}

	public static Operand GetMember(Operand target, string name)
	{
		switch (target.Value) {
			case null:
				throw new EvaluationException($"The value before '.{name}' is null.");
			case Namespace space:
				string fullName = $"{space.Name}.{name}";
				return new Operand((object?)FindType(fullName, near: null) ?? new Namespace(fullName), IsType: true);
			case Type type when target.IsType:
				return Read(null, type, name) ?? throw new EvaluationException($"'{ValueFormat.GetName(type)}' has no static member '{name}'.");
		}
		Type valueType = target.Value.GetType();
		Operand member = Read(target.Value, valueType, name) ?? throw new EvaluationException($"'{ValueFormat.GetName(valueType)}' has no member '{name}'.");
		if (!valueType.IsValueType || member.Set is not { } set)
			return member;
		// A member of a structure is changed in a copy, which goes back to where it came from.
		return member with {
			Set = target.Set == null ? null : value => {
				set(value);
				target.Set(target.Value);
			},
		};
	}

	public static List<MethodInfo> GetMethods(Type type, string name)
		=> [.. WithBaseTypes(type).Concat(type.GetInterfaces()).SelectMany(declaring => declaring.GetMember(name, MemberTypes.Method, AllDeclared)).OfType<MethodInfo>()];

	/// <summary>Calls a delegate in a variable, a local function or a method of the types around.</summary>
	public static Operand CallByName(CSharpOperation operation, string name, Type[]? types, Operand[] arguments, EvaluationScope scope)
	{
		if (scope.Variables.FirstOrDefault(variable => variable.Name == name) is { Value: Delegate function })
			return operation.Call(new Operand(function), "Invoke", null, arguments);
		foreach (Type type in WithOuterTypes(scope.Type)) {
			if (type.GetMethods(AllDeclared).FirstOrDefault(method => method.Name.Contains($">g__{name}|")) is { } localFunction)
				return CallLocalFunction(localFunction, name, arguments, scope);
			if (WithBaseTypes(type).SelectMany(declaring => declaring.GetMember(name, AllDeclared)).OfType<MethodInfo>().FirstOrDefault() is { } method) {
				bool isStatic = method.IsStatic || !type.IsInstanceOfType(scope.This);
				return operation.Call(isStatic ? new Operand(type, IsType: true) : new Operand(scope.This), name, types, arguments);
			}
		}
		throw new EvaluationException($"There is no method '{name}' here.");
	}

	static Operand CallLocalFunction(MethodInfo method, string name, Operand[] arguments, EvaluationScope scope)
	{
		ParameterInfo[] parameters = method.GetParameters();
		if (parameters.Length != arguments.Length) // The variables that it uses come in a hidden one.
			throw new EvaluationException($"'{name}' cannot be called here: it uses variables of the method around it, or it has {parameters.Length} parameters.");
		object? result = method.Invoke(scope.This, [.. arguments.Zip(parameters, (argument, parameter) => CSharpOperation.ConvertTo(argument, parameter.ParameterType, isCast: false))]);
		return new Operand(result, Type: method.ReturnType == typeof(void) ? typeof(void) : null);
	}

	#endregion
}
