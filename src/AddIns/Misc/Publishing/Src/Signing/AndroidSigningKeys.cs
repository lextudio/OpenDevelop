#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.Publishing.Signing
{
	/// <summary>A key that the user added. The file stays where it is.</summary>
	/// <param name="HasPasswords">False when the system has no store for secrets, or the user wants to enter them each time.</param>
	public sealed record AndroidSigningKey(string Id, string Alias, string File, DateTimeOffset? Expires, bool HasPasswords)
	{
		public override string ToString() => Alias + " (" + Path.GetFileName(File) + ")";
	}

	public sealed record AndroidKeyPasswords(string Store, string Key);

	/// <summary>What the user set up in Tools &gt; Options &gt; Android Signing. The passwords are in the system's store for secrets, and nowhere else.</summary>
	public static class AndroidSigningKeys
	{
		const string KeysProperty = "AndroidSigning.Keys";

		public static IReadOnlyList<AndroidSigningKey> All {
			get {
				try {
					return JsonSerializer.Deserialize<List<AndroidSigningKey>>(SD.PropertyService.Get(KeysProperty, "[]")) ?? new List<AndroidSigningKey>();
				} catch (JsonException) {
					return Array.Empty<AndroidSigningKey>();
				}
			}
			private set => SD.PropertyService.Set(KeysProperty, JsonSerializer.Serialize(value));
		}

		static string SecretName(string id) => "android-signing:" + id;

		/// <param name="passwords">Null: they are not kept.</param>
		/// <returns>The key; without its passwords when the system's store did not take them.</returns>
		public static AndroidSigningKey Add(string file, AndroidKeyEntry entry, AndroidKeyPasswords? passwords)
		{
			// The same key again replaces its entry, so that projects still find it
			var old = All.FirstOrDefault(key => FileUtility.IsEqualFileName(key.File, file) && key.Alias.Equals(entry.Alias, StringComparison.OrdinalIgnoreCase));
			string id = old?.Id ?? Guid.NewGuid().ToString("N");
			if (passwords == null)
				SystemSecretStore.Current.Delete(SecretName(id));
			var added = new AndroidSigningKey(id, entry.Alias, file, entry.Expires, passwords != null && SystemSecretStore.Current.Write(SecretName(id), JsonSerializer.Serialize(passwords)));
			All = All.Where(key => key.Id != id).Append(added).ToList();
			return added;
		}

		/// <summary>Forgets the key and its passwords. The file stays.</summary>
		public static void Remove(AndroidSigningKey key)
		{
			SystemSecretStore.Current.Delete(SecretName(key.Id));
			All = All.Where(other => other.Id != key.Id).ToList();
		}

		public static AndroidKeyPasswords? ReadPasswords(AndroidSigningKey key)
		{
			try {
				return SystemSecretStore.Current.Read(SecretName(key.Id)) is { } secret ? JsonSerializer.Deserialize<AndroidKeyPasswords>(secret) : null;
			} catch (JsonException) {
				return null;
			}
		}
	}
}
