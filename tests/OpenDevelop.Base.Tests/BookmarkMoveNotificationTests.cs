using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using Xunit;
using TextLocation = ICSharpCode.AvalonEdit.Document.TextLocation;

namespace OpenDevelop.Base.Tests;

/// <summary>The Bookmarks pad binds to the bookmark, so the bookmark has to say when edits move it.</summary>
public sealed class BookmarkMoveNotificationTests
{
	[Fact]
	public void An_edit_above_the_bookmark_reports_its_new_line()
	{
		var document = new TextDocument("one\ntwo\nthree\n");
		var bookmark = new Bookmark { Location = new TextLocation(2, 1), Document = document };
		int lineChanges = 0, propertyChanges = 0;
		bookmark.LineNumberChanged += delegate { lineChanges++; };
		bookmark.PropertyChanged += delegate { propertyChanges++; Assert.Equal(3, bookmark.LineNumber); };

		document.Insert(0, "new\n");
		Assert.Equal((1, 1), (lineChanges, propertyChanges));

		document.Insert(document.TextLength, "below\n");
		Assert.Equal((1, 1), (lineChanges, propertyChanges));
	}

	[Fact]
	public void A_bookmark_without_its_document_no_longer_listens()
	{
		var document = new TextDocument("one\ntwo\n");
		var bookmark = new Bookmark { Location = new TextLocation(2, 1), Document = document };
		bookmark.Document = null;
		bookmark.PropertyChanged += delegate { Assert.Fail("The bookmark is detached."); };

		document.Insert(0, "new\n");
		Assert.Equal(2, bookmark.LineNumber);
	}
}
