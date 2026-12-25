using System.Runtime.InteropServices;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>On Windows one program at a time opens the clipboard, and reading and writing it meanwhile fails.</summary>
public class ClipboardWrapperTests
{
	[Fact]
	public async Task AClipboardAnotherProgramHolds_ReadsAsEmptyAndRefusesText()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows locks its clipboard.");
		using var held = new ManualResetEventSlim();
		using var release = new ManualResetEventSlim();
		bool opened = false;
		// A thread of its own without a window stands for the other program. The clipboard's content is not touched.
		var holder = new Thread(() => {
			for (int i = 0; i < 50 && !(opened = OpenClipboard(IntPtr.Zero)); i++)
				Thread.Sleep(100);
			held.Set();
			release.Wait();
			if (opened)
				CloseClipboard();
		});
		holder.Start();
		try {
			held.Wait(TestContext.Current.CancellationToken);
			Assert.True(opened, "The test could not open the clipboard.");
			var (failure, text, containsText, written) = await OnStaThread(() => {
				IClipboard clipboard = new ClipboardWrapper();
				return (Record.Exception(() => System.Windows.Clipboard.GetText()), clipboard.GetText(), clipboard.ContainsText(), clipboard.TrySetText("not written"));
			});

			Assert.IsAssignableFrom<ExternalException>(failure); // the clipboard really is held
			Assert.Equal("", text);
			Assert.False(written);
			if (containsText)
				Assert.Null(await OnStaThread(() => Record.Exception(() => System.Windows.Clipboard.ContainsText()))); // a WPF that asks without opening it
		} finally {
			release.Set();
			holder.Join();
		}
	}

	static Task<T> OnStaThread<T>(Func<T> function)
	{
		var result = new TaskCompletionSource<T>();
		var thread = new Thread(() => {
			try {
				result.SetResult(function());
			} catch (Exception ex) {
				result.SetException(ex);
			}
		});
		thread.SetApartmentState(ApartmentState.STA);
		thread.Start();
		return result.Task;
	}

	[DllImport("user32.dll", SetLastError = true)]
	static extern bool OpenClipboard(IntPtr window);

	[DllImport("user32.dll")]
	static extern bool CloseClipboard();
}
