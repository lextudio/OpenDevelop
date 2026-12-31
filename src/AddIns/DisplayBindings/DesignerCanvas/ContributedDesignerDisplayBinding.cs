// The display binding every OpenDevelop.Extensibility.Designers.Designer codon names. The manifest generator writes
// one DisplayBinding codon per declared designer with the declaration in its attributes; the IDE creates one instance
// of this class per codon and configures it from that codon (ICodonConfiguredDisplayBinding). Deciding whether a file
// gets the design tab evaluates the declared claim against the editor's text and runs none of the extension's code.
// See doc/technotes/designer-extensibility.md.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.LanguageServices.Xaml;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility.Designers;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>
/// Decides whether a file is a designer's, for documents no <see cref="DesignerClaim"/> can describe because they are not
/// XML (<c>Designer.ClaimTest</c>). Asked on the UI thread each time a file the designer's name pattern matches opens, so
/// it must be quick. It needs a public parameterless constructor.
/// </summary>
public abstract class DesignerClaimTest
{
	/// <param name="fileName">The document's path.</param>
	/// <param name="text">The document's text as its editor shows it.</param>
	public abstract bool Matches(FileName fileName, string text);
}

/// <summary>A designer declaration as the manifest carries it.</summary>
public sealed class ContributedDesignerDescriptor
{
	public ContributedDesignerDescriptor(string id, string title, string addInDirectory, string hostPath, DesignerHostRuntime runtime, string poolKey, DesignerClaim? claim)
	{
		Id = id;
		Title = title;
		AddInDirectory = addInDirectory;
		HostPath = hostPath;
		Runtime = runtime;
		PoolKey = poolKey;
		Claim = claim;
	}

	public string Id { get; }
	public string Title { get; }
	public string AddInDirectory { get; }
	/// <summary>The host's .dll or program relative to <see cref="AddInDirectory"/>.</summary>
	public string HostPath { get; }
	public DesignerHostRuntime Runtime { get; }
	public string PoolKey { get; }
	public DesignerClaim? Claim { get; }

	/// <summary>Creates the extension's code-behind provider for one view, or null when the designer declares none.</summary>
	public Func<DesignerCodeBehindProvider?> CreateCodeBehind { get; init; } = () => null;

	/// <summary>The extension's host launcher, or null when the designer declares none; created once.</summary>
	public Lazy<DesignerHostLauncher?> HostLauncher { get; init; } = new(() => null);

	/// <summary>The extension's own test of a document, or null when the designer declares none; created once.</summary>
	public Lazy<DesignerClaimTest?>? ClaimTest { get; init; }

	/// <summary>The XAML dialects the designer's documents are; empty for a designer of no XAML dialect.</summary>
	public IReadOnlyList<string> XamlDialects { get; init; } = Array.Empty<string>();

	/// <summary>The hosts of some dialects, in place of the declared host (<see cref="ForDialect"/>).</summary>
	public IReadOnlyDictionary<string, (DesignerHostRuntime Runtime, string Path, string PoolKey)> DialectHosts { get; init; }
		= new Dictionary<string, (DesignerHostRuntime, string, string)>();

	/// <summary>This designer as it runs a document of <paramref name="dialect"/>: with that dialect's host when it has
	/// one of its own, else unchanged.</summary>
	public ContributedDesignerDescriptor ForDialect(string? dialect)
	{
		if (dialect == null || !DialectHosts.TryGetValue(dialect, out var host))
			return this;
		return new ContributedDesignerDescriptor(Id, Title, AddInDirectory, host.Path, host.Runtime, host.PoolKey, Claim) {
			CreateCodeBehind = CreateCodeBehind,
			HostLauncher = HostLauncher,
			ClaimTest = ClaimTest,
			XamlDialects = XamlDialects,
			FileNamePattern = FileNamePattern,
			ViewType = ViewType,
		};
	}

	/// <summary>The file names the designer is for (the codon's fileNamePattern), or null for any.</summary>
	public string? FileNamePattern { get; init; }

	/// <summary>The extension's own view type, or null for the generic design view.</summary>
	public Type? ViewType { get; init; }

	/// <summary>Creates the design tab beside <paramref name="primary"/>: the extension's own view when it declares one (with
	/// a constructor taking the file and this descriptor, only the file, or the primary view), else the generic design
	/// view.</summary>
	public IViewContent CreateView(IViewContent primary)
	{
		if (ViewType == null)
			return new ContributedDesignerViewContent(primary.PrimaryFile, this);
		if (ViewType.GetConstructor(new[] { typeof(IViewContent) }) != null)
			return (IViewContent)Activator.CreateInstance(ViewType, primary)!;
		if (ViewType.GetConstructor(new[] { typeof(OpenedFile), typeof(ContributedDesignerDescriptor) }) != null)
			return (IViewContent)Activator.CreateInstance(ViewType, primary.PrimaryFile, this)!;
		if (ViewType.GetConstructor(new[] { typeof(OpenedFile) }) != null)
			return (IViewContent)Activator.CreateInstance(ViewType, primary.PrimaryFile)!;
		throw new InvalidOperationException($"Designer {Id}: {ViewType.FullName} has no public constructor taking an OpenedFile or an IViewContent.");
	}

