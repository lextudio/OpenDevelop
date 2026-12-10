using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace OpenDevelop.Terminal
{
	/// <summary>Tools &gt; Options &gt; Terminal: default shell, font, scrollback.</summary>
	[Contribution]
	public sealed class TerminalOptionsProvider : ExternalSettingsProvider
	{
		// An enum entry needs an id; no shell is called this.
		const string Automatic = "(login shell)";

		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("terminal", "${res:Terminal.Options.Title}",
			KnownSettingCategories.General, new ExternalSetting[] {
				InProcessSettings.Choice("defaultShell", "Default shell for new terminals",
					() => new[] { Automatic }.Concat(TerminalShells.Detect()).Select(shell => new EnumSettingEntry(shell, shell)).ToArray(), ReadShell,
					value => TerminalShells.Default = value == Automatic ? "" : value),
				new ExternalSetting.String("fontFamily", "Font family") {
					Description = "Comma separated; the first installed one is used. Applies immediately.",
				}.BoundTo(() => TerminalSettings.FontFamily,
					value => TerminalSettings.FontFamily = string.Equals(value.Trim(), TerminalSettings.DefaultFontFamily, StringComparison.Ordinal) ? "" : value),
				new ExternalSetting.Decimal("fontSize", "Font size (points)") { Minimum = 6, Maximum = 48, Description = "Applies immediately." }
					.BoundTo(() => (decimal)TerminalSettings.FontSize, value => TerminalSettings.FontSize = (double)value),
				new ExternalSetting.Integer("scrollbackLines", "Scrollback lines") { Minimum = 0, Maximum = 1_000_000, Description = "Applies to terminals started afterwards." }
					.BoundTo(() => TerminalSettings.ScrollbackLines, value => TerminalSettings.ScrollbackLines = value),
				InProcessSettings.Boolean("visualBell", "Flash the terminal when a program rings the bell", () => TerminalSettings.VisualBell, value => TerminalSettings.VisualBell = value),
			});

		// A stored shell that is no longer installed shows as the login shell.
		static string ReadShell()
			=> TerminalShells.Stored is { Length: > 0 } stored && TerminalShells.Detect().FirstOrDefault(s => string.Equals(s, stored, StringComparison.OrdinalIgnoreCase)) is { } shell
				? shell : Automatic;

		// After the page's values were stored: the open views measure with the new font.
		public override async Task ResumeAsync(CancellationToken cancellationToken)
		{
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			TerminalSettings.RaiseChanged();
		}
	}
}
