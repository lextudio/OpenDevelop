using System;
using Hornung.ResourceToolkit.Resolver;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;

namespace Hornung.ResourceToolkit.Gui
{
    /// <summary>The unused resource keys view's filter that hides the keys of ICSharpCode.Core's host resources.</summary>
    public sealed class HideHostResourcesFilter : IFilter<ResourceItem>
    {
        string icSharpCodeCoreHostResourceFileName;

        public bool IsActive { get; private set; }

        /// <summary>Turns the filter on or off in <paramref name="host"/>.</summary>
        public void Toggle(IFilterHost<ResourceItem> host)
        {
            IsActive = !IsActive;
            if (IsActive) {
                this.icSharpCodeCoreHostResourceFileName = ICSharpCodeCoreResourceResolver.GetICSharpCodeCoreHostResourceSet(null).FileName;
                host.RegisterFilter(this);
            } else {
                host.UnregisterFilter(this);
            }
        }

        public bool IsMatch(ResourceItem item)
        {
            return !FileUtility.IsEqualFileName(item.FileName, this.icSharpCodeCoreHostResourceFileName);
        }
    }
}
