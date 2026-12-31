#nullable enable
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace ICSharpCode.UnitTesting.Mtp
{
	// Microsoft.Testing.Platform's server-mode protocol reports each TestNode as a flat
	// dictionary with dotted/kebab keys (e.g. "location.file", "error.message",
	// "time.duration-ms") rather than nested JSON objects - see testfx's
	// Json.TestNodeSerializer.BuildTestNodeProperties. Wrapping the raw JsonElement instead of
	// binding to a fixed record keeps this forward-compatible with keys we don't know about yet.
	public sealed class MtpTestNode
	{
		readonly JsonElement _element;

		MtpTestNode(JsonElement element) => _element = element;

		public static MtpTestNode FromJson(JsonElement element) => new(element);

		public string Uid => GetString("uid") ?? string.Empty;

		public string DisplayName => GetString("display-name") ?? string.Empty;

		public string NodeType => GetString("node-type") ?? "group";

		public string? ExecutionState => GetString("execution-state");

		public string? ErrorMessage => GetString("error.message");

		public string? ErrorStackTrace => GetString("error.stacktrace");

		public string? LocationFile => GetString("location.file");

		// 1-based line of the test in LocationFile, when the host reports one: xUnit v3 and MSTest take it from
		// [CallerLineNumber] on their test attribute, so it is the attribute's line, at or above the method.
		public int? LocationLineStart
			=> GetDouble("location.line-start") is double line && line >= 1 && line <= int.MaxValue ? (int)line : null;

		// Fully-qualified declaring type name, e.g. "MyProject.CalculatorTests". Populated by
		// MSTest and xUnit.v3 today; NUnit's MTP (VSTest-bridge) host reports no location.* keys at
		// all, so this - and LocationMethodName/LocationMethodParameterCount - are null for it.
		public string? LocationType => GetString("location.type");

		/// <summary>The full name of the class that declares the test, or null when the host does not tell.</summary>
		public string? DeclaringType => string.IsNullOrEmpty(LocationType) ? DeclaringTypeOf(GetString("vstest.TestCase.FullyQualifiedName")) : LocationType;

		/// <summary>
		/// Whether both are the same test: by the uid, which a test host gives a test in the discovery and in the run. The display name does
		/// not do alone, because NUnit gives that of the method: two classes may have the same.
		/// </summary>
		public bool IsSameTest(MtpTestNode other)
			=> Uid.Length > 0 && Uid == other.Uid || DisplayName == other.DisplayName && MayBelongTo(other.DeclaringType);

		/// <summary>Whether the test may be one of the class; true as well when either is not known.</summary>
		internal bool MayBelongTo(string? type)
			=> type is null || DeclaringType is not { } own || PlainType(own) == PlainType(type);

		// "Gen`1" and "Gen<Int32>" are the class "Gen" of the source, and "Outer+Inner" is "Outer.Inner".
		static string PlainType(string type) => (type.IndexOfAny(['`', '<', '(']) is >= 0 and var end ? type[..end] : type).Replace('+', '.');

		// NUnit's adapter before version 6 names a test "Fails" and gives "Shop.Tests.Fails" beside it, without a location.
		string? DeclaringTypeOf(string? fullName)
		{
			if (fullName is null)
				return null;
			// The test's own name may hold dots, as the arguments of a [TestCase] do; so may the arguments of a fixture: Tests("a.b").Fails
			var owner = fullName.EndsWith("." + DisplayName, System.StringComparison.Ordinal)
				? WithoutArguments(fullName[..^(DisplayName.Length + 1)])
				: WithoutArguments(fullName) is var name && name.LastIndexOf('.') is > 0 and var dot ? name[..dot] : string.Empty;
			return owner.Length == 0 ? null : owner;
		}

		static string WithoutArguments(string name) => name.IndexOfAny(['(', '<']) is >= 0 and var start ? name[..start] : name;

		// Test-method name, without the declaring type. "location.method" embeds parameter types in
		// parens for a parameterized test method, e.g. "Divide(System.Int32)" - stripped here; use
		// LocationMethodParameterCount for the parameter count that implies.
		public string? LocationMethodName
		{
			get
			{
				var raw = GetString("location.method");
				if (raw is null)
					return null;
				var parenIndex = raw.IndexOf('(');
				return parenIndex >= 0 ? raw[..parenIndex] : raw;
			}
		}

		public int? LocationMethodParameterCount
		{
			get
			{
				var raw = GetString("location.method");
				if (raw is null)
					return null;
				var parenIndex = raw.IndexOf('(');
				if (parenIndex < 0)
					return 0;
				var closeIndex = raw.LastIndexOf(')');
				var inner = closeIndex > parenIndex ? raw[(parenIndex + 1)..closeIndex] : string.Empty;
				return inner.Length == 0 ? 0 : inner.Split(',').Length;
			}
		}

		public double? DurationMs => GetDouble("time.duration-ms");

		string? GetString(string propertyName)
			=> _element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
				? value.GetString()
				: null;

		double? GetDouble(string propertyName)
			=> _element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.Number
				? value.GetDouble()
				: null;

		public override string ToString()
			=> string.Create(CultureInfo.InvariantCulture, $"{DisplayName} [{ExecutionState ?? NodeType}]");

		internal string RawJson => _element.GetRawText();

		// Minimal wire shape testing/runTests accepts for its "tests" filter. The host's TestNode
		// deserializer requires "display-name" and "node-type" to be present on every element (not
		// just "uid") or it throws server-side - kebab-case keys rule out a plain anonymous object.
		internal Dictionary<string, object?> ToFilterPayload() => new()
		{
			["uid"] = Uid,
			["display-name"] = DisplayName,
			["node-type"] = NodeType,
		};
	}
}
