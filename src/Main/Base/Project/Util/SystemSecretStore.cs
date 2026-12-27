#nullable enable
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop;

/// <summary>
/// The Credential Manager of Windows, the keychain of macOS and iPadOS, or on Linux the keyring of the desktop through its program
/// secret-tool. Elsewhere, and on a Linux without that program, there is no store.
/// </summary>
public sealed class SystemSecretStore : ISecretStore
{
	const string Service = "OpenDevelop";

	public static SystemSecretStore Instance { get; } = new();

	SystemSecretStore() { }

	/// <summary>The registered store, or <see cref="Instance"/>.</summary>
	public static ISecretStore Current => SD.GetService<ISecretStore>() ?? Instance;

	public string? Read(string name) => Try(() => {
		if (OperatingSystem.IsWindows())
			return CredentialManager.Read(TargetOf(name));
		if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS())
			return Keychain.Read(Service, name);
		return OperatingSystem.IsLinux() && RunSecretTool(null, "lookup", "service", Service, "account", name) is (0, { Length: > 0 } secret) ? secret : null;
	}, null);

	public bool Write(string name, string secret) => Try(() => {
		if (OperatingSystem.IsWindows())
			return CredentialManager.Write(TargetOf(name), secret);
		if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS())
			return Keychain.Write(Service, name, secret);
		return OperatingSystem.IsLinux() && RunSecretTool(secret, "store", "--label", Service + " " + name, "service", Service, "account", name).ExitCode == 0;
	}, false);

	public void Delete(string name) => Try(() => {
		if (OperatingSystem.IsWindows())
			CredentialManager.Delete(TargetOf(name));
		else if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS())
			Keychain.Delete(Service, name);
		else if (OperatingSystem.IsLinux())
			RunSecretTool(null, "clear", "service", Service, "account", name);
		return true;
	}, false);

	static string TargetOf(string name) => Service + ":" + name;

	static T Try<T>(Func<T> action, T otherwise)
	{
		try {
			return action();
		} catch (Exception ex) when (ex is Win32Exception or DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or PlatformNotSupportedException) {
			LoggingService.Warn("The store for secrets of this system cannot be used: " + ex.Message);
			return otherwise;
		}
	}

	/// <summary>The secret goes through a pipe: the arguments of a program can be read by others.</summary>
	static (int ExitCode, string Output) RunSecretTool(string? input, params string[] arguments)
	{
		using var process = Process.Start(new ProcessStartInfo(FindSecretTool() ?? throw new InvalidOperationException("secret-tool is not installed."), arguments) {
			UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
		}) ?? throw new InvalidOperationException("secret-tool did not start.");
		process.ErrorDataReceived += (_, _) => { };
		process.BeginErrorReadLine();
		if (input != null)
			process.StandardInput.Write(input);
		process.StandardInput.Close();
		string output = process.StandardOutput.ReadToEnd();
		process.WaitForExit();
		return (process.ExitCode, output);
	}

	/// <summary>
	/// By its full path: .NET looks for a bare name in the current folder before the PATH, and that can be a repository that the user does
	/// not trust. So a relative folder of the PATH does not count either.
	/// </summary>
	static string? FindSecretTool() => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
		.Where(Path.IsPathFullyQualified).Select(folder => Path.Combine(folder, "secret-tool")).FirstOrDefault(File.Exists);

	static class CredentialManager
	{
		const int Generic = 1; // CRED_TYPE_GENERIC
		const int LocalMachine = 2; // CRED_PERSIST_LOCAL_MACHINE: of this user, kept after logging off

		[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
		struct Credential
		{
			public int Flags;
			public int Type;
			public string TargetName;
			public string? Comment;
			public long LastWritten;
			public int BlobSize;
			public IntPtr Blob;
			public int Persist;
			public int AttributeCount;
			public IntPtr Attributes;
			public string? TargetAlias;
			public string? UserName;
		}

		public static string? Read(string target)
		{
			if (!CredRead(target, Generic, 0, out IntPtr found))
				return null;
			try {
				var credential = Marshal.PtrToStructure<Credential>(found);
				var bytes = new byte[credential.BlobSize];
				if (bytes.Length > 0)
					Marshal.Copy(credential.Blob, bytes, 0, bytes.Length);
				return Encoding.UTF8.GetString(bytes);
			} finally {
				CredFree(found);
			}
		}

		public static bool Write(string target, string secret)
		{
			byte[] bytes = Encoding.UTF8.GetBytes(secret);
			IntPtr blob = Marshal.AllocHGlobal(bytes.Length + 1);
			try {
				Marshal.Copy(bytes, 0, blob, bytes.Length);
				var credential = new Credential { Type = Generic, TargetName = target, UserName = Environment.UserName, Blob = blob, BlobSize = bytes.Length, Persist = LocalMachine };
				return CredWrite(ref credential, 0);
			} finally {
				Marshal.FreeHGlobal(blob);
			}
		}

		public static void Delete(string target) => CredDelete(target, Generic, 0);

		[DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

		[DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern bool CredWrite(ref Credential credential, int flags);

		[DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
		static extern bool CredDelete(string target, int type, int flags);

		[DllImport("advapi32.dll")]
		static extern void CredFree(IntPtr credential);
	}

	/// <summary>A generic password of the keychain, by the functions that macOS and iPadOS share.</summary>
	static class Keychain
	{
		const string Security = "/System/Library/Frameworks/Security.framework/Security";
		const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
		const int Success = 0, NotFound = -25300;
		const uint Utf8 = 0x08000100;

		public static string? Read(string service, string account)
		{
			using var query = new Query(service, account);
			query.Add("kSecReturnData", Constant(CoreFoundation, "kCFBooleanTrue"));
			query.Add("kSecMatchLimit", Constant(Security, "kSecMatchLimitOne"));
			if (SecItemCopyMatching(query.Handle, out IntPtr data) != Success || data == IntPtr.Zero)
				return null;
			try {
				var bytes = new byte[(int)CFDataGetLength(data)];
				if (bytes.Length > 0)
					Marshal.Copy(CFDataGetBytePtr(data), bytes, 0, bytes.Length);
				return Encoding.UTF8.GetString(bytes);
			} finally {
				CFRelease(data);
			}
		}

		public static bool Write(string service, string account, string secret)
		{
			byte[] bytes = Encoding.UTF8.GetBytes(secret);
			using var query = new Query(service, account);
			using var change = new Query();
			change.AddOwned("kSecValueData", CFDataCreate(IntPtr.Zero, bytes, bytes.Length));
			int status = SecItemUpdate(query.Handle, change.Handle);
			if (status == NotFound) {
				query.AddOwned("kSecValueData", CFDataCreate(IntPtr.Zero, bytes, bytes.Length));
				status = SecItemAdd(query.Handle, IntPtr.Zero);
			}
			return status == Success;
		}

		public static void Delete(string service, string account)
		{
			using var query = new Query(service, account);
			SecItemDelete(query.Handle);
		}

		sealed class Query : IDisposable
		{
			public IntPtr Handle { get; } = CFDictionaryCreateMutable(IntPtr.Zero, 0,
				Address(CoreFoundation, "kCFTypeDictionaryKeyCallBacks"), Address(CoreFoundation, "kCFTypeDictionaryValueCallBacks"));

			public Query() { }

			public Query(string service, string account)
			{
				Add("kSecClass", Constant(Security, "kSecClassGenericPassword"));
				AddOwned("kSecAttrService", CFStringCreateWithCString(IntPtr.Zero, service, Utf8));
				AddOwned("kSecAttrAccount", CFStringCreateWithCString(IntPtr.Zero, account, Utf8));
			}

			public void Add(string key, IntPtr value) => CFDictionarySetValue(Handle, Constant(Security, key), value);

			/// <summary>The dictionary keeps the value alive from here on.</summary>
			public void AddOwned(string key, IntPtr value)
			{
				Add(key, value);
				CFRelease(value);
			}

			public void Dispose() => CFRelease(Handle);
		}

		static IntPtr Address(string library, string name) => NativeLibrary.GetExport(NativeLibrary.Load(library), name);

		static IntPtr Constant(string library, string name) => Marshal.ReadIntPtr(Address(library, name));

		[DllImport(Security)]
		static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);

		[DllImport(Security)]
		static extern int SecItemAdd(IntPtr attributes, IntPtr result);

		[DllImport(Security)]
		static extern int SecItemUpdate(IntPtr query, IntPtr attributes);

		[DllImport(Security)]
		static extern int SecItemDelete(IntPtr query);

		[DllImport(CoreFoundation)]
		static extern IntPtr CFDictionaryCreateMutable(IntPtr allocator, nint capacity, IntPtr keyCallBacks, IntPtr valueCallBacks);

		[DllImport(CoreFoundation)]
		static extern void CFDictionarySetValue(IntPtr dictionary, IntPtr key, IntPtr value);

		[DllImport(CoreFoundation)]
		static extern IntPtr CFStringCreateWithCString(IntPtr allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);

		[DllImport(CoreFoundation)]
		static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);

		[DllImport(CoreFoundation)]
		static extern nint CFDataGetLength(IntPtr data);

		[DllImport(CoreFoundation)]
		static extern IntPtr CFDataGetBytePtr(IntPtr data);

		[DllImport(CoreFoundation)]
		static extern void CFRelease(IntPtr value);
	}
}
