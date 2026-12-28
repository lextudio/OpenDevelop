#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Formats.Asn1;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project.Publishing;

namespace ICSharpCode.Publishing.Signing
{
	/// <summary>A key in a key store.</summary>
	public sealed record AndroidKeyEntry(string Alias, DateTimeOffset? Expires);

	/// <summary>
	/// Makes and reads the files that sign Android apps, without Java: PKCS #12, which Java's keytool makes by default, and for reading also
	/// Java's older format JKS.
	/// </summary>
	public static class AndroidKeyStore
	{
		const string FriendlyName = "1.2.840.113549.1.9.20";
		const uint JksMagic = 0xFEEDFEED;

		/// <summary>keytool takes no shorter ones, and Java's formats disagree about letters beyond ASCII.</summary>
		public static bool IsGoodPassword(string password) => password.Length >= 6 && password.All(c => c is >= ' ' and <= '~');

		/// <summary>A new key in a new store; both have the same password. Google Play wants it to be valid until the end of 2033 at least.</summary>
		public static byte[] Create(string alias, string owner, string password)
		{
			using var key = RSA.Create(4096);
			var name = new X500DistinguishedNameBuilder();
			name.AddCommonName(owner);
			var now = DateTimeOffset.UtcNow;
			using var certificate = new CertificateRequest(name.Build(), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(now.AddDays(-1), now.AddYears(30));

			var encryption = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 10000);
			var id = new Pkcs9LocalKeyId(new byte[] { 1 });
			var keys = new Pkcs12SafeContents();
			var keyBag = keys.AddShroudedKey(key, password, encryption);
			var certificates = new Pkcs12SafeContents();
			var certificateBag = certificates.AddCertificate(certificate);
			foreach (Pkcs12SafeBag bag in new Pkcs12SafeBag[] { keyBag, certificateBag }) {
				bag.Attributes.Add(id);
				bag.Attributes.Add(CreateName(alias));
			}
			var store = new Pkcs12Builder();
			store.AddSafeContentsEncrypted(certificates, password, encryption);
			store.AddSafeContentsUnencrypted(keys);
			store.SealWithMac(password, HashAlgorithmName.SHA256, 10000);
			return store.Encode();
		}

		static Pkcs9AttributeObject CreateName(string alias)
		{
			var writer = new AsnWriter(AsnEncodingRules.DER);
			writer.WriteCharacterString(UniversalTagNumber.BMPString, alias);
			return new Pkcs9AttributeObject(FriendlyName, writer.Encode());
		}

		/// <exception cref="PublishException">The password is wrong, or it is no key store.</exception>
		public static IReadOnlyList<AndroidKeyEntry> Read(byte[] data, string password)
		{
			try {
				var found = data.Length > 32 && BinaryPrimitives.ReadUInt32BigEndian(data) == JksMagic ? ReadJks(data, password) : ReadPkcs12(data, password);
				return found.Count > 0 ? found : throw new PublishException(Text("NoKeyInside"));
			} catch (Exception ex) when (ex is CryptographicException or AsnContentException or ArgumentException or IndexOutOfRangeException or OverflowException) {
				throw new PublishException(Text("NoKeyStore"));
			}
		}

		static string Text(string name) => StringParser.Parse("${res:Publishing.Error." + name + "}");

		static List<AndroidKeyEntry> ReadPkcs12(byte[] data, string password)
		{
			var store = Pkcs12Info.Decode(data, out _);
			if (store.IntegrityMode != Pkcs12IntegrityMode.Password)
				throw new CryptographicException();
			if (!store.VerifyMac(password))
				throw new PublishException(Text("WrongPassword"));
			var bags = new List<Pkcs12SafeBag>();
			foreach (var contents in store.AuthenticatedSafe) {
				if (contents.ConfidentialityMode == Pkcs12ConfidentialityMode.Password)
					contents.Decrypt(password);
				bags.AddRange(contents.GetBags());
			}
			var found = new List<AndroidKeyEntry>();
			foreach (var key in bags.Where(bag => bag is Pkcs12ShroudedKeyBag or Pkcs12KeyBag)) {
				var certificate = bags.OfType<Pkcs12CertBag>().FirstOrDefault(bag => bag.IsX509Certificate && IdOf(bag) is { } id && id == IdOf(key));
				using var read = certificate?.GetCertificate();
				// Java numbers those without a name
				found.Add(new AndroidKeyEntry(NameOf(key) ?? (found.Count + 1).ToString(), read == null ? null : new DateTimeOffset(read.NotAfter)));
			}
			return found;
		}

		static string? IdOf(Pkcs12SafeBag bag) => ValueOf(bag, "1.2.840.113549.1.9.21") is { } id ? Convert.ToHexString(id) : null;

		static string? NameOf(Pkcs12SafeBag bag) => ValueOf(bag, FriendlyName) is { } name ? new AsnReader(name, AsnEncodingRules.BER).ReadCharacterString(UniversalTagNumber.BMPString) : null;

		static byte[]? ValueOf(Pkcs12SafeBag bag, string oid) => bag.Attributes.Cast<CryptographicAttributeObject>().FirstOrDefault(attribute => attribute.Oid.Value == oid) is { Values.Count: > 0 } found ? found.Values[0].RawData : null;

		static List<AndroidKeyEntry> ReadJks(byte[] data, string password)
		{
			// The last 20 bytes are the hash of the password, a fixed text and all before them
			using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
			hash.AppendData(Encoding.BigEndianUnicode.GetBytes(password));
			hash.AppendData("Mighty Aphrodite"u8);
			hash.AppendData(data.AsSpan(0, data.Length - 20));
			if (!hash.GetHashAndReset().AsSpan().SequenceEqual(data.AsSpan(data.Length - 20)))
				throw new PublishException(Text("WrongPassword"));
			int position = 4;
			int version = ReadInt32();
			int count = ReadInt32();
			var found = new List<AndroidKeyEntry>();
			for (int i = 0; i < count; i++) {
				bool isKey = ReadInt32() == 1;
				string alias = ReadText();
				position += 8;
				DateTimeOffset? expires = null;
				if (isKey)
					ReadBytes();
				int certificates = isKey ? ReadInt32() : 1;
				for (int j = 0; j < certificates; j++) {
					if (version == 2)
						ReadText();
					byte[] certificate = ReadBytes();
					if (j == 0) {
						using var read = X509CertificateLoader.LoadCertificate(certificate);
						expires = new DateTimeOffset(read.NotAfter);
					}
				}
				if (isKey)
					found.Add(new AndroidKeyEntry(alias, expires));
			}
			return found;

			int ReadInt32()
			{
				int value = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(position, 4));
				position += 4;
				return value;
			}

			byte[] ReadBytes() => Take(ReadInt32());

			string ReadText()
			{
				int length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position, 2));
				position += 2;
				return Encoding.UTF8.GetString(Take(length));
			}

			byte[] Take(int length)
			{
				byte[] value = data.AsSpan(position, length).ToArray();
				position += length;
				return value;
			}
		}
	}
}
