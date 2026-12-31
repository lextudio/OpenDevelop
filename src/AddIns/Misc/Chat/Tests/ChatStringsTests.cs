using System.Linq;
using OpenDevelop.Chat.Providers;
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

	/// <summary>A new user without an agent reads this first.</summary>
	[Fact]
	public void AMissingAgent_IsToldInTheTextsOfTheResources()
	{
		Assert.Equal("Codex is not available. Install the Codex CLI and make sure 'codex' is on PATH, or set OD_CODEX_BIN to its absolute path.", new CodexSessionProvider("codex").InstallHint);
		Assert.Equal("Could not start 'agent'. Install it and make sure it is on PATH.", ChatStrings.CannotStart("agent"));
		Assert.Equal("Could not start 'agent'. Run setup.", ChatStrings.CannotStart("agent", "Run setup."));
	}

	/// <summary>A name in the code without a text would be shown as its key.</summary>
	[Theory]
	[InlineData("NotAvailable")]
	[InlineData("NotOnPath")]
	[InlineData("CannotStart")]
	[InlineData("InstallOnPath")]
	[InlineData("Stopped")]
	[InlineData("Ended")]
	[InlineData("EndedWith")]
	[InlineData("NotAnswered")]
	[InlineData("NotFinished")]
	[InlineData("NoOutput")]
	[InlineData("ExitCode")]
	[InlineData("NoErrorOutput")]
	[InlineData("Failed")]
	[InlineData("FailedWith")]
	[InlineData("ProtocolVersion")]
	[InlineData("NoSession")]
	[InlineData("Refused")]
	[InlineData("LengthLimit")]
	[InlineData("RequestLimit")]
	[InlineData("AgentStopped")]
	public void AnError_HasAText(string name)
		=> Assert.DoesNotContain("OpenDevelop.Chat.", ChatStrings.Format("Error." + name, 1, 2, 3));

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
