// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ICSharpCode.PackageManagement
{
	/// <summary>
	/// A second, more detailed log of a restore in a temporary file, read while it is written. The output of <c>dotnet restore</c>
	/// names no package, and asking for more there would flood the Output pad.
	/// </summary>
	sealed partial class RestoreLog : IDisposable
	{
		readonly string file = Path.Combine(Path.GetTempPath(), "OpenDevelop-restore-" + Guid.NewGuid().ToString("N") + ".log");
		readonly Action<string> packageFetched;
		readonly Decoder decoder = Encoding.UTF8.GetDecoder();
		readonly Timer timer;
		string rest = string.Empty; // of a line whose end is still to come
		long position;
		bool disposed;

		/// <param name="packageFetched">Called on a pool thread with the id and the version of each package that is new in the packages folder; never after <see cref="Dispose"/>.</param>
		public RestoreLog(Action<string> packageFetched)
		{
			this.packageFetched = packageFetched;
			timer = new Timer(_ => Read(), null, 500, 500);
		}

		/// <summary>For MSBuild. The number keeps it apart from a log that a Directory.Build.rsp of the user asks for.</summary>
		public string Argument => "-flp9:verbosity=normal;logfile=" + file;

		internal void Read()
		{
			lock (decoder) {
				if (disposed)
					return;
				try {
					using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
					stream.Position = position;
					var bytes = new byte[8192];
					int count;
					while ((count = stream.Read(bytes, 0, bytes.Length)) > 0) {
						position += count;
						var text = new char[decoder.GetCharCount(bytes, 0, count)];
						decoder.GetChars(bytes, 0, count, text, 0);
						string[] lines = (rest + new string(text)).Split('\n');
						rest = lines[^1];
						foreach (string line in lines.SkipLast(1)) {
							if (FindPackage(line) is { } package)
								packageFetched(package);
						}
					}
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
					// Not there yet, or not readable: the restore does not depend on it.
				}
			}
		}

		/// <summary>
		/// The package of "Installed Newtonsoft.Json 13.0.4 from [source] to [folder]/newtonsoft.json/13.0.4 with content hash [hash].", which
		/// NuGet writes in the language of the system: only the hash, the folder, and the id before the version are the same in all.
		/// </summary>
		internal static string? FindPackage(string line)
		{
			if (!ContentHash().IsMatch(line))
				return null;
			return IdAndVersion().Matches(line)
				.Where(match => line.Contains("/" + match.Groups[1].Value + "/", StringComparison.OrdinalIgnoreCase)
					|| line.Contains("\\" + match.Groups[1].Value + "\\", StringComparison.OrdinalIgnoreCase))
				.Select(match => match.Value.TrimEnd('.'))
				.FirstOrDefault();
		}

		[GeneratedRegex(@"[A-Za-z0-9+/]{86}==")]
		private static partial Regex ContentHash();

		[GeneratedRegex(@"(?<![A-Za-z0-9_./\\-])([A-Za-z0-9_][A-Za-z0-9_.-]*) [0-9]+\.[0-9]+[A-Za-z0-9.+-]*")]
		private static partial Regex IdAndVersion();

		public void Dispose()
		{
			timer.Dispose();
			lock (decoder)
				disposed = true;
			try {
				File.Delete(file);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				// A leftover in the temporary folder.
			}
		}
	}
}
