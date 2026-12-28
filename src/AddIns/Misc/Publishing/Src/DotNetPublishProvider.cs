#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Publishing;
using ICSharpCode.Publishing.Signing;

namespace ICSharpCode.Publishing
{
	/// <summary>What one dotnet publish makes: with OpenAvalon.Sdk for Windows and Linux, with the .NET workloads for Android and the browser.</summary>
	public sealed class DotNetPublishProvider : IPublishProvider
	{
		public IEnumerable<PublishFormat> GetFormats(MSBuildBasedProject project)
		{
			string[] frameworks = (project.GetEvaluatedProperty("TargetFrameworks") + ";" + project.GetEvaluatedProperty("TargetFramework")).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
			if (FindDesktop(frameworks) is { } desktop && Is("IsOpenAvalonDesktop", desktop)) {
				yield return new MsixFormat(project, desktop, Is("SupportsMsixPackage", desktop));
				yield return new DebFormat(project, desktop, Is("SupportsDebPackage", desktop));
			}
			if (frameworks.FirstOrDefault(framework => Regex.IsMatch(framework, @"^net\d+\.\d+-android")) is { } android)
				yield return new AndroidFormat(project, android);
			// Uno calls it browserwasm
			if (frameworks.FirstOrDefault(framework => Regex.IsMatch(framework, @"^net\d+\.\d+-browser")) is { } browser)
				yield return new BrowserFormat(browser);

			bool Is(string property, string framework) => project.GetEvaluatedProperty(property, framework).Equals("true", StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>One without a system first, then the one for Windows, with which OpenAvalon runs on all.</summary>
		public static string? FindDesktop(IReadOnlyList<string> frameworks) =>
			frameworks.FirstOrDefault(framework => Regex.IsMatch(framework, @"^net\d+\.\d+$")) ?? frameworks.FirstOrDefault(framework => Regex.IsMatch(framework, @"^net\d+\.\d+-windows"));

		/// <summary>The one file with this ending in a folder that was empty before.</summary>
		internal static string FindResult(string folder, params string[] patterns) =>
			patterns.SelectMany(pattern => Directory.EnumerateFiles(folder, pattern)).FirstOrDefault() ?? throw new PublishException(ICSharpCode.Core.StringParser.Parse("${res:Publishing.Error.NoResult}"));
	}

	/// <summary>A package for Windows, for the Microsoft Store or signed with a certificate.</summary>
	sealed class MsixFormat(MSBuildBasedProject project, string framework, bool isSupported) : PublishFormat
	{
		const string Publisher = "Publisher", Certificate = "Certificate", TimeStamp = "TimeStamp";

		public override string Id => "msix";

		public override string Title => "${res:Publishing.Msix.Title}";

		public override string? Problem => !OperatingSystem.IsWindows() ? "${res:Publishing.Error.WindowsOnly}" : !isSupported ? "${res:Publishing.Error.OldSdk}" : null;

		public override IReadOnlyList<PublishField> CreateFields() => PublishFields.CreateApplication(project, framework).Concat(new PublishField[] {
			new(Publisher, "${res:Publishing.Msix.Publisher}") {
				Property = "MsixPublisher", Value = project.GetEvaluatedProperty("MsixPublisher", framework) is { Length: > 0 } publisher ? publisher : "CN=" + project.Name, Hint = "${res:Publishing.Msix.PublisherHint}",
				Check = value => IsPublisher(value) ? null : "${res:Publishing.Error.BadPublisher}",
			},
			PublishFields.CreateRuntime("win"),
			new(Certificate, "${res:Publishing.Msix.Certificate}", PublishFieldKind.Choice) {
				Hint = "${res:Publishing.Msix.CertificateHint}",
				Action = new PublishFieldAction("Icons.16x16.Add", "${res:Publishing.Key.AddWindows}", SigningKeyWindow.AskForWindows),
				Choices = () => WindowsCertificates.Find().Where(certificate => certificate.IsValid).Select(certificate => new PublishChoice(certificate.Thumbprint, certificate.Name + " (" + certificate.Expires.LocalDateTime.ToShortDateString() + ")")).Prepend(new PublishChoice("", "${res:Publishing.Msix.NoCertificate}")).ToList(),
			},
			new(TimeStamp, "${res:Publishing.Msix.TimeStamp}") {
				Value = "http://timestamp.digicert.com", Hint = "${res:Publishing.Msix.TimeStampHint}", IsUsed = values => values[Certificate].Length > 0,
				Check = value => value.Length == 0 || Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? null : "${res:Publishing.Error.BadAddress}",
			},
		}).ToList();

		public static bool IsPublisher(string text)
		{
			try {
				return text.Contains('=') && new X500DistinguishedName(text).RawData.Length > 0;
			} catch (System.Security.Cryptography.CryptographicException) {
				return false;
			}
		}

		public override async Task<IReadOnlyList<string>> PublishAsync(PublishRun run, CancellationToken cancellationToken)
		{
			var properties = new List<string> { PublishRun.Property("PackageFormat", "msix") };
			Dictionary<string, string>? environment = null;
			if (run.Values[Certificate] is { Length: > 0 } thumbprint) {
				var certificate = WindowsCertificates.Find().FirstOrDefault(one => one.Thumbprint == thumbprint);
				string? password = certificate?.File == null ? null : WindowsCertificates.ReadPassword(certificate);
				if (certificate == null || certificate.File != null && password == null)
					throw new PublishException(ICSharpCode.Core.StringParser.Parse("${res:Publishing.Error.NoCertificate}"));
				// Windows takes the package only when both names are the same
				properties.Add(PublishRun.Property("MsixPublisher", certificate.Subject));
				if (certificate.File == null) {
					properties.Add(PublishRun.Property("PackageCertificateThumbprint", thumbprint));
					run.Report("${res:Publishing.Msix.TokenHint}");
				} else {
					properties.Add(PublishRun.Property("PackageCertificateKeyFile", certificate.File));
					// MSBuild reads it as the property of this name
					environment = new() { ["PackageCertificatePassword"] = password! };
				}
				if (run.Values[TimeStamp].Length > 0)
					properties.Add(PublishRun.Property("AppxPackageSigningTimestampServerUrl", run.Values[TimeStamp]));
			}
			string output = await run.PublishAsync(framework, run.Values[PublishFields.Runtime], properties, environment).ConfigureAwait(false);
			string package = DotNetPublishProvider.FindResult(output, "*.msix");
			return new[] { run.MoveToFolder(package, FileNameOf(run, ".msix")) };
		}

		/// <summary>With version and processor, as there are several.</summary>
		static string FileNameOf(PublishRun run, string extension) =>
			Regex.Replace(run.Values[PublishFields.Title], @"[\\/:*?""<>|]", "-") + "-" + run.Values[PublishFields.Version] + "-" + run.Values[PublishFields.Runtime].Split('-')[^1] + extension;
	}

	/// <summary>A package for Debian and Ubuntu.</summary>
	sealed class DebFormat(MSBuildBasedProject project, string framework, bool isSupported) : PublishFormat
	{
		public override string Id => "deb";

		public override string Title => "${res:Publishing.Deb.Title}";

		public override string? Problem => !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS() ? "${res:Publishing.Error.UnixOnly}" : !isSupported ? "${res:Publishing.Error.OldSdk}" : null;

		public override IReadOnlyList<PublishField> CreateFields() => PublishFields.CreateApplication(project, framework).Concat(new PublishField[] {
			new("Maintainer", "${res:Publishing.Deb.Maintainer}") {
				Property = "DebMaintainer", Value = project.GetEvaluatedProperty("DebMaintainer", framework), Hint = "${res:Publishing.Deb.MaintainerHint}",
				Check = value => Regex.IsMatch(value, @"^[^<>\r\n]+ <[^<>@\s]+@[^<>@\s]+>$") ? null : "${res:Publishing.Error.BadMaintainer}",
			},
			PublishFields.CreateRuntime("linux"),
		}).ToList();

		public override async Task<IReadOnlyList<string>> PublishAsync(PublishRun run, CancellationToken cancellationToken)
		{
			string output = await run.PublishAsync(framework, run.Values[PublishFields.Runtime], new[] { PublishRun.Property("PackageFormat", "deb") }).ConfigureAwait(false);
			// Its name has a fixed form: name_version_processor
			return new[] { run.MoveToFolder(DotNetPublishProvider.FindResult(output, "*.deb")) };
		}
	}

	/// <summary>A bundle for Google Play or a file for direct installation.</summary>
	sealed class AndroidFormat(MSBuildBasedProject project, string framework) : PublishFormat
	{
		const string Package = "Package", Key = "Key", StorePassword = "StorePassword", KeyPassword = "KeyPassword";

		public override string Id => "android";

		public override string Title => "${res:Publishing.Android.Title}";

		public override IReadOnlyList<PublishField> CreateFields()
		{
			// Only a key without kept passwords asks for them
			Func<PublishValues, bool> asks = values => KeyOf(values) is { HasPasswords: false };
			return PublishFields.CreateApplication(project, framework, withBuildNumber: true, isAndroid: true).Concat(new PublishField[] {
				new(Package, "${res:Publishing.Android.Package}", PublishFieldKind.Choice) {
					Value = "aab",
					Choices = () => new PublishChoice[] { new("aab", "${res:Publishing.Android.Aab}"), new("apk", "${res:Publishing.Android.Apk}") },
				},
				new(Key, "${res:Publishing.Msix.Certificate}", PublishFieldKind.Choice) {
					Value = AndroidSigningKeys.All is [var only] ? only.Id : "", Hint = "${res:Publishing.Android.KeyHint}",
					Choices = () => AndroidSigningKeys.All.Select(key => new PublishChoice(key.Id, key.ToString())).Prepend(new PublishChoice("", "${res:Publishing.Android.TestKey}")).ToList(),
					Action = new PublishFieldAction("Icons.16x16.Add", "${res:Publishing.Key.AddAndroid}", SigningKeyWindow.AskForAndroid),
				},
				new(StorePassword, "${res:Publishing.Android.StorePassword}", PublishFieldKind.Secret) { IsUsed = asks, Check = value => value.Length == 0 ? "${res:Publishing.Error.NoPassword}" : null },
				new(KeyPassword, "${res:Publishing.Android.KeyPassword}", PublishFieldKind.Secret) { IsUsed = asks, Hint = "${res:Publishing.Android.KeyPasswordHint}" },
			}).ToList();
		}

		static AndroidSigningKey? KeyOf(PublishValues values) => AndroidSigningKeys.All.FirstOrDefault(key => key.Id == values[Key]);

		public override async Task<IReadOnlyList<string>> PublishAsync(PublishRun run, CancellationToken cancellationToken)
		{
			string package = run.Values[Package];
			var properties = new List<string> { PublishRun.Property("AndroidPackageFormat", package) };
			Dictionary<string, string>? environment = null;
			if (run.Values[Key].Length > 0) {
				// Never the key for tests in place of one that is gone
				var key = KeyOf(run.Values) ?? throw new PublishException(ICSharpCode.Core.StringParser.Parse("${res:Publishing.Error.KeyGone}"));
				if (!File.Exists(key.File))
					throw new PublishException(string.Format(ICSharpCode.Core.StringParser.Parse("${res:Publishing.Error.NoFile}"), key.File));
				string entered = run.Values[StorePassword];
				var passwords = key.HasPasswords ? AndroidSigningKeys.ReadPasswords(key) ?? throw new PublishException(ICSharpCode.Core.StringParser.Parse("${res:Publishing.Error.PasswordGone}"))
					: new AndroidKeyPasswords(entered, run.Values[KeyPassword] is { Length: > 0 } own ? own : entered);
				environment = new() { ["OD_ANDROID_STORE_PASSWORD"] = passwords.Store, ["OD_ANDROID_KEY_PASSWORD"] = passwords.Key };
				properties.AddRange(new[] {
					PublishRun.Property("AndroidKeyStore", "true"), PublishRun.Property("AndroidSigningKeyStore", key.File), PublishRun.Property("AndroidSigningKeyAlias", key.Alias),
					PublishRun.Property("AndroidSigningStorePass", "env:OD_ANDROID_STORE_PASSWORD"), PublishRun.Property("AndroidSigningKeyPass", "env:OD_ANDROID_KEY_PASSWORD"),
				});
			}
			string output = await run.PublishAsync(framework, null, properties, environment).ConfigureAwait(false);
			// Beside the signed one there may be the unsigned one
			return new[] { run.MoveToFolder(DotNetPublishProvider.FindResult(output, "*-Signed." + package, "*." + package), run.Values[PublishFields.ApplicationId] + "-" + run.Values[PublishFields.Version] + "." + package) };
		}
	}

	/// <summary>A folder for any web server.</summary>
	sealed class BrowserFormat(string framework) : PublishFormat
	{
		public override string Id => "browser";

		public override string Title => "${res:Publishing.Browser.Title}";

		public override IReadOnlyList<PublishField> CreateFields() => Array.Empty<PublishField>();

		public override async Task<IReadOnlyList<string>> PublishAsync(PublishRun run, CancellationToken cancellationToken)
		{
			string output = Path.Combine(await run.PublishAsync(framework, null, Array.Empty<string>()).ConfigureAwait(false), "wwwroot");
			if (!Directory.Exists(output))
				throw new PublishException(ICSharpCode.Core.StringParser.Parse("${res:Publishing.Error.NoResult}"));
			return new[] { run.MoveToFolder(output, Path.GetFileNameWithoutExtension(run.ProjectFile) + "-web") };
		}
	}
}
