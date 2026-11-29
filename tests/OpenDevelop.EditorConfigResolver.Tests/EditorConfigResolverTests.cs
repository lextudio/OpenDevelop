using System.IO.Abstractions.TestingHelpers;
using System.IO.Abstractions;
using OpenDevelop.EditorConfigResolver;
using Xunit;

namespace OpenDevelop.EditorConfigResolver.Tests;

public class EditorConfigResolverTests
{
    static string Fixture(params string[] parts) =>
        Path.Combine(new[] { AppContext.BaseDirectory, "Fixtures" }.Concat(parts).ToArray());

    static EffectiveEditorConfiguration Resolve(params string[] parts) =>
        new EditorConfigResolver().Resolve(Fixture(parts));

    [Fact]
    public void DesignExample_LegacyFile_UsesTabsAndTrimOnSave()
    {
        var c = Resolve("nested", "src", "legacy", "Widget.cs");
        Assert.Equal(EditorConfigIndentStyle.Tab, c.IndentStyle);
        Assert.Equal(8, c.TabWidth);
        Assert.Equal(8, c.IndentSize); // indent_size = tab resolves to tab_width
        Assert.True(c.InsertFinalNewline);
        Assert.True(c.TrimTrailingWhitespace);
    }

    [Fact]
    public void DesignExample_ModernFile_UsesSpacesAndNoTrimRule()
    {
        var c = Resolve("nested", "src", "Modern.cs");
        Assert.Equal(EditorConfigIndentStyle.Space, c.IndentStyle);
        Assert.Equal(2, c.IndentSize);
        Assert.Equal(4, c.TabWidth);
        Assert.True(c.InsertFinalNewline);
        Assert.Null(c.TrimTrailingWhitespace);
    }

    [Fact]
    public void Provenance_NamesTheFileThatSuppliedEachWinningValue()
    {
        var c = Resolve("nested", "src", "legacy", "Widget.cs");
        Assert.Equal(Fixture("nested", "src", "legacy", ".editorconfig"), c.Sources["indent_style"]);
        Assert.Equal(Fixture("nested", ".editorconfig"), c.Sources["insert_final_newline"]);
    }

    [Fact]
    public void Provenance_AKeyDefinedInTwoFilesAttributesToTheNearerOne()
    {
        var c = Resolve("precedence", "child", "a.cs");
        Assert.Equal(Fixture("precedence", "child", ".editorconfig"), c.Sources["indent_size"]); // root says 2, child says 8
        Assert.Equal(Fixture("precedence", ".editorconfig"), c.Sources["indent_style"]);        // only the root says it
    }

    [Fact]
    public void Unset_RemovesTheInheritedValue()
    {
        var code = Resolve("unset", "a.cs");
        Assert.Equal(EditorConfigIndentStyle.Tab, code.IndentStyle);
        Assert.True(code.TrimTrailingWhitespace);

        var md = Resolve("unset", "a.md");
        Assert.Null(md.IndentStyle);
        Assert.Null(md.TrimTrailingWhitespace);
        Assert.Equal(8, md.IndentSize);
        // unset is not a value: the key is gone, has no source and is not reported as invalid.
        Assert.DoesNotContain("indent_style", md.RawProperties.Keys);
        Assert.DoesNotContain("trim_trailing_whitespace", md.RawProperties.Keys);
        Assert.DoesNotContain("indent_style", md.Sources.Keys);
        Assert.DoesNotContain(md.Diagnostics, d => d.Contains("not a valid value"));
    }

    [Fact]
    public void InvalidValues_AreIgnoredWithoutDiscardingValidOnes()
    {
        var c = Resolve("invalid", "a.cs");
        Assert.Null(c.IndentStyle);
        Assert.Null(c.IndentSize);
        Assert.Null(c.TabWidth);
        Assert.Null(c.InsertFinalNewline);
        Assert.Equal(EditorConfigEndOfLine.Lf, c.EndOfLine);
        Assert.True(c.TrimTrailingWhitespace);
        Assert.Contains(c.Diagnostics, d => d.StartsWith("indent_style = banana"));
        Assert.Contains(c.Diagnostics, d => d.StartsWith("indent_size = 0"));
    }

    [Fact]
    public void UnknownKeys_AreRetainedButNotTyped()
    {
        var c = Resolve("invalid", "a.cs");
        Assert.Equal("all", c.RawProperties["csharp_new_line_before_open_brace"]);
        Assert.Equal("true", c.RawProperties["dotnet_sort_system_directives_first"]);
    }

    [Fact]
    public void IndentSizeTab_WithoutTabWidth_LeavesTheDefaultInForce()
    {
        var c = Resolve("tabsize", "a.cs");
        Assert.Null(c.IndentSize);
        Assert.Contains(c.Diagnostics, d => d.StartsWith("indent_size = tab: no tab_width"));
        Assert.DoesNotContain(c.Diagnostics, d => d.Contains("not a valid value"));
    }

