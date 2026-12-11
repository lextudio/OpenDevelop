using System.Threading;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The async twins added next to the synchronous service members are default interface members. They must
/// call the synchronous member exactly once, return its result, surface its exception through the task, and
/// honour a token that is already cancelled.
/// </summary>
public class AsyncDefaultMembersTests
{
	sealed class RecordingFileSystem : IFileSystem
	{
		public List<string> Calls { get; } = new();
		public bool OnPoolThread;
		public string Text = "hello";
		public bool ThrowOnDelete;

		public void Delete(FileName path)
		{
			Calls.Add("Delete:" + path);
			OnPoolThread = Thread.CurrentThread.IsThreadPoolThread;
			if (ThrowOnDelete)
				throw new IOException("boom");
		}
		public void CopyFile(FileName source, FileName destination, bool overwrite = false) => Calls.Add($"Copy:{source}>{destination}:{overwrite}");
		public void CreateDirectory(DirectoryName path) => Calls.Add("Mkdir:" + path);
		public Stream OpenWrite(FileName fileName) => throw new NotSupportedException();
		public bool FileExists(FileName path) => true;
		public bool DirectoryExists(DirectoryName path) => true;
		public Stream OpenRead(FileName fileName) => throw new NotSupportedException();
		public TextReader OpenText(FileName fileName) => new StringReader(Text);
		public IEnumerable<FileName> GetFiles(DirectoryName directory, string searchPattern = "*", DirectorySearchOptions searchOptions = DirectorySearchOptions.None) => Array.Empty<FileName>();
	}

	[Fact]
	public async Task FileSystem_DeleteAsync_CallsSynchronousMemberOnce_OffTheCallerThread()
	{
		var fs = new RecordingFileSystem();
		IFileSystem service = fs;
		// Called from a thread of its own: a pool thread is given back at the await, and the work may then run on that same thread.
		var cancellationToken = TestContext.Current.CancellationToken;
		var deleting = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
		new Thread(() => deleting.SetResult(service.DeleteAsync(FileName.Create("/tmp/od-async/a.txt"), cancellationToken))) { IsBackground = true }.Start();
		await await deleting.Task;
		Assert.Single(fs.Calls);
		Assert.StartsWith("Delete:", fs.Calls[0]);
		Assert.True(fs.OnPoolThread);
	}

	[Fact]
	public async Task FileSystem_CopyFileAsync_PassesOverwriteThrough()
	{
		var fs = new RecordingFileSystem();
		IFileSystem service = fs;
		await service.CopyFileAsync(FileName.Create("/tmp/od-async/a"), FileName.Create("/tmp/od-async/b"), true, TestContext.Current.CancellationToken);
		Assert.Single(fs.Calls);
		Assert.EndsWith(":True", fs.Calls[0]);
	}

	[Fact]
	public async Task FileSystem_CreateDirectoryAsync_CallsSynchronousMember()
	{
		var fs = new RecordingFileSystem();
		IFileSystem service = fs;
		await service.CreateDirectoryAsync(DirectoryName.Create("/tmp/od-async/dir"), TestContext.Current.CancellationToken);
		Assert.Single(fs.Calls);
		Assert.StartsWith("Mkdir:", fs.Calls[0]);
	}

