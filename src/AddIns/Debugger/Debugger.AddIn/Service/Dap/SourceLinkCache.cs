using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;

namespace Debugger.AddIn.Service.Dap
{
	/// <summary>
	/// Downloads the source files that a module's SourceLink document points at (the adapter's <c>sourceLink</c> request
	/// gives the URL), so that a frame in a package built elsewhere opens its real source instead of a path that exists
	/// only on the build machine. Each URL is downloaded once into a per-user folder and kept read-only.
	/// </summary>
	public sealed class SourceLinkCache
	{
		static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(30);

		readonly string root;
		readonly HttpClient http;
		readonly ConcurrentDictionary<string, Task<string>> downloads = new(StringComparer.Ordinal);

		public static SourceLinkCache Default { get; } = new SourceLinkCache(
			Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "OpenDevelop", "SourceLink"),
			new HttpClient { Timeout = DownloadTimeout });

		public SourceLinkCache(string root, HttpClient http)
		{
			this.root = root ?? throw new ArgumentNullException(nameof(root));
			this.http = http ?? throw new ArgumentNullException(nameof(http));
		}

		/// <summary>The file that <paramref name="url"/> is (or will be) stored in; it keeps the original file name.</summary>
		public string GetLocalPath(string url, string originalPath)
		{
			string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))).Substring(0, 16).ToLowerInvariant();
			string name = Path.GetFileName(originalPath?.Replace('\\', '/').TrimEnd('/') ?? string.Empty);
			if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
				name = "source.txt";
			return Path.Combine(root, hash, name);
		}

		/// <summary>
		/// A read-only copy of source text the debugger was given (the source a PDB embeds), named as the original file. One
		/// text is stored once; another text of the same file gets its own folder.
		/// </summary>
		public string StoreText(string text, string originalPath)
		{
			if (text == null)
				return null;
			string key = "embedded:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
			string target = GetLocalPath(key, originalPath);
			if (File.Exists(target))
				return target;
			string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
			try {
				Directory.CreateDirectory(Path.GetDirectoryName(target));
				File.WriteAllText(temporary, text, new UTF8Encoding(true));
				File.Move(temporary, target, overwrite: true);
				File.SetAttributes(target, File.GetAttributes(target) | FileAttributes.ReadOnly);
				return target;
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
				AddInLog.Log.Info("Debugger: could not store embedded source for " + originalPath + ": " + ex.Message);
				try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
				return File.Exists(target) ? target : null;
			}
		}

		/// <summary>
		/// The downloaded copy of <paramref name="url"/>, or null when it is not an http(s) URL or cannot be fetched.
		/// Concurrent requests for one URL share the download; a failed download is tried again next time.
		/// </summary>
		public async Task<string> GetFileAsync(string url, string originalPath, CancellationToken cancellationToken = default)
		{
			if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
				return null;
			string target = GetLocalPath(url, originalPath);
			if (File.Exists(target))
				return target;
			var download = downloads.GetOrAdd(url, _ => DownloadAsync(uri, target, cancellationToken));
			string result = await download.ConfigureAwait(false);
			if (result == null)
				downloads.TryRemove(url, out _);
			return result;
		}

		async Task<string> DownloadAsync(Uri uri, string target, CancellationToken cancellationToken)
		{
			string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
			try {
				using var response = await http.GetAsync(uri, cancellationToken).ConfigureAwait(false);
				if (!response.IsSuccessStatusCode) {
					AddInLog.Log.Info("Debugger: SourceLink download of " + uri + " answered " + (int)response.StatusCode);
					return null;
				}
				Directory.CreateDirectory(Path.GetDirectoryName(target));
				await using (var file = File.Create(temporary))
					await response.Content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
				File.Move(temporary, target, overwrite: true);
				File.SetAttributes(target, File.GetAttributes(target) | FileAttributes.ReadOnly);
				return target;
			} catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is UnauthorizedAccessException
				|| ex is TaskCanceledException || ex is OperationCanceledException) {
				AddInLog.Log.Info("Debugger: SourceLink download of " + uri + " failed: " + ex.Message);
				try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
				return File.Exists(target) ? target : null;
			}
		}
	}
}
