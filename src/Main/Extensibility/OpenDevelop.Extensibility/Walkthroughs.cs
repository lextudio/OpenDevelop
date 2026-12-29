using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using OpenDevelop.Extensibility.Commands;

namespace OpenDevelop.Extensibility.Shell
{
	/// <summary>
	/// A guide of a few steps that the IDE shows to the user ([Contribution] static property), as VS Code's
	/// <c>contributes.walkthroughs</c>. It is data: the build writes it into the extension's manifest, and the IDE lists it,
	/// with the state of each step, without loading the extension.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class Walkthrough
	{
		/// <param name="id">
		/// Its name within the extension: letters, digits, '.', '-' and '_'. The user's progress is kept under it, so it stays
		/// the same when the texts change.
		/// </param>
		/// <param name="title">Its title; "%Key%" is localized as a command's display name is.</param>
		/// <param name="description">One or two sentences on what the user learns; localized as the title is.</param>
		/// <param name="steps">Its steps, in order; at least one.</param>
		public Walkthrough(string id, string title, string description, params WalkthroughStep[] steps)
		{
			Id = WalkthroughStep.CheckId(id, nameof(id));
			Title = string.IsNullOrWhiteSpace(title) ? throw new ArgumentException("A walkthrough needs a title.", nameof(title)) : title;
			Description = description ?? throw new ArgumentNullException(nameof(description));
			if (steps == null || steps.Length == 0)
				throw new ArgumentException("The walkthrough " + id + " has no steps.", nameof(steps));
			var ids = new HashSet<string>(StringComparer.Ordinal);
			foreach (WalkthroughStep step in steps) {
				if (step == null)
					throw new ArgumentException("A step of the walkthrough " + id + " is null.", nameof(steps));
				if (!ids.Add(step.Id))
					throw new ArgumentException("The walkthrough " + id + " has more than one step " + step.Id + ".", nameof(steps));
			}
			Steps = Array.AsReadOnly((WalkthroughStep[])steps.Clone());
		}

		public string Id { get; }

		public string Title { get; }

		public string Description { get; }

		public IReadOnlyList<WalkthroughStep> Steps { get; }

		/// <summary>When set, the walkthrough is listed only while the constraint is true.</summary>
		public ActivationConstraint? VisibleWhen { get; init; }

		/// <summary>The heading of the Walkthroughs pad that lists it; null for the common one, which is the last.</summary>
		public WalkthroughGroup? Group { get; init; }

		/// <summary>Its place among all walkthroughs, the lowest first.</summary>
		public int Order { get; init; }
	}

	/// <summary>
	/// A heading of the Walkthroughs pad. An extension uses one of the IDE's, or its own (<see cref="Custom"/>), which comes after them.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class WalkthroughGroup
	{
		WalkthroughGroup(string title) => Title = title;

		/// <summary>The first steps in the IDE and in a language.</summary>
		public static WalkthroughGroup StartHere { get; } = new("${res:Walkthrough.Group.StartHere}");

		/// <summary>Programs for the desktop, the web and mobile devices, with their designers.</summary>
		public static WalkthroughGroup Applications { get; } = new("${res:Walkthrough.Group.Applications}");

		/// <summary>What the IDE does for a language.</summary>
		public static WalkthroughGroup Languages { get; } = new("${res:Walkthrough.Group.Languages}");

		/// <summary>Finding faults: the debugger, unit tests, the profiler.</summary>
		public static WalkthroughGroup DebuggingAndTests { get; } = new("${res:Walkthrough.Group.DebuggingAndTests}");

		/// <summary>Version control and giving the program to others.</summary>
		public static WalkthroughGroup GitAndPublishing { get; } = new("${res:Walkthrough.Group.GitAndPublishing}");

		/// <summary>The other tools of the IDE, and extending it.</summary>
		public static WalkthroughGroup ToolsAndExtensions { get; } = new("${res:Walkthrough.Group.ToolsAndExtensions}");

		/// <summary>A heading of the extension's own. Walkthroughs with the same title are listed together.</summary>
		/// <param name="title">Its title; "%Key%" is localized as a command's display name is.</param>
		public static WalkthroughGroup Custom(string title)
			=> new(string.IsNullOrWhiteSpace(title) ? throw new ArgumentException("A group needs a title.", nameof(title)) : title);

		/// <summary>The title as the manifest has it.</summary>
		public string Title { get; }
	}

	/// <summary>
	/// A step of a <see cref="Walkthrough"/>. It is done once <see cref="CompletedWhen"/> has been true, or, without that,
	/// when the user started its <see cref="Action"/>; the user can also mark it as done or not done.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class WalkthroughStep
	{
		/// <param name="id">Its name within the walkthrough, under the same rules as <see cref="Walkthrough.Id"/>.</param>
		/// <param name="title">Its title; "%Key%" is localized.</param>
		/// <param name="text">What to do, as plain text; "%Key%" is localized.</param>
		public WalkthroughStep(string id, string title, string text)
		{
			Id = CheckId(id, nameof(id));
			Title = string.IsNullOrWhiteSpace(title) ? throw new ArgumentException("A walkthrough step needs a title.", nameof(title)) : title;
			Text = text ?? throw new ArgumentNullException(nameof(text));
		}

		public string Id { get; }

		public string Title { get; }

		public string Text { get; }

		/// <summary>The step's button; null for none.</summary>
		public WalkthroughAction? Action { get; init; }

		/// <summary>The step is done as soon as this has been true once while its walkthrough is open, also when it is false again later.</summary>
		public ActivationConstraint? CompletedWhen { get; init; }

		/// <summary>A picture file beside the extension's assembly, as a relative path with '/', such as <c>Resources/step1.png</c>; null for none.</summary>
		public string? Picture { get; init; }

		/// <summary>What the picture shows, for screen readers; "%Key%" is localized.</summary>
		public string? PictureDescription { get; init; }

		internal static string CheckId(string id, string parameterName)
		{
			if (string.IsNullOrEmpty(id))
				throw new ArgumentException("An id is required.", parameterName);
			foreach (char c in id)
				if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-' or '_'))
					throw new ArgumentException("The id " + id + " may hold only letters, digits, '.', '-' and '_'.", parameterName);
			return id;
		}
	}

	/// <summary>The button of a <see cref="WalkthroughStep"/>: it runs a command of the extension or opens a web page.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class WalkthroughAction
	{
		WalkthroughAction(string displayName, Type? commandType, string? address)
		{
			DisplayName = string.IsNullOrWhiteSpace(displayName) ? throw new ArgumentException("A button needs a text.", nameof(displayName)) : displayName;
			CommandType = commandType;
			Address = address;
		}

		/// <summary>The button's text; "%Key%" is localized.</summary>
		public string DisplayName { get; }

		/// <summary>The command it runs; null when it opens a page.</summary>
		public Type? CommandType { get; }

		/// <summary>The page it opens; null when it runs a command.</summary>
		public string? Address { get; }

		/// <summary>
		/// Runs <typeparamref name="T"/>, a [Contribution] command of the same extension; it needs no placement. The button is
		/// disabled while the command is disabled or hidden.
		/// </summary>
		public static WalkthroughAction Command<T>(string displayName) where T : Command => new WalkthroughAction(displayName, typeof(T), null);

		/// <summary>Opens a web page (an http or https address) in the user's browser.</summary>
		public static WalkthroughAction Open(string displayName, string address)
		{
			if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
				throw new ArgumentException(address + " is not an http or https address.", nameof(address));
			return new WalkthroughAction(displayName, null, address);
		}
	}
}
