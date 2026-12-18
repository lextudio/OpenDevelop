using System;
using ICSharpCode.AvalonEdit.AddIn;
using ICSharpCode.AvalonEdit.Document;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class LargeFileModeTests
{
	[Fact]
	public void ADocumentIsNormalUntilALargeTextIsLoaded()
	{
		var document = new TextDocument();
		Assert.False(LargeFileMode.IsOn(document));

		Assert.False(LargeFileMode.Decide(document, LargeFileMode.CharacterLimit));
		Assert.False(LargeFileMode.IsOn(document));

		Assert.True(LargeFileMode.Decide(document, LargeFileMode.CharacterLimit + 1));
		Assert.True(LargeFileMode.IsOn(document));
	}

	[Fact]
	public void DecidingAgainReportsOnlyAChange()
	{
		var document = new TextDocument();
		Assert.True(LargeFileMode.Decide(document, LargeFileMode.CharacterLimit + 1));
		Assert.False(LargeFileMode.Decide(document, LargeFileMode.CharacterLimit * 2));
		Assert.True(LargeFileMode.IsOn(document));

		// Reloaded with a small text: the features come back.
		Assert.True(LargeFileMode.Decide(document, 10));
		Assert.False(LargeFileMode.IsOn(document));
	}

	[Fact]
	public void TheModeBelongsToOneDocument()
	{
		var large = new TextDocument();
		var other = new TextDocument();
		LargeFileMode.Decide(large, LargeFileMode.CharacterLimit + 1);

		Assert.False(LargeFileMode.IsOn(other));
		Assert.False(LargeFileMode.IsOn((TextDocument)null));
	}

	[Fact]
	public void TheModeIsFoundThroughADocumentThatHandsOutTheTextDocument()
	{
		var document = new TextDocument();
		LargeFileMode.Decide(document, LargeFileMode.CharacterLimit + 1);

		Assert.True(LargeFileMode.IsOn(new Provider(document)));
		Assert.False(LargeFileMode.IsOn(new Provider(new TextDocument())));
		Assert.False(LargeFileMode.IsOn(new Provider(null)));
	}

	sealed class Provider(TextDocument document) : IServiceProvider
	{
		public object GetService(Type serviceType) => serviceType == typeof(TextDocument) ? document : null;
	}
}
