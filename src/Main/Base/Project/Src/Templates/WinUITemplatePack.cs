#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace ICSharpCode.SharpDevelop.Templates
{
    /// <summary>
    /// The official WinUI 3 project templates are a NuGet template pack, not part of the .NET SDK, so a machine has none until
    /// the pack is installed. <c>winapp new</c> only wraps <c>dotnet new</c> and this same pack; New Project already runs on the
    /// template engine, so installing the pack is all the IDE needs.
    /// </summary>
    public static class WinUITemplatePack
    {
        public const string PackageId = "Microsoft.WindowsAppSDK.WinUI.CSharp.Templates";

        /// <summary>
        /// Every published version of the pack is a prerelease (0.0.8-alpha at the time of writing), and the engine installs
        /// only stable versions of a package it is given without one, so the version is named. Raise it when a newer one ships.
        /// </summary>
        public const string PackageVersion = "0.0.8-alpha";

        /// <summary>True when one of the templates is a WinUI one, by its name, identity, short name or a category segment.</summary>
        public static bool IsInstalled(IEnumerable<TemplateSummary> templates) => templates.Any(IsWinUI);

        public static bool IsWinUI(TemplateSummary template)
        {
            if (Contains(template.Name) || Contains(template.Identity) || Contains(template.ShortName))
                return true;
            return template.Categories.Any(category => category.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries)
                .Any(segment => segment.Equals("WinUI", StringComparison.OrdinalIgnoreCase)));
        }

        static bool Contains(string? text) => text?.IndexOf("WinUI", StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
