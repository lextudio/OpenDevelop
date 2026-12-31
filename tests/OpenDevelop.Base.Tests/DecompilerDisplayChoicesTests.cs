#nullable enable
using System.Linq;
using System.Xml.Linq;
using OpenDevelop.AssemblyProjects;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class DecompilerDisplayChoicesTests
{
	[Fact]
	public void TheOptionsAreReadBackAsTheyWereWritten()
	{
		var choices = new DecompilerDisplayChoices { IndentationUseTabs = false, IndentationSize = 2, ShowDebugInfo = true, SortResults = false };

		Assert.Equal(choices, DecompilerDisplayChoices.Parse(choices.Format()));
		Assert.Equal(11, choices.Format().Count());
	}

	[Fact]
	public void ILSpysFileWithItsDefaultsGivesNothingToTakeOver()
	{
		// ILSpy writes every option, also one that nobody chose.
		var file = new XElement("ILSpy", new XElement("DisplaySettings", new DecompilerDisplayChoices().Format()
			.Select(line => line.Split('=')).Select(pair => new XAttribute(pair[0], pair[1].ToLowerInvariant()))));

		Assert.Null(DecompilerDisplayChoices.FromILSpy(file));
		Assert.Null(DecompilerDisplayChoices.FromILSpy(new XElement("ILSpy")));
	}

	[Fact]
	public void WhatSomebodyChoseInILSpyIsTakenOver()
	{
		var file = XElement.Parse("<ILSpy><DisplaySettings IndentationUseTabs='false' IndentationSize='2' ShowDebugInfo='true' IndentationTabSize='0' ShowLineNumbers='true' /></ILSpy>");

		var choices = DecompilerDisplayChoices.FromILSpy(file);

		Assert.Equal(new DecompilerDisplayChoices { IndentationUseTabs = false, IndentationSize = 2, ShowDebugInfo = true, IndentationTabSize = 1 }, choices);
	}

	[Theory]
	[InlineData(true, 4, 4, "\t")]
	[InlineData(true, 4, 6, "\t  ")]
	[InlineData(false, 4, 2, "  ")]
	public void TheIndentationIsILSpys(bool tabs, int tabSize, int size, string expected)
		=> Assert.Equal(expected, new DecompilerDisplayChoices { IndentationUseTabs = tabs, IndentationTabSize = tabSize, IndentationSize = size }.IndentationString);

	[Fact]
	public void TheIndentationBelongsToWhatDecompiledFilesWereMadeWith()
	{
		var spaces = DecompilerChoices.Default with { Indentation = "  " };

		Assert.Equal("  ", spaces.CreateSettings().CSharpFormattingOptions.IndentationString);
		Assert.NotEqual(DecompilerChoices.Default.Fingerprint, spaces.Fingerprint);
		Assert.Equal("  ", DecompilerChoices.FromFingerprint(spaces.Fingerprint)!.Indentation);
		// One tab is what files of an earlier OpenDevelop have.
		Assert.DoesNotContain("indent", DecompilerChoices.Default.Fingerprint);
		Assert.Equal("\t", DecompilerChoices.FromFingerprint(DecompilerChoices.Default.Fingerprint)!.Indentation);
	}
}
