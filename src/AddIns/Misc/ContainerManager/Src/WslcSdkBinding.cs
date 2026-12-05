using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// <see cref="IWslcSdk"/> over wslcsdk.dll. One session, created on first use and kept for the IDE's lifetime; containers are opened by
	/// name or id for each operation and released straight away. Native calls block, so each runs on the thread pool.
	/// Windows only; written from the header and not yet run against a real WSL (see doc/technotes/container-manager.md).
	/// </summary>
	public sealed class WslcSdkBinding : IWslcSdk, IDisposable
	{
		public const string DefaultSessionName = "opendevelop";

		readonly object gate = new object();
		readonly string storagePath;
		IntPtr session;

		public WslcSdkBinding(string sessionName = DefaultSessionName, string? storagePath = null)
		{
			SessionName = sessionName;
			this.storagePath = storagePath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenDevelop", "wslc");
		}

		public string SessionName { get; }

		public string? Version {
			get {
				return Native(() => {
					Check(WslcNative.WslcGetVersion(out var v));
					return $"{v.Major}.{v.Minor}.{v.Revision}";
				});
			}
		}

		public IReadOnlyList<string> MissingComponents() => Native(() => {
			Check(WslcNative.WslcGetMissingComponents(out var flags));
			var list = new List<string>();
			if ((flags & 1) != 0) list.Add("Virtual Machine Platform");
			if ((flags & 2) != 0) list.Add("WSL package");
			if ((flags & 4) != 0) list.Add("SDK update");
			return (IReadOnlyList<string>)list;
		});

		public Task StartAsync(string nameOrId, CancellationToken ct) => OnContainer(nameOrId, c => {
			Check(WslcNative.WslcStartContainer(c, 0, out var err), err);
			return "";
		});

		public Task StopAsync(string nameOrId, bool kill, CancellationToken ct) => OnContainer(nameOrId, c => {
			Check(WslcNative.WslcStopContainer(c, kill ? WslcNative.SignalKill : WslcNative.SignalTerm, kill ? 5u : 10u, out var err), err);
			return "";
		});

		public Task DeleteAsync(string nameOrId, CancellationToken ct) => OnContainer(nameOrId, c => {
			Check(WslcNative.WslcDeleteContainer(c, 0, out var err), err);
			return "";
		});

		public Task<string> InspectAsync(string nameOrId, CancellationToken ct) => OnContainer(nameOrId, c => {
			Check(WslcNative.WslcInspectContainer(c, out var data));
			try {
				return Marshal.PtrToStringUTF8(data) ?? "";
			} finally {
				Marshal.FreeCoTaskMem(data);
			}
		});

		public Task<string> RunAsync(RunOptions options, CancellationToken ct) => Task.Run(() => Native(() => {
			if (string.IsNullOrWhiteSpace(options.Image))
				throw new ContainerOperationException("An image is required.");
			var s = EnsureSession();
			Check(WslcNative.WslcInitContainerSettings(options.Image, out var settings));
			if (!string.IsNullOrWhiteSpace(options.Name))
				Check(WslcNative.WslcSetContainerSettingsName(ref settings, options.Name!));
			Check(WslcNative.WslcSetContainerSettingsNetworkingMode(ref settings, WslcNative.NetworkingModeBridged));

			using var strings = new NativeStrings();
			var ports = options.Ports.Select(ParsePort).ToArray();
			if (ports.Length > 0)
				Check(WslcNative.WslcSetContainerSettingsPortMappings(ref settings, ports, (uint)ports.Length));
			var volumes = options.Volumes.Select(v => ToNative(ParseVolume(v), strings)).ToArray();
			if (volumes.Length > 0)
				Check(WslcNative.WslcSetContainerSettingsVolumes(ref settings, volumes, (uint)volumes.Length));

			var process = default(WslcNative.ProcessSettings);
			var hasProcess = options.Command.Count > 0 || options.Environment.Count > 0;
			if (hasProcess) {
				Check(WslcNative.WslcInitProcessSettings(out process));
				if (options.Command.Count > 0)
					Check(WslcNative.WslcSetProcessSettingsCmdLine(ref process, strings.Utf8Array(options.Command), (UIntPtr)options.Command.Count));
				if (options.Environment.Count > 0)
					Check(WslcNative.WslcSetProcessSettingsEnvVariables(ref process, strings.Utf8Array(options.Environment), (UIntPtr)options.Environment.Count));
				Check(WslcNative.WslcSetContainerSettingsInitProcess(ref settings, ref process));
			}

			Check(WslcNative.WslcCreateContainer(s, ref settings, out var container, out var err), err);
			try {
				Check(WslcNative.WslcStartContainer(container, 0, out var startErr), startErr);
				var id = new byte[WslcNative.ContainerIdBufferSize];
				Check(WslcNative.WslcGetContainerID(container, id));
				return System.Text.Encoding.ASCII.GetString(id).TrimEnd('\0');
			} finally {
				WslcNative.WslcReleaseContainer(container);
			}
		}), ct);

		public Task PullImageAsync(string reference, CancellationToken ct) => Task.Run(() => Native(() => {
			using var strings = new NativeStrings();
			var options = new WslcNative.PullImageOptions { Uri = strings.Utf8(reference) };
			Check(WslcNative.WslcPullSessionImage(EnsureSession(), ref options, out var err), err);
			return "";
		}), ct);

		public Task DeleteImageAsync(string nameOrId, CancellationToken ct) => Task.Run(() => Native(() => {
			Check(WslcNative.WslcDeleteSessionImage(EnsureSession(), nameOrId, out var err), err);
			return "";
		}), ct);

		public Task<IReadOnlyList<ImageInfo>> ListImagesAsync(CancellationToken ct) => Task.Run(() => Native(() => {
			Check(WslcNative.WslcListSessionImages(EnsureSession(), out var images, out var count));
			try {
				var list = new List<ImageInfo>();
				for (var i = 0; i < count; i++) {
					var item = IntPtr.Add(images, i * WslcNative.ImageInfoSize);
					var sha = new byte[32];
					Marshal.Copy(IntPtr.Add(item, 256), sha, 0, 32);
					list.Add(new ImageInfo(Marshal.PtrToStringUTF8(item) ?? "", "sha256:" + Convert.ToHexString(sha).ToLowerInvariant(),
						Marshal.ReadInt64(item, WslcNative.ImageInfoSizeOffset)));
				}
				return (IReadOnlyList<ImageInfo>)list;
			} finally {
				Marshal.FreeCoTaskMem(images);
			}
		}), ct);

		public void Dispose()
		{
			lock (gate) {
				if (session != IntPtr.Zero) {
					WslcNative.WslcReleaseSession(session);
					session = IntPtr.Zero;
				}
			}
		}

		// ---- helpers --------------------------------------------------------------------------------------

		IntPtr EnsureSession()
		{
			lock (gate) {
				if (session != IntPtr.Zero)
					return session;
				Directory.CreateDirectory(storagePath);
				Check(WslcNative.WslcInitSessionSettings(SessionName, storagePath, out var settings));
				Check(WslcNative.WslcCreateSession(ref settings, out var created, out var err), err);
				return session = created;
			}
		}

		Task<T> OnContainer<T>(string nameOrId, Func<IntPtr, T> action) => Task.Run(() => Native(() => {
			Check(WslcNative.WslcOpenContainer(EnsureSession(), nameOrId, out var container, out var err), err);
			try {
				return action(container);
			} finally {
				WslcNative.WslcReleaseContainer(container);
			}
		}));

		/// <summary>A missing or mismatched native library becomes the pad's normal error instead of a crash.</summary>
		static T Native<T>(Func<T> call)
		{
			try {
				return call();
			} catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) {
				throw new ContainerOperationException("The WSL Containers SDK (wslcsdk.dll) could not be loaded: " + ex.Message);
			}
		}

		// The error message the SDK allocates is not documented as freeable; it is read and left alone (a small leak on failure paths).
		static void Check(int hr, IntPtr errorMessage = default)
		{
			if (hr >= 0)
				return;
			var text = errorMessage != IntPtr.Zero ? Marshal.PtrToStringUni(errorMessage) : null;
			throw new ContainerOperationException(string.IsNullOrWhiteSpace(text) ? $"WSL containers call failed (HRESULT 0x{hr:X8})." : $"{text.Trim()} (HRESULT 0x{hr:X8})");
		}

		/// <summary>Parsed form of a port spec, for tests and diagnostics: host port, container port, protocol (0 TCP, 1 UDP).</summary>
		public static (int Host, int Container, int Protocol) ParsePortSpec(string spec)
		{
			var p = ParsePort(spec);
			return (p.WindowsPort, p.ContainerPort, p.Protocol);
		}

		/// <summary>Parsed form of a volume spec, for tests and diagnostics: host path, container path, read-only flag (0/1).</summary>
		public static (string HostPath, string ContainerPath, int ReadOnly) ParseVolumeSpec(string spec)
		{
			var v = ParseVolume(spec);
			return (v.HostPath, v.ContainerPath, v.ReadOnly ? 1 : 0);
		}

		/// <summary>"8080:80" or "8080:80/udp".</summary>
		internal static WslcNative.PortMapping ParsePort(string spec)
		{
			var protocol = 0;
			var text = spec;
			var slash = text.IndexOf('/');
			if (slash >= 0) {
				protocol = text[(slash + 1)..].Equals("udp", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
				text = text[..slash];
			}
			var parts = text.Split(':');
			if (parts.Length != 2 || !ushort.TryParse(parts[0], out var host) || !ushort.TryParse(parts[1], out var container))
				throw new ContainerOperationException($"'{spec}' is not a port mapping like 8080:80.");
			return new WslcNative.PortMapping { WindowsPort = host, ContainerPort = container, Protocol = protocol };
		}

		/// <summary>"C:\data:/data" or "C:\data:/data:ro"; the container path is the part after the last colon (before an optional ro/rw).</summary>
		internal static VolumeSpec ParseVolume(string spec)
		{
			var text = spec;
			var readOnly = false;
			if (text.EndsWith(":ro", StringComparison.OrdinalIgnoreCase)) { readOnly = true; text = text[..^3]; }
			else if (text.EndsWith(":rw", StringComparison.OrdinalIgnoreCase)) text = text[..^3];
			var split = text.LastIndexOf(':');
			if (split <= 0 || split == text.Length - 1 || !text[(split + 1)..].StartsWith('/'))
				throw new ContainerOperationException($"'{spec}' is not a volume like C:\\data:/data.");
			return new VolumeSpec(text[..split], text[(split + 1)..], readOnly);
		}

		internal sealed record VolumeSpec(string HostPath, string ContainerPath, bool ReadOnly);

		static WslcNative.Volume ToNative(VolumeSpec spec, NativeStrings strings) => new WslcNative.Volume {
			WindowsPath = strings.Utf16(spec.HostPath),
			ContainerPath = strings.Utf8(spec.ContainerPath),
			ReadOnly = spec.ReadOnly ? 1 : 0
		};

		/// <summary>Unmanaged strings for one native call; everything is freed on dispose.</summary>
		sealed class NativeStrings : IDisposable
		{
			readonly List<IntPtr> allocations = new List<IntPtr>();

			public IntPtr Utf8(string text) => Track(Marshal.StringToCoTaskMemUTF8(text));
			public IntPtr Utf16(string text) => Track(Marshal.StringToCoTaskMemUni(text));
			public IntPtr[] Utf8Array(IEnumerable<string> items) => items.Select(Utf8).ToArray();

			IntPtr Track(IntPtr p) { allocations.Add(p); return p; }

			public void Dispose()
			{
				foreach (var p in allocations)
					Marshal.FreeCoTaskMem(p);
				allocations.Clear();
			}
		}
	}
}
