// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// The merged Toolbox engine: WpfToolbox (WpfDesign.AddIn, WPF + WinForms) and WinUIXamlToolbox
// (WinUIXamlDesigner.AddIn, WinUI/Uno) each used to own an independent copy of the exact same
// ListBox/grouping/drag-start/selection-follows-cursor state machine, down to identical bug
// fixes (virtualization-recycled-row hit-test, portable-drag re-entrant-move guard, ListBox's
// own Selector fighting the latched drag item) - clear evidence this was genuinely shared logic,
// not incidental duplication. This class owns that ONE state machine; each framework's own
// Toolbox facade (WpfToolbox/WinUIXamlToolbox) builds SharedToolboxItems from its own tool model
// (ITool, System.Drawing.Design.ToolboxItem, a WinUI catalog entry) and delegates to it, keeping
// its own external public surface (ToolboxControl, DragDataFormat, FindItem, ...) unchanged so
// no other file in the codebase needs to know this merge happened.
//
// A single ListBox instance is reused across every scope (WPF, WinForms, WinUI) rather than one
// per designer: SetActiveScopes swaps the CollectionViewSource's Filter right before a facade
// hands the control to its own ToolsContent, so the exact same instance shows only the
// categories relevant to whichever document is active - preserving today's behavior (a WPF
// document's Tools pad shows WPF + WinForms together via ISharedToolboxHost; a WinUI document's
// Tools pad shows only WinUI categories) without needing two live ListBoxes.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.SharpDevelop.Gui
{
	/// <summary>A single Toolbox row, host-agnostic: the owning facade supplies
	/// <see cref="Payload"/> (its own tool/component identity) and the two delegates that know
	/// what to do with it - this class has no idea what an <c>ITool</c> or a WinForms
	/// <c>ToolboxItem</c> is.</summary>
	public sealed class SharedToolboxItem
	{
		public string CategoryName { get; private set; }
		readonly Func<string> categoryNameSource;
		public string DisplayName { get; }
		public ImageSource Icon { get; }
		// Assigned once when the row enters SharedToolbox. It keeps the existing, curated item
		// order stable when a document has not requested a category priority.
		internal int InsertionOrder { get; set; } = -1;

		/// <summary>Which facade this item belongs to ("wpf", "winforms", "winui", ...) - used
		/// only by <see cref="SharedToolbox.SetActiveScopes"/> to filter the shared list, never
		/// interpreted otherwise.</summary>
		public string Scope { get; }

		/// <summary>The owning facade's own tool/component identity (an <c>ITool</c>, a
		/// <c>System.Drawing.Design.ToolboxItem</c>, a catalog entry, ...) - opaque here.</summary>
		public object Payload { get; }
		public IReadOnlyList<DesignerToolboxFilterInfo> Filters { get; }

		/// <summary>True for a real draggable row; false for the per-category "Pointer" row
		/// (no <see cref="Payload"/>, exists only to let the user switch back to selection mode).</summary>
		public bool IsDraggable => Payload != null;

		/// <summary>Fills in whatever <see cref="DataObject"/> formats this item's drop targets
		/// expect - replaces the WPF/WinForms/WinUI branches every existing OnPreviewMouseMove
		/// used to hardcode inline. Null for the non-draggable "Pointer" row.</summary>
		public Action<DataObject> PackDragData { get; }

		/// <summary>Raised when this item becomes the toolbox's current selection (e.g. WPF's
		/// <c>toolService.CurrentTool = ...</c>). Null when the owning facade does not need one.</summary>
		public Action OnActivated { get; }

		public SharedToolboxItem(string categoryName, string displayName, string scope,
			ImageSource icon = null, object payload = null,
			Action<DataObject> packDragData = null, Action onActivated = null,
			IReadOnlyList<DesignerToolboxFilterInfo> filters = null)
		{
			CategoryName = categoryName ?? throw new ArgumentNullException(nameof(categoryName));
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
			Scope = scope ?? throw new ArgumentNullException(nameof(scope));
			Icon = icon;
			Payload = payload;
			PackDragData = packDragData;
			OnActivated = onActivated;
			Filters = filters ?? Array.Empty<DesignerToolboxFilterInfo>();
		}

		/// <param name="categoryName">The name of the category in the language of the IDE. It is asked again when that changes.</param>
		public SharedToolboxItem(Func<string> categoryName, string displayName, string scope,
			ImageSource icon = null, object payload = null,
			Action<DataObject> packDragData = null, Action onActivated = null,
			IReadOnlyList<DesignerToolboxFilterInfo> filters = null)
			: this(categoryName(), displayName, scope, icon, payload, packDragData, onActivated, filters)
			=> categoryNameSource = categoryName;

		internal void UpdateCategoryName() => CategoryName = categoryNameSource?.Invoke() ?? CategoryName;

		public override string ToString() => DisplayName;
	}

	/// <summary>The merged Toolbox pad engine - see this file's own header comment for why this
	/// exists and how scoping keeps today's per-designer filtering behavior unchanged.</summary>
	public sealed partial class SharedToolbox : IFilterableToolbox, INotifyPropertyChanged
	{
		static SharedToolbox instance;

		public static SharedToolbox Instance {
			get {
				SD.MainThread.VerifyAccess();
				return instance ??= new SharedToolbox();
			}
		}

		readonly ListBox toolbox = new();
		readonly CollectionViewSource itemsView = new();
		readonly List<SharedToolboxItem> items = new();
		readonly List<ToolboxContextAction> contextActions = new();
		HashSet<string> activeScopes;
		IReadOnlyDictionary<string, int>? activeCategoryPriorities;
		IReadOnlyList<DesignerToolboxFilterInfo> activeConsumerFilters = Array.Empty<DesignerToolboxFilterInfo>();
		Func<SharedToolboxItem, DesignerToolboxFilterInfo, bool>? activeCustomFilterEvaluator;
		bool resetSelectsFirst = true;
		string filterText = "";

		Point dragStartPoint;
		SharedToolboxItem dragStartItem;
		// Guards OnPreviewMouseMove against the re-entrant moves a portable drag delivers while
		// DoDragDrop is blocked - a portable (non-Windows) drag keeps pumping input through WPF's
		// normal event system while DoDragDrop blocks on its own nested DispatcherFrame, so this
		// very handler would otherwise be re-entered on every mouse move for the whole duration
		// of the drag it just started (real OLE's native modal loop on Windows never delivers
		// those moves here, which is why this guard was never needed there).
		bool isDragging;
		public string DragDiagnostic { get; private set; } = "idle";
		// Setting ListBox.SelectedItem from SelectionChanged raises SelectionChanged again. Keep
		// this tiny guard separate from isDragging so the recovery assignment itself neither
		// notifies a facade nor recursively tries to restore the same row.
		bool restoringDragSelection;

		public event EventHandler<SharedToolboxItem> SelectionChanged;

		/// <summary>Raised when the user double-clicks a draggable row or presses Enter on it - the
		/// keyboard and mouse alternative to dragging it onto the design surface.</summary>
		public event EventHandler<SharedToolboxItem> ItemInvoked;

		/// <summary>Whoever last activated scopes through <see cref="SetActiveScopes(object, bool, string[])"/>
		/// - the designer the visible list currently belongs to. Several documents of one framework
		/// share a scope, so a designer reacting to <see cref="ItemInvoked"/> or
		/// <see cref="SelectionChanged"/> checks this to know the event is meant for it.</summary>
		public object ActiveOwner { get; private set; }

		SharedToolbox()
		{
			SD.ResourceService.LanguageChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(UpdateCategoryNames);
			itemsView.Source = items;
			itemsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SharedToolboxItem.CategoryName)));
			if (itemsView.View is System.Windows.Data.ListCollectionView view)
				view.CustomSort = Comparer<SharedToolboxItem>.Create(CompareItems);
			itemsView.Filter += (_, e) => {
				var item = (SharedToolboxItem)e.Item;
				e.Accepted = (activeScopes == null || activeScopes.Contains(item.Scope))
					&& IsPermitted(item)
					&& (MatchesFilter(item) || !item.IsDraggable && Siblings(item).Any(other => IsPermitted(other) && MatchesFilter(other)));
			};

			// Disabled rather than left to the default: ItemContainerGenerator.ContainerFromItem
			// was confirmed (via direct hit-testing, in both of this class's predecessors) to
			// sometimes report a container for a virtualized/recycled row whose actual on-screen
			// position doesn't match where that item renders once the list is scrolled deep
			// enough - a real click at the reported bounds then lands on a different row.
			// DevFlow's toolbox-bounds queries work around this by walking the live visual tree
			// instead of trusting the generator, which only finds a correct answer if every item
			// is actually realized - guaranteed by disabling virtualization here. The combined
			// list is small enough (a few hundred items across every scope) that virtualization
			// has no real benefit.
			VirtualizingPanel.SetIsVirtualizing(toolbox, false);
			toolbox.ItemsSource = itemsView.View;
			toolbox.Tag = this;
			toolbox.ItemTemplate = CreateItemTemplate();
			toolbox.GroupStyle.Add(CreateGroupStyle());
			toolbox.SelectionChanged += OnSelectionChanged;
			toolbox.MouseDoubleClick += (_, e) => {
				if (ResolveItemFromEventSource(e.OriginalSource) is { IsDraggable: true } item) {
					ItemInvoked?.Invoke(this, item);
					e.Handled = true;
				}
			};
			toolbox.KeyDown += (_, e) => {
				if (e.Key == Key.Enter && SelectedItem is { IsDraggable: true } item) {
					ItemInvoked?.Invoke(this, item);
					e.Handled = true;
				}
				else if (e.Key == Key.Escape && SelectedItem is { IsDraggable: true }) {
					// Gives up the control that the next click on the design would place.
					ResetSelection();
					e.Handled = true;
				}
			};
			toolbox.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
			// Listen even when a Selector class handler has already handled the tunneled move.
			// This instance handler runs on the ListBox before the event reaches the row under
			// the pointer, so handling it while dragging prevents that row from acquiring the
			// Selector hover/selection visual.
			toolbox.AddHandler(UIElement.PreviewMouseMoveEvent,
				new MouseEventHandler(OnPreviewMouseMove), handledEventsToo: true);
		}

		/// <summary>The shared WPF control - the same instance every caller gets back, filtered
		/// to whichever scopes were last activated via <see cref="SetActiveScopes"/>.</summary>
		public object ToolboxControl => toolbox;

		public SharedToolboxItem SelectedItem => toolbox.SelectedItem as SharedToolboxItem;
		public event PropertyChangedEventHandler PropertyChanged;
		public string FilterText => filterText;
		public int VisibleItemCount => itemsView.View.Cast<object>().Count();
		/// <summary>The rows the pad currently shows (active scopes, after the filter).</summary>
		public IEnumerable<SharedToolboxItem> VisibleItems => itemsView.View.Cast<SharedToolboxItem>();

		public int ItemCount(string scope) => items.Count(item => item.Scope == scope);

		/// <summary>Every row of one scope, whether or not it is currently shown.</summary>
		public IEnumerable<SharedToolboxItem> Items(string scope) => items.Where(item => item.Scope == scope);

		public int GroupCount {
			get {
				itemsView.View?.Refresh();
				return itemsView.View?.Groups?.Count ?? 0;
			}
		}

		/// <summary>Adds items to the shared list (idempotency, e.g. "have I already added this
		/// project DLL's controls", is the calling facade's responsibility - mirrors both
		/// predecessors, which already tracked that themselves).</summary>
		public void AddItems(IEnumerable<SharedToolboxItem> newItems)
		{
			foreach (var item in newItems)
				if (!items.Any(existing => existing.Scope == item.Scope
					&& existing.CategoryName == item.CategoryName
					&& existing.DisplayName == item.DisplayName)) {
					item.InsertionOrder = items.Count;
					items.Add(item);
				}
			// List<T> raises no collection-change notification, so the CollectionViewSource.View
			// bound as the ListBox's ItemsSource won't pick up these .Add()s on its own.
			itemsView.View.Refresh();
			UpdateGroups();
		}

		/// <summary>Reads the names of the categories again in the language of the IDE. What is open, and the order, stay.</summary>
		internal void UpdateCategoryNames()
		{
			var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach (var item in items) {
				var before = item.CategoryName;
				item.UpdateCategoryName();
				if (item.CategoryName != before) renamed.TryAdd(before, item.CategoryName);
			}
			if (renamed.Count == 0) return;
			activeCategoryPriorities = activeCategoryPriorities?.GroupBy(pair => renamed.GetValueOrDefault(pair.Key, pair.Key))
				.ToDictionary(group => group.Key, group => group.Min(pair => pair.Value), StringComparer.Ordinal);
			RenameGroups(renamed);
			itemsView.View.Refresh();
			UpdateGroups();
		}

		/// <summary>Removes rows owned by a caller. This deliberately uses a predicate instead of
		/// a category name: WinForms' selectable third-party rows share the normal WinForms scope
		/// and must never remove the built-in or project catalog.</summary>
		public void RemoveItems(Func<SharedToolboxItem, bool> predicate)
		{
			if (predicate == null) throw new ArgumentNullException(nameof(predicate));
			items.RemoveAll(item => predicate(item));
			itemsView.View.Refresh();
			UpdateGroups();
		}

		/// <summary>Registers a context-menu command visible only while its scope is active. The
		/// shared pad stays framework-neutral; the action itself remains owned by its add-in. A label with ${res:...} follows
		/// the language of the IDE.</summary>
		public void RegisterContextAction(string scope, string label, Action execute)
		{
			if (String.IsNullOrWhiteSpace(scope)) throw new ArgumentException("A scope is required.", nameof(scope));
			if (String.IsNullOrWhiteSpace(label)) throw new ArgumentException("A label is required.", nameof(label));
			if (execute == null) throw new ArgumentNullException(nameof(execute));
			if (contextActions.Any(action => action.Scope == scope && action.Label == label)) return;
			contextActions.Add(new ToolboxContextAction(scope, label, execute));
			RebuildContextMenu();
		}

		void RebuildContextMenu()
		{
			var available = contextActions.Where(action => activeScopes?.Contains(action.Scope) == true).ToList();
			if (available.Count == 0) {
				toolbox.ContextMenu = null;
				return;
			}
			var menu = new ContextMenu();
			foreach (var action in available) {
				var menuItem = new MenuItem { Header = ICSharpCode.Core.StringParser.Parse(action.Label) };
				menu.Opened += (_, _) => menuItem.Header = ICSharpCode.Core.StringParser.Parse(action.Label);
				menuItem.Click += (_, _) => action.Execute();
				menu.Items.Add(menuItem);
			}
			toolbox.ContextMenu = menu;
		}

		sealed record ToolboxContextAction(string Scope, string Label, Action Execute);

		/// <summary>Applies the same case-insensitive display-name/category filter to whichever
		/// designer scopes are active. The owning pad may expose this through its search chrome.</summary>
		public void Filter(string text)
		{
			var next = text?.Trim() ?? String.Empty;
			var changed = filterText != next;
			filterText = next;
			if (changed) foldedInSearch.Clear();
			itemsView.View.Refresh();
			if (toolbox.SelectedItem is SharedToolboxItem selected && !itemsView.View.Contains(selected))
				toolbox.SelectedItem = null;
			UpdateGroups();
			if (changed) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FilterText)));
		}

		/// <summary>Looks a tool up by display name within one scope, so an insertion driven
		/// through DevFlow cannot succeed for a control that scope's Toolbox does not offer.</summary>
		public SharedToolboxItem FindItem(string scope, string displayName) =>
			items.FirstOrDefault(item => item.Scope == scope
				&& string.Equals(item.DisplayName, displayName, StringComparison.OrdinalIgnoreCase));

		/// <summary>Looks a tool up by reference identity within one scope - for a facade (e.g.
		/// WpfToolbox's own <c>ToolService.CurrentToolChanged</c> handler) that already holds the
		/// exact payload instance (an <c>ITool</c>, a WinForms <c>ToolboxItem</c>, ...) and needs
		/// the row that wraps it, e.g. to keep the visible selection in sync with an externally
		/// driven tool change.</summary>
		public SharedToolboxItem FindByPayload(string scope, object payload) =>
			items.FirstOrDefault(item => item.Scope == scope && ReferenceEquals(item.Payload, payload));

		/// <summary>Selects a specific row directly (bypassing drag/click), e.g. to mirror an
		/// externally driven tool change back onto the visible selection.</summary>
		public void Select(SharedToolboxItem item) => toolbox.SelectedItem = item;

		/// <summary>The visible row with this display name (case-insensitive), so a caller that
		/// cannot press the row itself - a DevFlow probe - can still reproduce what a user's click
		/// selects. Only currently shown rows are found: the filter and the active scopes decide
		/// what a user could have clicked.</summary>
		public SharedToolboxItem FindVisibleItem(string displayName) =>
			itemsView.View.Cast<SharedToolboxItem>().FirstOrDefault(item =>
				string.Equals(item.DisplayName, displayName, StringComparison.OrdinalIgnoreCase));

		/// <summary>Filters the shared list down to the given scopes and selects that scope's
		/// first ("Pointer") row - call this right before handing <see cref="ToolboxControl"/> to
		/// an <see cref="IToolsHost.ToolsContent"/> caller, so the one shared ListBox shows only
		/// the categories relevant to whichever document is actually active.</summary>
		public void SetActiveScopes(params string[] scopes) => SetActiveScopes(null, true, scopes);

		/// <summary>Filters the shared list down to <paramref name="scopes"/> on behalf of
		/// <paramref name="owner"/>. A framework whose categories start with a "Pointer" row selects it
		/// (<paramref name="selectFirst"/>); one without that row leaves nothing selected, so a stray
		/// Enter does not insert whatever control happens to come first.</summary>
		public void SetActiveScopes(object owner, bool selectFirst, params string[] scopes)
			=> SetActiveScopes(owner, selectFirst, categoryPriorities: null, scopes);

		/// <summary>Like <see cref="SetActiveScopes(object,bool,string[])"/>, but lets the active
		/// document put selected categories before the otherwise curated insertion order. A priority
		/// only affects category order; rows within a category retain their original order. This is
		/// deliberately scoped to <paramref name="owner"/>, because one shared ListBox can serve
		/// documents with different toolbox conventions.</summary>
		public void SetActiveScopes(object owner, bool selectFirst, IReadOnlyDictionary<string, int>? categoryPriorities, params string[] scopes)
			=> SetActiveScopes(owner, selectFirst, categoryPriorities, Array.Empty<DesignerToolboxFilterInfo>(), scopes);

		public void SetActiveScopes(object owner, bool selectFirst, IReadOnlyDictionary<string, int>? categoryPriorities,
			IReadOnlyList<DesignerToolboxFilterInfo>? consumerFilters, params string[] scopes)
			=> SetActiveScopes(owner, selectFirst, categoryPriorities, consumerFilters, customFilterEvaluator: null, scopes);

		/// <summary>Like the filter-aware overload, with an optional decision supplied by the active
		/// designer for an item's <c>ToolboxItemFilterType.Custom</c> rules. The shared pad never
		/// loads a project assembly to make that decision: the evaluator receives only the already
		/// discovered row and its transport-safe filter metadata. Without one, Custom remains
		/// permissive for backward compatibility.</summary>
		public void SetActiveScopes(object owner, bool selectFirst, IReadOnlyDictionary<string, int>? categoryPriorities,
			IReadOnlyList<DesignerToolboxFilterInfo>? consumerFilters,
			Func<SharedToolboxItem, DesignerToolboxFilterInfo, bool>? customFilterEvaluator, params string[] scopes)
		{
			var nextScopes = new HashSet<string>(scopes, StringComparer.Ordinal);
			var nextPriorities = categoryPriorities == null || categoryPriorities.Count == 0
				? null
				: new Dictionary<string, int>(categoryPriorities, StringComparer.Ordinal);
			// Source and Design now remain mounted side by side. They return this same control,
			// so a focus-only transition within one facade must not refresh the view or reset the
			// user's selected tool back to Pointer. A different owner or scope still changes the
			// drag destination/filter and follows the normal reset path.
			if (ReferenceEquals(ActiveOwner, owner) && activeScopes != null && activeScopes.SetEquals(nextScopes)
				&& SamePriorities(activeCategoryPriorities, nextPriorities)
				&& SameFilters(activeConsumerFilters, consumerFilters)
				&& ReferenceEquals(activeCustomFilterEvaluator, customFilterEvaluator))
				return;
			ActiveOwner = owner;
			activeScopes = nextScopes;
			activeCategoryPriorities = nextPriorities;
			activeConsumerFilters = consumerFilters ?? Array.Empty<DesignerToolboxFilterInfo>();
			activeCustomFilterEvaluator = customFilterEvaluator;
			RebuildContextMenu();
			itemsView.View.Refresh();
			UpdateGroups();
			resetSelectsFirst = selectFirst;
			if (selectFirst)
				SelectFirstInActiveScope();
			else if (toolbox.SelectedItem is SharedToolboxItem selected && !activeScopes.Contains(selected.Scope))
				toolbox.SelectedItem = null;
		}

		bool IsPermitted(SharedToolboxItem item)
		{
			if (activeConsumerFilters.Count == 0 && activeCustomFilterEvaluator == null)
				return true;
			foreach (var rule in item.Filters) {
				if (string.IsNullOrWhiteSpace(rule.FilterString)) continue;
				var hasConsumerRule = activeConsumerFilters.Any(candidate =>
					string.Equals(candidate.FilterString, rule.FilterString, StringComparison.OrdinalIgnoreCase));
				// Registering a Custom evaluator must not change the established Require/Prevent
				// contract for a designer that declares no ordinary consumer filters.
				if (activeConsumerFilters.Count > 0 && string.Equals(rule.FilterType, "Require", StringComparison.OrdinalIgnoreCase) && !hasConsumerRule)
					return false;
				if (activeConsumerFilters.Count > 0 && string.Equals(rule.FilterType, "Prevent", StringComparison.OrdinalIgnoreCase) && hasConsumerRule)
					return false;
				if (string.Equals(rule.FilterType, "Custom", StringComparison.OrdinalIgnoreCase)
					&& activeCustomFilterEvaluator != null)
				{
					// Custom is deliberately evaluated only by the active designer. Metadata discovery
					// stays process-isolated, and a Custom rule cannot make us reflectively load its
					// project control in the workbench process.
					try {
						if (!activeCustomFilterEvaluator(item, rule))
							return false;
					}
					catch (Exception) {
						// Keep the prior fail-open behaviour if a designer's optional evaluator fails;
						// one bad rule must not make the whole Toolbox disappear.
					}
				}
			}
			return true;
		}

		static bool SamePriorities(IReadOnlyDictionary<string, int>? left, IReadOnlyDictionary<string, int>? right)
		{
			if (ReferenceEquals(left, right)) return true;
			if (left == null || right == null || left.Count != right.Count) return false;
			return left.All(pair => right.TryGetValue(pair.Key, out var priority) && priority == pair.Value);
		}

		static bool SameFilters(IReadOnlyList<DesignerToolboxFilterInfo> left, IReadOnlyList<DesignerToolboxFilterInfo>? right)
		{
			right ??= Array.Empty<DesignerToolboxFilterInfo>();
			if (left.Count != right.Count) return false;
			return left.Zip(right, (a, b) => string.Equals(a.FilterString, b.FilterString, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(a.FilterType, b.FilterType, StringComparison.OrdinalIgnoreCase)).All(equal => equal);
		}

		int CompareItems(SharedToolboxItem? left, SharedToolboxItem? right)
		{
			if (ReferenceEquals(left, right)) return 0;
			if (left == null) return -1;
			if (right == null) return 1;
			// What was typed in full comes before the names that contain it, and its groups first.
			var isTyped = IsTyped(right).CompareTo(IsTyped(left));
			if (isTyped != 0) return isTyped;
			var leftPriority = CategoryPriority(left.CategoryName);
			var rightPriority = CategoryPriority(right.CategoryName);
			var priority = leftPriority.CompareTo(rightPriority);
			return priority != 0 ? priority : left.InsertionOrder.CompareTo(right.InsertionOrder);
		}

		/// <summary>The Pointer of a group stays above the control that was typed in full.</summary>
		bool IsTyped(SharedToolboxItem item) => filterText.Length > 0
			&& (string.Equals(item.DisplayName, filterText, StringComparison.OrdinalIgnoreCase) || !item.IsDraggable && Siblings(item).Any(IsTyped));

		bool MatchesFilter(SharedToolboxItem item) => String.IsNullOrEmpty(filterText)
			|| item.DisplayName.IndexOf(filterText, StringComparison.OrdinalIgnoreCase) >= 0
			|| item.CategoryName.IndexOf(filterText, StringComparison.OrdinalIgnoreCase) >= 0;

		/// <summary>The controls in the group of a Pointer row, which is shown as long as one of them is.</summary>
		IEnumerable<SharedToolboxItem> Siblings(SharedToolboxItem pointer)
			=> items.Where(other => other.IsDraggable && other.Scope == pointer.Scope && other.CategoryName == pointer.CategoryName);

		int CategoryPriority(string category) => activeCategoryPriorities != null
			&& activeCategoryPriorities.TryGetValue(category, out var priority) ? priority : int.MaxValue;

		/// <summary>True when <paramref name="scope"/> is one of the scopes currently shown.</summary>
		public bool IsScopeActive(string scope) => activeScopes != null && activeScopes.Contains(scope);

		void SelectFirstInActiveScope()
		{
			// A Pointer that can be seen, where there is one.
			var first = VisibleItems.FirstOrDefault(item => !item.IsDraggable && IsGroupOpen(item.CategoryName))
				?? items.FirstOrDefault(item => activeScopes.Contains(item.Scope));
			// A ListBox ignores a row that the filter hides, and the control chosen before would stay chosen.
			toolbox.SelectedItem = first == null || itemsView.View.Contains(first) ? first : VisibleItems.FirstOrDefault(item => !item.IsDraggable);
		}

		/// <summary>Resets the selection back to whichever scope's first ("Pointer") row is
		/// active - called by a facade after a drop completes, mirroring both predecessors'
		/// ResetToolSelection.</summary>
		public void ResetSelection()
		{
			if (resetSelectsFirst)
				SelectFirstInActiveScope();
			else
				toolbox.SelectedItem = null;
		}

		static DataTemplate CreateItemTemplate()
		{
			var iconImage = new FrameworkElementFactory(typeof(Image));
			iconImage.SetValue(FrameworkElement.WidthProperty, 16d);
			iconImage.SetValue(FrameworkElement.HeightProperty, 16d);
			iconImage.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 4, 0));
			iconImage.SetBinding(Image.SourceProperty, new Binding(nameof(SharedToolboxItem.Icon)));

			var text = new FrameworkElementFactory(typeof(TextBlock));
			text.SetBinding(TextBlock.TextProperty, new Binding(nameof(SharedToolboxItem.DisplayName)));
			text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

			var panel = new FrameworkElementFactory(typeof(StackPanel));
			panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
			panel.AppendChild(iconImage);
			panel.AppendChild(text);

			return new DataTemplate(typeof(SharedToolboxItem)) { VisualTree = panel };
		}

		void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			// ListBox's own built-in Selector keeps tracking MouseMove and updating SelectedItem
			// to whatever row is under the cursor while the button is held - completely
			// independent of (and not suppressed by) isDragging's guard on
			// OnPreviewMouseMove, since that guard only protects this class's own handler, not
			// the ListBox's internal one. Once a portable drag is actually under way, it keeps
			// routing every subsequent MouseMove through WPF's normal event system, so the
			// Selector goes on reassigning SelectedItem for the ENTIRE remaining duration of the
			// drag - ignore its opinion until the drag ends; dragStartItem is authoritative.
			if (isDragging) {
				// Ignoring the event is not sufficient: Selector has already assigned the item
				// under the pointer to SelectedItem by the time this handler runs. Consumers such
				// as a designer's drop target read SelectedItem directly, so they would create the
				// control currently under the pointer rather than the one the user grabbed. Restore
				// the latched item synchronously and suppress the resulting nested notification.
				if (!restoringDragSelection && dragStartItem != null
					&& !ReferenceEquals(toolbox.SelectedItem, dragStartItem)) {
					restoringDragSelection = true;
					try {
						toolbox.SelectedItem = dragStartItem;
					} finally {
						restoringDragSelection = false;
					}
				}
				return;
			}
			if (restoringDragSelection)
				return;
			// Chosen by its first letter, by a probe or by the designer: it must be seen.
			if (toolbox.SelectedItem is SharedToolboxItem { IsDraggable: true } chosen && !IsGroupOpen(chosen.CategoryName))
				SetGroupOpen(chosen.CategoryName, true);
			(toolbox.SelectedItem as SharedToolboxItem)?.OnActivated?.Invoke();
			SelectionChanged?.Invoke(this, toolbox.SelectedItem as SharedToolboxItem);
		}

		void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
		{
			dragStartPoint = e.GetPosition(toolbox);

			// Latch WHICH row the press landed on, rather than reading toolbox.SelectedItem later
			// when the drag threshold is finally exceeded: the pointer has usually already moved
			// across other rows by then, and ListBox keeps moving its selection to whatever row
			// is under the cursor while the button is held - so SelectedItem at threshold time is
			// frequently a different control than the one the user actually grabbed. Fall back to
			// SelectedItem when the press did not land on a draggable row at all (the "Pointer"
			// row, a group header, or the empty area below the last item).
			var pressedItem = ResolveItemFromEventSource(e.OriginalSource);
			dragStartItem = pressedItem?.IsDraggable == true ? pressedItem
				// The header of a group folds it, and drags nothing.
				: IsInGroupHeader(e.OriginalSource) ? null : toolbox.SelectedItem as SharedToolboxItem;
			DragDiagnostic = "down: item=" + (dragStartItem?.DisplayName ?? "<none>");
		}

		static SharedToolboxItem ResolveItemFromEventSource(object originalSource)
		{
			for (var node = originalSource as DependencyObject; node != null;) {
				if (node is ListBoxItem listBoxItem)
					return listBoxItem.DataContext as SharedToolboxItem;
				node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
					? VisualTreeHelper.GetParent(node)
					: LogicalTreeHelper.GetParent(node);
			}
			return null;
		}

		void OnPreviewMouseMove(object sender, MouseEventArgs e)
		{
			if (isDragging) {
				// Portable DragDrop pumps ordinary mouse input through the source control. Do
				// not merely return here: an unhandled routed move reaches Selector's normal
				// mouse handling and visually selects the row beneath the pointer.
				e.Handled = true;
				return;
			}
			if (e.LeftButton != MouseButtonState.Pressed)
				return;

			var position = e.GetPosition(toolbox);
			if (Math.Abs(position.X - dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
				&& Math.Abs(position.Y - dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
				return;

			// dragStartItem (latched on mouse-down), NOT toolbox.SelectedItem - see
			// OnPreviewMouseLeftButtonDown's own comment on why the live selection is unreliable.
			var item = dragStartItem;
			if (item?.IsDraggable != true)
			{
				DragDiagnostic = "threshold: no draggable item";
				return;
			}

			toolbox.SelectedItem = item;
			item.OnActivated?.Invoke();

			var data = new DataObject();
			item.PackDragData?.Invoke(data);

			isDragging = true;
			DragDiagnostic = "drag-start: " + item.DisplayName;
			// Do NOT clear IsHitTestVisible here to keep the dragged row visibly selected. It
			// stops the whole gesture under LibreWPF: the portable drag loop
			// (PortableDragDropOperation.RunCore) tracks the drag by pumping pointer events
			// through ProGPU's hit-test index, and that index only contains hit-testable owners,
			// so removing the source makes the drag die immediately rather than merely stopping
			// the hover visual. Real Windows OLE runs its own native modal loop and never consults
			// that index, which is why the same line is harmless there and fatal here.
			//
			// The hover/selection problem it was aimed at is already handled twice over, without
			// touching hit testing: OnPreviewMouseMove marks moves handled while isDragging, and
			// OnSelectionChanged restores dragStartItem if Selector reassigns it anyway.
			try {
				var effect = DragDrop.DoDragDrop(toolbox, data, DragDropEffects.Copy);
				DragDiagnostic = "drag-complete: " + item.DisplayName + " effect=" + effect;
			} catch (Exception ex) {
				DragDiagnostic = "drag-error: " + ex.GetBaseException().Message;
				throw;
			} finally {
				isDragging = false;
				ResetSelection();
				dragStartItem = null;
			}
		}
	}
}
