using System;
using System.Collections.Generic;
using System.IO;
using Hornung.ResourceToolkit.ResourceFileContent;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Project;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Hornung.ResourceToolkit.Resolver
{
    public class RoslynResourceResolver : AbstractResourceResolver
    {
        static List<IRoslynResourceResolver> resolvers;

        public static IEnumerable<IRoslynResourceResolver> Resolvers {
            get {
                if (resolvers == null) {
                    resolvers = new List<IRoslynResourceResolver> { new BclNRefactoryResourceResolver(), new ICSharpCodeCoreNRefactoryResourceResolver() };
                }
                return resolvers;
            }
        }

        public static void SetResourceResolversListUnitTestOnly(IEnumerable<IRoslynResourceResolver> resolversToSet)
        {
            resolvers = new List<IRoslynResourceResolver>(resolversToSet);
        }

        public RoslynResourceResolver() : base()
        {
        }

        public override bool SupportsFile(string fileName)
        {
            string ext = Path.GetExtension(fileName);
            return ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".vb", StringComparison.OrdinalIgnoreCase);
        }

        public override IEnumerable<string> GetPossiblePatternsForFile(string fileName)
        {
            if (this.SupportsFile(fileName)) {
                List<string> patterns = new List<string>();
                foreach (IRoslynResourceResolver resolver in Resolvers) {
                    foreach (string pattern in resolver.GetPossiblePatternsForFile(fileName)) {
                        if (!patterns.Contains(pattern)) {
                            patterns.Add(pattern);
                        }
                    }
                }
                return patterns;
            }
            return new string[0];
        }

        public override ResourceResolveResult Resolve(string fileName, string text, int offset, char? charTyped)
        {
            if (!fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) {
                return null;
            }

            if (string.IsNullOrEmpty(text)) {
                return null;
            }

            SyntaxTree tree;
            try {
                tree = RoslynAstCacheService.GetSyntaxTree(fileName, text);
            } catch {
                return null;
            }
            if (tree == null) return null;

            var root = tree.GetRoot();
            // The character just typed is before the offset, and its token may end there.
            var token = root.FindToken(charTyped != null && offset > 0 ? offset - 1 : offset);
            var node = token.Parent;

            if (node == null) return null;

            // A resolver may know the key but not its file: another one can then be more specific.
            ResourceResolveResult first = null;
            foreach (IRoslynResourceResolver resolver in Resolvers) {
                var result = resolver.Resolve(node, null, fileName, text, charTyped);
                if (result?.ResourceFileContent != null) {
                    return result;
                }
                first ??= result;
            }

            return first;
        }

        /// <summary>The place of the key in the file, without the quotes around it.</summary>
        internal static TextSpan GetKeySpan(LiteralExpressionSyntax literal)
        {
            string text = literal.Token.Text;
            int start = text.IndexOf('"') + 1;
            int length = text.LastIndexOf('"') - start;
            return length < 0 ? new TextSpan(literal.SpanStart + start, 0) : new TextSpan(literal.SpanStart + start, length);
        }

        public static ResourceSetReference GetResourceSetReference(string sourceFileName, string resourceName)
        {
            if (resourceName == null) {
                throw new ArgumentNullException("resourceName");
            }

            IProject p = ProjectFileDictionaryService.GetProjectForFile(sourceFileName);

            if (p != null) {
                string fileName;
                if ((fileName = TryGetResourceFileNameFromProjectDirect(resourceName, p)) != null) {
                    return new ResourceSetReference(resourceName, fileName);
                }
            }

            if (!String.IsNullOrEmpty(sourceFileName)) {
                string directory = Path.GetDirectoryName(sourceFileName);
                string resourcePart = resourceName;
                string fileName;

                // The added extension is the one that is replaced: a name of a resource set has dots itself.
                while (true) {
                    if ((fileName = FindResourceFileName(Path.Combine(directory, resourcePart.Replace('.', Path.DirectorySeparatorChar)) + ".resx")) != null) {
                        return new ResourceSetReference(resourceName, fileName);
                    }
                    if ((fileName = FindResourceFileName(Path.Combine(directory, resourcePart) + ".resx")) != null) {
                        return new ResourceSetReference(resourceName, fileName);
                    }

                    if (resourcePart.Contains(".")) {
                        resourcePart = resourcePart.Substring(resourcePart.IndexOf('.') + 1);
                    } else {
                        break;
                    }
                }
            }

            return new ResourceSetReference(resourceName, null);
        }

        static string TryGetResourceFileNameFromProjectDirect(string resourceName, IProject p)
        {
            if (!resourceName.StartsWith(p.RootNamespace + ".", StringComparison.OrdinalIgnoreCase)) {
                return null;
            }

            resourceName = resourceName.Substring(p.RootNamespace.Length + 1);

            foreach (ProjectItem item in p.Items) {
                FileProjectItem fpi = item as FileProjectItem;
                if (fpi == null) continue;

                string virtualName = fpi.VirtualName;
                if (String.IsNullOrEmpty(virtualName)) continue;

                int lastDotIndex = virtualName.LastIndexOf('.');
                if (lastDotIndex == -1) continue;

                if (virtualName.Substring(0, lastDotIndex).Replace('\\', '.').Replace('/', '.').Equals(resourceName, StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(fpi.FileName) &&
                    ResourceFileContentRegistry.GetResourceFileContentFactory(fpi.FileName) != null) {
                    return fpi.FileName;
                }
            }

            return null;
        }
    }
}
