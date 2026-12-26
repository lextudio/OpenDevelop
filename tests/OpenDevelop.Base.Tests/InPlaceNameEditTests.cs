using System;
using System.Collections.Generic;
using ICSharpCode.SharpDevelop.Controls;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The states of the edit of a name in a row of the Projects pad, without the row.</summary>
public class InPlaceNameEditTests
{
	readonly List<string?> ends = new();

	InPlaceNameEdit Start(string name = "Form1.cs")
		=> new(name, InPlaceNameEdit.LengthWithoutExtension(name), text => text.Contains('?') ? "wrong" : null, edit => ends.Add(edit.NewName));

	[Fact]
	public void Enter_and_leaving_take_the_name_once()
	{
		var edit = Start();
		edit.Text = " Main.cs ";
		Assert.True(edit.Accept());
		edit.Leave(); // the keyboard focus goes back to the row
		edit.Cancel();
		Assert.Equal(["Main.cs"], ends);

		edit = Start();
		edit.Text = "Main.cs";
		edit.Leave();
		Assert.Equal(["Main.cs", "Main.cs"], ends);
	}

	[Theory]
	[InlineData("")]
	[InlineData("  ")]
	[InlineData("Form1.cs")]
	public void An_empty_or_unchanged_name_changes_nothing(string text)
	{
		var edit = Start();
		edit.Text = "?";
		edit.Text = text;
		Assert.Null(edit.Error);
		Assert.True(edit.Accept());
		Assert.Equal([null], ends);
	}

	[Fact]
	public void Escape_keeps_the_old_name_and_says_nothing()
	{
		var edit = Start();
		edit.Text = "a?";
		edit.Cancel();
		Assert.Null(edit.Error);
		Assert.Equal([null], ends);
	}

	[Fact]
	public void Enter_keeps_a_wrong_name_in_the_box_and_leaving_drops_it()
	{
		var edit = Start();
		var changed = new List<string?>();
		edit.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
		edit.Text = "a?";
		Assert.Contains(nameof(InPlaceNameEdit.Error), changed);
		Assert.False(edit.Accept());
		Assert.False(edit.IsFinished);
		Assert.Empty(ends);

		edit.Leave();
		Assert.Equal([null], ends);
		Assert.Equal("wrong", edit.Error); // for the status bar
	}

	[Theory]
	[InlineData("Form1.Designer.cs", 5)]
	[InlineData("Form1.cs", 5)]
	[InlineData("LICENSE", 7)]
	[InlineData(".gitignore", 10)]
	public void The_name_is_selected_without_its_extension(string name, int length) => Assert.Equal(length, Start(name).SelectionLength);

	[Theory]
	[InlineData("Main.cs", true)]
	[InlineData("Con.Text.cs", false)]
	[InlineData("Console.cs", true)]
	[InlineData("lpt1", false)]
	[InlineData("a/b", false)]
	[InlineData("a\\b", false)]
	[InlineData("a:b", false)]
	[InlineData("a*", false)]
	[InlineData("a.", false)]
	[InlineData("Taken.cs", false)]
	public void Names_that_cannot_be_are_wrong(string name, bool isRight)
		=> Assert.Equal(isRight, InPlaceNameEdit.CheckFileName(name, "Form1.cs", other => other == "Taken.cs") == null);

	[Fact]
	public void Another_case_of_the_old_name_is_a_new_name()
	{
		// macOS and Windows find the file itself under it.
		Assert.Equal(OperatingSystem.IsLinux(), InPlaceNameEdit.CheckFileName("form1.cs", "Form1.cs", _ => true) != null);
		var edit = Start();
		edit.Text = "form1.cs";
		edit.Accept();
		Assert.Equal(["form1.cs"], ends);
	}
}
