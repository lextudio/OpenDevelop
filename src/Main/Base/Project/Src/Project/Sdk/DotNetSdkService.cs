using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Project.Sdk
{
	/// <summary>
	/// Discovers installed .NET SDK roots (system installs, OpenDevelop's own bundled/dev SDK, and
	/// user-added custom paths) and resolves which one the user has selected to build/debug/test
	/// project files with. This is the single authoritative source that MinimalMSBuildEngine,
	/// DapSession, and MtpServerProcess should all consult, instead of each independently guessing
	/// (which is exactly how OpenDevelop ended up with three inconsistent resolution strategies and
	/// the NETSDK1045 confusion this replaces).
	///
	/// Default behavior: no selection stored (empty SelectedSdkRootPath) means use the SDK root
	/// fixed when this OpenDevelop session started. Project builds never rank another installation
	/// as an implicit fallback; users choose a different root in Tools &gt; Options &gt; .NET SDK.
	/// </summary>
	public static class DotNetSdkService
	{
		const string SelectedSdkRootPathKey = "SharpDevelop.Sdk.SelectedRootPath";
		const string CustomRootsKey = "SharpDevelop.Sdk.CustomRoots";

		/// <summary>The "dotnet" host executable's file name on this platform ("dotnet.exe" on
		/// Windows). <see cref="File.Exists(string)"/> does no PATHEXT-style extension resolution
		/// the way process launching does, so every root-description check below must use this
		/// exact name - checking for a bare "dotnet" makes every SDK root candidate File.Exists
		/// check fail on Windows, which silently disabled this entire service (DiscoverSdks()
		/// always returning empty) for every Windows install, dev or packaged alike.</summary>
		static readonly string DotnetExeFileName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

		// Capture the host chosen for this IDE session before Options participates in resolution.
		// This is deliberately one root, rather than the output of DiscoverSdks(): a build without
		// an Options selection must fall back to the SDK that started OpenDevelop, not silently
		// select another installation because it happens to rank higher on this machine.
		static readonly string StartupSdkRootPath = ResolveStartupSdkRoot();

		/// <summary>The root of the registered <see cref="BundledDotNetSdk"/>, or the one captured when the IDE started.</summary>
		static string SessionSdkRootPath => SD.GetService<BundledDotNetSdk>()?.RootPath ?? StartupSdkRootPath;

		static bool IsBundledRoot(string rootPath) => SD.GetService<BundledDotNetSdk>() is { } bundled && SameRoot(bundled.RootPath, rootPath);

		static string ResolveStartupSdkRoot()
		{
			// RuntimeEnvironment identifies the runtime which actually loaded this process, including
			// an apphost/Finder launch where neither DOTNET_ROOT nor PATH says anything useful. Its
			// layout is <root>/shared/Microsoft.NETCore.App/<version>.
			try {
				var runtime = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory());
				var root = runtime.Parent?.Parent?.Parent;
				var normalized = NormalizeRoot(root?.FullName);
				if (normalized != null && TryDescribeCustomRoot(normalized, out _, out _))
					return normalized;
			} catch (Exception) {
				// Fall through to launch-environment compatibility below.
			}
			return NormalizeRoot(Environment.GetEnvironmentVariable("DOTNET_ROOT"))
				?? ResolvePathDotnetRoot();
		}

		/// <summary>
		/// The highest SDK major automatic discovery accepts from the bundled, PATH-default and
		/// well-known system roots. This IDE and the projects it opens target .NET 11, so a newer
		/// major is an explicit choice: the user adds its root under
		/// Tools &gt; Options &gt; .NET SDK with Add Custom Path, and only a Custom root is
		/// described with every version it holds. Bump this when the IDE itself moves to a newer
		/// target framework (and update the DotNetSdk.Description resource, which names the cut-off).
		/// </summary>
		public const int HighestAutomaticallyDiscoveredSdkMajor = 11;

		public static string SelectedSdkRootPath {
			get { return SD.PropertyService.Get(SelectedSdkRootPathKey, string.Empty); }
			set { SD.PropertyService.Set(SelectedSdkRootPathKey, value ?? string.Empty); }
		}

		public static IReadOnlyList<string> CustomRoots {
			get { return SD.PropertyService.GetList<string>(CustomRootsKey); }
		}

		public static void AddCustomRoot(string rootPath)
		{
			if (string.IsNullOrEmpty(rootPath))
				return;
			var roots = CustomRoots.ToList();
			if (!roots.Contains(rootPath, StringComparer.OrdinalIgnoreCase)) {
				roots.Add(rootPath);
				SD.PropertyService.SetList(CustomRootsKey, roots);
			}
		}

		public static void RemoveCustomRoot(string rootPath)
		{
			var roots = CustomRoots.Where(r => !string.Equals(r, rootPath, StringComparison.OrdinalIgnoreCase)).ToList();
			SD.PropertyService.SetList(CustomRootsKey, roots);
		}

		/// <summary>Validates a user-selected DOTNET_ROOT and describes the SDK it contains.</summary>
		public static bool TryDescribeCustomRoot(string rootPath, out DotNetSdkInfo sdk, out string error)
		{
			sdk = null;
			error = null;
			if (string.IsNullOrWhiteSpace(rootPath)) {
				error = "No folder was selected.";
				return false;
			}

			string normalized = NormalizeRoot(rootPath);
			if (normalized == null || !Directory.Exists(normalized)) {
				error = $"The folder does not exist:\n{rootPath}";
				return false;
			}
			if (!File.Exists(Path.Combine(normalized, DotnetExeFileName)) && !IsBundledRoot(normalized)) {
				error = $"The selected folder is not a .NET SDK root because it does not contain the dotnet executable:\n{normalized}";
				return false;
			}
			string sdkDirectory = Path.Combine(normalized, "sdk");
			if (!Directory.Exists(sdkDirectory)) {
				error = $"The selected folder contains dotnet, but it does not contain an sdk folder:\n{normalized}";
				return false;
			}

			try {
				sdk = DescribeRoot(normalized, "Custom", DotNetSdkOrigin.Custom);
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
				error = $"The SDK folder could not be read:\n{normalized}\n\n{ex.Message}";
				return false;
			}
			if (sdk == null) {
				error = $"No SDK version was found under:\n{sdkDirectory}";
				return false;
			}
			return true;
		}

		/// <summary>
		/// Enumerates every SDK root we can find: well-known system install locations, the SDK
		/// this OpenDevelop process itself was launched under (via launch.sh's DOTNET_ROOT), and
		/// any custom paths the user has added. Duplicate roots (same resolved directory) are
		/// collapsed to a single entry.
		///
		/// Only a root added as a custom path is described with every installed version. The
		/// automatic candidates stop at <see cref="HighestAutomaticallyDiscoveredSdkMajor"/>, so a
		/// newer major does not appear just because it is installed.
		/// </summary>
		public static IReadOnlyList<DotNetSdkInfo> DiscoverSdks()
		{
			return DiscoverSdks(CustomRoots);
		}

		/// <summary>
		/// <see cref="DiscoverSdks()"/> for an explicit set of custom roots (the Settings dialog's
		/// list, or a test). A root in <paramref name="customRoots"/> is treated as Custom even when
		/// it is also one of the automatic candidates: the user asked for that folder, so its newer
		/// SDK majors are kept and deduplication must not drop the opted-in entry in favour of the
		/// filtered automatic one.
		/// </summary>
		public static IReadOnlyList<DotNetSdkInfo> DiscoverSdks(IEnumerable<string> customRoots)
		{
			if (customRoots == null)
				throw new ArgumentNullException(nameof(customRoots));
			// Diagnostic switch for the journey that must exercise "this machine has no usable SDK"
			// on a machine that has one: the startup prerequisite check (ProjectService
			// .ReportMissingSdkAtStartup) is otherwise only reachable by uninstalling the SDK. The
			// product never sets it.
			if (Environment.GetEnvironmentVariable("OD_IGNORE_DOTNET_SDKS") == "1")
				return Array.Empty<DotNetSdkInfo>();
			var results = new List<DotNetSdkInfo>();
			var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var optedInRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var custom in customRoots) {
				if (string.IsNullOrEmpty(custom))
					continue;
				var normalizedCustom = NormalizeRoot(custom);
				if (normalizedCustom != null)
					optedInRoots.Add(normalizedCustom);
			}

			void TryAdd(string rootPath, string label, DotNetSdkOrigin origin)
			{
				if (string.IsNullOrEmpty(rootPath))
					return;
				var normalized = NormalizeRoot(rootPath);
				if (normalized == null || !seenRoots.Add(normalized))
					return;
				bool explicitlyAdded = optedInRoots.Contains(normalized);
				var info = DescribeRoot(normalized, explicitlyAdded ? "Custom" : label,
					explicitlyAdded ? DotNetSdkOrigin.Custom : origin);
				if (info != null)
					results.Add(info);
			}

			string bundledLabel = StringParser.Parse("${res:Dialog.Options.IDEOptions.DotNetSdk.Bundled}");
			TryAdd(SD.GetService<BundledDotNetSdk>()?.RootPath, bundledLabel, DotNetSdkOrigin.Bundled);

			// Bundled: the SDK this OpenDevelop process itself is running under (launch.sh sets
			// DOTNET_ROOT before "dotnet run" starts the app), so it's always discoverable even
			// though it usually lives at a non-standard path (e.g. a cloned librewpf checkout)
			// that the system-install candidates below would never find.
			string bundledRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
			TryAdd(bundledRoot, bundledLabel, DotNetSdkOrigin.Bundled);

			// Whatever bare "dotnet" resolves to via PATH is what every terminal/script on this
			// machine means by "the system SDK" - added first so ResolveEffectiveSdk's "first
			// System entry" fallback matches that, not just whichever well-known path happens to
			// be first in the list below (machines commonly have several System-origin SDKs
			// installed side by side - e.g. an old installer-script copy under ~/.dotnet alongside
			// a newer Homebrew one - and only one of them is what "dotnet" on PATH actually means).
			TryAdd(ResolvePathDotnetRoot(), "System (PATH default)", DotNetSdkOrigin.System);

			// Other well-known system install locations, for visibility/selection even when they
			// aren't the PATH default (same candidates MinimalMSBuildEngine used to probe
			// one-at-a-time and stop at the first hit; here we want all of them).
			//
			// "dotnet\x64" (and, symmetrically, "dotnet\arm64") is where the .NET SDK installer puts
			// a side-by-side SDK of a DIFFERENT architecture than the machine's native one - e.g.
			// `winget install Microsoft.DotNet.SDK.10 --architecture x64` on this ARM64 machine
			// installed to "Program Files\dotnet\x64\sdk\...", not under the native
			// "Program Files\dotnet\sdk\..." picked up by the plain candidate above. This is exactly
			// the root ResolveEffectiveSdkForInProcessHosting() needs when the native SDK's
			// architecture doesn't match this process's own (see [[nugetsdkresolver-arch-mismatch]]) -
			// without probing it explicitly, a side-by-side install like that is invisible to
			// DiscoverSdks() entirely, even though `dotnet --list-sdks` (which walks a registered-
			// install-location manifest, not just these fixed paths) does find it. See
			// MSBuildInternals.NoCompatibleInProcessSdkFound for the consumer that needed this.
			string programFilesDotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
			string[] systemCandidates = {
				Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/.dotnet",
				programFilesDotnet,
				Path.Combine(programFilesDotnet, "x64"),
				Path.Combine(programFilesDotnet, "arm64"),
				Path.Combine(programFilesDotnet, "x86"),
				"/usr/local/share/dotnet",
				"/opt/homebrew/opt/dotnet/libexec",
			};
			foreach (var candidate in systemCandidates)
				TryAdd(candidate, "System", DotNetSdkOrigin.System);

			// /usr/local/bin/dotnet is typically a symlink into one of the above; resolve it to
			// its real target so it collapses into the same entry instead of appearing twice.
			const string usrLocalBinDotnet = "/usr/local/bin/dotnet";
			if (File.Exists(usrLocalBinDotnet)) {
				try {
					var resolved = new FileInfo(usrLocalBinDotnet).ResolveLinkTarget(true)?.FullName;
					if (resolved != null)
						TryAdd(Path.GetDirectoryName(resolved), "System", DotNetSdkOrigin.System);
				} catch (IOException) {
					// Not a symlink, or link target doesn't exist - ignore.
				}
			}

			foreach (var custom in customRoots)
				TryAdd(custom, "Custom", DotNetSdkOrigin.Custom);

			return results;
		}

		/// <summary>
		/// Finds the "dotnet" executable that a plain "dotnet" command would run (searching PATH
		/// like a shell would) and fully resolves any symlink chain to the real DOTNET_ROOT for
		/// "the system SDK".
		/// </summary>
		static string ResolvePathDotnetRoot()
		{
			string pathVar = Environment.GetEnvironmentVariable("PATH");
			if (string.IsNullOrEmpty(pathVar))
				return null;
			foreach (var dir in pathVar.Split(Path.PathSeparator)) {
				if (string.IsNullOrEmpty(dir))
					continue;
				string candidate = Path.Combine(dir, DotnetExeFileName);
				if (!File.Exists(candidate))
					continue;
				string resolved;
				try {
					resolved = new FileInfo(candidate).ResolveLinkTarget(true)?.FullName ?? candidate;
				} catch (IOException) {
					resolved = candidate;
				}
				string root = Path.GetDirectoryName(resolved);
				if (Directory.Exists(Path.Combine(root, "sdk")))
					return root;
				// Homebrew's formula layout splits the package: the "dotnet" binary symlink
				// resolves into <Cellar>/<version>/bin/dotnet, but the actual SDK/runtime tree
				// (with "sdk/", "shared/", etc.) lives in the sibling <Cellar>/<version>/libexec.
				string siblingLibexec = Path.Combine(Path.GetDirectoryName(root) ?? "", "libexec");
				if (Directory.Exists(Path.Combine(siblingLibexec, "sdk")))
					return siblingLibexec;
				return root;
			}
			return null;
		}

		static string NormalizeRoot(string rootPath)
		{
			try {
				return Path.GetFullPath(rootPath).TrimEnd('/', '\\');
			} catch (Exception ex) when (ex is ArgumentException || ex is PathTooLongException || ex is NotSupportedException) {
				return null;
			}
		}

		/// <summary>
		/// Describes one SDK root for discovery. Returns null when the folder is not a root (no
		/// "dotnet" host, unless it is the registered <see cref="BundledDotNetSdk"/>, or no "sdk" folder) or holds no version this <paramref name="origin"/> may
		/// use. Automatic origins keep only
		/// <see cref="HighestAutomaticallyDiscoveredSdkMajor"/> and older; a Custom root (added
		/// under Tools &gt; Options &gt; .NET SDK) keeps every installed version, including
		/// pre-releases, which is how a newer major is opted into.
		/// </summary>
		public static DotNetSdkInfo DescribeRoot(string rootPath, string label, DotNetSdkOrigin origin)
		{
			string dotnetExe = Path.Combine(rootPath, DotnetExeFileName);
			string sdkDir = Path.Combine(rootPath, "sdk");
			bool bundled = IsBundledRoot(rootPath);
			if (!bundled && !File.Exists(dotnetExe) || !Directory.Exists(sdkDir))
				return null;

			// Order by numeric version (stable releases only, like ResolveEffectiveSdk's version
			// comparison below): plain ordinal sorting puts "9.0.305" above "10.0.200" ('1' < '9'),
			// which wrongly picked an ancient SDK and failed every net10.0 build with NETSDK1045.
			var names = Directory.GetDirectories(sdkDir)
				.Select(Path.GetFileName)
				.Where(v => v != null)
				.ToList();
			bool custom = origin == DotNetSdkOrigin.Custom;
			bool Allowed(string version) => custom || SdkMajorVersion(version) <= HighestAutomaticallyDiscoveredSdkMajor;
			var versions = names
				.Where(v => !v.Contains('-'))
				.Where(Allowed)
				.OrderBy(v => Version.TryParse(v, out var ver) ? ver : new Version(0, 0))
				.ToList();
			// Pre-releases are kept apart: they never become the IDE's SDK, but a project targeting a
			// framework no stable SDK supports yet (net11.0 before .NET 11 ships) can only be built with one.
			var previews = names
				.Where(v => v.Contains('-') && Version.TryParse(v.Split('-')[0], out _))
				.Where(Allowed)
				.OrderBy(v => v, PrereleaseVersionComparer.Instance)
				.ToList();
			if (versions.Count == 0 && previews.Count == 0)
				return null;

			string highest = versions.Count > 0 ? versions[versions.Count - 1] : previews[previews.Count - 1];
			return new DotNetSdkInfo {
				Label = versions.Count > 0
					? $"{label} (.NET SDK {highest})"
					: $"{label} (.NET SDK {highest}, preview only)",
				RootPath = rootPath,
				DotnetExecutablePath = dotnetExe,
				InstalledSdkVersions = versions,
				PreviewSdkVersions = previews,
				HighestSdkVersion = highest,
				Origin = origin,
				Architecture = bundled ? RuntimeInformation.ProcessArchitecture : DetectHostArchitecture(dotnetExe)
			};
		}

		/// <summary>
		/// Reads a native executable's architecture straight out of its own header rather than
		/// trusting file size/timestamp or assuming AnyCPU - the .NET host executable itself, and
		/// some of the assemblies an SDK ships (e.g. Microsoft.Build.NuGetSdkResolver.dll, built
		/// ReadyToRun), are architecture-specific even though most managed SDK assemblies are
		/// portable IL. Returns null for an unrecognized/unreadable image rather than guessing -
		/// callers must treat that as "unknown", not as a match.
		///
		/// All three host formats have to be understood, not just PE: this originally read the PE
		/// IMAGE_FILE_HEADER.Machine field only, so on macOS (where "dotnet" is a Mach-O binary)
		/// and Linux (ELF) every discovered SDK came back with a null Architecture. That made
		/// <see cref="ResolveEffectiveSdkForInProcessHosting()"/> - which keeps only SDKs whose
		/// Architecture equals this process's - return null on every non-Windows machine, so
		/// MSBuildInternals.InitializeMSBuildEnvironment() bailed out at
		/// NoCompatibleInProcessSdkFound before it ever pointed the NuGet SDK-resolver manifest at
		/// a real resolver. The shipped manifest then still held the NuGet package's own relative
		/// &lt;Path&gt;, naming a DLL this app deliberately does not bundle, and every SDK-style
		/// project load failed with "Could not load SDK Resolver. A manifest file exists, but the
		/// path to the SDK Resolver DLL file could not be found."
		/// </summary>
		public static Architecture? DetectHostArchitecture(string peFilePath)
		{
			try {
				using var stream = File.OpenRead(peFilePath);
				using var reader = new BinaryReader(stream);
				if (stream.Length < 0x40)
					return null;
				uint magic = reader.ReadUInt32();
				switch (magic) {
					case 0xFEEDFACF: // MH_MAGIC_64 (little-endian host - every Mach-O we care about)
					case 0xFEEDFACE: // MH_MAGIC (32-bit)
						return MachOArchitecture(reader.ReadUInt32());
					case 0xBEBAFECA: // FAT_MAGIC, stored big-endian - a universal binary
					case 0xBFBAFECA: // FAT_MAGIC_64
						return FatMachOArchitecture(stream, reader);
					case 0x464C457F: // "\x7FELF"
						return ElfArchitecture(stream, reader);
				}
				stream.Position = 0x3C;
				int peHeaderOffset = reader.ReadInt32();
				if (peHeaderOffset <= 0 || peHeaderOffset + 6 > stream.Length)
					return null;
				stream.Position = peHeaderOffset;
				if (reader.ReadUInt32() != 0x00004550) // "PE\0\0"
					return null;
				return PEArchitecture(reader.ReadUInt16());
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is EndOfStreamException) {
				return null;
			}
		}

		static Architecture? PEArchitecture(ushort machine)
		{
			switch (machine) {
				case 0x8664: // IMAGE_FILE_MACHINE_AMD64
					return Architecture.X64;
				case 0xAA64: // IMAGE_FILE_MACHINE_ARM64
					return Architecture.Arm64;
				case 0x014c: // IMAGE_FILE_MACHINE_I386
					return Architecture.X86;
				case 0x01c4: // IMAGE_FILE_MACHINE_ARMNT
					return Architecture.Arm;
				default:
					return null;
			}
		}

		static Architecture? MachOArchitecture(uint cpuType)
		{
			switch (cpuType) {
				case 0x01000007: // CPU_TYPE_X86_64
					return Architecture.X64;
				case 0x0100000C: // CPU_TYPE_ARM64
					return Architecture.Arm64;
				case 0x00000007: // CPU_TYPE_X86
					return Architecture.X86;
				case 0x0000000C: // CPU_TYPE_ARM
					return Architecture.Arm;
				default:
					return null;
			}
		}

		/// <summary>
		/// A universal binary contains several slices; report this process's own architecture when
		/// one of them provides it (that is the slice macOS would actually run here), otherwise the
		/// first slice we recognize.
		/// </summary>
		static Architecture? FatMachOArchitecture(Stream stream, BinaryReader reader)
		{
			// The fat header and its arch entries are big-endian regardless of the slices.
			uint count = ReadUInt32BigEndian(reader);
			if (count == 0 || count > 64)
				return null;
			Architecture? first = null;
			for (uint i = 0; i < count; i++) {
				if (stream.Position + 4 > stream.Length)
					break;
				var arch = MachOArchitecture(ReadUInt32BigEndian(reader));
				if (arch != null && arch == RuntimeInformation.ProcessArchitecture)
					return arch;
				if (first == null)
					first = arch;
				// Skip the rest of the fat_arch entry (cpusubtype, offset, size, align).
				stream.Position += 16;
			}
			return first;
		}

		static Architecture? ElfArchitecture(Stream stream, BinaryReader reader)
		{
			stream.Position = 5;
			bool littleEndian = reader.ReadByte() != 2; // EI_DATA: 2 = ELFDATA2MSB
			stream.Position = 0x12;
			ushort machine = reader.ReadUInt16();
			if (!littleEndian)
				machine = (ushort)((machine >> 8) | (machine << 8));
			switch (machine) {
				case 0x3E: // EM_X86_64
					return Architecture.X64;
				case 0xB7: // EM_AARCH64
					return Architecture.Arm64;
				case 0x03: // EM_386
					return Architecture.X86;
				case 0x28: // EM_ARM
					return Architecture.Arm;
				default:
					return null;
			}
		}

		static uint ReadUInt32BigEndian(BinaryReader reader)
		{
			return ((uint)reader.ReadByte() << 24) | ((uint)reader.ReadByte() << 16)
				| ((uint)reader.ReadByte() << 8) | reader.ReadByte();
		}

		/// <summary>
		/// The SDK the IDE builds, tests, debugs and runs with: the one selected in Tools > Options > .NET SDK,
		/// or with no selection the SDK fixed when this session started - the same rule as a build
		/// (<see cref="ResolveSdkForProject"/>), never a ranking of every discovered SDK. Returns <c>null</c>
		/// when that root has no supported (.NET 10+) SDK; callers must report that, not fall back.
		/// </summary>
		public static DotNetSdkInfo ResolveEffectiveSdk()
		{
			return ResolveConfiguredSdk(SelectedSdkRootPath);
		}

		/// <summary>The Options selection <paramref name="selected"/>, or with none the startup SDK, if supported.</summary>
		internal static DotNetSdkInfo ResolveConfiguredSdk(string selected)
		{
			// Do not turn a missing/invalid Options selection into a machine-wide search: that makes
			// builds non-deterministic and can splice a task host from a different SDK into this IDE.
			// The only fallback is the root captured at IDE startup for this session.
			string root = string.IsNullOrWhiteSpace(selected) ? SessionSdkRootPath : selected;
			return TryDescribeCustomRoot(root, out var sdk, out _) && IsSupportedSdk(sdk) ? sdk : null;
		}

		internal static DotNetSdkInfo ResolveEffectiveSdk(IReadOnlyList<DotNetSdkInfo> discovered)
		{
			return ResolveEffectiveSdk(discovered, SelectedSdkRootPath);
		}

		/// <summary>
		/// Resolves the SDK to actually use from an already-discovered set, for a given preferred
		/// root. A preference is honoured only when it names a supported SDK; otherwise a supported
		/// one is chosen, and <c>null</c> when there is none - there is deliberately no fallback to
		/// an older major version, which is what silently produced the .NET 9 evaluation behind
		/// issue #19.
		/// </summary>
		public static DotNetSdkInfo ResolveEffectiveSdk(IReadOnlyList<DotNetSdkInfo> discovered, string preferredRoot)
		{
			if (discovered == null)
				throw new ArgumentNullException(nameof(discovered));
			string selected = preferredRoot;
			if (!string.IsNullOrEmpty(selected)) {
				var match = discovered.FirstOrDefault(s => IsSupportedSdk(s) && SameRoot(s.RootPath, selected));
				if (match != null)
					return match;
			}

			// Prefer a System-origin SDK of this process's architecture, then the highest version,
			// not just the first one discovered:
			// DiscoverSdks() puts ResolvePathDotnetRoot()'s result (the literal "dotnet" on PATH)
			// first specifically so that a plain FirstOrDefault would prefer it - but that silently
			// breaks if PATH resolution comes back empty/differently in a given process's inherited
			// environment (e.g. a child process launched with a trimmed/altered PATH), in which case
			// FirstOrDefault falls through to whatever fixed candidate (like "~/.dotnet") happens to
			// come next in the well-known-paths list, even when that's a much older SDK than another
			// perfectly good one sitting right next to it (observed: an ancient standalone .NET 8 SDK
			// under ~/.dotnet winning over a current Homebrew .NET 10 install, silently breaking
			// evaluation of any net10.0+-targeted project - Microsoft.NET.Sdk from an old SDK doesn't
			// understand newer TFMs/item-default conventions correctly). Version-sort instead so the
			// outcome doesn't depend on PATH-resolution succeeding or on candidate enumeration order.
			// System-origin SDKs win, but a supported Bundled/Custom one is still better than none
			// (the IDE's own SDK 10 beside a system SDK 9 is a valid setup), so rank rather than filter.
			var systemDefault = discovered
				.Where(IsSupportedSdk)
				.OrderByDescending(s => s.Origin == DotNetSdkOrigin.System)
				// The architecture of the running OpenDevelop decides first, even over a higher version:
				// an ARM64 OpenDevelop prefers an ARM64 SDK, an x64 one prefers an x64 SDK. Only supported
				// (.NET 10+) SDKs are candidates here, so a lower version still means a usable one.
				.ThenByDescending(s => s.Architecture == RuntimeInformation.ProcessArchitecture)
				.ThenByDescending(s => Version.TryParse(s.HighestSdkVersion?.Split('-')[0], out var v) ? v : new Version(0, 0))
				.FirstOrDefault();
			if (systemDefault != null)
				return systemDefault;

			// Deliberately no synthetic bare-"dotnet" fallback any more: PATH would resolve straight
			// back to the unsupported SDK, which is the silent .NET 9 evaluation of issue #19.
			return null;
		}

		/// <summary>
		/// Like <see cref="ResolveEffectiveSdk()"/>, but restricted to SDKs whose host architecture
		/// matches this OpenDevelop process's own (<see cref="RuntimeInformation.ProcessArchitecture"/>).
		/// Use this - never <see cref="ResolveEffectiveSdk()"/> - for anything the IDE loads directly
		/// into its own process (the embedded MSBuild engine's SdkResolvers, in particular): an
		/// out-of-process "dotnet build" child can run under a different architecture than this
		/// process just fine (it's a separate OS process), but a resolver DLL loaded in-process
		/// cannot - a mismatched one is a ReadyToRun image the OS loader rejects outright, not a
		/// slower/JIT fallback. Returns null when no discovered SDK matches this process's
		/// architecture at all, which callers must treat as "no usable SDK" and surface to the user
		/// rather than falling back to a mismatched one that will crash every SDK-style project load.
		/// </summary>
		public static DotNetSdkInfo ResolveEffectiveSdkForInProcessHosting()
		{
			return ResolveEffectiveSdkForInProcessHosting(DiscoverSdks(), SelectedSdkRootPath);
		}

		/// <summary>
		/// Returns the SDK root that was fixed when this OpenDevelop session started, if it remains
		/// usable in this process. In-process services must never follow a later Options choice: they
		/// have already loaded MSBuild from this startup toolset.
		/// </summary>
		public static DotNetSdkInfo ResolveStartupSdkForInProcessHosting()
		{
			if (!TryDescribeCustomRoot(SessionSdkRootPath, out var sdk, out _)
				|| !IsSupportedSdk(sdk)
				|| sdk.Architecture != RuntimeInformation.ProcessArchitecture)
				return null;
			return sdk;
		}

		internal static DotNetSdkInfo ResolveEffectiveSdkForInProcessHosting(IReadOnlyList<DotNetSdkInfo> discovered)
		{
			return ResolveEffectiveSdkForInProcessHosting(discovered, SelectedSdkRootPath);
		}

		/// <summary>
		/// Like <see cref="ResolveEffectiveSdkForInProcessHosting()"/>, from an already-discovered
		/// set and for a given preferred root: the candidates are restricted to SDKs this process's
		/// architecture can load in-process <em>and</em> that are supported, and the result is null
		/// when none is - never a mismatched or too-old SDK that would crash or confuse evaluation.
		/// </summary>
		public static DotNetSdkInfo ResolveEffectiveSdkForInProcessHosting(IReadOnlyList<DotNetSdkInfo> discovered, string preferredRoot)
		{
			if (discovered == null)
				throw new ArgumentNullException(nameof(discovered));

			var processArchitecture = RuntimeInformation.ProcessArchitecture;
			var compatible = discovered.Where(s => s.Architecture == processArchitecture && IsSupportedSdk(s)).ToList();
			if (compatible.Count == 0)
				return null;

			string selected = preferredRoot;
			if (!string.IsNullOrEmpty(selected)) {
				var match = compatible.FirstOrDefault(s => SameRoot(s.RootPath, selected));
				if (match != null)
					return match;
			}

			var systemDefault = compatible
				.Where(s => s.Origin == DotNetSdkOrigin.System)
				.OrderByDescending(s => Version.TryParse(s.HighestSdkVersion?.Split('-')[0], out var v) ? v : new Version(0, 0))
				.FirstOrDefault();
			if (systemDefault != null)
				return systemDefault;

			return compatible
				.OrderByDescending(s => Version.TryParse(s.HighestSdkVersion?.Split('-')[0], out var v) ? v : new Version(0, 0))
				.First();
		}

		/// <summary>
		/// What the machine's .NET SDK situation looks like for this IDE, as plain facts a caller can
		/// report. Deliberately separate from the reporting so the decision can be unit-tested
		/// without an IDE, an output pad or a live property service.
		/// </summary>
		public sealed class DotNetSdkAvailability
		{
			/// <summary>An SDK this process's own architecture can load in-process, or null.</summary>
			public DotNetSdkInfo InProcessSdk { get; init; }

			/// <summary>The discovered root holding a supported .NET SDK (10 or newer).</summary>
			public DotNetSdkInfo SupportedSdkRoot { get; init; }

			/// <summary>The supported SDK version found in <see cref="SupportedSdkRoot"/>, or null.</summary>
			public string SupportedSdkVersion { get; init; }

			/// <summary>Whether Tools &gt; Options &gt; .NET SDK names a root at all.</summary>
			public bool PreferredRootSet { get; init; }

			/// <summary>The preferred root as discovered, or null when it is set but no longer installed.</summary>
			public DotNetSdkInfo PreferredSdk { get; init; }

			/// <summary>True when a preferred root is set but nothing at that path was discovered.</summary>
			public bool PreferredRootMissing => PreferredRootSet && PreferredSdk == null;

			/// <summary>
			/// True when nothing here needs the user's attention. Note this is about the facts above
			/// only: a healthy result still does not promise a build will succeed, which is why the
			/// report says so rather than treating "healthy" as "fine".
			/// </summary>
			public bool IsHealthy => InProcessSdk != null && SupportedSdkRoot != null && !PreferredRootMissing && !PreferredRootUnsupported;

			/// <summary>True when the preferred root exists but holds no supported SDK, or one of another architecture than this process, so it is ignored.</summary>
			public bool PreferredRootUnsupported => PreferredSdk != null
				&& (!IsSupportedSdk(PreferredSdk) || PreferredSdk.Architecture != RuntimeInformation.ProcessArchitecture);
		}

		/// <summary>
		/// Describes the .NET SDK situation for a set of already-discovered roots.
		/// </summary>
		/// <param name="discovered">Roots from <see cref="DiscoverSdks()"/>.</param>
		/// <param name="preferredRoot">The root named under Tools &gt; Options &gt; .NET SDK, or null/empty.</param>
		/// <param name="noCompatibleInProcessSdkFound">
		/// The definitive post-evaluation signal from <c>MSBuildInternals</c>: when set, in-process
		/// project evaluation has already failed for real, whatever discovery says.
		/// </param>
		public static DotNetSdkAvailability DescribeAvailability(
			IReadOnlyList<DotNetSdkInfo> discovered,
			string preferredRoot,
			bool noCompatibleInProcessSdkFound = false)
		{
			if (discovered == null)
				throw new ArgumentNullException(nameof(discovered));

			var inProcess = noCompatibleInProcessSdkFound
				? null
				: ResolveEffectiveSdkForInProcessHosting(discovered, preferredRoot);

			var supportedSdkRoot = discovered.FirstOrDefault(IsSupportedSdk);

			bool preferredSet = !string.IsNullOrEmpty(preferredRoot);
			var preferred = preferredSet
				? discovered.FirstOrDefault(s => SameRoot(s.RootPath, preferredRoot))
				: null;

			return new DotNetSdkAvailability {
				InProcessSdk = inProcess,
				SupportedSdkRoot = supportedSdkRoot,
				SupportedSdkVersion = supportedSdkRoot?.InstalledSdkVersions.LastOrDefault(IsSupportedSdkVersion),
				PreferredRootSet = preferredSet,
				PreferredSdk = preferred
			};
		}

		/// <summary>
		/// The ".NET SDK check" block the Build pad prints at startup, and that an exception dialog
		/// carries when in-process MSBuild had no usable SDK. One line per fact, ending with what to
		/// install; empty when the setup is healthy, so callers can treat "no lines" as "nothing to
		/// say".
		///
		/// It lives here, next to <see cref="DescribeAvailability"/>, rather than in the pad that
		/// first needed it: the exception dialog has to be able to say the same thing without going
		/// through a pad the user may never open (issue #21's follow-up pasted a stack trace whose
		/// only actionable sentence was in that pad).
		/// </summary>
		public static IReadOnlyList<string> DescribeAvailabilityReport(
			IReadOnlyList<DotNetSdkInfo> discovered,
			string preferredRoot,
			bool noCompatibleInProcessSdkFound,
			Architecture architecture)
		{
			var availability = DescribeAvailability(discovered, preferredRoot, noCompatibleInProcessSdkFound);
			if (availability.IsHealthy)
				return Array.Empty<string>();

			string preferred = preferredRoot ?? string.Empty;
			string installerName = ArchitectureInstallerName(architecture);
			var lines = new List<string> {
				".NET SDK check"
			};

			if (availability.SupportedSdkRoot != null)
				lines.Add(
					$"  .NET SDK 10 or newer: found - {availability.SupportedSdkRoot.RootPath} (SDK {availability.SupportedSdkVersion}, "
					+ $"{availability.SupportedSdkRoot.Architecture?.ToString() ?? "unknown architecture"}).");
			else
				lines.Add(
					"  .NET SDK 10 or newer: NOT FOUND. This IDE and the projects it opens require .NET SDK 10 or newer, "
					+ "so building and loading them may fail.");

			if (!availability.PreferredRootSet)
				lines.Add("  Preferred SDK (Tools > Options > .NET SDK): none set - the system default is used.");
			else if (availability.PreferredRootUnsupported)
				lines.Add(
					$"  Preferred SDK (Tools > Options > .NET SDK): {preferred} - found, but it is ignored: it needs .NET SDK 10 or newer "
					+ $"matching this {architecture} process (it has SDK {availability.PreferredSdk.HighestSdkVersion}, "
					+ $"{availability.PreferredSdk.Architecture?.ToString() ?? "unknown architecture"}).");
			else if (availability.PreferredSdk != null)
				lines.Add(
					$"  Preferred SDK (Tools > Options > .NET SDK): {preferred} - found "
					+ $"(SDK {availability.PreferredSdk.HighestSdkVersion}).");
			else
				lines.Add(
					$"  Preferred SDK (Tools > Options > .NET SDK): {preferred} - NOT FOUND. The IDE falls "
					+ "back to a system SDK; re-select it or clear the setting.");

			if (availability.InProcessSdk != null)
				lines.Add(
					$"  In-process SDK (must match this {architecture} process): {availability.InProcessSdk.RootPath} "
					+ $"(SDK {availability.InProcessSdk.HighestSdkVersion}).");
			else
				lines.Add(
					$"  In-process SDK (must match this {architecture} process): NONE. Every SDK-style project "
					+ $"will load with no items until a {installerName} SDK is installed.");

			// The explicit caveat: a preferred SDK that exists does not by itself mean the setup is
			// fine, which is the part a bare "found" would hide.
			lines.Add(
				"  Note: a preferred SDK being present is not a guarantee on its own. The NuGet SDK resolver "
				+ "this IDE loads in-process is architecture-specific, so the SDK must both be version 10 or newer "
				+ "and match this process.");

			if (discovered.Count > 0) {
				lines.Add("  Installed .NET SDK roots:");
				foreach (var candidate in discovered) {
					lines.Add(
						$"    {candidate.RootPath}  (SDK {candidate.HighestSdkVersion}, "
						+ $"{candidate.Architecture?.ToString() ?? "unknown architecture"})");
				}
			}

			if (availability.InProcessSdk == null || availability.SupportedSdkRoot == null) {
				lines.Add(
					$"  To fix: install the {installerName} .NET SDK 10 or newer side-by-side - "
					+ InstallAdvice(CurrentPlatform, architecture) + " - "
					+ "then restart OpenDevelop. An SDK added under Tools > Options > .NET SDK is picked up the same way.");
				lines.Add(
					$"  .NET SDK {HighestAutomaticallyDiscoveredSdkMajor + 1} and newer are not discovered "
					+ "automatically: add their folder under Tools > Options > .NET SDK with Add Custom Path, then select it there.");
			}

			return lines;
		}

		/// <summary>How to install the newest SDK that automatic discovery accepts on this system, as part of a sentence.</summary>
		internal static string InstallAdvice() => InstallAdvice(CurrentPlatform, RuntimeInformation.ProcessArchitecture);

		internal static string InstallAdvice(OSPlatform platform, Architecture architecture)
		{
			const int major = HighestAutomaticallyDiscoveredSdkMajor;
			string installerName = ArchitectureInstallerName(architecture);
			if (platform == OSPlatform.Windows)
				return $"\"winget install Microsoft.DotNet.SDK.{major} --architecture {installerName}\"";
			if (platform == OSPlatform.OSX)
				return $"the {installerName} installer from https://dotnet.microsoft.com/download/dotnet/{major}.0";
			return $"on Ubuntu 26.04 \"sudo add-apt-repository ppa:dotnet/backports\", then \"sudo apt install dotnet-sdk-{major}.0\"; "
				+ "for other ways see https://github.com/lextudio/OpenDevelop/blob/master/LINUX.md";
		}

		static OSPlatform CurrentPlatform => OperatingSystem.IsWindows() ? OSPlatform.Windows : OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux;

		/// <summary>The spelling the .NET installers and winget use for an architecture.</summary>
		static string ArchitectureInstallerName(Architecture architecture)
		{
			switch (architecture) {
				case Architecture.X64:
					return "x64";
				case Architecture.X86:
					return "x86";
				case Architecture.Arm64:
					return "arm64";
				default:
					return architecture.ToString().ToLowerInvariant();
			}
		}

		/// <summary>Major version of an SDK version string ("10.0.401" -&gt; 10), or -1 if unparsable.</summary>
		public static int SdkMajorVersion(string version)
		{
			if (string.IsNullOrEmpty(version))
				return -1;
			int dot = version.IndexOf('.');
			return int.TryParse(dot < 0 ? version : version.Substring(0, dot), out var major) ? major : -1;
		}

		static bool IsSupportedSdk(DotNetSdkInfo sdk)
		{
			return sdk != null && sdk.InstalledSdkVersions.Any(IsSupportedSdkVersion);
		}

		static bool IsSupportedSdkVersion(string version)
		{
			return SdkMajorVersion(version) >= 10;
		}

		/// <summary>Whether two SDK root paths name the same directory, ignoring a trailing separator.</summary>
		public static bool SameRoot(string left, string right)
		{
			if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
				return false;
			// Normalise both sides (as the old NormalizeRoot comparison did) so mixed separators,
			// "..", and relative stored preferences still match.
			string l = NormalizeRoot(left) ?? left.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
			string r = NormalizeRoot(right) ?? right.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
			return string.Equals(l, r, StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// Resolves a "dotnet" host executable matching a specific target architecture - which need
		/// NOT be this process's own (<see cref="RuntimeInformation.ProcessArchitecture"/>). Unlike
		/// <see cref="ResolveEffectiveSdkForInProcessHosting"/>, this is for launching an
		/// out-of-process CHILD (a separate OS process, e.g. an out-of-process designer host
		/// adopting a self-contained app's runtime graph): the .NET installer's side-by-side layout
		/// (<c>%ProgramFiles%\dotnet</c>, plus <c>\x64</c>/<c>\arm64</c>/<c>\x86</c> siblings for
		/// other architectures - see <see cref="DiscoverSdks"/>'s systemCandidates) commonly makes
		/// more than one architecture's SDK available on the same machine, e.g. an ARM64 Windows
		/// install carries an x64 side install for exactly this kind of cross-architecture launch.
		/// Returns null when no installed SDK of that architecture is found.
		/// </summary>
		public static string ResolveDotnetHostForArchitecture(Architecture targetArchitecture)
		{
			// Roots with a stable SDK only: a pre-release-only root (a dotnetup RC) would otherwise
			// outrank every stable one by version, and need not carry the runtime the child uses. Such
			// roots were not discovered at all before pre-release SDKs were tracked; this keeps that.
			return DiscoverSdks()
				.Where(s => s.Architecture == targetArchitecture && s.InstalledSdkVersions.Count > 0)
				.OrderByDescending(s => Version.TryParse(s.HighestSdkVersion?.Split('-')[0], out var v) ? v : new Version(0, 0))
				.Select(s => s.DotnetExecutablePath)
				.FirstOrDefault();
		}

		/// <summary>The SDK root, and the exact SDK version in it, to build and run one project with.</summary>
		public sealed class SdkChoice
		{
			public DotNetSdkInfo Sdk { get; init; }

			/// <summary>The SDK version folder to use, e.g. "10.0.401" or "11.0.100-rc.1.26425.128".</summary>
			public string Version { get; init; }

			/// <summary>True when this is the IDE's effective SDK at its highest version - the choice every project got before.</summary>
			public bool IsDefault { get; init; }

			/// <summary>True when the project's global.json pinned this version and the framework-based choice lacked it.</summary>
			public bool PinnedByGlobalJson { get; init; }

			public bool IsPreview => Version != null && Version.Contains('-');
		}

		/// <summary>
		/// The .NET major version a target framework moniker needs ("net11.0" and "net11.0-windows" -&gt; 11,
		/// "netcoreapp3.1" -&gt; 3), or null for one no .NET SDK version gates (net48, netstandard2.0, empty).
		/// </summary>
		public static int? TargetFrameworkMajor(string targetFramework)
		{
			if (string.IsNullOrWhiteSpace(targetFramework))
				return null;
			var match = System.Text.RegularExpressions.Regex.Match(targetFramework.Trim(), @"^net(?:coreapp)?(\d+)\.\d+", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
			return match.Success && int.TryParse(match.Groups[1].Value, out var major) ? major : null;
		}

		/// <summary>
		/// The SDK to build and run a project with that targets <paramref name="targetFrameworks"/>.
		/// The IDE's effective SDK whenever it is new enough - the common case, unchanged. Only when the
		/// project needs a newer .NET major than that (net11.0 on an SDK 10 setup) does it look further:
		/// first for a STABLE SDK of that major in any discovered root, then - since a framework can be
		/// targeted before its SDK ships - for a PRE-RELEASE one. With none, the effective SDK is kept
		/// and the build reports NETSDK1045 itself. This choice is for the out-of-process build and the
		/// launched program only; the IDE's in-process MSBuild stays on the effective SDK.
		/// </summary>
		public static SdkChoice ResolveSdkForTargetFrameworks(IReadOnlyList<DotNetSdkInfo> discovered, string preferredRoot, IEnumerable<string> targetFrameworks)
		{
			if (discovered == null)
				throw new ArgumentNullException(nameof(discovered));
			var effective = ResolveEffectiveSdk(discovered, preferredRoot);
			// No supported (.NET 10+) SDK at all: no choice, exactly as before - callers report it. Never
			// fall back to an older stable SDK or to a pre-release one here (that is issue #19's trap).
			if (effective == null)
				return null;
			SdkChoice Default() => new SdkChoice { Sdk = effective, Version = effective.HighestSdkVersion, IsDefault = true };

			// From here every candidate is newer than the effective SDK, which is itself .NET 10+.
			int? required = (targetFrameworks ?? Enumerable.Empty<string>()).Select(TargetFrameworkMajor).Max();
			if (required == null || SdkMajorVersion(effective.HighestSdkVersion) >= required)
				return Default();

			var stable = discovered
				.SelectMany(s => s.InstalledSdkVersions.Select(v => (Sdk: s, Version: v)))
				.Where(c => SdkMajorVersion(c.Version) >= required && System.Version.TryParse(c.Version, out _))
				.OrderByDescending(c => SameRoot(c.Sdk.RootPath, preferredRoot))
				.ThenByDescending(c => c.Sdk.Origin == DotNetSdkOrigin.System)
				.ThenByDescending(c => System.Version.Parse(c.Version))
				.FirstOrDefault();
			if (stable.Sdk != null)
				return new SdkChoice { Sdk = stable.Sdk, Version = stable.Version };

			var preview = discovered
				.SelectMany(s => s.PreviewSdkVersions.Select(v => (Sdk: s, Version: v)))
				.Where(c => SdkMajorVersion(c.Version) >= required)
				.OrderByDescending(c => SameRoot(c.Sdk.RootPath, preferredRoot))
				.ThenByDescending(c => c.Sdk.Origin == DotNetSdkOrigin.System)
				.ThenByDescending(c => c.Version, PrereleaseVersionComparer.Instance)
				.FirstOrDefault();
			if (preview.Sdk != null)
				return new SdkChoice { Sdk = preview.Sdk, Version = preview.Version };

			return Default();
		}

		/// <summary>
		/// Orders pre-release SDK versions the way they were released: by the numeric version, then by
		/// the label's dot-separated parts, numerically where both are numbers ("preview.10" after
		/// "preview.7", which an ordinal string compare gets wrong) and ordinally otherwise ("rc" after
		/// "preview").
		/// </summary>
		public sealed class PrereleaseVersionComparer : IComparer<string>
		{
			public static readonly PrereleaseVersionComparer Instance = new PrereleaseVersionComparer();

			public int Compare(string x, string y)
			{
				if (ReferenceEquals(x, y)) return 0;
				if (x == null) return -1;
				if (y == null) return 1;
				string[] xs = x.Split(new[] { '-' }, 2), ys = y.Split(new[] { '-' }, 2);
				Version.TryParse(xs[0], out var xv);
				Version.TryParse(ys[0], out var yv);
				int byVersion = Comparer<Version>.Default.Compare(xv, yv);
				if (byVersion != 0)
					return byVersion;
				string[] xl = xs.Length > 1 ? xs[1].Split('.') : Array.Empty<string>();
				string[] yl = ys.Length > 1 ? ys[1].Split('.') : Array.Empty<string>();
				for (int i = 0; i < Math.Min(xl.Length, yl.Length); i++) {
					int part = int.TryParse(xl[i], out var xn) && int.TryParse(yl[i], out var yn)
						? xn.CompareTo(yn)
						: string.CompareOrdinal(xl[i], yl[i]);
					if (part != 0)
						return part;
				}
				return xl.Length.CompareTo(yl.Length);
			}
		}

		// ResolveSdkForProject runs once per project on paths that must stay cheap (the one-process
		// build and batched reference resolution ask it for every project of a solution), and
		// DiscoverSdks touches the disk for every root. Reuse one discovery for a short while, keyed
		// on the settings it reads, so a changed selection or custom root is seen immediately.
		static readonly object discoveryCacheLock = new object();
		// Monotonic milliseconds (Environment.TickCount64), so a wall-clock change cannot keep an entry alive.
		static (long At, string Key, IReadOnlyList<DotNetSdkInfo> Sdks) discoveryCache;
		const long DiscoveryCacheLifetimeMilliseconds = 5000;

		static IReadOnlyList<DotNetSdkInfo> DiscoverSdksCached(string selectedRoot, IReadOnlyList<string> customRoots)
		{
			string key = (selectedRoot ?? "") + "\n" + string.Join("\n", customRoots);
			lock (discoveryCacheLock) {
				if (discoveryCache.Sdks != null && discoveryCache.Key == key
				    && Environment.TickCount64 - discoveryCache.At < DiscoveryCacheLifetimeMilliseconds)
					return discoveryCache.Sdks;
			}
			var sdks = DiscoverSdks(customRoots);
			lock (discoveryCacheLock)
				discoveryCache = (Environment.TickCount64, key, sdks);
			return sdks;
		}

		/// <summary>
		/// One line for the Output pad saying which SDK a build runs under and why. A build that fails inside the wrong SDK (an older copy under ~/.dotnet
		/// reading assets that a newer one restored) is otherwise indistinguishable from any other
		/// MSB4018, and the choice depends on the machine, so it has to be visible where the
		/// failure is.
		/// </summary>
		public static string DescribeChoice(SdkChoice choice, string selectedRoot)
		{
			if (choice?.Sdk == null)
				return Localized("Build.Sdk.NoneSelected", "No .NET SDK was selected for this build.");
			string reason;
			// Checked first: the pin overrides any selection, which says nothing about whether that selection was usable
			if (choice.PinnedByGlobalJson)
				reason = Localized("Build.Sdk.ReasonGlobalJson", "the project's global.json pins this SDK version");
			else if (!string.IsNullOrEmpty(selectedRoot) && SameRoot(choice.Sdk.RootPath, selectedRoot))
				reason = Localized("Build.Sdk.ReasonSelected", "selected in Tools > Options > .NET SDK");
			else if (!string.IsNullOrEmpty(selectedRoot))
				reason = Localized("Build.Sdk.ReasonSelectedUnusable",
					"the selected SDK '{0}' is not usable, so a system SDK was chosen automatically (matching this IDE's architecture first, then the highest version)", selectedRoot);
			else if (choice.IsDefault)
				reason = Localized("Build.Sdk.ReasonDefault", "no SDK is selected in Options; this IDE session's startup SDK was used (its architecture was fixed at startup)");
			else
				// Implicit: ResolveSdkForTargetFrameworks returns a non-default choice only when a
				// project needs a newer major than the default SDK (a global.json pin is handled above).
				reason = Localized("Build.Sdk.ReasonNewerFramework", "the project targets a newer .NET than the default SDK supports");
			return Localized("Build.Sdk.Using", "Using .NET SDK {0} at {1}: {2}.", choice.Version, choice.Sdk.RootPath, reason);
		}

		/// <summary><see cref="DescribeChoice(SdkChoice, string)"/> for the IDE's own current settings; never throws.</summary>
		public static string DescribeChoiceForOutput(SdkChoice choice)
		{
			try {
				string text = DescribeChoice(choice, SelectedSdkRootPath);
				return VisualStudioBuildTools.DescribeForOutput() is { } tools ? text + " " + tools : text;
			} catch (Exception ex) {
				return Localized("Build.Sdk.DescribeFailed", "Could not describe the .NET SDK for this build: {0}", ex.Message);
			}
		}

		/// <summary>
		/// The localized template for <paramref name="key"/> filled with <paramref name="args"/>. The
		/// English text is the fallback when the resource service is not running (unit tests, early
		/// startup) or the key is missing; a diagnostic must still say something then.
		/// </summary>
		internal static string Localized(string key, string english, params object[] args)
		{
			string template = null;
			try {
				template = ResourceService.GetString(key);
			} catch (Exception) {
			}
			if (string.IsNullOrEmpty(template))
				template = english;
			if (args.Length == 0)
				return template;
			try {
				return string.Format(template, args);
			} catch (FormatException) {
				// A translation with a broken placeholder must not make the diagnostic vanish.
				return string.Format(english, args);
			}
		}

		/// <summary><see cref="ResolveSdkForTargetFrameworks"/> for a loaded project (its TargetFramework / TargetFrameworks).</summary>
		public static SdkChoice ResolveSdkForProject(IProject project)
			=> ResolveSdkFor(project == null ? Array.Empty<IProject>() : new[] { project }, project?.FileName);

		/// <summary>
		/// The SDK for one <c>dotnet</c> command over a whole solution: one that is new enough for every project, at the version that
		/// the global.json of the solution's folder names.
		/// </summary>
		public static SdkChoice ResolveSdkForSolution(ISolution solution)
			=> ResolveSdkFor(solution?.Projects ?? Enumerable.Empty<IProject>(), solution?.FileName);

		static SdkChoice ResolveSdkFor(IEnumerable<IProject> projects, FileName file)
		{
			var frameworks = new List<string>();
			foreach (var msbuild in projects.OfType<MSBuildBasedProject>()) {
				string single = msbuild.GetEvaluatedProperty("TargetFramework");
				if (!string.IsNullOrWhiteSpace(single))
					frameworks.Add(single);
				string multiple = msbuild.GetEvaluatedProperty("TargetFrameworks");
				if (!string.IsNullOrWhiteSpace(multiple))
					frameworks.AddRange(multiple.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(f => f.Trim()));
			}
			var sdk = ResolveConfiguredSdk(SelectedSdkRootPath);
			if (sdk == null)
				return null;
			var discovered = (IReadOnlyList<DotNetSdkInfo>)new[] { sdk };
			var choice = ResolveSdkForTargetFrameworks(discovered, sdk.RootPath, frameworks);
			// Honour a global.json exact SDK version only inside the already chosen root. It must never
			// make a selected 10.0.200 root switch to a separate 10.0.100 installation.
			string directory = file == null ? null : Path.GetDirectoryName(file.ToString());
			return ApplyGlobalJsonPin(choice, discovered, ReadGlobalJsonSdkVersion(directory));
		}

		/// <summary>
		/// A project whose global.json pins an SDK version the chosen root does not have cannot be built
		/// from that root at all (the dotnet host stops with "A compatible .NET SDK was not found"). Take
		/// the discovered root that has exactly that version instead. Any other choice is kept as it is.
		/// </summary>
		public static SdkChoice ApplyGlobalJsonPin(SdkChoice choice, IReadOnlyList<DotNetSdkInfo> discovered, string pinnedVersion)
		{
			// No supported SDK at all stays that way: a pin must not bring back an SDK the choice refused
			if (choice?.Sdk == null || string.IsNullOrWhiteSpace(pinnedVersion) || discovered == null)
				return choice;
			bool Has(DotNetSdkInfo sdk) => sdk != null && sdk.InstalledSdkVersions.Concat(sdk.PreviewSdkVersions)
				.Any(v => string.Equals(v, pinnedVersion, StringComparison.OrdinalIgnoreCase));
			if (Has(choice?.Sdk)) {
				if (string.Equals(choice.Version, pinnedVersion, StringComparison.OrdinalIgnoreCase))
					return choice;
				return new SdkChoice { Sdk = choice.Sdk, Version = pinnedVersion, IsDefault = choice.IsDefault, PinnedByGlobalJson = true };
			}
			var pinned = discovered.FirstOrDefault(Has);
			return pinned == null ? choice : new SdkChoice { Sdk = pinned, Version = pinnedVersion, PinnedByGlobalJson = true };
		}

		/// <summary>sdk.version of the global.json nearest to <paramref name="directory"/> (the one the dotnet host reads), or null.</summary>
		public static string ReadGlobalJsonSdkVersion(string directory)
		{
			for (var current = directory; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current)) {
				var path = Path.Combine(current, "global.json");
				if (!File.Exists(path))
					continue;
				try {
					using (var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path),
						new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true })) {
						if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
							&& document.RootElement.TryGetProperty("sdk", out var sdk) && sdk.ValueKind == System.Text.Json.JsonValueKind.Object
							&& sdk.TryGetProperty("version", out var version) && version.ValueKind == System.Text.Json.JsonValueKind.String)
							return version.GetString();
					}
				} catch (System.Text.Json.JsonException) {
				} catch (IOException) {
				} catch (UnauthorizedAccessException) {
				}
				return null;
			}
			return null;
		}

		/// <summary>
		/// Builds the same set of environment variables launch.sh sets for this app's own process,
		/// but pointed at the given SDK - so a build/debug/test child process gets a fully
		/// deterministic, self-consistent SDK/MSBuild toolset regardless of what the parent
		/// process itself inherited.
		/// </summary>
		public static IReadOnlyDictionary<string, string> GetEnvironmentVariablesFor(DotNetSdkInfo sdk)
		{
			return GetEnvironmentVariablesFor(sdk, sdk?.HighestSdkVersion);
		}

		/// <summary>Like <see cref="GetEnvironmentVariablesFor(DotNetSdkInfo)"/>, for a specific SDK version folder in that root.</summary>
		public static IReadOnlyDictionary<string, string> GetEnvironmentVariablesFor(DotNetSdkInfo sdk, string sdkVersion)
		{
			var result = new Dictionary<string, string>();
			if (sdk?.RootPath == null || sdkVersion == null)
				return result;

			string sdkVersionDir = Path.Combine(sdk.RootPath, "sdk", sdkVersion);
			result["DOTNET_ROOT"] = sdk.RootPath;
			result["DOTNET_HOST_PATH"] = sdk.DotnetExecutablePath;
			result["MSBuildSDKsPath"] = Path.Combine(sdkVersionDir, "Sdks");
			result["MSBuildExtensionsPath"] = sdkVersionDir;
			// The installed application bundles OpenDevelop.Addin.SdkResolver beside a copy of
			// the .NET resolvers. Prefer that combined folder so external addin projects can use
			// Sdk="OpenDevelop.Addin.Sdk" without fetching a NuGet SDK package.
			var bundledResolvers = Path.Combine(AppContext.BaseDirectory, "SdkResolvers");
			result["MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET"] = Directory.Exists(bundledResolvers)
				? bundledResolvers
				: Path.Combine(sdkVersionDir, "SdkResolvers");
			result["MSBUILD_NUGET_PATH"] = sdkVersionDir;
			return result;
		}
	}
}
