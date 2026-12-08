using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ICSharpCode.Core;
using OpenDevelop.Extensibility.DebuggerVisualizers;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// An extension's debugger visualizer (<see cref="DebuggerVisualizerProvider"/>) as its generated manifest lists it:
	/// the debugger offers it beside values of its target types and opens its content in a window.
	/// </summary>
	public sealed class ExtensionDebuggerVisualizer
	{
		/// <summary>Where generated manifests list debugger visualizers (OpenDevelop.Extensibility.Build writes the same path).</summary>
		public const string DebuggerVisualizersPath = "/OpenDevelop/Extensibility/DebuggerVisualizers";

		/// <summary>Creates a visualizer window's session; installed at startup next to the tool window one.</summary>
		public static Func<Type, VisualizerTarget, CancellationToken, Task<ToolWindowSession>> SessionFactory { get; set; }

		readonly Codon codon;

		ExtensionDebuggerVisualizer(Codon codon)
		{
			this.codon = codon;
			TargetTypes = (codon.Properties["targetTypes"] ?? string.Empty).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
		}

		/// <summary>The visualizers the add-ins list, in AddInTree order.</summary>
		public static IReadOnlyList<ExtensionDebuggerVisualizer> All()
			=> SD.AddInTree.GetTreeNode(DebuggerVisualizersPath, false)?.Codons.Select(c => new ExtensionDebuggerVisualizer(c)).ToList()
				?? (IReadOnlyList<ExtensionDebuggerVisualizer>)Array.Empty<ExtensionDebuggerVisualizer>();

		public string Id => codon.Id;

		/// <summary>The entry's text, with resource references resolved.</summary>
		public string DisplayName => StringParser.Parse(codon.Properties["label"]);

		public IReadOnlyList<string> TargetTypes { get; }

		/// <summary>True when the visualizer opens as a modal dialog (its configuration's Style).</summary>
		public bool IsModal => string.Equals(codon.Properties["style"], "ModalDialog", StringComparison.Ordinal);

		/// <summary>True for a value whose type, as the debugger reports it, is one of <see cref="TargetTypes"/>.</summary>
		public bool AppliesTo(string typeName) => DebuggerVisualizerProviderConfiguration.Matches(TargetTypes, typeName);

		/// <summary>Opens a window with the visualizer's content for <paramref name="target"/>; closing it disposes the content.</summary>
		public Window Show(VisualizerTarget target)
		{
			if (target == null)
				throw new ArgumentNullException(nameof(target));
			var factory = SessionFactory ?? throw new InvalidOperationException("No extension debugger visualizer session factory is installed.");
			Type type = codon.AddIn.FindType(codon.Properties["class"])
				?? throw new InvalidOperationException("Cannot find the class of debugger visualizer " + Id);
			var content = new ExtensionToolWindowPad(type, cancellationToken => factory(type, target, cancellationToken));
			var window = new Window {
				Title = DisplayName + " - " + target.Name,
				Content = content.Control,
				Width = 640,
				Height = 420,
				WindowStartupLocation = WindowStartupLocation.CenterOwner,
				ShowInTaskbar = false,
				Owner = SD.Workbench?.MainWindow,
			};
			window.Closed += (_, _) => content.Dispose();
			if (IsModal)
				window.ShowDialog();
			else
				window.Show();
			return window;
		}
	}
}
