#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project.Publishing;

namespace ICSharpCode.Publishing.Signing
{
	/// <param name="IsSelfSigned">Good for tests: Windows installs its packages only where the user trusts it.</param>
	/// <param name="File">With the key, for one made here; null when Windows keeps it.</param>
	public sealed record WindowsCertificate(string Thumbprint, string Name, string Subject, DateTimeOffset Expires, bool IsSelfSigned, string? File)
	{
		public bool IsValid => Expires > DateTimeOffset.Now;
	}

	/// <summary>The user's own certificates for code signing: those that Windows keeps, and the ones for tests that were made here. Nothing here changes which ones Windows trusts.</summary>
	public static class WindowsCertificates
	{
		const string CodeSigning = "1.3.6.1.5.5.7.3.3";

		public static IReadOnlyList<WindowsCertificate> Find()
		{
			if (!OperatingSystem.IsWindows())
				return Array.Empty<WindowsCertificate>();
			using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
			store.Open(OpenFlags.ReadOnly);
			return store.Certificates.Where(certificate => certificate.HasPrivateKey && certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(usage => usage.EnhancedKeyUsages[CodeSigning] != null))
				.Select(certificate => Describe(certificate, null)).Concat(FindInFiles(Folder))
				.OrderByDescending(certificate => certificate.Expires).ToList();
		}

		static WindowsCertificate Describe(X509Certificate2 certificate, string? file) => new(certificate.Thumbprint, certificate.GetNameInfo(X509NameType.SimpleName, false), certificate.Subject, new DateTimeOffset(certificate.NotAfter),
			certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData), file);

		static string Folder => Path.Combine(PropertyService.ConfigDirectory, "windows-signing");

		static string SecretName(string thumbprint) => "windows-signing:" + thumbprint;

		/// <summary>The part without the key lies beside each file, so that the list needs no password.</summary>
		public static IEnumerable<WindowsCertificate> FindInFiles(string folder)
		{
			foreach (string file in Directory.Exists(folder) ? Directory.GetFiles(folder, "*.pfx") : Array.Empty<string>()) {
				WindowsCertificate found;
				try {
					using var certificate = X509CertificateLoader.LoadCertificateFromFile(Path.ChangeExtension(file, ".cer"));
					found = Describe(certificate, file);
				} catch (Exception ex) when (ex is CryptographicException or IOException) {
					continue; // it was half deleted by hand
				}
				yield return found;
			}
		}

		/// <summary>A certificate for tests, valid for a year.</summary>
		public static X509Certificate2 CreateForTests(string publisher)
		{
			using var key = RSA.Create(3072);
			var name = new X500DistinguishedNameBuilder();
			name.AddCommonName(publisher);
			var request = new CertificateRequest(name.Build(), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
			request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
			request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(CodeSigning) }, false));
			request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
			return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
		}

		/// <summary>In a file and not in the store of Windows: the software of a signing token watches that and takes new keys over, which then need the token's PIN.</summary>
		/// <returns>The thumbprint.</returns>
		public static string AddForTests(string publisher) => AddForTests(publisher, Folder, SystemSecretStore.Current);

		public static string AddForTests(string publisher, string folder, ISecretStore secrets)
		{
			using var created = CreateForTests(publisher);
			string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
			if (!secrets.Write(SecretName(created.Thumbprint), password))
				throw new PublishException(StringParser.Parse("${res:Publishing.Key.NoStore}"));
			string file = Path.Combine(Directory.CreateDirectory(folder).FullName, created.Thumbprint + ".pfx");
			File.WriteAllBytes(Path.ChangeExtension(file, ".cer"), created.Export(X509ContentType.Cert));
			File.WriteAllBytes(file, created.Export(X509ContentType.Pfx, password));
			return created.Thumbprint;
		}

		public static string? ReadPassword(WindowsCertificate certificate) => SystemSecretStore.Current.Read(SecretName(certificate.Thumbprint));

		/// <summary>Only for one made here.</summary>
		public static void Delete(WindowsCertificate certificate)
		{
			File.Delete(certificate.File!);
			File.Delete(Path.ChangeExtension(certificate.File!, ".cer"));
			SystemSecretStore.Current.Delete(SecretName(certificate.Thumbprint));
		}

		/// <summary>The part without the key, for the computers that shall trust it; null when it is gone.</summary>
		public static byte[]? ReadPublicPart(WindowsCertificate certificate)
		{
			if (certificate.File != null)
				return File.ReadAllBytes(Path.ChangeExtension(certificate.File, ".cer"));
			using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
			store.Open(OpenFlags.ReadOnly);
			return store.Certificates.Find(X509FindType.FindByThumbprint, certificate.Thumbprint, false).FirstOrDefault()?.Export(X509ContentType.Cert);
		}
	}
}
