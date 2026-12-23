using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>Values, types and methods as the debugger's windows show them.</summary>
static partial class ValueFormat
{
	const int LongestText = 10000;
	/// <summary>A DebuggerDisplay may show a value with a DebuggerDisplay of its own.</summary>
	const int DeepestDisplay = 3;

	public static readonly Dictionary<string, Type> TypeKeywords = new() {
		["int"] = typeof(int), ["string"] = typeof(string), ["bool"] = typeof(bool), ["double"] = typeof(double), ["float"] = typeof(float),
		["long"] = typeof(long), ["char"] = typeof(char), ["byte"] = typeof(byte), ["object"] = typeof(object), ["decimal"] = typeof(decimal),
		["uint"] = typeof(uint), ["ulong"] = typeof(ulong), ["short"] = typeof(short), ["ushort"] = typeof(ushort), ["sbyte"] = typeof(sbyte),
		["nint"] = typeof(nint), ["nuint"] = typeof(nuint), ["void"] = typeof(void),
	};

	/// <summary>The IDE's switch for the numbers, which comes with each request.</summary>
	public static bool IsHexadecimal { get; set; }

	#region Values

	/// <summary>It has nothing to expand.</summary>
	public static bool IsSimple(Type type) => type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal);

	/// <summary>The program's code may fail.</summary>
	public static string GetTextOrError(Func<string?> getText)
	{
		try {
			return getText() ?? "";
		} catch (Exception e) {
			return $"{e.GetType().Name}: {e.Message}";
		}
	}

	public static string Format(object? value, Type? declaredType, int depth = 0)
	{
		switch (value) {
			case null:
				return "null";
			case string text:
				return Quote(text.Length > LongestText ? text[..LongestText] + "..." : text, '"');
			case char character:
				return $"{(int)character} {Quote(character.ToString(), '\'')}";
			case bool condition:
				return condition ? "true" : "false";
			case Enum:
				return value.ToString()!;
			case sbyte or byte or short or ushort or int or uint or long or ulong or nint or nuint:
				return FormatInteger((IFormattable)value, declaredType);
			case float or double or decimal:
				return ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture);
			case Type type:
				return $"{{{GetName(type)}}}";
			case Exception exception:
				return $"{{{Quote(GetTextOrError(() => exception.Message), '"')}}}";
			case Array array:
				return $"{{{GetName(array.GetType().GetElementType()!)}[{string.Join(", ", Enumerable.Range(0, array.Rank).Select(array.GetLength))}]}}";
		}
		if (depth < DeepestDisplay && FormatByAttribute(value) is { } display)
			return display;
		if (value is ICollection collection)
			return "Count = " + GetTextOrError(() => collection.Count.ToString());
		Type valueType = value.GetType();
		Type? describes = valueType.GetMethod("ToString", Type.EmptyTypes)?.DeclaringType;
		bool hasText = describes != null && describes != typeof(object) && describes != typeof(ValueType);
		return hasText ? $"{{{GetTextOrError(value.ToString)}}}" : $"{{{GetName(valueType)}}}";
	}

	static string FormatInteger(IFormattable value, Type? declaredType)
	{
		if (!IsHexadecimal && !(value is nint && declaredType == typeof(nint)))
			return value.ToString(null, CultureInfo.InvariantCulture);
		int digits = value switch {
			byte or sbyte => 2,
			short or ushort => 4,
			long or ulong => 16,
			_ => 8,
		};
		return "0x" + value.ToString("x" + digits, CultureInfo.InvariantCulture);
	}

	static string? FormatByAttribute(object value)
	{
		foreach (Type type in MemberLookup.WithBaseTypes(value.GetType())) {
			if (type.GetCustomAttribute<DebuggerDisplayAttribute>(false) is not { Value: { Length: > 0 } text })
				continue;
			try {
				return Expression.Interpolate(text, new EvaluationScope([], value, type), showsForDebugger: true);
			} catch (Exception) {
				return null; // It may use what Expression does not know.
			}
		}
		return null;
	}

	static string Quote(string text, char mark)
	{
		var result = new StringBuilder().Append(mark);
		foreach (char character in text) {
			result.Append(character switch {
				'\\' => @"\\",
				'\n' => @"\n",
				'\r' => @"\r",
				'\t' => @"\t",
				'\0' => @"\0",
				< ' ' => $"\\u{(int)character:x4}",
				_ when character == mark => "\\" + character,
				_ => character.ToString(),
			});
		}
		return result.Append(mark).ToString();
	}

	#endregion

	#region Types and methods

	public static string GetName(Type type)
	{
		if (type.IsByRef)
			return GetName(type.GetElementType()!);
		if (type.IsArray)
			return $"{GetName(type.GetElementType()!)}[{new string(',', type.GetArrayRank() - 1)}]";
		if (type.IsPointer)
			return GetName(type.GetElementType()!) + "*";
		if (Nullable.GetUnderlyingType(type) is { } underlying)
			return GetName(underlying) + "?";
		if (type.IsGenericParameter)
			return type.Name;
		if (TypeKeywords.FirstOrDefault(keyword => keyword.Value == type).Key is { } word)
			return word;
		string name = type.IsNested ? $"{GetName(type.DeclaringType!)}.{type.Name}"
			: string.IsNullOrEmpty(type.Namespace) ? type.Name : $"{type.Namespace}.{type.Name}";
		int mark = type.Name.LastIndexOf('`');
		if (mark < 0)
			return name;
		int count = int.Parse(type.Name[(mark + 1)..]); // A nested type also has the arguments of the types around it.
		return $"{name[..name.LastIndexOf('`')]}<{string.Join(", ", type.GetGenericArguments().TakeLast(count).Select(GetName))}>";
	}

	public static string GetName(ProgramFrame frame)
	{
		(string name, bool isMoved) = GetSourceName(frame.Method);
		IEnumerable<ParameterInfo> parameters = isMoved ? [] : frame.MethodBase.GetParameters().Where(parameter => parameter.Name?.StartsWith('<') != true);
		return $"{name}({string.Join(", ", parameters.Select(parameter => $"{GetName(parameter.ParameterType)} {parameter.Name}"))})";
	}

	/// <summary>Type.Method as the source calls it: the compiler moves asynchronous methods, iterators, lambdas and local functions to places of its own.</summary>
	/// <param name="IsMoved">The parameters are not those of the source.</param>
	public static (string Name, bool IsMoved) GetSourceName(WovenMethod method)
	{
		string type = method.Type.Replace('/', '.'), name = method.Name;
		bool isMoved = false;
		int made = type.IndexOf(".<", StringComparison.Ordinal);
		if (made > 0) {
			if (name == "MoveNext") {
				name = type[(type.LastIndexOf(".<", StringComparison.Ordinal) + 1)..];
				isMoved = true;
			}
			type = type[..made];
		}
		type = GenericMark().Replace(type, "");
		return ($"{type}.{(name == ".ctor" ? type.Split('.')[^1] : Unwrap(name))}", isMoved);
	}

	[GeneratedRegex(@"`\d+")]
	private static partial Regex GenericMark();

	/// <summary>
	/// &lt;Main>$ is Main; &lt;&lt;Main>$>g__Slow|0_0 is Main.Slow; &lt;Main>b__0 is Main.AnonymousMethod; &lt;M>d__1, the class of an asynchronous method, is M.
	/// </summary>
	static string Unwrap(string name)
	{
		if (!name.StartsWith('<'))
			return name;
		int depth = 0, end = 0;
		do
			depth += name[end++] switch { '<' => 1, '>' => -1, _ => 0 };
		while (depth > 0 && end < name.Length);
		string inner = Unwrap(name[1..(end - 1)]), rest = name[end..];
		if (rest.StartsWith("g__"))
			return $"{inner}.{rest[3..].Split('|')[0]}";
		return rest.StartsWith("b__") ? inner + ".AnonymousMethod" : inner;
	}

	#endregion
}
