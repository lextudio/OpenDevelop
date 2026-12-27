using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.GitHubAddIn.Services;

public sealed record Account(string Login, string? Name, string? AvatarUrl, string? HtmlUrl)
{
	public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Login : Name;
}

public sealed record Owner(string Login);

public sealed record Repository(string Name, string FullName, Owner Owner, string? Description, bool Private, bool Archived, string? DefaultBranch, string? Language, DateTimeOffset? PushedAt, string HtmlUrl);

/// <summary>A problem to show to the user as it is.</summary>
public sealed class GitHubException(string message, HttpStatusCode? status = null) : InvalidOperationException(message)
{
	public HttpStatusCode? Status { get; } = status;
}

/// <summary>What the add-in asks GitHub for.</summary>
/// <param name="getAddress">Asked after <paramref name="getToken"/>, for each request.</param>
/// <param name="getToken">Gives the token of the user, or null for what everybody may read.</param>
public sealed class GitHubApi(HttpClient client, Func<Uri> getAddress, Func<CancellationToken, Task<string?>> getToken)
{
	const int PageSize = 100;
	/// <summary>Of each list; the most recent ones come first. The user can still type the address of any other repository.</summary>
	const int MostPages = 10;

	sealed record Installation(long Id);
	sealed record InstallationPage(Installation[] Installations);
	sealed record InstalledRepositories(Repository[] Repositories);
	sealed record Branch(string Name);

	static readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

	public Task<Account> GetAccountAsync(CancellationToken cancellationToken) => GetAsync<Account>("user", cancellationToken);

	/// <summary>The repositories of the user and of their organizations, the last changed ones first.</summary>
	/// <remarks>
	/// GitHub shows an app the private ones only where the user has installed it, and that list is by installation. The other
	/// public ones come from the lists of the user.
	/// </remarks>
	public async Task<IReadOnlyList<Repository>> GetRepositoriesAsync(string login, CancellationToken cancellationToken)
	{
		var lists = await Task.WhenAll(
			GetPagesAsync<Repository[], Repository>("user/repos?sort=pushed", page => page, cancellationToken),
			GetPagesAsync<Repository[], Repository>($"users/{Uri.EscapeDataString(login)}/repos?sort=pushed", page => page, cancellationToken),
			GetInstalledAsync(cancellationToken)).ConfigureAwait(false);
		return lists.SelectMany(list => list).DistinctBy(repository => repository.FullName, StringComparer.OrdinalIgnoreCase)
			.OrderByDescending(repository => repository.PushedAt ?? DateTimeOffset.MinValue).ToArray();
	}

	async Task<List<Repository>> GetInstalledAsync(CancellationToken cancellationToken)
	{
		var installations = await GetPagesAsync<InstallationPage, Installation>("user/installations", page => page.Installations, cancellationToken).ConfigureAwait(false);
		var lists = await Task.WhenAll(installations.Select(installation => GetPagesAsync<InstalledRepositories, Repository>(
			$"user/installations/{installation.Id}/repositories", page => page.Repositories, cancellationToken))).ConfigureAwait(false);
		return lists.SelectMany(list => list).ToList();
	}

	/// <summary>The names of the branches.</summary>
	public async Task<IReadOnlyList<string>> GetBranchesAsync(string owner, string name, CancellationToken cancellationToken)
		=> (await GetPagesAsync<Branch[], Branch>($"repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(name)}/branches", page => page, cancellationToken).ConfigureAwait(false))
			.Select(branch => branch.Name).ToArray();

	/// <summary>The picture of an account. Without the token: it is on another server.</summary>
	public async Task<byte[]> GetPictureAsync(string pictureAddress, CancellationToken cancellationToken)
	{
		try {
			return await client.GetByteArrayAsync(pictureAddress + (pictureAddress.Contains('?') ? "&" : "?") + "s=96", cancellationToken).ConfigureAwait(false);
		} catch (HttpRequestException ex) {
			throw new GitHubException(ex.Message, ex.StatusCode);
		}
	}

	async Task<List<TItem>> GetPagesAsync<TPage, TItem>(string path, Func<TPage, TItem[]> itemsOf, CancellationToken cancellationToken)
	{
		var items = new List<TItem>();
		for (int page = 1; page <= MostPages; page++) {
			var found = itemsOf(await GetAsync<TPage>($"{path}{(path.Contains('?') ? '&' : '?')}per_page={PageSize}&page={page}", cancellationToken).ConfigureAwait(false));
			items.AddRange(found);
			if (found.Length < PageSize)
				break;
		}
		return items;
	}

	async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
	{
		string? token = await getToken(cancellationToken).ConfigureAwait(false);
		using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(getAddress(), path));
		request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
		request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
		if (!OperatingSystem.IsBrowser()) // A browser says itself who it is.
			request.Headers.TryAddWithoutValidation("User-Agent", "OpenDevelop");
		if (token != null)
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
		try {
			using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
			string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
			if (!response.IsSuccessStatusCode)
				throw new GitHubException(ReasonOf(text) ?? $"GitHub answered with status {(int)response.StatusCode}", response.StatusCode);
			return JsonSerializer.Deserialize<T>(text, options) ?? throw new GitHubException("GitHub's answer is empty.");
		} catch (Exception ex) when (ex is HttpRequestException or IOException) {
			throw new GitHubException("GitHub cannot be reached: " + ex.Message);
		} catch (JsonException ex) {
			throw new GitHubException("GitHub's answer cannot be read: " + ex.Message);
		} catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) {
			throw new GitHubException("GitHub did not answer in time.");
		}
	}

	static string? ReasonOf(string text)
	{
		try {
			using var answer = JsonDocument.Parse(text);
			return answer.RootElement.ValueKind == JsonValueKind.Object && answer.RootElement.TryGetProperty("message", out var message) ? message.GetString() : null;
		} catch (JsonException) {
			return null;
		}
	}
}
