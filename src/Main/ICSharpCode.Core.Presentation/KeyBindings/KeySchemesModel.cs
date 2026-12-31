using System;
using System.Collections.Generic;
using System.Linq;

namespace ICSharpCode.Core.Presentation
{
	/// <summary>
	/// The working copy of all key schemes behind the Keyboard page: which one is chosen, and for each one that was looked at the shortcuts with the pending
	/// changes. Nothing reaches the <see cref="KeyBindingService"/> until <see cref="Commit"/>. doc/technotes/keyboard-shortcuts.md.
	/// </summary>
	public sealed class KeySchemesModel
	{
		readonly IReadOnlyList<CommandCatalogEntry> catalog;
		readonly IReadOnlyDictionary<string, string> groupLabels;
		readonly List<KeyBindingScheme> schemes;
		readonly Dictionary<string, KeyboardShortcutsModel> models = new Dictionary<string, KeyboardShortcutsModel>();
		readonly string initialId;
		bool listChanged;

		public KeySchemesModel(IReadOnlyList<CommandCatalogEntry> catalog, KeyBindingService service, IReadOnlyDictionary<string, string> groupLabels = null)
		{
			if (service == null)
				throw new ArgumentNullException("service");
			this.catalog = catalog;
			this.groupLabels = groupLabels;
			var stored = service.Schemes;
			schemes = KeyBindingSchemes.BuiltIn.Select(id => stored.FirstOrDefault(s => s.Id == id) ?? new KeyBindingScheme(id))
				.Concat(stored.Where(s => !s.IsBuiltIn)).ToList();
			ActiveId = initialId = service.ActiveScheme;
		}

		/// <summary>The schemes to choose from: those of the IDE, then those of the user.</summary>
		public IReadOnlyList<KeyBindingScheme> Schemes { get { return schemes; } }

		public string ActiveId { get; private set; }

		KeyBindingScheme ActiveScheme { get { return schemes.First(s => s.Id == ActiveId); } }

		public bool CanDelete { get { return !ActiveScheme.IsBuiltIn; } }

		/// <summary>The shortcuts of the chosen scheme. Its defaults are the keys of the scheme, so that a reset brings those back.</summary>
		public KeyboardShortcutsModel Active {
			get {
				KeyboardShortcutsModel model;
				if (!models.TryGetValue(ActiveId, out model)) {
					KeyBindingScheme scheme = ActiveScheme;
					model = new KeyboardShortcutsModel(catalog, scheme.Overrides, groupLabels, KeyBindingSchemes.KeysOf(scheme.BaseId) ?? KeyBindingSchemes.KeysOf(KeyBindingSchemes.DefaultId));
					models.Add(ActiveId, model);
				}
				return model;
			}
		}

		public void Select(string id)
		{
			if (schemes.All(s => s.Id != id))
				throw new ArgumentException("There is no scheme \"" + id + "\".", "id");
			ActiveId = id;
		}

		/// <summary>Whether a new scheme can have the name: there is none that has it, also not in other letters or as the shown name of one of the IDE.</summary>
		public bool IsFree(string name)
		{
			name = (name ?? "").Trim();
			return name.Length > 0 && !schemes.Any(s => string.Equals(s.Id, name, StringComparison.OrdinalIgnoreCase)
			                                            || string.Equals(KeyBindingSchemes.DisplayName(s.Id), name, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>Keeps the shortcuts as they are now under a name of the user, and chooses this new scheme.</summary>
		public void SaveAs(string name)
		{
			if (!IsFree(name))
				throw new ArgumentException("The name is empty or in use.", "name");
			var scheme = new KeyBindingScheme(name.Trim(), ActiveScheme.BaseId, Active.BuildOverrides());
			schemes.Add(scheme);
			listChanged = true;
			ActiveId = scheme.Id;
		}

		/// <summary>Deletes the chosen scheme of the user; the one it was based on is chosen then.</summary>
		public void Delete()
		{
			KeyBindingScheme scheme = ActiveScheme;
			if (scheme.IsBuiltIn)
				throw new InvalidOperationException("A scheme of the IDE cannot be deleted.");
			schemes.Remove(scheme);
			models.Remove(scheme.Id);
			listChanged = true;
			ActiveId = KeyBindingSchemes.IsBuiltIn(scheme.BaseId) ? scheme.BaseId : KeyBindingSchemes.DefaultId;
		}

		public bool IsDirty { get { return listChanged || ActiveId != initialId || models.Values.Any(m => m.IsDirty); } }

		/// <summary>Writes everything through the service (one write); the menus and toolbars show the new keys at once.</summary>
		public void Commit(KeyBindingService service)
		{
			if (service == null)
				throw new ArgumentNullException("service");
			service.ReplaceSchemes(ActiveId, schemes.Select(s => {
				KeyboardShortcutsModel model;
				return models.TryGetValue(s.Id, out model) ? new KeyBindingScheme(s.Id, s.BasedOn, model.BuildOverrides()) : s;
			}));
		}
	}
}
