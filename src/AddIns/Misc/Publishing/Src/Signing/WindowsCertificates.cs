#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ICSharpCode.Publishing.Signing
{
	/// <param name="IsSelfSigned">Good for tests: Windows installs its packages only where the user trusts it.</param>
	public sealed record WindowsCertificate(string Thumbprint, string Name, string Subject, DateTimeOffset Expires, bool IsSelfSigned)
	{
		public bool IsValid => Expires > DateTimeOffset.Now;
	}

	/// <summary>The user's own certificates for code signing. Windows keeps them; nothing here changes which ones Windows trusts.</summary>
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
				.Select(certificate => new WindowsCertificate(certificate.Thumbprint, certificate.GetNameInfo(X509NameType.SimpleName, false), certificate.Subject, new DateTimeOffset(certificate.NotAfter), certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData)))
				.OrderByDescending(certificate => certificate.Expires).ToList();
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

		/// <returns>The thumbprint.</returns>
		/// <exception cref="CryptographicException">Windows did not take it.</exception>
		public static string AddForTests(string publisher)
		{
			using var created = CreateForTests(publisher);
			// Only a key that was imported this way stays after the end of the process
			using var kept = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet);
			using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
			store.Open(OpenFlags.ReadWrite);
			store.Add(kept);
			return kept.Thumbprint;
		}

		/// <summary>The part without the key, for the computers that shall trust it; null when it is gone.</summary>
		public static byte[]? ReadPublicPart(string thumbprint)
		{
			using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
			store.Open(OpenFlags.ReadOnly);
			return store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, false).FirstOrDefault()?.Export(X509ContentType.Cert);
		}
	}
}
