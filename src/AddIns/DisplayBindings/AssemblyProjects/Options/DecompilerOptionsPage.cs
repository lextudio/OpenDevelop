#nullable enable
using System;
using System.Collections.Generic;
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
			SwitchCategories().Prepend(DebuggingSetting()).Prepend(LanguageVersionSetting()).ToArray()) { Order = 1 };

		static IEnumerable<ExternalSetting> SwitchCategories()
			=> DecompilerChoices.AllSwitches.GroupBy(s => s.Category).Select(category => {
				// ILSpy names a category by its C# version, or by a key of its own strings.
				bool named = category.Key.StartsWith("DecompilerSettings.", StringComparison.Ordinal);
				string id = named ? Id(category.Key["DecompilerSettings.".Length..].Replace("Options", "").Replace("FSpecific", "FSharp"))
					: "csharp" + category.Key.Split(' ')[1].Replace('.', '_');
				return (ExternalSetting)new ExternalSetting.Category(id, named ? "${res:Dialog.Options.Decompiler.Category." + id + "}" : category.Key,
					category.Select(s => Switch(s.Name)).ToArray());
			});

		static string Id(string name) => char.ToLowerInvariant(name[0]) + name[1..];

		static ExternalSetting Switch(string name)
		{
			var setting = InProcessSettings.Boolean(Id(name), "${res:Dialog.Options.Decompiler." + name + "}",
				() => DecompilerOptions.Current.Get(name), value => DecompilerOptions.Current = DecompilerOptions.Current.With(name, value));
			setting.DefaultValue = DecompilerChoices.Default.Get(name);
			return setting;
		}

		static ExternalSetting DebuggingSetting()
		{
			var setting = InProcessSettings.Boolean("decompileWhileDebugging", "${res:Dialog.Options.Decompiler.DecompileWhileDebugging}",
				() => DecompilerOptions.DecompileWhileDebugging, value => DecompilerOptions.DecompileWhileDebugging = value);
			setting.DefaultValue = true;
			return setting;
		}

		static ExternalSetting LanguageVersionSetting()
		{
			var setting = InProcessSettings.Choice("languageVersion", "${res:Dialog.Options.Decompiler.LanguageVersion}",
				() => DecompilerChoices.LanguageVersions.Select(version => new EnumSettingEntry(version.Name, version.Label))
					.Prepend(new EnumSettingEntry(DecompilerChoices.Latest, StringParser.Parse("${res:Dialog.Options.Decompiler.LanguageVersionLatest}"))).ToArray(),
				() => DecompilerOptions.Current.LanguageVersionName,
				value => DecompilerOptions.Current = DecompilerOptions.Current with { LanguageVersionName = value });
			setting.Description = "${res:Dialog.Options.Decompiler.Description}";
			setting.DefaultValue = DecompilerChoices.Latest;
			return setting;
		}
	}
}
