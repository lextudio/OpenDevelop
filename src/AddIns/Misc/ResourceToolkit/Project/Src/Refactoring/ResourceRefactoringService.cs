using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hornung.ResourceToolkit.Resolver;
using Hornung.ResourceToolkit.ResourceFileContent;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.Search;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;
using TextLocation = ICSharpCode.AvalonEdit.Document.TextLocation;

namespace Hornung.ResourceToolkit.Refactoring
{
    public static class ResourceRefactoringService
    {
        public static List<Reference> FindReferences(string resourceFileName, string key, IProgressMonitor monitor)
        {
            return FindReferences(new SpecificResourceReferenceFinder(resourceFileName, key), monitor, SearchScope.WholeSolution);
        }

        /// <summary>
        /// Finds references to a resource key and shows them in the Search Results pad - the "Find
        /// References" context menu command for resource keys (Commands/ResourceKeyMenuAnchor.cs)
        /// used to call the now-deleted NRefactory-era FindReferencesAndRenameHelper with a hardcoded
        /// null entity instead of this, so clicking it never did anything.
        /// </summary>
        public static void FindReferencesAndShowInSearchPad(string resourceFileName, string key, IProgressMonitor monitor)
        {
            var references = FindReferences(resourceFileName, key, monitor);
            ShowReferencesInSearchPad(references, StringParser.Parse("${res:SharpDevelop.Refactoring.FindReferencesCommand}") + " '" + key + "'");
        }

        public static List<Reference> FindReferences(IResourceReferenceFinder finder, IProgressMonitor monitor, SearchScope scope)
        {
            if (finder == null) {
                throw new ArgumentNullException("finder");
            }

            DateTime startTime = DateTime.UtcNow;
            List<Reference> references = new List<Reference>();

            try {
                RoslynAstCacheService.EnableCache();

                ICollection<string> files = GetPossibleFiles(scope);

                if (monitor != null) {
                    monitor.TaskName = StringParser.Parse("${res:SharpDevelop.Refactoring.FindingReferences}");
                }
                double workDone = 0;
                foreach (string fileName in files) {
                    if (monitor != null)
                        monitor.Progress = workDone / files.Count;
                    workDone += 1;
                    if (monitor != null && monitor.CancellationToken.IsCancellationRequested) {
                        return null;
                    }

                    string fileContent = ResourceResolverService.TryGetFileText(fileName);
                    if (String.IsNullOrEmpty(fileContent)) {
                        continue;
                    }

                    int pos = -1;
                    var found = new HashSet<int>();
                    while ((pos = finder.GetNextPossibleOffset(fileName, fileContent, pos)) >= 0) {
                        ResourceResolveResult rrr = ResourceResolverService.Resolve(fileName, fileContent, pos + 1, null);
                        if (rrr == null || rrr.ResourceFileContent == null || !finder.IsReferenceToResource(rrr)) {
                            continue;
                        }
                        if (rrr.KeySpan is { } span) {
                            if (found.Add(span.Start)) {
                                references.Add(new Reference(fileName, span.Start, span.Length, fileContent.Substring(span.Start, span.Length), rrr));
                            }
                        } else {
                            references.Add(new Reference(fileName, pos, 0, null, rrr));
                        }
                    }
                }

                AddInLog.Log.Info("ResourceToolkit: FindReferences finished in " + (DateTime.UtcNow - startTime).TotalSeconds.ToString(System.Globalization.CultureInfo.CurrentCulture) + "s");

            } finally {
                RoslynAstCacheService.DisableCache();
            }

            return references;
        }

        /// <summary>
        /// Shows resource-key <paramref name="references"/> in the Search Results pad - the same pad
        /// ICSharpCode.SharpDevelop.Editor.Commands.FindReferencesCommand uses for C#/VB symbol
        /// references. Replaces a call to the now-deleted NRefactory-era FindReferencesAndRenameHelper
        /// (previously always passed a hardcoded null entity, so it never actually displayed anything -
        /// see doc/technotes/csharp-roslyn.md).
        /// </summary>
        public static void ShowReferencesInSearchPad(List<Reference> references, string title)
        {
            if (references == null)
                return;

            var matches = references.Select(ToSearchResultMatch).Where(m => m != null).ToArray();
            SearchResultsHost.Current.ShowSearchResults(title, matches);
            SearchResultsHost.Current.BringToFront();
        }

        static SearchResultMatch ToSearchResultMatch(Reference reference)
        {
            string text = ResourceResolverService.TryGetFileText(reference.FileName);
            if (text == null)
                return null;
            if (reference.Offset < 0 || reference.Offset + reference.Length > text.Length)
                return null;

            var document = new ICSharpCode.AvalonEdit.Document.TextDocument(text);
            var start = document.GetLocation(reference.Offset);
            var end = document.GetLocation(reference.Offset + reference.Length);

            return new SearchResultMatch(
                ICSharpCode.Core.FileName.Create(reference.FileName),
                start, end,
                reference.Offset, reference.Length,
                displayText: null, defaultTextColor: null);
        }

