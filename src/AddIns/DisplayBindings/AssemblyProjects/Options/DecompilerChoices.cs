#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// What the user chose for decompiled code: a C# version, and the switches of the decompiler that are not as that version has them. Names that
	/// this decompiler does not know, because an older or newer OpenDevelop wrote them, are kept and have no effect.
	/// </summary>
	/// <param name="LanguageVersionName">A name of <see cref="ICSharpCode.Decompiler.CSharp.LanguageVersion"/>.</param>
	/// <param name="Switches">Names of properties of <see cref="DecompilerSettings"/> with their values.</param>
	public sealed record DecompilerChoices(string LanguageVersionName, IReadOnlyDictionary<string, bool> Switches)
	{
		public const string Latest = nameof(ICSharpCode.Decompiler.CSharp.LanguageVersion.Latest);

		/// <summary>One level of indentation; a tab is the decompiler's own.</summary>
		public string Indentation { get; init; } = "\t";

		const string IndentationPrefix = "indent=";

		/// <summary>The newest C# and nothing changed.</summary>
		public static DecompilerChoices Default { get; } = new(Latest, new Dictionary<string, bool>());

		static readonly Dictionary<string, PropertyInfo> properties = typeof(DecompilerSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(p => p.PropertyType == typeof(bool) && p.CanWrite && p.GetCustomAttribute<BrowsableAttribute>()?.Browsable != false
				// Not a choice: the IDE handles SDK-style projects only.
				&& p.Name != nameof(DecompilerSettings.UseSdkStyleProjectFormat))
			.ToDictionary(p => p.Name, StringComparer.Ordinal);

		/// <summary>Every switch of the decompiler with ILSpy's category for it: the C# versions in their order, then the others.</summary>
		public static IReadOnlyList<(string Name, string Category)> AllSwitches { get; } = properties.Values
			.Select(p => (p.Name, Category: p.GetCustomAttribute<CategoryAttribute>()?.Category ?? "DecompilerSettings.Other"))
			.OrderBy(s => CategoryVersion(s.Category)).ThenBy(s => s.Category, StringComparer.Ordinal).ThenBy(s => s.Name, StringComparer.Ordinal).ToArray();

		/// <summary>The C# version of a category such as "C# 7.3 / VS 2017.7", and more than any for one that is not of a version.</summary>
		static double CategoryVersion(string category)
			=> category.StartsWith("C# ", StringComparison.Ordinal) && double.TryParse(category.Split(' ')[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double version)
				? version : double.MaxValue;

		/// <summary>The versions to choose from, newest first, without <see cref="Latest"/>. Two names for one version are one entry.</summary>
		public static IReadOnlyList<(string Name, string Label)> LanguageVersions { get; } = Enum.GetNames<LanguageVersion>()
			.Where(name => name.StartsWith("CSharp", StringComparison.Ordinal))
			.OrderByDescending(name => (int)Enum.Parse<LanguageVersion>(name))
			.Select(name => (name, "C# " + VersionNumber(Enum.Parse<LanguageVersion>(name)))).ToArray();

		public LanguageVersion LanguageVersion
			=> Enum.TryParse(LanguageVersionName, out LanguageVersion version) && Enum.IsDefined(version) ? version : LanguageVersion.Latest;

		/// <summary>The version as the C# compiler's LangVersion.</summary>
		public string LanguageVersionText => LanguageVersion >= LanguageVersion.Preview ? "preview" : VersionNumber(LanguageVersion);

		/// <summary>1, 7.3, 14.0: one to seven are stored as they are, the later ones times one hundred plus the minor version.</summary>
		static string VersionNumber(LanguageVersion version)
			=> (int)version < 100 ? ((int)version).ToString(CultureInfo.InvariantCulture) : string.Create(CultureInfo.InvariantCulture, $"{(int)version / 100}.{(int)version % 100}");

		/// <summary>New settings for the decompiler; the caller may change them.</summary>
		public DecompilerSettings CreateSettings()
		{
			// The version only sets the switches, so it comes first.
			var settings = new DecompilerSettings(LanguageVersion) { UseSdkStyleProjectFormat = true };
			foreach (var (name, value) in Switches)
				if (properties.TryGetValue(name, out var property))
					property.SetValue(settings, value);
			settings.CSharpFormattingOptions.IndentationString = Indentation;
			return settings;
		}

		/// <summary>The same for the same settings in every process, and another one for any other.</summary>
		public string Fingerprint {
			get {
				var defaults = new DecompilerSettings(LanguageVersion);
				var changed = Switches.Where(item => properties.TryGetValue(item.Key, out var property) && (bool)property.GetValue(defaults)! != item.Value)
					.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => item.Key + "=" + (item.Value ? "1" : "0"));
				var parts = changed.Prepend(((int)LanguageVersion).ToString(CultureInfo.InvariantCulture));
				// Tabs and spaces, counted; nothing for one tab, so that the files of an earlier OpenDevelop are still found.
				if (Indentation != "\t")
					parts = parts.Append(IndentationPrefix + Indentation.Count(c => c == '\t').ToString(CultureInfo.InvariantCulture) + "," + Indentation.Count(c => c == ' ').ToString(CultureInfo.InvariantCulture));
				return string.Join(";", parts);
			}
		}

		/// <summary>The choices a <see cref="Fingerprint"/> stands for; null when it was not made by this version of the decompiler.</summary>
		public static DecompilerChoices? FromFingerprint(string fingerprint)
		{
			var parts = fingerprint.Split(';');
			if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int version) || Enum.GetName((LanguageVersion)version) is not { } name)
				return null;
			string indentation = "\t";
			if (parts[^1].StartsWith(IndentationPrefix, StringComparison.Ordinal)) {
				if (parts[^1][IndentationPrefix.Length..].Split(',') is not [var first, var second] || !int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out int tabs)
					|| !int.TryParse(second, NumberStyles.None, CultureInfo.InvariantCulture, out int spaces) || tabs > 99 || spaces > 99)
					return null;
				indentation = new string('\t', tabs) + new string(' ', spaces);
				parts = parts[..^1];
			}
			var choices = Parse(name, parts.Skip(1).Select(part => part.EndsWith("=1", StringComparison.Ordinal) ? part[..^1] + "True" : part.EndsWith("=0", StringComparison.Ordinal) ? part[..^1] + "False" : part)) with { Indentation = indentation };
			return choices.Fingerprint == fingerprint ? choices : null;
		}

		public bool Get(string name) => (bool)Property(name).GetValue(CreateSettings())!;

		/// <summary>The same choices with one switch changed. A switch that is as its version has it is not kept.</summary>
		public DecompilerChoices With(string name, bool value)
		{
			var switches = new Dictionary<string, bool>(Switches, StringComparer.Ordinal);
			if ((bool)Property(name).GetValue(new DecompilerSettings(LanguageVersion))! == value)
				switches.Remove(name);
			else
				switches[name] = value;
			return this with { Switches = switches };
		}

		/// <summary>Gives <paramref name="settings"/> the values these choices have for the switches <paramref name="names"/>, or for all.</summary>
		public void CopyTo(DecompilerSettings settings, IEnumerable<string>? names = null)
		{
			var chosen = CreateSettings();
			foreach (string name in names ?? properties.Keys)
				if (properties.TryGetValue(name, out var property) && (bool)property.GetValue(chosen)! is var value && (bool)property.GetValue(settings)! != value)
					property.SetValue(settings, value);
		}

		/// <summary>The same C# version with all switches as <paramref name="settings"/> has them.</summary>
		public DecompilerChoices WithAll(DecompilerSettings settings)
			=> properties.Values.Aggregate(this, (choices, property) => choices.With(property.Name, (bool)property.GetValue(settings)!));

		static PropertyInfo Property(string name) => properties.TryGetValue(name, out var property) ? property : throw new ArgumentException("The decompiler has no switch " + name, nameof(name));

		/// <summary>One line per switch: its name, "=" and True or False.</summary>
		public IEnumerable<string> FormatSwitches() => Switches.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => item.Key + "=" + item.Value);

		public static DecompilerChoices Parse(string? languageVersionName, IEnumerable<string> switches)
		{
			var values = new Dictionary<string, bool>(StringComparer.Ordinal);
			foreach (string text in switches)
				if (text.Split('=') is [{ Length: > 0 } name, var value] && bool.TryParse(value, out bool on))
					values[name] = on;
			return new DecompilerChoices(string.IsNullOrEmpty(languageVersionName) ? Latest : languageVersionName, values);
		}

		/// <summary>
		/// What somebody chose in the ILSpy add-in that this one replaces, from its settings file; null when there is nothing but its defaults.
		/// Only the switches in <paramref name="names"/> are taken. The file lists all of them as the newest version has them, whatever version was
		/// chosen: one that is on there and off in the chosen version is no choice.
		/// </summary>
		public static DecompilerChoices? FromILSpy(XElement root, IEnumerable<string> names)
		{
			var section = root.Element("DecompilerSettings");
			string? version = (string?)root.Element("SessionSettings")?.Element("FilterSettings")?.Element("LanguageVersion");
			// ILSpy stores the newest version by its name; who had that wants the newest one here too.
			if (!Enum.TryParse(version, out LanguageVersion parsed) || !Enum.IsDefined(parsed) || parsed >= LanguageVersion.CSharp14_0)
				version = Latest;
			var choices = new DecompilerChoices(version!, new Dictionary<string, bool>());
			DecompilerSettings newest = new(), chosen = new(choices.LanguageVersion);
			foreach (string name in names)
				if (bool.TryParse((string?)section?.Attribute(name), out bool value)
					&& !(value && (bool)Property(name).GetValue(newest)! && !(bool)Property(name).GetValue(chosen)!))
					choices = choices.With(name, value);
			return choices.LanguageVersionName == Latest && choices.Switches.Count == 0 ? null : choices;
		}
	}
}
