using System;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project.HotReload;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// The buttons on the Hot Reload badge in the title bar of the running WPF program: "Live Visual Tree" brings the IDE to the front
	/// with that window, "Select Element" starts its pick. The program cannot call the IDE, so the IDE asks for a press: once a second,
	/// and more often while the pointer is on the badge. The agent answers without the program's UI thread, and shows the buttons only
	/// while it is asked; an agent from before the buttons is not asked.
	/// </summary>
	static class HotReloadBadgeButtons
	{
		static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
		static readonly TimeSpan NearPollInterval = TimeSpan.FromMilliseconds(200);
		static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(2);
		static readonly TimeSpan LongestRetryDelay = TimeSpan.FromSeconds(30);

		static bool installed;

		public static void Install()
		{
			if (installed)
				return;
			installed = true;
			HotReloadService.CurrentSessionChanged += (_, _) => {
				if (HotReloadService.CurrentSession is AgentPipeHotReloadSession { Framework: "WPF" } session)
					SD.MainThread.InvokeAsyncAndForget(() => FollowAsync(session).FireAndForget());
			};
		}

		static async Task FollowAsync(AgentPipeHotReloadSession session)
		{
			bool? supported = null;
			var failures = 0;
			while (session == HotReloadService.CurrentSession) {
				var delay = PollInterval;
				// A program that starts, or that the debugger has paused, does not answer
				if (session.State is not (HotReloadSessionState.Starting or HotReloadSessionState.Connecting)
					&& LiveVisualTreeViewModel.Session(out _) == session) {
					try {
						supported ??= await session.QueryAsync("agent.badge", RequestTimeout, CancellationToken.None).ConfigureAwait(true) == "1";
						if (supported == false)
							return;
						var answer = JsonNode.Parse(await session.SendLiveTreeAsync("badge", Environment.ProcessId.ToString(),
							StringParser.Parse("${res:MainWindow.Windows.Debug.LiveVisualTree}"),
							StringParser.Parse("${res:MainWindow.Windows.Debug.LiveVisualTree.SelectElement}"),
							RequestTimeout, CancellationToken.None).ConfigureAwait(true));
						failures = 0;
						if (answer?["near"]?.GetValue<bool>() == true)
							delay = NearPollInterval;
						if (session == HotReloadService.CurrentSession)
							Press(answer?["pressed"]?.GetValue<string>());
					} catch (Exception ex) {
						// Busy, paused meanwhile, or gone: a program run without the debugger tells nobody that it ended
						LoggingService.Debug("Hot Reload badge: no answer: " + ex.Message);
						delay = TimeSpan.FromSeconds(Math.Min(LongestRetryDelay.TotalSeconds, 2 * ++failures));
					}
				}
				await Task.Delay(delay).ConfigureAwait(true);
			}
		}

		static void Press(string button)
		{
			if (button == "tree") {
				BringToFront(SD.Workbench.MainWindow);
				SD.Workbench.GetPad(typeof(LiveVisualTreePad))?.BringPadToFront();
			} else if (button == "pick") {
				LiveVisualTreeViewModel.Instance.TogglePickFromProgramAsync().FireAndForget();
			}
		}

		static void BringToFront(Window window)
		{
			if (window.WindowState == System.Windows.WindowState.Minimized) {
				// RestoreWindow only posts a message to Windows, and the window would be activated before it is restored
				if (OperatingSystem.IsWindows())
					ShowWindow(new WindowInteropHelper(window).Handle, Restore);
				else
					SystemCommands.RestoreWindow(window);
			}
			window.Activate();
		}

		const int Restore = 9; // SW_RESTORE: a window that was maximized is maximized again

		[DllImport("user32.dll")]
		[return: MarshalAs(UnmanagedType.Bool)]
		static extern bool ShowWindow(IntPtr window, int command);
	}
}