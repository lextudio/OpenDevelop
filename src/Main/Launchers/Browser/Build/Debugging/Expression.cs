using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Microsoft.CSharp.RuntimeBinder;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>A value with the name and the type that it was declared with.</summary>
/// <param name="Error">Stands in the place of the value.</param>
/// <param name="Path">The expression that gives the value.</param>
/// <param name="Children">Of an entry that only groups others.</param>
sealed record Variable(string Name, object? Value, Type? Type = null, Action<object?>? Set = null, string? Error = null, string? Path = null, Func<List<Variable>>? Children = null);

/// <summary>What the names in an expression mean.</summary>
/// <param name="Type">Where the expression stands.</param>
sealed record EvaluationScope(IReadOnlyList<Variable> Variables, object? This, Type? Type)
{
	/// <summary>What stands before the ?. of the part that is evaluated.</summary>
	public Operand Receiver { get; init; }
}

/// <param name="Value">A <see cref="System.Type"/> or <see cref="Namespace"/> with <see cref="IsType"/>.</param>
/// <param name="IsConstant">A literal, which C# also converts to smaller types.</param>
readonly record struct Operand(object? Value, bool IsType = false, bool IsConstant = false, Action<object?>? Set = null, Type? Type = null);

/// <summary>
/// A C# expression over the variables of a frame: members, elements, calls, `new`, casts, operators, assignments, interpolated text. The operators and
/// the choice of an overload are C#'s own (<see cref="CSharpOperation"/>). It has no lambda expressions, queries or patterns.
/// </summary>
sealed class Expression
{
	delegate Operand Node(EvaluationScope scope);

	const int ComparisonLevel = 4, ShiftLevel = 5;
	static readonly string[][] operatorLevels = [["|"], ["^"], ["&"], ["==", "!="], ["<", ">", "<=", ">="], ["<<", ">>"], ["+", "-"], ["*", "/", "%"]];
	/// <summary>The condition of a breakpoint runs often.</summary>
	static readonly ConcurrentDictionary<string, Expression> parsed = [];

	readonly string text;
	readonly ExpressionLexer lexer;
	readonly Node root;

	public static Expression Parse(string text) => parsed.GetOrAdd(text, text => new Expression(text));

	Expression(string text)
	{
		this.text = text;
		lexer = new ExpressionLexer(text);
		if (Current.Kind == TokenKind.End)
			throw new EvaluationException("An expression is expected.");
		root = ParseAssignment();
		if (Current.Kind != TokenKind.End)
			throw Unexpected();
	}

	public Operand Evaluate(EvaluationScope scope)
	{
		try {
			Operand result = root(scope);
			if (result.IsType)
				throw new EvaluationException(result.Value is Namespace ? $"There is no '{text}'." : $"'{text}' is a type.");
			return result;
		} catch (TargetInvocationException e) when (e.InnerException != null) {
			throw e.InnerException is EvaluationException or RuntimeBinderException ? new EvaluationException(e.InnerException.Message)
				: new EvaluationException($"{e.InnerException.GetType().FullName}: {e.InnerException.Message}");
		} catch (RuntimeBinderException e) {
			throw new EvaluationException(e.Message);
		}
	}

	Token Current => lexer.Current;

	EvaluationException Unexpected() => new(Current.Kind == TokenKind.End ? $"The expression '{text}' is not complete." : $"'{Current.Text}' is not expected here in '{text}'.");

	bool Take(string word)
	{
		if (!Current.IsOperator(word))
			return false;
		lexer.Next();
		return true;
	}

	void Require(string word)
	{
		if (!Take(word))
			throw Unexpected();
	}

	#region Operators

	Node ParseAssignment()
	{
		Node left = ParseConditional();
		if (Take("=")) {
			Node right = ParseAssignment();
			return scope => Assign(left(scope), right(scope));
		}
		if (Take("??=")) {
			Node right = ParseAssignment();
			return scope => {
				Operand target = left(scope);
				return target.Value != null ? target : Assign(target, right(scope));
			};
		}
		if (Current.Kind == TokenKind.Operator && Current.Text is [.. var name, '='] && GetOperator(name) is { } kind) {
			lexer.Next();
			Node right = ParseAssignment();
			var operation = new CSharpOperation();
			return scope => {
				Operand target = left(scope);
				return Assign(target, new Operand(operation.Binary(kind, target, right(scope))));
			};
		}
		return left;
	}