    [Fact]
    public void ValuesTheSpecificationImplies_AreResolvedButHaveNoSource()
    {
        // The package derives tab_width from indent_size and indent_size from indent_style = tab; neither is written in a file.
        var cs = Resolve("implied", "a.cs");
        Assert.Equal(3, cs.IndentSize);
        Assert.Equal(3, cs.TabWidth);
        Assert.Equal(Fixture("implied", ".editorconfig"), cs.Sources["indent_size"]);
        Assert.DoesNotContain("tab_width", cs.Sources.Keys);
        Assert.Contains("tab_width = 3    [implied]", EditorConfigReport.Format(cs));

        var go = Resolve("implied", "a.go");
        Assert.Equal(EditorConfigIndentStyle.Tab, go.IndentStyle);
        Assert.Equal(3, go.IndentSize);
    }

    [Fact]
    public void LargeSizes_AreNotRejectedByTheResolver()
    {
        // The specification sets no upper limit; any limit of the editor control belongs to the code that applies the value.
        Assert.Equal(5000, Resolve("huge", "a.cs").IndentSize);
    }

    [Fact]
    public void UnsupportedIndentCombination_IsFlagged_AndMatchingOnesAreNot()
    {
        // space, indent_size 2, tab_width 4: AvalonEdit has one indentation size.
        var modern = Resolve("nested", "src", "Modern.cs");
        Assert.Contains(modern.Diagnostics, d => d.StartsWith("indent_style = space with indent_size = 2 and tab_width = 4"));

        // tab, indent_size = tab, tab_width 8: consistent, nothing to flag.
        var legacy = Resolve("nested", "src", "legacy", "Widget.cs");
        Assert.Empty(legacy.Diagnostics);
    }

    [Fact]
    public void KeysAndValues_AreCaseInsensitive_AndMalformedLinesAreSkipped()
    {
        var c = Resolve("casing", "a.cs");
        Assert.Equal(EditorConfigIndentStyle.Tab, c.IndentStyle);
        Assert.Equal(3, c.IndentSize);
        Assert.Equal(EditorConfigEndOfLine.CrLf, c.EndOfLine);
    }

    [Theory]
    [InlineData("a.cs", 2)]
    [InlineData("a.vb", 2)]
    [InlineData("file2.txt", 3)]
    [InlineData("deep/a/b/x.json", 5)]
    [InlineData("x.json", null)]
    [InlineData("what1.ini", 6)]
    [InlineData("b.toml", 7)]
    [InlineData("a[b].yml", 9)]
    [InlineData("file4.txt", null)]
    public void Globs_FollowTheEditorConfigSpecification(string file, int? expected)
    {
        var c = Resolve(new[] { "globs" }.Concat(file.Split('/')).ToArray());
        Assert.Equal(expected, c.IndentSize);
    }

    [Fact]
    public void Precedence_NearerFileWins_AndRootStopsTheWalk()
    {
        var child = Resolve("precedence", "child", "a.cs");
        Assert.Equal(8, child.IndentSize);
        Assert.Equal(EditorConfigIndentStyle.Space, child.IndentStyle);

        // child/sub is root = true: nothing above it applies.
        var sub = Resolve("precedence", "child", "sub", "a.cs");
        Assert.Equal(EditorConfigIndentStyle.Tab, sub.IndentStyle);
        Assert.Null(sub.IndentSize);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("untitled")]
    [InlineData("relative/path.cs")]
    public void UntitledOrRelativePaths_GetTheEmptyResult(string? path)
    {
        var c = new EditorConfigResolver().Resolve(path);
        Assert.Empty(c.RawProperties);
        Assert.Null(c.IndentStyle);
    }

    [Fact]
    public void NoConfigurationFile_GetsTheEmptyResult()
    {
        var fs = new MockFileSystem();
        fs.AddDirectory(@"/work/proj");
        var c = new EditorConfigResolver(fs).Resolve(fs.Path.GetFullPath(@"/work/proj/a.cs"));
        Assert.Empty(c.RawProperties);
    }

    [Fact]
    public void AnyFailureInsideResolution_GetsAnErrorResult_NotAnException()
    {
        // GetFullPath throws an exception outside the IO family, standing in for a failure inside the package.
        var inner = new MockFileSystem();
        var path = ForwardingProxy.Create<System.IO.Abstractions.IPath>(inner.Path,
            m => m.Name == "GetFullPath" ? () => throw new InvalidOperationException("boom") : null);
        var fs = ForwardingProxy.Create<System.IO.Abstractions.IFileSystem>(inner,
            m => m.Name == "get_Path" ? () => path : null);
        var c = new EditorConfigResolver(fs).Resolve(inner.Path.GetFullPath("/work/proj/a.cs"));
        Assert.Empty(c.RawProperties);
        Assert.Contains(c.Diagnostics, d => d.StartsWith("EditorConfig could not be read"));
    }

