#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>How a build for a device is signed.</summary>
	/// <param name="ApplicationId">Instead of the project's; null to keep that.</param>
	/// <param name="ProfileUuid">Null to let the iOS SDK find one.</param>
	/// <param name="UsesSimulator">The user wants a simulator instead.</param>
	public sealed record IosBuildSigning(string? ApplicationId, string? ProfileUuid, bool UsesSimulator = false);

	/// <summary>Sees to it that a project can be signed for a device before it is built. What the user chose stays in the user's own settings of the project.</summary>
	public static class IosSigning
	{
		const string TeamKey = "IosSigning.Team";
		const string IdKey = "IosSigning.ApplicationId";
		const string RenewKey = "IosSigning.Renew";

		/// <returns>Null when the user cancelled.</returns>
		public static async Task<IosBuildSigning?> PrepareAsync(IProject project, IosDevice device, Action<string> print, CancellationToken cancellationToken)
		{
			var msbuild = project as MSBuildBasedProject;
			// A project that says how it is signed is left alone
			if (new[] { "CodesignProvision", "CodesignKey" }.Any(name => !string.IsNullOrWhiteSpace(msbuild?.GetEvaluatedProperty(name))))
				return new IosBuildSigning(null, null);
			string declaredId = ReadDeclaredId(Path.Combine(project.Directory.ToString(), "Info.plist"), msbuild?.GetEvaluatedProperty("ApplicationId"));
			string teamId = project.Preferences.Get(TeamKey, string.Empty);
			string chosenId = project.Preferences.Get(IdKey, string.Empty);
			string id = chosenId.Length > 0 ? chosenId : declaredId;

			var certificates = await ProvisioningProfile.ReadCertificatesAsync(cancellationToken).ConfigureAwait(false);
			if (id.Length > 0 && ProvisioningProfile.Choose(ProvisioningProfile.ReadInstalled(), id, device.Udid, teamId, certificates, DateTimeOffset.Now) is { } profile)
				return new IosBuildSigning(id == declaredId ? null : id, profile.Uuid);
			if (IosSigningSettings.ProfileCreation == IosProfileCreation.Never)
				throw new IosSigningException("${res:Debugger.IosSigning.Error.NoProfile}", id, device.Name);

			var teams = await IosSigningSettings.ReadTeamsAsync(cancellationToken).ConfigureAwait(false);
			bool renews = project.Preferences.Get(RenewKey, true);
			if (chosenId.Length > 0 && (renews || IosSigningSettings.ProfileCreation == IosProfileCreation.Automatic) && teams.FirstOrDefault(team => team.Id == teamId) is { } known) {
				print("> Renewing the provisioning profile of " + chosenId + "...\n");
				try {
					var renewed = await IosProvisioning.CreateAsync(known, chosenId, device.Udid, cancellationToken).ConfigureAwait(false);
					return new IosBuildSigning(chosenId == declaredId ? null : chosenId, renewed.Uuid);
				} catch (IosSigningException ex) {
					// The dialog lets the user try another way
					print(ex.Message + "\n");
				}
			}
			var decision = await SD.MainThread.InvokeAsync(() => SignForDeviceWindow.Ask(project.Name, declaredId, device, teams, teamId, chosenId, renews)).ConfigureAwait(false);
			if (decision == null)
				return null;
			if (decision.Profile == null)
				return new IosBuildSigning(null, null, UsesSimulator: true);
			await SD.MainThread.InvokeAsync(() => {
				project.Preferences.Set(TeamKey, decision.Team!.Id);
				project.Preferences.Set(IdKey, decision.ApplicationId);
				project.Preferences.Set(RenewKey, decision.RenewsByItself);
			}).ConfigureAwait(false);
			return new IosBuildSigning(decision.ApplicationId == declaredId ? null : decision.ApplicationId, decision.Profile.Uuid);
		}

		/// <summary>The id in the application's Info.plist, which the iOS SDK prefers, or else the project's property.</summary>
		public static string ReadDeclaredId(string manifest, string? property)
		{
			try {
				if (File.Exists(manifest) && PropertyList.Get<string>(PropertyList.Parse(File.ReadAllText(manifest)), "CFBundleIdentifier") is { Length: > 0 } id && !id.Contains('$'))
					return id;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or FormatException) {
				// The build reports what is wrong with the file
			}
			return property ?? string.Empty;
		}
	}
}
