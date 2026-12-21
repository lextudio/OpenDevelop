using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;

namespace Debugger.AddIn.Service.Dap
{
	/// <summary>
	/// Finds the PDB a module was built with when it does not lie beside it: in the user's folders, among those downloaded before, or on a
	/// symbol server (the Simple Symbol Query Protocol, which the servers of Microsoft and nuget.org speak). A PDB is only used when its id is
	/// the one the module names.
	/// </summary>
	public sealed class SymbolStore
	{
		/// <summary>The time all servers together have; the debugger waits for the answer.</summary>
		static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(60);

		static readonly Guid SourceLinkKind = new Guid("CC110556-A091-4D38-9FEC-25AB9A351A6A");

		readonly string cache;
		readonly HttpClient http;

		static readonly Lazy<SymbolStore> defaultStore = new(() => new SymbolStore(
			Path.Combine(SD.PropertyService.ConfigDirectory.ToString(), "cache", "Symbols"), new HttpClient { Timeout = DownloadTimeout }));

		public static SymbolStore Default => defaultStore.Value;

		public SymbolStore(string cache, HttpClient http)
		{
			this.cache = cache ?? throw new ArgumentNullException(nameof(cache));
			this.http = http ?? throw new ArgumentNullException(nameof(http));
		}

		/// <summary>What a module says about its portable PDB: the file's name, its id and, for the servers, its checksums.</summary>
		sealed record PdbReference(string FileName, BlobContentId Id, string Checksums)
		{
			/// <summary>Where a symbol server keeps the file: name/key/name.</summary>
			public string ServerPath => FileName.ToLowerInvariant() + "/" + Id.Guid.ToString("N") + "ffffffff/" + FileName.ToLowerInvariant();
		}

		/// <summary>
		/// The PDB of <paramref name="modulePath"/>, or null when none is found. Never throws for what it finds on disk or a server; a failed
		/// download is tried again next time.
		/// </summary>
		public async Task<string> FindAsync(string modulePath, IEnumerable<string> folders, IEnumerable<string> servers, IProgress<string> progress = null, CancellationToken cancellationToken = default)
		{
			var reference = ReadReference(modulePath);
			if (reference == null)
				return null;
			string serverPath = reference.ServerPath.Replace('/', Path.DirectorySeparatorChar);
			foreach (string folder in folders.Where(f => !string.IsNullOrWhiteSpace(f))) {
				// The file itself, or a folder laid out as a symbol server (symstore, or another debugger's cache).
				foreach (string candidate in new[] { Path.Combine(folder, reference.FileName), Path.Combine(folder, serverPath) }) {
					if (IsPdbOf(candidate, reference))
						return candidate;
				}
			}

			var addresses = servers.Where(s => Uri.TryCreate(s, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)).ToList();
			if (addresses.Count == 0)
				return null;
			string target = Path.Combine(cache, serverPath);
			if (IsPdbOf(target, reference))
				return target;
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeout.CancelAfter(DownloadTimeout);
			foreach (string address in addresses) {
				var uri = new Uri(address.TrimEnd('/') + "/" + reference.ServerPath);
				progress?.Report("Looking for " + reference.FileName + " on " + uri.Host + "...");
				if (await DownloadAsync(uri, target, reference, timeout.Token).ConfigureAwait(false))
					return target;
			}
			return null;
		}

		async Task<bool> DownloadAsync(Uri uri, string target, PdbReference reference, CancellationToken cancellationToken)
		{
			string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
			try {
				using var request = new HttpRequestMessage(HttpMethod.Get, uri);
				// nuget.org's server only answers with the checksum.
				if (reference.Checksums.Length > 0)
					request.Headers.TryAddWithoutValidation("SymbolChecksum", reference.Checksums);
				using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
				if (!response.IsSuccessStatusCode) {
					AddInLog.Log.Info("Debugger: symbol server answered " + (int)response.StatusCode + " for " + uri);
					return false;
				}
				Directory.CreateDirectory(Path.GetDirectoryName(target));
				await using (var file = File.Create(temporary))
					await response.Content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
				if (!IsPdbOf(temporary, reference)) {
					AddInLog.Log.Warn("Debugger: " + uri + " is not the portable PDB of the module");
					return false;
				}
				File.Move(temporary, target, overwrite: true);
				return true;
			} catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is UnauthorizedAccessException || ex is OperationCanceledException) {
				AddInLog.Log.Info("Debugger: symbol download of " + uri + " failed: " + ex.Message);
				// Another download of the same file can have won.
				return IsPdbOf(target, reference);
			} finally {
				try { File.Delete(temporary); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
			}
		}

