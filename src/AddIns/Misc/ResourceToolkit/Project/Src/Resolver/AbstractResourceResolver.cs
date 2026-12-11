using System;
using System.Collections.Generic;
using System.IO;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;

namespace Hornung.ResourceToolkit.Resolver
{
    public abstract class AbstractResourceResolver : IResourceResolver
    {
        public abstract ResourceResolveResult Resolve(string fileName, string text, int offset, char? charTyped);

        public abstract bool SupportsFile(string fileName);

        public abstract IEnumerable<string> GetPossiblePatternsForFile(string fileName);

        protected static string FindResourceFileName(string fileName)
        {
            string f;
            if (File.Exists(f = Path.ChangeExtension(fileName, ".resources"))) {
                return f;
            }
            if (File.Exists(f = Path.ChangeExtension(fileName, ".resx"))) {
                return f;
            }
            return null;
        }

        protected AbstractResourceResolver()
        {
        }
    }
}