	static Operand Assign(Operand target, Operand value)
	{
		if (target.Set == null)
			throw new EvaluationException("This cannot be assigned to.");
		object? converted = target.Type == null || value.Value?.GetType() == target.Type ? value.Value : CSharpOperation.ConvertTo(value, target.Type, isCast: false);
		target.Set(converted);
		return new Operand(converted);
	}

	Node ParseConditional()
	{
		Node test = ParseCoalesce();
		if (!Take("?"))
			return test;
		Node yes = ParseAssignment();
		Require(":");
		Node no = ParseAssignment();
		return scope => IsTrue(test(scope)) ? yes(scope) : no(scope);
	}

	Node ParseCoalesce()
	{
		Node left = ParseOr();
		if (!Take("??"))
			return left;
		Node right = ParseCoalesce();
		return scope => left(scope) is { Value: not null } value ? value : right(scope);
	}

	Node ParseOr()
	{
		Node left = ParseAnd();
		if (!Take("||"))
			return left;
		Node right = ParseOr();
		return scope => new Operand(IsTrue(left(scope)) || IsTrue(right(scope)));
	}

	Node ParseAnd()
	{
		Node left = ParseBinary(0);
		if (!Take("&&"))
			return left;
		Node right = ParseAnd();
		return scope => new Operand(IsTrue(left(scope)) && IsTrue(right(scope)));
	}

	static bool IsTrue(Operand operand) => operand.Value as bool? ?? throw new EvaluationException("A condition has to be true or false.");

	static ExpressionType? GetOperator(string text) => text switch {
		"|" => ExpressionType.Or,
		"^" => ExpressionType.ExclusiveOr,
		"&" => ExpressionType.And,
		"==" => ExpressionType.Equal,
		"!=" => ExpressionType.NotEqual,
		"<" => ExpressionType.LessThan,
		">" => ExpressionType.GreaterThan,
		"<=" => ExpressionType.LessThanOrEqual,
		">=" => ExpressionType.GreaterThanOrEqual,
		"<<" => ExpressionType.LeftShift,
		">>" => ExpressionType.RightShift,
		"+" => ExpressionType.Add,
		"-" => ExpressionType.Subtract,
		"*" => ExpressionType.Multiply,
		"/" => ExpressionType.Divide,
		"%" => ExpressionType.Modulo,
		_ => null,
	};

	Node ParseBinary(int level)
	{
		if (level == operatorLevels.Length)
			return ParseUnary();
		Node left = ParseBinary(level + 1);
		while (true) {
			if (level == ComparisonLevel && (Current.IsName("is") || Current.IsName("as"))) {
				left = ParseTypeTest(left);
				continue;
			}
			string name = Current.Text;
			bool isRightShift = Current.IsOperator(">") && lexer.Following == '>';
			if (isRightShift && level == ShiftLevel) {
				lexer.Next();
				name = ">>";
			} else if (isRightShift || !Current.IsOperator(operatorLevels[level])) {
				return left;
			}
			lexer.Next();
			Node first = left, second = ParseBinary(level + 1);
			ExpressionType kind = GetOperator(name)!.Value;
			var operation = new CSharpOperation();
			left = scope => new Operand(operation.Binary(kind, first(scope), second(scope)));
		}
	}

	/// <summary>is T, is not T, is null, is not null, as T</summary>
	Node ParseTypeTest(Node operand)
	{
		bool isTest = Current.IsName("is");
		lexer.Next();
		bool isNegated = isTest && Current.IsName("not");
		if (isNegated)
			lexer.Next();
		if (isTest && Current.IsName("null")) {
			lexer.Next();
			return scope => new Operand(operand(scope).Value == null != isNegated);
		}
		TypeName type = ParseTypeName() ?? throw Unexpected();
		return scope => {
			object? value = operand(scope).Value;
			bool fits = type.Resolve(scope).IsInstanceOfType(value);
			return new Operand(isTest ? fits != isNegated : fits ? value : null);
		};
	}

