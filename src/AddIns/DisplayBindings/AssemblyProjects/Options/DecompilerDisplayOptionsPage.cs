#nullable enable
using System;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using ICSharpCode.SharpDevelop.Extensibility;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>Tools &gt; Options &gt; Decompiler &gt; Display.</summary>
	/// <remarks>
	/// ILSpy's Display page has eight options more: line numbers, word wrap, highlighting of the current line and of matching braces, smooth
	/// scrolling, folded braces, expanded member definitions and using declarations. They are not offered here: the IDE shows decompiled code in
	/// its text editor, which has its own options for the first five and drops the folds the last three are about. They act in ILSpy's own text
	/// view, so a product with that view (the stand-alone decompiler) can add them here; their settings stay in ILSpy's file as they are.
	/// </remarks>
	[Contribution]
	public sealed class DecompilerDisplayOptionsPage : ExternalSettingsProvider
	{
		static SettingCategory Category { get; } = new("decompiler", "${res:Dialog.Options.Decompiler}");

		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("decompilerDisplayOptions",
			"${res:Dialog.Options.Decompiler.Display}", Category, [
				Group("indentation", "Indentation",
					Flag("useTabs", "UseTabs", c => c.IndentationUseTabs, (c, v) => c with { IndentationUseTabs = v }),
					Size("tabSize", "TabSize", c => c.IndentationTabSize, (c, v) => c with { IndentationTabSize = v }),
					Size("indentSize", "IndentSize", c => c.IndentationSize, (c, v) => c with { IndentationSize = v })),
				Group("decompilationView", "DecompilationViewOptions",
					Flag("showDebugInfo", "ShowDebugInfo", c => c.ShowDebugInfo, (c, v) => c with { ShowDebugInfo = v }),
					Flag("showRawOffsets", "ShowRawOffsetsAndBytesBeforeInstruction", c => c.ShowRawOffsetsAndBytesBeforeInstruction, (c, v) => c with { ShowRawOffsetsAndBytesBeforeInstruction = v }),
					Flag("decodeBlobs", "DecodeCustomAttributeBlobs", c => c.DecodeCustomAttributeBlobs, (c, v) => c with { DecodeCustomAttributeBlobs = v })),
				Group("treeView", "TreeViewOptions",
					Flag("showTokens", "ShowMetadataTokens", c => c.ShowMetadataTokens, (c, v) => c with { ShowMetadataTokens = v }),
					Flag("tokensInBase10", "ShowMetadataTokensInBase10", c => c.ShowMetadataTokensInBase10, (c, v) => c with { ShowMetadataTokensInBase10 = v }),
					Flag("hideEmptyTables", "HideEmptyMetadataTables", c => c.HideEmptyMetadataTables, (c, v) => c with { HideEmptyMetadataTables = v }),
					Flag("nestedNamespaces", "UseNestedNamespaceNodes", c => c.UseNestedNamespaceNodes, (c, v) => c with { UseNestedNamespaceNodes = v })),
				Group("otherDisplay", "OtherOptions",
					Flag("sortResults", "SortResults", c => c.SortResults, (c, v) => c with { SortResults = v })),
			]) { Order = 2 };

		static string Text(string key) => "${res:Dialog.Options.Decompiler.Display." + key + "}";

		static ExternalSetting Group(string id, string key, params ExternalSetting[] settings) => new ExternalSetting.Category(id, Text(key), settings);

		static ExternalSetting Flag(string id, string key, Func<DecompilerDisplayChoices, bool> get, Func<DecompilerDisplayChoices, bool, DecompilerDisplayChoices> set)
		{
			var setting = InProcessSettings.Boolean(id, Text(key), () => get(DecompilerOptions.Display), value => DecompilerOptions.Display = set(DecompilerOptions.Display, value));
			setting.DefaultValue = get(new DecompilerDisplayChoices());
			return setting;
		}

		static ExternalSetting Size(string id, string key, Func<DecompilerDisplayChoices, int> get, Func<DecompilerDisplayChoices, int, DecompilerDisplayChoices> set)
		{
			var setting = InProcessSettings.Integer(id, Text(key), DecompilerDisplayChoices.MinimumSize, DecompilerDisplayChoices.MaximumSize,
				() => get(DecompilerOptions.Display), value => DecompilerOptions.Display = set(DecompilerOptions.Display, value));
			setting.DefaultValue = get(new DecompilerDisplayChoices());
			return setting;
		}
	}
}
