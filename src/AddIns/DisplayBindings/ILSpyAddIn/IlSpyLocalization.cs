// This file is NEW glue code written for OpenDevelop (not linked from the ILSpy submodule).
//
// The hosted ILSpy panes outlive a switch of the IDE's UI language (Tools > Options > UI language),
// but upstream ILSpy reads its strings once: pane titles in constructors, view texts through
// {x:Static properties:Resources.X}, search mode names in a field initializer. ResourceService has
// already set CurrentUICulture when it raises LanguageChanged, so re-reading those strings is enough;
// IlSpyWorkspaceHost does that for titles, search modes and tree nodes, and the long-lived pane views
// use {ilspy:IlSpyText Key} instead of x:Static so they re-read themselves.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;

namespace ICSharpCode.ILSpyAddIn
{
	/// <summary>Re-reads ILSpy's strings after the IDE's UI language changed.</summary>
	static class IlSpyLocalization
	{
		static readonly List<WeakReference<IlSpyTextExtension.LocalizedString>> texts = new();

		/// <summary>ILSpy's string named <paramref name="key"/> in the current UI culture, or the key when there is none.</summary>
		public static string GetString(string key)
			=> ICSharpCode.ILSpy.Properties.Resources.ResourceManager.GetString(key, ICSharpCode.ILSpy.Properties.Resources.Culture) ?? key;

		internal static void Track(IlSpyTextExtension.LocalizedString text)
		{
			lock (texts)
				texts.Add(new WeakReference<IlSpyTextExtension.LocalizedString>(text));
		}

		/// <summary>Tells every <see cref="IlSpyTextExtension"/> value still alive to read its string again (UI thread).</summary>
		public static void RefreshTexts()
		{
			var alive = new List<IlSpyTextExtension.LocalizedString>();
			lock (texts) {
				texts.RemoveAll(reference => !reference.TryGetTarget(out _));
				foreach (var reference in texts)
					if (reference.TryGetTarget(out var text))
						alive.Add(text);
			}
			foreach (var text in alive)
				text.Refresh();
		}
	}

	/// <summary>
	/// <c>{ilspy:IlSpyText Key}</c>: ILSpy's string named <c>Key</c> (Properties/Resources.resx), updated when the
	/// IDE's UI language changes. Use it in place of <c>{x:Static properties:Resources.Key}</c> in views that stay open.
	/// </summary>
	[MarkupExtensionReturnType(typeof(string))]
	public sealed class IlSpyTextExtension : MarkupExtension
	{
		public IlSpyTextExtension()
		{
		}

		public IlSpyTextExtension(string key)
		{
			Key = key;
		}

		public string Key { get; set; }

		public override object ProvideValue(IServiceProvider serviceProvider)
		{
			if (string.IsNullOrEmpty(Key))
				throw new InvalidOperationException("{ilspy:IlSpyText} needs a key.");
			var binding = new Binding(nameof(LocalizedString.Value)) { Source = new LocalizedString(Key), Mode = BindingMode.OneWay };
			return binding.ProvideValue(serviceProvider);
		}

		internal sealed class LocalizedString : INotifyPropertyChanged
		{
			readonly string key;

			public LocalizedString(string key)
			{
				this.key = key;
				// Weak: the binding holds this object, and a view that goes away takes it along.
				IlSpyLocalization.Track(this);
			}

			public string Value => IlSpyLocalization.GetString(key);

			public event PropertyChangedEventHandler PropertyChanged;

			public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
		}
	}
}
