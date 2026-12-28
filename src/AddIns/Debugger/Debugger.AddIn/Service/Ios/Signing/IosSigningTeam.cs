#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>A team that can sign: one that Xcode is signed in to, or one that the user added with an App Store Connect API key.</summary>
	/// <param name="KeyId">Null for a team of Xcode.</param>
	public sealed record IosSigningTeam(string Id, string Name, bool IsFree, string? KeyId = null, string? IssuerId = null)
	{
		public bool HasKey => KeyId != null;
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
			var teams = AddedTeams.ToList();
			teams.AddRange((await ReadXcodeTeamsAsync(cancellationToken).ConfigureAwait(false)).Where(team => teams.All(known => known.Id != team.Id)));
			// The first team there ever is stays the default until the user chooses another one: adding a team changes nothing
			if (teams.Count > 0 && teams.All(team => team.Id != DefaultTeamId))
				DefaultTeamId = teams[0].Id;
			return teams;
		}

		static async Task<IReadOnlyList<IosSigningTeam>> ReadXcodeTeamsAsync(CancellationToken cancellationToken)
		{
			try {
				return ParseXcodeTeams(await IosSimulatorDebugSupport.RunAsync("/usr/bin/defaults", new[] { "export", "com.apple.dt.Xcode", "-" }, cancellationToken).ConfigureAwait(false));
			} catch (Exception ex) when (ex is InvalidOperationException or System.Xml.XmlException or FormatException or System.ComponentModel.Win32Exception) {
				ICSharpCode.Core.LoggingService.Info("The teams of Xcode cannot be read: " + ex.GetType().Name);
				return Array.Empty<IosSigningTeam>();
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
}
