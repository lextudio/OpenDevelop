using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Debugger.AddIn.Service.Dap
{
	/// <summary>
	/// The files the debug adapter needs on Linux, in a folder of their own to copy into a running container: the adapter's folder is the
	/// debugger add-in's, which is many times larger.
	/// </summary>
	public static class LinuxAdapterFiles
	{
		/// <summary>The folder with the files for <paramref name="architecture"/> (<c>arm64</c>, <c>x64</c>), made below <paramref name="root"/> when it is not there, and what names its content.</summary>
		public static (string Folder, string Version) Prepare(string adapterAssembly, string architecture, string root)
		{
			string source = Path.GetDirectoryName(adapterAssembly);
			var files = Find(adapterAssembly, architecture);
			if (!files.Any(f => f.EndsWith("/libdbgshim.so", StringComparison.Ordinal)))
				throw new InvalidOperationException("This installation has no debugger for Linux programs on " + architecture + ".");
			using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
			foreach (string file in files) {
				hash.AppendData(Encoding.UTF8.GetBytes(file + "\n"));
				using var stream = File.OpenRead(Path.Combine(source, file));
				hash.AppendData(SHA256.HashData(stream));
			}
			string version = Convert.ToHexString(hash.GetHashAndReset()).Substring(0, 12).ToLowerInvariant();
			string folder = Path.Combine(root, version);
			if (files.All(f => new FileInfo(Path.Combine(folder, f)) is { Exists: true } copy && copy.Length == new FileInfo(Path.Combine(source, f)).Length))
				return (folder, version);

			// Under another name first: an interrupted copy, or another IDE's at the same time, never looks complete.
			string partial = folder + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
			foreach (string file in files) {
				string target = Path.Combine(partial, file);
				Directory.CreateDirectory(Path.GetDirectoryName(target));
				File.Copy(Path.Combine(source, file), target);
			}
			try {
				if (Directory.Exists(folder))
					Directory.Delete(folder, true);
				Directory.Move(partial, folder);
			} catch (IOException) when (Directory.Exists(folder)) {
				Directory.Delete(partial, true); // the other one was faster
			}
			return (folder, version);
		}

		/// <summary>The files, relative to the adapter's folder with forward slashes, in a fixed order.</summary>
		internal static IReadOnlyList<string> Find(string adapterAssembly, string architecture)
		{
			string source = Path.GetDirectoryName(adapterAssembly), name = Path.GetFileNameWithoutExtension(adapterAssembly);
			var files = new SortedSet<string>(StringComparer.Ordinal) { name + ".dll", name + ".deps.json", name + ".runtimeconfig.json" };
			var targets = JsonNode.Parse(File.ReadAllText(Path.Combine(source, name + ".deps.json")))?["targets"] as JsonObject;
			foreach (var library in (targets ?? new JsonObject()).SelectMany(t => t.Value as JsonObject ?? new JsonObject()).Select(l => l.Value as JsonObject)) {
				foreach (var file in library?["runtime"] as JsonObject ?? new JsonObject())
					files.Add(file.Key.Substring(file.Key.LastIndexOf('/') + 1));
				foreach (var file in library?["runtimeTargets"] as JsonObject ?? new JsonObject()) {
					if (file.Value?["rid"]?.GetValue<string>() is { } rid && (rid == "unix" || rid == "linux" || rid == "linux-" + architecture || rid == "linux-musl-" + architecture))
						files.Add(file.Key);
				}
			}
			return files.Where(f => File.Exists(Path.Combine(source, f))).ToList();
		}
	}
}