    [Fact]
    public void ReloadSeesAConfigurationFileThatAppearedOrChanged()
    {
        var fs = new MockFileSystem();
        var doc = fs.Path.GetFullPath("/work/proj/a.cs");
        var cfg = fs.Path.GetFullPath("/work/proj/.editorconfig");
        fs.AddDirectory(fs.Path.GetDirectoryName(doc)!);
        var resolver = new EditorConfigResolver(fs);
        Assert.Null(resolver.Resolve(doc).IndentSize);

        fs.AddFile(cfg, new MockFileData("root = true\n[*]\nindent_size = 3\n"));
        Assert.Equal(3, resolver.Resolve(doc).IndentSize);

        fs.File.WriteAllText(cfg, "root = true\n[*]\nindent_size = 5 \n");
        Assert.Equal(5, resolver.Resolve(doc).IndentSize);

        fs.File.Delete(cfg);
        Assert.Null(resolver.Resolve(doc).IndentSize);
    }
}

// Forwards every call to a real (mock) file system, except where Intercept supplies a replacement.
public class ForwardingProxy : System.Reflection.DispatchProxy
{
    public object Target = null!;
    public Func<System.Reflection.MethodInfo, Func<object?>?> Intercept = _ => null;

    protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
    {
        var replacement = Intercept(method!);
        if (replacement is not null) return replacement();
        try { return method!.Invoke(Target, args); }
        catch (System.Reflection.TargetInvocationException e) { throw e.InnerException!; }
    }

    public static T Create<T>(T target, Func<System.Reflection.MethodInfo, Func<object?>?> intercept) where T : class
    {
        var proxy = System.Reflection.DispatchProxy.Create<T, ForwardingProxy>();
        var forwarding = (ForwardingProxy)(object)proxy;
        forwarding.Target = target;
        forwarding.Intercept = intercept;
        return proxy;
    }
}

public class EditorConfigReportTests
{
    [Fact]
    public void Report_SplitsAppliedUnsupportedAndInvalid_WithSources()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "invalid", "a.cs");
        var text = EditorConfigReport.Format(new EditorConfigResolver().Resolve(path));
        Assert.Contains("end_of_line = lf", text);
        Assert.Contains(Path.Combine("invalid", ".editorconfig"), text);
        Assert.Contains("not interpreted by the editor", text);
        Assert.Contains("csharp_new_line_before_open_brace = all", text);
        Assert.Contains("indent_style = banana: not a valid value, ignored", text);

        // An ignored value is a note, never listed as a resolved value.
        var resolved = text[..text.IndexOf("Other keys", StringComparison.Ordinal)];
        Assert.DoesNotContain("indent_style", resolved);
        Assert.DoesNotContain("indent_size", resolved);
        Assert.Contains("trim_trailing_whitespace = true", resolved);
    }

    [Fact]
    public void Report_FlagsAnUnsupportedCombination_AndDoesNotClaimValuesAreApplied()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "nested", "src", "Modern.cs");
        var text = EditorConfigReport.Format(new EditorConfigResolver().Resolve(path));
        Assert.Contains("tab_width has no effect", text);
        Assert.DoesNotContain("Applied by", text);
    }

    [Fact]
    public void Report_WithoutConfiguration_SaysOptionsAreInForce()
    {
        var text = EditorConfigReport.Format(EffectiveEditorConfiguration.Empty("/x/a.cs"));
        Assert.Contains("Tools > Options", text);
    }
}

public class EditorConfigIndentationTests
{
    static EditorConfigIndentation For(bool baselineSpaces, params string[] parts) =>
        EditorConfigIndentation.From(new EditorConfigResolver().Resolve(
            Path.Combine(new[] { AppContext.BaseDirectory, "Fixtures" }.Concat(parts).ToArray())), baselineSpaces);

    [Fact]
    public void SpaceStyle_UsesIndentSize()
    {
        var i = For(false, "nested", "src", "Modern.cs"); // space, indent_size 2, tab_width 4
        Assert.True(i.ConvertTabsToSpaces);
        Assert.Equal(2, i.Size);
    }

    [Fact]
    public void TabStyle_UsesTabWidth()
    {
        var i = For(true, "nested", "src", "legacy", "Widget.cs"); // tab, indent_size = tab, tab_width 8
        Assert.False(i.ConvertTabsToSpaces);
        Assert.Equal(8, i.Size);
    }

