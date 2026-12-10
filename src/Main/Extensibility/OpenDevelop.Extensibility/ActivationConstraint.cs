using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenDevelop.Extensibility
{
	/// <summary>
	/// A condition on the IDE's state that decides whether a contribution is enabled or visible
	/// (<see cref="Commands.CommandConfiguration.EnabledWhen"/>, <see cref="Commands.CommandConfiguration.VisibleWhen"/>).
	/// Like VisualStudio.Extensibility's constraints it is data, not code: the build writes it into the extension's
	/// manifest and the IDE evaluates it without loading the extension.
	/// </summary>
	public sealed class ActivationConstraint
	{
		ActivationConstraint(ActivationConstraintKind kind, string? key, string? pattern, IReadOnlyList<ActivationConstraint> operands)
		{
			Kind = kind;
			Key = key;
			Pattern = pattern;
			Operands = operands;
		}

		public ActivationConstraintKind Kind { get; }

		/// <summary>For <see cref="ActivationConstraintKind.ClientContext"/>: the <see cref="ClientContextKey"/>.</summary>
		public string? Key { get; }

		/// <summary>For <see cref="ActivationConstraintKind.ClientContext"/>: the regular expression the key's value must match.</summary>
		public string? Pattern { get; }

		/// <summary>For And, Or and Not: the constraints combined.</summary>
		public IReadOnlyList<ActivationConstraint> Operands { get; }

		/// <summary>True when the value of <paramref name="key"/> matches <paramref name="pattern"/> (case-insensitive).</summary>
		public static ActivationConstraint ClientContext(string key, string pattern)
		{
			if (string.IsNullOrEmpty(key))
				throw new ArgumentException("A client context key is required.", nameof(key));
			if (pattern == null)
				throw new ArgumentNullException(nameof(pattern));
			_ = new System.Text.RegularExpressions.Regex(pattern); // fail at the declaration, not in the IDE
			return new ActivationConstraint(ActivationConstraintKind.ClientContext, key, pattern, Array.Empty<ActivationConstraint>());
		}

		/// <summary>True when the solution is in <paramref name="state"/>.</summary>
		public static ActivationConstraint SolutionState(SolutionState state) => state switch {
			Extensibility.SolutionState.Exists or Extensibility.SolutionState.FullyLoaded =>
				new ActivationConstraint(ActivationConstraintKind.SolutionExists, null, null, Array.Empty<ActivationConstraint>()),
			Extensibility.SolutionState.Building => ClientContext(ClientContextKey.Solution.IsBuilding, "^true$"),
			Extensibility.SolutionState.Empty => ClientContext(ClientContextKey.Solution.ProjectCount, "^0$"),
			Extensibility.SolutionState.SingleProject => ClientContext(ClientContextKey.Solution.ProjectCount, "^1$"),
			Extensibility.SolutionState.MultipleProject => ClientContext(ClientContextKey.Solution.ProjectCount, "^([2-9]|[1-9][0-9]+)$"),
			_ => throw new ArgumentOutOfRangeException(nameof(state)),
		};

		/// <summary>
		/// True when the project (as <see cref="ClientContextKey.Project"/> keys pick it) has an item whose full path matches
		/// <paramref name="pattern"/> (case-insensitive), such as <c>\.xaml$</c>.
		/// </summary>
		public static ActivationConstraint ProjectAddedItem(string pattern) => ClientContext(ClientContextKey.Project.ItemPaths, pattern);

		/// <summary>
		/// True when the project (as <see cref="ClientContextKey.Project"/> keys pick it) has the capabilities of
		/// <paramref name="expression"/>, as VisualStudio.Extensibility's <c>ActiveProjectCapability</c>: a capability name
		/// (<see cref="ProjectCapability"/>), or names combined with <c>&amp;</c>, <c>|</c>, <c>!</c> and parentheses, such as
		/// <c>CSharp &amp; !TestContainer</c> (<c>!</c> binds tightest, then <c>&amp;</c>, then <c>|</c>). Names are case-insensitive.
		/// </summary>
		/// <exception cref="ArgumentException">The expression is not valid.</exception>
		public static ActivationConstraint ActiveProjectCapability(string expression) => CapabilityExpression.Parse(expression);

		/// <summary>
		/// True when any project of the open solution has the capabilities of <paramref name="expression"/>, as
		/// VisualStudio.Extensibility's <c>SolutionHasProjectCapability</c>; the expression is the one
		/// <see cref="ActiveProjectCapability"/> takes, and one project must satisfy all of it.
		/// </summary>
		/// <exception cref="ArgumentException">The expression is not valid.</exception>
		public static ActivationConstraint SolutionHasProjectCapability(string expression)
			=> ClientContext(ClientContextKey.Solution.ProjectCapabilities, CapabilityExpression.ToPattern(CapabilityExpression.Parse(expression)));

		/// <summary>
		/// True when the active text editor's content type (<see cref="ClientContextKey.Shell.ActiveEditorContentType"/>,
		/// its language id) is <paramref name="contentType"/>, ignoring case. OpenDevelop's content types have no base types.
		/// </summary>
		public static ActivationConstraint EditorContentType(string contentType)
		{
			if (string.IsNullOrEmpty(contentType))
				throw new ArgumentException("A content type is required.", nameof(contentType));
			return ClientContext(ClientContextKey.Shell.ActiveEditorContentType, "^" + System.Text.RegularExpressions.Regex.Escape(contentType) + "$");
		}

		/// <summary>
		/// True when the evaluated MSBuild property <paramref name="buildProperty"/> of the project (as
		/// <see cref="ClientContextKey.Project"/> keys pick it) matches <paramref name="regexPattern"/>; a missing property is empty.
		/// </summary>
		public static ActivationConstraint ActiveProjectBuildProperty(string buildProperty, string regexPattern)
			=> ClientContext(ClientContextKey.Project.BuildProperty(buildProperty), regexPattern);

		/// <summary>
		/// True when the evaluated MSBuild property <paramref name="buildProperty"/> of any project of the open solution
		/// matches <paramref name="regexPattern"/>.
		/// </summary>
		public static ActivationConstraint SolutionHasProjectBuildProperty(string buildProperty, string regexPattern)
			=> ClientContext(ClientContextKey.Solution.ProjectBuildProperty(buildProperty), regexPattern);

		/// <summary>
		/// True while the extension setting <paramref name="setting"/> has <paramref name="value"/>, as
		/// VisualStudio.Extensibility's <c>Setting</c> constraint: its stored text is the value's (compared exactly), or,
		/// when <paramref name="value"/> is the default, nothing is stored.
		/// </summary>
		public static ActivationConstraint Setting<T>(Settings.Setting<T> setting, T value)
		{
			if (setting == null)
				throw new ArgumentNullException(nameof(setting));
			string text = setting.Format(value);
			string key = ClientContextKey.ExtensionSetting.Value(setting.FullId);
			string exact = "(?-i:" + System.Text.RegularExpressions.Regex.Escape(text) + ")";
			bool isDefault = text == setting.Format(setting.DefaultValue);
			if (setting.AlternateDefault is { } alternate) {
				// Nothing stored stands for the default, and which one that is depends on the flag.
				bool isAlternate = text == setting.Format(alternate.Default);
				if (isDefault != isAlternate) {
					ActivationConstraint flag = FeatureFlag(alternate.FlagName);
					return Or(ClientContext(key, "^" + exact + "$"), And(ClientContext(key, "^$"), isAlternate ? flag : Not(flag)));
				}
			}
			return ClientContext(key, "^" + (isDefault ? "(?:" + exact + ")?" : exact) + "$");
		}

		/// <summary>
		/// True while the feature flag <paramref name="flagName"/> is on, as VisualStudio.Extensibility's <c>FeatureFlag</c>
		/// constraint. An extension declares its flags as <see cref="Settings.FeatureFlag"/>; a flag nobody declares is off.
		/// </summary>
		public static ActivationConstraint FeatureFlag(string flagName)
			=> ClientContext(ClientContextKey.ExtensionSetting.Value(flagName), "^true$");

		public static ActivationConstraint And(params ActivationConstraint[] constraints) => Combine(ActivationConstraintKind.And, constraints);

		public static ActivationConstraint Or(params ActivationConstraint[] constraints) => Combine(ActivationConstraintKind.Or, constraints);

		public static ActivationConstraint Not(ActivationConstraint constraint) =>
			new ActivationConstraint(ActivationConstraintKind.Not, null, null, new[] { constraint ?? throw new ArgumentNullException(nameof(constraint)) });

		public static ActivationConstraint operator &(ActivationConstraint left, ActivationConstraint right) => And(left, right);

		public static ActivationConstraint operator |(ActivationConstraint left, ActivationConstraint right) => Or(left, right);

		public static ActivationConstraint operator !(ActivationConstraint constraint) => Not(constraint);

		static ActivationConstraint Combine(ActivationConstraintKind kind, ActivationConstraint[] constraints)
		{
			if (constraints == null || constraints.Length == 0)
				throw new ArgumentException("At least one constraint is required.", nameof(constraints));
			foreach (var c in constraints)
				if (c == null)
					throw new ArgumentNullException(nameof(constraints));
			return new ActivationConstraint(kind, null, null, (ActivationConstraint[])constraints.Clone());
		}
	}

	/// <summary>
	/// The project capabilities the IDE reports (<see cref="ClientContextKey.Project.Capabilities"/>), named as Visual Studio names them, for
	/// <see cref="ActivationConstraint.ActiveProjectCapability"/>.
	/// </summary>
	public readonly struct ProjectCapability : IEquatable<ProjectCapability>
	{
		ProjectCapability(string name)
		{
			Name = name;
		}

		/// <summary>The capability's name, as the IDE reports it.</summary>
		public string Name { get; }

		/// <summary>A C# project.</summary>
		public static ProjectCapability CSharp { get; } = new("CSharp");
		/// <summary>A Visual Basic project.</summary>
		public static ProjectCapability VB { get; } = new("VB");
		/// <summary>An F# project.</summary>
		public static ProjectCapability FSharp { get; } = new("FSharp");
		/// <summary>A .NET project (C#, Visual Basic or F#).</summary>
		public static ProjectCapability Managed { get; } = new("Managed");
		/// <summary>An SDK-style project (one that names an MSBuild SDK), which Visual Studio loads with its Common Project System.</summary>
		public static ProjectCapability CPS { get; } = new("CPS");
		/// <summary>A test project: it references <c>Microsoft.NET.Test.Sdk</c> or uses the MSTest SDK.</summary>
		public static ProjectCapability TestContainer { get; } = new("TestContainer");
		/// <summary>An ASP.NET Core project: it uses the <c>Microsoft.NET.Sdk.Web</c> SDK.</summary>
		public static ProjectCapability AspNetCore { get; } = new("AspNetCore");
		/// <summary>A WPF project: it sets <c>UseWPF</c>.</summary>
		public static ProjectCapability WPF { get; } = new("WPF");
		/// <summary>A Windows Forms project: it sets <c>UseWindowsForms</c>.</summary>
		public static ProjectCapability WindowsForms { get; } = new("WindowsForms");
		/// <summary>A .NET MAUI project: it sets <c>UseMaui</c>.</summary>
		public static ProjectCapability Maui { get; } = new("Maui");

		/// <summary>Project may contain or compile C++ source files. OpenDevelop does not report it.</summary>
		public static ProjectCapability VisualC { get; } = new("VisualC");

		/// <summary>Project contains and handles JavaScript source files. OpenDevelop does not report it.</summary>
		public static ProjectCapability JavaScript { get; } = new("JavaScript");

		/// <summary>Indicates that the TypeScript build targets are imported into the project and the project is capable of compiling TypeScript source files into JavaScript. OpenDevelop does not report it.</summary>
		public static ProjectCapability TypeScript { get; } = new("TypeScript");

		/// <summary>Indicates that the project supports JavaScript development. This capability also means that the project can manage JavaScript related project items. OpenDevelop does not report it.</summary>
		public static ProjectCapability JavaScriptProject { get; } = new("JavaScriptProject");

		/// <summary>The JavaScript project targets the Universal Windows Platform of Windows 10. OpenDevelop does not report it.</summary>
		public static ProjectCapability JavaScriptUAPProject { get; } = new("JavaScriptUAPProject");

		/// <summary>The JavaScript project targets Windows Phone 8.1 platform. OpenDevelop does not report it.</summary>
		public static ProjectCapability JavaScriptWindowsPhoneProject { get; } = new("JavaScriptWindowsPhoneProject");

		/// <summary>Indicates that the project is both "JavaScript" and "WindowsAppContainer", so all JavaScript projects that emit *.AppX bundles will declare this capability. OpenDevelop does not report it.</summary>
		public static ProjectCapability JavaScriptWindowsAppContainerProject { get; } = new("JavaScriptWindowsAppContainerProject");

		/// <summary>The JavaScript project targets Windows 8.1 desktop platform. OpenDevelop does not report it.</summary>
		public static ProjectCapability JavaScriptWJProject { get; } = new("JavaScriptWJProject");

		/// <summary>The project integrates with and depends on Apache Cordova. OpenDevelop does not report it.</summary>
		public static ProjectCapability Cordova { get; } = new("Cordova");

		/// <summary>Indicates that the Cordova project looks to the file system to determine the project content. This is the defining capability for the project system in Visual Studio Tools for Apache Cordova. OpenDevelop does not report it.</summary>
		public static ProjectCapability FileSystemBasedCordovaProject { get; } = new("FileSystemBasedCordovaProject");

		/// <summary>Indicates that the project is a typical MSBuild project (not DNX) in that it declares source items in the project itself (rather than a project.json file that assumes all files in the directory are part of a compilation). OpenDevelop does not report it.</summary>
		public static ProjectCapability DeclaredSourceItems { get; } = new("DeclaredSourceItems");

		/// <summary>Indicates that the user is allowed to add arbitrary files to their project. OpenDevelop does not report it.</summary>
		public static ProjectCapability UserSourceItems { get; } = new("UserSourceItems");

		/// <summary>Indicates that the project supports assembly references. OpenDevelop does not report it.</summary>
		public static ProjectCapability AssemblyReferences { get; } = new("AssemblyReferences");

		/// <summary>Indicates that the project supports COM references. OpenDevelop does not report it.</summary>
		public static ProjectCapability COMReferences { get; } = new("COMReferences");

		/// <summary>Indicates that the project supports project references. OpenDevelop does not report it.</summary>
		public static ProjectCapability ProjectReferences { get; } = new("ProjectReferences");

		/// <summary>Indicates that the project supports package references. For eg: C# projects use PackageReference items for NuGet package references. OpenDevelop does not report it.</summary>
		public static ProjectCapability PackageReferences { get; } = new("PackageReferences");

		/// <summary>Indicates that the project supports SDK references. OpenDevelop does not report it.</summary>
		public static ProjectCapability SDKReferences { get; } = new("SDKReferences");

		/// <summary>Indicates that the project supports references to Shared Projects. OpenDevelop does not report it.</summary>
		public static ProjectCapability SharedProjectReferences { get; } = new("SharedProjectReferences");

		/// <summary>Indicates that the project references WinRT libraries. OpenDevelop does not report it.</summary>
		public static ProjectCapability WinRTReferences { get; } = new("WinRTReferences");

		/// <summary>(aka. #ifdef capability) Indicates that items in this project are compiled individually for every target platform. OpenDevelop does not report it.</summary>
		public static ProjectCapability PerPlatformCompilation { get; } = new("PerPlatformCompilation");

		/// <summary>Indicates that items in this project may be applied to multiple platforms. OpenDevelop does not report it.</summary>
		public static ProjectCapability MultiTarget { get; } = new("MultiTarget");

		/// <summary>Indicates a project that is capable of provisioning Azure resources using Azure Resource Manager that will create an environment for an application. OpenDevelop does not report it.</summary>
		public static ProjectCapability DeploymentProject { get; } = new("DeploymentProject");

		/// <summary>Indicates a project that represents a Service Fabric application. OpenDevelop does not report it.</summary>
		public static ProjectCapability FabricApplication { get; } = new("FabricApplication");

		/// <summary>Indicates a project that represents a LightSwitch JavaScript V4.5 project. OpenDevelop does not report it.</summary>
		public static ProjectCapability LSJavaScript_v45 { get; } = new("LSJavaScript_v45");

		/// <summary>Indicates a project that is capable of publishing the deployment artifacts to a folder. OpenDevelop does not report it.</summary>
		public static ProjectCapability FolderPublish { get; } = new("FolderPublish");

		/// <summary>Indicates that the project uses the app designer for managing project properties. OpenDevelop does not report it.</summary>
		public static ProjectCapability AppDesigner { get; } = new("AppDesigner");

		/// <summary>Indicates that the project can handle a reload by itself (potentially smartly) without the solution doing a full reload of the project when the project file changes on disk. OpenDevelop does not report it.</summary>
		public static ProjectCapability HandlesOwnReload { get; } = new("HandlesOwnReload");

		/// <summary>Indicates that the project file can include files using MSBuild file globbing patterns. OpenDevelop does not report it.</summary>
		public static ProjectCapability UseFileGlobs { get; } = new("UseFileGlobs");

		/// <summary>Indicates that the project supports the edit and continue debugging feature. OpenDevelop does not report it.</summary>
		public static ProjectCapability EditAndContinue { get; } = new("EditAndContinue");

		/// <summary>Indicates that the project is capable of handling the project file being edited live in an IDE while the project is already loaded. OpenDevelop does not report it.</summary>
		public static ProjectCapability OpenProjectFile { get; } = new("OpenProjectFile");

		/// <summary>Indicates that the project supports the dependencies node in Visual Studio. OpenDevelop does not report it.</summary>
		public static ProjectCapability DependenciesTree { get; } = new("DependenciesTree");

		/// <summary>Indicates that the project supports multiple profiles for debugging. OpenDevelop does not report it.</summary>
		public static ProjectCapability LaunchProfiles { get; } = new("LaunchProfiles");

		/// <summary>Indicates that the project will show the Assemblies tab in the Reference manager dialog in Visual Studio. OpenDevelop does not report it.</summary>
		public static ProjectCapability ReferenceManagerAssemblies { get; } = new("ReferenceManagerAssemblies");

		/// <summary>Indicates that the project will show the Browse button in the Reference manager dialog in Visual Studio. OpenDevelop does not report it.</summary>
		public static ProjectCapability ReferenceManagerBrowse { get; } = new("ReferenceManagerBrowse");

		/// <summary>Indicates that the project will show the COM tab in the Reference manager dialog in Visual Studio. OpenDevelop does not report it.</summary>
		public static ProjectCapability ReferenceManagerCOM { get; } = new("ReferenceManagerCOM");

		/// <summary>Indicates that the project will show the Projects tab in the Reference manager dialog in Visual Studio. OpenDevelop does not report it.</summary>
		public static ProjectCapability ReferenceManagerProjects { get; } = new("ReferenceManagerProjects");

		/// <summary>Indicates that the project will show the Shared Projects tab in the Reference manager dialog in Visual Studio. OpenDevelop does not report it.</summary>
		public static ProjectCapability ReferenceManagerSharedProjects { get; } = new("ReferenceManagerSharedProjects");

		/// <summary>Indicates that the project will show the WinRT tab in the Reference manager dialog in Visual Studio. OpenDevelop does not report it.</summary>
		public static ProjectCapability ReferenceManagerWinRT { get; } = new("ReferenceManagerWinRT");

		/// <summary>Indicates that dependent files should have their own corresponding icons instead of generic one. OpenDevelop does not report it.</summary>
		public static ProjectCapability NoGeneralDependentFileIcon { get; } = new("NoGeneralDependentFileIcon");

		/// <summary>A capability by name (VS's Custom), for one the list above does not name.</summary>
		public static ProjectCapability Custom(string name)
			=> string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("A capability name is required.", nameof(name)) : new(name);

		public static implicit operator ProjectCapability(string name) => Custom(name);

		public static implicit operator string(ProjectCapability capability) => capability.Name;

		public bool Equals(ProjectCapability other) => string.Equals(Name, other.Name, StringComparison.Ordinal);
		public override bool Equals(object? obj) => obj is ProjectCapability other && Equals(other);
		public override int GetHashCode() => Name == null ? 0 : StringComparer.Ordinal.GetHashCode(Name);
		public static bool operator ==(ProjectCapability left, ProjectCapability right) => left.Equals(right);
		public static bool operator !=(ProjectCapability left, ProjectCapability right) => !left.Equals(right);
		public override string ToString() => Name ?? string.Empty;

		/// <summary>
		/// Whether <paramref name="capabilities"/> satisfy <paramref name="expression"/>, a capability expression as
		/// <see cref="ActivationConstraint.ActiveProjectCapability(string)"/> takes (<c>CSharp &amp; !TestContainer</c>).
		/// </summary>
		/// <exception cref="ArgumentException">The expression is not valid.</exception>
		public static bool Satisfies(string expression, IReadOnlyList<string> capabilities)
		{
			ArgumentNullException.ThrowIfNull(capabilities);
			return CapabilityExpression.Matches(ActivationConstraint.ActiveProjectCapability(expression), capabilities);
		}
	}

	/// <summary>Turns a capability expression into constraints on <see cref="ClientContextKey.Project.Capabilities"/>.</summary>
	static class CapabilityExpression
	{
		public static ActivationConstraint Parse(string expression)
		{
			if (string.IsNullOrWhiteSpace(expression))
				throw new ArgumentException("A project capability expression is required.", nameof(expression));
			var tokens = Tokenize(expression);
			int position = 0;
			ActivationConstraint result = ParseOr(tokens, ref position, expression);
			if (position != tokens.Count)
				throw Invalid(expression, "unexpected '" + tokens[position] + "'");
			return result;
		}

		static List<string> Tokenize(string expression)
		{
			var tokens = new List<string>();
			for (int i = 0; i < expression.Length;) {
				char c = expression[i];
				if (char.IsWhiteSpace(c)) {
					i++;
				} else if (c == '&' || c == '|' || c == '!' || c == '(' || c == ')') {
					tokens.Add(c.ToString());
					i++;
				} else if (IsNameChar(c)) {
					int start = i;
					while (i < expression.Length && IsNameChar(expression[i]))
						i++;
					tokens.Add(expression.Substring(start, i - start));
				} else {
					throw Invalid(expression, "'" + c + "' is not allowed");
				}
			}
			return tokens;
		}

		static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '-';

		static ActivationConstraint ParseOr(List<string> tokens, ref int position, string expression)
		{
			var operands = new List<ActivationConstraint> { ParseAnd(tokens, ref position, expression) };
			while (position < tokens.Count && tokens[position] == "|") {
				position++;
				operands.Add(ParseAnd(tokens, ref position, expression));
			}
			return operands.Count == 1 ? operands[0] : ActivationConstraint.Or(operands.ToArray());
		}

		static ActivationConstraint ParseAnd(List<string> tokens, ref int position, string expression)
		{
			var operands = new List<ActivationConstraint> { ParseUnary(tokens, ref position, expression) };
			while (position < tokens.Count && tokens[position] == "&") {
				position++;
				operands.Add(ParseUnary(tokens, ref position, expression));
			}
			return operands.Count == 1 ? operands[0] : ActivationConstraint.And(operands.ToArray());
		}

		static ActivationConstraint ParseUnary(List<string> tokens, ref int position, string expression)
		{
			if (position >= tokens.Count)
				throw Invalid(expression, "it ends too early");
			string token = tokens[position++];
			switch (token) {
				case "!":
					return ActivationConstraint.Not(ParseUnary(tokens, ref position, expression));
				case "(":
					ActivationConstraint inner = ParseOr(tokens, ref position, expression);
					if (position >= tokens.Count || tokens[position] != ")")
						throw Invalid(expression, "a ')' is missing");
					position++;
					return inner;
				case ")": case "&": case "|":
					throw Invalid(expression, "unexpected '" + token + "'");
				default:
					// One capability among the ';'-separated list.
					return ActivationConstraint.ClientContext(ClientContextKey.Project.Capabilities,
						"(^|;)" + System.Text.RegularExpressions.Regex.Escape(token) + "(;|$)");
			}
		}

		/// <summary>
		/// One regular expression that matches a ';'-separated capability list exactly when it satisfies
		/// <paramref name="expression"/> (built by <see cref="Parse"/>): every operand is a lookahead from the start.
		/// </summary>
		public static string ToPattern(ActivationConstraint expression)
		{
			string Compile(ActivationConstraint c) => c.Kind switch {
				ActivationConstraintKind.And => string.Concat(c.Operands.Select(Compile)),
				ActivationConstraintKind.Or => "(?:" + string.Join("|", c.Operands.Select(Compile)) + ")",
				ActivationConstraintKind.Not => "(?!" + Compile(c.Operands[0]) + ")",
				ActivationConstraintKind.ClientContext when c.Key == ClientContextKey.Project.Capabilities => "(?=.*" + c.Pattern + ")",
				_ => throw new InvalidOperationException("Not a capability expression: " + c.Kind),
			};
			return "^" + Compile(expression);
		}

		/// <summary>Whether a set of capabilities satisfies an expression <see cref="Parse"/> built (case-insensitive).</summary>
		public static bool Matches(ActivationConstraint expression, IReadOnlyList<string> capabilities)
		{
			string joined = string.Join(";", capabilities);
			bool Evaluate(ActivationConstraint c) => c.Kind switch {
				ActivationConstraintKind.And => c.Operands.All(Evaluate),
				ActivationConstraintKind.Or => c.Operands.Any(Evaluate),
				ActivationConstraintKind.Not => !Evaluate(c.Operands[0]),
				ActivationConstraintKind.ClientContext when c.Key == ClientContextKey.Project.Capabilities =>
					System.Text.RegularExpressions.Regex.IsMatch(joined, c.Pattern!, System.Text.RegularExpressions.RegexOptions.IgnoreCase),
				_ => throw new InvalidOperationException("Not a capability expression: " + c.Kind),
			};
			return Evaluate(expression);
		}

		static ArgumentException Invalid(string expression, string why) =>
			new ArgumentException("\"" + expression + "\" is not a project capability expression: " + why + ".", nameof(expression));
	}

	public enum ActivationConstraintKind
	{
		ClientContext,
		SolutionExists,
		And,
		Or,
		Not,
	}

	/// <summary>Solution states for <see cref="ActivationConstraint.SolutionState"/>.</summary>
	public enum SolutionState
	{
		/// <summary>A solution is open.</summary>
		Exists,
		/// <summary>A solution is open and loaded; the IDE loads a solution before it reports it open, so this is <see cref="Exists"/>.</summary>
		FullyLoaded,
		/// <summary>A build is running.</summary>
		Building,
		/// <summary>A solution with no projects is open.</summary>
		Empty,
		/// <summary>A solution with exactly one project is open.</summary>
		SingleProject,
		/// <summary>A solution with more than one project is open.</summary>
		MultipleProject,
	}

	/// <summary>Keys for <see cref="ActivationConstraint.ClientContext"/>.</summary>
	public readonly struct ClientContextKey : IEquatable<ClientContextKey>
	{
		readonly string? name;

		/// <summary>A key by its name, such as <c>Shell.ActiveEditorFileName</c>.</summary>
		public ClientContextKey(string name)
		{
			this.name = string.IsNullOrEmpty(name) ? throw new ArgumentException("A key name is required.", nameof(name)) : name;
		}

		/// <summary>The key's name, as the client context and the add-in manifest hold it.</summary>
		public string Name => name ?? string.Empty;

		public static implicit operator string(ClientContextKey key) => key.Name;

		public static implicit operator ClientContextKey(string name) => new(name);

		public bool Equals(ClientContextKey other) => string.Equals(other.Name, Name, StringComparison.Ordinal);

		public override bool Equals(object? obj) => obj is ClientContextKey other && Equals(other);

		public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name);

		public static bool operator ==(ClientContextKey left, ClientContextKey right) => left.Equals(right);

		public static bool operator !=(ClientContextKey left, ClientContextKey right) => !left.Equals(right);

		public override string ToString() => Name;

		public static class Shell
		{
			/// <summary>The full path of the active editor's file; empty when no file is active.</summary>
			public static ClientContextKey ActiveEditorFileName => new("Shell.ActiveEditorFileName");

			/// <summary>
			/// The full type name of the active document view, such as an in-process extension's designer view (one of a
			/// file's views, a <see cref="HostContributionKind.DisplayBinding"/>'s); empty when no document is active.
			/// </summary>
			public static ClientContextKey ActiveViewType => new("Shell.ActiveViewType");

			/// <summary>
			/// The content type of the active text editor's document: its language id (the TextMate/language service id, such
			/// as <c>XML</c> or <c>C#</c>); empty when no text editor is active.
			/// </summary>
			public static ClientContextKey ActiveEditorContentType => new("Shell.ActiveEditorContentType");

			/// <summary>
			/// The full path of the selected item: the Solution Explorer node a context menu was opened on, else the active
			/// editor's file; empty when there is none.
			/// </summary>
			public static ClientContextKey ActiveSelectionPath => new("Shell.ActiveSelectionPath");

			/// <summary>The file name (without folder) of <see cref="ActiveSelectionPath"/>; empty when there is none.</summary>
			public static ClientContextKey ActiveSelectionFileName => new("Shell.ActiveSelectionFileName");

			/// <summary>
			/// <see cref="ActiveSelectionPath"/> as a <c>file:</c> URI (VS's ActiveSelectionUri), such as
			/// <c>file:///home/me/app/Program.cs</c>; empty when there is none.
			/// </summary>
			public static ClientContextKey ActiveSelectionUri => new("Shell.ActiveSelectionUri");

			/// <summary><c>true</c> while the active document view is a text editor, else <c>false</c>.</summary>
			public static ClientContextKey TextEditorActive => new("Shell.TextEditorActive");

			/// <summary>
			/// The kind of symbol a context menu was opened on, or the symbol at the active editor's caret: <c>type</c>,
			/// <c>member</c>, <c>namespace</c> or <c>local</c>; empty when there is none.
			/// </summary>
			public static ClientContextKey SymbolKindAtCaret => new("Shell.SymbolKindAtCaret");

			/// <summary><c>true</c> while the active text editor has a selection, else <c>false</c>.</summary>
			public static ClientContextKey IsTextSelected => new("Shell.IsTextSelected");

			/// <summary>The operating system the IDE runs on: <c>windows</c>, <c>macos</c> or <c>linux</c>.</summary>
			public static ClientContextKey OperatingSystem => new("Shell.OperatingSystem");
		}

		/// <summary>Keys of the debugger.</summary>
		public static class Debugger
		{
			/// <summary><c>true</c> while a debugging session is going, else <c>false</c>.</summary>
			public static ClientContextKey IsDebugging => new("Debugger.IsDebugging");

			/// <summary><c>true</c> while the debuggee runs (it is not paused), else <c>false</c>.</summary>
			public static ClientContextKey IsProcessRunning => new("Debugger.IsProcessRunning");

			/// <summary>
			/// The breakpoint on the active text editor's caret line: <c>enabled</c> when one there is enabled, else
			/// <c>disabled</c>; empty when there is none.
			/// </summary>
			public static ClientContextKey BreakpointAtCaret => new("Debugger.BreakpointAtCaret");
		}

		/// <summary>
		/// Keys of a project: the project a context menu was opened on, the project a <see cref="HostContribution"/> is
		/// evaluated for, otherwise the current project; empty when there is none.
		/// </summary>
		public static class Project
		{
			/// <summary>The project's MSBuild SDKs (its <c>Sdk</c> attribute and <c>&lt;Sdk&gt;</c> elements), separated by ';'.</summary>
			public static ClientContextKey Sdks => new("Project.Sdks");

			/// <summary>The ids of the project's <c>PackageReference</c> items, separated by ';'.</summary>
			public static ClientContextKey PackageReferences => new("Project.PackageReferences");

			/// <summary>The project's language, the id of its <see cref="Projects.ProjectLanguage"/> (such as <c>C#</c> or <c>F#</c>).</summary>
			public static ClientContextKey Language => new("Project.Language");

			/// <summary><c>true</c> when the project cannot be changed, <c>false</c> when it can; empty without a project.</summary>
			public static ClientContextKey IsReadOnly => new("Project.IsReadOnly");

			/// <summary>The project's target frameworks (such as <c>net11.0-ios</c>), separated by ';'.</summary>
			public static ClientContextKey TargetFrameworks => new("Project.TargetFrameworks");

			/// <summary>
			/// The full paths of the project's items. This key has many values: a constraint on it is true when the pattern
			/// matches any one of them (see <see cref="ActivationConstraint.ProjectAddedItem"/>).
			/// </summary>
			public static ClientContextKey ItemPaths => new("Project.ItemPaths");

			/// <summary>The project's capabilities (<see cref="ProjectCapability"/>), separated by ';'.</summary>
			public static ClientContextKey Capabilities => new("Project.Capabilities");

			/// <summary>The key prefix of <see cref="BuildProperty"/>.</summary>
			public const string BuildPropertyPrefix = "Project.BuildProperty.";

			/// <summary>The key of the project's evaluated MSBuild property <paramref name="name"/>; empty when it is not set.</summary>
			public static string BuildProperty(string name) => BuildPropertyPrefix + CheckPropertyName(name);
		}

		/// <summary>Extension settings (<see cref="Settings.Setting"/>), by their full id.</summary>
		public static class ExtensionSetting
		{
			/// <summary>The key prefix of <see cref="Value"/>.</summary>
			public const string Prefix = "Setting.";

			/// <summary>The key of the stored text of the setting <paramref name="fullId"/>; empty while nothing is stored.</summary>
			public static string Value(string fullId)
				=> Prefix + (string.IsNullOrEmpty(fullId) ? throw new ArgumentException("A setting id is required.", nameof(fullId)) : fullId);
		}

		public static class Solution
		{
			/// <summary><c>true</c> when the open solution cannot be changed, <c>false</c> when it can; empty without one.</summary>
			public static ClientContextKey IsReadOnly => new("Solution.IsReadOnly");

			/// <summary>The startup project's target frameworks, separated by ';'; empty without one.</summary>
			public static ClientContextKey StartupProjectTargetFrameworks => new("Solution.StartupProjectTargetFrameworks");

			/// <summary><c>true</c> while a build runs, else <c>false</c>.</summary>
			public static ClientContextKey IsBuilding => new("Solution.IsBuilding");

			/// <summary>The number of projects in the open solution; empty without one.</summary>
			public static ClientContextKey ProjectCount => new("Solution.ProjectCount");

			/// <summary>
			/// Each project's capabilities (<see cref="ProjectCapability"/>), separated by ';'. This key has a value per project of
			/// the open solution: a constraint on it is true when the pattern matches any one of them.
			/// </summary>
			public static ClientContextKey ProjectCapabilities => new("Solution.ProjectCapabilities");

			/// <summary>The key prefix of <see cref="ProjectBuildProperty"/>.</summary>
			public const string ProjectBuildPropertyPrefix = "Solution.ProjectBuildProperty.";

			/// <summary>
			/// The key of the evaluated MSBuild property <paramref name="name"/> of each project of the open solution. This key has
			/// many values: a constraint on it is true when the pattern matches any one of them.
			/// </summary>
			public static string ProjectBuildProperty(string name) => ProjectBuildPropertyPrefix + CheckPropertyName(name);
		}

		static readonly System.Text.RegularExpressions.Regex PropertyName = new(@"^[A-Za-z_][A-Za-z0-9_\-]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

		static string CheckPropertyName(string name)
		{
			if (name == null || !PropertyName.IsMatch(name))
				throw new ArgumentException("Not an MSBuild property name: " + name, nameof(name));
			return name;
		}
	}
}
