using System.Collections.Concurrent;
using System.Reflection;
using Xunit;
using Xunit.v3;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// Prints what the IDE logged while a failed test ran. The CI job output otherwise holds only the end of the log, which belongs to
/// whichever test ran last: the cause of a failure (an exception the IDE reported, a document that took the focus) was in the
/// uploaded log file, but never beside the failure.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class IdeLogOnFailureAttribute : BeforeAfterTestAttribute
{
    const int MaxLines = 400, MaxLineLength = 600;

    // Where each log ended when the test started; a log that is not listed was created by the test itself.
    readonly ConcurrentDictionary<string, long> _lengths = new();

    public override void Before(MethodInfo methodUnderTest, IXunitTest test)
    {
        _lengths.Clear();
        foreach (string path in OpenDevelopAppFixture.IdeLogPaths)
            _lengths[path] = File.Exists(path) ? new FileInfo(path).Length : 0;
    }

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (TestContext.Current.TestState?.Result != TestResult.Failed)
            return;
        foreach (string path in OpenDevelopAppFixture.IdeLogPaths)
        {
            try
            {
                Console.WriteLine(Describe(test.TestDisplayName, path, _lengths.TryGetValue(path, out long length) ? length : 0));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine("The IDE log " + path + " cannot be read: " + ex.Message);
            }
        }
    }

    /// <summary>The lines added to <paramref name="path"/> since <paramref name="start"/>; empty when there are none.</summary>
    internal static string Describe(string testName, string path, long start)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.Position = Math.Min(start, stream.Length);
        using var reader = new StreamReader(stream);
        var lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.Contains("[TimingDiag]", StringComparison.Ordinal))
            .Select(line => line.TrimEnd('\r'))
            .Select(line => line.Length > MaxLineLength ? line[..MaxLineLength] + "..." : line).ToArray();
        if (lines.Length == 0)
            return "";
        // Keep both ends: a test usually fails on what came first, and the rest shows how it went on.
        var shown = lines.Length <= MaxLines ? lines
            : lines[..(MaxLines / 2)].Append($"... {lines.Length - MaxLines} lines left out ...").Concat(lines[^(MaxLines / 2)..]).ToArray();
        return $"--- IDE log during {testName} ({path}) ---{Environment.NewLine}{string.Join(Environment.NewLine, shown)}{Environment.NewLine}--- end of IDE log ---";
    }
}
