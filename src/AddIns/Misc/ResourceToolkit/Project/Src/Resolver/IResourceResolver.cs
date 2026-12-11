using System;
using System.Collections.Generic;
using ICSharpCode.SharpDevelop.Editor;

namespace Hornung.ResourceToolkit.Resolver
{
    public interface IResourceResolver
    {
        /// <summary>The resource key at <paramref name="offset"/>; after typing <paramref name="charTyped"/> there, also a key not yet named.</summary>
        ResourceResolveResult Resolve(string fileName, string text, int offset, char? charTyped);
        bool SupportsFile(string fileName);
        IEnumerable<string> GetPossiblePatternsForFile(string fileName);
    }
}