	Node ParseUnary()
	{
		if (Current.IsOperator("-", "+", "!", "~")) {
			ExpressionType kind = Current.Text switch {
				"-" => ExpressionType.Negate,
				"+" => ExpressionType.UnaryPlus,
				"!" => ExpressionType.Not,
				_ => ExpressionType.OnesComplement,
			};
			lexer.Next();
			Node operand = ParseUnary();
			var operation = new CSharpOperation();
			return scope => {
				Operand value = operand(scope);
				return new Operand(operation.Unary(kind, value), IsConstant: value.IsConstant);
			};
		}
		if (Current.IsOperator("++", "--")) {
			Func<Operand, Operand> change = ParseStep();
			Node operand = ParseUnary();
			return scope => change(operand(scope));
		}
		return ParseCast() ?? ParsePostfix(ParsePrimary());
	}

	/// <summary>++ or --</summary>
	Func<Operand, Operand> ParseStep()
	{
		ExpressionType kind = Current.Text == "++" ? ExpressionType.Add : ExpressionType.Subtract;
		lexer.Next();
		var operation = new CSharpOperation();
		return target => Assign(target, new Operand(operation.Binary(kind, target, new Operand(1, IsConstant: true))));
	}

	/// <summary>A type in parentheses, followed by something that can be cast. Else null.</summary>
	Node? ParseCast()
	{
		Token start = Current;
		if (Take("(") && ParseTypeName() is { } type && Take(")") && CanBeCast(type)) {
			Node operand = ParseUnary();
			return scope => new Operand(CSharpOperation.ConvertTo(operand(scope), type.Resolve(scope), isCast: true));
		}
		lexer.Current = start;
		return null;

		bool CanBeCast(TypeName type) => Current.Kind switch {
			TokenKind.Name => Current.Text is not ("is" or "as"),
			TokenKind.Literal => true,
			_ => Current.IsOperator("(", "!", "~") || Current.IsOperator("-") && type.IsKeyword, // (a) - b
		};
	}

	#endregion

	#region Members, elements, calls

	Node ParsePostfix(Node left)
	{
		while (true) {
			Node target = left;
			if (Take(".")) {
				left = ParseMember(target);
			} else if (Take("?.")) {
				return ParseIfNotNull(target, ParseMember);
			} else if (Current.IsOperator("?") && lexer.Following == '[') {
				lexer.Next();
				return ParseIfNotNull(target, ParseElement);
			} else if (Current.IsOperator("[")) {
				left = ParseElement(target);
			} else if (Current.IsOperator("++", "--")) {
				Func<Operand, Operand> change = ParseStep();
				left = scope => {
					Operand before = target(scope);
					change(before);
					return new Operand(before.Value);
				};
			} else if (!Take("!")) {
				return left;
			}
		}
	}

	/// <summary>Without a value before it, the whole chain behind ?. or ?[ is null.</summary>
	Node ParseIfNotNull(Node target, Func<Node, Node> parseNext)
	{
		Node rest = ParsePostfix(parseNext(scope => scope.Receiver));
		return scope => {
			Operand value = target(scope);
			return value.Value == null ? new Operand(null) : rest(scope with { Receiver = value });
		};
	}

	Node ParseMember(Node target)
	{
		if (Current.Kind != TokenKind.Name)
			throw Unexpected();
		string name = Current.Text;
		lexer.Next();
		TypeName[]? types = ParseTypeArguments();
		if (ParseArguments("(", ")") is not { } arguments)
			return scope => MemberLookup.GetMember(target(scope), name);
		var operation = new CSharpOperation();
		return scope => operation.Call(target(scope), name, Resolve(types, scope), Evaluate(arguments, scope));
	}

	Node ParseElement(Node target)
	{
		Node[] index = ParseArguments("[", "]")!;
		var operation = new CSharpOperation();
		return scope => operation.Element(target(scope), Evaluate(index, scope));
	}

