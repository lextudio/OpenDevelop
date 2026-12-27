using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Services;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>Changes between the IDE and the screen of a WPF program that is debugged, as one covers the other.</summary>
static class ProgramScreen
{
	/// <summary>A step that ends sooner does not show the program.</summary>
	static readonly TimeSpan longestStep = TimeSpan.FromMilliseconds(700);
	static Func<bool> showIde = () => false;
	static Action show = () => { }, close = () => { };

	public static void Prepare(Func<bool> showIde, Action show, Action close)
		=> (ProgramScreen.showIde, ProgramScreen.show, ProgramScreen.close) = (showIde, show, close);

	/// <summary>After the services of the IDE are there, on its main thread.</summary>
	public static void Follow()
	{
		SD.Debugger.IsProcessRunningChanged += async (_, _) => {
			if (!SD.Debugger.IsDebugging)
				return;
			if (!SD.Debugger.IsProcessRunning) {
				if (showIde())
					await LeaveAsync();
				return;
			}
			await Task.Delay(longestStep);
			if (SD.Debugger is { IsDebugging: true, IsProcessRunning: true })
				show();
		};
	}

	static async Task LeaveAsync()
	{
		DebugSession.LetsScreenAnswer = true;
		try {
			var result = await WindowsDebugger.EvaluateAsync($"{typeof(ProgramHost).FullName}.{nameof(ProgramHost.LeaveScreen)}()");
			SD.Log.Debug("The program's screen: " + result.Value);
		} catch (Exception ex) {
			// The program has gone on or ended, or its thread is at a place where nothing can be called.
			SD.Log.Debug("The program's screen: " + ex.Message);
		} finally {
			DebugSession.LetsScreenAnswer = false;
		}
	}

	public static void Close() => close();
}
