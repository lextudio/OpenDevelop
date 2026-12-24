using System;
using OpenDevelop.Extensibility;

namespace OpenDevelop.DecompiledSymbols
{
	/// <summary>
	/// Decompiled debugging, for whichever add-in shows decompiled code: the debugger steps and stops in modules without symbols.
	/// Disabling the extension removes it, so nothing is decompiled while debugging.
	/// </summary>
	[Contribution]
	public sealed class DecompiledSymbolsExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("OpenDevelop.DecompiledSymbols", new Version(1, 0), "LeXtudio Inc.", "Decompiled symbols",
				"Decompiles modules without symbols while debugging, so that the debugger can step and stop in them."),
			RequiresInProcessHosting = true,
		};

		[Contribution]
		public static HostContribution SymbolProvider { get; } = HostContribution.Service(typeof(DecompiledSymbolProvider), HostService.DecompiledSymbolProvider);
	}
}
