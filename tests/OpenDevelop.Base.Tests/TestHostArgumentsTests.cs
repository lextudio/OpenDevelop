// Copyright (c) LeXtudio. Licensed under the MIT license.

using ICSharpCode.UnitTesting;

using Xunit;

namespace OpenDevelop.Base.Tests;

public class TestHostArgumentsTests
{
	[Theory]
	[InlineData(true, true, "-nocolor|-method|Samples.this one|-method|Samples.that one")]
	[InlineData(true, false, "--filter-method|Samples.this one|--filter-method|Samples.that one")]
	[InlineData(false, false, "--filter-uid|1|--filter-method|Samples.that one")]
	public void TheFilterIsInTheWordsOfTheTestFramework(bool usesXunit, bool usesXunitCommandLine, string expected)
		=> Assert.Equal(expected, string.Join("|", MtpTestProject.GetFilterArguments(usesXunit, usesXunitCommandLine,
			[("Samples.this one", "1"), ("Samples.that one", "")])));
}
