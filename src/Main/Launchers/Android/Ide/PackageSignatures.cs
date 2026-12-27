using System.IO;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>
/// The signatures of NuGet packages on Android. NuGet takes the certificates of the .NET SDK (trustedroots) on Linux and macOS only, and Android's own
/// ones do not have those that sign code. And .NET on Android reports a chain with an expired certificate as one without a root, which NuGet refuses,
/// although the time stamp proves that the package was signed before.
/// </summary>
public static class PackageSignatures
{
	const BindingFlags Members = BindingFlags.Static | BindingFlags.NonPublic;

	/// <summary>Prepares NuGet in this process as soon as it is loaded.</summary>
	/// <param name="files">The folder of the unpacked files.</param>
	public static void Prepare(string files)
	{
		string sdks = Path.Combine(files, "dotnet", "sdk");
		if (!Directory.Exists(sdks) || Directory.GetDirectories(sdks).Select(sdk => Path.Combine(sdk, "trustedroots")).FirstOrDefault(Directory.Exists) is not { } roots)
			return;
		AppDomain.CurrentDomain.AssemblyLoad += (_, e) => {
			if (e.LoadedAssembly.GetName().Name == "NuGet.Packaging")
				TryPrepare(e.LoadedAssembly, roots);
		};
		foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
			if (assembly.GetName().Name == "NuGet.Packaging")
				TryPrepare(assembly, roots);
	}

	static void TryPrepare(Assembly packaging, string roots)
	{
		try {
			const string space = "NuGet.Packaging.Signing.";
			Type store = packaging.GetType(space + "X509TrustStore", throwOnError: true)!, purpose = packaging.GetType(space + "X509StorePurpose", throwOnError: true)!;
			var create = packaging.GetType(space + "FallbackCertificateBundleX509ChainFactory", throwOnError: true)!.GetMethod("TryCreate", Members)!;
			foreach (var (name, file) in new[] { ("CodeSigning", "codesignctl.pem"), ("Timestamping", "timestampctl.pem") }) {
				object?[] arguments = [Enum.Parse(purpose, name), Path.Combine(roots, file), null];
				if (create.Invoke(null, arguments) is not true)
					throw new FileNotFoundException(Path.Combine(roots, file));
				store.GetMethod($"Set{name}X509ChainFactory", Members)!.Invoke(null, [Wrap(packaging.GetType(space + "IX509ChainFactory", throwOnError: true)!, arguments[2]!)]);
			}
		} catch (Exception ex) {
			// NuGet then refuses signed packages, unless the user turns its check off.
			IdeStart.Log("NuGet's signature check is not prepared: " + ex);
		}
	}

	static object Wrap(Type type, object inner)
	{
		object proxy = DispatchProxy.Create(type, typeof(Proxy));
		((Proxy)proxy).Inner = inner;
		return proxy;
	}

	/// <summary>NuGet's factory of chains (IX509ChainFactory) or its chain (IX509Chain). Both are internal.</summary>
	public class Proxy : DispatchProxy
	{
		X509ChainStatus[]? status;

		internal object Inner { get; set; } = null!;

		protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method!.Name switch {
			"Create" => Wrap(method.ReturnType, InvokeInner(method, arguments)!),
			"Build" => Build(method, (X509Certificate2)arguments![0]!),
			"get_ChainStatus" when status != null => status,
			_ => InvokeInner(method, arguments)
		};

		object? InvokeInner(MethodInfo method, object?[]? arguments) => method.Invoke(Inner, BindingFlags.DoNotWrapExceptions, null, arguments, null);

		/// <summary>A chain that lacks its root now, but had it before one of its certificates expired, is an expired one, as on other systems.</summary>
		bool Build(MethodInfo method, X509Certificate2 certificate)
		{
			bool BuildInner() => (bool)InvokeInner(method, [certificate])!;
			var chain = (X509Chain)method.DeclaringType!.GetProperty("PrivateReference")!.GetValue(Inner)!;
			bool HasNoRoot() => chain.ChainStatus.Any(item => item.Status.HasFlag(X509ChainStatusFlags.PartialChain));

			status = null;
			bool isValid = BuildInner();
			if (isValid || !HasNoRoot())
				return isValid;
			var policy = chain.ChainPolicy;
			bool isNow = policy.VerificationTimeIgnored;
			DateTime time = isNow ? DateTime.Now : policy.VerificationTime;
			foreach (DateTime end in policy.ExtraStore.Append(certificate).Select(item => item.NotAfter).Where(end => end < time).Distinct().OrderDescending()) {
				policy.VerificationTime = end.AddSeconds(-1);
				isValid = BuildInner();
				if (HasNoRoot())
					continue;
				status = [.. chain.ChainStatus, new() { Status = X509ChainStatusFlags.NotTimeValid, StatusInformation = $"A certificate of the chain expired on {end:d}." }];
				return isValid && policy.VerificationFlags.HasFlag(X509VerificationFlags.IgnoreNotTimeValid);
			}
			policy.VerificationTime = time;
			policy.VerificationTimeIgnored = isNow;
			return BuildInner();
		}
	}
}
