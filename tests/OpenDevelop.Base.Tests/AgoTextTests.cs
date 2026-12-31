using ICSharpCode.Core;
using ICSharpCode.GitAddIn.Repositories;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The age of a commit above a member was English in every language.</summary>
public sealed class AgoTextTests : IDisposable
{
	public void Dispose() => SD.TearDownForUnitTests();

	[Theory]
	[InlineData(0.5, "Now")]
	[InlineData(1, "Minute.One 1")]
	[InlineData(59.9, "Minute 59")]
	[InlineData(60, "Hour.One 1")]
	[InlineData(23 * 60, "Hour 23")]
	[InlineData(24 * 60, "Day.One 1")]
	[InlineData(29 * 24 * 60, "Day 29")]
	[InlineData(30 * 24 * 60, "Month.One 1")]
	[InlineData(364 * 24 * 60, "Month 12")]
	[InlineData(365 * 24 * 60, "Year.One 1")]
	[InlineData(3 * 365 * 24 * 60, "Year 3")]
	public void The_unit_fits_the_time(double minutes, string expected)
	{
		Speak("en");
		var now = DateTimeOffset.UtcNow;
		Assert.Equal(expected, Texts.Ago(now.AddMinutes(-minutes), now));
	}

	[Theory]
	[InlineData("ru", "1 21 101", "2 4 22", "5 11 12 14 20 25 111")]
	[InlineData("pl", "1", "2 4 22", "5 12 21 25")]
	[InlineData("cs", "1", "2 4", "5 22")]
	[InlineData("ro", "1", "0 2 19 101", "20 21 100")]
	[InlineData("de", "1", "", "0 2 21")]
	[InlineData("zh-Hans", "1", "", "0 2 21")]
	public void The_language_has_its_plural_forms(string language, string one, string few, string other)
	{
		Speak(language);
		foreach (var (form, counts) in new[] { (".One", one), (".Few", few), ("", other) })
			foreach (var count in counts.Split(' ', StringSplitOptions.RemoveEmptyEntries))
				Assert.Equal("Year" + form + " " + count, StringParser.FormatCount("AddIns.Git.Ago.Year", int.Parse(count)));
	}

	[Fact]
	public void A_text_without_the_form_for_a_few_takes_the_general_one()
	{
		Speak("ru");
		Assert.Equal("Hour 2", StringParser.FormatCount("AddIns.Git.Ago.Hour", 2));
	}

	static void Speak(string language)
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IResourceService), FileChangeWatcherTests.Answering<IResourceService>.Create((name, arguments) => name switch {
			"get_Language" => language,
			"GetString" when (string)arguments[0]! is "AddIns.Git.Ago.Hour.Few" => throw new ResourceNotFoundException("AddIns.Git.Ago.Hour.Few"),
			"GetString" when (string)arguments[0]! is "AddIns.Git.Ago.Now" => "Now",
			"GetString" => ((string)arguments[0]!)["AddIns.Git.Ago.".Length..] + " ${Count}",
			_ => null
		}));
	}
}
