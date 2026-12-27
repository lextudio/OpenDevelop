#nullable enable
namespace ICSharpCode.SharpDevelop;

/// <summary>
/// Gives the user a file where the IDE's own files are out of reach, as in a web page. Only such a host registers one with
/// <c>SD.Services.AddService(typeof(IFileDownload), ...)</c>; commands that need it are hidden without.
/// </summary>
public interface IFileDownload
{
	/// <summary>Hands the file over; how and where it is saved is up to the user. To be called on the main thread.</summary>
	/// <param name="fileName">A name without a folder.</param>
	void Download(string fileName, byte[] content);
}
