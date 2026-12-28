#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Publishing;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>Adds macOS to the publish wizard. It is here because of the Apple teams and certificates, which debugging on an iPhone or iPad needs, too.</summary>
	[Contribution]
	public sealed class RegisterMacPublishProviderCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Register the publish formats for macOS") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			PublishProviders.Register(new MacPublishProvider());
			return Task.CompletedTask;
		}
	}

	public sealed class MacPublishProvider : IPublishProvider
	{
		public IEnumerable<PublishFormat> GetFormats(MSBuildBasedProject project)
		{
			bool isOpenAvalon = Is("IsOpenAvalonDesktop");
			// A console program is no application, and Uno's desktop programs do not say WinExe
			if (!isOpenAvalon && !Is("UsingUnoSdk") && !project.GetEvaluatedProperty("OutputType").Equals("WinExe", StringComparison.OrdinalIgnoreCase))
				yield break;
			if (MacProject.ChooseFramework(project.GetEvaluatedProperty("TargetFrameworks") + ";" + project.GetEvaluatedProperty("TargetFramework"), isOpenAvalon) is not { } framework)
				yield break;
			yield return new MacPublishFormat(project, framework, true);
			yield return new MacPublishFormat(project, framework, false);

			bool Is(string property) => project.GetEvaluatedProperty(property).Equals("true", StringComparison.OrdinalIgnoreCase);
		}
	}

	/// <summary>A disk image or the application itself, signed for this Mac only or with a certificate and Apple's check.</summary>
	sealed class MacPublishFormat(MSBuildBasedProject project, string framework, bool isDiskImage) : PublishFormat
	{
		const string Team = "Team", Zip = "Zip";

		public override string Id => isDiskImage ? "macos-dmg" : "macos-app";

		public override string Title => isDiskImage ? "${res:Debugger.MacSigning.Format.Image}" : "${res:Debugger.MacSigning.Format.Bare}";

		public override string? Problem => OperatingSystem.IsMacOS() ? null : "${res:Debugger.MacSigning.Error.MacOnly}";

		// Only a key can ask Apple for the check; an account in Xcode cannot
		static IEnumerable<IosSigningTeam> Teams => IosSigningSettings.AddedTeams.Where(team => team.HasKey);

		public override IReadOnlyList<PublishField> CreateFields()
		{
			var fields = PublishFields.CreateApplication(project, framework, IosSigningSettings.GetIdPrefix(IosSigningSettings.DefaultTeamId) is { } prefix && PublishFields.IsApplicationId(prefix) ? prefix : "com.example", withBuildNumber: true).ToList();
			fields.Add(PublishFields.CreateRuntime("osx", "Apple silicon (arm64)", "Intel (x64)"));
			if (!isDiskImage)
				fields.Add(new PublishField(Zip, "${res:Debugger.MacSigning.Result.Zip}", PublishFieldKind.Flag));
			fields.Add(new PublishField(Team, "${res:Debugger.MacSigning.Result.Signature}", PublishFieldKind.Choice) {
				Value = (Teams.FirstOrDefault(team => team.Id == IosSigningSettings.DefaultTeamId) ?? Teams.FirstOrDefault())?.Id ?? "",
				Hint = "${res:Debugger.MacSigning.Result.SignatureHint}",
				Choices = () => Teams.Select(team => new PublishChoice(team.Id, "${res:Debugger.MacSigning.Result.Signed}: " + team.Name)).Prepend(new PublishChoice("", "${res:Debugger.MacSigning.Result.Unsigned}")).ToList(),
				Action = new PublishFieldAction("Icons.16x16.AddUser", "${res:Debugger.IosSigning.AddTeam}", owner => AddSigningTeamWindow.Ask(owner) is { HasKey: true } added ? added.Id : null),
			});
			return fields;
		}

		public override bool CanCustomize => true;

		public override IReadOnlyList<string> CreateCustomFiles() => MacPublisher.CreateCustomFiles(MacProject.Read(project, framework));

		static IosSigningTeam? TeamOf(PublishValues values) => Teams.FirstOrDefault(team => team.Id == values[Team]);

		/// <summary>Leads through the request of the certificate when the keychain has none of the team.</summary>
		public override async Task<bool> PrepareAsync(Window owner, PublishValues values, CancellationToken cancellationToken) =>
			TeamOf(values) is not { } team || await DeveloperIdCertificate.FindAsync(team.Id, true, cancellationToken) != null || MacNotarizationWindow.AskForCertificate(owner, team);

		public override async Task<IReadOnlyList<string>> PublishAsync(PublishRun run, CancellationToken cancellationToken)
		{
			var team = TeamOf(run.Values);
			string identity = "-";
			if (team != null)
				identity = await DeveloperIdCertificate.FindAsync(team.Id, true, cancellationToken).ConfigureAwait(false) ?? throw new IosSigningException("${res:Debugger.MacSigning.Error.Missing}", team.Name);
			var mac = MacProject.Read(project, framework);
			string application = await MacPublisher.PublishAsync(mac, run, cancellationToken).ConfigureAwait(false);
			var package = new MacPackage(application, identity, team, run.Folder, isDiskImage, run.Values.IsSet(Zip), mac.Entitlements, mac.DiskImageScript);
			return await MacNotarization.CreateAsync(package, step => run.Report("${res:Debugger.MacSigning." + step + "}"), cancellationToken).ConfigureAwait(false);
		}
	}
}
