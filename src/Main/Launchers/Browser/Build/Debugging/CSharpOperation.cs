using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CSharp.RuntimeBinder;
using Binder = Microsoft.CSharp.RuntimeBinder.Binder;
using LinqExpression = System.Linq.Expressions.Expression;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>One operation of an expression, done by the run-time binder of C# (`dynamic`). It keeps what the binder made for the next time.</summary>
sealed class CSharpOperation
{
	readonly ConcurrentDictionary<string, CallSite> sites = [];

	static CSharpArgumentInfo Describe(Operand operand)
	{
		CSharpArgumentInfoFlags flags = operand switch {
			{ IsType: true } => CSharpArgumentInfoFlags.UseCompileTimeType | CSharpArgumentInfoFlags.IsStaticType,
			{ IsConstant: true, Value: not null } => CSharpArgumentInfoFlags.UseCompileTimeType | CSharpArgumentInfoFlags.Constant,
			{ IsConstant: true } => CSharpArgumentInfoFlags.Constant,
			_ => CSharpArgumentInfoFlags.None,
		};
		return CSharpArgumentInfo.Create(flags, null);
	}

	static CSharpArgumentInfo[] Describe(Operand first, params ReadOnlySpan<Operand> others)
	{
		var result = new CSharpArgumentInfo[others.Length + 1];
		result[0] = Describe(first);
		for (int i = 0; i < others.Length; i++)
			result[i + 1] = Describe(others[i]);
		return result;
	}

	/// <summary>Where the operation stands: in the type if it is the program's, for its private members; else in the program, as a framework's list may hold its types.</summary>
	static Type GetContext(Type type) => Modules.IsOfProgram(type.Assembly) ? type : Modules.ProgramType;

	static Type GetStaticType(Operand operand) => operand.IsType ? typeof(Type) : operand is { IsConstant: true, Value: { } value } ? value.GetType() : typeof(object);

	object? Run(string key, Type resultType, Operand[] operands, Func<CallSiteBinder> createBinder)
	{
		key += "|" + string.Join(',', operands.Select(operand => GetStaticType(operand).Name + (operand.IsType ? ((Type)operand.Value!).FullName : "")));
		CallSite site = sites.GetOrAdd(key, _ => CallSite.Create(LinqExpression.GetDelegateType([typeof(CallSite), .. operands.Select(GetStaticType), resultType]), createBinder()));
		// Read each time: the site puts a faster one there.
		var target = (Delegate)site.GetType().GetField("Target")!.GetValue(site)!;
		return target.DynamicInvoke([site, .. operands.Select(operand => operand.Value)]);
	}

	public object? Binary(ExpressionType kind, Operand left, Operand right)
	{
		if (left.IsType || right.IsType)
			throw new EvaluationException("A type is not a value.");
		if (left.IsConstant && right.IsConstant) // The compiler would have calculated it; the binder refuses.
			(left, right) = (left with { IsConstant = false }, right with { IsConstant = false });
		if (kind is ExpressionType.Equal or ExpressionType.NotEqual && (left.Value == null || right.Value == null))
			return (left.Value == null && right.Value == null) == (kind == ExpressionType.Equal);
		return Run(kind.ToString(), typeof(object), [left, right], () => Binder.BinaryOperation(CSharpBinderFlags.None, kind, Modules.ProgramType, Describe(left, right)));
	}

	public object? Unary(ExpressionType kind, Operand operand)
	{
		operand = operand with { IsConstant = false };
		return Run(kind.ToString(), typeof(object), [operand], () => Binder.UnaryOperation(CSharpBinderFlags.None, kind, Modules.ProgramType, [Describe(operand)]));
	}

	public object? New(Type type, Operand[] arguments)
	{
		if (arguments.Length == 0 && type.IsValueType)
			return Activator.CreateInstance(type);
		var target = new Operand(type, IsType: true);
		return Run("new", typeof(object), [target, .. arguments], () => Binder.InvokeConstructor(CSharpBinderFlags.None, GetContext(type), Describe(target, arguments)));
	}

	#region Elements

