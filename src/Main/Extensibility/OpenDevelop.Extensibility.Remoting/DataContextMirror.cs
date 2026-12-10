using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Extensibility.Remoting
{
	/// <summary>One edit of a tagged text on the wire (<see cref="Editor.TextEdit"/>).</summary>
	public sealed class RemoteTextEdit
	{
		public int Start { get; set; }
		public int Length { get; set; }
		public string Text { get; set; } = "";
	}

	/// <summary>A tagger's marker tag on the wire (<see cref="Editor.TextMarkerTag"/>): its kind by name.</summary>
	public sealed class RemoteTextMarkerTag
	{
		public int Start { get; set; }
		public int Length { get; set; }
		/// <summary>The range's <see cref="Editor.TextMarkerTag.TrackingMode"/> by name; null for EdgeExclusive.</summary>
		public string? TrackingMode { get; set; }
		public string Kind { get; set; } = "";
		public string? ToolTip { get; set; }
		/// <summary>The classification type's name of a Classification tag.</summary>
		public string? Classification { get; set; }
		/// <summary>An extension classification's first parent (<see cref="Editor.TextMarkerTag.BaseClassification"/>).</summary>
		public string? BaseClassification { get; set; }
		/// <summary>An extension classification's style (<see cref="Editor.TextMarkerTag.ClassificationStyle"/>): its display name, or null for none.</summary>
		public string? StyleName { get; set; }
		/// <summary>The style's colors as <c>#RRGGBB</c>, or <c>sys:</c> and a system color's GetSysColor index.</summary>
		public string? LightForeground { get; set; }
		public string? LightBackground { get; set; }
		public string? DarkForeground { get; set; }
		public string? DarkBackground { get; set; }
		public int TextStyle { get; set; }
		/// <summary>The style's font family name and size in points; null for the editor's.</summary>
		public string? FontFamily { get; set; }
		public double? FontSize { get; set; }
		/// <summary>The style's foreground and background opacities (0 to 1); null for opaque.</summary>
		public double? ForegroundOpacity { get; set; }
		public double? BackgroundOpacity { get; set; }
		/// <summary>A Styled tag's marker style: its name, the border colors in the same form as the colors above (the backgrounds use the fields above), thickness, dash style and z-order.</summary>
		public string? MarkerStyle { get; set; }
		public string? LightBorder { get; set; }
		public string? DarkBorder { get; set; }
		public double? BorderThickness { get; set; }
		public string? BorderDashStyle { get; set; }
		public int ZIndex { get; set; }
		public bool? IsUserVisible { get; set; }
		/// <summary>A CodeLens tag's element: its kind's name, description, unique identifier and properties.</summary>
		public string? CodeElementKind { get; set; }
		public string? CodeElementDescription { get; set; }
		public string? CodeElementId { get; set; }
		public Dictionary<string, string>? CodeElementProperties { get; set; }
		public Guid? CodeElementProjectGuid { get; set; }
		/// <summary>A CodeLens tag's DisplayBeforeCreatingCodeLenses.</summary>
		public bool CodeElementDisplayBefore { get; set; }

		public static RemoteTextMarkerTag From(Editor.TextMarkerTag tag)
		{
			var remote = new RemoteTextMarkerTag {
				Start = tag.Range.Start, Length = tag.Range.Length, Kind = tag.Kind.ToString(),
				TrackingMode = tag.TrackingMode == Editor.TextRangeTrackingMode.EdgeExclusive ? null : tag.TrackingMode.ToString(), ToolTip = tag.ToolTip, Classification = tag.Classification,
				BaseClassification = tag.BaseClassification,
			};
			if (tag.CodeLens is { } codeLens) {
				remote.CodeElementKind = codeLens.Kind.Name;
				remote.CodeElementDescription = codeLens.Description;
				remote.CodeElementId = codeLens.UniqueIdentifier;
				if (codeLens.Properties is { Count: > 0 } properties)
					remote.CodeElementProperties = new Dictionary<string, string>(properties);
				if (codeLens.ProjectGuid != Guid.Empty)
					remote.CodeElementProjectGuid = codeLens.ProjectGuid;
				remote.CodeElementDisplayBefore = codeLens.DisplayBeforeCreatingCodeLenses;
			}
			if (tag.ClassificationStyle is { } style) {
				remote.StyleName = style.DisplayName;
				remote.TextStyle = (int)style.TextStyle;
				remote.FontFamily = style.FontFamily?.Name;
				remote.FontSize = style.FontSize;
				remote.ForegroundOpacity = style.ForegroundOpacity;
				remote.BackgroundOpacity = style.BackgroundOpacity;
				if (style.ThemedColors.TryGetValue(Editor.Theme.KnownValues.Light, out var light)) {
					remote.LightForeground = ToHex(light.ForegroundColor);
					remote.LightBackground = ToHex(light.BackgroundColor);
				}
				if (style.ThemedColors.TryGetValue(Editor.Theme.KnownValues.Dark, out var dark)) {
					remote.DarkForeground = ToHex(dark.ForegroundColor);
					remote.DarkBackground = ToHex(dark.BackgroundColor);
				}
			}
			if (tag.MarkerStyle is { } marker) {
				remote.MarkerStyle = marker.Name;
				remote.StyleName = marker.DisplayName;
				remote.BorderThickness = marker.BorderThickness;
				remote.BorderDashStyle = marker.BorderDashStyle.Name;
				remote.ZIndex = marker.ZIndex;
				remote.IsUserVisible = marker.IsUserVisible ? null : false;
				if (marker.ThemedColors.TryGetValue(Editor.Theme.KnownValues.Light, out var light)) {
					remote.LightBackground = ToHex(light.BackgroundColor);
					remote.LightBorder = ToHex(light.BorderColor);
				}
				if (marker.ThemedColors.TryGetValue(Editor.Theme.KnownValues.Dark, out var dark)) {
					remote.DarkBackground = ToHex(dark.BackgroundColor);
					remote.DarkBorder = ToHex(dark.BorderColor);
				}
			}
			return remote;
		}

		// "#RRGGBB" for an RGB color, "sys:<index>" for a system color (its GetSysColor index; the IDE resolves it).
		static string? ToHex(Editor.UIColor? color)
			=> color == null ? null
				: color.TryGetRgb(out byte r, out byte g, out byte b) ? $"#{r:X2}{g:X2}{b:X2}"
				: color.TryGetSysColor(out uint index) ? "sys:" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";

		static Editor.UIColor? FromHex(string? hex)
		{
			if (hex is { Length: 7 } && hex[0] == '#' && uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out uint rgb))
				return rgb;
			if (hex != null && hex.StartsWith("sys:", StringComparison.Ordinal)
				&& uint.TryParse(hex.AsSpan(4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint index))
				return Editor.UIColor.SysColor(index);
			return null;
		}

		public Editor.TextMarkerTag ToTag() => ToUntrackedTag() with {
			TrackingMode = Enum.TryParse(TrackingMode, out Editor.TextRangeTrackingMode mode) ? mode : Editor.TextRangeTrackingMode.EdgeExclusive,
		};

		Editor.TextMarkerTag ToUntrackedTag()
		{
			var kind = Editor.TextMarkerKind.Parse(Kind);
			var range = new Editor.TextRange(Start, Length);
			if (kind == Editor.TextMarkerKind.CodeLens)
				return new Editor.TextMarkerTag(range, new Editor.CodeLensTag(Editor.CodeElementKind.Custom(string.IsNullOrEmpty(CodeElementKind) ? "Other" : CodeElementKind)) {
					Description = CodeElementDescription ?? string.Empty, UniqueIdentifier = CodeElementId ?? string.Empty,
					Properties = CodeElementProperties != null ? new Dictionary<string, string>(CodeElementProperties) : new Dictionary<string, string>(),
					ProjectGuid = CodeElementProjectGuid ?? Guid.Empty,
					DisplayBeforeCreatingCodeLenses = CodeElementDisplayBefore,
				});
			if (kind == Editor.TextMarkerKind.Styled) {
				var colors = new System.Collections.Generic.Dictionary<Editor.Theme, Editor.TextMarkerColors>();
				if (LightBackground != null || LightBorder != null)
					colors[Editor.Theme.KnownValues.Light] = new Editor.TextMarkerColors(FromHex(LightBackground), FromHex(LightBorder));
				if (DarkBackground != null || DarkBorder != null)
					colors[Editor.Theme.KnownValues.Dark] = new Editor.TextMarkerColors(FromHex(DarkBackground), FromHex(DarkBorder));
				return new Editor.TextMarkerTag(range, new Editor.TextMarkerStyleConfiguration(string.IsNullOrWhiteSpace(MarkerStyle) ? "other" : MarkerStyle, StyleName ?? "") {
					ThemedColors = colors, BorderThickness = BorderThickness, ZIndex = ZIndex, IsUserVisible = IsUserVisible ?? true,
					BorderDashStyle = string.IsNullOrEmpty(BorderDashStyle) ? Editor.PenDashStyle.Solid : new Editor.PenDashStyle(BorderDashStyle),
				}, ToolTip);
			}
			if (kind != Editor.TextMarkerKind.Classification)
				return new Editor.TextMarkerTag(range, kind, ToolTip);
			string name = string.IsNullOrWhiteSpace(Classification) ? "other" : Classification;
			if (StyleName == null && string.IsNullOrWhiteSpace(BaseClassification))
				return new Editor.TextMarkerTag(range, Editor.ClassificationType.Custom(name), ToolTip);
			var themed = new System.Collections.Generic.Dictionary<Editor.Theme, Editor.ClassificationColors>();
			if (LightForeground != null || LightBackground != null)
				themed[Editor.Theme.KnownValues.Light] = new Editor.ClassificationColors(FromHex(LightForeground), FromHex(LightBackground));
			if (DarkForeground != null || DarkBackground != null)
				themed[Editor.Theme.KnownValues.Dark] = new Editor.ClassificationColors(FromHex(DarkForeground), FromHex(DarkBackground));
			var configuration = new Editor.ClassificationTypeConfiguration(name) {
				Style = StyleName == null ? null : new Editor.ClassificationStyle(StyleName) {
					ThemedColors = themed, TextStyle = (Editor.TextStyle)TextStyle, FontSize = FontSize,
					ForegroundOpacity = ForegroundOpacity, BackgroundOpacity = BackgroundOpacity,
					// The cast keeps the null literal from going through TextFontFamily's implicit conversion from string.
					FontFamily = string.IsNullOrWhiteSpace(FontFamily) ? (Editor.TextFontFamily?)null : new Editor.TextFontFamily(FontFamily),
				},
				ParentClassifications = string.IsNullOrWhiteSpace(BaseClassification) ? Array.Empty<Editor.ClassificationType>() : new[] { Editor.ClassificationType.Custom(BaseClassification) },
			};
			return new Editor.TextMarkerTag(range, Editor.ClassificationType.FromConfiguration(configuration), ToolTip);
		}
	}

	/// <summary>What the IDE needs to render a remote tool window: its XAML and a copy of its data context.</summary>
	public sealed class RemoteToolWindowContent
	{
		public int Id { get; set; }
		public string Xaml { get; set; } = "";
		/// <summary>A tool window's own title when it set one before its content was created; otherwise null.</summary>
		public string? Title { get; set; }
		public RemoteObjectDescription Root { get; set; } = new();
	}

	/// <summary>
	/// One value of a remote data context: a plain value (string, number, boolean or null), an object with its own
	/// properties, or a collection. An object or collection is described in full the first time it is sent; later
	/// references carry its id again and the IDE reuses its copy.
	/// </summary>
	public sealed class RemoteValue
	{
		public const string ValueKind = "value", ObjectKind = "object", CollectionKind = "collection", XamlKind = "xaml";

		public string Kind { get; set; } = ValueKind;
		public object? Value { get; set; }
		public RemoteObjectDescription? Object { get; set; }
		public RemoteCollectionDescription? Collection { get; set; }
	}

	public sealed class RemoteObjectDescription
	{
		public int Id { get; set; }
		/// <summary>Value, object and collection properties.</summary>
		public Dictionary<string, RemoteValue> Properties { get; set; } = new();
		/// <summary>The names of the object's <see cref="AsyncCommand"/> properties.</summary>
		public List<string> Commands { get; set; } = new();
		/// <summary>The commands whose <see cref="AsyncCommand.CanExecute"/> is false.</summary>
		public List<string> DisabledCommands { get; set; } = new();
		/// <summary>
		/// The object properties a binding may set to another object of this data context (or null), such as a list's
		/// selected item: writable properties whose type is neither a plain value, a list nor a command.
		/// </summary>
		public List<string> References { get; set; } = new();
	}

	public sealed class RemoteCollectionDescription
	{
		public int Id { get; set; }
		public List<RemoteValue> Items { get; set; } = new();
	}

	/// <summary>A change of a remote collection, in <see cref="NotifyCollectionChangedAction"/> terms.</summary>
	public sealed class RemoteCollectionChange
	{
		public const string Add = "add", Remove = "remove", Replace = "replace", Move = "move", Reset = "reset";

		public string Action { get; set; } = Reset;
		/// <summary>Where the items are added, removed or replaced, or moved to.</summary>
		public int Index { get; set; }
		/// <summary>Where the items are moved from.</summary>
		public int OldIndex { get; set; }
		/// <summary>How many items are removed.</summary>
		public int Count { get; set; }
		/// <summary>The new items (add, replace), the moved items, or every item (reset).</summary>
		public List<RemoteValue> Items { get; set; } = new();
	}

	/// <summary>Where a <see cref="DataContextMirror"/> sends the extension's own changes.</summary>
	public interface IDataContextChangeSink
	{
		void PropertyChanged(int objectId, string name, RemoteValue value);
		void CollectionChanged(int collectionId, RemoteCollectionChange change);
		void CommandChanged(int objectId, string name, bool canExecute);
	}

	/// <summary>
	/// The extension-process side of a remote data context: describes the object graph the IDE copies (objects that
	/// implement <see cref="INotifyPropertyChanged"/>, lists that implement <see cref="INotifyCollectionChanged"/>, plain
	/// values and <see cref="AsyncCommand"/>s), applies the IDE's writes to value properties without echoing them, runs
	/// commands, and reports the extension's own changes to the sink. Values of other types are sent as their text.
	/// </summary>
	public sealed class DataContextMirror : IDisposable
	{
		static readonly HashSet<Type> PlainTypes = new() {
			typeof(string), typeof(bool), typeof(int), typeof(long), typeof(double), typeof(float), typeof(decimal),
		};

		sealed class Node
		{
			public int Id;
			public object Target = null!;
			public Dictionary<string, PropertyInfo> Properties = new(StringComparer.Ordinal);
			public Dictionary<string, AsyncCommand> Commands = new(StringComparer.Ordinal);
			public PropertyChangedEventHandler? PropertyHandler;
			public NotifyCollectionChangedEventHandler? CollectionHandler;
			public List<(AsyncCommand Command, EventHandler Handler)> CommandHandlers = new();
			// The CanExecute last sent for each command; CanExecuteChanged also fires when an execution starts and ends.
			public Dictionary<string, bool> SentCanExecute = new(StringComparer.Ordinal);
		}

		readonly IDataContextChangeSink sink;
		readonly object gate = new();
		readonly Dictionary<object, Node> nodesByTarget = new(ReferenceEqualityComparer.Instance);
		readonly Dictionary<int, Node> nodesById = new();
		readonly AsyncLocal<(int, string)?> applying = new();
		int nextId;

		public DataContextMirror(object dataContext, IDataContextChangeSink sink)
		{
			DataContext = dataContext ?? throw new ArgumentNullException(nameof(dataContext));
			this.sink = sink ?? throw new ArgumentNullException(nameof(sink));
		}

		public object DataContext { get; }

		public RemoteToolWindowContent Describe(int id, string xaml)
		{
			lock (gate) {
				RemoteValue root = ToRemote(DataContext);
				if (root.Object is null)
					throw new ArgumentException("A remote data context must implement INotifyPropertyChanged: " + DataContext.GetType().FullName);
				return new RemoteToolWindowContent { Id = id, Xaml = xaml, Root = root.Object };
			}
		}

		static bool IsPlain(Type type) => PlainTypes.Contains(Nullable.GetUnderlyingType(type) ?? type);

		// Called under the gate.
		RemoteValue ToRemote(object? value)
		{
			if (value is null || IsPlain(value.GetType()))
				return new RemoteValue { Value = value };
			if (value is ToolWindows.XamlFragment fragment)
				return new RemoteValue { Kind = RemoteValue.XamlKind, Value = fragment.Xaml };
			if (nodesByTarget.TryGetValue(value, out Node? known)) {
				return known.CollectionHandler != null
					? new RemoteValue { Kind = RemoteValue.CollectionKind, Collection = new RemoteCollectionDescription { Id = known.Id } }
					: new RemoteValue { Kind = RemoteValue.ObjectKind, Object = new RemoteObjectDescription { Id = known.Id } };
			}
			if (value is INotifyCollectionChanged notifyingList && value is IList list)
				return new RemoteValue { Kind = RemoteValue.CollectionKind, Collection = DescribeCollection(notifyingList, list) };
			if (value is INotifyPropertyChanged notifying)
				return new RemoteValue { Kind = RemoteValue.ObjectKind, Object = DescribeObject(notifying) };
			return new RemoteValue { Value = Convert.ToString(value, CultureInfo.InvariantCulture) };
		}

		RemoteObjectDescription DescribeObject(INotifyPropertyChanged target)
		{
			var node = Register(target);
			var description = new RemoteObjectDescription { Id = node.Id };
			foreach (PropertyInfo property in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)) {
				if (property.GetIndexParameters().Length != 0 || !property.CanRead)
					continue;
				if (typeof(AsyncCommand).IsAssignableFrom(property.PropertyType)) {
					if (property.GetValue(target) is AsyncCommand command) {
						string name = property.Name;
						node.Commands[name] = command;
						description.Commands.Add(name);
						node.SentCanExecute[name] = command.CanExecute;
						if (!command.CanExecute)
							description.DisabledCommands.Add(name);
						EventHandler handler = (_, _) => OnCommandChanged(node, name, command);
						command.CanExecuteChanged += handler;
						node.CommandHandlers.Add((command, handler));
					}
					continue;
				}
				if (typeof(System.Windows.Input.ICommand).IsAssignableFrom(property.PropertyType))
					continue;
				node.Properties[property.Name] = property;
				description.Properties[property.Name] = ToRemote(property.GetValue(target));
				if (IsReference(property))
					description.References.Add(property.Name);
			}
			description.Commands.Sort(StringComparer.Ordinal);
			description.DisabledCommands.Sort(StringComparer.Ordinal);
			node.PropertyHandler = (_, e) => OnPropertyChanged(node, e.PropertyName);
			target.PropertyChanged += node.PropertyHandler;
			return description;
		}

		RemoteCollectionDescription DescribeCollection(INotifyCollectionChanged target, IList list)
		{
			var node = Register(target);
			var description = new RemoteCollectionDescription { Id = node.Id };
			foreach (object? item in list)
				description.Items.Add(ToRemote(item));
			node.CollectionHandler = (_, e) => OnCollectionChanged(node, list, e);
			target.CollectionChanged += node.CollectionHandler;
			return description;
		}

		Node Register(object target)
		{
			var node = new Node { Id = ++nextId, Target = target };
			nodesByTarget[target] = node;
			nodesById[node.Id] = node;
			return node;
		}

		void OnPropertyChanged(Node node, string? name)
		{
			if (name is null || !node.Properties.TryGetValue(name, out PropertyInfo? property))
				return;
			if (applying.Value == (node.Id, name))
				return;
			RemoteValue value;
			lock (gate)
				value = ToRemote(property.GetValue(node.Target));
			sink.PropertyChanged(node.Id, name, value);
		}

		void OnCommandChanged(Node node, string name, AsyncCommand command)
		{
			bool canExecute;
			lock (gate) {
				canExecute = command.CanExecute;
				if (node.SentCanExecute.TryGetValue(name, out bool sent) && sent == canExecute)
					return;
				node.SentCanExecute[name] = canExecute;
			}
			sink.CommandChanged(node.Id, name, canExecute);
		}

		void OnCollectionChanged(Node node, IList list, NotifyCollectionChangedEventArgs e)
		{
			RemoteCollectionChange change;
			lock (gate) {
				change = e.Action switch {
					NotifyCollectionChangedAction.Add when e.NewStartingIndex >= 0 && e.NewItems != null
						=> new RemoteCollectionChange { Action = RemoteCollectionChange.Add, Index = e.NewStartingIndex, Items = e.NewItems.Cast<object?>().Select(ToRemote).ToList() },
					NotifyCollectionChangedAction.Remove when e.OldStartingIndex >= 0 && e.OldItems != null
						=> new RemoteCollectionChange { Action = RemoteCollectionChange.Remove, Index = e.OldStartingIndex, Count = e.OldItems.Count },
					NotifyCollectionChangedAction.Replace when e.NewStartingIndex >= 0 && e.NewItems != null
						=> new RemoteCollectionChange { Action = RemoteCollectionChange.Replace, Index = e.NewStartingIndex, Items = e.NewItems.Cast<object?>().Select(ToRemote).ToList() },
					NotifyCollectionChangedAction.Move when e.OldStartingIndex >= 0 && e.NewStartingIndex >= 0 && e.NewItems != null
						=> new RemoteCollectionChange { Action = RemoteCollectionChange.Move, OldIndex = e.OldStartingIndex, Index = e.NewStartingIndex, Count = e.NewItems.Count },
					// A reset, or a change without indexes: send every item.
					_ => new RemoteCollectionChange { Action = RemoteCollectionChange.Reset, Items = list.Cast<object?>().Select(ToRemote).ToList() },
				};
			}
			sink.CollectionChanged(node.Id, change);
		}

		Node Object(int objectId)
		{
			lock (gate)
				return nodesById.TryGetValue(objectId, out Node? node) && node.PropertyHandler != null ? node : throw new ArgumentException("No object " + objectId + " in this data context.");
		}

		static bool IsReference(PropertyInfo property)
			=> property.SetMethod is { IsPublic: true } && !IsPlain(property.PropertyType) && property.PropertyType != typeof(ToolWindows.XamlFragment)
				&& !typeof(IList).IsAssignableFrom(property.PropertyType) && !typeof(System.Windows.Input.ICommand).IsAssignableFrom(property.PropertyType);

		/// <summary>
		/// Applies a reference the IDE's binding wrote (a list's selected item, say): the object of this data context with
		/// id <paramref name="targetObjectId"/>, as the extension's own instance, or null.
		/// </summary>
		public void SetReference(int objectId, string name, int? targetObjectId)
		{
			Node node = Object(objectId);
			if (!node.Properties.TryGetValue(name, out PropertyInfo? property) || !IsReference(property))
				throw new ArgumentException($"{node.Target.GetType().Name} has no writable object property {name}.");
			object? target = targetObjectId is int id ? Object(id).Target : null;
			if (target != null && !property.PropertyType.IsInstanceOfType(target))
				throw new ArgumentException($"{target.GetType().Name} cannot be assigned to {node.Target.GetType().Name}.{name}.");
			applying.Value = (objectId, name);
			try {
				property.SetValue(node.Target, target);
			} finally {
				applying.Value = null;
			}
		}

		/// <summary>Applies a value the IDE's binding wrote to a plain value property, converted to its type.</summary>
		public void SetValue(int objectId, string name, object? value)
		{
			Node node = Object(objectId);
			if (!node.Properties.TryGetValue(name, out PropertyInfo? property) || !property.CanWrite || !IsPlain(property.PropertyType))
				throw new ArgumentException($"{node.Target.GetType().Name} has no writable value property {name}.");
			Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
			object? converted = value is null ? null : Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
			applying.Value = (objectId, name);
			try {
				property.SetValue(node.Target, converted);
			} finally {
				applying.Value = null;
			}
		}

		/// <summary>
		/// Runs a command. The parameter is a plain value, or an object or collection of this data context named by its
		/// id, which the command receives as the extension's own instance.
		/// </summary>
		public Task InvokeCommandAsync(int objectId, string name, RemoteValue? parameter, CancellationToken cancellationToken)
		{
			Node node = Object(objectId);
			if (!node.Commands.TryGetValue(name, out AsyncCommand? command))
				throw new ArgumentException($"{node.Target.GetType().Name} has no command {name}.");
			return command.ExecuteAsync(Resolve(parameter), cancellationToken);
		}

		object? Resolve(RemoteValue? value)
		{
			int? id = value?.Kind switch {
				RemoteValue.ObjectKind => value.Object?.Id,
				RemoteValue.CollectionKind => value.Collection?.Id,
				_ => null,
			};
			if (id is null)
				return value?.Value;
			lock (gate)
				return nodesById.TryGetValue(id.Value, out Node? node) ? node.Target : throw new ArgumentException("No object or collection " + id + " in this data context.");
		}

		public void Dispose()
		{
			lock (gate) {
				foreach (Node node in nodesById.Values) {
					if (node.PropertyHandler != null)
						((INotifyPropertyChanged)node.Target).PropertyChanged -= node.PropertyHandler;
					if (node.CollectionHandler != null)
						((INotifyCollectionChanged)node.Target).CollectionChanged -= node.CollectionHandler;
					foreach (var (command, handler) in node.CommandHandlers)
						command.CanExecuteChanged -= handler;
				}
				nodesById.Clear();
				nodesByTarget.Clear();
			}
		}
	}
}
