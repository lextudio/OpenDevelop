using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.SharpDevelop.Debugging;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The exception helper card names the type as the exception list does and copies the whole chain.
public sealed class ExceptionHelperCardTests
{
	static readonly System.Type Card = typeof(DapSession).Assembly.GetType("Debugger.AddIn.Service.ExceptionHelperCard")!;

	static T Call<T>(System.Type type, string name, params object?[] args)
		=> (T)type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, args)!;

	[Fact]
	public void InnerExceptions_FollowTheChain_OutermostFirst()
	{
		var details = JsonNode.Parse("""
			{ "fullTypeName": "System.InvalidOperationException", "message": "outer",
			  "innerException": [ { "fullTypeName": "System.IO.IOException", "message": "middle",
			    "innerException": [ { "typeName": "FormatException" } ] } ] }
			""")!.AsObject();
		Assert.Equal(new[] { "System.IO.IOException: middle", "FormatException" },
			Call<IReadOnlyList<string>>(typeof(DapSession), "InnerExceptions", details));
		Assert.Empty(Call<IReadOnlyList<string>>(typeof(DapSession), "InnerExceptions", new JsonObject()));
	}

	[Fact]
	public void TypeName_DropsTheRuntime_AndDetailsHoldTheChain()
	{
		var exception = new DapExceptionInfo {
			ExceptionId = "CLR/System.InvalidOperationException", Description = "Exception thrown: ...", Message = "outer",
			StackTrace = "   at Program.Fail()", InnerExceptions = new[] { "System.IO.IOException: middle" },
		};
		Assert.Equal("System.InvalidOperationException", Call<string>(Card, "TypeName", exception));
		Assert.Equal("System.InvalidOperationException: outer" + System.Environment.NewLine + " ---> System.IO.IOException: middle"
			+ System.Environment.NewLine + "   at Program.Fail()", Call<string>(Card, "Details", exception));
		Assert.Equal(string.Empty, Call<string>(Card, "TypeName", new DapExceptionInfo()));
	}

	static string[] Toggle(string[] list, bool breakOnHandled)
	{
		var entries = new List<ExceptionFilterEntry>();
		foreach (var e in list)
			entries.Add(new ExceptionFilterEntry(e.TrimStart('!')) { IsActive = !e.StartsWith('!') });
		var result = Call<List<ExceptionFilterEntry>>(Card, "WithBreakOnHandled", entries, "X", breakOnHandled);
		return result.ConvertAll(e => (e.IsActive ? "" : "!") + e.Expression).ToArray();
	}

	[Theory]
	// Every exception stopped: X stops no more, the others still do; checked again, all stop as before.
	[InlineData(new string[0], false, new[] { "System.Exception", "!X" })]
	[InlineData(new[] { "System.Exception", "!X" }, true, new[] { "System.Exception" })]
	// Only X stopped: none stops; checked again, X stops, not every exception.
	[InlineData(new[] { "X" }, false, new[] { "!X" })]
	[InlineData(new[] { "!X" }, true, new[] { "X" })]
	// Y and X stopped: Y still does; checked again, X does too.
	[InlineData(new[] { "Y", "X" }, false, new[] { "Y", "!X" })]
	[InlineData(new[] { "Y", "!X" }, true, new[] { "Y", "X" })]
	// Already covered by an entry naming several types.
	[InlineData(new[] { "Y, X" }, true, new[] { "Y, X" })]
	public void BreakOnHandled_ChangesOnlyThatType(string[] list, bool breakOnHandled, string[] expected)
		=> Assert.Equal(expected, Toggle(list, breakOnHandled));
}
