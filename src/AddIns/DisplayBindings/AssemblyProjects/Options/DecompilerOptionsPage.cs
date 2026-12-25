#nullable enable
using System.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>Tools &gt; Options &gt; Decompiler.</summary>
	[Contribution]
	public sealed class DecompilerOptionsPage : ExternalSettingsProvider
	{
		static SettingCategory Category { get; } = new("decompiler", "${res:Dialog.Options.Decompiler}");

		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("decompilerOptions", "${res:Dialog.Options.Decompiler}", Category,
			DecompilerOptions.Switches.Select(name => (ExternalSetting)InProcessSettings.Boolean(char.ToLowerInvariant(name[0]) + name[1..], "${res:Dialog.Options.Decompiler." + name + "}",
				() => DecompilerOptions.Current.Get(name), value => DecompilerOptions.Current = DecompilerOptions.Current.With(name, value)))
			.Append(InProcessSettings.Boolean("decompileWhileDebugging", "${res:Dialog.Options.Decompiler.DecompileWhileDebugging}",
				() => DecompilerOptions.DecompileWhileDebugging, value => DecompilerOptions.DecompileWhileDebugging = value))
			.Prepend(LanguageVersionSetting()).ToArray()) { Order = 1 };

		static ExternalSetting LanguageVersionSetting()
		{
			var setting = InProcessSettings.Choice("languageVersion", "${res:Dialog.Options.Decompiler.LanguageVersion}",
				() => DecompilerChoices.LanguageVersions.Select(version => new EnumSettingEntry(version.Name, version.Label))
					.Prepend(new EnumSettingEntry(DecompilerChoices.Latest, StringParser.Parse("${res:Dialog.Options.Decompiler.LanguageVersionLatest}"))).ToArray(),
				() => DecompilerOptions.Current.LanguageVersionName,
				value => DecompilerOptions.Current = DecompilerOptions.Current with { LanguageVersionName = value });
			setting.Description = "${res:Dialog.Options.Decompiler.Description}";
			return setting;
		}
	}
}
