using System.IO;
using System.Net.Sockets;
using ICSharpCode.GitHubAddIn;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>
/// git itself, of the package LeXtudio.AndroidGit: its programs are in the application's package, and the launcher has put links to them beside
/// its scripts. Every program that the IDE starts gets the variables that are set here.
/// </summary>
static class GitPrograms
{
	/// <summary>Before anything looks for git.</summary>
	public static void Prepare(string files)
	{
		string folder = Path.Combine(files, "git");
		// git finds only scripts that are executable. The system's shell runs them, see the change to git in the package's repository.
		foreach (string script in Directory.GetFiles(folder, "git-*").Where(file => new FileInfo(file).LinkTarget == null))
			File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		Environment.SetEnvironmentVariable("PATH", folder + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
		Environment.SetEnvironmentVariable("GIT_EXEC_PATH", folder);
		Environment.SetEnvironmentVariable("GIT_TEMPLATE_DIR", ""); // There are none, and git would warn.
		Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
		Environment.SetEnvironmentVariable("GIT_SSL_CAINFO", WriteCertificates(files));
		// The sign-in of the GitHub add-in. The program behind this name asks for it at the socket.
		Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", "1");
		Environment.SetEnvironmentVariable("GIT_CONFIG_KEY_0", "credential.https://github.com.helper");
		Environment.SetEnvironmentVariable("GIT_CONFIG_VALUE_0", "opendevelop");
		Environment.SetEnvironmentVariable("OD_CREDENTIAL_SOCKET", ListenForCredentials(files));
	}

	/// <summary>curl wants the system's certificates in one file. They change with the system, so it is written at every start.</summary>
	static string WriteCertificates(string files)
	{
		string path = Path.Combine(files, "git", "certificates.pem");
		// Since Android 14 the first one, which is updated without the system.
		string? folder = new[] { "/apex/com.android.conscrypt/cacerts", "/system/etc/security/cacerts" }.FirstOrDefault(Directory.Exists);
		try {
			using var all = File.Create(path);
			foreach (string certificate in folder == null ? [] : Directory.GetFiles(folder)) {
				using var one = File.OpenRead(certificate);
				one.CopyTo(all);
				all.WriteByte((byte)'\n');
			}
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			Console.WriteLine("[git] " + ex.Message); // git then says that it does not trust the server.
		}
		return path;
	}

	static string ListenForCredentials(string files)
	{
		string path = Path.Combine(WorkerProtocol.SocketFolder(files), "credential");
		var listener = WorkerProtocol.Listen(path);
		new Thread(() => {
			while (true) {
				try {
					Answer(listener.Accept());
				} catch (Exception ex) when (ex is SocketException or IOException) {
					Console.WriteLine("[git] " + ex.Message); // git was stopped.
				}
			}
		}) { IsBackground = true, Name = "git credentials" }.Start();
		return path;
	}

	/// <summary>git asks only for https://github.com. Without an answer it asks the user, or fails where nobody can answer.</summary>
	static void Answer(Socket client)
	{
		using var program = new WorkerProtocol(client);
		string? token = null;
		try {
			token = GitHubAccount.Current.SignInService.GetTokenAsync(CancellationToken.None).GetAwaiter().GetResult();
		} catch (Exception ex) {
			Console.WriteLine("[git] " + ex.Message);
		}
		if (token != null)
			program.Output.Write($"username=x-access-token\npassword={token}\n");
		program.Output.Flush();
		program.SendExitCode(0);
	}
}
