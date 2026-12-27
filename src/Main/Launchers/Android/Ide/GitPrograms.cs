using System.IO;
using System.Net.Sockets;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>Takes the work of `git`, a link to the program that stands for `dotnet` (Native/dotnet.c).</summary>
static class GitPrograms
{
	/// <summary>Before anything looks for git.</summary>
	/// <param name="folder">The folder with the link.</param>
	/// <returns>The path of the socket.</returns>
	public static string Listen(string files, string folder)
	{
		Environment.SetEnvironmentVariable("PATH", folder + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
		GitCommands.ReadStatusInBackground();
		string path = Path.Combine(WorkerProtocol.SocketFolder(files), "git");
		var listener = WorkerProtocol.Listen(path);
		new Thread(() => {
			while (true) {
				try {
					Socket client = listener.Accept();
					// The stack of a program's main thread, which libgit2 expects.
					new Thread(() => Serve(client), 8 << 20) { IsBackground = true, Name = "git" }.Start();
				} catch (SocketException ex) {
					Console.WriteLine("[git] " + ex.Message);
				}
			}
		}) { IsBackground = true, Name = "git" }.Start();
		return path;
	}

	static void Serve(Socket client)
	{
		try {
			using var program = new WorkerProtocol(client);
			GitCommands.Serve(program);
		} catch (Exception ex) when (ex is SocketException or IOException) {
			client.Dispose(); // It was stopped before it had said what to do.
		}
	}
}
