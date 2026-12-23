using System;
using System.Threading.Tasks;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>Refreshes a debugger window from an event, where nobody awaits the result.</summary>
	public static class PadRefresh
	{
		/// <summary>Waits for a window's refresh, and for the one that replaced it meanwhile.</summary>
		public static async Task LatestAsync(Func<Task> refresh)
		{
			Task awaited;
			do {
				awaited = refresh();
				await awaited.ConfigureAwait(true);
			} while (awaited != refresh());
		}

		/// <summary>
		/// Waits for <paramref name="refresh"/> and logs its failure. The program can end while a window reads its state, which
		/// fails the request: that must neither end the IDE nor show an error, as the end of the session refreshes the windows again.
		/// </summary>
		public static async Task LogFailureAsync(Task refresh, string window)
		{
			try {
				await refresh.ConfigureAwait(true);
			} catch (ObjectDisposedException) {
				LoggingService.Info("The debug session ended while the " + window + " window was refreshed.");
			} catch (Exception ex) {
				LoggingService.Warn("The " + window + " window could not be refreshed", ex);
			}
		}
	}
}
