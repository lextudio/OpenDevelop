#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>A provisioning profile: it lets the applications of an id, signed with one of its certificates, run on its devices.</summary>
	/// <param name="ApplicationId">Without the team; ends with an asterisk when it stands for several.</param>
	/// <param name="Certificates">The SHA-1 hashes that <c>security</c> and <c>codesign</c> name them by.</param>
	public sealed record ProvisioningProfile(string Uuid, string Name, string TeamId, string TeamName, string ApplicationId, DateTimeOffset Expires,
		bool IsForDevelopment, IReadOnlyList<string> Devices, IReadOnlyList<string> Certificates)
	{
		static readonly string[] Folders = {
			"Library/Developer/Xcode/UserData/Provisioning Profiles",
			"Library/MobileDevice/Provisioning Profiles",
		};

		public static ProvisioningProfile? Parse(byte[] file)
		{
			var list = PropertyList.ParseSigned(file);
			var entitlements = PropertyList.Get<Dictionary<string, object?>>(list, "Entitlements");
			if (PropertyList.Get<string>(list, "UUID") is not { } uuid || PropertyList.Get<string>(entitlements, "application-identifier") is not { } identifier)
				return null;
			int dot = identifier.IndexOf('.');
			return new ProvisioningProfile(uuid, PropertyList.Get<string>(list, "Name") ?? uuid,
				PropertyList.List(list, "TeamIdentifier").OfType<string>().FirstOrDefault() ?? string.Empty, PropertyList.Get<string>(list, "TeamName") ?? string.Empty,
				identifier[(dot + 1)..], PropertyList.Get(list, "ExpirationDate", DateTimeOffset.MinValue), PropertyList.Get(entitlements, "get-task-allow", false),
				PropertyList.List(list, "ProvisionedDevices").OfType<string>().ToList(),
				PropertyList.List(list, "DeveloperCertificates").OfType<byte[]>().Select(certificate => Convert.ToHexString(SHA1.HashData(certificate))).ToList());
		}

		public bool Covers(string applicationId) => ApplicationId.EndsWith('*')
			? applicationId.StartsWith(ApplicationId[..^1], StringComparison.Ordinal)
			: string.Equals(ApplicationId, applicationId, StringComparison.Ordinal);

		public bool Allows(string applicationId, string udid, IEnumerable<string> certificates, DateTimeOffset now) =>
			IsForDevelopment && Expires > now && Covers(applicationId) && Devices.Contains(udid, StringComparer.OrdinalIgnoreCase)
				&& Certificates.Intersect(certificates, StringComparer.OrdinalIgnoreCase).Any();

		/// <summary>The one to use: of the wanted team when that is given, an exact id before a general one, and the longest valid.</summary>
		public static ProvisioningProfile? Choose(IEnumerable<ProvisioningProfile> profiles, string applicationId, string udid, string? teamId, IReadOnlyCollection<string> certificates, DateTimeOffset now) =>
			profiles.Where(profile => (string.IsNullOrEmpty(teamId) || profile.TeamId == teamId) && profile.Allows(applicationId, udid, certificates, now))
				.OrderBy(profile => profile.ApplicationId.EndsWith('*')).ThenByDescending(profile => profile.Expires).FirstOrDefault();

		/// <summary>The profiles that Xcode and others installed for this user.</summary>
		public static IReadOnlyList<ProvisioningProfile> ReadInstalled()
		{
			var profiles = new List<ProvisioningProfile>();
			string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			foreach (string folder in Folders.Select(folder => Path.Combine(home, folder)).Where(Directory.Exists)) {
				foreach (string file in Directory.EnumerateFiles(folder, "*.mobileprovision")) {
					try {
						if (Parse(File.ReadAllBytes(file)) is { } profile && profiles.All(known => known.Uuid != profile.Uuid))
							profiles.Add(profile);
					} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or FormatException) {
						ICSharpCode.Core.LoggingService.Info("A provisioning profile cannot be read: " + ex.Message);
					}
				}
			}
			return profiles;
		}

		/// <summary>The certificates on this Mac that can sign, by their SHA-1 hashes.</summary>
		public static async Task<IReadOnlyCollection<string>> ReadCertificatesAsync(CancellationToken cancellationToken) =>
			Regex.Matches(await IosSimulatorDebugSupport.RunAsync("/usr/bin/security", new[] { "find-identity", "-v", "-p", "codesigning" }, cancellationToken).ConfigureAwait(false), @"\b[0-9A-F]{40}\b")
				.Select(match => match.Value).ToHashSet();
	}
}