	static Type[]? Resolve(TypeName[]? types, EvaluationScope scope) => types?.Select(type => type.Resolve(scope)).ToArray();
	static Operand[] Evaluate(Node[] nodes, EvaluationScope scope) => [.. nodes.Select(node => node(scope))];

	/// <summary>Null when they do not follow here.</summary>
	Node[]? ParseArguments(string open, string close)
	{
		if (!Take(open))
			return null;
		if (Take(close))
			return [];
		List<Node> arguments = [];
		do
			arguments.Add(ParseAssignment());
		while (Take(","));
		Require(close);
		return [.. arguments];
	}

	#endregion

	#region Names and literals

	Node ParsePrimary()
	{
		if (Current.Kind == TokenKind.Literal) {
			object value = Current.Literal!;
			lexer.Next();
			if (value is InterpolatedText interpolated)
				return scope => new Operand(Interpolate(interpolated.Text, scope, showsForDebugger: false));
			return Constant(value);
		}
		if (Take("(")) {
			Node inner = ParseAssignment();
			Require(")");
			return inner;
		}
		if (Current.Kind != TokenKind.Name)
			throw Unexpected();
		string name = Current.Text;
		lexer.Next();
		return name switch {
			"true" => Constant(true),
			"false" => Constant(false),
			"null" => Constant(null),
			"this" => scope => new Operand(scope.This ?? throw new EvaluationException("There is no 'this' here.")),
			"typeof" => ParseTypeOperand(type => type),
			"default" => ParseTypeOperand(type => type.IsValueType ? Activator.CreateInstance(type) : null),
			"nameof" => ParseNameOf(),
			"new" => ParseNew(),
			_ => ParseName(name),
		};
	}

	static Node Constant(object? value) => _ => new Operand(value, IsConstant: true);

	Node ParseTypeOperand(Func<Type, object?> getValue)
	{
		Require("(");
		TypeName type = ParseTypeName() ?? throw Unexpected();
		Require(")");
		return scope => new Operand(getValue(type.Resolve(scope)));
	}

	Node ParseNameOf()
	{
		Require("(");
		int start = Current.Start;
		ParseAssignment();
		string name = text[start..Current.Start].Trim().Split('.')[^1];
		Require(")");
		return Constant(name);
	}

	Node ParseNew()
	{
		TypeName type = ParseTypeName(allowsArray: false) ?? throw Unexpected();
		if (ParseArguments("[", "]") is { } size)
			return ParseNewArray(type, size);
		Node[] arguments = ParseArguments("(", ")") ?? [];
		var operation = new CSharpOperation();
		return scope => new Operand(operation.New(type.Resolve(scope), Evaluate(arguments, scope)));
	}

	Node ParseNewArray(TypeName type, Node[] size)
	{
		Node[]? items = ParseArguments("{", "}");
		if (items == null && size.Length != 1)
			throw new EvaluationException("Only arrays of one dimension can be made here.");
		return scope => {
			Type elementType = type.Resolve(scope);
			if (items == null)
				return new Operand(Array.CreateInstance(elementType, Convert.ToInt32(size[0](scope).Value)));
			var array = Array.CreateInstance(elementType, items.Length);
			for (int i = 0; i < items.Length; i++)
				array.SetValue(CSharpOperation.ConvertTo(items[i](scope), elementType, isCast: false), i);
			return new Operand(array);
		};
	}

	Node ParseName(string name)
	{
		if (Current.IsOperator("=>"))
			throw new EvaluationException("The debugger of the browser does not evaluate lambda expressions.");
		TypeName[]? types = ParseTypeArguments();
		if (ParseArguments("(", ")") is { } arguments) {
			var operation = new CSharpOperation();
			return scope => MemberLookup.CallByName(operation, name, Resolve(types, scope), Evaluate(arguments, scope), scope);
		}
		if (types != null) {
			var type = new TypeName(name, types);
			return scope => new Operand(type.Resolve(scope), IsType: true);
		}
		return scope => MemberLookup.Find(name, scope) ?? throw new EvaluationException($"The name '{name}' does not exist here.");
	}