	[Fact]
	public async Task FileSystem_DeleteAsync_ExceptionSurfacesThroughTheTask()
	{
		IFileSystem service = new RecordingFileSystem { ThrowOnDelete = true };
		await Assert.ThrowsAsync<IOException>(() => service.DeleteAsync(FileName.Create("/tmp/od-async/a.txt"), TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task FileSystem_DeleteAsync_CancelledTokenDoesNotCallTheSynchronousMember()
	{
		var fs = new RecordingFileSystem();
		IFileSystem service = fs;
		using var cts = new CancellationTokenSource();
		cts.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DeleteAsync(FileName.Create("/tmp/od-async/a.txt"), cts.Token));
		Assert.Empty(fs.Calls);
	}

	[Fact]
	public async Task FileSystem_ReadAllTextAsync_MatchesReadAllText()
	{
		var fs = new RecordingFileSystem { Text = "line1\nline2" };
		var name = FileName.Create("/tmp/od-async/a.txt");
		Assert.Equal(fs.ReadAllText(name), await fs.ReadAllTextAsync(name, TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task FileSystem_ReadAllTextAsync_CancelledTokenThrows()
	{
		var fs = new RecordingFileSystem();
		using var cts = new CancellationTokenSource();
		cts.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fs.ReadAllTextAsync(FileName.Create("/tmp/od-async/a.txt"), cts.Token));
	}

	sealed class RecordingMessageService : IMessageService
	{
		public int Asked, Custom, Input, Save;
		public Exception? Throw;
		public void ShowException(Exception ex, string? message = null) { }
		public void ShowHandledException(Exception ex, string? message = null) { }
		public void ShowError(string message) { }
		public void ShowErrorFormatted(string formatstring, params object[] formatitems) { }
		public void ShowWarning(string message) { }
		public void ShowWarningFormatted(string formatstring, params object[] formatitems) { }
		public void ShowMessage(string message, string? caption = null) { }
		public void ShowMessageFormatted(string formatstring, string caption, params object[] formatitems) { }
		public bool AskQuestion(string question, string? caption = null) { Asked++; if (Throw != null) throw Throw; return question == "yes?"; }
		public int ShowCustomDialog(string caption, string dialogText, int acceptButtonIndex, int cancelButtonIndex, params string[] buttontexts) { Custom++; return buttontexts.Length; }
		public string? ShowInputBox(string caption, string dialogText, string defaultValue) { Input++; return defaultValue + "!"; }
		public string DefaultMessageBoxTitle => "t";
		public string ProductName => "p";
		public void InformSaveError(FileName fileName, string message, string dialogName, Exception exceptionGot) { }
		public ChooseSaveErrorResult ChooseSaveError(FileName fileName, string message, string dialogName, Exception exceptionGot, bool chooseLocationEnabled) { Save++; return ChooseSaveErrorResult.Retry; }
	}

	[Fact]
	public async Task MessageService_AskQuestionAsync_ReturnsTheSynchronousAnswer_Once()
	{
		var ms = new RecordingMessageService();
		IMessageService service = ms;
		Assert.True(await service.AskQuestionAsync("yes?"));
		Assert.False(await service.AskQuestionAsync("no?"));
		Assert.Equal(2, ms.Asked);
	}

	[Fact]
	public async Task MessageService_AskQuestionAsync_ExceptionFaultsTheTask_NotTheCall()
	{
		IMessageService service = new RecordingMessageService { Throw = new InvalidOperationException("x") };
		Task<bool> task = service.AskQuestionAsync("q");
		await Assert.ThrowsAsync<InvalidOperationException>(() => task);
	}

	[Fact]
	public async Task MessageService_OtherDialogs_ForwardArguments()
	{
		var ms = new RecordingMessageService();
		IMessageService service = ms;
		Assert.Equal(3, await service.ShowCustomDialogAsync("c", "d", 0, 2, "a", "b", "c"));
		Assert.Equal("v!", await service.ShowInputBoxAsync("c", "d", "v"));
		Assert.Same(ChooseSaveErrorResult.Retry, await service.ChooseSaveErrorAsync(FileName.Create("/tmp/od-async/a"), "m", "n", new Exception(), true));
		// The icon overload falls back to the plain custom dialog where a service cannot show icons.
		Assert.Equal(3, await service.ShowCustomDialogAsync("c", "d", "Icons.16x16.Warning", 0, 2, "a", "b", "c"));
		Assert.Equal((2, 1, 1), (ms.Custom, ms.Input, ms.Save));
	}
}
