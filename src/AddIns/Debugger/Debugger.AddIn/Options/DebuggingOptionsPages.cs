using System;
using System.Linq;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace Debugger.AddIn.Options
{
	/// <summary>Tools &gt; Options &gt; Debugging &gt; General.</summary>
	[Contribution]
	public sealed class DebuggingOptionsProvider : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("debugging",
			"${res:Dialog.Options.IDEOptions.General}", Category, new ExternalSetting[] {
				new ExternalSetting.Category("stepping", "${res:Dialog.Options.IDEOptions.Debugging.Stepping}", new ExternalSetting[] {
					InProcessSettings.Boolean("stepOverDebuggerAttributes", "${res:Dialog.Options.IDEOptions.Debugging.Stepping.StepOverDebuggerAttributes}", () => Options.StepOverDebuggerAttributes, value => Options.StepOverDebuggerAttributes = value),
					InProcessSettings.Boolean("stepOverAllProperties", "${res:Dialog.Options.IDEOptions.Debugging.Stepping.StepOverAllProperties}", () => Options.StepOverAllProperties, value => Options.StepOverAllProperties = value),
					InProcessSettings.Boolean("stepOverFieldAccessProperties", "${res:Dialog.Options.IDEOptions.Debugging.Stepping.StepOverFieldAccessProperties}", () => Options.StepOverFieldAccessProperties, value => Options.StepOverFieldAccessProperties = value),
				}),
				new ExternalSetting.Category("exceptions", "${res:Dialog.Options.IDEOptions.Debugging.Exceptions}", new ExternalSetting[] {
					InProcessSettings.Boolean("pauseOnHandledExceptions", "${res:Dialog.Options.IDEOptions.Debugging.PauseOnHandledExceptions}", () => Options.PauseOnHandledExceptions, value => Options.PauseOnHandledExceptions = value),
					new ExternalSetting.ObjectArray("exceptionFilter", "${res:Dialog.Options.IDEOptions.Debugging.ChooseExceptions}", new ArraySettingItemProperty[] {
						new ArraySettingItemProperty.Boolean("isActive", "${res:Dialog.Options.IDEOptions.Debugging.ExceptionFilter.ColumnIsActive}", true),
						new ArraySettingItemProperty.String("expression", "${res:Dialog.Options.IDEOptions.Debugging.ExceptionFilter.ColumnExpression}", ""),
						new ArraySettingItemProperty.String("modules", "${res:Dialog.Options.IDEOptions.Debugging.ExceptionFilter.ColumnModules}", ""),
					}) {
						Description = "${res:Dialog.Options.IDEOptions.Debugging.ExceptionFilterTitle}. Write the full type name, such as System.IO.IOException; * and ? are wildcards. System.Exception stands for every exception, and a cleared entry never pauses. Modules limits an entry to exceptions thrown there, such as MyApp.* or !System.*.",
						InitialFocusProperty = "expression",
						EnabledWhen = SettingRule.Equal("pauseOnHandledExceptions", true),
					}.BoundTo(ReadFilter, WriteFilter),
				}),
				new ExternalSetting.Category("hotReload", "Hot Reload", new ExternalSetting[] {
					InProcessSettings.Boolean("enableHotReload", "Enable Hot Reload", () => Options.EnableHotReload, value => Options.EnableHotReload = value),
					InProcessSettings.Boolean("hotReloadOnFileSave", "Apply Hot Reload changes when a file is saved", () => Options.HotReloadOnFileSave, value => Options.HotReloadOnFileSave = value),
				}),
				new ExternalSetting.Category("advanced", "${res:Global.Advanced}", new ExternalSetting[] {
					InProcessSettings.Boolean("suppressJitOptimization", "${res:Dialog.Options.IDEOptions.Debugging.SuppressJITOptimization}", () => Options.SuppressJITOptimization, value => Options.SuppressJITOptimization = value),
					InProcessSettings.Boolean("suppressNgenOptimization", "${res:Dialog.Options.IDEOptions.Debugging.SuppressNGENOptimization}", () => Options.SuppressNGENOptimization, value => Options.SuppressNGENOptimization = value),
				}),
				new ExternalSetting.Category("withoutSource", "${res:Dialog.Options.IDEOptions.Debugging.WithoutSource}", new ExternalSetting[] {
					InProcessSettings.Boolean("enableJustMyCode", "${res:Dialog.Options.IDEOptions.Debugging.Stepping.EnableJustMyCode}", () => Options.EnableJustMyCode, value => Options.EnableJustMyCode = value),
					InProcessSettings.Boolean("stepOnlyCurrentThread", "${res:Dialog.Options.IDEOptions.Debugging.Stepping.StepOnlyCurrentThread}", () => Options.StepOnlyCurrentThread, value => Options.StepOnlyCurrentThread = value),
					InProcessSettings.Boolean("showPerfTips", "${res:Dialog.Options.IDEOptions.Debugging.ShowPerfTips}", () => Options.ShowPerfTips, value => Options.ShowPerfTips = value),
					InProcessSettings.Boolean("showInlineValues", "${res:Dialog.Options.IDEOptions.Debugging.ShowInlineValues}", () => Options.ShowInlineValues, value => Options.ShowInlineValues = value),
					InProcessSettings.Boolean("fadeCodeThatWillNotRun", "${res:Dialog.Options.IDEOptions.Debugging.FadeCodeThatWillNotRun}", () => Options.FadeCodeThatWillNotRun, value => Options.FadeCodeThatWillNotRun = value),
					InProcessSettings.Boolean("askForArguments", "${res:Dialog.Options.IDEOptions.Debugging.AskForArguments}", () => Options.AskForArguments, value => Options.AskForArguments = value),
					InProcessSettings.Boolean("breakAtBeginning", "${res:Dialog.Options.IDEOptions.Debugging.BreakAtBeginning}", () => Options.BreakAtBeginning, value => Options.BreakAtBeginning = value),
					InProcessSettings.Boolean("runConsoleProgramsInTerminal", "${res:Dialog.Options.IDEOptions.Debugging.RunConsoleProgramsInTerminal}", () => Options.RunConsoleProgramsInTerminal, value => Options.RunConsoleProgramsInTerminal = value),
					InProcessSettings.Boolean("breakAllProcesses", "${res:Dialog.Options.IDEOptions.Debugging.BreakAllProcesses}", () => Options.BreakAllProcesses, value => Options.BreakAllProcesses = value),
				}),
			}) { Order = 1 };

		/// <summary>The Debugging node of Tools &gt; Options.</summary>
		internal static SettingCategory Category { get; } = new("debugging", "${res:Dialog.Options.IDEOptions.Debugging}");

		static DebuggingOptions Options => DebuggingOptions.Instance;

		static ArraySettingItem[] ReadFilter()
		{
			var entries = Options.ExceptionFilterList.ToList();
			// Without a filter every handled exception pauses, which the list says as its root class.
			if (entries.Count == 0)
				entries.Add(new ExceptionFilterEntry("System.Exception"));
			return entries.Select(e => {
				var item = new ArraySettingItem();
				item.Add("isActive", e.IsActive);
				item.Add("expression", e.Expression ?? string.Empty);
				item.Add("modules", e.Modules ?? string.Empty);
				return item;
			}).ToArray();
		}

		static void WriteFilter(ArraySettingItem[] items)
			=> Options.ExceptionFilterList = items.Select(i => new ExceptionFilterEntry(i.GetValue<string>("expression")) { IsActive = i.GetValue<bool>("isActive"), Modules = ModulesOf(i) }).ToList();

		// A list saved before the column existed has no modules
		static string ModulesOf(ArraySettingItem item)
		{
			try {
				var modules = item.GetValue<string>("modules");
				return string.IsNullOrWhiteSpace(modules) ? null : modules.Trim();
			} catch (System.Collections.Generic.KeyNotFoundException) {
				return null;
			}
		}
	}

	/// <summary>Tools &gt; Options &gt; Debugging &gt; Symbols.</summary>
	[Contribution]
	public sealed class DebuggingSymbolsProvider : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("debuggingSymbols",
			"${res:Dialog.Options.IDEOptions.Debugging.Symbols}", DebuggingOptionsProvider.Category, new ExternalSetting[] {
				new ExternalSetting.FormattedStringArray("searchPaths", "${res:Dialog.Options.IDEOptions.Debugging.Symbols.ListCaption}", SettingStringFormat.Path(SettingPathKind.Folder)) { ItemsAreOrdered = true }
					.BoundTo(() => DebuggingOptions.Instance.SymbolsSearchPaths.ToArray(), value => DebuggingOptions.Instance.SymbolsSearchPaths = value),
				InProcessSettings.Boolean("useServers", "${res:Dialog.Options.IDEOptions.Debugging.Symbols.UseServers}", () => DebuggingOptions.Instance.UseSymbolServers, value => DebuggingOptions.Instance.UseSymbolServers = value),
				new ExternalSetting.StringArray("servers", "${res:Dialog.Options.IDEOptions.Debugging.Symbols.Servers}") { ItemsAreOrdered = true, EnabledWhen = SettingRule.Equal("useServers", true) }
					.BoundTo(() => DebuggingOptions.Instance.SymbolServers.ToArray(), value => DebuggingOptions.Instance.SymbolServers = value),
			}) { Order = 2 };
	}
}
