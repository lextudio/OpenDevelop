using ICSharpCode.GitAddIn.Repositories;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class GitExecutableTests
{
    [Fact]
    public void ConfiguredPath_IsUsedAndNoOther()
    {
        string file = Path.GetTempFileName();
        try
        {
            Assert.Equal(file, GitExecutable.Find(" " + file + " "));
        }
        finally
        {
            File.Delete(file);
        }
        // Not another git, which would have other settings.
        Assert.Null(GitExecutable.Find(file));
    }

    [Fact]
    public void WithoutOne_TheFirstOnPathIsFound()
    {
        Assert.True(File.Exists(GitExecutable.Find(null)));
        Assert.Equal(GitExecutable.Find(null), GitExecutable.Find(""));
    }
}
