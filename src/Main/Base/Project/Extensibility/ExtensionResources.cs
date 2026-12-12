// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The IDE's localized strings for an in-process extension's WPF views (<c>RequiresInProcessHosting</c>): read them at
	/// once with <see cref="GetString"/>, or in XAML with <see cref="LocalizeExtension"/>, which follows the user's language.
	/// An out-of-process extension uses <c>Shell().LocalizeAsync</c>.
	/// </summary>
	public static class ExtensionResources
	{
		/// <summary>The string named <paramref name="key"/> in the IDE's current language, or <c>{key}</c> when there is none.</summary>
		public static string GetString(string key)
		{
			if (key == null)
				throw new ArgumentNullException(nameof(key));
			try {
				return ResourceService.GetString(key);
			} catch (ResourceNotFoundException) {
				return "{" + key + "}";
			}
		}

		/// <summary>Raised (on the UI thread) after the user switched the IDE's language.</summary>
		public static event EventHandler LanguageChanged {
			add => SD.ResourceService.LanguageChanged += value;
			remove => SD.ResourceService.LanguageChanged -= value;
		}
	}

	/// <summary>
	/// <c>{od:Localize Key}</c>: the IDE's string named <c>Key</c>, updated when the user switches the language. With
	/// <see cref="UsesAccessors"/> (the default) an <c>&amp;</c> access key becomes WPF's <c>_</c>. Map the prefix with
	/// <c>xmlns:od="http://opendevelop.net/extensibility/wpf"</c>.
	/// </summary>
	[MarkupExtensionReturnType(typeof(string))]
	public sealed class LocalizeExtension : MarkupExtension
	{
		public LocalizeExtension()
		{
		}

		public LocalizeExtension(string key)
		{
			Key = key;
		}

		public string Key { get; set; }

		public bool UsesAccessors { get; set; } = true;

		public override object ProvideValue(IServiceProvider serviceProvider)
		{
			if (string.IsNullOrEmpty(Key))
				throw new InvalidOperationException("{od:Localize} needs a key.");
			var binding = new Binding(nameof(LocalizedString.Value)) { Source = new LocalizedString(Key, UsesAccessors), Mode = BindingMode.OneWay };
			return binding.ProvideValue(serviceProvider);
		}

		sealed class LocalizedString : INotifyPropertyChanged, IWeakEventListener
		{
			readonly string key;
			readonly bool usesAccessors;

			public LocalizedString(string key, bool usesAccessors)
			{
				this.key = key;
				this.usesAccessors = usesAccessors;
				// Weak: a view that goes away does not stay alive through the IDE's event.
				LanguageChangedEventManager.AddListener(this);
			}

			public string Value {
				get {
					string text = ExtensionResources.GetString(key);
					return usesAccessors ? ICSharpCode.Core.Presentation.MenuService.ConvertLabel(text) : text;
				}
			}

			public event PropertyChangedEventHandler PropertyChanged;

			bool IWeakEventListener.ReceiveWeakEvent(Type managerType, object sender, EventArgs e)
			{
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
				return true;
			}
		}

		sealed class LanguageChangedEventManager : WeakEventManager
		{
			public static void AddListener(IWeakEventListener listener) => CurrentManager.ProtectedAddListener(SD.ResourceService, listener);

			static LanguageChangedEventManager CurrentManager {
				get {
					var manager = (LanguageChangedEventManager)GetCurrentManager(typeof(LanguageChangedEventManager));
					if (manager == null) {
						manager = new LanguageChangedEventManager();
						SetCurrentManager(typeof(LanguageChangedEventManager), manager);
					}
					return manager;
				}
			}

			protected override void StartListening(object source) => ((IResourceService)source).LanguageChanged += OnLanguageChanged;

			protected override void StopListening(object source) => ((IResourceService)source).LanguageChanged -= OnLanguageChanged;

			void OnLanguageChanged(object sender, EventArgs e) => DeliverEvent(sender, e);
		}
	}
}
