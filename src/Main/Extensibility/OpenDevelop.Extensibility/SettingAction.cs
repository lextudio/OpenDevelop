using System;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Commands;

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>
	/// A button the options page shows under a setting, as VisualStudio.Extensibility's SettingAction: clicking it runs
	/// <see cref="Execute"/> in the extension, in process or in its add-in host.
	/// </summary>
	public sealed class SettingAction
	{
		/// <summary>Runs the action: <paramref name="settingId"/> is the full id of the setting it belongs to (VS passes a
		/// SettingIdentifier), and <paramref name="clientContext"/> carries the IDE's active document and selection.</summary>
		public delegate Task ExecuteDelegate(string settingId, IClientContext clientContext, CancellationToken cancellationToken);

		public SettingAction(string title)
		{
			if (string.IsNullOrWhiteSpace(title))
				throw new ArgumentException("A setting action needs a title.", nameof(title));
			Title = title;
		}

		/// <summary>The button's text; "%Key%" is localized as other display names are.</summary>
		public string Title { get; }

		/// <summary>When the button can be clicked, evaluated over the values on the page; null for always.</summary>
		public SettingRule? EnabledWhen { get; init; }

		/// <summary>What the button does; null for a button that does nothing.</summary>
		public ExecuteDelegate? Execute { get; init; }
	}
}
