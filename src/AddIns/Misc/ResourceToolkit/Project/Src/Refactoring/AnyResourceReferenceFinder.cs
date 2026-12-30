using System;
using Hornung.ResourceToolkit.Resolver;

namespace Hornung.ResourceToolkit.Refactoring
{
    public class AnyResourceReferenceFinder : IResourceReferenceFinder
    {
        public int GetNextPossibleOffset(string fileName, string fileContent, int previousOffset)
        {
            // A key is a string literal of the code or part of a ${res:...} tag.
            int literal = fileContent.IndexOf('"', previousOffset + 1);
            int tag = fileContent.IndexOf(ICSharpCodeCoreResourceResolver.ResourceReferenceToken, previousOffset + 1, StringComparison.Ordinal);
            return literal < 0 || tag >= 0 && tag < literal ? tag : literal;
        }

        public bool IsReferenceToResource(ResourceResolveResult result)
        {
            return result != null && result.ResourceFileContent != null;
        }
    }
}
