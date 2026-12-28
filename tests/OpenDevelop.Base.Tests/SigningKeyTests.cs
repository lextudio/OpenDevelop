using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using ICSharpCode.Publishing.Signing;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project.Publishing;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class SigningKeyTests
{
	[Fact]
	public void ANewAndroidKeyIsReadWithItsPasswordOnly()
	{
		byte[] store = AndroidKeyStore.Create("release", "Example, Inc.", "secret 1");
		var entry = Assert.Single(AndroidKeyStore.Read(store, "secret 1"));
		Assert.Equal("release", entry.Alias);
		Assert.True(entry.Expires > new DateTimeOffset(2033, 10, 23, 0, 0, 0, TimeSpan.Zero));
		Assert.Throws<PublishException>(() => AndroidKeyStore.Read(store, "secret 2"));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(10)]
	[InlineData(4000)]
	public void AnotherFileIsNoKeyStore(int length) => Assert.Throws<PublishException>(() => AndroidKeyStore.Read(new byte[length], "secret"));

	[Theory]
	[InlineData("abcdef", true)]
	[InlineData("abcde", false)]
	[InlineData("p\u00e4ssword", false)]
	public void APasswordWorksInJavaToo(string password, bool isGood) => Assert.Equal(isGood, AndroidKeyStore.IsGoodPassword(password));

	[Fact]
	public void ACertificateForTestsIsForCodeSigning()
	{
		using var certificate = WindowsCertificates.CreateForTests("Example, Inc.");
		Assert.Equal("Example, Inc.", certificate.GetNameInfo(X509NameType.SimpleName, false));
		Assert.True(certificate.HasPrivateKey);
		Assert.NotNull(certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single().EnhancedKeyUsages["1.3.6.1.5.5.7.3.3"]);
		Assert.False(certificate.Extensions.OfType<X509BasicConstraintsExtension>().Single().CertificateAuthority);
	}

	[Fact]
	public void ACertificateForTestsIsKeptInAFile()
	{
		var folder = Directory.CreateTempSubdirectory("opendevelop-test-");
		try {
			var secrets = new Secrets();
			string thumbprint = WindowsCertificates.AddForTests("Example, Inc.", folder.FullName, secrets);
			var found = Assert.Single(WindowsCertificates.FindInFiles(folder.FullName));
			Assert.Equal((thumbprint, "Example, Inc.", true), (found.Thumbprint, found.Name, found.IsSelfSigned));
			// Signing gets both: the file and its password
			using (var opened = X509CertificateLoader.LoadPkcs12FromFile(found.File!, Assert.Single(secrets.Kept).Value, X509KeyStorageFlags.Exportable))
				Assert.True(opened.HasPrivateKey);
			using (var known = X509CertificateLoader.LoadCertificate(WindowsCertificates.ReadPublicPart(found)!))
				Assert.False(known.HasPrivateKey);

			secrets.Takes = false;
			Assert.Throws<PublishException>(() => WindowsCertificates.AddForTests("Other", folder.FullName, secrets));
			Assert.Single(WindowsCertificates.FindInFiles(folder.FullName));
		} finally {
			folder.Delete(true);
		}
	}

	sealed class Secrets : ISecretStore
	{
		public Dictionary<string, string> Kept { get; } = new();
		public bool Takes { get; set; } = true;
		public string? Read(string name) => Kept.GetValueOrDefault(name);
		public bool Write(string name, string secret) => Takes && Kept.TryAdd(name, secret);
		public void Delete(string name) => Kept.Remove(name);
	}

	/// <summary>With OD_TEST_KEYTOOL, the path of Java's keytool, both read each other's files.</summary>
	[Fact]
	public void JavaAgrees()
	{
		if (Environment.GetEnvironmentVariable("OD_TEST_KEYTOOL") is not { } keytool)
			return;
		var work = Directory.CreateTempSubdirectory("opendevelop-test-");
		try {
			string ours = Path.Combine(work.FullName, "ours.keystore");
			File.WriteAllBytes(ours, AndroidKeyStore.Create("release", "Example", "secret1"));
			if (Environment.GetEnvironmentVariable("OD_TEST_KEYSTORE") is { } copy)
				File.Copy(ours, copy, true);
			// -certreq uses the private key
			string request = Run("-certreq", "-keystore", ours, "-alias", "release", "-storepass", "secret1", "-keypass", "secret1");
			Assert.Contains("BEGIN NEW CERTIFICATE REQUEST", request);
			foreach (string type in new[] { "JKS", "PKCS12" }) {
				string java = Path.Combine(work.FullName, type);
				foreach (string alias in new[] { "first", "second" })
					Run("-genkeypair", "-keystore", java, "-storetype", type, "-alias", alias, "-storepass", "secret1", "-keypass", "secret1", "-dname", "CN=Example", "-keyalg", "RSA", "-keysize", "2048", "-validity", "10000");
				var entries = AndroidKeyStore.Read(File.ReadAllBytes(java), "secret1");
				Assert.Equal(new[] { "first", "second" }, entries.Select(entry => entry.Alias).Order());
				Assert.All(entries, entry => Assert.True(entry.Expires > DateTimeOffset.Now.AddYears(20)));
				Assert.Throws<PublishException>(() => AndroidKeyStore.Read(File.ReadAllBytes(java), "secret2"));
			}
		} finally {
			work.Delete(true);
		}

		string Run(params string[] arguments)
		{
			using var process = Process.Start(new ProcessStartInfo(keytool, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
			var errors = process.StandardError.ReadToEndAsync();
			string output = process.StandardOutput.ReadToEnd();
			process.WaitForExit();
			Assert.True(process.ExitCode == 0, output + errors.Result);
			return output;
		}
	}
}
