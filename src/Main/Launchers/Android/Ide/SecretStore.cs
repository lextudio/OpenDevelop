using System.IO;
using System.Text;
using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>The IDE's secrets, such as the sign-in at GitHub: files that are encrypted with a key of Android's.</summary>
/// <param name="convert">Encrypts or decrypts; null when that is not possible.</param>
sealed class SecretStore(string folder, Func<byte[], bool, byte[]?> convert) : ISecretStore
{
	string PathOf(string name) => Path.Combine(folder, Uri.EscapeDataString(name));

	public string? Read(string name) => Try(() =>
		File.Exists(PathOf(name)) && convert(File.ReadAllBytes(PathOf(name)), false) is { } data ? Encoding.UTF8.GetString(data) : null);

	public bool Write(string name, string secret) => Try(() => {
		if (convert(Encoding.UTF8.GetBytes(secret), true) is not { } data)
			return false;
		Directory.CreateDirectory(folder);
		File.WriteAllBytes(PathOf(name), data);
		return true;
	});

	public void Delete(string name) => Try(() => {
		if (File.Exists(PathOf(name)))
			File.Delete(PathOf(name));
		return true;
	});

	static T? Try<T>(Func<T> action)
	{
		try {
			return action();
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			Console.WriteLine("[secrets] " + ex.Message);
			return default;
		}
	}
}
