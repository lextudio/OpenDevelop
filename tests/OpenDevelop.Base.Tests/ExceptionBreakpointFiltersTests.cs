using Debugger.AddIn.Service;
using ICSharpCode.SharpDevelop.Debugging;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ExceptionBreakpointFiltersTests
{
	static ExceptionFilterEntry On(string expression) => new(expression);
	static ExceptionFilterEntry Off(string expression) => new(expression) { IsActive = false };

	static void Check(ExceptionBreakpointFilters actual, string[] filters, string? condition, bool ignored = false)
	{
		Assert.Equal(filters, actual.Filters);
		Assert.Equal(condition, actual.AllCondition);
		Assert.Equal(ignored, actual.ConditionIgnored);
	}

	[Fact]
	public void HandledExceptionsDoNotStopUnlessAskedFor()
		=> Check(ExceptionBreakpointFilters.Create(false, [On("System.IO.IOException")], true), ["user-unhandled"], null);

	[Fact]
	public void WithoutAListOrWithTheRootClassEveryExceptionStops()
	{
		Check(ExceptionBreakpointFilters.Create(true, [], true), ["all", "user-unhandled"], null);
		Check(ExceptionBreakpointFilters.Create(true, [On("System.Exception"), On("System.IO.IOException")], true), ["all", "user-unhandled"], null);
	}

	[Fact]
	public void ChosenTypesBecomeTheConditionAndClearedOnesAreExcluded()
	{
		Check(ExceptionBreakpointFilters.Create(true, [On("System.IO.*"), On(" My.Error, Other "), Off("System.IO.EndOfStreamException")], true),
			["user-unhandled"], "System.IO.*,My.Error,Other,!System.IO.EndOfStreamException");
		Check(ExceptionBreakpointFilters.Create(true, [On("System.Exception"), Off("System.OperationCanceledException")], true),
			["user-unhandled"], "!System.OperationCanceledException");
	}

	[Fact]
	public void OnlyClearedEntriesStopNowhere()
		=> Check(ExceptionBreakpointFilters.Create(true, [Off("System.Exception"), Off("My.Error")], true), ["user-unhandled"], null);

	[Fact]
	public void AnAdapterWithoutConditionsStopsAtEverythingAndSaysSo()
		=> Check(ExceptionBreakpointFilters.Create(true, [On("My.Error")], false), ["all", "user-unhandled"], null, ignored: true);
}