        public static List<Reference> FindAllReferences(IProgressMonitor monitor, SearchScope scope)
        {
            return FindReferences(new AnyResourceReferenceFinder(), monitor, scope);
        }

        public static List<Reference> FindReferencesToMissingKeys(IProgressMonitor monitor, SearchScope scope)
        {
            List<Reference> references = FindAllReferences(monitor, scope);
            if (references == null) {
                return null;
            }
            return references.FindAll(IsReferenceToMissingKey);
        }

        public static bool IsReferenceToMissingKey(Reference reference)
        {
            ResourceResolveResult rrr = reference.ResolveResult as ResourceResolveResult;
            if (rrr == null || rrr.Key == null) {
                return false;
            }
            if (rrr.ResourceFileContent == null) {
                return true;
            }
            return !rrr.ResourceFileContent.ContainsKey(rrr.Key);
        }

        public static ICollection<ResourceItem> FindUnusedKeys(IProgressMonitor monitor)
        {
            List<Reference> references = FindAllReferences(monitor, SearchScope.WholeSolution);
            if (references == null) {
                return null;
            }

            List<ResourceItem> unused = new List<ResourceItem>();

            Dictionary<string, List<string>> referencedKeys = new Dictionary<string, List<string>>();
            Dictionary<string, List<string>> referencedPrefixes = new Dictionary<string, List<string>>();
            foreach (Reference reference in references) {
                ResourceResolveResult rrr = (ResourceResolveResult)reference.ResolveResult;
                if (rrr.ResourceFileContent != null) {
                    string fileName = rrr.FileName;
                    if (!referencedKeys.ContainsKey(fileName)) {
                        referencedKeys.Add(fileName, new List<string>());
                        referencedPrefixes.Add(fileName, new List<string>());
                    }
                    if (rrr.Key != null && !referencedKeys[fileName].Contains(rrr.Key)) {
                        referencedKeys[fileName].Add(rrr.Key);
                    } else {
                        ResourcePrefixResolveResult rprr = rrr as ResourcePrefixResolveResult;
                        if (rprr != null && rprr.Prefix != null && !referencedPrefixes[fileName].Contains(rprr.Prefix)) {
                            referencedPrefixes[fileName].Add(rprr.Prefix);
                        }
                    }
                } else {
                    if (monitor != null) monitor.ShowingDialog = true;
                    SD.MessageService.ShowWarning("Found a resource reference that could not be resolved." + Environment.NewLine + (reference.FileName ?? "<null>") + ":" + reference.Offset + Environment.NewLine + "Expression: " + (reference.Expression ?? "<null>"));
                    if (monitor != null) monitor.ShowingDialog = false;
                }
            }

            foreach (string fileName in referencedKeys.Keys) {
                foreach (KeyValuePair<string, object> entry in ResourceFileContentRegistry.GetResourceFileContent(fileName).Data) {
                    if (!referencedKeys[fileName].Contains(entry.Key) &&
                        !referencedPrefixes[fileName].Any(prefix => entry.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) {
                        unused.Add(new ResourceItem(fileName, entry.Key));
                    }
                }
            }

            return unused.AsReadOnly();
        }

        public static void Rename(ResourceResolveResult rrr)
        {
            string newKey = SD.MessageService.ShowInputBox("${res:SharpDevelop.Refactoring.Rename}", "${res:Hornung.ResourceToolkit.RenameResourceText}", rrr.Key);
            if (!String.IsNullOrEmpty(newKey) && !newKey.Equals(rrr.Key)) {
                Rename(rrr, newKey, null);
            }
        }

        public static void Rename(ResourceResolveResult rrr, string newKey, IProgressMonitor monitor)
        {
            if (rrr.ResourceFileContent.ContainsKey(newKey)) {
                if (monitor != null) monitor.ShowingDialog = true;
                SD.MessageService.ShowWarning("${res:Hornung.ResourceToolkit.EditStringResourceDialog.DuplicateKey}");
                if (monitor != null) monitor.ShowingDialog = false;
                return;
            }

            List<Reference> references = FindReferences(rrr.FileName, rrr.Key, monitor);
            if (references == null) {
                return;
            }

            try {
                if (rrr.ResourceFileContent.ContainsKey(rrr.Key)) {
                    rrr.ResourceFileContent.RenameKey(rrr.Key, newKey);
                } else {
                    if (monitor != null) monitor.ShowingDialog = true;
                    SD.MessageService.ShowWarning("${res:Hornung.ResourceToolkit.RenameKeyDefinitionNotFoundWarning}");
                    if (monitor != null) monitor.ShowingDialog = false;
                }
            } catch (Exception ex) {
                if (monitor != null) monitor.ShowingDialog = true;
                SD.MessageService.ShowWarningFormatted("${res:Hornung.ResourceToolkit.ErrorProcessingResourceFile}" + Environment.NewLine + ex.Message, rrr.ResourceFileContent.FileName);
                if (monitor != null) monitor.ShowingDialog = false;
                return;
            }

            RenameReferences(references, newKey);

            foreach (KeyValuePair<string, IResourceFileContent> entry in ResourceFileContentRegistry.GetLocalizedContents(rrr.FileName)) {
                try {
                    if (entry.Value.ContainsKey(rrr.Key)) {
                        entry.Value.RenameKey(rrr.Key, newKey);
                    }
                } catch (Exception ex) {
                    if (monitor != null) monitor.ShowingDialog = true;
                    SD.MessageService.ShowWarningFormatted("${res:Hornung.ResourceToolkit.ErrorProcessingResourceFile}" + Environment.NewLine + ex.Message, entry.Value.FileName);
                    if (monitor != null) monitor.ShowingDialog = false;
                }
            }
        }

        static void RenameReferences(List<Reference> references, string newKey)
        {
            string literal = RoslynAstCacheService.GenerateKeyLiteral(newKey)[1..^1];
            foreach (var file in references.GroupBy(reference => reference.FileName)) {
                string text = ResourceResolverService.TryGetFileText(file.Key);
                if (text == null) {
                    continue;
                }
                foreach (Reference reference in file.OrderByDescending(reference => reference.Offset)) {
                    // Between quotes the key is a C# literal, in a ${res:...} tag it is written as it is.
                    bool isLiteral = reference.Offset > 0 && text[reference.Offset - 1] == '"';
                    text = text.Remove(reference.Offset, reference.Length).Insert(reference.Offset, isLiteral ? literal : newKey);
                }
                EditorFileOperations.OpenAndReplaceText(file.Key, text);
            }
        }

        /// <summary>Changes a resource file, and tells the user when that is not possible.</summary>
        public static bool TryChange(IResourceFileContent content, Action change)
        {
            try {
                change();
                return true;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or InvalidDataException or ArgumentException) {
                SD.MessageService.ShowWarningFormatted("${res:Hornung.ResourceToolkit.ErrorProcessingResourceFile}" + Environment.NewLine + ex.Message, content.FileName);
                return false;
            }
        }

        public static ICollection<string> GetPossibleFiles(SearchScope scope)
        {
            List<string> files = new List<string>();

            switch (scope) {
                case SearchScope.WholeSolution:
                    var s = SD.ProjectService.CurrentSolution;
                    if (s == null) {
                        throw new InvalidOperationException("Cannot search in whole solution when no solution is open.");
                    }
                    AddFilesFromSolution(files, s);
                    break;

                case SearchScope.CurrentProject:
                    IProject p = SD.ProjectService.CurrentProject;
                    if (p == null) {
                        throw new InvalidOperationException("Cannot search in current project when no project is active.");
                    }
                    AddFilesFromProject(files, p);
                    break;

                case SearchScope.CurrentFile:
                    IViewContent vc = SD.Workbench.ActiveViewContent;
                    if (vc == null) {
                        throw new InvalidOperationException("Cannot search in current file when no file is open.");
                    }
                    AddFilesFromViewContent(files, vc);
                    break;

                case SearchScope.OpenFiles:
                    foreach (IViewContent v in SD.Workbench.ViewContentCollection) {
                        AddFilesFromViewContent(files, v);
                    }
                    break;

                default:
                    throw new ArgumentOutOfRangeException("scope", "The scope parameter is not set to one of the SearchScope values.");
            }

            return files.AsReadOnly();
        }

        static void AddFilesFromSolution(IList<string> files, ISolution s)
        {
            foreach (IProject project in s.Projects) {
                AddFilesFromProject(files, project);
            }
        }

        static void AddFilesFromProject(IList<string> files, IProject p)
        {
            foreach (ProjectItem pi in p.Items) {
                if (pi is FileProjectItem) {
                    string name = pi.FileName;
                    if (IsPossibleFile(name)) {
                        files.Add(name);
                        ProjectFileDictionaryService.AddFile(name, p);
                    }
                }
            }
        }

        static void AddFilesFromViewContent(IList<string> files, IViewContent vc)
        {
            files.AddRange(vc.Files
                           .Select(f => f.FileName.ToString())
                           .Where(name => name != null && IsPossibleFile(name))
                          );
        }

        public static bool IsPossibleFile(string name)
        {
            return ResourceResolverService.Resolvers.Any(resolver => resolver.SupportsFile(name));
        }
    }

    public enum SearchScope
    {
        WholeSolution,
        CurrentProject,
        CurrentFile,
        OpenFiles
    }

    public class Reference
    {
        public string FileName { get; set; }
        public int Offset { get; set; }
        public int Length { get; set; }
        public string Expression { get; set; }
        public object ResolveResult { get; set; }

        public Reference(string fileName, int offset, int length, string expression, object resolveResult)
        {
            FileName = fileName;
            Offset = offset;
            Length = length;
            Expression = expression;
            ResolveResult = resolveResult;
        }
    }
}
