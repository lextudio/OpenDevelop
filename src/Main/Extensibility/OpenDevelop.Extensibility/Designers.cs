using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace OpenDevelop.Extensibility.Designers
{
	/// <summary>
	/// A visual designer for a kind of document, declared as a <c>[Contribution]</c> static property. The IDE shows it as a
	/// tab beside the file's own editor and draws it on its shared design canvas; the designer itself is a design host
	/// process that speaks the designer protocol (doc/technotes/designer-common.md). None of the extension's code runs in
	/// the IDE: the build writes the declaration into the manifest, and the IDE starts the host when such a file opens.
	/// See doc/technotes/designer-extensibility.md. Not part of API 1.0: only the designers shipped with OpenDevelop and from
	/// its add-ins repository use it, and it can change in any version. They suppress ODEXT001 in their projects.
	/// </summary>
	[Experimental(ExtensibilityContract.DesignersDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class Designer
	{
		static readonly Regex ExtensionPattern = new(@"^\.[A-Za-z0-9_+\-]+$", RegexOptions.CultureInvariant);

		/// <param name="id">Unique among the IDE's designers; prefix it with the extension's own name.</param>
		/// <param name="displayName">The design tab's title, such as "Design".</param>
		/// <param name="extensions">The file name extensions it designs, with their dot, such as ".ui".</param>
		public Designer(string id, string displayName, params string[] extensions)
		{
			if (string.IsNullOrWhiteSpace(id))
				throw new ArgumentException("A designer needs an id.", nameof(id));
			if (string.IsNullOrWhiteSpace(displayName))
				throw new ArgumentException("A designer needs a display name.", nameof(displayName));
			if (extensions == null || extensions.Length == 0 || extensions.Any(e => e == null || !ExtensionPattern.IsMatch(e)))
				throw new ArgumentException("A designer needs file name extensions that start with a dot, such as \".ui\".", nameof(extensions));
			Id = id;
			DisplayName = displayName;
			Extensions = extensions.ToArray();
		}

		public string Id { get; }

		public string DisplayName { get; }

		public IReadOnlyList<string> Extensions { get; }

		/// <summary>
		/// A regular expression the file's name must match, in place of the one built from <see cref="Extensions"/>, for a
		/// designer that wants only some of those files.
		/// </summary>
		public string? FileNamePattern {
			get => fileNamePattern;
			init {
				if (value != null)
					_ = new Regex(value, RegexOptions.CultureInvariant); // throws on a bad pattern
				fileNamePattern = value;
			}
		}

		string? fileNamePattern;

		/// <summary>
		/// What the document's text must look like for this designer to open it, beyond its name; null claims every file
		/// the name matches. Evaluated by the IDE without starting the host.
		/// </summary>
		public DesignerClaim? Claim { get; init; }

		/// <summary>
		/// Optional, for documents that are not XML, so no <see cref="Claim"/> can describe them: a class deriving from the
		/// design canvas's <c>ICSharpCode.SharpDevelop.Designer.Surface.DesignerClaimTest</c>, which the IDE asks whether a
		/// file the name matches is the designer's, again once the projects are loaded. It runs in the IDE, so it needs
		/// <c>RequiresInProcessHosting</c>.
		/// </summary>
		public Type? ClaimTest { get; init; }

		/// <summary>The design host the IDE starts for these documents.</summary>
		public DesignerHost? Host { get; init; }

		/// <summary>
		/// Optional: the extension's code-behind provider, a class deriving from the design canvas's
		/// <c>ICSharpCode.SharpDevelop.Designer.Surface.DesignerCodeBehindProvider</c>. The generic design view calls it
		/// when an event is bound and after each change of the document, to keep the framework's handler code in step.
		/// It runs in the IDE, so it needs <c>RequiresInProcessHosting</c> for now.
		/// </summary>
		public Type? CodeBehind { get; init; }

		/// <summary>
		/// Optional: a class deriving from the design canvas's <c>ICSharpCode.SharpDevelop.Designer.Surface.DesignerHostLauncher</c>
		/// that checks the machine before the host starts and sets up the host process's environment (a native toolkit's
		/// library paths). It can also build a native host, one for each kind of project. It runs in the IDE,
		/// so it needs <c>RequiresInProcessHosting</c> for now.
		/// </summary>
		public Type? HostLauncher { get; init; }

		/// <summary>
		/// Optional: the XAML dialects these documents are (such as "Workflow"), for a designer of <c>.xaml</c> files, which
		/// several frameworks share. The IDE routes the dialects' files to this designer only, so another framework's
		/// designer does not open them too, and registers a dialect from <see cref="Claim"/> unless the extension (or the
		/// IDE, for its built-in WPF, WinUI and Uno dialects) registers it with a richer test. With no <see cref="Claim"/>,
		/// the designer opens the files the dialects' registrations claim, and asks again once the projects are loaded,
		/// since such a test usually reads the owning project.
		/// </summary>
		public IReadOnlyList<string>? XamlDialects
		{
			get => xamlDialects;
			init {
				if (value != null && (value.Count == 0 || value.Any(dialect => !IsPlainName(dialect))))
					throw new ArgumentException("XAML dialects are plain names, such as \"Workflow\".", nameof(value));
				xamlDialects = value?.ToArray();
			}
		}

		/// <summary>
		/// Optional: hosts for some of <see cref="XamlDialects"/> in place of <see cref="Host"/>, for a designer whose
		/// dialects run on different hosts (WinUI and Uno). A document of a dialect not listed gets <see cref="Host"/>.
		/// </summary>
		public IReadOnlyDictionary<string, DesignerHost>? DialectHosts
		{
			get => dialectHosts;
			init {
				if (value != null && value.Keys.Any(dialect => !IsPlainName(dialect)))
					throw new ArgumentException("XAML dialects are plain names, such as \"Uno\".", nameof(value));
				dialectHosts = value == null ? null : new Dictionary<string, DesignerHost>(value, StringComparer.OrdinalIgnoreCase);
			}
		}

		static bool IsPlainName(string? name)
			=> !string.IsNullOrWhiteSpace(name) && name!.IndexOfAny(new[] { ';', '|', '=', '"', ',' }) < 0;

		/// <summary>
		/// Optional, for a designer whose surface the shared design view cannot draw yet (a graph editor, a device preview):
		/// the extension's own view, an <c>ICSharpCode.SharpDevelop.Workbench.IViewContent</c> with a public constructor
		/// taking the design file (<c>OpenedFile</c>), optionally followed by the canvas's
		/// <c>ContributedDesignerDescriptor</c>, or taking the file's own view (<c>IViewContent</c>) instead. The declaration (claim, dialect, host) stays declarative; the view runs in
		/// the IDE, so it needs <c>RequiresInProcessHosting</c>, and <see cref="CodeBehind"/> and <see cref="HostLauncher"/>
		/// are the view's to use.
		/// </summary>
		public Type? View { get; init; }

		IReadOnlyList<string>? xamlDialects;
		IReadOnlyDictionary<string, DesignerHost>? dialectHosts;
	}

	/// <summary>Which runtime a design host runs on.</summary>
	[Experimental(ExtensibilityContract.DesignersDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public enum DesignerHostRuntime
	{
		/// <summary>The host the extension ships, run on the IDE's own .NET runtime (a source-model designer such as GTK 4).</summary>
		Bundled,

		/// <summary>
		/// The host the extension ships, run with the designed project's own runtime graph (its build output's
		/// <c>.runtimeconfig.json</c> and <c>.deps.json</c>), so it can load the project's real controls.
		/// </summary>
		ProjectRuntime,

		/// <summary>
		/// A native program that speaks the design host protocol itself, for a framework that is not .NET (a Lazarus form
		/// designer written in Pascal). It is started as it is, without a .NET runtime.
		/// </summary>
		Executable,
	}

	/// <summary>How the IDE starts a designer's host process.</summary>
	[Experimental(ExtensibilityContract.DesignersDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class DesignerHost
	{
		DesignerHost(DesignerHostRuntime runtime, string path)
		{
			bool isDll = path != null && path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
			if (string.IsNullOrWhiteSpace(path) || System.IO.Path.IsPathRooted(path)
				|| path.Replace('\\', '/').Split('/').Any(part => part == "..")
				|| isDll == (runtime == DesignerHostRuntime.Executable)
				|| path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
				|| path.IndexOfAny(new[] { ';', '|', '=' }) >= 0)
				throw new ArgumentException(runtime == DesignerHostRuntime.Executable
					? "A native design host is a program inside the add-in folder, named without .exe, such as \"Host/MyDesigner.Host\": " + path
					: "A design host is a .dll inside the add-in folder, such as \"Host/MyDesigner.Host.dll\": " + path, nameof(path));
			Runtime = runtime;
			Path = path.Replace('\\', '/');
		}

		/// <summary>A host the extension ships, run on the IDE's runtime.</summary>
		/// <param name="path">The host's .dll, relative to the add-in folder.</param>
		public static DesignerHost Bundled(string path) => new(DesignerHostRuntime.Bundled, path);

		/// <summary>A host the extension ships, run with the designed project's runtime graph.</summary>
		/// <param name="path">The host's .dll, relative to the add-in folder.</param>
		public static DesignerHost ProjectRuntime(string path) => new(DesignerHostRuntime.ProjectRuntime, path);

		/// <summary>
		/// A native program, started without a .NET runtime. A build for one platform goes under
		/// <c>&lt;host folder&gt;/&lt;rid&gt;/</c> beside <paramref name="path"/>, named for the portable runtime identifier such as
		/// <c>linux-arm64</c>, <c>linux-musl-x64</c>, <c>osx-arm64</c> or <c>win-x64</c>. A <see cref="Designer.HostLauncher"/> can
		/// name another program instead, such as one it built on this machine. macOS on Apple silicon starts only signed programs:
		/// sign the one for it, at least ad hoc. Since API 1.3 (OpenDevelop 6.0.1), which the generated manifest asks for.
		/// </summary>
		/// <param name="path">The program relative to the add-in folder, without <c>.exe</c>, which is added on Windows.</param>
		public static DesignerHost Executable(string path) => new(DesignerHostRuntime.Executable, path);

		/// <summary>A copy whose documents share the host process named <paramref name="poolKey"/> (see <see cref="PoolKey"/>).</summary>
		/// <example><c>DesignerHost.Bundled("Host/Gtk.Host.dll").WithPoolKey("gtk4")</c></example>
		public DesignerHost WithPoolKey(string poolKey) => new(Runtime, Path) { PoolKey = poolKey };

		public DesignerHostRuntime Runtime { get; }

		/// <summary>The host's .dll or program relative to the add-in folder, with <c>/</c> separators.</summary>
		public string Path { get; }

		/// <summary>
		/// Documents with the same pool key share one host process. Null: the designer's id. A
		/// <see cref="DesignerHostRuntime.ProjectRuntime"/> host is further partitioned by the project's runtime graph, so
		/// two projects share a process only when they run on the same graph.
		/// </summary>
		public string? PoolKey {
			get => poolKey;
			init {
				if (value != null && (value.Length == 0 || value.Any(char.IsWhiteSpace) || value.IndexOfAny(new[] { ';', '|', '=' }) >= 0))
					throw new ArgumentException("A pool key is a non-empty name without white space, ';', '|' or '='.", nameof(PoolKey));
				poolKey = value;
			}
		}

		string? poolKey;
	}

	/// <summary>One condition of a <see cref="DesignerClaim"/>: a child element of the document's root.</summary>
	[Experimental(ExtensibilityContract.DesignersDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class DesignerClaimChild
	{
		internal DesignerClaimChild(string localName, IReadOnlyList<KeyValuePair<string, string>> attributes)
		{
			LocalName = localName;
			Attributes = attributes;
		}

		/// <summary>The child element's local name.</summary>
		public string LocalName { get; }

		/// <summary>Attribute local names and the patterns their values must match (<c>*</c> matches any run of characters).</summary>
		public IReadOnlyList<KeyValuePair<string, string>> Attributes { get; }
	}

	/// <summary>One condition of a <see cref="DesignerClaim"/>: an attribute of the document's root.</summary>
	[Experimental(ExtensibilityContract.DesignersDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class DesignerClaimAttribute
	{
		internal DesignerClaimAttribute(string localName, string pattern)
		{
			LocalName = localName;
			Pattern = pattern;
		}

		/// <summary>The attribute's local name.</summary>
		public string LocalName { get; }

		/// <summary>The pattern its value must match: <c>*</c> matches any run of characters, <c>?</c> any one.</summary>
		public string Pattern { get; }
	}

	/// <summary>
	/// A declarative test of a document's text, which decides whether a designer opens it. It is data, written into the
	/// manifest and evaluated by the IDE, so deciding which design tab a file gets runs none of the extension's code.
	/// </summary>
	/// <example><c>DesignerClaim.XmlRoot("interface").WithChild("requires", ("lib", "gtk"), ("version", "4*"))</c>, or
	/// <c>DesignerClaim.XmlRoot("Window").WithAttribute("Class", "?*")</c> for a root with a non-empty <c>Class</c>, or
	/// <c>DesignerClaim.AnyXmlRoot().InNamespace(a, b)</c> for a root of any name in either namespace.</example>
	[Experimental(ExtensibilityContract.DesignersDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class DesignerClaim
	{
		static readonly char[] Reserved = { ';', '|', '=' };

		readonly List<DesignerClaimChild> children;
		readonly List<DesignerClaimAttribute> attributes;
		readonly List<string> rootNamespaces;
		readonly List<string> excludedRoots = new();

		/// <summary>The root name <see cref="AnyXmlRoot"/> stands for.</summary>
		public const string AnyRootName = "*";

		DesignerClaim(string rootName, List<string> rootNamespaces, List<DesignerClaimChild> children, List<DesignerClaimAttribute> attributes)
		{
			RootName = rootName;
			this.rootNamespaces = rootNamespaces;
			this.children = children;
			this.attributes = attributes;
		}

		/// <summary>The document is XML whose root element has this local name.</summary>
		public static DesignerClaim XmlRoot(string localName)
		{
			CheckName(localName, nameof(localName));
			return new DesignerClaim(localName, new List<string>(), new List<DesignerClaimChild>(), new List<DesignerClaimAttribute>());
		}

		/// <summary>The document is XML, whatever its root element is called (narrow it with <see cref="InNamespace"/>).</summary>
		public static DesignerClaim AnyXmlRoot()
			=> new(AnyRootName, new List<string>(), new List<DesignerClaimChild>(), new List<DesignerClaimAttribute>());

		/// <summary>The root's local name, or <see cref="AnyRootName"/>.</summary>
		public string RootName { get; }

		/// <summary>The namespace URIs one of which the root must be in; empty for any.</summary>
		public IReadOnlyList<string> RootNamespaces => rootNamespaces;

		/// <summary>Root local names the claim refuses (with <see cref="AnyXmlRoot"/>: every root but these).</summary>
		public IReadOnlyList<string> ExcludedRoots => excludedRoots;

		/// <summary>Whether text that is not well-formed XML (or is empty) satisfies the claim, so the designer can show
		/// why it cannot draw the document instead of having no design tab.</summary>
		public bool MatchesMalformed { get; private set; }

		/// <summary>A copy that also refuses roots named <paramref name="localNames"/>.</summary>
		/// <example><c>DesignerClaim.AnyXmlRoot().ExceptRoots("ResourceDictionary", "Application")</c></example>
		public DesignerClaim ExceptRoots(params string[] localNames)
		{
			foreach (string name in localNames ?? Array.Empty<string>())
				CheckName(name, nameof(localNames));
			var copy = Copy();
			copy.excludedRoots.AddRange(localNames ?? Array.Empty<string>());
			return copy;
		}

		/// <summary>A copy that is also satisfied by text that is not well-formed XML, or is empty (<see cref="MatchesMalformed"/>).</summary>
		public DesignerClaim OrMalformed()
		{
			var copy = Copy();
			copy.MatchesMalformed = true;
			return copy;
		}

		DesignerClaim WithState(DesignerClaim claim)
		{
			claim.excludedRoots.AddRange(excludedRoots);
			claim.MatchesMalformed = MatchesMalformed;
			return claim;
		}

		DesignerClaim Copy()
		{
			var copy = new DesignerClaim(RootName, rootNamespaces.ToList(), children.ToList(), attributes.ToList()) { MatchesMalformed = MatchesMalformed };
			copy.excludedRoots.AddRange(excludedRoots);
			return copy;
		}

		/// <summary>Root children that must each be present (with their attributes matching).</summary>
		public IReadOnlyList<DesignerClaimChild> Children => children;

		/// <summary>Root attributes that must each be present with a matching value.</summary>
		public IReadOnlyList<DesignerClaimAttribute> Attributes => attributes;

		/// <summary>A copy that also requires the root to be in <paramref name="namespaceUri"/>, or in one of
		/// <paramref name="otherNamespaceUris"/>.</summary>
		public DesignerClaim InNamespace(string namespaceUri, params string[] otherNamespaceUris)
		{
			var uris = new[] { namespaceUri }.Concat(otherNamespaceUris ?? Array.Empty<string>()).ToList();
			if (uris.Any(string.IsNullOrWhiteSpace))
				throw new ArgumentException("A namespace URI is needed.", nameof(namespaceUri));
			if (rootNamespaces.Count > 0)
				throw new InvalidOperationException("The claim already names its root's namespaces; give them all in one InNamespace.");
			return WithState(new DesignerClaim(RootName, uris, children.ToList(), attributes.ToList()));
		}

		/// <summary>A copy that also requires a root child named <paramref name="localName"/> with these attributes.</summary>
		/// <param name="attributes">Attribute local names and value patterns; <c>*</c> matches any run of characters, <c>?</c> any one.</param>
		public DesignerClaim WithChild(string localName, params (string Name, string Pattern)[] attributes)
		{
			CheckName(localName, nameof(localName));
			var list = new List<KeyValuePair<string, string>>();
			foreach (var (name, pattern) in attributes ?? Array.Empty<(string, string)>()) {
				CheckName(name, nameof(attributes));
				if (pattern == null || pattern.IndexOfAny(Reserved) >= 0)
					throw new ArgumentException("An attribute pattern cannot contain ';', '|' or '=': " + pattern, nameof(attributes));
				list.Add(new KeyValuePair<string, string>(name, pattern));
			}
			var copy = children.ToList();
			copy.Add(new DesignerClaimChild(localName, list));
			return WithState(new DesignerClaim(RootName, rootNamespaces.ToList(), copy, this.attributes.ToList()));
		}

		/// <summary>A copy that also requires the root to carry attribute <paramref name="localName"/> with a value matching
		/// <paramref name="pattern"/> (<c>*</c> matches any run of characters, <c>?</c> any one: <c>?*</c> is "not empty").</summary>
		public DesignerClaim WithAttribute(string localName, string pattern = "*")
		{
			CheckName(localName, nameof(localName));
			if (pattern == null || pattern.IndexOfAny(Reserved) >= 0)
				throw new ArgumentException("An attribute pattern cannot contain ';', '|' or '=': " + pattern, nameof(pattern));
			var copy = attributes.ToList();
			copy.Add(new DesignerClaimAttribute(localName, pattern));
			return WithState(new DesignerClaim(RootName, rootNamespaces.ToList(), children.ToList(), copy));
		}

		/// <summary>The manifest form: <c>root=interface;ns=...;notroot=A|B;malformed=yes;attr=Class|?*;child=requires|lib=gtk|version=4*</c>; a root of
		/// any name is <c>root=*</c>, several namespaces are <c>ns=a|b</c>, and a namespace's <c>%</c>, <c>;</c>, <c>|</c> and
		/// <c>=</c> are percent-encoded.</summary>
		public string Serialize()
		{
			var text = new StringBuilder("root=").Append(RootName);
			if (rootNamespaces.Count > 0)
				text.Append(";ns=").Append(string.Join("|", rootNamespaces.Select(EscapeNamespace)));
			if (excludedRoots.Count > 0)
				text.Append(";notroot=").Append(string.Join("|", excludedRoots));
			if (MatchesMalformed)
				text.Append(";malformed=yes");
			foreach (DesignerClaimAttribute attribute in attributes)
				text.Append(";attr=").Append(attribute.LocalName).Append('|').Append(attribute.Pattern);
			foreach (DesignerClaimChild child in children) {
				text.Append(";child=").Append(child.LocalName);
				foreach (var attribute in child.Attributes)
					text.Append('|').Append(attribute.Key).Append('=').Append(attribute.Value);
			}
			return text.ToString();
		}

		/// <summary>Reads the manifest form back.</summary>
		public static DesignerClaim Parse(string text)
		{
			if (string.IsNullOrWhiteSpace(text))
				throw new FormatException("A designer claim is empty.");
			DesignerClaim? claim = null;
			foreach (string part in text.Split(';')) {
				int equals = part.IndexOf('=');
				if (equals <= 0)
					throw new FormatException("A designer claim part is key=value: " + part);
				string key = part.Substring(0, equals), value = part.Substring(equals + 1);
				switch (key) {
					case "root" when claim == null:
						claim = value == AnyRootName ? AnyXmlRoot() : XmlRoot(value);
						break;
					case "ns" when claim != null:
						string[] uris = value.Split('|');
						claim = claim.InNamespace(Uri.UnescapeDataString(uris[0]), uris.Skip(1).Select(Uri.UnescapeDataString).ToArray());
						break;
					case "notroot" when claim != null:
						claim = claim.ExceptRoots(value.Split('|'));
						break;
					case "malformed" when claim != null && value == "yes":
						claim = claim.OrMalformed();
						break;
					case "attr" when claim != null:
						int bar = value.IndexOf('|');
						if (bar <= 0)
							throw new FormatException("A designer claim root attribute is name|pattern: " + value);
						claim = claim.WithAttribute(value.Substring(0, bar), value.Substring(bar + 1));
						break;
					case "child" when claim != null:
						string[] pieces = value.Split('|');
						var attributes = pieces.Skip(1).Select(piece => {
							int at = piece.IndexOf('=');
							if (at <= 0)
								throw new FormatException("A designer claim attribute is name=pattern: " + piece);
							return (piece.Substring(0, at), piece.Substring(at + 1));
						}).ToArray();
						claim = claim.WithChild(pieces[0], attributes);
						break;
					default:
						throw new FormatException("Unexpected designer claim part: " + part);
				}
			}
			return claim ?? throw new FormatException("A designer claim names no root.");
		}

		/// <summary>Whether <paramref name="text"/> satisfies the claim. Text that is not well-formed XML never does.</summary>
		public bool Matches(string? text)
		{
			if (string.IsNullOrWhiteSpace(text))
				return MatchesMalformed;
			XDocument document;
			try {
				using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
				document = XDocument.Load(reader);
			} catch (XmlException) {
				return MatchesMalformed;
			}
			XElement? root = document.Root;
			if (root == null || RootName != AnyRootName && root.Name.LocalName != RootName)
				return false;
			if (excludedRoots.Contains(root.Name.LocalName, StringComparer.Ordinal))
				return false;
			if (rootNamespaces.Count > 0 && !rootNamespaces.Contains(root.Name.NamespaceName, StringComparer.Ordinal))
				return false;
			if (!attributes.All(attribute => root.Attributes().FirstOrDefault(a => a.Name.LocalName == attribute.LocalName) is { } found
				&& Glob(attribute.Pattern).IsMatch(found.Value)))
				return false;
			return children.All(child => root.Elements().Any(element => element.Name.LocalName == child.LocalName
				&& child.Attributes.All(attribute => element.Attributes().FirstOrDefault(a => a.Name.LocalName == attribute.Key) is { } found
					&& Glob(attribute.Value).IsMatch(found.Value))));
		}

		/// <summary>A namespace in the manifest form: the separators (and '%') percent-encoded, as a CLR namespace such as
		/// <c>clr-namespace:A;assembly=B</c> contains them.</summary>
		static string EscapeNamespace(string uri)
			=> uri.Replace("%", "%25").Replace(";", "%3B").Replace("|", "%7C").Replace("=", "%3D");

		static Regex Glob(string pattern)
			=> new("^" + string.Join(".*", pattern.Split('*').Select(part => string.Join(".", part.Split('?').Select(Regex.Escape)))) + "$",
				RegexOptions.CultureInvariant | RegexOptions.Singleline);

		static void CheckName(string name, string parameter)
		{
			try {
				XmlConvert.VerifyNCName(name);
			} catch (Exception exception) when (exception is XmlException or ArgumentNullException) {
				throw new ArgumentException("Not an XML local name: " + name, parameter, exception);
			}
		}
	}
}
