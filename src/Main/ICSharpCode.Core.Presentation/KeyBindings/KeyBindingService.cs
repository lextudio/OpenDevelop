using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;

namespace ICSharpCode.Core.Presentation
{
	/// <summary>
	/// Keyboard shortcuts, with the user's overrides: the gestures of a COMMAND (<see cref="CommandKey"/>), which are the override from
	/// <c>KeyBindings.xml</c> if there is one and otherwise the <c>shortcut</c> of the manifest. A command can have several, separated by ';'
	/// (<c>Ctrl+Y; Ctrl+Shift+Z</c>, see <see cref="ShortcutGesture.TryParseList"/>); each is bound, and a menu item shows the first. Every place that installs a shortcut
	/// (menu items, toolbar buttons, the pad menu) registers here instead of adding an <see cref="InputBinding"/> itself, so that a change
	/// applies at once, without a restart. doc/technotes/keyboard-shortcuts.md.
	/// </summary>
	/// <remarks>
	/// For every owner (the element that holds the <see cref="UIElement.InputBindings"/>) the service keeps the sites registered on it and DERIVES
	/// the bindings it adds from them: a change removes the bindings it added and adds the new ones, so nothing is left behind. A site is replaced when
	/// the same item (the same <c>codon</c>) registers again, which is what a context menu does every time it opens, so the table does not grow.
	/// Two sites with the same gesture on one owner are combined, the first that can execute runs, as before. Bindings that other code added to
	/// an owner are not touched.
	/// Between the user's overrides and the manifest are the keys of the chosen scheme (<see cref="KeyBindingSchemes"/>).
	/// Everything that touches an owner must run on the owner's thread (the UI thread).
	/// </remarks>
	public sealed class KeyBindingService
	{
		static readonly object defaultLock = new object();
		static KeyBindingService defaultInstance;

		/// <summary>The service of the running application, reading and writing <c>KeyBindings.xml</c> in the user configuration directory.</summary>
		public static KeyBindingService Default {
			get {
				lock (defaultLock) {
					if (defaultInstance == null) {
						defaultInstance = new KeyBindingService(FindDefaultFile(), LoggingService.Warn);
						defaultInstance.SchemeKeysProvider = KeyBindingSchemes.KeysOf;
						defaultInstance.CommandDefaultProvider = CreateAddInTreeDefaults();
						defaultInstance.ShortcutConditionProvider = CreateAddInTreeConditions();
					}
					return defaultInstance;
				}
			}
		}

		/// <summary>Replaces <see cref="Default"/> (tests); null restores the lazily created one.</summary>
		internal static void SetDefault(KeyBindingService service)
		{
			lock (defaultLock)
				defaultInstance = service;
		}

		/// <summary>The command-wide defaults of the AddIn tree, collected on first use (the tree is complete by the time the first menu is built).</summary>
		static Func<string, string> CreateAddInTreeDefaults()
		{
			IReadOnlyDictionary<string, string> defaults = null;
			return key => {
				try {
					if (defaults == null)
						defaults = CommandCatalog.DefaultGestures(ServiceSingleton.GetRequiredService<IAddInTree>().AddIns);
					string text;
					return defaults.TryGetValue(key, out text) ? text : null;
				} catch (Exception ex) {
					LoggingService.Warn("The command defaults of the AddIn tree are not available.", ex);
					defaults = new Dictionary<string, string>();
					return null;
				}
			};
		}

		static Func<string, IReadOnlyList<KeyValuePair<ShortcutGesture, ICondition>>> CreateAddInTreeConditions()
		{
			IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<ShortcutGesture, ICondition>>> conditions = null;
			return key => {
				try {
					if (conditions == null)
						conditions = CommandCatalog.ShortcutConditions(ServiceSingleton.GetRequiredService<IAddInTree>().AddIns);
				} catch (Exception ex) {
					LoggingService.Warn("The shortcut conditions of the AddIn tree are not available.", ex);
					conditions = new Dictionary<string, IReadOnlyList<KeyValuePair<ShortcutGesture, ICondition>>>();
				}
				IReadOnlyList<KeyValuePair<ShortcutGesture, ICondition>> found;
				return conditions.TryGetValue(key, out found) ? found : null;
			};
		}

