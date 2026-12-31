#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// The options of ILSpy's Display page that have an effect in the IDE, under the names ILSpy's settings file has them, with ILSpy's defaults.
	/// </summary>
	public sealed record DecompilerDisplayChoices
	{
		/// <summary>The range of the two sizes.</summary>
		public const int MinimumSize = 1, MaximumSize = 32;

		public bool IndentationUseTabs { get; init; } = true;
		public int IndentationTabSize { get; init; } = 4;
		public int IndentationSize { get; init; } = 4;
		public bool ShowDebugInfo { get; init; }
		public bool ShowRawOffsetsAndBytesBeforeInstruction { get; init; }
		public bool DecodeCustomAttributeBlobs { get; init; }
		public bool ShowMetadataTokens { get; init; }
		public bool ShowMetadataTokensInBase10 { get; init; }
		public bool HideEmptyMetadataTables { get; init; } = true;
		public bool UseNestedNamespaceNodes { get; init; }
		public bool SortResults { get; init; } = true;

		/// <summary>One level of indentation in decompiled code.</summary>
		public string IndentationString {
			get {
				int size = Clamp(IndentationSize), tab = Clamp(IndentationTabSize);
				return IndentationUseTabs ? new string('\t', size / tab) + new string(' ', size % tab) : new string(' ', size);
			}
		}

		static int Clamp(int size) => Math.Clamp(size, MinimumSize, MaximumSize);

		/// <summary>One line per option: its name, "=" and the value.</summary>
		public IEnumerable<string> Format() => [
			nameof(IndentationUseTabs) + "=" + IndentationUseTabs,
			nameof(IndentationTabSize) + "=" + IndentationTabSize.ToString(CultureInfo.InvariantCulture),
			nameof(IndentationSize) + "=" + IndentationSize.ToString(CultureInfo.InvariantCulture),
			nameof(ShowDebugInfo) + "=" + ShowDebugInfo,
			nameof(ShowRawOffsetsAndBytesBeforeInstruction) + "=" + ShowRawOffsetsAndBytesBeforeInstruction,
			nameof(DecodeCustomAttributeBlobs) + "=" + DecodeCustomAttributeBlobs,
			nameof(ShowMetadataTokens) + "=" + ShowMetadataTokens,
			nameof(ShowMetadataTokensInBase10) + "=" + ShowMetadataTokensInBase10,
			nameof(HideEmptyMetadataTables) + "=" + HideEmptyMetadataTables,
			nameof(UseNestedNamespaceNodes) + "=" + UseNestedNamespaceNodes,
			nameof(SortResults) + "=" + SortResults,
		];

		public static DecompilerDisplayChoices Parse(IEnumerable<string> lines)
		{
			var values = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach (string line in lines)
				if (line.Split('=') is [var name, var value])
					values[name] = value;
			return Read(name => values.GetValueOrDefault(name));
		}

		/// <summary>What the ILSpy add-in's settings file has; null when that is nothing but the defaults.</summary>
		public static DecompilerDisplayChoices? FromILSpy(XElement root)
		{
			var section = root.Element("DisplaySettings");
			var choices = Read(name => (string?)section?.Attribute(name));
			return choices == new DecompilerDisplayChoices() ? null : choices;
		}

		static DecompilerDisplayChoices Read(Func<string, string?> value)
		{
			var defaults = new DecompilerDisplayChoices();
			bool Flag(string name, bool otherwise) => bool.TryParse(value(name), out bool on) ? on : otherwise;
			int Size(string name, int otherwise) => int.TryParse(value(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int size) ? Clamp(size) : otherwise;
			return new DecompilerDisplayChoices {
				IndentationUseTabs = Flag(nameof(IndentationUseTabs), defaults.IndentationUseTabs),
				IndentationTabSize = Size(nameof(IndentationTabSize), defaults.IndentationTabSize),
				IndentationSize = Size(nameof(IndentationSize), defaults.IndentationSize),
				ShowDebugInfo = Flag(nameof(ShowDebugInfo), defaults.ShowDebugInfo),
				ShowRawOffsetsAndBytesBeforeInstruction = Flag(nameof(ShowRawOffsetsAndBytesBeforeInstruction), defaults.ShowRawOffsetsAndBytesBeforeInstruction),
				DecodeCustomAttributeBlobs = Flag(nameof(DecodeCustomAttributeBlobs), defaults.DecodeCustomAttributeBlobs),
				ShowMetadataTokens = Flag(nameof(ShowMetadataTokens), defaults.ShowMetadataTokens),
				ShowMetadataTokensInBase10 = Flag(nameof(ShowMetadataTokensInBase10), defaults.ShowMetadataTokensInBase10),
				HideEmptyMetadataTables = Flag(nameof(HideEmptyMetadataTables), defaults.HideEmptyMetadataTables),
				UseNestedNamespaceNodes = Flag(nameof(UseNestedNamespaceNodes), defaults.UseNestedNamespaceNodes),
				SortResults = Flag(nameof(SortResults), defaults.SortResults),
			};
		}
	}
}