	public Operand Element(Operand target, Operand[] index)
	{
		if (target.Value == null)
			throw new EvaluationException("The value before '[' is null.");
		if (target.Value is Array array && index.All(operand => operand.Value is int or long or short or byte)) {
			long[] position = [.. index.Select(operand => Convert.ToInt64(operand.Value))];
			return new Operand(array.GetValue(position), Set: value => array.SetValue(value, position), Type: array.GetType().GetElementType());
		}
		return new Operand(GetElement(target, index), Set: value => SetElement(target, index, new Operand(value)));
	}

	object? GetElement(Operand target, Operand[] index) => Run("get", typeof(object), [target, .. index],
		() => Binder.GetIndex(CSharpBinderFlags.None, GetContext(target.Value!.GetType()), Describe(target, index)));

	void SetElement(Operand target, Operand[] index, Operand value) => Run("set", typeof(object), [target, .. index, value],
		() => Binder.SetIndex(CSharpBinderFlags.None, GetContext(target.Value!.GetType()), Describe(target, [.. index, value])));

	#endregion

	#region Conversions

	public static object? ConvertTo(Operand operand, Type type, bool isCast)
	{
		Type? underlying = Nullable.GetUnderlyingType(type);
		if (operand.Value == null)
			return type.IsValueType && underlying == null ? throw new EvaluationException($"null cannot become '{ValueFormat.GetName(type)}'.") : null;
		type = underlying ?? type;
		if (type.IsInstanceOfType(operand.Value))
			return operand.Value;
		CSharpBinderFlags flags = isCast ? CSharpBinderFlags.ConvertExplicit : CSharpBinderFlags.None;
		return new CSharpOperation().Run("convert", type, [operand], () => Binder.Convert(flags, type, Modules.ProgramType));
	}

	#endregion

	#region Calls

	public Operand Call(Operand target, string name, Type[]? types, Operand[] arguments)
	{
		if (target.Value == null)
			throw new EvaluationException($"The value before '.{name}' is null.");
		if (target.Value is Namespace space)
			throw new EvaluationException($"There is no type '{space.Name}'.");
		Type type = target.IsType ? (Type)target.Value : target.Value.GetType();
		List<MethodInfo> methods = MemberLookup.GetMethods(type, name);
		if (methods.Count == 0 && !target.IsType) {
			if (MemberLookup.Read(target.Value, type, name) is { Value: Delegate function })
				return Call(new Operand(function), "Invoke", null, arguments);
			return CallExtension(target, name, types, arguments) ?? throw new EvaluationException($"'{ValueFormat.GetName(type)}' has no method '{name}'.");
		}
		bool returnsNothing = methods.All(method => method.ReturnType == typeof(void));
		Type context = GetContext((methods.FirstOrDefault(method => !method.IsPublic) ?? methods.FirstOrDefault())?.DeclaringType ?? type);
		object? result = Run($"{name}<{string.Join(',', types?.Select(argument => argument.FullName) ?? [])}>", returnsNothing ? typeof(void) : typeof(object), [target, .. arguments],
			() => Binder.InvokeMember(returnsNothing ? CSharpBinderFlags.ResultDiscarded : CSharpBinderFlags.None, name, types, context, Describe(target, arguments)));
		return new Operand(result, Type: returnsNothing ? typeof(void) : null);
	}

	/// <summary>Those of LINQ and of the program.</summary>
	Operand? CallExtension(Operand target, string name, Type[]? types, Operand[] arguments)
	{
		IEnumerable<Type> ofProgram = AppDomain.CurrentDomain.GetAssemblies().Where(Modules.IsOfProgram).SelectMany(MemberLookup.GetTypes).Where(type => type.IsAbstract && type.IsSealed);
		foreach (Type type in ofProgram.Prepend(typeof(Enumerable))) {
			if (!type.GetMember(name, MemberTypes.Method, MemberLookup.AllDeclared).Any(method => method.IsDefined(typeof(ExtensionAttribute), false)))
				continue;
			try {
				return Call(new Operand(type, IsType: true), name, types, [target, .. arguments]);
			} catch (Exception e) when (e is RuntimeBinderException || e.InnerException is RuntimeBinderException) {
				// It is for another type.
			}
		}
		return null;
	}

	#endregion
}
