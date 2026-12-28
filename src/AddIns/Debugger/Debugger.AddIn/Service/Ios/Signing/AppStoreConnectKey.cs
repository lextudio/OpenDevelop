#nullable enable
using System;
using System.Buffers.Text;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>A team key of App Store Connect, which stands for a sign-in of the team.</summary>
	/// <param name="Pem">The text of the file that Apple lets the user download once.</param>
	public sealed record AppStoreConnectKey(string KeyId, string IssuerId, string Pem)
	{
		static readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };

		// The record's own text would show the key
		public override string ToString() => "App Store Connect key";

		/// <summary>The key's id in the name that Apple gives the file; null when it was renamed.</summary>
		public static string? KeyIdOf(string fileName) => Regex.Match(System.IO.Path.GetFileName(fileName), @"^AuthKey_([A-Z0-9]{10})\b.*\.p8$") is { Success: true } match ? match.Groups[1].Value : null;

		public static bool IsKeyId(string text) => Regex.IsMatch(text, "^[A-Z0-9]{10}$");

		public static bool IsKeyFile(string pem)
		{
			try {
				using var key = ECDsa.Create();
				key.ImportFromPem(pem);
				return key.KeySize == 256;
			} catch (Exception ex) when (ex is ArgumentException or CryptographicException) {
				return false;
			}
		}

		public string CreateToken(DateTimeOffset now)
		{
			string text = Encode(new { alg = "ES256", kid = KeyId, typ = "JWT" }) + "."
				+ Encode(new { iss = IssuerId, iat = now.ToUnixTimeSeconds(), exp = now.AddMinutes(5).ToUnixTimeSeconds(), aud = "appstoreconnect-v1" });
			using var key = ECDsa.Create();
			key.ImportFromPem(Pem);
			return text + "." + Base64Url.EncodeToString(key.SignData(System.Text.Encoding.ASCII.GetBytes(text), HashAlgorithmName.SHA256));

			static string Encode<T>(T part) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(part));
		}

		/// <summary>Asks Apple whether the key works, which changes nothing there, and reads from the answer whose key it is.</summary>
		/// <returns>Null when Apple takes the key but the account has nothing yet that names the team.</returns>
		/// <exception cref="IosSigningException">With a text for the user.</exception>
		public async Task<IosSigningTeam?> FindTeamAsync(CancellationToken cancellationToken)
		{
			using (var certificates = await GetAsync("certificates?limit=20", cancellationToken).ConfigureAwait(false)) {
				if (TeamOfCertificates(certificates.RootElement) is var (id, name))
					return new IosSigningTeam(id, name, false, KeyId, IssuerId);
			}
			using var identifiers = await GetAsync("bundleIds?limit=1", cancellationToken).ConfigureAwait(false);
			string? seed = identifiers.RootElement.GetProperty("data").EnumerateArray().Select(item => Attribute(item, "seedId")).FirstOrDefault(IsTeamId);
			return seed == null ? null : new IosSigningTeam(seed, seed, false, KeyId, IssuerId);
		}

		public static bool IsTeamId(string? text) => text != null && IsKeyId(text);

		/// <summary>Apple writes the team into the subject of its certificates: the id as the unit and the name as the organization.</summary>
		public static (string Id, string Name)? TeamOfCertificates(JsonElement answer)
		{
			foreach (var item in answer.GetProperty("data").EnumerateArray()) {
				if (Attribute(item, "certificateContent") is not { } content)
					continue;
				try {
					using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(content));
					var parts = certificate.SubjectName.EnumerateRelativeDistinguishedNames().Where(part => !part.HasMultipleElements)
						.ToLookup(part => part.GetSingleElementType().Value, part => part.GetSingleElementValue());
					if (parts["2.5.4.11"].FirstOrDefault(IsTeamId) is { } id)
						return (id, parts["2.5.4.10"].FirstOrDefault() ?? id);
				} catch (Exception ex) when (ex is FormatException or CryptographicException) {
				}
			}
			return null;
		}

		static string? Attribute(JsonElement item, string name) =>
			item.TryGetProperty("attributes", out var attributes) && attributes.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

		async Task<JsonDocument> GetAsync(string path, CancellationToken cancellationToken)
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.appstoreconnect.apple.com/v1/" + path);
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken(DateTimeOffset.UtcNow));
			try {
				using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
				if (response.StatusCode == HttpStatusCode.Unauthorized)
					throw new IosSigningException("${res:Debugger.IosSigning.Error.KeyRefused}");
				if (response.StatusCode == HttpStatusCode.Forbidden)
					throw new IosSigningException("${res:Debugger.IosSigning.Error.KeyForbidden}");
				if (!response.IsSuccessStatusCode)
					throw new IosSigningException("${res:Debugger.IosSigning.Error.Server}", (int)response.StatusCode);
				return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), default, cancellationToken).ConfigureAwait(false);
			} catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested) {
				throw new IosSigningException("${res:Debugger.IosSigning.Error.NoConnection}");
			}
		}
	}

	/// <summary>A failure whose text is for the user.</summary>
	public sealed class IosSigningException : ICSharpCode.SharpDevelop.Project.Publishing.PublishException
	{
		public IosSigningException(string text, params object[] arguments)
			: base(arguments.Length == 0 ? ICSharpCode.Core.StringParser.Parse(text) : string.Format(ICSharpCode.Core.StringParser.Parse(text), arguments)) { }
	}
}
