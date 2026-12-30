#nullable enable
using System;
using System.Collections.Generic;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// Wire-only form of the evaluated project snapshot. The IDE owns evaluation and sends this
	/// object to the host; therefore the host must not reference the IDE project model merely to
	/// deserialise it.
	/// </summary>
	public sealed class LanguageServiceProjectSnapshot
	{
		public LanguageServiceProjectSnapshot(
			string projectFileName, string language, IReadOnlyList<string> documentFileNames,
			IReadOnlyList<string> metadataReferenceFileNames, IReadOnlyList<string> projectReferenceFileNames,
			IReadOnlyList<string> preprocessorSymbols, string? languageVersion, string? nullableContext,
			string? targetFramework = null, IReadOnlyList<string>? analyzerAssemblyFileNames = null,
			IReadOnlyList<string>? additionalFileNames = null)
		{
			ProjectFileName = projectFileName ?? throw new ArgumentNullException(nameof(projectFileName));
			Language = language ?? throw new ArgumentNullException(nameof(language));
			DocumentFileNames = documentFileNames ?? throw new ArgumentNullException(nameof(documentFileNames));
			MetadataReferenceFileNames = metadataReferenceFileNames ?? throw new ArgumentNullException(nameof(metadataReferenceFileNames));
			ProjectReferenceFileNames = projectReferenceFileNames ?? throw new ArgumentNullException(nameof(projectReferenceFileNames));
			PreprocessorSymbols = preprocessorSymbols ?? throw new ArgumentNullException(nameof(preprocessorSymbols));
			LanguageVersion = languageVersion;
			NullableContext = nullableContext;
			TargetFramework = targetFramework;
			AnalyzerAssemblyFileNames = analyzerAssemblyFileNames ?? Array.Empty<string>();
			AdditionalFileNames = additionalFileNames ?? Array.Empty<string>();
		}

		public string ProjectFileName { get; }
		public string Language { get; }
		public IReadOnlyList<string> DocumentFileNames { get; }
		public IReadOnlyList<string> MetadataReferenceFileNames { get; }
		public IReadOnlyList<string> ProjectReferenceFileNames { get; }
		public IReadOnlyList<string> PreprocessorSymbols { get; }
		public string? LanguageVersion { get; }
		public string? NullableContext { get; }
		public string? TargetFramework { get; }
		public IReadOnlyList<string> AnalyzerAssemblyFileNames { get; }
		/// <summary>MSBuild AdditionalFiles: inputs of source generators (XAML for the XAML source generator).</summary>
		public IReadOnlyList<string> AdditionalFileNames { get; }
		public IReadOnlyList<string> AnalyzerConfigFileNames { get; init; } = Array.Empty<string>();
		public string? NoWarn { get; init; }
		public string? WarningsAsErrors { get; init; }
		public string? WarningsNotAsErrors { get; init; }
		public bool TreatWarningsAsErrors { get; init; }
		public bool AllowUnsafeBlocks { get; init; }
		public bool CheckForOverflowUnderflow { get; init; }
		public string? SolutionDirectory { get; init; }
		/// <summary>The evaluated MSBuild <c>OutputType</c> (Exe, WinExe, Library, ...); null or empty when the project sets none.</summary>
		public string? OutputType { get; init; }
		/// <summary>
		/// C# global using directive bodies (<c>global::System</c>, <c>static global::X</c>,
		/// <c>A = global::B</c>) from the evaluated <c>Using</c> items: what the SDK's generated
		/// GlobalUsings.g.cs would hold.
		/// </summary>
		public IReadOnlyList<string> GlobalUsings { get; init; } = Array.Empty<string>();
		/// <summary>
		/// The C#/VB files a build generates from the project's XAML and compiles (<c>obj/.../MainWindow.g.cs</c>,
		/// which declares InitializeComponent and the named elements). These are the expected paths: before the
		/// first build, or after a clean, the files do not exist. Not part of <see cref="DocumentFileNames"/>,
		/// whose files are the user's own and must exist.
		/// </summary>
		public IReadOnlyList<string> GeneratedFileNames { get; init; } = Array.Empty<string>();
		/// <summary>
		/// The compiler features the build passes (MSBuild <c>Features</c>, <c>InterceptorsNamespaces</c>): without the last
		/// one, the interceptors the ASP.NET Core generators write are errors (CS9137).
		/// </summary>
		public IReadOnlyDictionary<string, string> CompilerFeatures { get; init; } = new Dictionary<string, string>();

		/// <summary>
		/// What a Visual Basic build passes to the compiler, by MSBuild property name: RootNamespace, the Option settings,
		/// FinalDefineConstants, and the project's imported namespaces as <c>Import</c>, one a line. Empty for C#.
		/// </summary>
		public IReadOnlyDictionary<string, string> VisualBasicOptions { get; init; } = new Dictionary<string, string>();

		/// <summary>
		/// The assembly the compiler writes (<c>obj/Debug/net10.0/App.dll</c>). Source-generated files get paths below its folder,
		/// and the metadata name of a generated <c>file</c> type contains a hash of that path: with another folder, Hot Reload
		/// does not find the type in the running module.
		/// </summary>
		public string? IntermediateAssemblyFileName { get; init; }

		/// <summary>The project is no part of the solution but there to read, such as a decompiled assembly: a search names the user's own code first.</summary>
		public bool IsReadOnly { get; set; }

		/// <summary>True for a file the Razor source generator compiles.</summary>
		public static bool IsRazorFile(string? path) => path is not null
			&& (path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase));

		public LanguageServiceProjectSnapshot WithSolutionDirectory(string? directory) =>
			new(ProjectFileName, Language, DocumentFileNames, MetadataReferenceFileNames, ProjectReferenceFileNames,
				PreprocessorSymbols, LanguageVersion, NullableContext, TargetFramework, AnalyzerAssemblyFileNames,
				AdditionalFileNames) { SolutionDirectory = directory, GlobalUsings = GlobalUsings, GeneratedFileNames = GeneratedFileNames, CompilerFeatures = CompilerFeatures, VisualBasicOptions = VisualBasicOptions,
					IntermediateAssemblyFileName = IntermediateAssemblyFileName, IsReadOnly = IsReadOnly,
					AnalyzerConfigFileNames = AnalyzerConfigFileNames, NoWarn = NoWarn, WarningsAsErrors = WarningsAsErrors,
					WarningsNotAsErrors = WarningsNotAsErrors, TreatWarningsAsErrors = TreatWarningsAsErrors, OutputType = OutputType,
					AllowUnsafeBlocks = AllowUnsafeBlocks, CheckForOverflowUnderflow = CheckForOverflowUnderflow };
	}
}
