using System;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// The binding of a language an extension declares without a binding class of its own (a ProjectLanguage with no
	/// binding, which an out-of-process extension may contribute): its projects load as plain MSBuild projects, which
	/// report the language and get their behaviour from their MSBuild SDK and capabilities, as in Visual Studio's Common
	/// Project System.
	/// </summary>
	public sealed class MSBuildProjectBinding : IProjectBinding
	{
		/// <summary>The class name ProjectBinding codons give for it.</summary>
		public const string ClassName = "ICSharpCode.SharpDevelop.Project.MSBuildProjectBinding";

		public MSBuildProjectBinding(string language)
		{
			Language = language ?? throw new ArgumentNullException(nameof(language));
		}

		public string Language { get; }

		public IProject LoadProject(ProjectLoadInformation info) => new LanguageProject(info, Language);

		public IProject CreateProject(ProjectCreateInformation info) => new LanguageProject(info, Language);

		public bool HandlingMissingProject => false;

		sealed class LanguageProject : MSBuildBasedProject
		{
			readonly string language;

			public LanguageProject(ProjectLoadInformation info, string language) : base(info) => this.language = language;

			public LanguageProject(ProjectCreateInformation info, string language) : base(info) => this.language = language;

			public override string Language => language;

			// Startable when an extension launches it (F5 of a Python project), as such a project has no program of its own.
			public override bool IsStartable => base.IsStartable || ICSharpCode.SharpDevelop.Extensibility.ExtensionProjectLauncher.HasLauncher(this);
		}
	}
}
