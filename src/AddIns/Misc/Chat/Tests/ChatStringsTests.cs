using System.Linq;
using OpenDevelop.Chat.ViewModels;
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
	public void NotInstalled_IsOneOfChatsTexts()
		=> Assert.Equal("not installed", ChatStrings.Text("NotInstalled"));

	[Fact]
	public void PendingRow_ShowsItsStateAgain_AfterALanguageSwitch()
	{
		var row = new ChatPendingRow("session", "text", isSteering: true);
		var raised = new System.Collections.Generic.List<string?>();
		row.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
		row.Relocalize();
		Assert.Equal(new[] { nameof(ChatPendingRow.StateText) }, raised);
		Assert.Equal("Steering", row.StateText);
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
