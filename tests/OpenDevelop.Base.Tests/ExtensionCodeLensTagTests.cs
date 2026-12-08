using System.Collections.Generic;
using System.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.LanguageServices.OpenLens;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Remoting;
using Xunit;

namespace OpenDevelop.Base.Tests;

// CodeLensTag (VS's): a tagger reports code elements; they travel with its marker tags and become OpenLens anchors.
public class ExtensionCodeLensTagTests
{
	[Fact]
	public void Tags_AreITags_AsInVS()
	{
		ITag[] tags = { new TextMarkerTag(new TextRange(0, 1), TextMarkerKind.Error), new ClassificationTag(new TextRange(0, 1), ClassificationType.KnownValues.Keyword), new CodeLensTag(CodeElementKind.KnownValues.Type) };
		Assert.Equal(3, tags.Length);
	}

	[Fact]
	public void CodeLensTag_CrossesTheAddInHost_AndBecomesAnAnchor()
	{
		var element = new CodeElement(CodeElementKind.KnownValues.Method, "Run", "Sample.Run()");
		var tag = new TextMarkerTag(new TextRange(6, 3), new CodeLensTag(element) { Properties = { ["owner"] = "me" }, ProjectGuid = new System.Guid("0a0b0c0d-0000-0000-0000-000000000001") });
		var back = RemoteTextMarkerTag.From(tag).ToTag();
		Assert.Equal(TextMarkerKind.CodeLens, back.Kind);
		Assert.Equal(("Method", "Run", "Sample.Run()"), (back.CodeLens!.Value.Kind.Name, back.CodeLens.Value.Description, back.CodeLens.Value.UniqueIdentifier));
		Assert.Equal(new Dictionary<string, string> { ["owner"] = "me" }, back.CodeLens!.Value.Properties);
		Assert.Equal(new System.Guid("0a0b0c0d-0000-0000-0000-000000000001"), back.CodeLens!.Value.ProjectGuid);
		Assert.Empty(RemoteTextMarkerTag.From(new TextMarkerTag(new TextRange(0, 0), new CodeLensTag(element))).ToTag().CodeLens!.Value.Properties);
		Assert.Throws<System.ArgumentException>(() => new TextMarkerTag(new TextRange(0, 1), TextMarkerKind.CodeLens));

		var document = new ICSharpCode.AvalonEdit.Document.TextDocument("line1\nRun()\n");
		var anonymous = new TextMarkerTag(new TextRange(0, 0), new CodeLensTag(CodeElementKind.Custom("Region.Mine")));
		var marker = new TextMarkerTag(new TextRange(0, 1), TextMarkerKind.Error);
		var outside = new TextMarkerTag(new TextRange(100, 1), new CodeLensTag(element));
		IReadOnlyList<OpenLensAnchor> anchors = ExtensionTextViewTagger.ToAnchors("p", "/a.txt", document, new[] { back, anonymous, marker, outside });
		Assert.Equal(2, anchors.Count);
		Assert.Equal(("p:Sample.Run()", OpenLensAnchorKind.Method, "Run", "Sample.Run()", 2, 1), (anchors[0].AnchorId, anchors[0].Kind, anchors[0].DisplayName, anchors[0].SymbolKey, anchors[0].Range.Span.Start.Line, anchors[0].Range.Span.Start.Column));
		Assert.Equal(("p:@0", OpenLensAnchorKind.Other, (string?)null), (anchors[1].AnchorId, anchors[1].Kind, anchors[1].SymbolKey));
		Assert.Equal("me", anchors[0].Properties!["owner"]);
		Assert.Null(anchors[1].Properties);
		Assert.Equal((new System.Guid("0a0b0c0d-0000-0000-0000-000000000001"), (System.Guid?)null), (anchors[0].ProjectGuid, anchors[1].ProjectGuid));
	}
}
