using System.Reflection;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the Git windows say about a folder that is not trusted, in the real add-in, which is loaded by its path.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class GitTrustMessageTests : IDisposable
{
	readonly string temp = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "GitTrust-" + Guid.NewGuid().ToString("N")));
	readonly string folder;
	readonly WorkspaceTrustService trust;
	readonly object session;

	public GitTrustMessageTests()
	{
		folder = Directory.CreateDirectory(Path.Combine(temp, "App")).FullName;
		trust = new WorkspaceTrustService(Path.Combine(temp, "config", "workspace-trust.json"), true);
		AddInTestSupport.InitializeServices();
		SD.Services.AddService(typeof(IWorkspaceTrustService), trust);
		SD.Services.AddService(typeof(IProjectService), DispatchProxy.Create<IProjectService, AtOnce>());
		SD.Services.AddService(typeof(IMessageLoop), DispatchProxy.Create<IMessageLoop, AtOnce>());

		string addIn = Path.Combine(ExtensionProcessHostTests.RepositoryRoot(), "AddIns", "VersionControl", "GitAddIn.dll");
		var type = Assembly.LoadFrom(addIn).GetType("ICSharpCode.GitAddIn.Workbench.RepositorySession", throwOnError: true)!;
		session = Activator.CreateInstance(type, nonPublic: true)!;
		type.GetProperty("FolderWithoutRepository")!.SetValue(session, folder);
	}

	public void Dispose()
	{
		SD.TearDownForUnitTests();
		Directory.Delete(temp, recursive: true);
	}

	string Problem => (string)session.GetType().GetProperty("Problem")!.GetValue(session)!;

	Task CreateRepository() => (Task)session.GetType().GetMethod("CreateRepositoryAsync")!.Invoke(session, null)!;

	[Fact]
	public async Task TheMessageGoesWhenTheFolderIsTrusted()
	{
		await CreateRepository();
		Assert.Contains("NotTrusted", Problem);

		trust.Trust(Directory.CreateDirectory(Path.Combine(temp, "Other")).FullName);
		Assert.Contains("NotTrusted", Problem);

		// The folder around it counts too.
		trust.Trust(temp);
		Assert.Equal("", Problem);
	}

	[Fact]
	public async Task AnotherMessageStays()
	{
		await CreateRepository();
		session.GetType().GetMethod("ShowProblem")!.Invoke(session, ["No network"]);
		trust.Trust(folder);
		Assert.Equal("No network", Problem);
	}

	/// <summary>Runs what is posted to the main thread at once, and does nothing else.</summary>
	public class AtOnce : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? method, object?[]? args)
		{
			if (method!.Name == nameof(IMessageLoop.InvokeAsyncAndForget))
				((Action)args![0]!)();
			Type type = method.ReturnType;
			return type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);
		}
	}
}
