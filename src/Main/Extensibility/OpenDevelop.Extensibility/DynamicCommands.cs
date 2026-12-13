using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;
using System.Diagnostics.CodeAnalysis;

namespace OpenDevelop.Extensibility.Commands
{
	/// <summary>Runs a <see cref="DynamicCommand"/>, as VS's CommandCallbackAsync.</summary>
	public delegate Task CommandCallbackAsync(Command command, IClientContext context, CancellationToken cancellationToken);

	/// <summary>What a <see cref="DynamicCommand"/> shows, as VS's command metadata.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class DynamicCommandMetadata
	{
		/// <param name="id">The command's id, unique within its anchor.</param>
		/// <param name="displayName">The menu item's text.</param>
		public DynamicCommandMetadata(string id, string displayName)
		{
			if (string.IsNullOrEmpty(id) || id.Contains('/'))
				throw new ArgumentException("A dynamic command needs an id without '/'.", nameof(id));
			Id = id;
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
		}

		public string Id { get; }
		public string DisplayName { get; }
		public string? TooltipText { get; init; }

		/// <summary>The image: one of <see cref="ImageMoniker.KnownValues"/>, or an IDE image resource by name, for example <c>Icons.16x16.Find</c>.</summary>
		public ImageMoniker? Icon { get; init; }

		/// <summary><see cref="CommandFlags.CanToggle"/> shows the command as a check box (see <see cref="DynamicCommand.IsChecked"/>).</summary>
		public CommandFlags Flags { get; init; }

		/// <summary>Where the command comes among its anchor's commands: lower first, then in the order they were added.</summary>
		public uint RelativeDisplayOrder { get; init; }
	}

	/// <summary>How a <see cref="DynamicCommandAnchor"/> is placed.</summary>
	public sealed class DynamicCommandAnchorConfiguration
	{
		public DynamicCommandAnchorConfiguration(string displayName)
		{
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
		}

		/// <summary>The anchor's name (it shows none of its own: its commands take its place).</summary>
		public string DisplayName { get; }

		/// <summary>The menus the anchor's commands appear in, where the anchor is placed. Toolbars are not supported.</summary>
		public IReadOnlyList<CommandPlacement> Placements { get; init; } = Array.Empty<CommandPlacement>();

		/// <summary>Where the anchor comes among the extension's items in each menu, as <see cref="CommandConfiguration.Order"/>.</summary>
		public int Order { get; init; }

		/// <summary>Puts a separator before the anchor in each menu.</summary>
		public bool SeparatorBefore { get; init; }
	}

	/// <summary>
	/// A place in menus that the extension fills with commands at run time (a recent-items list, say), as VS's
	/// DynamicCommandAnchor. Mark the class with <see cref="ContributionAttribute"/>; the host creates one instance per
	/// extension, which commands and other parts receive by constructor injection.
	/// </summary>
	public abstract class DynamicCommandAnchor : ExtensionPart
	{
		readonly object gate = new object();
		readonly List<DynamicCommand> commands = new List<DynamicCommand>();
		Task pending = Task.CompletedTask;

		/// <summary>Where the anchor is placed.</summary>
		public abstract DynamicCommandAnchorConfiguration CommandConfiguration { get; }

		/// <summary>
		/// Creates the items the anchor shows each time its menu opens, for what the menu opened for, instead of the
		/// commands added with <see cref="AddCommand"/>. Not in VS's DynamicCommandAnchor: the IDE calls it on its UI thread
		/// and waits for it, so only an extension with RequiresInProcessHosting can override it, and it must be quick. Return
		/// an empty list to show nothing.
		/// </summary>
		/// <param name="context">What the menu opened for; not to be kept.</param>
		protected internal virtual IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context) => Array.Empty<DynamicMenuItem>();

