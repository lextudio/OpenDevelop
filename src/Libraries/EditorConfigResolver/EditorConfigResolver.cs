using System.IO.Abstractions;
using EditorConfig.Core;

namespace OpenDevelop.EditorConfigResolver;

public interface IEditorConfigResolver
{
    /// <summary>Resolves the configuration for a document. Never throws; an unresolvable path gets the empty result.</summary>
    EffectiveEditorConfiguration Resolve(string? documentPath);
}

public sealed class EditorConfigResolver : IEditorConfigResolver
{
    readonly IFileSystem fileSystem;
    readonly EditorConfigFileCache cache = new();

    public EditorConfigResolver() : this(new FileSystem()) { }

    public EditorConfigResolver(IFileSystem fileSystem) => this.fileSystem = fileSystem;

    public EffectiveEditorConfiguration Resolve(string? documentPath)
    {
        if (string.IsNullOrWhiteSpace(documentPath) || !fileSystem.Path.IsPathRooted(documentPath))
            return EffectiveEditorConfiguration.Empty(documentPath);
        try
        {
            var path = fileSystem.Path.GetFullPath(documentPath);
            // A parser per call: its directory-chain cache would hide a newly created .editorconfig, and
            // resolution only happens on open and on an explicit reload. Parsed file contents stay cached
            // (path + mtime + size), so a reload costs a stat per file.
            var parser = new EditorConfigParser(fileSystem, cache);
            var files = parser.GetConfigurationFilesTillRoot(path).ToList();
            var merged = parser.Parse(path, files);
            var raw = new Dictionary<string, string>(StringComparer.Ordinal);
            // The package keeps a literal "unset" as the value; per the specification it means "no value", so the key is dropped.
            foreach (var pair in merged.Properties)
                if (!string.Equals(pair.Value, "unset", StringComparison.OrdinalIgnoreCase)) raw[pair.Key] = pair.Value;

            // Provenance: the last file in precedence order whose own sections, parsed alone, produce the winning value.
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                // Parsed alone, the package also derives values (tab_width from indent_size ...); only a key some section of
                // this very file declares counts as supplied by it.
                var declared = new HashSet<string>(file.Sections.SelectMany(section => section.Keys), StringComparer.OrdinalIgnoreCase);
                var alone = parser.Parse(path, new[] { file }).Properties;
                foreach (var pair in alone)
                    if (declared.Contains(pair.Key) && raw.TryGetValue(pair.Key, out var winner) && winner == pair.Value)
                        sources[pair.Key] = fileSystem.Path.Combine(file.Directory, file.FileName);
            }
            return new EffectiveEditorConfiguration(path, raw, sources, Array.Empty<string>());
        }
        // Any failure (IO, access, a parse failure inside the package) must leave the editor usable: the contract is "never throws".
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new EffectiveEditorConfiguration(documentPath, new Dictionary<string, string>(),
                new Dictionary<string, string>(), new[] { "EditorConfig could not be read: " + ex.Message });
        }
    }
}
