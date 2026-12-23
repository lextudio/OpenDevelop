using System.Collections;
using System.Diagnostics;
using System.Reflection;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>What a value shows when it is expanded: its elements or members, or what its DebuggerTypeProxy offers.</summary>
/// <param name="path">The expression of the value, if there is one.</param>
/// <param name="setValue">Puts the value back where it came from, for a structure, which is a copy here.</param>
sealed class ObjectMembers(object value, string? path, Action<object?>? setValue, bool isRaw = false)
{
	const int MostItems = 1000;
	const BindingFlags AllOfInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	readonly List<Variable> members = [];
	readonly Type type = value.GetType();
	/// <summary>With parentheses where a member's name could not follow.</summary>
	readonly string? prefix = path == null || path.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '[' or ']' or '$') ? path : $"({path})";

	public List<Variable> Get()
	{
		if (value is Array array)
			AddElements(array);
		else if (isRaw || !TryAddProxy())
			AddMembers();
		return members;
	}

	void AddElements(Array array)
	{
		int[] position = [.. Enumerable.Range(0, array.Rank).Select(array.GetLowerBound)];
		for (long n = 0; n < array.LongLength; n++) {
			if (n == MostItems) {
				members.Add(new Variable("...", null, Error: $"{array.LongLength - MostItems} more"));
				return;
			}
			int[] here = [.. position];
			string name = $"[{string.Join(", ", here)}]";
			members.Add(new Variable(name, array.GetValue(here), type.GetElementType(), item => array.SetValue(item, here), Path: prefix + name));
			for (int dimension = array.Rank - 1; dimension >= 0 && ++position[dimension] > array.GetUpperBound(dimension); dimension--)
				position[dimension] = array.GetLowerBound(dimension);
		}
	}

	bool TryAddProxy()
	{
		foreach (Type declaring in MemberLookup.WithBaseTypes(type)) {
			if (declaring.GetCustomAttribute<DebuggerTypeProxyAttribute>(false) is not { } attribute)
				continue;
			try {
				Type? proxy = Type.GetType(attribute.ProxyTypeName) ?? declaring.Assembly.GetType(attribute.ProxyTypeName.Split(',')[0]);
				if (proxy is { IsGenericTypeDefinition: true })
					proxy = proxy.MakeGenericType(declaring.GetGenericArguments());
				object view = Activator.CreateInstance(proxy!, AllOfInstance, null, [value], null)!;
				foreach (PropertyInfo property in proxy!.GetProperties(BindingFlags.Instance | BindingFlags.Public))
					AddProperty(property, view, isOfProxy: true);
				members.Add(new Variable("Raw View", null, Children: () => new ObjectMembers(value, path, setValue, isRaw: true).Get()));
				return true;
			} catch (Exception) { // The members themselves are still there to show.
				members.Clear();
				return false;
			}
		}
		return false;
	}

	void AddMembers()
	{
		var names = new HashSet<string>();
		List<MemberInfo> staticMembers = [];
		foreach (Type declaring in MemberLookup.WithBaseTypes(type).TakeWhile(type => type != typeof(object) && type != typeof(ValueType))) {
			foreach (MemberInfo member in declaring.GetFields(MemberLookup.AllDeclared).Concat<MemberInfo>(declaring.GetProperties(MemberLookup.AllDeclared)).Where(CanBeShown)) {
				if (member is FieldInfo { IsStatic: true } or PropertyInfo { GetMethod.IsStatic: true })
					staticMembers.Add(member);
				else if (!names.Add(member.Name))
					continue; // A derived type's own one hides it.
				else if (member is PropertyInfo property)
					AddProperty(property, value, isOfProxy: false);
				else
					AddField((FieldInfo)member);
			}
		}
		members.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
		if (value is IEnumerable sequence and not ICollection && !isRaw)
			members.Add(new Variable("Results View", null, Children: () => GetResults(sequence)));
		if (staticMembers.Count > 0)
			members.Add(new Variable("Static members", null, Children: () => [.. staticMembers.Select(GetStaticMember)]));
	}

	/// <summary>Not what the compiler made or an interface wants, nor what cannot become an object.</summary>
	static bool CanBeShown(MemberInfo member) => !member.Name.Contains('<') && !member.Name.Contains('.') && member switch {
		PropertyInfo property => property.CanRead && property.GetIndexParameters().Length == 0 && property.PropertyType is { IsByRefLike: false, IsByRef: false, IsPointer: false },
		FieldInfo field => !field.FieldType.IsPointer,
		_ => false,
	};

	void AddField(FieldInfo field)
	{
		if (isRaw || field.GetCustomAttribute<DebuggerBrowsableAttribute>()?.State != DebuggerBrowsableState.Never)
			Add(field.Name, field.GetValue(value), field.FieldType, item => field.SetValue(value, item));
	}

	/// <param name="isOfProxy">It is no member of the value: it has no path and cannot be set.</param>
	void AddProperty(PropertyInfo property, object target, bool isOfProxy)
	{
		DebuggerBrowsableState? state = property.GetCustomAttribute<DebuggerBrowsableAttribute>()?.State;
		if (state == DebuggerBrowsableState.Never && !isRaw)
			return;
		object? result;
		try {
			result = property.GetValue(target);
		} catch (Exception e) {
			string error = $"'{property.Name}' threw an exception of type '{(e.InnerException ?? e).GetType().FullName}'";
			members.Add(new Variable(property.Name, null, property.PropertyType, Error: error));
			return;
		}
		if (state == DebuggerBrowsableState.RootHidden && result is IEnumerable items)
			AddItems(items);
		else if (isOfProxy)
			members.Add(new Variable(property.Name, result, property.PropertyType));
		else
			Add(property.Name, result, property.PropertyType, property.GetSetMethod(true) == null ? null : item => property.SetValue(target, item));
	}

	void Add(string name, object? member, Type memberType, Action<object?>? set)
	{
		if (set != null && type.IsValueType) {
			Action<object?> setInCopy = set;
			set = setValue == null ? null : item => {
				setInCopy(item);
				setValue(value);
			};
		}
		members.Add(new Variable(name, member, memberType, set, Path: prefix == null ? null : $"{prefix}.{name}"));
	}

	/// <summary>The items of a collection stand in the place of the proxy's property.</summary>
	void AddItems(IEnumerable items)
	{
		var list = value as IList;
		Type? itemType = list == null ? null
			: type.GetInterfaces().FirstOrDefault(implemented => implemented.IsGenericType && implemented.GetGenericTypeDefinition() == typeof(IList<>))?.GetGenericArguments()[0];
		int index = 0;
		foreach (object? item in items) {
			if (index == MostItems) {
				members.Add(new Variable("...", null, Error: "more"));
				return;
			}
			int here = index++;
			string name = $"[{here}]";
			Action<object?>? set = list is { IsReadOnly: false } ? newItem => list[here] = newItem : null;
			members.Add(new Variable(GetItemName(item) ?? name, item, itemType ?? item?.GetType(), set, Path: list == null || prefix == null ? null : prefix + name));
		}
	}

	/// <summary>Such as the key of a dictionary's entry.</summary>
	static string? GetItemName(object? item)
	{
		if (item?.GetType().GetCustomAttribute<DebuggerDisplayAttribute>() is not { Name: { Length: > 0 } name })
			return null;
		try {
			return Expression.Interpolate(name, new EvaluationScope([], item, item.GetType()), showsForDebugger: true);
		} catch (Exception) {
			return null;
		}
	}

	static List<Variable> GetResults(IEnumerable sequence)
		=> [.. sequence.Cast<object?>().Take(MostItems).Select((item, index) => new Variable($"[{index}]", item, item?.GetType()))];

	static Variable GetStaticMember(MemberInfo member)
	{
		string path = $"{ValueFormat.GetName(member.DeclaringType!)}.{member.Name}";
		try {
			return member switch {
				FieldInfo { IsLiteral: false, IsInitOnly: false } field => new Variable(field.Name, field.GetValue(null), field.FieldType, item => field.SetValue(null, item), Path: path),
				FieldInfo field => new Variable(field.Name, field.GetValue(null), field.FieldType, Path: path),
				_ => new Variable(member.Name, ((PropertyInfo)member).GetValue(null), ((PropertyInfo)member).PropertyType, Path: path),
			};
		} catch (Exception e) {
			return new Variable(member.Name, null, Error: (e.InnerException ?? e).Message);
		}
	}
}
