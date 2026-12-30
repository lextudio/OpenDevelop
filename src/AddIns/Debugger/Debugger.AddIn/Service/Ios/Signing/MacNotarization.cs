#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using ICSharpCode.Core;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>
	/// The certificate "Developer ID Application", with which a Mac application is signed that users download from anywhere but the
	/// App Store. Its private key is made here and goes into the login keychain; Apple gets only the request.
	/// </summary>
	public static class DeveloperIdCertificate
	{
		const string NamePrefix = "Developer ID Application:";

		/// <returns>The SHA-1 hash that codesign takes, or null when the team has no such certificate with its key on this Mac.</returns>
		public static async Task<string?> FindAsync(string teamId, bool onlyTrusted, CancellationToken cancellationToken)
		{
			var arguments = new List<string> { "find-identity", "-p", "codesigning" };
			if (onlyTrusted)
				arguments.Insert(1, "-v");
			return FindIn((await IosProvisioning.RunToolAsync("/usr/bin/security", arguments, cancellationToken).ConfigureAwait(false)).Output, teamId);
		}

		public static string? FindIn(string identities, string teamId) =>
			Regex.Match(identities, @"\b([0-9A-F]{40}) """ + NamePrefix + @"[^""\n]*\(" + Regex.Escape(teamId) + @"\)""") is { Success: true } match ? match.Groups[1].Value : null;

		/// <summary>Makes a key, puts it into the login keychain, and returns the request for Apple, in PEM.</summary>
		/// <exception cref="IosSigningException">The keychain did not take the key.</exception>
		public static async Task<string> CreateRequestAsync(IosSigningTeam team, CancellationToken cancellationToken)
		{
			using var key = RSA.Create(2048);
			var work = Directory.CreateTempSubdirectory("opendevelop-mac-signing-");
			try {
				string file = Path.Combine(work.FullName, "key.pem");
				await File.WriteAllTextAsync(file, key.ExportRSAPrivateKeyPem(), cancellationToken).ConfigureAwait(false);
				// Only codesign may use the key without a question
				var (exitCode, _) = await IosProvisioning.RunToolAsync("/usr/bin/security", new[] { "import", file, "-t", "priv", "-f", "openssl", "-T", "/usr/bin/codesign" }, cancellationToken).ConfigureAwait(false);
				if (exitCode != 0)
					throw new IosSigningException("${res:Debugger.IosSigning.Error.Keychain}");
			} finally {
				work.Delete(true);
			}
			var name = new X500DistinguishedNameBuilder();
			name.AddCommonName(team.Name);
			return new CertificateRequest(name.Build(), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequestPem();
		}

		/// <returns>What is wrong with the file that the user got from Apple, as a name of a text; null when it is the right one.</returns>
		public static string? Check(byte[] content, string teamId, DateTime now)
		{
			try {
				using var certificate = X509CertificateLoader.LoadCertificate(content);
				if (!certificate.GetNameInfo(X509NameType.SimpleName, false).StartsWith(NamePrefix, StringComparison.Ordinal))
					return "WrongKind";
				if (!certificate.GetNameInfo(X509NameType.SimpleName, false).EndsWith("(" + teamId + ")", StringComparison.Ordinal))
					return "WrongTeam";
				return certificate.NotAfter < now ? "Expired" : null;
			} catch (CryptographicException) {
				return "NoCertificate";
			}
		}

		/// <summary>Puts the certificate beside its key.</summary>
		/// <exception cref="IosSigningException">With a text for the user.</exception>
		public static async Task ImportAsync(string file, string teamId, CancellationToken cancellationToken)
		{
			// Fails when the certificate is there already, which is as good
			await IosProvisioning.RunToolAsync("/usr/bin/security", new[] { "import", file, "-t", "cert" }, cancellationToken).ConfigureAwait(false);
			if (await FindAsync(teamId, true, cancellationToken).ConfigureAwait(false) != null)
				return;
			throw new IosSigningException(await FindAsync(teamId, false, cancellationToken).ConfigureAwait(false) == null
				? "${res:Debugger.MacSigning.Error.NoPrivateKey}" : "${res:Debugger.MacSigning.Error.NotTrusted}");
		}
	}

	/// <summary>What is made of an application.</summary>
	/// <param name="Identity">The certificate's hash; "-" signs without one, and then nothing goes to Apple.</param>
	/// <param name="Folder">Where the results go.</param>
	/// <param name="DiskImage">A disk image; otherwise the application as it is.</param>
	/// <param name="Zip">Beside the application a zip of it.</param>
	/// <param name="Entitlements">A file of the user with the application's rights.</param>
	/// <param name="DiskImageScript">The user's own program for the disk image: it gets the signed application and the path of the image.</param>
	public sealed record MacPackage(string Application, string Identity, IosSigningTeam? Team, string Folder, bool DiskImage = true, bool Zip = false, string? Entitlements = null, string? DiskImageScript = null);

	/// <summary>Makes of an application what users get, on wish so that every Mac opens it without a warning: signed, checked by Apple, with Apple's ticket attached.</summary>
	public static class MacNotarization
	{
		static readonly string[] bundles = { ".app", ".framework", ".xpc", ".appex", ".bundle", ".plugin" };

		public static bool IsApplication(string path) => path.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
			&& File.Exists(Path.Combine(path, "Contents", "Info.plist")) && Directory.Exists(Path.Combine(path, "Contents", "MacOS"));

		/// <summary>A name in the folder that nothing has yet, with the version of the application.</summary>
		public static async Task<string> ChooseNameAsync(string application, string folder, string extension, CancellationToken cancellationToken)
		{
			string? version = await ReadManifestAsync(Path.Combine(application, "Contents", "Info.plist"), "CFBundleShortVersionString", cancellationToken).ConfigureAwait(false);
			string name = Path.Combine(folder, Path.GetFileNameWithoutExtension(application));
			// The application itself keeps its name, which users see
			if (extension != ".app" && version != null && Regex.IsMatch(version, @"^[0-9A-Za-z.+-]+$"))
				name += "-" + version;
			string path = name + extension;
			for (int i = 2; Path.Exists(path); i++)
				path = name + " " + i + extension;
			return path;
		}

		/// <summary>Lets the user choose an application; the script prints its path.</summary>
		public static IReadOnlyList<string> ChooseApplicationScript { get; } = new[] { "-e", "POSIX path of (choose file of type {\"com.apple.application-bundle\"} default location (path to applications folder))" };

		/// <summary>codesign takes a folder with a dot in its name for a bundle when it lies beside the program, and refuses the application at the very end.</summary>
		/// <returns>The first such folder, seen from the application, or null.</returns>
		public static string? FindUnsignableFolder(string application)
		{
			string code = Path.Combine(application, "Contents", "MacOS");
			return Find(code) is { } folder ? Path.GetRelativePath(application, folder) : null;

			static string? Find(string folder)
			{
				foreach (var inner in new DirectoryInfo(folder).EnumerateDirectories().Where(inner => inner.LinkTarget == null).OrderBy(inner => inner.Name, StringComparer.Ordinal)) {
					if (bundles.Contains(inner.Extension, StringComparer.OrdinalIgnoreCase))
						continue;
					if (inner.Name.Contains('.', StringComparison.Ordinal))
						return inner.FullName;
					if (Find(inner.FullName) is { } found)
						return found;
				}
				return null;
			}
		}

		/// <summary>The names of the steps' texts, in their order.</summary>
		public static IReadOnlyList<string> GetSteps(MacPackage package)
		{
			var steps = new List<string> { "Step.Sign" };
			if (package.DiskImage)
				steps.Add("Step.Image");
			if (package.Identity != "-")
				steps.AddRange(new[] { "Step.Upload", "Step.Notarize", "Step.Staple" });
			return steps;
		}

		/// <param name="report">Gets the names of the steps' texts.</param>
		/// <param name="reportProgress">Gets what the step does now, and how much is done of how much; 0 when that is not known.</param>
		/// <returns>What was made, the one to show first. The application itself is not changed.</returns>
		/// <exception cref="IosSigningException">With a text for the user.</exception>
		public static async Task<IReadOnlyList<string>> CreateAsync(MacPackage package, Action<string> report, CancellationToken cancellationToken, Action<string, int, int>? reportProgress = null)
		{
			string application = Path.TrimEndingDirectorySeparator(Path.GetFullPath(package.Application));
			string identity = package.Identity;
			bool notarizes = identity != "-";
			if (FindUnsignableFolder(application) is { } unsignable)
				throw new IosSigningException("${res:Debugger.MacSigning.Error.FolderWithDot}", unsignable);
			var results = new List<string>();
			var work = Directory.CreateTempSubdirectory("opendevelop-mac-signing-");
			try {
				report("Step.Sign");
				string content = Directory.CreateDirectory(Path.Combine(work.FullName, "content")).FullName;
				string copy = Path.Combine(content, Path.GetFileName(application));
				await RunAsync("/usr/bin/ditto", new[] { application, copy }, cancellationToken).ConfigureAwait(false);
				await SignAsync(copy, identity, package.Entitlements, work.FullName, reportProgress, cancellationToken).ConfigureAwait(false);
				Directory.CreateDirectory(package.Folder);

				if (package.DiskImage) {
					report("Step.Image");
					string image = Path.Combine(work.FullName, "image.dmg");
					if (package.DiskImageScript is { } script) {
						await RunAsync(script, new[] { copy, image }, cancellationToken).ConfigureAwait(false);
						if (!File.Exists(image))
							throw new IosSigningException("${res:Debugger.MacSigning.Error.Tool}", Path.GetFileName(script) + ": " + image);
					} else {
						File.CreateSymbolicLink(Path.Combine(content, "Applications"), "/Applications");
						await RunAsync("/usr/bin/hdiutil", new[] { "create", "-volname", Path.GetFileNameWithoutExtension(application), "-srcfolder", content, "-format", "UDZO", image }, cancellationToken).ConfigureAwait(false);
					}
					await RunAsync("/usr/bin/codesign", new[] { "--force", "--sign", identity, Timestamp(identity), image }, cancellationToken).ConfigureAwait(false);
					if (notarizes) {
						await NotarizeAsync(image, package.Team!, work.FullName, report, reportProgress, cancellationToken).ConfigureAwait(false);
						report("Step.Staple");
						await RunAsync("/usr/bin/xcrun", new[] { "stapler", "staple", image }, cancellationToken).ConfigureAwait(false);
						await RunAsync("/usr/sbin/spctl", new[] { "--assess", "--type", "open", "--context", "context:primary-signature", image }, cancellationToken).ConfigureAwait(false);
					}
					string result = await ChooseNameAsync(application, package.Folder, ".dmg", cancellationToken).ConfigureAwait(false);
					File.Move(image, result);
					results.Add(result);
					return results;
				}

				if (notarizes) {
					report("Step.Upload");
					string upload = Path.Combine(work.FullName, "upload.zip");
					await ZipAsync(copy, upload, cancellationToken).ConfigureAwait(false);
					await NotarizeAsync(upload, package.Team!, work.FullName, report, reportProgress, cancellationToken).ConfigureAwait(false);
					report("Step.Staple");
					await RunAsync("/usr/bin/xcrun", new[] { "stapler", "staple", copy }, cancellationToken).ConfigureAwait(false);
					await RunAsync("/usr/sbin/spctl", new[] { "--assess", "--type", "execute", copy }, cancellationToken).ConfigureAwait(false);
				}
				string target = await ChooseNameAsync(application, package.Folder, ".app", cancellationToken).ConfigureAwait(false);
				await RunAsync("/usr/bin/ditto", new[] { copy, target }, cancellationToken).ConfigureAwait(false);
				results.Add(target);
				if (package.Zip) {
					// With the ticket in it, therefore not the one that Apple got
					string zip = await ChooseNameAsync(application, package.Folder, ".zip", cancellationToken).ConfigureAwait(false);
					await ZipAsync(copy, zip, cancellationToken).ConfigureAwait(false);
					results.Add(zip);
				}
				return results;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
				throw new IosSigningException("${res:Debugger.MacSigning.Error.Tool}", ex.Message);
			} finally {
				work.Delete(true);
			}
		}

		// Other tools lose the extended attributes, and the signatures of files that are no programs are such
		static Task ZipAsync(string application, string zip, CancellationToken cancellationToken) =>
			RunAsync("/usr/bin/ditto", new[] { "-c", "-k", "--sequesterRsrc", "--keepParent", application, zip }, cancellationToken);

		// Apple's check wants a time from its server; a signature without a certificate cannot have one
		static string Timestamp(string identity) => identity == "-" ? "--timestamp=none" : "--timestamp";

		/// <param name="entitlements">Those of the application in place of what its signature says; null to keep them.</param>
		static async Task SignAsync(string application, string identity, string? entitlements, string work, Action<string, int, int>? reportProgress, CancellationToken cancellationToken)
		{
			string file = Path.Combine(work, "entitlements.plist");
			// With the hardened runtime a program loads only libraries of its own team, and without a certificate there is no team: it would not start
			var options = new[] { "--force", "--sign", identity, Timestamp(identity) }.Concat(identity == "-" ? Array.Empty<string>() : new[] { "--options", "runtime" }).ToArray();
			bool usesSharedRuntime = UsesSharedRuntime(application);
			var plain = new List<string>();
			var items = await FindCodeAsync(application, cancellationToken).ConfigureAwait(false);
			int done = 0;
			foreach (string item in items) {
				bool isProgram = Directory.Exists(item) ? !item.EndsWith(".framework", StringComparison.OrdinalIgnoreCase) : IsProgram(item);
				if (!isProgram && !Directory.Exists(item)) {
					plain.Add(item);
					continue;
				}
				// What lies in a bundle is signed before it
				await SignPlainAsync().ConfigureAwait(false);
				Tell(item);
				if (isProgram) {
					string existing = item == application && entitlements != null ? await File.ReadAllTextAsync(entitlements, cancellationToken).ConfigureAwait(false)
						: (await IosProvisioning.RunToolAsync("/usr/bin/codesign", new[] { "-d", "--entitlements", "-", "--xml", item }, cancellationToken).ConfigureAwait(false)).Output;
					await File.WriteAllTextAsync(file, CreateEntitlements(existing, usesSharedRuntime), cancellationToken).ConfigureAwait(false);
					await RunAsync("/usr/bin/codesign", options.Concat(new[] { "--entitlements", file, item }), cancellationToken).ConfigureAwait(false);
				} else {
					await RunAsync("/usr/bin/codesign", options.Append(item), cancellationToken).ConfigureAwait(false);
				}
				done++;
			}
			await RunAsync("/usr/bin/codesign", new[] { "--verify", "--deep", "--strict", application }, cancellationToken).ConfigureAwait(false);

			void Tell(string item) => reportProgress?.Invoke($"{done + 1} / {items.Count}  {Path.GetFileName(item)}", done, items.Count);

			async Task SignPlainAsync()
			{
				// Few at a time: Apple's server gives each file its time, and the user sees that it goes on
				foreach (var some in plain.Chunk(10)) {
					Tell(some[0]);
					await RunAsync("/usr/bin/codesign", options.Concat(some), cancellationToken).ConfigureAwait(false);
					done += some.Length;
				}
				plain.Clear();
			}
		}

		/// <summary>All that needs a signature of its own, inside out, the application last: programs, libraries, bundles, and whatever lies beside a program.</summary>
		public static async Task<IReadOnlyList<string>> FindCodeAsync(string application, CancellationToken cancellationToken)
		{
			var found = new List<string>();
			await AddAsync(application, null, false).ConfigureAwait(false);
			return found;

			async Task AddAsync(string folder, string? mainProgram, bool isCode)
			{
				bool isBundle = bundles.Contains(Path.GetExtension(folder), StringComparer.OrdinalIgnoreCase) && (Directory.Exists(Path.Combine(folder, "Contents")) || Directory.Exists(Path.Combine(folder, "Versions")) || File.Exists(Path.Combine(folder, "Info.plist")));
				if (isBundle)
					mainProgram = await ReadMainProgramAsync(folder, cancellationToken).ConfigureAwait(false);
				// The program's folder and all below it, such as the translations; not what a bundle in it keeps elsewhere
				isCode = !isBundle && (isCode || Path.GetFileName(folder) == "MacOS");
				foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos().Where(entry => entry.LinkTarget == null).OrderBy(entry => entry.Name, StringComparer.Ordinal)) {
					if (entry is DirectoryInfo)
						await AddAsync(entry.FullName, mainProgram, isCode).ConfigureAwait(false);
					else if (entry.FullName != mainProgram && (IsMachO(entry.FullName) || isCode))
						found.Add(entry.FullName);
				}
				if (isBundle)
					found.Add(folder);
			}
		}

		/// <summary>The program that the bundle's signature covers: signed with the bundle, and not before the files beside it.</summary>
		static async Task<string?> ReadMainProgramAsync(string bundle, CancellationToken cancellationToken)
		{
			string manifest = Path.Combine(bundle, "Contents", "Info.plist");
			return File.Exists(manifest) && await ReadManifestAsync(manifest, "CFBundleExecutable", cancellationToken).ConfigureAwait(false) is { } name ? Path.Combine(bundle, "Contents", "MacOS", name) : null;
		}

		/// <summary>With Apple's tool: many lists are in the binary form.</summary>
		internal static async Task<string?> ReadManifestAsync(string manifest, string key, CancellationToken cancellationToken)
		{
			var (exitCode, value) = await IosProvisioning.RunToolAsync("/usr/bin/plutil", new[] { "-extract", key, "raw", manifest }, cancellationToken).ConfigureAwait(false);
			return exitCode == 0 ? value.Trim() : null;
		}

		static bool IsMachO(string file) => ReadType(file) != 0;

		static bool IsProgram(string file) => ReadType(file) == 2;

		/// <returns>The type in the header of a Mach-O file, 2 for a program; -1 for one with several architectures; 0 for any other file.</returns>
		static int ReadType(string file)
		{
			Span<byte> header = stackalloc byte[16];
			using var stream = File.OpenRead(file);
			if (stream.ReadAtLeast(header, 16, false) < 16)
				return 0;
			uint magic = BitConverter.ToUInt32(header);
			if (magic is 0xFEEDFACF or 0xFEEDFACE)
				return BitConverter.ToInt32(header[12..]);
			// A class file of Java starts with the same four bytes; its version there is a larger number
			if (magic != 0xBEBAFECA || header[4] != 0 || header[5] != 0 || header[6] != 0 || header[7] > 20)
				return 0;
			// The first architecture: its place in the file is the third number of its entry
			stream.Position = 16;
			if (stream.ReadAtLeast(header[..4], 4, false) < 4)
				return -1;
			stream.Position = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header);
			return stream.ReadAtLeast(header, 16, false) == 16 && BitConverter.ToUInt32(header) is 0xFEEDFACF or 0xFEEDFACE ? BitConverter.ToInt32(header[12..]) : -1;
		}

		/// <summary>It runs on the .NET that is installed on the user's Mac, and not on one of its own.</summary>
		public static bool UsesSharedRuntime(string application) =>
			Directory.EnumerateFiles(application, "*.runtimeconfig.json", SearchOption.AllDirectories).Any() && !Directory.EnumerateFiles(application, "libhostfxr.dylib", SearchOption.AllDirectories).Any();

		/// <param name="usesSharedRuntime">Microsoft signs that .NET, so the program must be allowed to load libraries of another team.</param>
		/// <summary>The rights that the program had, what the .NET runtime needs to compile code, and without the right to be debugged, which Apple refuses.</summary>
		public static string CreateEntitlements(string existing, bool usesSharedRuntime = false)
		{
			XElement? old = null;
			int start = existing.IndexOf("<?xml", StringComparison.Ordinal), end = existing.IndexOf("</plist>", StringComparison.Ordinal);
			if (start >= 0 && end > start)
				old = XDocument.Parse(existing[start..(end + "</plist>".Length)]).Root?.Element("dict");
			var dict = old == null ? new XElement("dict") : new XElement(old);
			var names = new List<string> { "com.apple.security.get-task-allow", "com.apple.security.cs.allow-jit", "com.apple.security.cs.allow-unsigned-executable-memory" };
			if (usesSharedRuntime)
				names.Add("com.apple.security.cs.disable-library-validation");
			foreach (string name in names) {
				if (dict.Elements("key").FirstOrDefault(key => key.Value == name) is { } key) {
					key.ElementsAfterSelf().First().Remove();
					key.Remove();
				}
				if (!name.EndsWith("get-task-allow", StringComparison.Ordinal))
					dict.Add(new XElement("key", name), new XElement("true"));
			}
			// codesign does not read <true />, only <true/>
			return new XElement("plist", new XAttribute("version", "1.0"), dict).ToString().Replace(" />", "/>", StringComparison.Ordinal);
		}

		static async Task NotarizeAsync(string image, IosSigningTeam team, string work, Action<string> report, Action<string, int, int>? reportProgress, CancellationToken cancellationToken)
		{
			string key = IosSigningSettings.ReadKey(team) ?? throw new IosSigningException("${res:Debugger.IosSigning.Error.KeyMissing}");
			string file = Path.Combine(work, "key.p8");
			await File.WriteAllTextAsync(file, key, cancellationToken).ConfigureAwait(false);
			var account = new[] { "--key", file, "--key-id", team.KeyId!, "--issuer", team.IssuerId!, "--output-format", "json" };
			report("Step.Upload");
			reportProgress?.Invoke($"{new FileInfo(image).Length / 1_000_000} MB", 0, 0);
			var (exitCode, output) = await IosProvisioning.RunToolAsync("/usr/bin/xcrun", new[] { "notarytool", "submit", image }.Concat(account), cancellationToken).ConfigureAwait(false);
			var (id, status) = ReadAnswer(output);
			if (exitCode != 0 || id == null)
				throw new IosSigningException("${res:Debugger.MacSigning.Error.Tool}", Tail(output));
			report("Step.Notarize");
			reportProgress?.Invoke("${res:Debugger.MacSigning.Step.NotarizeHint}", 0, 0);
			(_, output) = await IosProvisioning.RunToolAsync("/usr/bin/xcrun", new[] { "notarytool", "wait", id }.Concat(account), cancellationToken).ConfigureAwait(false);
			(_, status) = ReadAnswer(output);
			if (status == "Accepted")
				return;
			// No answer at all, such as without a network: there is no report either
			if (status == null)
				throw new IosSigningException("${res:Debugger.MacSigning.Error.Tool}", Tail(output));
			(_, output) = await IosProvisioning.RunToolAsync("/usr/bin/xcrun", new[] { "notarytool", "log", id }.Concat(account.SkipLast(2)), cancellationToken).ConfigureAwait(false);
			throw new IosSigningException("${res:Debugger.MacSigning.Error.Refused}", ReadProblems(output) ?? Tail(output));
		}

		static JsonDocument? ReadJson(string output)
		{
			int start = output.IndexOf('{'), end = output.LastIndexOf('}');
			try {
				return start >= 0 && end > start ? JsonDocument.Parse(output[start..(end + 1)]) : null;
			} catch (JsonException) {
				return null;
			}
		}

		static string? Text(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

		public static (string? Id, string? Status) ReadAnswer(string output)
		{
			using var answer = ReadJson(output);
			return answer == null ? (null, null) : (Text(answer.RootElement, "id"), Text(answer.RootElement, "status"));
		}

		/// <summary>The errors in Apple's report, a line for each file.</summary>
		public static string? ReadProblems(string output)
		{
			using var log = ReadJson(output);
			if (log == null || !log.RootElement.TryGetProperty("issues", out var issues) || issues.ValueKind != JsonValueKind.Array)
				return null;
			var lines = issues.EnumerateArray().Where(issue => Text(issue, "severity") == "error").Select(issue => Text(issue, "path") + ": " + Text(issue, "message")).Distinct().ToList();
			return lines.Count == 0 ? null : string.Join("\n", lines.Take(10)) + (lines.Count > 10 ? "\n(+" + (lines.Count - 10) + ")" : "");
		}

		static string Tail(string output) => string.Join("\n", output.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).TakeLast(6));

		internal static async Task RunAsync(string program, IEnumerable<string> arguments, CancellationToken cancellationToken)
		{
			var (exitCode, output) = await IosProvisioning.RunToolAsync(program, arguments, cancellationToken).ConfigureAwait(false);
			if (exitCode != 0)
				throw new IosSigningException("${res:Debugger.MacSigning.Error.Tool}", Path.GetFileName(program) + ": " + Tail(output));
		}
	}
}
