using System;

namespace OpenDevelop.Extensibility
{
	/// <summary>Where a <see cref="HostContribution"/> plugs into the IDE.</summary>
	public enum HostContributionKind
	{
		/// <summary>A class deriving from the IDE's <c>ICSharpCode.SharpDevelop.Project.ProjectBehavior</c>, put in front of the
		/// behavior chain of each project its <see cref="HostContribution.When"/> holds for (how the project runs and debugs).</summary>
		ProjectBehavior,

		/// <summary>A class deriving from the IDE's <c>ICSharpCode.SharpDevelop.Gui.OptionPanels.ProjectOptionPanel</c>, shown as a
		/// tab of Project Options for the managed projects its <see cref="HostContribution.When"/> holds for.</summary>
		ProjectOptionsPanel,
	}

	/// <summary>
	/// A class of the IDE's own extension model contributed by an in-process extension ([Contribution] on a static
	/// property): for the few IDE extension points that act on the IDE's objects directly and that this API does not
	/// describe, such as a project's run and debug behavior. Only an extension with
	/// <see cref="ExtensionConfiguration.RequiresInProcessHosting"/> may contribute one, and only at the points of
	/// <see cref="HostContributionKind"/>; the class is the extension's own and builds against the IDE's assemblies. Like
	/// every contribution it is declared in the generated manifest, so the IDE has it before any project loads.
	/// </summary>
	public sealed class HostContribution
	{
		HostContribution(HostContributionKind kind, Type type, string? displayName, ActivationConstraint? when)
		{
			When = when;
			Kind = kind;
			Type = type ?? throw new ArgumentNullException(nameof(type));
			if (type.IsAbstract || !type.IsClass)
				throw new ArgumentException("A host contribution is a concrete class: " + type.FullName, nameof(type));
			DisplayName = displayName;
		}

		/// <param name="when">When set, the behavior is given only to the projects the constraint holds for.</param>
		public static HostContribution ProjectBehavior(Type type, ActivationConstraint? when = null)
			=> new(HostContributionKind.ProjectBehavior, type, null, when);

		/// <param name="displayName">The tab's title.</param>
		/// <param name="when">When set, the tab is shown only for the projects the constraint holds for.</param>
		public static HostContribution ProjectOptionsPanel(Type type, string displayName, ActivationConstraint? when = null)
		{
			if (string.IsNullOrWhiteSpace(displayName))
				throw new ArgumentException("A project options panel needs a title.", nameof(displayName));
			return new(HostContributionKind.ProjectOptionsPanel, type, displayName, when);
		}

		public HostContributionKind Kind { get; }

		/// <summary>The contributed class, in the extension's assembly.</summary>
		public Type Type { get; }

		/// <summary>For a <see cref="HostContributionKind.ProjectOptionsPanel"/>: its title.</summary>
		public string? DisplayName { get; }

		/// <summary>
		/// When set, the contribution applies only while the constraint holds, evaluated for the project concerned (the
		/// project being loaded, or whose options are shown); see <see cref="ClientContextKey.Project"/>.
		/// </summary>
		public ActivationConstraint? When { get; }
	}
}