    [Fact]
    public void UndefinedStyle_FollowsTheBaselineStyleForTheSizeRule_AndLeavesTheStyleAlone()
    {
        // The "implied" fixture defines only indent_size = 3 (the package derives tab_width = 3 as well).
        var onTabs = For(false, "implied", "a.cs");
        Assert.Null(onTabs.ConvertTabsToSpaces);
        Assert.Equal(3, onTabs.Size);
        var onSpaces = For(true, "implied", "a.cs");
        Assert.Null(onSpaces.ConvertTabsToSpaces);
        Assert.Equal(3, onSpaces.Size);
    }

    [Fact]
    public void WithoutIndentationRules_NothingIsDefined()
    {
        // a.md unsets the style but keeps indent_size = 8, so a size still applies.
        Assert.Equal(8, For(false, "unset", "a.md").Size);
        Assert.Same(EditorConfigIndentation.None, EditorConfigIndentation.From(EffectiveEditorConfiguration.Empty("/x/a.cs"), true));
        Assert.False(EditorConfigIndentation.None.IsDefined);
    }

    [Fact]
    public void SizeAboveTheEditorLimit_IsReducedWithANote()
    {
        var i = For(true, "huge", "a.cs");
        Assert.Equal(EditorConfigIndentation.MaxSize, i.Size);
        Assert.Contains(i.Notes, n => n.Contains("5000"));
    }
}

public class EditorConfigSaveTransformTests
{
    static string Apply(string text, bool? trim = null, bool? finalNewline = null, EditorConfigEndOfLine? eol = null) =>
        EditorConfigSaveTransform.Apply(text, trim, finalNewline, eol);

    [Theory]
    [InlineData("a  \nb\t\nc", "a\nb\nc")]
    [InlineData("a  \r\nb \t \r\nc ", "a\r\nb\r\nc")]
    [InlineData("a \rb\t\rc", "a\rb\rc")]
    [InlineData("a\n   \n  b  \n", "a\n\n  b\n")]
    [InlineData("  keep leading  ", "  keep leading")]
    [InlineData("nbsp \n", "nbsp \n")]
    public void Trim_RemovesTrailingSpacesAndTabsOnly_AndKeepsEveryTerminator(string input, string expected) =>
        Assert.Equal(expected, Apply(input, trim: true));

    [Fact]
    public void Trim_False_OrUndefined_LeavesWhitespaceAlone()
    {
        Assert.Equal("a  \n", Apply("a  \n", trim: false));
        Assert.Equal("a  \n", Apply("a  \n"));
    }

    [Theory]
    [InlineData("a", "a\r\n", EditorConfigEndOfLine.CrLf)]
    [InlineData("a", "a\n", EditorConfigEndOfLine.Lf)]
    [InlineData("a", "a\r", EditorConfigEndOfLine.Cr)]
    [InlineData("a\r\nb", "a\r\nb\r\n", EditorConfigEndOfLine.Lf)]  // the file's own terminator wins over end_of_line
    [InlineData("a\nb", "a\nb\n", EditorConfigEndOfLine.CrLf)]
    [InlineData("a\rb", "a\rb\r", null)]
    public void FinalNewline_True_AddsTheFilesOwnTerminator_ElseTheConfiguredOne(string input, string expected, EditorConfigEndOfLine? eol) =>
        Assert.Equal(expected, Apply(input, finalNewline: true, eol: eol));

    [Fact]
    public void FinalNewline_True_AlreadyPresent_ReturnsTheSameText()
    {
        var text = "a\nb\n";
        Assert.Same(text, Apply(text, finalNewline: true));
    }

    [Theory]
    [InlineData("a\n", "a")]
    [InlineData("a\r\n", "a")]
    [InlineData("a\n\n\n", "a")]
    [InlineData("a", "a")]
    [InlineData("a\nb\n", "a\nb")]
    public void FinalNewline_False_RemovesEveryTrailingTerminator(string input, string expected) =>
        Assert.Equal(expected, Apply(input, finalNewline: false));

    [Fact]
    public void EmptyAndWhitespaceOnlyDocuments_StayEmpty_NoNewlineIsInvented()
    {
        Assert.Equal("", Apply("", trim: true, finalNewline: true));
        Assert.Equal("", Apply("   \t", trim: true, finalNewline: true));
    }

    [Fact]
    public void TrimAndFinalNewlineTogether_TrimFirst_SoALastWhitespaceLineDoesNotGetAnExtraBlankLine()
    {
        Assert.Equal("a\n", Apply("a  ", trim: true, finalNewline: true, eol: EditorConfigEndOfLine.Lf));
        Assert.Equal("a\n", Apply("a\n  ", trim: true, finalNewline: true));
        Assert.Equal("a\n  \n", Apply("a\n  ", trim: false, finalNewline: true));
    }

    [Fact]
    public void NothingDefined_ReturnsTheSameText()
    {
        var text = "a  \nb";
        Assert.Same(text, Apply(text));
    }
}
