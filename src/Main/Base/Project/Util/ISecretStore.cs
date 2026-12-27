#nullable enable
namespace ICSharpCode.SharpDevelop;

/// <summary>
/// Keeps small secrets of the user, such as a sign-in, where the operating system protects them. Where the usual store of the system does
/// not do, register one with <c>SD.Services.AddService(typeof(ISecretStore), ...)</c>; without one, <see cref="SystemSecretStore"/> does it.
/// </summary>
/// <remarks>The members may be called from any thread. A store that cannot be used reads nothing and refuses to write; it does not throw.</remarks>
public interface ISecretStore
{
	/// <summary>Null when there is none.</summary>
	string? Read(string name);

	/// <returns>False: it was not kept, and must not be written anywhere else.</returns>
	bool Write(string name, string secret);

	void Delete(string name);
}
