// OpenDevelop's update checker, modeled on ILSpy's UpdateService
// (externals/ilspy/ILSpy/Updates/UpdateService.cs). ILSpy polls a static updates.xml on
// github.io; OpenDevelop has no such hosted feed, so this implementation queries the GitHub
// Releases API of the project's own repository (lextudio/OpenDevelop) for the latest release
// instead. The version shape and the CheckForUpdatesIfEnabledAsync / CheckForUpdatesAsync /
// GetLatestVersionAsync API surface mirror ILSpy's so the two stay drop-in comparable.
using System;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Core;

using NuGet.Versioning;

namespace ICSharpCode.SharpDevelop.Updates
{
	/// <summary>The newest published release: its tag as written on GitHub, what that tag compares as, and its page.</summary>
	internal sealed record AvailableUpdate(string Tag, NuGetVersion Version, string DownloadUrl);

	internal static class UpdateService
	{
		// GitHub's latest-release endpoint for OpenDevelop's own repository.
		static readonly Uri DefaultUpdateUrl = ShellProduct.Current == null
			? new Uri("https://api.github.com/repos/lextudio/OpenDevelop/releases/latest")
			: ShellProduct.Current.Updates;

#if DEBUG
		// Tests may point the checker at a local/fixture endpoint; production builds always
		// resolve against the real repository above.
		public static Uri UpdateUrl = DefaultUpdateUrl;
#else
		static readonly Uri UpdateUrl = DefaultUpdateUrl;
#endif

		/// <summary>Whether this copy can be replaced by a download: not where a store or a web server brings the new version, nor in a
		/// Keystone Shell product without its own feed.</summary>
		public static bool IsAvailable => UpdateUrl != null && !IsUpdatedByHost;

		/// <summary>Set once, before the workbench starts.</summary>
		public static bool IsUpdatedByHost { get; set; }

		public static AvailableUpdate LatestAvailableVersion { get; private set; }

		public static async Task<AvailableUpdate> GetLatestVersionAsync(CancellationToken cancellationToken = default)
		{
			using var client = new HttpClient();
			client.DefaultRequestHeaders.UserAgent.ParseAdd("OpenDevelop-Updater");
			client.Timeout = TimeSpan.FromSeconds(15);

			string data;
			try {
				data = await client.GetStringAsync(UpdateUrl, cancellationToken).ConfigureAwait(false);
			} catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) {
				// GitHub returns 404 from /releases/latest while the repository has no published
				// release yet - that is "nothing to update to", not a check failure.
				LatestAvailableVersion = null;
				return null;
			}

			using var doc = JsonDocument.Parse(data);
			JsonElement root = doc.RootElement;

			string tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
			string downloadUrl = root.TryGetProperty("html_url", out var urlElement) ? urlElement.GetString() : null;
			if (string.IsNullOrEmpty(tag))
				throw new InvalidOperationException("GitHub latest-release response contained no tag_name.");

			LatestAvailableVersion = new AvailableUpdate(tag, ParseVersion(tag), downloadUrl);
			return LatestAvailableVersion;
		}

		/// <summary>
		/// What a release tag or product version ("v6.0.0-rc9", "5.2") compares as. Release candidates are regular releases, so the
		/// suffix counts: rc8, rc9, rc10, then 6.0.0. Semantic Versioning compares "rc10" and "rc9" as text, which puts rc10
		/// first; the number is therefore made an identifier of its own (rc.10).
		/// </summary>
		internal static NuGetVersion ParseVersion(string tag)
		{
			string value = tag.Trim();
			if (value.StartsWith('v') || value.StartsWith('V'))
				value = value.Substring(1);
			return NuGetVersion.Parse(Regex.Replace(value, "(?<=[A-Za-z])0*(?=[0-9])", "."));
		}

		/// <summary>
		/// If automatic update checking is enabled, checks for updates. Returns the download URL if
		/// an update is available, null otherwise (including "no check was performed"). Mirrors
		/// ILSpy's weekly check cadence via <see cref="UpdateSettings.LastSuccessfulUpdateCheck"/>.
		/// </summary>
		public static async Task<string> CheckForUpdatesIfEnabledAsync(UpdateSettings settings, CancellationToken cancellationToken = default)
		{
			if (!IsAvailable || !settings.AutomaticUpdateCheckEnabled)
				return null;

			// perform update check if we never did one before; or if the last check wasn't in the
			// past 7 days (same policy as ILSpy's UpdateService)
			if (settings.LastSuccessfulUpdateCheck == null
				|| settings.LastSuccessfulUpdateCheck < DateTime.UtcNow.AddDays(-7)
				|| settings.LastSuccessfulUpdateCheck > DateTime.UtcNow)
			{
				return await CheckForUpdateInternalAsync(settings, cancellationToken).ConfigureAwait(false);
			}

			return null;
		}

		public static Task<string> CheckForUpdatesAsync(UpdateSettings settings, CancellationToken cancellationToken = default)
		{
			return CheckForUpdateInternalAsync(settings, cancellationToken);
		}

		/// <summary>Whether <paramref name="release"/> (null when nothing is published) is newer than the running product.</summary>
		public static bool IsNewer(AvailableUpdate release)
			=> release != null && release.Version > ParseVersion(ShellProduct.Current == null ? AppUpdateService.CurrentRelease : ShellProduct.Current.Version);

		static async Task<string> CheckForUpdateInternalAsync(UpdateSettings settings, CancellationToken cancellationToken)
		{
			try {
				var v = await GetLatestVersionAsync(cancellationToken).ConfigureAwait(false);
				settings.LastSuccessfulUpdateCheck = DateTime.UtcNow;
				return IsNewer(v) ? v.DownloadUrl : null;
			} catch (Exception ex) {
				// ignore errors getting the version info (offline, GitHub rate limit, malformed tag...)
				LoggingService.Debug("Update check failed: " + ex.Message);
				return null;
			}
		}
	}
}
