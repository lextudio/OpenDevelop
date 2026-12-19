using System.Linq;
using Xunit;

namespace OpenDevelop.Chat.Tests;

public class ChatStringsTests
{
	[Fact]
	public void Text_AnswersInEnglish_BeforeTheIdeGivesItsLanguage()
	{
		Assert.Equal("Default model", ChatStrings.Text("DefaultModel"));
		Assert.Equal("Started a new Codex conversation in /work.", ChatStrings.Format("Status.Started", "Codex", "/work"));
	}

	[Fact]
	public void Text_OfAnUnknownName_IsItsKey()
		=> Assert.Equal("OpenDevelop.Chat.NoSuchText", ChatStrings.Text("NoSuchText"));

	[Fact]
	public void Merge_TakesTheIdesAnswer_AndLeavesEnglishForKeysItDoesNotKnow()
	{
		var texts = ChatStrings.Merge(["A", "B", "C"], ["甲", "${res:B}", ""]);
		Assert.Equal(new[] { "A" }, texts.Keys.ToArray());
		Assert.Equal("甲", texts["A"]);
	}

	[Fact]
	public void Merge_OfAnAnswerWithTheWrongNumberOfParts_KeepsEnglish()
		=> Assert.Empty(ChatStrings.Merge(["A", "B"], ["甲"]));
}
