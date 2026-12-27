using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.GitHubAddIn.Services;

/// <param name="UserCode">What the user enters at <paramref name="VerificationUri"/>.</param>
public sealed record DeviceCode([property: JsonPropertyName("device_code")] string Code, string UserCode, string VerificationUri, int ExpiresIn, int Interval);

/// <summary>What is kept of a sign-in.</summary>
/// <param name="Refresh">For the next token. Works once.</param>
public sealed record Tokens(string Access, DateTimeOffset? Ends, string? Refresh)
{
	/// <summary>Without the tokens, so that no log or message shows them.</summary>
	public override string ToString() => nameof(Tokens);
}

/// <summary>The sign-in of a program without a secret: GitHub shows a page where the user enters a code.</summary>
public sealed class DeviceFlow(HttpClient client, string clientId, Uri address, TimeProvider? time = null)
{
	readonly TimeProvider time = time ?? TimeProvider.System;

	sealed record Answer(string? AccessToken, int? ExpiresIn, string? RefreshToken, string? Error, string? ErrorDescription, int? Interval);

	static readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

	public async Task<DeviceCode> StartAsync(CancellationToken cancellationToken)
	{
		string text = await PostAsync("login/device/code", [], cancellationToken).ConfigureAwait(false);
		var code = Read<DeviceCode>(text);
		return code.Code != null && code.UserCode != null && code.VerificationUri != null ? code : throw FailureOf(Read<Answer>(text));
	}

	/// <summary>Waits until the user has entered the code.</summary>
	/// <returns>Null when the user refused.</returns>
	public async Task<Tokens?> WaitAsync(DeviceCode code, CancellationToken cancellationToken)
	{
		var pause = TimeSpan.FromSeconds(Math.Max(code.Interval, 1));
		while (true) {
			await Task.Delay(pause, time, cancellationToken).ConfigureAwait(false);
			var answer = Read<Answer>(await PostAsync("login/oauth/access_token", new() {
				["device_code"] = code.Code, ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
			}, cancellationToken).ConfigureAwait(false));
			switch (answer.Error) {
				case null:
					return TokensOf(answer);
				case "authorization_pending":
					break;
				case "slow_down":
					pause = TimeSpan.FromSeconds(Math.Max(answer.Interval ?? 0, pause.TotalSeconds + 5));
					break;
				case "access_denied":
					return null;
				default:
					throw FailureOf(answer);
			}
		}
	}

	/// <returns>Null when GitHub does not take it any more.</returns>
	public async Task<Tokens?> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
	{
		var answer = Read<Answer>(await PostAsync("login/oauth/access_token", new() {
			["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken,
		}, cancellationToken).ConfigureAwait(false));
		return answer.Error switch {
			null => TokensOf(answer),
			// These answers stay the same however often the token is sent.
			"bad_refresh_token" or "incorrect_client_credentials" or "invalid_client" or "invalid_grant" or "unauthorized_client" or "unsupported_grant_type" => null,
			_ => throw FailureOf(answer),
		};
	}

	Tokens TokensOf(Answer answer) => answer.AccessToken is { } access
		? new(access, answer.ExpiresIn is { } seconds ? time.GetUtcNow().AddSeconds(seconds) : null, answer.RefreshToken)
		: throw FailureOf(answer);

	static GitHubException FailureOf(Answer answer) => new(answer.ErrorDescription ?? answer.Error ?? "GitHub's answer has no token.");

	static T Read<T>(string text)
	{
		try {
			return JsonSerializer.Deserialize<T>(text, options)!;
		} catch (JsonException) {
			throw new GitHubException("GitHub's answer cannot be read.");
		}
	}

	async Task<string> PostAsync(string path, Dictionary<string, string> values, CancellationToken cancellationToken)
	{
		values["client_id"] = clientId;
		using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(address, path)) { Content = new FormUrlEncodedContent(values) };
		request.Headers.TryAddWithoutValidation("Accept", "application/json");
		request.Headers.TryAddWithoutValidation("User-Agent", "OpenDevelop");
		try {
			// A refusal can come with any status, and says why.
			using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
			return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
		} catch (Exception ex) when (ex is HttpRequestException or IOException) {
			throw new GitHubException("GitHub cannot be reached: " + ex.Message);
		} catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) {
			throw new GitHubException("GitHub did not answer in time.");
		}
	}
}