		static PdbReference ReadReference(string modulePath)
		{
			try {
				using var pe = new PEReader(File.OpenRead(modulePath));
				var entries = pe.ReadDebugDirectory();
				var codeView = entries.FirstOrDefault(e => e.Type == DebugDirectoryEntryType.CodeView && e.IsPortableCodeView);
				if (codeView.DataSize == 0)
					return null;
				var data = pe.ReadCodeViewDebugDirectoryData(codeView);
				string name = data.Path.Substring(data.Path.LastIndexOfAny(new[] { '/', '\\' }) + 1);
				if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
					return null;
				string checksums = string.Join(";", entries.Where(e => e.Type == DebugDirectoryEntryType.PdbChecksum).Select(pe.ReadPdbChecksumDebugDirectoryData)
					.Select(c => c.AlgorithmName + ":" + Convert.ToHexString(c.Checksum.AsSpan()).ToLowerInvariant()));
				return new PdbReference(name, new BlobContentId(data.Guid, codeView.Stamp), checksums);
			} catch (Exception ex) when (IsUnreadable(ex)) {
				return null;
			}
		}

		static bool IsPdbOf(string path, PdbReference reference)
			=> ReadPdb(path, pdb => pdb.DebugMetadataHeader is { } header && new BlobContentId(header.Id) == reference.Id);

		/// <summary>The URL the SourceLink document of a PDB gives for a source file; null when it has none.</summary>
		public static string GetSourceLinkUrl(string pdbPath, string sourcePath)
		{
			byte[] json = ReadPdb(pdbPath, pdb => pdb.GetCustomDebugInformation(EntityHandle.ModuleDefinition).Select(pdb.GetCustomDebugInformation)
				.Where(i => pdb.GetGuid(i.Kind) == SourceLinkKind).Select(i => pdb.GetBlobBytes(i.Value)).FirstOrDefault());
			return json == null ? null : MapSource(json, sourcePath);
		}

		internal static string MapSource(byte[] json, string sourcePath)
		{
			string best = null;
			int bestLength = -1;
			try {
				using var document = JsonDocument.Parse(json);
				if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("documents", out var documents) || documents.ValueKind != JsonValueKind.Object)
					return null;
				string path = sourcePath.Replace('\\', '/');
				foreach (var entry in documents.EnumerateObject()) {
					if (entry.Value.ValueKind != JsonValueKind.String)
						continue;
					string pattern = entry.Name.Replace('\\', '/'), url = entry.Value.GetString();
					if (!pattern.EndsWith('*')) {
						if (string.Equals(pattern, path, StringComparison.OrdinalIgnoreCase))
							return url;
						continue;
					}
					string prefix = pattern.Substring(0, pattern.Length - 1);
					// The most specific pattern counts.
					if (prefix.Length > bestLength && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
						best = url.Replace("*", string.Join("/", path.Substring(prefix.Length).Split('/').Select(Uri.EscapeDataString)));
						bestLength = prefix.Length;
					}
				}
			} catch (JsonException) {
				return null;
			}
			return best;
		}

		static T ReadPdb<T>(string path, Func<MetadataReader, T> read)
		{
			try {
				if (!File.Exists(path))
					return default;
				using var provider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(path));
				return read(provider.GetMetadataReader());
			} catch (Exception ex) when (IsUnreadable(ex)) {
				return default;
			}
		}

		static bool IsUnreadable(Exception ex)
			=> ex is IOException || ex is UnauthorizedAccessException || ex is BadImageFormatException || ex is InvalidOperationException || ex is ArgumentException || ex is NotSupportedException;
	}
}
