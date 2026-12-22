using ICSharpCode.SharpDevelop.Gui.Pads;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class BreakpointGroupsTests
{
    [Fact]
    public void OfLabels_PutsABreakpointInAGroupPerLabel()
        => Assert.Equal(["sum", "first"], BreakpointGroups.OfLabels("sum, first; Sum", "(none)"));

    [Fact]
    public void OfLabels_PutsABreakpointWithoutLabelsInTheNoLabelGroup()
    {
        Assert.Equal(["(none)"], BreakpointGroups.OfLabels(null, "(none)"));
        Assert.Equal(["(none)"], BreakpointGroups.OfLabels(" , ", "(none)"));
    }

    [Fact]
    public void State_IsFalseForNoBreakpoints()
        => Assert.False(BreakpointGroups.State([]));
}
