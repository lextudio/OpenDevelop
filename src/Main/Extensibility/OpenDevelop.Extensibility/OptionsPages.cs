using System;
using System.Diagnostics.CodeAnalysis;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>Describes an <see cref="OptionsPage"/>; read at build time from an uninitialized instance.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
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

		/// <summary>
		/// The category the page is listed under, instead of a name in <see cref="Category"/>: one of
		/// <see cref="KnownSettingCategories"/> for a node the IDE has, or the extension's own, by its display name.
		/// </summary>
		public SettingCategory? ParentCategory { get; init; }

		/// <summary>The page's place among the extension's pages under the same node; a page without one comes first.</summary>
		public int Order { get; init; }
	}

	/// <summary>
	/// The IDE's own nodes of Tools &gt; Options, as a page's parent category
	/// (<see cref="OptionsPageConfiguration.ParentCategory"/>, <see cref="ExternalSettingsProviderConfiguration.ParentCategory"/>).
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public static class KnownSettingCategories
	{
		/// <summary>"OpenDevelop Options": the IDE's general settings.</summary>
		public static SettingCategory General { get; } = new("general", "${res:Dialog.Options.TreeViewOptions.SharpDevelopOptionsText}");

		/// <summary>Coding: code generation and code templates.</summary>
		public static SettingCategory Coding { get; } = new("coding", "${res:Dialog.Options.IDEOptions.CodingOptionsText}");

		/// <summary>Text Editor.</summary>
		public static SettingCategory TextEditor { get; } = new("textEditor", "${res:Dialog.Options.IDEOptions.TextEditorOptionsText}");

		/// <summary>Tools: external tools and the like.</summary>
		public static SettingCategory Tools { get; } = new("tools", "${res:Dialog.Options.IDEOptions.ToolsOptionsText}");
	}

	/// <summary>
	/// A page of Tools &gt; Options with the extension's own content ([Contribution]), for options a list of
	/// <see cref="Setting"/>s cannot express. The IDE creates its content each time the dialog shows it; the
	/// <see cref="RemoteUserControl"/>'s data context must be an <see cref="OptionsPageModel"/>, which is told when the
	/// user accepts the dialog.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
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
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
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
