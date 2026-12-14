using Xunit;

namespace OpenDevelop.IntegrationTests;

public class WpfDesignerFixtureCleanupTests
{
    [Fact]
    public async Task RestoreAsyncRestoresBothFilesWhenClosingDocumentsThrows()
    {
        string directory = Path.Combine(Path.GetTempPath(), "od-fixture-cleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try {
            string xamlPath = Path.Combine(directory, "MainWindow.xaml");
            string codeBehindPath = xamlPath + ".cs";
            const string originalXaml = "<Window />";
            byte[] originalCodeBehind = [0xef, 0xbb, 0xbf, 0x41];
            await File.WriteAllTextAsync(xamlPath, "modified xaml");
            await File.WriteAllTextAsync(codeBehindPath, "modified code");
            var failure = new InvalidOperationException("close failed");

            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                WpfDesignerFixtureCleanup.RestoreAsync(() => Task.FromException(failure),
                    xamlPath, originalXaml, codeBehindPath, originalCodeBehind));

            Assert.Same(failure, thrown);
            Assert.Equal(originalXaml, await File.ReadAllTextAsync(xamlPath));
            Assert.Equal(originalCodeBehind, await File.ReadAllBytesAsync(codeBehindPath));
        } finally {
            Directory.Delete(directory, recursive: true);
        }
    }
}