	/// <summary>Whether a file on disk is this designer's, by its name and the claim on its text; the test a dialect
	/// registered from the declaration makes (the registry is handed file names only).</summary>
	public bool MatchesFile(string fileName)
	{
		if (Claim == null || string.IsNullOrEmpty(fileName) || !File.Exists(fileName))
			return false;
		if (FileNamePattern != null && !Regex.IsMatch(fileName, FileNamePattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
			return false;
		try {
			return Claim.Matches(File.ReadAllText(fileName));
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			return false;
		}
	}

	/// <summary>Reads the attributes the manifest generator writes onto a Designer's DisplayBinding codon.</summary>
	public static ContributedDesignerDescriptor FromCodon(Codon codon)
	{
		ArgumentNullException.ThrowIfNull(codon);
		var properties = codon.Properties;
		string hostPath = properties["designerHost"];
		if (string.IsNullOrEmpty(hostPath))
			throw new InvalidOperationException($"Designer codon {codon.Id} names no designerHost.");
		if (!Enum.TryParse(properties["designerRuntime"], out DesignerHostRuntime runtime))
			throw new InvalidOperationException($"Designer codon {codon.Id} has an unknown designerRuntime: {properties["designerRuntime"]}");
		string claim = properties["designerClaim"];
		string poolKey = properties["designerPoolKey"];
		string title = properties["title"];
		string codeBehind = properties["designerCodeBehind"];
		string hostLauncher = properties["designerHostLauncher"];
		string xamlDialects = properties["designerXamlDialects"];
		string dialectHosts = properties["designerDialectHosts"];
		string fileNamePattern = properties["fileNamePattern"];
		string view = properties["designerView"];
		string claimTest = properties["designerClaimTest"];
		var addIn = codon.AddIn;
		return new ContributedDesignerDescriptor(codon.Id,
			string.IsNullOrEmpty(title) ? "Design" : title,
			Path.GetDirectoryName(codon.AddIn.FileName) ?? "",
			hostPath, runtime,
			string.IsNullOrEmpty(poolKey) ? codon.Id : poolKey,
			string.IsNullOrEmpty(claim) ? null : DesignerClaim.Parse(claim)) {
			CreateCodeBehind = string.IsNullOrEmpty(codeBehind) ? () => null : () => addIn.CreateObject(codeBehind) as DesignerCodeBehindProvider
				?? throw new InvalidOperationException($"Designer {codon.Id}: {codeBehind} is not a DesignerCodeBehindProvider."),
			HostLauncher = new(() => string.IsNullOrEmpty(hostLauncher) ? null : addIn.CreateObject(hostLauncher) as DesignerHostLauncher
				?? throw new InvalidOperationException($"Designer {codon.Id}: {hostLauncher} is not a DesignerHostLauncher.")),
			ClaimTest = string.IsNullOrEmpty(claimTest) ? null : new(() => addIn.CreateObject(claimTest) as DesignerClaimTest
				?? throw new InvalidOperationException($"Designer {codon.Id}: {claimTest} is not a DesignerClaimTest.")),
			XamlDialects = string.IsNullOrEmpty(xamlDialects) ? Array.Empty<string>() : xamlDialects.Split(','),
			DialectHosts = ParseDialectHosts(codon.Id, dialectHosts),
			FileNamePattern = string.IsNullOrEmpty(fileNamePattern) ? null : fileNamePattern,
			ViewType = string.IsNullOrEmpty(view) ? null : addIn.FindType(view)
				?? throw new InvalidOperationException($"Designer {codon.Id}: its view {view} was not found in {addIn.Name}."),
		};
	}

	/// <summary>Reads <c>dialect=runtime|path|pool;...</c>, the form the manifest generator writes.</summary>
	static IReadOnlyDictionary<string, (DesignerHostRuntime, string, string)> ParseDialectHosts(string id, string text)
	{
		var hosts = new Dictionary<string, (DesignerHostRuntime, string, string)>(StringComparer.OrdinalIgnoreCase);
		if (string.IsNullOrEmpty(text))
			return hosts;
		foreach (string entry in text.Split(';')) {
			int equals = entry.IndexOf('=');
			string[] parts = equals > 0 ? entry.Substring(equals + 1).Split('|') : Array.Empty<string>();
			if (parts.Length != 3 || !Enum.TryParse(parts[0], out DesignerHostRuntime runtime))
				throw new InvalidOperationException($"Designer {id} has a malformed dialect host: {entry}");
			hosts[entry.Substring(0, equals)] = (runtime, parts[1], parts[2]);
		}
		return hosts;
	}

	/// <summary>The path of the host's .dll, or of its program for a native host. An extension that ships one host build per platform puts each under a folder
	/// named for its runtime identifier beside the declared path (Host/osx-arm64/X.dll for Host/X.dll); the one for
	/// this machine wins over the declared file, see <see cref="HostFile"/>.</summary>
	public string HostDll
	{
		get {
			string name = Runtime == DesignerHostRuntime.Executable && OperatingSystem.IsWindows() ? HostPath + ".exe" : HostPath;
			string declared = Path.GetFullPath(Path.Combine(AddInDirectory, name.Replace('/', Path.DirectorySeparatorChar)));
			return Runtime == DesignerHostRuntime.ProjectRuntime ? declared
				: HostFile(declared, System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier);
		}
	}

	/// <summary>The host in the folder of this very system, else in the one of <see cref="PortableIdentifier"/>, else the declared file.</summary>
	internal static string HostFile(string declared, string runtimeIdentifier)
	{
		foreach (string folder in new[] { runtimeIdentifier, PortableIdentifier(runtimeIdentifier) }) {
			string file = Path.Combine(Path.GetDirectoryName(declared)!, folder, Path.GetFileName(declared));
			if (File.Exists(file))
				return file;
		}
		return declared;
	}

	/// <summary>The identifier that programs are built for. A .NET from the packages of a Linux distribution names the distribution
	/// and its version instead: linux-arm64 for ubuntu.26.04-arm64, linux-musl-x64 for alpine.3.22-x64.</summary>
	internal static string PortableIdentifier(string runtimeIdentifier)
	{
		int dash = runtimeIdentifier.LastIndexOf('-');
		if (dash < 0)
			return runtimeIdentifier;
		string system = runtimeIdentifier.Substring(0, dash);
		string portable = system.StartsWith("win", StringComparison.Ordinal) ? "win"
			: system.StartsWith("osx", StringComparison.Ordinal) ? "osx"
			: system.StartsWith("alpine", StringComparison.Ordinal) || system.Contains("musl", StringComparison.Ordinal) ? "linux-musl"
			: "linux";
		return portable + runtimeIdentifier.Substring(dash);
	}

	/// <summary>
	/// How to start the host for <paramref name="fileName"/>. A project-runtime host needs the project that contains the
	/// file to have been built: its output's runtimeconfig and deps files are the host's runtime graph.
	/// </summary>
	public ContributedDesignerLaunch ResolveLaunch(FileName fileName)
	{
		if (DialectHosts.Count > 0) {
			var forDialect = ForDialect(XamlDialectRegistry.ResolveDialect(fileName));
			if (!ReferenceEquals(forDialect, this))
				return forDialect.ResolveLaunch(fileName);
		}
		if (Runtime != DesignerHostRuntime.ProjectRuntime)
			return new ContributedDesignerLaunch(Id, HostDll, PoolKey, null, null) { Launcher = HostLauncher.Value, IsExecutable = Runtime == DesignerHostRuntime.Executable };
		var project = SD.ProjectService.FindProjectContainingFile(fileName)
			?? throw new InvalidOperationException($"{Path.GetFileName(fileName)} is not in a project of the open solution, so its designer has no project runtime to run on.");
		var output = project.OutputAssemblyFullPath?.ToString();
		if (string.IsNullOrEmpty(output))
			throw new InvalidOperationException($"Project {project.Name} has no output assembly for its designer to run with.");
		string runtimeConfig = CompilableProject.GetFileBesideOutput(output, ".runtimeconfig.json");
		string deps = CompilableProject.GetFileBesideOutput(output, ".deps.json");
		if (!File.Exists(runtimeConfig) || !File.Exists(deps))
			throw new InvalidOperationException($"Build project {project.Name} first: its designer runs with the project's {Path.GetFileName(runtimeConfig)} and {Path.GetFileName(deps)}.");
		return new ContributedDesignerLaunch(Id, HostDll, PoolKey, runtimeConfig, deps) { Launcher = HostLauncher.Value };
	}
}

/// <summary>The design tab of a designer an extension declared.</summary>
public class ContributedDesignerDisplayBinding : ISecondaryDisplayBinding, ICodonConfiguredDisplayBinding
{
	ContributedDesignerDescriptor? descriptor;

	public ContributedDesignerDescriptor? Descriptor => descriptor;

	public void Configure(Codon codon) => descriptor = ContributedDesignerDescriptor.FromCodon(codon);

	/// <summary>A dialect designer with no claim of its own is decided by the dialects' registrations, which usually read
	/// the owning project; a project evaluated after the file opened gets its design tab then. A designer's own test may read it too.</summary>
	public bool ReattachWhenParserServiceIsReady => descriptor is { Claim: null, XamlDialects.Count: > 0 } or { ClaimTest: not null };

	public bool CanAttachTo(IViewContent content)
	{
		if (descriptor == null || content?.PrimaryFile == null)
			return false;
		// One design tab per designer, also when the workbench asks again.
		if (content.SecondaryViewContents.Any(view => view is ContributedDesignerViewContent contributed && contributed.Descriptor.Id == descriptor.Id
			|| descriptor.ViewType != null && descriptor.ViewType.IsInstanceOfType(view)))
			return false;
		if (descriptor.Claim == null && descriptor.ClaimTest == null) {
			// A dialect designer with no claim of its own opens what its dialects' registrations claim.
			return descriptor.XamlDialects.Count == 0
				|| XamlDialectRegistry.ResolveDialect(content.PrimaryFileName) is { } dialect
					&& descriptor.XamlDialects.Contains(dialect, StringComparer.OrdinalIgnoreCase);
		}
		// A view without a text editor has no text to decide on (a claim that accepts malformed text must not take it).
		var text = content.GetService<ITextEditor>()?.Document.Text;
		if (text == null)
			return false;
		try {
			return descriptor.ClaimTest != null ? descriptor.ClaimTest.Value!.Matches(content.PrimaryFileName, text) : descriptor.Claim!.Matches(text);
		} catch (Exception exception) {
			// A claim is data, but the document is the user's: an unexpected failure must not break opening the file.
			AddInLog.Log.Warn($"Designer {descriptor.Id} could not evaluate its claim for {content.PrimaryFileName}", exception);
			return false;
		}
	}

	public IViewContent[] CreateSecondaryViewContent(IViewContent viewContent)
	{
		if (descriptor == null)
			return Array.Empty<IViewContent>();
		return new IViewContent[] { descriptor.CreateView(viewContent) };
	}
}

/// <summary>
/// The design tab of a designer that names a XAML dialect: the workbench routes the dialect's files to it, and no other
/// dialect's files, as it does for the built-in XAML designers.
/// </summary>
public sealed class ContributedXamlDesignerDisplayBinding : ContributedDesignerDisplayBinding, IXamlDialectDisplayBinding
{
	public IEnumerable<string> Dialects => Descriptor?.XamlDialects ?? Array.Empty<string>();

	/// <summary>The IDE detects its own dialects from the project; a claim must not replace that.</summary>
	static bool IsBuiltIn(string dialect)
		=> dialect.Equals(XamlDialectKeys.Wpf, StringComparison.OrdinalIgnoreCase)
			|| dialect.Equals(XamlDialectKeys.WinUI, StringComparison.OrdinalIgnoreCase)
			|| dialect.Equals(XamlDialectKeys.Uno, StringComparison.OrdinalIgnoreCase);

	/// <summary>The class name the manifest generator writes for such a designer.</summary>
	public const string ClassName = "ICSharpCode.SharpDevelop.Designer.Surface.ContributedXamlDesignerDisplayBinding";

	/// <summary>
	/// Registers the dialect of every declared XAML designer that has a claim, so the workbench can route the dialect's
	/// files before any binding is created (bindings are created on first use, and the routing asks every binding). A
	/// dialect the extension registered itself is kept: its test may know more than the claim (the owning project).
	/// </summary>
	public static void RegisterDeclaredDialects()
	{
		var node = AddInTree.GetTreeNode("/SharpDevelop/Workbench/DisplayBindings", false);
		if (node == null) return;
		foreach (Codon codon in node.Codons.Where(c => c.Properties["class"] == ClassName)) {
			ContributedDesignerDescriptor descriptor;
			try {
				descriptor = ContributedDesignerDescriptor.FromCodon(codon);
			} catch (Exception exception) {
				AddInLog.Log.Warn($"Designer {codon.Id}: its declaration could not be read", exception);
				continue;
			}
			if (descriptor.Claim == null)
				continue;
			foreach (string dialect in descriptor.XamlDialects) {
				if (IsBuiltIn(dialect) || XamlDialectRegistry.GetHostAssemblyName(dialect) != null)
					continue;
				var forDialect = descriptor.ForDialect(dialect);
				XamlDialectRegistry.Register(new XamlDialectRegistration(dialect, descriptor.MatchesFile, Path.GetFileName(forDialect.HostPath)));
			}
		}
	}
}
