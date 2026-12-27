using System.IO;
using System.Net.Sockets;
using System.Text;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>A socket of the IDE's process, at which `dotnet` (Native/dotnet.c) asks for the process that has to do its work: an idle one would take about 100 MB.</summary>
static class WorkerBell
{
	/// <param name="start">Starts a process, unless it runs. Gets the name of its socket.</param>
	/// <returns>The path of the socket.</returns>
	public static string Listen(string files, Action<string> start)
	{
		string path = Path.Combine(WorkerProtocol.SocketFolder(files), "bell");
		var listener = WorkerProtocol.Listen(path);
		new Thread(() => {
			while (true) {
				try {
					using var client = listener.Accept();
					var name = new byte[16];
					int length = client.Receive(name);
					if (length > 0)
						start(Encoding.UTF8.GetString(name, 0, length));
				} catch (Exception ex) when (ex is SocketException or ArgumentException) {
					Console.WriteLine("[bell] " + ex.Message);
				}
			}
		}) { IsBackground = true, Name = "bell" }.Start();
		return path;
	}
}
