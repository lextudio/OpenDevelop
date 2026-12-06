using System;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>Describes an <see cref="OptionsPage"/>; read at build time from an uninitialized instance.</summary>
	public sealed class OptionsPageConfiguration
	{
		/// <param name="title">The page's name in the Tools &gt; Options tree.</param>
		public OptionsPageConfiguration(string title)
		{
			if (string.IsNullOrWhiteSpace(title))
				throw new ArgumentException("An options page needs a title.", nameof(title));
			Title = title;
		}

		public string Title { get; }

		/// <summary>
		/// The name of a node the page is listed under, created when absent; pages of one extension with the same category
		/// share it. <c>null</c> lists the page at the top level.
		/// </summary>
		public string? Category { get; init; }
	}

	/// <summary>
	/// A page of Tools &gt; Options with the extension's own content ([Contribution]), for options a list of
	/// <see cref="Setting"/>s cannot express. The IDE creates its content each time the dialog shows it; the
	/// <see cref="RemoteUserControl"/>'s data context must be an <see cref="OptionsPageModel"/>, which is told when the
	/// user accepts the dialog.
	/// </summary>
	public abstract class OptionsPage : ToolWindow
	{
		public abstract OptionsPageConfiguration OptionsPageConfiguration { get; }

		/// <summary>An options page is shown only in the Options dialog.</summary>
		public sealed override ToolWindowConfiguration ToolWindowConfiguration => new(OptionsPageConfiguration.Title);
	}

	/// <summary>
	/// The data context of an <see cref="OptionsPage"/>'s content: load the options when it is created, and store them
	/// when <see cref="Saved"/> is raised. The IDE sets <see cref="SaveStamp"/>, to a new value, when the user accepts the
	/// Options dialog. Derive from it to add the page's own properties.
	/// </summary>
	public class OptionsPageModel : NotifyPropertyChangedObject
	{
		string saveStamp = string.Empty;

		/// <summary>Set by the IDE when the dialog is accepted; raises <see cref="Saved"/>.</summary>
		public string SaveStamp {
			get => saveStamp;
			set {
				if (SetProperty(ref saveStamp, value ?? string.Empty) && saveStamp.Length > 0)
					Saved?.Invoke(this, EventArgs.Empty);
			}
		}

		/// <summary>Raised when the user accepted the Options dialog: store the page's options.</summary>
		public event EventHandler? Saved;
	}
}
