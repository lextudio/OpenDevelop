#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using System.Xml;
using ICSharpCode.Core;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The walkthroughs (<c>OpenDevelop.Extensibility.Shell.Walkthrough</c>) of every enabled extension, read from their
	/// manifests, and the user's progress in them. Used on the main thread only.
	/// </summary>
	public sealed class WalkthroughService
	{
		/// <summary>Where the manifest generator lists the walkthroughs.</summary>
		public const string Path = "/SharpDevelop/Workbench/Walkthroughs";

		const string PropertiesKey = "OpenDevelop.Walkthroughs";
		const string DoneKey = "Done";
		const string ReopenedKey = "Reopened";
		const string CollapsedKey = "Collapsed";

		// The headings in their order in the pad; those of extensions come after them, and the one for the rest is the last.
		static readonly string[] knownGroups = new[] {
			WalkthroughGroup.StartHere, WalkthroughGroup.Applications, WalkthroughGroup.Languages,
			WalkthroughGroup.DebuggingAndTests, WalkthroughGroup.GitAndPublishing, WalkthroughGroup.ToolsAndExtensions,
		}.Select(group => group.Title).ToArray();
		internal const string CommonGroup = "${res:Walkthrough.Group.More}";

		static WalkthroughService current;

		readonly Func<IEnumerable<Codon>> readWalkthroughs;
		readonly Func<Codon, IEnumerable<Codon>> readSteps;
		readonly Properties properties;
		readonly HashSet<string> done;
		// Steps the user marked as not done while their condition was true: it must have been false before it counts again.
		readonly HashSet<string> reopened;
		readonly Dictionary<Codon, WalkthroughItem> items = new Dictionary<Codon, WalkthroughItem>();
		string[] shown;

		/// <param name="readWalkthroughs">The Walkthrough codons.</param>
		/// <param name="readSteps">The Step codons of a Walkthrough codon.</param>
		/// <param name="properties">Where the progress is kept.</param>
		public WalkthroughService(Func<IEnumerable<Codon>> readWalkthroughs, Func<Codon, IEnumerable<Codon>> readSteps, Properties properties)
		{
			this.readWalkthroughs = readWalkthroughs ?? throw new ArgumentNullException(nameof(readWalkthroughs));
			this.readSteps = readSteps ?? throw new ArgumentNullException(nameof(readSteps));
			this.properties = properties ?? throw new ArgumentNullException(nameof(properties));
			done = new HashSet<string>(properties.GetList<string>(DoneKey), StringComparer.Ordinal);
			reopened = new HashSet<string>(properties.GetList<string>(ReopenedKey), StringComparer.Ordinal);
		}

		/// <summary>The IDE's service. From its first use on it follows the state of the IDE, whether or not a view shows it.</summary>
		public static WalkthroughService Current {
			get {
				if (current == null) {
					current = new WalkthroughService(
						() => AddInTree.GetTreeNode(Path, false)?.Codons ?? Enumerable.Empty<Codon>(),
						codon => AddInTree.GetTreeNode(Path + "/" + codon.Id, false)?.Codons ?? Enumerable.Empty<Codon>(),
						SD.PropertyService.NestedProperties(PropertiesKey));
					current.FollowTheIde();
				}
				return current;
			}
		}

		/// <summary>Raised when the list or the state of a step changed.</summary>
		public event EventHandler Changed;

		/// <summary>The walkthroughs that are visible now, in order. The same walkthrough stays the same object.</summary>
		public IReadOnlyList<WalkthroughItem> Walkthroughs => readWalkthroughs()
			.Where(c => c.Name == "Walkthrough" && c.AddIn?.Suspended != true && Condition.GetFailedAction(c.Conditions, null) == ConditionFailedAction.Nothing)
			.OrderBy(c => int.TryParse(c.Properties["order"], out int order) ? order : 0) // stable: then as the manifests list them
			.Select(ItemOf).ToArray();

		/// <summary><see cref="Walkthroughs"/> under the headings of the pad, in the order of the headings; none without a walkthrough.</summary>
		public IReadOnlyList<WalkthroughItemGroup> Groups => Walkthroughs.GroupBy(w => StringParser.Parse(w.Group), StringComparer.CurrentCulture)
			.OrderBy(group => group.Min(w => Array.IndexOf(knownGroups, w.Group) is >= 0 and int known ? known : w.Group == CommonGroup ? int.MaxValue : knownGroups.Length))
			.Select(group => new WalkthroughItemGroup(this, group.First().Group, group.Key, group.ToArray())).ToArray();

		internal bool IsCollapsed(string group) => properties.GetList<string>(CollapsedKey).Contains(group);

		internal void SetCollapsed(string group, bool value)
		{
			var collapsed = properties.GetList<string>(CollapsedKey).Where(g => g != group);
			properties.SetList(CollapsedKey, (value ? collapsed.Append(group) : collapsed).ToArray());
		}

		/// <summary>
		/// The walkthrough whose steps the pad shows; null while it shows the list. Only its steps are done by what happens in the
		/// IDE: many walkthroughs have steps like "Create a project", and the others would be finished without having been opened.
		/// </summary>
		public WalkthroughItem Open { get; set; }

		/// <summary>
		/// Marks the steps of <see cref="Open"/> whose condition is true now as done, and raises <see cref="Changed"/> when anything
		/// changed.
		/// </summary>
		public void Refresh()
		{
			IReadOnlyList<WalkthroughItem> visible = Walkthroughs;
			bool stepsChanged = false;
			foreach (WalkthroughStepItem step in visible.SelectMany(w => w.Steps)) {
				bool isOpen = Open?.Steps.Contains(step) == true, isReopened = reopened.Contains(step.Key);
				if (step.IsDone || step.CompletedWhen.Count == 0 || !isOpen && !isReopened)
					continue;
				if (Condition.GetFailedAction(step.CompletedWhen, null) != ConditionFailedAction.Nothing)
					stepsChanged |= reopened.Remove(step.Key);
				else if (!isReopened)
					stepsChanged |= done.Add(step.Key);
			}
			if (stepsChanged)
				Save();
			string[] ids = visible.Select(w => w.Id).ToArray();
			bool listChanged = shown != null && !shown.SequenceEqual(ids);
			shown = ids;
			if (stepsChanged || listChanged)
				Changed?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>
		/// The IDE did what <paramref name="command"/> does, by another command such as F5: marks the steps of <see cref="Open"/>
		/// whose button is that command and that have no condition, as the button itself would.
		/// </summary>
		internal void MarkAction(Type command)
		{
			foreach (WalkthroughStepItem step in Open?.Steps.Where(s => s.CompletedWhen.Count == 0 && s.ActionClass == command.FullName) ?? Enumerable.Empty<WalkthroughStepItem>())
				step.IsDone = true;
		}

		/// <summary><see cref="MarkAction"/> for the IDE's service; nothing while no view has used it, as no walkthrough is open then.</summary>
		internal static void OnActionDone(Type command) => current?.MarkAction(command);

		internal bool IsDone(string key) => done.Contains(key);

		internal void SetDone(WalkthroughStepItem step, bool value)
		{
			if (!(value ? done.Add(step.Key) : done.Remove(step.Key)))
				return;
			if (value)
				reopened.Remove(step.Key);
			else if (step.CompletedWhen.Count > 0)
				reopened.Add(step.Key);
			Save();
			Changed?.Invoke(this, EventArgs.Empty);
		}

		void Save()
		{
			properties.SetList(DoneKey, done.OrderBy(k => k, StringComparer.Ordinal));
			properties.SetList(ReopenedKey, reopened.OrderBy(k => k, StringComparer.Ordinal));
		}

		WalkthroughItem ItemOf(Codon codon)
		{
			if (!items.TryGetValue(codon, out WalkthroughItem item))
				items.Add(codon, item = new WalkthroughItem(this, codon, readSteps(codon).Where(s => s.Name == "Step")));
			return item;
		}

		void FollowTheIde()
		{
			// WPF suggests a requery with nearly every input; several within half a second make one evaluation.
			var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
			timer.Tick += (sender, e) => {
				timer.Stop();
				Refresh();
			};
			requerySuggested = (sender, e) => {
				if (!timer.IsEnabled)
					timer.Start();
			};
			CommandManager.RequerySuggested += requerySuggested;
			timer.Start();
			// A text that is pasted and saved at once needs saving for less than the half second.
			if (SD.GetService<ICSharpCode.SharpDevelop.Workbench.IWorkbench>() is { } workbench) {
				workbench.ActiveViewContentChanged += delegate { FollowTheActiveDocument(); };
				FollowTheActiveDocument();
			}
		}

		void FollowTheActiveDocument()
		{
			if (followedDocument != null)
				followedDocument.IsDirtyChanged -= OnDirtyChanged;
			followedDocument = SD.Workbench.ActiveViewContent;
			if (followedDocument != null)
				followedDocument.IsDirtyChanged += OnDirtyChanged;
		}

		void OnDirtyChanged(object sender, EventArgs e)
		{
			if (followedDocument?.IsDirty == true)
				Refresh();
		}

		ICanBeDirty followedDocument;

		EventHandler requerySuggested; // CommandManager keeps only a weak reference to it

		/// <summary>Conditions the manifest generator wrote as XML text into an attribute; none for a missing one.</summary>
		internal static IReadOnlyList<ICondition> ReadConditions(string text, AddIn addIn)
		{
			if (string.IsNullOrEmpty(text))
				return Array.Empty<ICondition>();
			using (var reader = XmlReader.Create(new StringReader("<When>" + text + "</When>"))) {
				reader.MoveToContent();
				return Condition.ReadConditionList(reader, "When", addIn);
			}
		}
	}

	/// <summary>A heading of the Walkthroughs pad with its walkthroughs.</summary>
	public sealed class WalkthroughItemGroup
	{
		readonly WalkthroughService service;
		readonly string id; // the title before it is translated, so that the state stays when the language changes

		internal WalkthroughItemGroup(WalkthroughService service, string id, string title, IReadOnlyList<WalkthroughItem> walkthroughs)
		{
			this.service = service;
			this.id = id;
			Title = title;
			Walkthroughs = walkthroughs;
		}

		public string Title { get; }

		public IReadOnlyList<WalkthroughItem> Walkthroughs { get; }

		public int DoneCount => Walkthroughs.Count(w => w.IsDone);

		/// <summary>Whether the user closed it in the pad; kept with the progress.</summary>
		public bool IsCollapsed {
			get => service.IsCollapsed(id);
			set => service.SetCollapsed(id, value);
		}
	}

	/// <summary>A walkthrough as the IDE shows it.</summary>
	public sealed class WalkthroughItem
	{
		readonly Codon codon;

		internal WalkthroughItem(WalkthroughService service, Codon codon, IEnumerable<Codon> steps)
		{
			this.codon = codon;
			Steps = steps.Select(s => new WalkthroughStepItem(service, this, s)).ToArray();
		}

		/// <summary>The extension's id and the walkthrough's own, joined: unique among all extensions.</summary>
		public string Id => codon.Id;

		/// <summary>The title in the IDE's current language, as the other texts are.</summary>
		public string Title => StringParser.Parse(codon.Properties["title"]);

		public string Description => StringParser.Parse(codon.Properties["description"]);

		/// <summary>The title of its heading in the pad, as the manifest has it.</summary>
		internal string Group => codon.Properties["group"] is { Length: > 0 } group ? group : WalkthroughService.CommonGroup;

		public IReadOnlyList<WalkthroughStepItem> Steps { get; }

		public int DoneCount => Steps.Count(s => s.IsDone);

		public bool IsDone => DoneCount == Steps.Count;
	}

	/// <summary>A step of a <see cref="WalkthroughItem"/>.</summary>
	public sealed class WalkthroughStepItem
	{
		readonly WalkthroughService service;
		readonly Codon codon;

		internal WalkthroughStepItem(WalkthroughService service, WalkthroughItem walkthrough, Codon codon)
		{
			this.service = service;
			this.codon = codon;
			Key = walkthrough.Id + "/" + codon.Id;
			CompletedWhen = WalkthroughService.ReadConditions(codon.Properties["donewhen"], codon.AddIn);
			if (HasAction)
				ActionCommand = new StepCommand(this, CreateCommand());
		}

		internal string Key { get; }

		internal IReadOnlyList<ICondition> CompletedWhen { get; }

		/// <summary>The full name of the class of the button's command; null or empty without one.</summary>
		internal string ActionClass => codon.Properties["class"];

		public string Id => codon.Id;

		public string Title => StringParser.Parse(codon.Properties["title"]);

		public string Text => StringParser.Parse(codon.Properties["text"]);

		/// <summary>Whether the step is done; setting it is the user's mark, which goes before the step's condition.</summary>
		public bool IsDone {
			get => service.IsDone(Key);
			set => service.SetDone(this, value);
		}

		bool HasAction => codon.Properties.Contains("class") || codon.Properties.Contains("link");

		/// <summary>The text of the step's button; null without a button.</summary>
		public string ActionText => HasAction ? StringParser.Parse(codon.Properties["label"]) : null;

		/// <summary>
		/// The step's button: runs the extension's command, which loads the extension as its menu item would, or opens the
		/// page. Null without a button.
		/// </summary>
		public ICommand ActionCommand { get; }

		/// <summary>Whether the button marks the step as done, because the step has no condition that would.</summary>
		public bool IsCompletedByAction => ActionCommand != null && CompletedWhen.Count == 0;

		/// <summary>The full path of the picture; null without one or when the file is missing.</summary>
		public string PicturePath {
			get {
				string picture = codon.Properties["picture"], manifest = codon.AddIn?.FileName;
				if (string.IsNullOrEmpty(picture) || string.IsNullOrEmpty(manifest))
					return null;
				string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(manifest), picture.Replace('/', System.IO.Path.DirectorySeparatorChar));
				return File.Exists(path) ? path : null;
			}
		}

		public string PictureDescription => StringParser.Parse(codon.Properties["picturedescription"]);

		ICommand CreateCommand()
		{
			// The same command a menu item with these attributes has.
			var itemProperties = new Properties();
			string kind = codon.Properties.Contains("class") ? "class" : "link";
			itemProperties[kind] = codon.Properties[kind];
			IReadOnlyList<ICondition> conditions = WalkthroughService.ReadConditions(codon.Properties["actionwhen"], codon.AddIn);
			return CommandWrapper.CreateLazyCommand(new Codon(codon.AddIn, "MenuItem", itemProperties, conditions), conditions);
		}

		sealed class StepCommand : ICommand
		{
			readonly WalkthroughStepItem step;
			readonly ICommand command;

			public StepCommand(WalkthroughStepItem step, ICommand command)
			{
				this.step = step;
				this.command = command;
			}

			public event EventHandler CanExecuteChanged {
				add => command.CanExecuteChanged += value;
				remove => command.CanExecuteChanged -= value;
			}

			public bool CanExecute(object parameter) => command.CanExecute(parameter);

			public void Execute(object parameter)
			{
				if (!command.CanExecute(parameter))
					return;
				command.Execute(parameter);
				if (step.IsCompletedByAction)
					step.IsDone = true;
			}
		}
	}
}
