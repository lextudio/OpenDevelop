#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.Core.Presentation;
using ICSharpCode.GitAddIn.Repositories;
using static ICSharpCode.GitAddIn.Repositories.Texts;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>A branch, tag or stash entry beside the commit it is on.</summary>
public sealed class RefBadge
{
    public RefBadge(RefGroup group, Brush color) : this(group.Ref, color)
    {
        string note = string.Join("; ", group.Notes.Select(note => L(note.Key, string.Join(", ", note.Remotes))));
        if (note.Length > 0)
            ToolTip += "\n" + char.ToUpper(note[0], CultureInfo.CurrentCulture) + note[1..];
        Parts = group.Parts.Select(part => new RefBadge(part.Ref, color) {
            Text = part.Text, IsCurrent = IsCurrent, Local = group.Ref, ToolTip = part.Ref == group.Ref ? ToolTip : new RefBadge(part.Ref, color).ToolTip,
        }).ToList();
        Names = [Text, .. group.Parts.Where(part => part.Ref != group.Ref).Select(part => part.Ref.Name)];
        Description = string.Join(", ", Names) + (note.Length > 0 ? " (" + note + ")" : "");
    }

    RefBadge(GitRef reference, Brush color)
    {
        Ref = reference;
        Text = reference.Name;
        IsCurrent = reference.IsCurrent;
        ToolTip = L(reference.Kind switch { RefKind.LocalBranch => "BadgeBranch", RefKind.RemoteBranch => "BadgeRemoteBranch", _ => "BadgeTag" }, reference.Name)
            + (reference.Upstream == null ? "" : "\n" + L("BadgeFollows", reference.Upstream) + (reference.Track == null ? "" : " (" + reference.Track + ")"));
        Color = color;
        Shape = new CornerRadius(reference.Kind == RefKind.Tag ? 0 : 7);
    }

    public RefBadge(string text, string toolTip, Brush color)
    {
        Description = Text = text;
        Names = [text];
        ToolTip = toolTip;
        Color = color;
        Shape = new CornerRadius(2);
    }

    public GitRef? Ref { get; }
    /// <summary>The remotes that have it too, or the mark that none has.</summary>
    public IReadOnlyList<RefBadge> Parts { get; } = [];
    /// <summary>For such a part, the local branch or the tag it is with.</summary>
    public GitRef? Local { get; private init; }
    public string Text { get; private init; }
    /// <summary>The full names of all that is in the badge.</summary>
    public IReadOnlyList<string> Names { get; } = [];
    /// <summary>The same in words, for the details of the commit.</summary>
    public string Description { get; } = "";
    public string ToolTip { get; private init; }
    public Brush Color { get; }
    public bool IsCurrent { get; private init; }
    public Brush Divider => IsCurrent ? Brushes.White : Color;
    public CornerRadius Shape { get; }
    public Brush Fill => IsCurrent ? Color : Brushes.Transparent;
}

/// <summary>A row of the graph: a commit, a stash entry, or the uncommitted changes.</summary>
public sealed class CommitRow
{
    public CommitRow(Commit commit, GraphRow graph, IReadOnlyList<GitRef> refs, IReadOnlyList<RemoteTags> remoteTags, Stash? stash, bool isHead, bool isDetached)
    {
        Commit = commit;
        Graph = graph;
        Refs = refs;
        Stash = stash;
        IsHead = isHead;
        var color = Palette.Lane(graph.Color);
        var badges = RefGroup.Of(refs, remoteTags).Select(group => new RefBadge(group, color)).ToList();
        if (isHead && isDetached)
            badges.Insert(0, new RefBadge("HEAD", L("BadgeHead"), color));
        if (stash != null)
            badges.Add(new RefBadge(stash.Selector, L("StashEntry"), Palette.Uncommitted));
        Badges = badges;
    }

    public Commit Commit { get; }
    public GraphRow Graph { get; }
    public IReadOnlyList<GitRef> Refs { get; }
    public Stash? Stash { get; }
    public bool IsHead { get; }
    public IReadOnlyList<RefBadge> Badges { get; }

    public bool IsUncommitted => Commit.Hash == GraphLayout.Uncommitted;
    public string Subject => Stash?.Message ?? Commit.Subject;
    public string Author => Commit.Author;
    public string Date => IsUncommitted ? "" : Commit.Date.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);
    public string ShortHash => Short(Commit.Hash);
    public FontWeight Weight => IsHead ? FontWeights.Bold : FontWeights.Normal;
    /// <summary>A merge says little by itself, so it steps back.</summary>
    public double TextOpacity => Commit.IsMerge && !IsHead ? 0.6 : 1;

    public static string Short(string hash) => hash.Length > 8 ? hash[..8] : hash;

    public bool Matches(string text)
        => !IsUncommitted && (Subject.Contains(text, StringComparison.CurrentCultureIgnoreCase)
            || Author.Contains(text, StringComparison.CurrentCultureIgnoreCase)
            || Commit.Email.Contains(text, StringComparison.OrdinalIgnoreCase)
            || Commit.Hash.StartsWith(text, StringComparison.OrdinalIgnoreCase)
            || Badges.SelectMany(badge => badge.Names).Any(name => name.Contains(text, StringComparison.CurrentCultureIgnoreCase)));
}

/// <summary>A changed file.</summary>
public sealed class FileRow(FileChange change)
{
    public FileChange Change { get; } = change;
    public string Letter => Change.Kind switch {
        ChangeKind.Added => "A",
        ChangeKind.Deleted => "D",
        ChangeKind.Renamed => "R",
        ChangeKind.Copied => "C",
        ChangeKind.TypeChanged => "T",
        ChangeKind.Untracked => "U",
        ChangeKind.Conflicted => "!",
        _ => "M",
    };
    public string Kind => Change.Kind.ToString();
    public string Staged => Change.Area == ChangeArea.Staged ? L("Staged") : "";
    public Brush Color => Palette.Change(Change.Kind);
    public string Path => Change.OldPath == null ? Change.Path : Change.OldPath + " → " + Change.Path;
    public Brush AddedColor => Palette.Change(ChangeKind.Added);
    public Brush RemovedColor => Palette.Change(ChangeKind.Deleted);
    /// <summary>The buttons of the row; the files of a commit have none.</summary>
    public Visibility StageVisibility => Shown(Change.Area == ChangeArea.Unstaged);
    public Visibility UnstageVisibility => Shown(Change.Area == ChangeArea.Staged);
    public Visibility DiscardVisibility => Shown(Change.Area == ChangeArea.Unstaged && Change.Kind != ChangeKind.Conflicted);
    public ImageSource StageIcon => PresentationResourceService.GetImageSource("KnownMonikers.AddNoColor");
    public ImageSource UnstageIcon => PresentationResourceService.GetImageSource("KnownMonikers.RemoveNoColor");
    public ImageSource DiscardIcon => PresentationResourceService.GetImageSource("KnownMonikers.UndoNoColor");
    static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
    public string Added => Change.Added is { } count ? "+" + count : "";
    public string Removed => Change.Removed is { } count ? "−" + count : "";
}