		static string FindDefaultFile()
		{
			try {
				DirectoryName directory = PropertyService.ConfigDirectory;
				return directory == null ? null : Path.Combine(directory.ToString(), "KeyBindings.xml");
			} catch (Exception ex) {
				// The property service is not running (a test, a tool): overrides then live in memory only
				LoggingService.Warn("Keyboard shortcut overrides will not be saved: no configuration directory.", ex);
				return null;
			}
		}

		sealed class Site
		{
			public string Key;
			public object Identity;
			public string DefaultGesture;
			public System.Windows.Input.ICommand Command;
			public string FeatureName;
			public Action<string> DisplayTextChanged;
			public IReadOnlyList<ShortcutGesture> Gestures = NoGestures;
		}

		static readonly IReadOnlyList<ShortcutGesture> NoGestures = new ShortcutGesture[0];

		sealed class OwnerState
		{
			public readonly List<Site> Sites = new List<Site>();
			public readonly List<InputBinding> Added = new List<InputBinding>();
			/// <summary>The key chords of the sites on this owner; the owner's PreviewKeyDown feeds it.</summary>
			public readonly ChordRouter Chords = new ChordRouter();
			public bool ChordHandlerAttached;
		}

		readonly string filePath;
		readonly Action<string> report;
		readonly ConditionalWeakTable<UIElement, OwnerState> owners = new ConditionalWeakTable<UIElement, OwnerState>();
		readonly List<WeakReference<UIElement>> liveOwners = new List<WeakReference<UIElement>>();
		KeyBindingsFile file;

		/// <param name="filePath">Where the overrides are kept; null keeps them in memory only.</param>
		/// <param name="report">Receives problems with the file or with a gesture (an unreadable file, a gesture that does not parse).</param>
		public KeyBindingService(string filePath, Action<string> report = null)
		{
			this.filePath = filePath;
			this.report = report ?? (message => { });
		}

		/// <summary>Raised after the overrides changed and the registered shortcuts have been updated.</summary>
		public event EventHandler Changed;

		KeyBindingsFile Data {
			get {
				if (file == null)
					file = KeyBindingsFile.Load(filePath, report);
				return file;
			}
		}

		/// <summary>
		/// The manifest shortcut of a command, for an item that has none of its own (an item of the command carries it elsewhere); null for none.
		/// Set it, then call <see cref="Reload"/> to apply it to the sites already registered.
		/// </summary>
		public Func<string, string> CommandDefaultProvider { get; set; }

		Func<string, IReadOnlyDictionary<string, string>> schemeKeysProvider;
		IReadOnlyDictionary<string, string> schemeKeys, mergedOverrides;

		/// <summary>The keys of a scheme of the IDE, by its name (<see cref="KeyBindingSchemes.KeysOf"/>); null: there are no schemes, only the manifests.</summary>
		public Func<string, IReadOnlyDictionary<string, string>> SchemeKeysProvider {
			get { return schemeKeysProvider; }
			set {
				schemeKeysProvider = value;
				ForgetMerged();
			}
		}

		void ForgetMerged()
		{
			schemeKeys = mergedOverrides = null;
		}

		/// <summary>The name of the key scheme in use.</summary>
		public string ActiveScheme { get { return Data.ActiveScheme; } }

		/// <summary>The schemes the user has chosen, changed or added; see <see cref="KeyBindingsFile.Schemes"/>.</summary>
		public IReadOnlyList<KeyBindingScheme> Schemes { get { return Data.Schemes; } }

		/// <summary>The keys of the scheme in use where they differ from the manifests, without the user's changes.</summary>
		public IReadOnlyDictionary<string, string> SchemeKeys {
			get {
				if (schemeKeys == null)
					schemeKeys = schemeKeysProvider == null ? new Dictionary<string, string>()
						: schemeKeysProvider(Data.Schemes.First(s => s.Id == Data.ActiveScheme).BaseId) ?? new Dictionary<string, string>();
				return schemeKeys;
			}
		}

		/// <summary>Replaces the schemes and what the user changed in them, and chooses the one in use: one write, one rebuild.</summary>
		public void ReplaceSchemes(string active, IEnumerable<KeyBindingScheme> schemes)
		{
			if (schemes == null)
				throw new ArgumentNullException("schemes");
			Data.ReplaceSchemes(active, schemes);
			SaveAndApply();
		}

