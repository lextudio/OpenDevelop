namespace OpenDevelop.IntegrationTests;

/// <summary>Temporary folders of tests.</summary>
static class TestFolder
{
    /// <summary>
    /// Deletes a folder that something may still use for a moment: on Windows a child process of the IDE that has not ended yet, such as
    /// MSBuild resolving the project's references, holds its working directory. Gives up after some seconds, as a folder that stays in the
    /// temporary directory is no failure of the test.
    /// </summary>
    public static async Task TryDeleteAsync(string path, int seconds = 10)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
        while (true)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (DateTime.UtcNow >= deadline)
                {
                    Console.WriteLine("Left behind: " + path + " (" + ex.Message + ")");
                    return;
                }
            }
            await Task.Delay(250);
        }
    }
}
