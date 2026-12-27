using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.GitHubAddIn.Services;

/// <summary>Keeps the tokens of a sign-in in the system's store for secrets and gets a new one when the old one ends.</summary>
/// <remarks>Without such a store they stay in memory, until the IDE ends.</remarks>
public sealed class TokenKeeper(ISecretStore store, DeviceFlow flow, TimeProvider? time = null)
{
	const string Name = "github.com";
	/// <summary>So that a token does not end during a long clone.</summary>
	static readonly TimeSpan Reserve = TimeSpan.FromMinutes(10);

	readonly TimeProvider time = time ?? TimeProvider.System;
	readonly SemaphoreSlim gate = new(1);
	Tokens? tokens;
	bool isRead;

	/// <returns>Null when nobody has signed in, or the sign-in has ended.</returns>
	public async Task<string?> GetTokenAsync(CancellationToken cancellationToken)
	{
		await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try {
			if (!isRead) {
				tokens = Read();
				isRead = true;
			}
			if (tokens == null || IsGood(tokens))
				return tokens?.Access;
			// Another IDE may have been faster, and a token for the next one works only once.
			if (Read() is { } other && other != tokens && IsGood(other))
				return (tokens = other).Access;
			string? refresh = tokens.Refresh;
			// Not cancelled: GitHub may have used up the old one already.
			var next = refresh == null ? null : await flow.RefreshAsync(refresh, CancellationToken.None).ConfigureAwait(false);
			if (next == null && Read() is { } late && late.Refresh != refresh && IsGood(late))
				next = late;
			Set(next);
			return next?.Access;
		} finally {
			gate.Release();
		}
	}

	public async Task KeepAsync(Tokens? value)
	{
		await gate.WaitAsync().ConfigureAwait(false);
		try {
			Set(value);
		} finally {
			gate.Release();
		}
	}

	bool IsGood(Tokens value) => value.Ends == null || value.Ends > time.GetUtcNow() + Reserve;

	void Set(Tokens? value)
	{
		tokens = value;
		isRead = true;
		if (value == null || !store.Write(Name, JsonSerializer.Serialize(value)))
			store.Delete(Name);
	}

	Tokens? Read()
	{
		try {
			return store.Read(Name) is { } text ? JsonSerializer.Deserialize<Tokens>(text) : null;
		} catch (JsonException) {
			return null;
		}
	}
}
