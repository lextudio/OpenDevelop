using ICSharpCode.SharpDevelop.Gui.Pads;

using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class PadRefreshTests
{
    // A program that ended while the Call Stack window read its frames ended the IDE too.
    [Fact]
    public async Task AWindowWhoseRequestFailsBecauseTheProgramEndedOnlyLogsIt()
    {
        var refresh = new TaskCompletionSource();
        Task observed = PadRefresh.LogFailureAsync(refresh.Task, "Call Stack");
        Assert.False(observed.IsCompleted);

        refresh.SetException(new ObjectDisposedException("DapClient", "The debug session ended."));

        await observed;
        await PadRefresh.LogFailureAsync(Task.FromException(new TimeoutException()), "Threads");
    }
}
