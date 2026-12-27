using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace OpenDevelop.Launchers.Android;

/// <summary>Encrypts with a key that Android keeps and does not give away. Ide/SecretStore.cs keeps the result in files.</summary>
static class Secrets
{
	const string Store = "AndroidKeyStore", Name = "secrets", Algorithm = "AES/GCM/NoPadding";
	const int NonceSize = 12, TagBits = 128;

	/// <returns>Null when the key is not the one that encrypted the data, as after a restored backup.</returns>
	public static byte[]? Convert(byte[] data, bool encrypts)
	{
		try {
			using var cipher = Cipher.GetInstance(Algorithm)!;
			if (encrypts) {
				cipher.Init(CipherMode.EncryptMode, GetKey());
				return [.. cipher.GetIV()!, .. cipher.DoFinal(data)!];
			}
			cipher.Init(CipherMode.DecryptMode, GetKey(), new GCMParameterSpec(TagBits, data, 0, NonceSize));
			return cipher.DoFinal(data, NonceSize, data.Length - NonceSize);
		} catch (Exception ex) when (ex is Java.Lang.Exception or ArgumentException) {
			Console.WriteLine("[secrets] " + ex.Message);
			return null;
		}
	}

	static IKey GetKey()
	{
		var store = KeyStore.GetInstance(Store)!;
		store.Load(null);
		if (store.GetKey(Name, null) is { } key)
			return key;
		var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, Store)!;
		generator.Init(new KeyGenParameterSpec.Builder(Name, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
			.SetBlockModes(KeyProperties.BlockModeGcm)!.SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)!.SetKeySize(256)!.Build());
		return generator.GenerateKey()!;
	}
}
