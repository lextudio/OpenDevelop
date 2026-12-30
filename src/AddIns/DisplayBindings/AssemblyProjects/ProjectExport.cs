#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using ICSharpCode.BamlDecompiler;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.DebugInfo;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.Solution;
using ICSharpCode.Decompiler.TypeSystem;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>A project is not written into a folder that has something in it.</summary>
	public sealed class FolderNotEmptyException(string folder) : IOException(folder + " is not empty.")
	{
		public string Folder { get; } = folder;
	}

	/// <summary>
	/// An assembly as a C# project in a folder the user chose: the source files, the resources and a project file. Unlike what
	/// <see cref="DecompiledAssembly"/> writes into the cache, it is meant to be built, changed and kept.
	/// </summary>
	public static class ProjectExport
	{
		/// <param name="ProjectFile">The project file that was written.</param>
		/// <param name="Errors">What could not be decompiled or written; the message stands in the file in its place.</param>
		/// <param name="Id">What a solution file says about the project.</param>
		public sealed record Result(string ProjectFile, IReadOnlyList<string> Errors, ProjectId Id);

		/// <summary>
		/// The project file for an assembly of this name in <paramref name="parentFolder"/>, in a folder of its own. The name is whatever its author
		/// or a package says, so it is not trusted: ".." must not lead out of the chosen folder.
		/// </summary>
		public static string ProjectFileFor(string parentFolder, string assemblyName)
			=> Path.Combine(parentFolder, WholeProjectDecompiler.CleanUpDirectoryName(assemblyName), WholeProjectDecompiler.CleanUpFileName(assemblyName, ".csproj"));

		/// <summary>
		/// Writes the project, with the <paramref name="header"/> in every C# file and the project file. It never writes into a folder with something in it, or through a link: throws a <see cref="FolderNotEmptyException"/> or another <see cref="IOException"/> then. When it
		/// is canceled or fails, what it has written is removed.
		/// </summary>
		public static Task<Result> SaveAsync(string assemblyFile, string parentFolder, DecompilerSettings settings, IReadOnlyList<string> header, IProgress<DecompilationProgress>? progress, CancellationToken cancellationToken, string? pdbFile = null) => Task.Run(() => {
			using var module = ModuleFile.Open(assemblyFile);
			string projectFile = ProjectFileFor(Path.GetFullPath(parentFolder), module.Name);
			string folder = Path.GetDirectoryName(projectFile)!;
			SafePaths.DemandInside(parentFolder, projectFile);
			if (File.Exists(folder) || Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
				throw new FolderNotEmptyException(folder);
			bool existed = Directory.Exists(folder), done = false;
			Directory.CreateDirectory(folder);
			try {
				string? targetFramework = TargetFrameworks.Selected(assemblyFile);
				var standardFolders = StandardReferences.Folders(assemblyFile, module, targetFramework);
				var resolver = ModuleFile.ResolverForCode(assemblyFile, module, targetFramework, standardFolders);
				// A copy: what this target framework cannot compile is switched off for this export only.
				settings = settings.Clone();
				var decompiler = new ProjectDecompiler(module, targetFramework ?? module.DetectTargetFrameworkId(), settings, resolver, settings.UseDebugSymbols ? AssemblySymbols.Load(module, pdbFile) : null, header, cancellationToken) {
					MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
					ProgressIndicator = progress,
				};
				ProjectId id;
				using (var writer = new StreamWriter(projectFile))
					id = decompiler.DecompileProject(module, folder, writer, cancellationToken);
				cancellationToken.ThrowIfCancellationRequested();
				var project = XElement.Load(projectFile);
				ProjectReferences.Repair(project, folder, module, assemblyFile, standardFolders);
				File.WriteAllText(projectFile, FileHeader.AsXml(header) + Environment.NewLine + project + Environment.NewLine);
				done = true;
				return new Result(projectFile, decompiler.Errors.Select(error => error.Message).ToArray(), id);
			} finally {
				if (!done) {
					// The folder was empty or not there: everything in it is ours.
					Directory.Delete(folder, recursive: true);
					if (existed)
						Directory.CreateDirectory(folder);
				}
			}
		}, cancellationToken);

		sealed class ProjectDecompiler(MetadataFile module, string frameworkId, DecompilerSettings settings, UniversalAssemblyResolver resolver, IDebugInfoProvider? debugInfo, IReadOnlyList<string> header, CancellationToken cancellationToken)
			: WholeProjectDecompiler(settings, resolver, projectWriter: null, assemblyReferenceClassifier: resolver, debugInfoProvider: debugInfo)
		{
			protected override CSharpDecompiler CreateDecompiler(DecompilerTypeSystem ts)
			{
				// [^1] and [1..] need System.Index and System.Range, which netstandard2.0 and .NET Framework do not have.
				if (!HasRanges(frameworkId) && ts.MainModule.GetTypeDefinition(new TopLevelTypeName("System", "Index")) == null)
					Settings.Ranges = false;
				var decompiler = base.CreateDecompiler(ts);
				decompiler.AstTransforms.Add(new RemoveCompilerAttributes());
				decompiler.AstTransforms.Add(new AddHeader(header));
				return decompiler;
			}

			static bool HasRanges(string frameworkId)
			{
				if (string.IsNullOrEmpty(frameworkId))
					return true;
				var name = new FrameworkName(frameworkId);
				return name.Identifier switch {
					".NETStandard" => name.Version >= new Version(2, 1),
					".NETCoreApp" => name.Version.Major >= 3,
					".NETFramework" => false,
					_ => true
				};
			}

			BamlDecompilerTypeSystem? bamlTypeSystem;

			/// <summary>BAML as XAML: ILSpy's BamlAwareWholeProjectDecompiler (ilspycmd). An error costs the one file and is one of the project's errors.</summary>
			protected override IEnumerable<ProjectItemInfo> WriteResourceToFile(string fileName, string resourceName, Stream entryStream)
			{
				if (!fileName.EndsWith(".baml", StringComparison.OrdinalIgnoreCase))
					return base.WriteResourceToFile(fileName, resourceName, entryStream);
				bamlTypeSystem ??= new BamlDecompilerTypeSystem(module, WpfReferences.Behind(resolver, frameworkId));
				var result = new XamlDecompiler(bamlTypeSystem, new BamlDecompilerSettings { ThrowOnAssemblyResolveErrors = Settings.ThrowOnAssemblyResolveErrors }) {
					CancellationToken = cancellationToken
				}.Decompile(entryStream);
				var type = result.TypeName is { } name ? bamlTypeSystem.MainModule.GetTypeDefinition(name.TopLevelTypeName) : null;
				// Next to where the type's own C# file goes, so that the code-behind can be named after the document and land beside it.
				string xamlFile = type != null ? GetProjectFileNameForType(type.Namespace, type.Name, ".xaml") : Path.ChangeExtension(fileName, ".xaml");
				string fullPath = Path.Combine(TargetDirectory, xamlFile);
				Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
				result.Xaml.Save(fullPath);
				var item = new ProjectItemInfo(IsApplicationDefinition(type, module) ? "ApplicationDefinition" : "Page", xamlFile)
					.With("Generator", "MSBuild:Compile")
					.With("SubType", "Designer");
				if (type != null) {
					var partialType = new PartialTypeInfo(type) { CompanionFileName = xamlFile };
					foreach (var member in result.GeneratedMembers)
						partialType.AddDeclaredMember(member);
					item.PartialTypes = [partialType];
				}
				return [item];
			}
		}

		/// <summary>The attributes the compiler writes for itself and does not let source code name.</summary>
		sealed class RemoveCompilerAttributes : IAstTransform
		{
			public void Run(AstNode rootNode, TransformContext context)
			{
				foreach (var section in rootNode.Descendants.OfType<AttributeSection>().ToList()) {
					foreach (var attribute in section.Attributes.ToList()) {
						if (attribute.Type is SimpleType { Identifier: "NullablePublicOnly" or "NullablePublicOnlyAttribute" })
							attribute.Remove();
					}
					if (!section.Attributes.Any())
						section.Remove();
				}
			}
		}

		sealed class AddHeader(IReadOnlyList<string> header) : IAstTransform
		{
			public void Run(AstNode rootNode, TransformContext context) => FileHeader.AddTo(rootNode, header);
		}
	}
}
