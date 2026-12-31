#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using ICSharpCode.Core;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// The stored <see cref="DecompilerChoices"/>. <see cref="OpenAssemblies"/> decompiles the open assemblies again when they change. The debugger's symbols for decompiled code are made
	/// with the same ones.
	/// </summary>
	static class DecompilerOptions
	{
		/// <summary>The switches offered on the options page: all of the decompiler's.</summary>
		internal static readonly string[] Switches = DecompilerChoices.AllSwitches.Select(s => s.Name).ToArray();

		// The switches that are the user's to choose whatever the C# version; <see cref="ApplyTo"/> gives these, and what was changed besides.
		static readonly string[] Unversioned = {
			nameof(DecompilerSettings.UsingDeclarations),
			nameof(DecompilerSettings.AlwaysUseGlobal),
			nameof(DecompilerSettings.AlwaysQualifyMemberReferences),
			nameof(DecompilerSettings.AlwaysCastTargetsOfExplicitInterfaceImplementationCalls),
			nameof(DecompilerSettings.AlwaysUseBraces),
			nameof(DecompilerSettings.SeparateLocalVariableDeclarations),
			nameof(DecompilerSettings.AggressiveInlining),
			nameof(DecompilerSettings.AlwaysMoveInitializer),
			nameof(DecompilerSettings.AlwaysShowEnumMemberValues),
			nameof(DecompilerSettings.ShowXmlDocumentation),
			nameof(DecompilerSettings.CheckForOverflowUnderflow),
			nameof(DecompilerSettings.SortCustomAttributes),
			nameof(DecompilerSettings.RemoveDeadCode),
			nameof(DecompilerSettings.RemoveDeadStores),
		};

		const string VersionProperty = "LanguageVersion", SwitchesProperty = "Switches", DebuggingProperty = "DecompileWhileDebugging", DisplayProperty = "Display";

		static Properties Properties => ServiceSingleton.GetRequiredService<IPropertyService>().NestedProperties("DecompilerOptions");

		/// <summary>Whether the debugger gets symbols for modules without any. Off, nothing is decompiled while debugging.</summary>
		internal static bool DecompileWhileDebugging {
			get => Properties.Get(DebuggingProperty, true);
			set => Properties.Set(DebuggingProperty, value);
		}

		internal static DecompilerChoices Current {
			get => Load();
			set {
				bool changed = value.Fingerprint != Load().Fingerprint;
				Save(value);
				if (changed)
					Changed?.Invoke();
			}
		}

		/// <summary>The options of the Display page; what of them changes the text is part of <see cref="Current"/> too.</summary>
		internal static DecompilerDisplayChoices Display {
			get {
				var properties = Properties;
				if (properties.Contains(DisplayProperty))
					return DecompilerDisplayChoices.Parse(properties.GetList<string>(DisplayProperty));
				// Once, also for who has switches of our own already: from ILSpy's file.
				var choices = ReadILSpySettings(DecompilerDisplayChoices.FromILSpy) ?? new DecompilerDisplayChoices();
				properties.SetList(DisplayProperty, choices.Format());
				return choices;
			}
			set {
				var before = Display;
				if (value == before)
					return;
				Properties.SetList(DisplayProperty, value.Format());
				DisplayChanged?.Invoke();
				if (value.IndentationString != before.IndentationString)
					Changed?.Invoke();
			}
		}

		/// <summary><see cref="Display"/> has other values than before.</summary>
		internal static event Action? DisplayChanged;

		/// <summary><see cref="Current"/> gives other code than before. An options page that is saved raises it for each of its switches.</summary>
		internal static event Action? Changed;

		/// <summary>
		/// Gives <paramref name="settings"/> the switches that belong to no C# version and what was changed besides, and returns it. The C# version, and what
		/// only follows from it, is not among them.
		/// </summary>
		internal static T ApplyTo<T>(T settings) where T : DecompilerSettings
		{
			var choices = Current;
			choices.CopyTo(settings, Unversioned.Union(choices.Switches.Keys));
			settings.CSharpFormattingOptions.IndentationString = choices.Indentation;
			return settings;
		}

		static DecompilerChoices Load()
		{
			var properties = Properties;
			if (properties.Contains(VersionProperty))
				return DecompilerChoices.Parse(properties.Get(VersionProperty, DecompilerChoices.Latest), properties.GetList<string>(SwitchesProperty)) with { Indentation = Display.IndentationString };
			// Once: from now on there is a value of our own.
			var choices = ReadILSpySettings(root => DecompilerChoices.FromILSpy(root, Switches)) ?? DecompilerChoices.Default;
			Save(choices);
			return choices with { Indentation = Display.IndentationString };
		}

		static void Save(DecompilerChoices value)
		{
			var properties = Properties;
			properties.Set(VersionProperty, value.LanguageVersionName);
			properties.SetList(SwitchesProperty, value.FormatSwitches());
		}

		static T? ReadILSpySettings<T>(Func<XElement, T?> read) where T : class
		{
			// Where the ILSpy add-in kept them. A test run never reads the user's.
			string? file = ILSpySettingsFile.Isolated ?? (Environment.GetEnvironmentVariable("OD_TEST_MODE") == "1" ? null : ILSpySettingsFile.OfTheUser);
			if (string.IsNullOrEmpty(file) || !File.Exists(file))
				return null;
			try {
				return XDocument.Load(file).Root is { } root ? read(root) : null;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException) {
				LoggingService.Warn("Could not read the settings of ILSpy", ex);
				return null;
			}
		}
	}
}
