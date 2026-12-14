using OpenDevelop.Chat;
using Xunit;

namespace OpenDevelop.Chat.Tests;

public sealed class InlineCompletionPromptTests
{
	[Fact]
	public void Build_MarksTheCaret_AndNamesTheFile()
	{
		string prompt = InlineCompletionPrompt.Build("/src/Numbers.cs", "int a = 1;\nreturn a;", 11);
		Assert.Contains("File: Numbers.cs", prompt);
		Assert.EndsWith("int a = 1;\n<CURSOR>return a;", prompt);
		Assert.Contains("ONLY the text to insert", prompt);
	}

	[Fact]
	public void Build_BoundsTheContextAroundTheCaret()
	{
		string text = new string('a', 10000) + new string('b', 10000);
		string prompt = InlineCompletionPrompt.Build("x.cs", text, 10000);
		string code = prompt.Substring(prompt.IndexOf("---\n", StringComparison.Ordinal) + 4);
		Assert.Equal(new string('a', InlineCompletionPrompt.PrefixLength) + "<CURSOR>" + new string('b', InlineCompletionPrompt.SuffixLength), code);
	}

	[Theory]
	[InlineData("foreach (var v in values)\n    total += v;\n", "foreach (var v in values)\n    total += v;")]
	[InlineData("```csharp\ntotal += 1;\n```", "total += 1;")]
	[InlineData("```\r\nx++;\r\n```\r\n", "x++;")]
	[InlineData("a<CURSOR>b", "ab")]
	[InlineData("   \n", null)]
	[InlineData("```\n```", null)]
	public void CleanAnswer_KeepsOnlyTheInsertion(string answer, string? expected)
		=> Assert.Equal(expected, InlineCompletionPrompt.CleanAnswer(answer));
}
