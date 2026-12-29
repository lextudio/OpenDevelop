#nullable enable
using System;
using System.Threading.Tasks;
using StreamJsonRpc;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// Makes a request for something an editor shows once per text (foldings, navigation bar, icon bar) again when it was
	/// lost with the language host: switching solutions ends the host, and nothing else would ask before the next edit.
	/// </summary>
	public static class LanguageRequestRetry
	{
		/// <summary>1, 2, 4 and 8 seconds. A request waits for the start of a new host by itself.</summary>
		const int MaxRetries = 4;

		/// <summary>Runs <paramref name="request"/>, and again while it is lost and <paramref name="isWanted"/>.
		/// Called on the UI thread, everything runs there. Does not throw.</summary>
		public static async Task RunAsync(Func<Task> request, Func<bool> isWanted, Action<Exception> failed, Func<TimeSpan, Task>? delay = null)
		{
			for (int retry = 0; ; retry++) {
				try {
					await request();
					return;
				} catch (Exception ex) {
					failed(ex);
					// An error the host answered with would come again.
					if (retry == MaxRetries || ex is RemoteInvocationException or RemoteMethodNotFoundException)
						return;
				}
				await (delay ?? Task.Delay)(TimeSpan.FromSeconds(1 << retry));
				if (!isWanted())
					return;
			}
		}
	}
}