		/// <summary>Whether a shortcut that the user gave to another command starts with the same stroke.</summary>
		bool IsTakenByUser(string commandKey, ShortcutGesture gesture)
		{
			foreach (var pair in Data.Overrides) {
				IReadOnlyList<ShortcutGesture> own;
				if (pair.Key != commandKey && ShortcutGesture.TryParseList(pair.Value, out own) && own.Any(gesture.Overlaps))
					return true;
			}
			return false;
		}

		/// <summary>The manifest conditions of single shortcuts of a command (null for none). They do not apply to the shortcuts of the user or of a scheme.</summary>
		public Func<string, IReadOnlyList<KeyValuePair<ShortcutGesture, ICondition>>> ShortcutConditionProvider { get; set; }

		ICondition ConditionOf(string commandKey, ShortcutGesture gesture)
		{
			string overridden;
			if (ShortcutConditionProvider == null || Overrides.TryGetValue(commandKey, out overridden))
				return null;
			return ShortcutConditionProvider(commandKey)?.FirstOrDefault(c => SameStroke(c.Key.First, gesture.First) && SameStroke(c.Key.Second, gesture.Second)).Value;
		}

		static bool SameStroke(KeyGesture a, KeyGesture b)
		{
			return a == null || b == null ? a == b : a.Key == b.Key && a.Modifiers == b.Modifiers;
		}

		string EffectiveDefault(string commandKey, string defaultGesture)
		{
			if (!string.IsNullOrWhiteSpace(defaultGesture) || CommandDefaultProvider == null)
				return defaultGesture;
			return CommandDefaultProvider(commandKey);
		}

		/// <summary>
		/// What applies instead of the manifests: command key -> gesture text, an empty text meaning "no shortcut". These are the keys of the scheme and, before
		/// them, the user's own ones.
		/// </summary>
		public IReadOnlyDictionary<string, string> Overrides {
			get {
				if (SchemeKeys.Count == 0)
					return Data.Overrides;
				if (mergedOverrides == null) {
					var merged = SchemeKeys.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
					foreach (var pair in Data.Overrides)
						merged[pair.Key] = pair.Value;
					mergedOverrides = merged;
				}
				return mergedOverrides;
			}
		}

		/// <summary>Only what the user changed in the scheme in use.</summary>
		public IReadOnlyDictionary<string, string> UserOverrides {
			get { return Data.Overrides; }
		}

		/// <summary>The gesture text of a command as it is written down, not validated: its override if there is one, else <paramref name="defaultGesture"/>; null for none.</summary>
		public string ResolveText(string commandKey, string defaultGesture)
		{
			string overridden;
			string text = Overrides.TryGetValue(commandKey, out overridden) ? overridden : EffectiveDefault(commandKey, defaultGesture);
			return string.IsNullOrWhiteSpace(text) ? null : text;
		}

		/// <summary>
		/// The first single-stroke gesture a command effectively has: see <see cref="ResolveStrokes"/>; null when it has none.
		/// </summary>
		public KeyGesture Resolve(string commandKey, string defaultGesture)
		{
			return ResolveStrokes(commandKey, defaultGesture).FirstOrDefault();
		}

		/// <summary>
		/// The single-stroke gestures a command effectively has, in order: the key chords of <see cref="ResolveShortcuts"/> are left out, because the
		/// controls that match key presses themselves (the editor, the terminal, a design surface) take single strokes only. Such a control comes before the
		/// window, so a key that only the scheme gives it is left to the command the user gave the same key.
		/// </summary>
		public IReadOnlyList<KeyGesture> ResolveStrokes(string commandKey, string defaultGesture)
		{
			bool ofScheme = SchemeKeys.ContainsKey(commandKey) && !Data.Overrides.ContainsKey(commandKey);
			return ResolveShortcuts(commandKey, defaultGesture).Where(g => !g.IsChord && !(ofScheme && IsTakenByUser(commandKey, g))).Select(g => WithoutAltGr(g.First)).ToList();
		}

