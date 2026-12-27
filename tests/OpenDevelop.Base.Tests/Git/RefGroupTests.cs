using System.Collections.Generic;
using System.Linq;
using ICSharpCode.GitAddIn.Repositories;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class RefGroupTests
{
    static GitRef Local(string name, string? upstream = null, bool current = false) => new(RefKind.LocalBranch, name, "refs/heads/" + name, "1", current, upstream);
    static GitRef Remote(string name) => new(RefKind.RemoteBranch, name, "refs/remotes/" + name, "1");
    static GitRef Tag(string name) => new(RefKind.Tag, name, "refs/tags/" + name, "1");

    static string[] Labels(params GitRef[] refs)
        => RefGroup.Of(refs, []).Select(Label).ToArray();

    static string Label(RefGroup group) => string.Join(" | ", group.Parts.Select(part => part.Text).Prepend(group.Ref.Name));

    [Fact]
    public void RemoteBranch_IsWithTheLocalBranchOfItsName()
        => Assert.Equal(["main | origin | fork", "feature/a | origin", "v1"],
            Labels(Tag("v1"), Remote("origin/feature/a"), Local("feature/a"), Remote("origin/main"), Remote("fork/main"), Local("main", "origin/main", true)));

    [Fact]
    public void RemoteBranch_OfAnotherName_IsWithTheBranchThatFollowsIt()
        => Assert.Equal(["work | origin/main"], Labels(Local("work", "origin/main"), Remote("origin/main")));

    [Fact]
    public void RemoteBranch_IsInOneGroupOnly()
        => Assert.Equal(["a", "main | origin"], Labels(Local("a", "origin/main"), Local("main", "origin/main"), Remote("origin/main")));

    [Fact]
    public void RemoteBranch_WithoutLocalBranch_IsAlone()
        => Assert.Equal(["main", "origin/feature/main", "origin/other"], Labels(Local("main"), Remote("origin/feature/main"), Remote("origin/other")));

    [Theory]
    // "+" has the tag, "!" has it on another commit, "-" has it not, "?" did not answer.
    [InlineData("", "v1", "")]
    [InlineData("+", "v1 | a", "TagPushed a")]
    [InlineData("-", "v1 | ↑", "TagNotPushed a")]
    [InlineData("?", "v1", "TagUnknown a")]
    [InlineData("!", "v1 | a ≠", "TagElsewhere a")]
    [InlineData("-+", "v1 | b", "TagPushed b; TagNotPushed a")]
    [InlineData("--", "v1 | ↑", "TagNotPushed a, b")]
    [InlineData("-?", "v1", "TagNotPushed a; TagUnknown b")]
    public void Tag_TellsWhichRemotesHaveIt(string remotes, string label, string notes)
    {
        var group = Assert.Single(RefGroup.Of([Tag("v1")], remotes.Select((state, i) => new RemoteTags(((char)('a' + i)).ToString(), state switch {
            '+' => new Dictionary<string, string> { ["v1"] = "1" },
            '!' => new Dictionary<string, string> { ["v1"] = "2" },
            '-' => new Dictionary<string, string>(),
            _ => null,
        })).ToList()));
        Assert.Equal(label, Label(group));
        Assert.Equal(notes, string.Join("; ", group.Notes.Select(note => note.Key + " " + string.Join(", ", note.Remotes))));
    }
}
