using System.Reflection;
using System.Runtime.CompilerServices;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A new WPF project that is built at once: its designer asks for a build, too, while the user's waits for the restore.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class RefusedBuildTests : IDisposable
{
	public RefusedBuildTests() => AddInTestSupport.InitializeServices();

	public void Dispose() => SD.TearDownForUnitTests();

	class StatusBar : DispatchProxy
	{
		public readonly List<string> Messages = new();

		protected override object? Invoke(MethodInfo? method, object?[]? args)
		{
			if (method!.Name == nameof(IStatusBarService.SetMessage))
				Messages.Add((string)args![0]!);
			return null;
		}
	}

	class Nothing : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? method, object?[]? args) => null;
	}

	[Theory]
	[InlineData(true, 0)]
	[InlineData(false, 1)]
	public async Task OnlyARefusedBuildOfTheUser_IsSaid(bool isStartedByDesigner, int expected)
	{
		var bar = DispatchProxy.Create<IStatusBarService, StatusBar>();
		SD.Services.AddService(typeof(IStatusBarService), bar);
		SD.Services.AddService(typeof(IMessageLoop), DispatchProxy.Create<IMessageLoop, Nothing>());
		SD.Services.AddService(typeof(IProjectService), DispatchProxy.Create<IProjectService, Nothing>());
		// Internal in the shell
		var type = Assembly.Load("OpenDevelop").GetType("ICSharpCode.SharpDevelop.Project.BuildService", true)!;
		var service = (IBuildService)RuntimeHelpers.GetUninitializedObject(type);
		type.GetField("guiBuild", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(service, new RunningBuild());
		int listed = 0;
		void OnAdded(object? sender, TaskEventArgs e) => listed++;
		TaskService.Added += OnAdded;
		try {
			var results = await service.BuildAsync(Array.Empty<IProject>(), new BuildOptions(BuildTarget.Build) { IsStartedByDesigner = isStartedByDesigner });
			Assert.Equal(BuildResultCode.MSBuildAlreadyRunning, results.Result);
			Assert.Single(results.Errors);
			Assert.Equal(expected, ((StatusBar)(object)bar).Messages.Count);
			Assert.Equal(expected, listed);
		} finally {
			TaskService.Added -= OnAdded;
			TaskService.Clear();
		}
	}
}
