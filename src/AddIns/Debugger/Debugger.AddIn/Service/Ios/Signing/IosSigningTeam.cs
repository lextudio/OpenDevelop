#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>A team that can sign: one that Xcode is signed in to, or one that the user added with an App Store Connect API key.</summary>
	/// <param name="KeyId">Null for a team of Xcode.</param>
	public sealed record IosSigningTeam(string Id, string Name, bool IsFree, string? KeyId = null, string? IssuerId = null)
	{
		public bool HasKey => KeyId != null;

		/// <summary>Xcode is signed in to an account of the team. Read from Xcode each time, never stored.</summary>
		[JsonIgnore]
		public bool IsInXcode { get; init; }
	}

	public enum IosProfileCreation { Ask, Automatic, Never }

	/// <summary>What the user set up in Tools &gt; Options &gt; iOS Signing. The keys themselves are in the keychain, and nowhere else.</summary>
	public static class IosSigningSettings
	{
		const string TeamsProperty = "IosSigning.Teams";
		const string DefaultTeamProperty = "IosSigning.DefaultTeam";
		const string PrefixProperty = "IosSigning.IdPrefix.";
		const string CreationProperty = "IosSigning.ProfileCreation";

		public static IReadOnlyList<IosSigningTeam> AddedTeams {
			get {
				try {
					return JsonSerializer.Deserialize<List<IosSigningTeam>>(SD.PropertyService.Get(TeamsProperty, "[]")) ?? new List<IosSigningTeam>();
				} catch (JsonException) {
					return Array.Empty<IosSigningTeam>();
				}
			}
			private set => SD.PropertyService.Set(TeamsProperty, JsonSerializer.Serialize(value));
		}

		public static string DefaultTeamId {
			get => SD.PropertyService.Get(DefaultTeamProperty, string.Empty);
			set => SD.PropertyService.Set(DefaultTeamProperty, value ?? string.Empty);
		}

		/// <summary>What an application id suggested for the team starts with, such as com.example.</summary>
		public static string GetIdPrefix(string? teamId) => string.IsNullOrEmpty(teamId) ? string.Empty : SD.PropertyService.Get(PrefixProperty + teamId, string.Empty);

		public static void SetIdPrefix(string teamId, string prefix) => SD.PropertyService.Set(PrefixProperty + teamId, prefix);

		public static IosProfileCreation ProfileCreation {
			get => SD.PropertyService.Get(CreationProperty, IosProfileCreation.Ask);
			set => SD.PropertyService.Set(CreationProperty, value);
		}

		static string SecretName(string keyId) => "app-store-connect:" + keyId;

		/// <returns>False: the keychain did not take the key, and nothing was changed.</returns>
		public static bool Add(IosSigningTeam team, string key)
		{
			if (!SystemSecretStore.Current.Write(SecretName(team.KeyId!), key))
				return false;
			foreach (var old in AddedTeams.Where(old => old.Id == team.Id && old.KeyId != team.KeyId))
				SystemSecretStore.Current.Delete(SecretName(old.KeyId!));
			AddedTeams = AddedTeams.Where(old => old.Id != team.Id).Append(team).ToList();
			return true;
		}

		public static void Remove(IosSigningTeam team)
		{
			SystemSecretStore.Current.Delete(SecretName(team.KeyId!));
			AddedTeams = AddedTeams.Where(old => old.Id != team.Id).ToList();
		}

		public static string? ReadKey(IosSigningTeam team) => team.KeyId == null ? null : SystemSecretStore.Current.Read(SecretName(team.KeyId));

		/// <summary>The added teams, and those of the accounts in Xcode that were not added.</summary>
		public static async Task<IReadOnlyList<IosSigningTeam>> ReadTeamsAsync(CancellationToken cancellationToken)
		{
			var teams = await TryReadTeamsAsync(cancellationToken).ConfigureAwait(false) ?? AddedTeams;
			if (teams.Count > 0 && DefaultTeamId.Length == 0)
				DefaultTeamId = teams[0].Id;
			return teams;
		}

		/// <returns>Null when the teams of Xcode could not be read.</returns>
		internal static async Task<IReadOnlyList<IosSigningTeam>?> TryReadTeamsAsync(CancellationToken cancellationToken)
		{
			if (await ReadXcodeTeamsAsync(cancellationToken).ConfigureAwait(false) is not { } xcodeTeams)
				return null;
			var teams = Join(AddedTeams, xcodeTeams);
			// The first team there ever is stays the default until the user chooses another one: adding a team changes nothing
			if (teams.Count > 0 && teams.All(team => team.Id != DefaultTeamId))
				DefaultTeamId = teams[0].Id;
			return teams;
		}

		/// <summary>One row for each team: a team that was added keeps its key when Xcode knows it too.</summary>
		public static IReadOnlyList<IosSigningTeam> Join(IReadOnlyList<IosSigningTeam> added, IReadOnlyList<IosSigningTeam> xcodeTeams) =>
			added.Select(team => team with { IsInXcode = xcodeTeams.Any(other => other.Id == team.Id) })
				.Concat(xcodeTeams.Where(team => added.All(known => known.Id != team.Id)).Select(team => team with { IsInXcode = true })).ToList();

		/// <returns>Null when they could not be read.</returns>
		static async Task<IReadOnlyList<IosSigningTeam>?> ReadXcodeTeamsAsync(CancellationToken cancellationToken)
		{
			try {
				return ParseXcodeTeams(await IosSimulatorDebugSupport.RunAsync("/usr/bin/defaults", new[] { "export", "com.apple.dt.Xcode", "-" }, cancellationToken).ConfigureAwait(false));
			} catch (Exception ex) when (ex is InvalidOperationException or System.Xml.XmlException or FormatException or System.ComponentModel.Win32Exception) {
				ICSharpCode.Core.LoggingService.Info("The teams of Xcode cannot be read: " + ex.GetType().Name);
				return null;
			}
		}

		public static IReadOnlyList<IosSigningTeam> ParseXcodeTeams(string preferences)
		{
			var root = PropertyList.Parse(preferences);
			return new[] { "IDEProvisioningTeamByIdentifier", "IDEProvisioningTeams" }
				.SelectMany(name => PropertyList.Get<Dictionary<string, object?>>(root, name)?.Values.OfType<List<object?>>() ?? Enumerable.Empty<List<object?>>())
				.SelectMany(list => list)
				.Where(team => !string.IsNullOrEmpty(PropertyList.Get<string>(team, "teamID")))
				.Select(team => new IosSigningTeam(PropertyList.Get<string>(team, "teamID")!, PropertyList.Get<string>(team, "teamName") ?? string.Empty,
					PropertyList.Get(team, "isFreeProvisioningTeam", false)))
				.GroupBy(team => team.Id).Select(group => group.First()).ToList();
		}
	}

	/// <summary>Follows the accounts of Xcode while a window shows them: Xcode tells nobody when the user signs in or out.</summary>
	sealed class SigningTeamsWatcher : IDisposable
	{
		readonly DispatcherTimer timer;
		readonly Action<IReadOnlyList<IosSigningTeam>> changed;
		readonly CancellationTokenSource disposing = new();
		IReadOnlyList<IosSigningTeam>? last;
		bool isReading;

		/// <summary>To be created on the main thread.</summary>
		/// <param name="changed">Called on the main thread with the first list and with every other one after it.</param>
		public SigningTeamsWatcher(Action<IReadOnlyList<IosSigningTeam>> changed)
		{
			this.changed = changed;
			timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
			timer.Tick += (_, _) => ReadAsync().FireAndForget();
			timer.Start();
			ReadAsync().FireAndForget();
		}

		/// <summary>Follows them from when the window is shown until it is closed.</summary>
		public static void Follow(Window window, Action<IReadOnlyList<IosSigningTeam>> changed)
		{
			SigningTeamsWatcher? watcher = null;
			window.Loaded += (_, _) => watcher ??= new SigningTeamsWatcher(changed);
			window.Closed += (_, _) => watcher?.Dispose();
		}

		async Task ReadAsync()
		{
			if (isReading)
				return;
			isReading = true;
			try {
				var teams = await IosSigningSettings.TryReadTeamsAsync(disposing.Token);
				if (teams == null || disposing.IsCancellationRequested || last != null && last.SequenceEqual(teams))
					return;
				last = teams;
				changed(teams);
			} catch (OperationCanceledException) {
				// The window was closed
			} finally {
				isReading = false;
			}
		}

		public void Dispose()
		{
			timer.Stop();
			disposing.Cancel();
		}
	}
}
