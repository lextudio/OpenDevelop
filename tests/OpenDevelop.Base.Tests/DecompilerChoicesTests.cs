using System.IO;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using OpenDevelop.AssemblyProjects;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class DecompilerChoicesTests
{
	static readonly string[] none = [];

	[Fact]
	public void AFingerprintGivesTheChoicesBack()
	{
		var changed = DecompilerChoices.Default.With(nameof(DecompilerSettings.AlwaysUseBraces), !DecompilerChoices.Default.Get(nameof(DecompilerSettings.AlwaysUseBraces)))
			.With(nameof(DecompilerSettings.AggressiveInlining), true);
		foreach (var choices in new[] { DecompilerChoices.Default, changed, DecompilerChoices.Parse("CSharp7_3", ["AlwaysUseGlobal=True"]) })
			Assert.Equal(choices.Fingerprint, DecompilerChoices.FromFingerprint(choices.Fingerprint)?.Fingerprint);
		Assert.Null(DecompilerChoices.FromFingerprint(""));
		Assert.Null(DecompilerChoices.FromFingerprint("99"));
		Assert.Null(DecompilerChoices.FromFingerprint(changed.Fingerprint + ";NoSuchSwitch=1"));
	}

	[Fact]
	public void TheVersionSetsTheSwitches_AndTheUsersOwnComeAfterIt()
	{
		var old = DecompilerChoices.Parse("CSharp5", none);
		Assert.False(old.CreateSettings().StringInterpolation);
		Assert.True(old.With(nameof(DecompilerSettings.StringInterpolation), true).CreateSettings().StringInterpolation);
		Assert.True(DecompilerChoices.Default.CreateSettings().StringInterpolation);
		Assert.Equal("5", old.LanguageVersionText);
		Assert.Equal("7.3", DecompilerChoices.Parse("CSharp7_3", none).LanguageVersionText);
		Assert.Equal("14.0", DecompilerChoices.Parse("CSharp14_0", none).LanguageVersionText);
		Assert.Equal("preview", DecompilerChoices.Default.LanguageVersionText);
	}

	[Fact]
	public void ILSpysOptions_TakeAndGiveBackEverySwitch()
	{
		var choices = DecompilerChoices.Parse("CSharp5", ["AlwaysUseGlobal=True", "NoSuchSwitch=True"]);
		var settings = new DecompilerSettings();
		choices.CopyTo(settings, [nameof(DecompilerSettings.AlwaysUseGlobal), "NoSuchSwitch"]);
		Assert.True(settings.AlwaysUseGlobal);
		Assert.True(settings.StringInterpolation);
		choices.CopyTo(settings);
		Assert.False(settings.StringInterpolation);

		// Unchanged in the dialog: nothing is stored that only follows from the version.
		Assert.Equal(choices.FormatSwitches(), choices.WithAll(settings).FormatSwitches());
		settings.ForEachStatement = false;
		Assert.Equal(["AlwaysUseGlobal=True", "ForEachStatement=False", "NoSuchSwitch=True"], choices.WithAll(settings).FormatSwitches());
	}

	[Fact]
	public void ASwitchThatIsAsTheVersionHasIt_IsNotStored()
	{
		var changed = DecompilerChoices.Default.With(nameof(DecompilerSettings.AlwaysUseBraces), false);
		Assert.Equal(["AlwaysUseBraces=False"], changed.FormatSwitches());
		Assert.NotEqual(DecompilerChoices.Default.Fingerprint, changed.Fingerprint);
		var back = changed.With(nameof(DecompilerSettings.AlwaysUseBraces), true);
		Assert.Empty(back.FormatSwitches());
		Assert.Equal(DecompilerChoices.Default.Fingerprint, back.Fingerprint);
	}

	[Fact]
	public void UnknownNamesAreKept_AndChangeNothing()
	{
		var choices = DecompilerChoices.Parse("CSharp99_0", ["NotYetInvented=True", "AlwaysUseBraces=False", "nonsense", "=True", "AlsoNonsense=maybe"]);
		Assert.Equal("CSharp99_0", choices.LanguageVersionName);
		Assert.Equal(LanguageVersion.Latest, choices.LanguageVersion);
		Assert.Equal(["AlwaysUseBraces=False", "NotYetInvented=True"], choices.FormatSwitches());
		Assert.Equal(DecompilerChoices.Default.With("AlwaysUseBraces", false).Fingerprint, choices.Fingerprint);
		Assert.Equal(["AlwaysUseBraces=False", "NotYetInvented=True", "SortCustomAttributes=True"], choices.With("SortCustomAttributes", true).FormatSwitches());
	}

	[Fact]
	public void TheFingerprint_DoesNotDependOnTheOrder()
	{
		var one = DecompilerChoices.Default.With("SortCustomAttributes", true).With("AlwaysUseGlobal", true);
		var other = DecompilerChoices.Default.With("AlwaysUseGlobal", true).With("SortCustomAttributes", true);
		Assert.Equal(one.Fingerprint, other.Fingerprint);
		Assert.NotEqual(one.Fingerprint, DecompilerChoices.Parse("CSharp7", one.FormatSwitches()).Fingerprint);
	}

	[Fact]
	public void TheVersionsToChoose_AreEachThereOnce()
	{
		var versions = DecompilerChoices.LanguageVersions;
		Assert.Equal(versions.Count, versions.Select(v => v.Label).Distinct().Count());
		Assert.Contains(("CSharp7_3", "C# 7.3"), versions);
		Assert.Equal(("CSharp1", "C# 1"), versions[^1]);
	}

	[Theory]
	[InlineData("CSharp7_3", "False", "CSharp7_3", new[] { "AlwaysUseBraces=False" })]
	[InlineData("CSharp15_0", "False", "Latest", new[] { "AlwaysUseBraces=False" })]
	[InlineData("CSharp7_3", "True", "CSharp7_3", new string[0])]
	public void WhatWasChosenInILSpy_IsTakenOver(string version, string braces, string expectedVersion, string[] expectedSwitches)
	{
		var choices = DecompilerChoices.FromILSpy(ILSpy(version, braces), ["AlwaysUseBraces", "SortCustomAttributes"]);
		Assert.NotNull(choices);
		Assert.Equal(expectedVersion, choices.LanguageVersionName);
		Assert.Equal(expectedSwitches, choices.FormatSwitches());
	}

	[Fact]
	public void ILSpysDefaults_AreNoChoice()
	{
		Assert.Null(DecompilerChoices.FromILSpy(ILSpy("CSharp14_0", "True"), ["AlwaysUseBraces"]));
		Assert.Null(DecompilerChoices.FromILSpy(new XElement("ILSpy"), ["AlwaysUseBraces"]));
	}

	[Fact]
	public void AnOldVersionChosenInILSpy_KeepsItsSwitches()
	{
		// ILSpy writes all switches as the newest version has them, and one that was turned off.
		var root = ILSpy("CSharp5", "True");
		root.Element("DecompilerSettings")!.Add(new XAttribute("RecordClasses", "true"), new XAttribute("AsyncAwait", "false"));
		var choices = DecompilerChoices.FromILSpy(root, DecompilerChoices.AllSwitches.Select(s => s.Name));
		Assert.NotNull(choices);
		Assert.Equal(["AsyncAwait=False"], choices.FormatSwitches());
		Assert.False(choices.Get("RecordClasses"));
	}

	[Fact]
	public void AProjectIsAlwaysWrittenInSdkStyle()
	{
		Assert.True(DecompilerChoices.Parse(DecompilerChoices.Latest, ["UseSdkStyleProjectFormat=False"]).CreateSettings().UseSdkStyleProjectFormat);
		Assert.DoesNotContain(DecompilerChoices.AllSwitches, s => s.Name == "UseSdkStyleProjectFormat");
	}

	[Fact]
	public void TheOptionsPageOffersEverySwitchOfTheDecompilerWithItsDefaultAndName()
	{
		var top = new DecompilerOptionsPage().ExternalSettingsProviderConfiguration.Settings;
		var switches = top.OfType<OpenDevelop.Extensibility.Settings.ExternalSetting.Category>().SelectMany(c => c.Settings)
			.Cast<OpenDevelop.Extensibility.Settings.ExternalSetting.Boolean>().ToArray();

		Assert.Equal(DecompilerChoices.AllSwitches.Count, switches.Length);
		Assert.True(switches.Length > 100);
		Assert.All(switches, s => Assert.True(s.HasDefaultValue));
		// The ids the page had when it offered a few switches only.
		Assert.Contains(switches, s => s.Id == "alwaysUseBraces");
		Assert.Contains(switches, s => s.Id == "removeDeadStores");

		string root = AppContext.BaseDirectory;
		while (!File.Exists(Path.Combine(root, "OpenDevelop.Mvp.slnx")))
			root = Path.GetDirectoryName(root)!;
		// The add-in's own texts, and those that stand with the IDE's.
		var strings = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, string>>(
			File.ReadAllText(Path.Combine(root, "src", "AddIns", "DisplayBindings", "AssemblyProjects", ".vsextension", "string-resources.json")))!;
		foreach (var data in System.Xml.Linq.XElement.Load(Path.Combine(root, "data", "resources", "StringResources.resx")).Elements("data"))
			strings.TryAdd((string)data.Attribute("name")!, (string)data.Element("value")!);
		Assert.All(switches.Select(s => s.DisplayName).Concat(top.Select(s => s.DisplayName)).Where(n => n.StartsWith("${res:", StringComparison.Ordinal)),
			n => Assert.True(strings.ContainsKey(n[6..^1]), n));
	}

	[Fact]
	public void TheDisplayPageOffersTheElevenWithTheirDefaultsAndNames()
	{
		var top = new DecompilerDisplayOptionsPage().ExternalSettingsProviderConfiguration.Settings;
		var groups = top.Cast<OpenDevelop.Extensibility.Settings.ExternalSetting.Category>().ToArray();
		var settings = groups.SelectMany(c => c.Settings).ToArray();

		Assert.Equal(11, settings.Length);
		Assert.All(settings, s => Assert.True(s switch {
			OpenDevelop.Extensibility.Settings.ExternalSetting.Boolean flag => flag.HasDefaultValue,
			OpenDevelop.Extensibility.Settings.ExternalSetting.Integer size => size.HasDefaultValue,
			_ => false
		}));

		string root = AppContext.BaseDirectory;
		while (!File.Exists(Path.Combine(root, "OpenDevelop.Mvp.slnx")))
			root = Path.GetDirectoryName(root)!;
		var strings = System.Xml.Linq.XElement.Load(Path.Combine(root, "data", "resources", "StringResources.resx")).Elements("data")
			.Select(data => (string)data.Attribute("name")!).ToHashSet();
		Assert.All(groups.Select(g => g.DisplayName).Concat(settings.Select(s => s.DisplayName)), n => Assert.Contains(n[6..^1], strings));
	}

	static XElement ILSpy(string version, string braces) => new("ILSpy",
		new XElement("SessionSettings", new XElement("FilterSettings", new XElement("LanguageVersion", version))),
		new XElement("DecompilerSettings", new XAttribute("AlwaysUseBraces", braces), new XAttribute("StringInterpolation", "false")));

	[Fact]
	public void EveryOptionOfILSpysDialogHasAText()
	{
		var settings = new ICSharpCode.ILSpyX.Settings.DecompilerSettings();
		var options = typeof(DecompilerSettings).GetProperties().Where(p => p.GetCustomAttribute<BrowsableAttribute>()?.Browsable != false)
			.Select(p => new ICSharpCode.ILSpy.Options.DecompilerSettingsItemViewModel(p, settings)).ToArray();
		Assert.NotEmpty(options);
		// The dialog shows the name of a text that is missing.
		Assert.Empty(options.Where(o => o.Description.StartsWith("DecompilerSettings.") || o.Property.GetCustomAttribute<DescriptionAttribute>() == null || o.Category.StartsWith("DecompilerSettings."))
			.Select(o => o.Category + ": " + o.Description));
	}
}