	/// <summary>Of a method or a generic type: only when what follows cannot follow the right side of a comparison.</summary>
	TypeName[]? ParseTypeArguments()
	{
		Token start = Current;
		if (ParseTypeList() is { } types && Current.IsOperator("(", ".", ")"))
			return types;
		lexer.Current = start;
		return null;
	}

	/// <summary>&lt;A, B>, or null.</summary>
	TypeName[]? ParseTypeList()
	{
		if (!Take("<"))
			return null;
		List<TypeName> types = [];
		do {
			if (ParseTypeName() is not { } type)
				return null;
			types.Add(type);
		} while (Take(","));
		return Take(">") ? [.. types] : null;
	}

	/// <summary>Null when none is here; the position is anywhere then.</summary>
	TypeName? ParseTypeName(bool allowsArray = true)
	{
		if (Current.Kind != TokenKind.Name || Current.Text is "is" or "as")
			return null;
		string name = Current.Text;
		lexer.Next();
		while (Take(".")) {
			if (Current.Kind != TokenKind.Name)
				return null;
			name += "." + Current.Text;
			lexer.Next();
		}
		Token start = Current;
		TypeName[]? arguments = ParseTypeList();
		if (arguments == null)
			lexer.Current = start;
		bool isNullable = Current.IsOperator("?") && lexer.Following is ')' or '>' or ',' or '[' && Take("?");
		int ranks = 0;
		while (allowsArray && Current.IsOperator("[") && lexer.Following == ']') {
			lexer.Next();
			lexer.Next();
			ranks++;
		}
		return new TypeName(name, arguments, isNullable, ranks);
	}

	#endregion

	/// <summary>Text with {expressions}: a log message, a DebuggerDisplay or an interpolated text.</summary>
	/// <param name="showsForDebugger">Text gets quotation marks except with ",nq".</param>
	public static string Interpolate(string text, EvaluationScope scope, bool showsForDebugger)
	{
		var result = new StringBuilder();
		for (int i = 0; i < text.Length; i++) {
			char character = text[i], next = i + 1 < text.Length ? text[i + 1] : '\0';
			if (character is '{' or '}' && next == character || character == '\\' && next is '{' or '}') {
				result.Append(next);
				i++;
				continue;
			}
			if (character != '{') {
				result.Append(character);
				continue;
			}
			(int end, int formatStart) = FindEnd(text, i);
			if (end < 0)
				return result.Append(text, i, text.Length - i).ToString();
			object? value = Parse(text[(i + 1)..formatStart]).Evaluate(scope).Value;
			result.Append(Format(value, text[formatStart..end], showsForDebugger));
			i = end;
		}
		return result.ToString();
	}

	/// <summary>The brace that belongs to the one at <paramref name="start"/>, or -1, and where the expression between them ends: there, or at ",…" or ":…".</summary>
	static (int End, int FormatStart) FindEnd(string text, int start)
	{
		int depth = 0, formatStart = -1;
		bool isInText = false;
		for (int i = start; i < text.Length; i++) {
			char character = text[i];
			if (character == '"')
				isInText = !isInText;
			if (isInText)
				continue;
			if (character is '{' or '(' or '[')
				depth++;
			else if (character is '}' or ')' or ']' && --depth == 0)
				return (i, formatStart < 0 ? i : formatStart);
			else if (depth == 1 && formatStart < 0 && (character == ',' || character == ':' && !text[(start + 1)..i].Contains('?')))
				formatStart = i;
		}
		return (-1, -1);
	}

	static string? Format(object? value, string format, bool showsForDebugger)
	{
		if (format == ",nq" && value is string text)
			return text;
		if (showsForDebugger)
			return ValueFormat.Format(value, value?.GetType(), depth: 1);
		if (format is not ("" or ",nq"))
			return string.Format("{0" + format + "}", value);
		bool hasText = value is null or string or char or bool or IFormattable || value.GetType().GetMethod("ToString", Type.EmptyTypes)?.DeclaringType != typeof(object);
		return hasText ? value?.ToString() : ValueFormat.Format(value, value!.GetType(), depth: 1);
	}
}
