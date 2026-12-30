using System;
using System.Reflection;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Commands;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>F5 and Ctrl+F5 as the window's own key handler sees them.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class StartKeyTests : IDisposable
{
	bool debugging, building;

	public StartKeyTests()
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IDebuggerService), Fake<IDebuggerService>.Make(name => name == "get_IsDebugging" ? debugging : null));
		SD.Services.AddService(typeof(IBuildService), Fake<IBuildService>.Make(name => name == "get_IsBuilding" ? building : null));
		SD.Services.AddService(typeof(IProjectService), Fake<IProjectService>.Make(_ => null));
		SD.Services.AddService(typeof(IWorkbench), Fake<IWorkbench>.Make(_ => null));
	}

	public void Dispose() => SD.TearDownForUnitTests();

	[Theory]
	[InlineData(false, false, true)]
	[InlineData(true, false, false)]
	[InlineData(false, true, false)]
	public void AKeyStartsOnlyWhenNothingIsDebuggedOrBuilt(bool isDebugging, bool isBuilding, bool mayStart)
	{
		debugging = isDebugging;
		building = isBuilding;
		Assert.Equal(mayStart, Execute.KeyMayStart);
	}

	[Fact]
	public void StartWithoutSolutionOrFileToRunDoesNothing()
	{
		// The build service is a fake: a build that was started anyway would fail on it.
		new Execute().Run();
		new ExecuteWithoutDebugger().Run();
	}

	public class Fake<T> : DispatchProxy where T : class
	{
		Func<string, object> answer;

		public static T Make(Func<string, object> answer)
		{
			T fake = Create<T, Fake<T>>();
			((Fake<T>)(object)fake).answer = answer;
			return fake;
		}

		protected override object Invoke(MethodInfo targetMethod, object[] args)
		{
			object result = answer(targetMethod.Name);
			if (result == null && targetMethod.ReturnType != typeof(void) && targetMethod.ReturnType.IsValueType)
				result = Activator.CreateInstance(targetMethod.ReturnType);
			return result;
		}
	}
}