		/// <summary>Whether the key press is a shortcut of the command.</summary>
		public bool Matches(string commandKey, string defaultGesture, Key key, ModifierKeys modifiers)
		{
			return !IsTypedWithAltGr(key, modifiers) && ResolveStrokes(commandKey, defaultGesture).Any(g => g.Key == key && g.Modifiers == modifiers);
		}

		/// <summary>The first shortcut of <see cref="ResolveShortcuts"/>; null when there is none.</summary>
		public ShortcutGesture ResolveShortcut(string commandKey, string defaultGesture)
		{
			return ResolveShortcuts(commandKey, defaultGesture).FirstOrDefault();
		}

		/// <summary>
		/// The shortcuts a command effectively has (each one key stroke or a chord of two): its override (an empty one is the explicit "none"), else the
		/// key of the scheme, else the default. An override that does not parse is reported and ignored, so the default applies; empty when there is none.
		/// </summary>
		public IReadOnlyList<ShortcutGesture> ResolveShortcuts(string commandKey, string defaultGesture)
		{
			string overridden;
			if (Data.Overrides.TryGetValue(commandKey, out overridden)) {
				if (string.IsNullOrWhiteSpace(overridden))
					return NoGestures;
				IReadOnlyList<ShortcutGesture> gestures = TryParse(overridden, commandKey, "shortcut");
				if (gestures != null)
					return gestures;
			}
			string ofScheme;
			if (SchemeKeys.TryGetValue(commandKey, out ofScheme))
				return string.IsNullOrWhiteSpace(ofScheme) ? NoGestures : TryParse(ofScheme, commandKey, "shortcut of the scheme") ?? NoGestures;
			defaultGesture = EffectiveDefault(commandKey, defaultGesture);
			return string.IsNullOrWhiteSpace(defaultGesture) ? NoGestures : TryParse(defaultGesture, commandKey, "default shortcut") ?? NoGestures;
		}

		IReadOnlyList<ShortcutGesture> TryParse(string text, string commandKey, string what)
		{
			IReadOnlyList<ShortcutGesture> gestures;
			if (ShortcutGesture.TryParseList(text, out gestures))
				return gestures;
			report("The " + what + " \"" + text + "\" of " + commandKey + " is not valid and is ignored.");
			return null;
		}

		/// <summary>Gives a command an override; <paramref name="gestureText"/> empty means "no shortcut", whatever the manifest says.</summary>
		/// <exception cref="FormatException">The text is not a gesture.</exception>
		public void SetOverride(string commandKey, string gestureText)
		{
			IReadOnlyList<ShortcutGesture> ignored;
			if (!string.IsNullOrWhiteSpace(gestureText) && !ShortcutGesture.TryParseList(gestureText, out ignored))
				throw new FormatException("\"" + gestureText + "\" is not a keyboard shortcut.");
			Data.Set(commandKey, gestureText == null ? "" : gestureText.Trim());
			SaveAndApply();
		}

		/// <summary>Removes the override of a command: its manifest shortcut, if any, applies again.</summary>
		public void ResetOverride(string commandKey)
		{
			if (Data.Remove(commandKey))
				SaveAndApply();
		}

		/// <summary>
		/// Replaces every override at once (the Settings page applies its working copy this way): one write, one rebuild.
		/// Nothing is changed when a CHANGED gesture does not parse; an entry that is already in the file and is passed back unchanged is kept as it is.
		/// </summary>
		/// <exception cref="FormatException">A gesture is not valid.</exception>
		public void ReplaceOverrides(IEnumerable<KeyValuePair<string, string>> overrides)
		{
			if (overrides == null)
				throw new ArgumentNullException("overrides");
			var list = overrides.ToList();
			foreach (var pair in list) {
				string current;
				// an entry that is not changed is kept as it is, even when it is not a gesture (the file was edited by hand): it is ignored when applied
				if (string.IsNullOrWhiteSpace(pair.Value) || (Data.Overrides.TryGetValue(pair.Key, out current) && current == (pair.Value ?? "").Trim()))
					continue;
				IReadOnlyList<ShortcutGesture> ignored;
				if (!ShortcutGesture.TryParseList(pair.Value, out ignored))
					throw new FormatException("\"" + pair.Value + "\" is not a keyboard shortcut.");
			}
			Data.Clear();
			foreach (var pair in list)
				Data.Set(pair.Key, pair.Value == null ? "" : pair.Value.Trim());
			SaveAndApply();
		}

