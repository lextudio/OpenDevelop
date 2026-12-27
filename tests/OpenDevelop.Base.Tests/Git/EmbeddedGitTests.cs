using System.IO.Pipelines;
using System.Text;
using ICSharpCode.GitAddIn.Repositories;
using ICSharpCode.SharpDevelop;
using LeXtudio.EmbeddedGit;

namespace OpenDevelop.Base.Tests;

/// <summary>The git of the iPad version gives the views the same answers as the installed one.</summary>
public class EmbeddedGitRepositoryTests : GitRepositoryTests
{
    public EmbeddedGitRepositoryTests() => TemporaryRepository.Runner = EmbeddedGitStarter.Runner;
    protected override bool HasRebase => false;
}

public class EmbeddedGitFileDiffTests : FileDiffTests
{
    public EmbeddedGitFileDiffTests() => TemporaryRepository.Runner = EmbeddedGitStarter.Runner;
}

public class EmbeddedGitConflictTests : ConflictTests
{
    public EmbeddedGitConflictTests() => TemporaryRepository.Runner = EmbeddedGitStarter.Runner;
    protected override bool HasRebase => false;
}

/// <summary>Runs LeXtudio.EmbeddedGit in this process, with the settings of the tests.</summary>
sealed class EmbeddedGitStarter : IProgramProcessStarter
{
    static readonly string home = Directory.CreateTempSubdirectory("git-workbench-home").FullName;

    public static GitRunner Runner { get; } = new(() => "git", new EmbeddedGitStarter());

    static EmbeddedGitStarter()
    {
        File.Copy(Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL")!, Path.Combine(home, ".gitconfig"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Directory.Delete(home, true);
    }

    public IProgramProcess Start(ProgramProcessStart start) => new Run(start);

    sealed class Run : IProgramProcess
    {
        readonly Pipe input = new(), output = new(new PipeOptions(pauseWriterThreshold: 0)), error = new(new PipeOptions(pauseWriterThreshold: 0));
        readonly CancellationTokenSource stop = new();

        public Run(ProgramProcessStart start)
        {
            StandardInput = input.Writer.AsStream();
            StandardOutput = output.Reader.AsStream();
            StandardError = error.Reader.AsStream();
            var exit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            Exit = exit.Task;
            // With the stack of a program's main thread.
            new Thread(() => {
                int code = 128;
                using Stream to = output.Writer.AsStream(), errors = error.Writer.AsStream(), from = input.Reader.AsStream();
                try {
                    code = EmbeddedGit.Run(start.WorkingDirectory!, start.Arguments, new GitHost {
                        HomeFolder = home, Input = from, Write = (text, isError) => (isError ? errors : to).Write(Encoding.UTF8.GetBytes(text)),
                    }, stop.Token);
                } catch (Exception ex) {
                    errors.Write(Encoding.UTF8.GetBytes(ex.Message));
                }
                exit.SetResult(code);
            }, 8 << 20) { IsBackground = true }.Start();
        }

        public int? ProcessId => null;
        public Task<int> Exit { get; }
        public Stream StandardInput { get; }
        public Stream StandardOutput { get; }
        public Stream StandardError { get; }
        public bool WaitForExit(int millisecondsTimeout) => Exit.Wait(millisecondsTimeout);
        public void Kill(bool entireProcessTree) => stop.Cancel();
        public void Dispose() { }
    }
}
