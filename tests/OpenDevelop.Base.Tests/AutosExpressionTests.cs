using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The Autos window lists the names the current and previous statements use.
public sealed class AutosExpressionTests
{
	static IReadOnlyList<string> Find(string previous, string current)
	{
		var type = typeof(ICSharpCode.SharpDevelop.Gui.Pads.AutosPad).Assembly.GetType("ICSharpCode.SharpDevelop.Gui.Pads.AutosPadViewModel")!;
		var method = type.GetMethod("FindExpressions", BindingFlags.Static | BindingFlags.NonPublic, [typeof(string), typeof(string)])!;
		return (IReadOnlyList<string>)method.Invoke(null, new object?[] { previous, current })!;
	}

	[Fact]
	public void TakesTheNamesOfBothLines_InOrder_OnceEach()
	{
		Assert.Equal(new[] { "answer", "message", "name" },
			Find("var answer = 42;", "var message = answer + name; // answer again"));
	}

	[Fact]
	public void KeepsMemberChains_AndDropsTheMethodTheyCall()
	{
		Assert.Equal(new[] { "doubled", "numbers", "person.Name" },
			Find(null, "var doubled = numbers.Select(n => n * 2).ToArray(); Use(person.Name);").Where(e => e != "n" && e != "Use"));
		Assert.Contains("Console", Find(null, "Console.WriteLine(message);"));
		Assert.DoesNotContain("Console.WriteLine", Find(null, "Console.WriteLine(message);"));
	}

	[Fact]
	public void ThePreviousStatement_IncludesTheLinesItsClosingBracketsBelongTo()
	{
		var type = typeof(ICSharpCode.SharpDevelop.Gui.Pads.AutosPad).Assembly.GetType("ICSharpCode.SharpDevelop.Gui.Pads.AutosPadViewModel")!;
		var method = type.GetMethod("PreviousStatementLine", BindingFlags.Static | BindingFlags.NonPublic)!;
		var lines = new[] {
			"var answer = 42;",
			"var doubled = numbers.Select(n =>",
			"{",
			"    return n * 2;",
			"}).ToArray();",
			"",
			"var message = ComputeGreeting(\"World\");",
		};
		var previous = (string)method.Invoke(null, new object[] { lines, 6 })!;
		Assert.StartsWith("var doubled = numbers.Select", previous);
		Assert.EndsWith("}).ToArray();", previous);
		Assert.Equal("var answer = 42;", (string)method.Invoke(null, new object[] { lines, 1 })!);
		Assert.Null(method.Invoke(null, new object[] { lines, 0 }));
	}

	[Fact]
	public void SkipsKeywords_StringsComments_AndConstructedTypes()
	{
		Assert.Equal(new[] { "widget", "count" },
			Find(null, "var widget = new Widget(\"text with words\"); int count = 0; // trailing words"));
		Assert.Empty(Find(null, "return true;"));
	}
}