		/// <summary>Adds a command at the anchor; returns it so its state can be set.</summary>
		/// <exception cref="ArgumentException">The anchor already has a command with this id.</exception>
		public DynamicCommand AddCommand(DynamicCommandMetadata metadata, CommandCallbackAsync callback)
		{
			ArgumentNullException.ThrowIfNull(metadata);
			ArgumentNullException.ThrowIfNull(callback);
			var command = new DynamicCommand(this, metadata, callback);
			if (TryGetExtensibility() is { } extensibility)
				Attach(command, extensibility);
			lock (gate) {
				if (commands.Any(c => c.Id == metadata.Id))
					throw new ArgumentException($"The anchor already has a command '{metadata.Id}'.", nameof(metadata));
				commands.Add(command);
				Publish();
			}
			return command;
		}

		/// <summary>Removes the command with this id.</summary>
		/// <exception cref="ArgumentException">The anchor has no such command.</exception>
		public void RemoveCommand(string id)
		{
			lock (gate) {
				if (commands.RemoveAll(c => c.Id == id) == 0)
					throw new ArgumentException($"The anchor has no command '{id}'.", nameof(id));
				Publish();
			}
		}

		/// <summary>The anchor's commands, in display order.</summary>
		public IReadOnlyList<DynamicCommand> Commands {
			get {
				lock (gate)
					return Ordered().ToArray();
			}
		}

		internal DynamicCommand? FindCommand(string id)
		{
			lock (gate)
				return commands.FirstOrDefault(c => c.Id == id);
		}

		IEnumerable<DynamicCommand> Ordered() => commands.OrderBy(c => c.RelativeDisplayOrder); // stable: then as added

		// Sends the whole list, one call after another so the IDE ends with the last one. Called under the gate.
		void Publish()
		{
			OpenDevelopExtensibility? extensibility = TryGetExtensibility();
			if (extensibility == null)
				return;
			string anchorType = GetType().FullName!;
			DynamicCommandInfo[] snapshot = Ordered()
				.Select(c => new DynamicCommandInfo(c.Id, c.DisplayName, c.TooltipText, c.IconName, c.Flags))
				.ToArray();
			pending = pending.ContinueWith(_ => extensibility.Host.SetDynamicCommandsAsync(anchorType, snapshot, CancellationToken.None),
				CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap()
				.ContinueWith(_ => { }, TaskScheduler.Default);
		}
	}

	/// <summary>
	/// A command added at run time to a <see cref="DynamicCommandAnchor"/>, as VS's DynamicCommand: its callback runs it,
	/// and its state (<see cref="Command.SetEnabledState"/>, <see cref="Command.SetVisibilityState"/>,
	/// <see cref="IsChecked"/>) works as a declared command's.
	/// </summary>
	public sealed class DynamicCommand : Command
	{
		readonly DynamicCommandAnchor anchor;
		readonly DynamicCommandMetadata metadata;
		readonly CommandCallbackAsync callback;
		bool isChecked;

		internal DynamicCommand(DynamicCommandAnchor anchor, DynamicCommandMetadata metadata, CommandCallbackAsync callback)
		{
			this.anchor = anchor;
			this.metadata = metadata;
			this.callback = callback;
		}

		public string Id => metadata.Id;
		public string DisplayName => metadata.DisplayName;
		public string? TooltipText => metadata.TooltipText;

		/// <summary>The name of <see cref="DynamicCommandMetadata.Icon"/> (VS's IconName); null for none.</summary>
		public string? IconName => metadata.Icon?.Name;

		public CommandFlags Flags => metadata.Flags;
		public uint RelativeDisplayOrder => metadata.RelativeDisplayOrder;

		public override CommandConfiguration CommandConfiguration => new(metadata.DisplayName) {
			TooltipText = metadata.TooltipText,
			Icon = metadata.Icon,
			Flags = metadata.Flags,
		};

		/// <summary>Whether the command is checked; shown when its <see cref="Flags"/> include <see cref="CommandFlags.CanToggle"/>.</summary>
		public bool IsChecked {
			get => isChecked;
			set {
				isChecked = value;
				ReportState(CommandState.Checked, value);
			}
		}

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> callback(this, context, cancellationToken);

		internal override string StateKey => DynamicStateKey(anchor.GetType().FullName!, Id);

		/// <summary>The key a dynamic command's states are kept under in the IDE: the anchor's type full name, '/', the id.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public static string DynamicStateKey(string anchorType, string id) => anchorType + "/" + id;
	}
}
