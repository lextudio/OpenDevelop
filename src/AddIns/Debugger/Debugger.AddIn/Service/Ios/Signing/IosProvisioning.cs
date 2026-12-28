#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>
	/// Lets Xcode create what an application needs to run on a device: its id, a certificate, the device's registration and a provisioning
	/// profile. Xcode does that while it builds, so it gets an empty application of the same id to build.
	/// </summary>
	public static class IosProvisioning
	{
		public static bool IsApplicationId(string text) => Regex.IsMatch(text, @"^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$") && text.Length <= 155;

		/// <summary>An id that the team can register: the one in the project, except the placeholder of the templates, which others have.</summary>
		public static string SuggestId(string declaredId, string projectName, string prefix, bool isFree)
		{
			string id = declaredId;
			if (!IsApplicationId(id) || id.StartsWith("com.companyname.", StringComparison.OrdinalIgnoreCase)) {
				string name = Clean(IsApplicationId(id) ? id[(id.LastIndexOf('.') + 1)..] : projectName);
				id = (IsApplicationId(prefix) ? prefix : "dev." + Clean(Environment.UserName)) + "." + name;
			}
			// An id belongs to one team for good: the free one must not take the id that the paid one will publish
			return isFree && !id.EndsWith(".dev", StringComparison.Ordinal) ? id + ".dev" : id;

			static string Clean(string text) => Regex.Replace(text.ToLowerInvariant(), "[^a-z0-9-]", "").Trim('-') is { Length: > 0 } clean ? clean : "app";
		}

		public static string CreateProject(string teamId, string applicationId)
		{
			if (!AppStoreConnectKey.IsTeamId(teamId) || !IsApplicationId(applicationId))
				throw new ArgumentException("Not a team or an application id.");
			return $$"""
				// !$*UTF8*$!
				{ archiveVersion = 1; classes = {}; objectVersion = 56; objects = {
				A1 = {isa = PBXProject; buildConfigurationList = A2; compatibilityVersion = "Xcode 14.0"; developmentRegion = en; hasScannedForEncodings = 0; knownRegions = (en); mainGroup = A3; productRefGroup = A3; projectDirPath = ""; projectRoot = ""; targets = (A4); };
				A2 = {isa = XCConfigurationList; buildConfigurations = (A5); defaultConfigurationName = Debug; };
				A3 = {isa = PBXGroup; children = (A6, A7); sourceTree = "<group>"; };
				A4 = {isa = PBXNativeTarget; buildConfigurationList = A8; buildPhases = (A9); buildRules = (); dependencies = (); name = sign; productName = sign; productReference = A7; productType = "com.apple.product-type.application"; };
				A5 = {isa = XCBuildConfiguration; buildSettings = { SDKROOT = iphoneos; }; name = Debug; };
				A6 = {isa = PBXFileReference; lastKnownFileType = sourcecode.c.c; path = main.c; sourceTree = "<group>"; };
				A7 = {isa = PBXFileReference; explicitFileType = wrapper.application; includeInIndex = 0; path = sign.app; sourceTree = BUILT_PRODUCTS_DIR; };
				A8 = {isa = XCConfigurationList; buildConfigurations = (B1); defaultConfigurationName = Debug; };
				A9 = {isa = PBXSourcesBuildPhase; buildActionMask = 2147483647; files = (B2); runOnlyForDeploymentPostprocessing = 0; };
				B1 = {isa = XCBuildConfiguration; buildSettings = { CODE_SIGN_STYLE = Automatic; DEVELOPMENT_TEAM = {{teamId}}; PRODUCT_BUNDLE_IDENTIFIER = "{{applicationId}}"; PRODUCT_NAME = sign; GENERATE_INFOPLIST_FILE = YES; IPHONEOS_DEPLOYMENT_TARGET = 15.0; TARGETED_DEVICE_FAMILY = "1,2"; }; name = Debug; };
				B2 = {isa = PBXBuildFile; fileRef = A6; };
				}; rootObject = A1; }

				""";
		}

		/// <summary>Creates or renews the profile for the application on this device, and returns it.</summary>
		/// <exception cref="IosSigningException">With a text for the user.</exception>
		public static async Task<ProvisioningProfile> CreateAsync(IosSigningTeam team, string applicationId, string udid, CancellationToken cancellationToken)
		{
			// Private to the user: the key is in it for as long as Xcode runs
			var work = Directory.CreateTempSubdirectory("opendevelop-ios-signing-");
			try {
				string project = Path.Combine(work.FullName, "sign.xcodeproj");
				Directory.CreateDirectory(project);
				await File.WriteAllTextAsync(Path.Combine(project, "project.pbxproj"), CreateProject(team.Id, applicationId), cancellationToken).ConfigureAwait(false);
				await File.WriteAllTextAsync(Path.Combine(work.FullName, "main.c"), "int main(void) { return 0; }\n", cancellationToken).ConfigureAwait(false);
				var arguments = new List<string> { "-project", project, "-scheme", "sign", "-configuration", "Debug", "-destination", "id=" + udid, "-destination-timeout", "40",
					"-derivedDataPath", Path.Combine(work.FullName, "out"), "-allowProvisioningUpdates", "-allowProvisioningDeviceRegistration" };
				if (team.HasKey) {
					string key = IosSigningSettings.ReadKey(team) ?? throw new IosSigningException("${res:Debugger.IosSigning.Error.KeyMissing}");
					string file = Path.Combine(work.FullName, "AuthKey_" + team.KeyId + ".p8");
					await using (var stream = new FileStream(file, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
						await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(key), cancellationToken).ConfigureAwait(false);
					arguments.AddRange(new[] { "-authenticationKeyPath", file, "-authenticationKeyID", team.KeyId!, "-authenticationKeyIssuerID", team.IssuerId! });
				}
				arguments.Add("build");
				var (exitCode, output) = await RunToolAsync("/usr/bin/xcodebuild", arguments, cancellationToken).ConfigureAwait(false);
				string? embedded = Directory.EnumerateFiles(work.FullName, "embedded.mobileprovision", SearchOption.AllDirectories).FirstOrDefault();
				if (exitCode != 0 || embedded == null)
					throw Explain(output, applicationId);
				return ProvisioningProfile.Parse(await File.ReadAllBytesAsync(embedded, cancellationToken).ConfigureAwait(false)) ?? throw Explain(output, applicationId);
			} finally {
				try { work.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
			}
		}

		/// <summary>
		/// Lets Xcode's command line tool read the teams of all accounts again: it does so when it looks for a team, and stores them. The
		/// team here does not exist, so nothing can be created or registered for it; the tool always fails with "No Account for Team".
		/// </summary>
		public static async Task RefreshTeamsAsync(CancellationToken cancellationToken)
		{
			var work = Directory.CreateTempSubdirectory("opendevelop-ios-signing-");
			using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			limit.CancelAfter(TimeSpan.FromMinutes(1));
			try {
				string project = Path.Combine(work.FullName, "sign.xcodeproj");
				Directory.CreateDirectory(project);
				await File.WriteAllTextAsync(Path.Combine(project, "project.pbxproj"), CreateProject("ZZZZZZZZZ9", "com.example.teams"), limit.Token).ConfigureAwait(false);
				await File.WriteAllTextAsync(Path.Combine(work.FullName, "main.c"), "int main(void) { return 0; }\n", limit.Token).ConfigureAwait(false);
				await RunToolAsync("/usr/bin/xcodebuild", new[] { "-project", project, "-scheme", "sign", "-configuration", "Debug", "-destination", "generic/platform=iOS",
					"-derivedDataPath", Path.Combine(work.FullName, "out"), "-allowProvisioningUpdates", "build" }, limit.Token).ConfigureAwait(false);
			} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
				ICSharpCode.Core.LoggingService.Info("Xcode did not read the teams of its accounts in time.");
			} finally {
				try { work.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
			}
		}

		public static async Task<(int ExitCode, string Output)> RunToolAsync(string program, IEnumerable<string> arguments, CancellationToken cancellationToken)
		{
			using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })
				?? throw new Win32Exception(program + " did not start.");
			var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
			var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
			try {
				await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				try { process.Kill(true); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
				throw;
			}
			return (process.ExitCode, await output.ConfigureAwait(false) + await error.ConfigureAwait(false));
		}

		/// <summary>Xcode's own errors, with what the user can do where that is known.</summary>
		public static IosSigningException Explain(string output, string applicationId)
		{
			var errors = Regex.Matches(output, @"^.*?\berror: (?<text>.+?)(?: \(in target .*)?\r?$", RegexOptions.Multiline).Select(match => match.Groups["text"].Value.Trim()).Distinct().ToList();
			string text = string.Join("\n", errors);
			if (text.Contains("cannot be registered to your development team", StringComparison.Ordinal) || text.Contains("is not available. Please enter a different string", StringComparison.Ordinal))
				return new IosSigningException("${res:Debugger.IosSigning.Error.IdTaken}", applicationId);
			if (text.Contains("No Account for Team", StringComparison.Ordinal))
				return new IosSigningException("${res:Debugger.IosSigning.Error.NoAccount}");
			if (text.Length == 0)
				text = string.Join("\n", output.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).TakeLast(6));
			return new IosSigningException("${res:Debugger.IosSigning.Error.Xcode}", text);
		}
	}
}
