using System;
using Hornung.ResourceToolkit.Resolver;

namespace Hornung.ResourceToolkit.Refactoring
{
    public interface IResourceReferenceFinder
    {
        /// <summary>The first place after <paramref name="previousOffset"/> that can be a reference, or -1.</summary>
        int GetNextPossibleOffset(string fileName, string fileContent, int previousOffset);
        bool IsReferenceToResource(ResourceResolveResult result);
    }
}