		/// <summary>Removes every override of the scheme in use.</summary>
		public void ResetAll()
		{
			if (Data.Overrides.Count == 0)
				return;
			Data.Clear();
			SaveAndApply();
		}

		/// <summary>Reads the file again (it was changed from outside) and applies it.</summary>
		public void Reload()
		{
			file = null;
			ForgetMerged();
			ApplyAll();
			Changed?.Invoke(this, EventArgs.Empty);
		}

		void SaveAndApply()
		{
			ForgetMerged();
			if (filePath != null)
				Data.Save(filePath);
			ApplyAll();
			Changed?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>
		/// Registers an item that runs a command: its shortcut (the override, else <paramref name="defaultGesture"/>) is bound on
		/// <paramref name="owner"/> and kept up to date from now on. Items without a shortcut register too, because an override can give them one.
		/// </summary>
		/// <param name="owner">The element that holds the binding; null only computes the text.</param>
		/// <param name="commandKey">See <see cref="CommandKey"/>.</param>
		/// <param name="siteIdentity">Identifies the item (its codon): registering the same one again replaces the earlier registration.</param>
		/// <param name="defaultGesture">The <c>shortcut</c> of the manifest, or null.</param>
		/// <param name="command">What the key runs.</param>
		/// <param name="featureName">When not empty, a shortcut use is reported for this feature.</param>
		/// <param name="displayTextChanged">Called with the display text of the gesture (empty for none) when an override changes it.</param>
		/// <returns>The display text of the gesture the item has now, empty for none.</returns>
		public string Register(UIElement owner, string commandKey, object siteIdentity, string defaultGesture,
		                       System.Windows.Input.ICommand command, string featureName, Action<string> displayTextChanged)
		{
			if (commandKey == null)
				throw new ArgumentNullException("commandKey");
			IReadOnlyList<ShortcutGesture> gestures = ResolveShortcuts(commandKey, defaultGesture);
			string text = DisplayText(gestures);
			if (owner == null || command == null)
				return text;

			OwnerState state;
			if (!owners.TryGetValue(owner, out state)) {
				state = new OwnerState();
				owners.Add(owner, state);
				liveOwners.Add(new WeakReference<UIElement>(owner));
			}
			var site = new Site {
				Key = commandKey, Identity = siteIdentity ?? command, DefaultGesture = defaultGesture, Command = command,
				FeatureName = featureName, DisplayTextChanged = displayTextChanged, Gestures = gestures
			};
			int index = state.Sites.FindIndex(s => ReferenceEquals(s.Identity, site.Identity));
			bool hadGesture = false;
			if (index >= 0) {
				hadGesture = state.Sites[index].Gestures.Count > 0;
				state.Sites[index] = site;
			} else {
				state.Sites.Add(site);
			}
			// Most items have no shortcut: nothing to bind, nothing to rebuild
			if (gestures.Count > 0 || hadGesture)
				Rebuild(owner, state);
			return text;
		}

		/// <summary>Whether an item that runs the command is registered on <paramref name="owner"/>.</summary>
		internal bool IsRegistered(UIElement owner, string commandKey)
		{
			return owners.TryGetValue(owner, out OwnerState state) && state.Sites.Any(s => s.Key == commandKey);
		}

		/// <summary>What a menu item shows: the first shortcut, as Visual Studio does for a command with several.</summary>
		static string DisplayText(IReadOnlyList<ShortcutGesture> gestures)
		{
			return gestures.Count == 0 ? "" : gestures[0].ToDisplayText();
		}

		void ApplyAll()
		{
			foreach (UIElement owner in LiveOwners()) {
				// An owner (and the menu items bound to its sites) belongs to the thread that created it; a service
				// shared by the process can be asked to re-apply from another one, e.g. while a test run still holds
				// elements of an earlier test. Apply each on its own dispatcher (dropped if that thread is gone).
				if (owner.Dispatcher.CheckAccess()) {
					ApplyOwner(owner);
				} else {
					UIElement other = owner;
					other.Dispatcher.BeginInvoke(new Action(() => ApplyOwner(other)));
				}
			}
		}

		void ApplyOwner(UIElement owner)
		{
			OwnerState state;
			if (!owners.TryGetValue(owner, out state))
				return;
			foreach (Site site in state.Sites) {
				site.Gestures = ResolveShortcuts(site.Key, site.DefaultGesture);
				if (site.DisplayTextChanged != null)
					site.DisplayTextChanged(DisplayText(site.Gestures));
			}
			Rebuild(owner, state);
		}

		List<UIElement> LiveOwners()
		{
			var result = new List<UIElement>();
			liveOwners.RemoveAll(reference => {
				UIElement owner;
				if (!reference.TryGetTarget(out owner))
					return true;
				result.Add(owner);
				return false;
			});
			return result;
		}

		/// <summary>Removes the bindings this service added to the owner and adds the ones its sites call for: input bindings for single strokes, the owner's chord router for chords.</summary>
		void Rebuild(UIElement owner, OwnerState state)
		{
			foreach (InputBinding binding in state.Added)
				owner.InputBindings.Remove(binding);
			state.Added.Clear();
			state.Chords.Clear();

			var groups = new List<KeyValuePair<KeyGesture, List<KeyValuePair<Site, ShortcutGesture>>>>();
			var user = Data.Overrides;
			// What the user assigned comes first: of two commands with one key, it runs if it can.
			foreach (Site site in state.Sites.OrderBy(s => user.ContainsKey(s.Key) ? 0 : 1)) {
				foreach (ShortcutGesture gesture in site.Gestures) {
					if (gesture.IsChord) {
						// A chord takes its first stroke in every case, also from a command the user gave this stroke.
						if (user.ContainsKey(site.Key) || !state.Sites.Any(s => user.ContainsKey(s.Key) && s.Gestures.Any(g => !g.IsChord && g.Overlaps(gesture))))
							state.Chords.Add(gesture, Wrap(site, gesture));
						continue;
					}
					KeyGesture stroke = gesture.First;
					var group = groups.FirstOrDefault(g => g.Key.Key == stroke.Key && g.Key.Modifiers == stroke.Modifiers);
					if (group.Value == null) {
						group = new KeyValuePair<KeyGesture, List<KeyValuePair<Site, ShortcutGesture>>>(stroke, new List<KeyValuePair<Site, ShortcutGesture>>());
						groups.Add(group);
					}
					if (!group.Value.Any(s => s.Key == site))
						group.Value.Add(new KeyValuePair<Site, ShortcutGesture>(site, gesture));
				}
			}
			foreach (var group in groups) {
				System.Windows.Input.ICommand combined = null;
				foreach (KeyValuePair<Site, ShortcutGesture> bound in group.Value) {
					System.Windows.Input.ICommand command = Wrap(bound.Key, bound.Value);
					combined = combined == null ? command : new AmbiguousCommandWrapper(combined, command);
				}
				var binding = new InputBinding(combined, WithoutAltGr(group.Key));
				owner.InputBindings.Add(binding);
				state.Added.Add(binding);
			}
			if (state.Chords.HasChords && !state.ChordHandlerAttached) {
				state.ChordHandlerAttached = true;
				ChordRouter router = state.Chords;
				// Preview, so the first stroke is taken before a control inside the owner (an editor) sees it
				owner.PreviewKeyDown += (sender, e) => OnPreviewKeyDown(router, e);
			}
		}

		/// <summary>Reports a shortcut use for the feature, as it was before, then runs the site's command.</summary>
		System.Windows.Input.ICommand Wrap(Site site, ShortcutGesture gesture)
		{
			System.Windows.Input.ICommand command = site.Command;
			if (!string.IsNullOrEmpty(site.FeatureName))
				command = new ShortcutCommandWrapper(command, site.FeatureName);
			ICondition condition = ConditionOf(site.Key, gesture);
			if (condition != null)
				command = new ConditionalCommandWrapper(command, condition);
			return command;
		}

		/// <summary>
		/// A key with Ctrl+Alt of a command. Windows reports the AltGr key as Ctrl+Alt: with it a letter is a character of the keyboard layout (Polish AltGr+O), which has to
		/// reach the text and not the command on Ctrl+Alt+O.
		/// </summary>
		sealed class ShortcutKeyGesture : KeyGesture
		{
			public ShortcutKeyGesture(KeyGesture stroke) : base(stroke.Key, stroke.Modifiers, stroke.DisplayString) { }

			public override bool Matches(object targetElement, InputEventArgs inputEventArgs)
			{
				return base.Matches(targetElement, inputEventArgs) && !IsTypedWithAltGr(Key, Modifiers);
			}
		}

		static KeyGesture WithoutAltGr(KeyGesture stroke)
		{
			return IsCharacterWithAltGr(stroke.Key, stroke.Modifiers) ? new ShortcutKeyGesture(stroke) : stroke;
		}

		/// <summary>Whether AltGr is down where it is reported as Ctrl+Alt. On Linux it is no modifier for WPF; on macOS Option alone types characters. Tests replace it.</summary>
		internal static Func<bool> IsAltGrDown = () => OperatingSystem.IsWindows() && Keyboard.IsKeyDown(System.Windows.Input.Key.RightAlt);

		/// <summary>Whether the key press types a character with AltGr. Then it is no shortcut: every place that looks up a key press asks this.</summary>
		public static bool IsTypedWithAltGr(Key key, ModifierKeys modifiers)
		{
			return IsCharacterWithAltGr(key, modifiers) && IsAltGrDown();
		}

		/// <summary>Whether the stroke is one that types a character with the AltGr key.</summary>
		internal static bool IsCharacterWithAltGr(Key key, ModifierKeys modifiers)
		{
			return (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == (ModifierKeys.Control | ModifierKeys.Alt)
				&& (key >= Key.A && key <= Key.Z || key >= Key.D0 && key <= Key.D9 || key >= Key.Oem1 && key <= Key.Oem102);
		}

		static readonly List<Type> withoutChords = new List<Type>();

		/// <summary>Key chords do not start while the focus is in such an element: a terminal, whose programs need Ctrl+K, Ctrl+R and the like themselves.</summary>
		public static void KeepChordsFrom(Type elementType)
		{
			if (!withoutChords.Contains(elementType))
				withoutChords.Add(elementType);
		}

		static bool HasNoChords(DependencyObject element)
		{
			for (; element != null; element = (element is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(element) : null) ?? LogicalTreeHelper.GetParent(element))
				if (withoutChords.Any(t => t.IsInstanceOfType(element)))
					return true;
			return false;
		}

		static void OnPreviewKeyDown(ChordRouter router, System.Windows.Input.KeyEventArgs e)
		{
			if (e.Handled || (withoutChords.Count > 0 && HasNoChords(e.OriginalSource as DependencyObject)))
				return;
			System.Windows.Input.Key key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
			System.Windows.Input.ICommand command;
			if (IsTypedWithAltGr(key, System.Windows.Input.Keyboard.Modifiers)) {
				router.Cancel();
				return;
			}
			switch (router.Press(key, System.Windows.Input.Keyboard.Modifiers, DateTime.UtcNow, out command)) {
				case ChordOutcome.Started:
					e.Handled = true;
					break;
				case ChordOutcome.Completed:
					if (command.CanExecute(null))
						command.Execute(null);
					e.Handled = true;
					break;
			}
		}

		/// <summary>
		/// Runs a key chord on an owner as its key presses would (the first stroke, then the second): for tests and DevFlow, because a real key press needs the
		/// key window. Returns whether the first stroke was taken and whether the second completed a chord whose command ran.
		/// </summary>
		public bool TryRunChord(UIElement owner, string firstStroke, string secondStroke, out bool executed)
		{
			executed = false;
			OwnerState state;
			ShortcutGesture chord;
			if (owner == null || !owners.TryGetValue(owner, out state) || !ShortcutGesture.TryParse(firstStroke + ", " + secondStroke, out chord) || !chord.IsChord)
				return false;
			System.Windows.Input.ICommand command;
			if (state.Chords.Press(chord.First.Key, chord.First.Modifiers, DateTime.UtcNow, out command) != ChordOutcome.Started)
				return false;
			if (state.Chords.Press(chord.Second.Key, chord.Second.Modifiers, DateTime.UtcNow, out command) != ChordOutcome.Completed)
				return true;
			if (command.CanExecute(null)) {
				command.Execute(null);
				executed = true;
			}
			return true;
		}
	}
}
