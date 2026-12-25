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
		/// <summary>The switches offered on the options page. <see cref="DecompilerChoices"/> takes any other too; ILSpy's options offer all.</summary>
		internal static readonly string[] Switches = {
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

		const string VersionProperty = "LanguageVersion", SwitchesProperty = "Switches", DebuggingProperty = "DecompileWhileDebugging";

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

		/// <summary><see cref="Current"/> gives other code than before. An options page that is saved raises it for each of its switches.</summary>
		internal static event Action? Changed;

		/// <summary>
		/// Gives <paramref name="settings"/> the switches of the options page and what was changed besides, and returns it. The C# version, and what
		/// only follows from it, is not among them.
		/// </summary>
		internal static T ApplyTo<T>(T settings) where T : DecompilerSettings
		{
			var choices = Current;
			choices.CopyTo(settings, Switches.Union(choices.Switches.Keys));
			return settings;
		}

		static DecompilerChoices Load()
		{
			var properties = Properties;
			if (properties.Contains(VersionProperty))
				return DecompilerChoices.Parse(properties.Get(VersionProperty, DecompilerChoices.Latest), properties.GetList<string>(SwitchesProperty));
			// Once: from now on there is a value of our own.
			var choices = ReadILSpySettings() ?? DecompilerChoices.Default;
			Save(choices);
			return choices;
		}

		static void Save(DecompilerChoices value)
		{
			var properties = Properties;
			properties.Set(VersionProperty, value.LanguageVersionName);
			properties.SetList(SwitchesProperty, value.FormatSwitches());
		}

		static DecompilerChoices? ReadILSpySettings()
		{
			// Where the ILSpy add-in kept them; test runs name their own file.
			string? file = Environment.GetEnvironmentVariable("OD_TEST_MODE") == "1" ? Environment.GetEnvironmentVariable("OD_TEST_ILSPY_SETTINGS_FILE")
				: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "ICSharpCode", "ILSpy.xml");
			if (string.IsNullOrEmpty(file) || !File.Exists(file))
				return null;
			try {
				return XDocument.Load(file).Root is { } root ? DecompilerChoices.FromILSpy(root, Switches) : null;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException) {
				LoggingService.Warn("Could not read the settings of ILSpy", ex);
				return null;
			}
		}
	}
}
