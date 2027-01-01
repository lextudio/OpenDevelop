#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ICSharpCode.SharpDevelop.Templates
{
    /// <summary>End-user-facing definition of an option exposed by a dotnet template.</summary>
    public sealed record TemplateParameterSummary(
        string Name,
        string DisplayName,
        string? Description,
        string DataType,
        string? DefaultValue,
        bool IsName,
        IReadOnlyDictionary<string, string>? Choices = null)
    {
        /// <summary>The template itself has another <see cref="DefaultValue"/>, so this one has to be passed to it.</summary>
        public bool ReplacesDefault { get; init; }

        /// <summary>
        /// Stores <paramref name="value"/> in the parameters passed to the template only when it differs from the default.
        /// A template tells "not given" from "given": the web templates pick free ports only when no port is given, and an
        /// empty one became port 0, with which the project cannot start.
        /// </summary>
        public void Store(IDictionary<string, string?> parameters, string? value)
        {
            if (!ReplacesDefault && IsDefault(value))
                parameters.Remove(Name);
            else
                parameters[Name] = value;
        }

        bool IsDefault(string? value)
        {
            if (string.Equals(value ?? "", DefaultValue ?? "", StringComparison.Ordinal))
                return true;
            if (DataType.Equals("bool", StringComparison.OrdinalIgnoreCase) || DataType.Equals("boolean", StringComparison.OrdinalIgnoreCase))
                return (bool.TryParse(value, out var given) && given) == (bool.TryParse(DefaultValue, out var byDefault) && byDefault);
            // An emptied box is a value for text only.
            return string.IsNullOrWhiteSpace(value)
                && !DataType.Equals("string", StringComparison.OrdinalIgnoreCase) && !DataType.Equals("text", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>An entry of the language list: one language, or one language for one .NET version.</summary>
    public sealed record TemplateLanguageChoice(TemplateSummary Template, string DisplayName)
    {
        /// <summary>
        /// The choices for the variants of one template, the default first: C#, for the .NET version new projects target.
        /// Each installed SDK version brings its own variant, so a language that occurs more than once names the version.
        /// </summary>
        public static IReadOnlyList<TemplateLanguageChoice> Create(IEnumerable<TemplateSummary> variants)
        {
            var ordered = variants
                .OrderBy(t => string.Equals(t.Language, "C#", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(t => t.Language, StringComparer.OrdinalIgnoreCase)
                .ThenBy(t => t.DotNetVersion == TemplateDiscoveryService.DefaultProjectTemplateSdkMajor ? 0 : 1)
                .ThenByDescending(t => t.DotNetVersion ?? 0)
                .ToArray();
            var repeated = ordered.GroupBy(t => t.Language ?? "", StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return ordered.Select(t => new TemplateLanguageChoice(t,
                repeated.Contains(t.Language ?? "") && t.DotNetVersion is int version
                    ? $"{t.Language} (.NET {version})".TrimStart() : t.Language ?? "")).ToArray();
        }
    }

    /// <summary>The order of the entries of New Project's template list, and the one to start with.</summary>
    public static class TemplateListOrder
    {
        /// <summary>
        /// The variants of each template, the default first; the templates by <see cref="TemplateSummary.SearchRank"/>, <paramref name="recentRank"/>
        /// and name. Outside Windows those whose program runs only there come last, however well they fit.
        /// </summary>
        public static IReadOnlyList<IReadOnlyList<TemplateLanguageChoice>> Create(IEnumerable<TemplateSummary> templates, string? query, bool onWindows,
            Func<IReadOnlyList<TemplateLanguageChoice>, int>? recentRank = null) =>
            templates.GroupBy(t => string.IsNullOrWhiteSpace(t.GroupIdentity) ? t.Identity : t.GroupIdentity, StringComparer.OrdinalIgnoreCase)
                .Select(TemplateLanguageChoice.Create)
                .OrderBy(choice => SystemRank(choice, onWindows))
                .ThenBy(choice => choice[0].Template.SearchRank(query))
                .ThenBy(choice => recentRank?.Invoke(choice) ?? 0)
                .ThenBy(choice => SortName(choice[0].Template.Name), StringComparer.OrdinalIgnoreCase)
                .ToArray();

        /// <summary>
        /// The entry selected at first: the template used last where nothing fits better, else the best match, or a console application
        /// without a search. -1 for an empty list.
        /// </summary>
        public static int Preselect(IReadOnlyList<IReadOnlyList<TemplateLanguageChoice>> ordered, string? query, bool onWindows, string? lastTemplate)
        {
            for (var i = 0; i < ordered.Count; i++) {
                if (ordered[i].Any(variant => string.Equals(variant.Template.Identity, lastTemplate, StringComparison.OrdinalIgnoreCase))) {
                    if (SystemRank(ordered[i], onWindows) == SystemRank(ordered[0], onWindows)
                        && ordered[i][0].Template.SearchRank(query) == ordered[0][0].Template.SearchRank(query))
                        return i;
                    break;
                }
            }
            if (string.IsNullOrEmpty(query)) {
                for (var i = 0; i < ordered.Count; i++) {
                    if (string.Equals(ordered[i][0].Template.ShortName, "console", StringComparison.OrdinalIgnoreCase))
                        return i;
                }
            }
            return ordered.Count > 0 ? 0 : -1;
        }

        static int SystemRank(IReadOnlyList<TemplateLanguageChoice> choice, bool onWindows) =>
            !onWindows && choice[0].Template.IsForWindowsOnly ? 1 : 0;

        // ".NET MAUI App" files under M, beside the other MAUI templates, not above everything.
        static string SortName(string name) =>
            name.StartsWith(".NET ", StringComparison.OrdinalIgnoreCase) ? name.Substring(5) : name;
    }

    /// <summary>The titles of the entries of the template list.</summary>
    public static class TemplateListNames
    {
        /// <summary>
        /// The name of each template, followed by its short name where several share the name: different SDKs and packages
        /// install templates of the same name ("Worker Service" is both worker and worker2).
        /// </summary>
        public static IReadOnlyList<string> Create(IReadOnlyCollection<TemplateSummary> templates)
        {
            var shared = templates.GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return templates.Select(t => shared.Contains(t.Name) && !string.IsNullOrWhiteSpace(t.ShortName)
                ? $"{t.Name} ({t.ShortName})" : t.Name).ToArray();
        }
    }

    /// <summary>
    /// Presentation-shaped template listing entry — decoupled from
    /// <c>Microsoft.TemplateEngine.Abstractions.ITemplateInfo</c> the same way
    /// <c>NuGetSearchResult</c> decouples from <c>NuGet.Protocol</c>'s search metadata
    /// (externals/OpenDevelop/doc/technotes/nuget-manager.md), so listing/filtering logic is testable without a real
    /// installed template package.
    /// </summary>
    public sealed record TemplateSummary(
        string Identity,
        string ShortName,
        string Name,
        string? Description,
        IReadOnlyDictionary<string, string> Tags,
        string? GroupIdentity = null,
        IReadOnlyList<string>? Classifications = null,
        IReadOnlyList<TemplateParameterSummary>? Parameters = null)
    {
        /// <summary>The name the template proposes, such as Class1; null when it has none.</summary>
        public string? DefaultName { get; init; }

        /// <summary>
        /// A name for a new item that no file of its folder has: Class1, Class2 and so on, Index, Index1. A whole file name, such as global.json, stays:
        /// the template makes that file whatever it is called.
        /// </summary>
        /// <param name="existingFiles">The files in the folder, with or without their path.</param>
        public string ProposeItemName(IEnumerable<string> existingFiles)
        {
            var name = string.IsNullOrWhiteSpace(DefaultName) ? "File1" : DefaultName.Trim();
            if (name.Contains('.'))
                return name;
            // Counter1.razor.css belongs to Counter1 too.
            var taken = existingFiles.Select(file => Path.GetFileName(file).Split('.')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!taken.Contains(name))
                return name;
            var stem = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            return Enumerable.Range(1, int.MaxValue).Select(number => stem + number).First(candidate => !taken.Contains(candidate));
        }

        /// <summary>
        /// The templates for new files of a project: those of its language, those without a language, then the others, each by name.
        /// </summary>
        /// <param name="language">The language of the project; null for a file that belongs to none, where only the name counts.</param>
        /// <param name="isSet">
        /// Whether the project sets a property to true. The templates that require one, such as a WPF window, come first where it is set and
        /// fits their language, and are left out elsewhere.
        /// </param>
        public static IEnumerable<TemplateSummary> OrderItemsFor(string? language, IEnumerable<TemplateSummary> templates, Func<string, bool>? isSet = null)
        {
            var set = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            bool IsSet(string property) => set.TryGetValue(property, out var known) ? known : set[property] = isSet?.Invoke(property) == true;
            return templates.Where(t => t.RequiredProperty is not { } property || (t.Language is null || t.IsFor(language)) && IsSet(property))
                .OrderBy(t => t.RequiredProperty is null ? 1 : 0)
                .ThenBy(t => string.IsNullOrEmpty(language) || t.IsFor(language) ? 0 : t.Language is null ? 1 : 2)
                .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase);
        }

        internal const string RequiresTag = "requires";
        internal const string OpensTag = "opens";

        /// <summary>The property that a project has to set to true for this template, such as UseWPF; null when it fits every project.</summary>
        public string? RequiredProperty => Tags.TryGetValue(RequiresTag, out var property) ? property : null;

        /// <summary>
        /// Whether the new project is opened as a folder, by the tag "opens": "folder". It is for projects that are no part of a solution, such as
        /// a Lazarus project: no solution is made for them.
        /// </summary>
        public bool OpensFolder => Tags.TryGetValue(OpensTag, out var what) && what.Equals("folder", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// How well the template fits a search: 0 when its name or short name was typed, 1 when they contain the text,
        /// 2 when only its description or tags do, -1 when nothing does.
        /// </summary>
        public int SearchRank(string? query)
        {
            if (string.IsNullOrEmpty(query))
                return 0;
            bool Is(string? value) => string.Equals(value, query, StringComparison.OrdinalIgnoreCase);
            bool Has(string? value) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
            if (Is(Name) || Is(ShortName))
                return 0;
            if (Has(Name) || Has(ShortName))
                return 1;
            return Has(Description) || Tags.Any(tag => Has(tag.Key) || Has(tag.Value)) ? 2 : -1;
        }

        /// <summary>
        /// Whether the project is for Windows only: Microsoft's WPF and Windows Forms, their applications, libraries and controls. The SDK has
        /// their templates on every system, and they say it nowhere; their identities, Microsoft.Common.WPF.CSharp.10.0, are fixed.
        /// </summary>
        public bool IsForWindowsOnly => IsOf("Microsoft.Common.WPF") || IsOf("Microsoft.Common.WinForms");

        /// <summary>The group of the OpenAvalon application that runs everywhere, for a template that is for Windows only.</summary>
        public string? PortableGroupIdentity => IsOf("Microsoft.Common.WPF") ? "OpenAvalon.Templates.Wpf"
            : IsOf("Microsoft.Common.WinForms") ? "OpenAvalon.Templates.WinForms" : null;

        /// <summary>
        /// Writes EnableWindowsTargeting into a new project file, without which the SDK builds a project for Windows on Windows only
        /// (NETSDK1100). The rest of the file stays as its template wrote it. False if there is no place for it.
        /// </summary>
        public static bool EnableWindowsTargeting(string projectFile)
        {
            var bytes = File.ReadAllBytes(projectFile);
            var text = File.ReadAllText(projectFile);
            if (text.Contains("<EnableWindowsTargeting>", StringComparison.OrdinalIgnoreCase))
                return true;
            // After the last property of the first group
            var last = Regex.Match(text, @"(\r?\n[ \t]*)<[^\r\n]+>(?=[ \t]*\r?\n[ \t]*</PropertyGroup>)");
            if (!last.Success)
                return false;
            File.WriteAllText(projectFile, text.Insert(last.Index + last.Length, last.Groups[1].Value + "<EnableWindowsTargeting>true</EnableWindowsTargeting>"),
                new UTF8Encoding(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)));
            return true;
        }

        bool IsOf(string family) => Identity.StartsWith(family + ".", StringComparison.OrdinalIgnoreCase);

        /// <summary>Whether the template names this language.</summary>
        public bool IsFor(string? language) => language is not null && string.Equals(Language, language, StringComparison.OrdinalIgnoreCase);

        /// <summary>Language supplied by the template engine, shown when template names collide.</summary>
        public string? Language => Tags.TryGetValue("language", out var language) ? language : null;

        /// <summary>The .NET version an SDK template is for, such as 10, from its default framework or its identity.</summary>
        public int? DotNetVersion
        {
            get
            {
                var framework = TemplateParameters.FirstOrDefault(p => p.Name.Equals("Framework", StringComparison.OrdinalIgnoreCase))?.DefaultValue;
                var match = Regex.Match(framework ?? "", @"^net(\d+)\.\d+");
                if (!match.Success)
                    match = Regex.Match(Identity, @"\.(\d+)\.0$");
                return match.Success && int.TryParse(match.Groups[1].Value, out var major) ? major : null;
            }
        }

        /// <summary>
        /// This item for files in the given namespace. The items of ASP.NET Core ask for it in an option instead of taking it from the
        /// project, and wrote their placeholder MyApp.Namespace.
        /// </summary>
        internal TemplateSummary WithNamespace(string? itemNamespace) =>
            string.IsNullOrEmpty(itemNamespace) || !string.Equals(Tags.GetValueOrDefault("type"), "item", StringComparison.OrdinalIgnoreCase)
                ? this
                : this with { Parameters = TemplateParameters.Select(parameter => parameter.Name.Equals("namespace", StringComparison.OrdinalIgnoreCase)
                    ? parameter with { DefaultValue = itemNamespace, ReplacesDefault = true } : parameter).ToArray() };

        /// <summary>
        /// The template with a target framework to start with that the SDK can run: a template of a package names a fixed one, such as
        /// net10.0, and without that runtime its project is built but does not start. The newest choice that runs takes its place.
        /// </summary>
        internal TemplateSummary WithRunnableFramework(IReadOnlySet<int> runtimeMajors)
        {
            static int? Major(string? framework) => Regex.Match(framework ?? "", @"^net(\d+)\.0$") is { Success: true } match
                && int.TryParse(match.Groups[1].Value, out var major) ? major : null;

            var option = TemplateParameters.FirstOrDefault(p => p.Name.Equals("Framework", StringComparison.OrdinalIgnoreCase));
            if (runtimeMajors.Count == 0 || Major(option?.DefaultValue) is not int preset || runtimeMajors.Contains(preset))
                return this;
            var runnable = option!.Choices?.Keys.Where(choice => Major(choice) is int major && runtimeMajors.Contains(major)).MaxBy(Major);
            if (runnable is null)
                return this;
            return this with { Parameters = TemplateParameters.Select(p => p == option ? p with { DefaultValue = runnable, ReplacesDefault = true } : p).ToArray() };
        }

        public string DisplayName => string.IsNullOrWhiteSpace(Language) ? Name : $"{Name} ({Language})";

        public IReadOnlyList<string> Categories => Classifications ?? Array.Empty<string>();

        public IReadOnlyList<TemplateParameterSummary> TemplateParameters => Parameters ?? Array.Empty<TemplateParameterSummary>();
    }
}
