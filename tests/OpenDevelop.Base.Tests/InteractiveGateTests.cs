// Copyright (c) 2026 LeXtudio Inc.
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class InteractiveGateTests
{
	static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task BackgroundWork_GivesWayToWhatTheUserWaitsFor_AndStartsAgainAfterIt()
	{
		var gate = new InteractiveGate(TimeSpan.FromMilliseconds(50));
		int tries = 0;
		var firstTry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var firstEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var work = gate.RunInBackgroundAsync(async token => {
			if (Interlocked.Increment(ref tries) > 1)
				return "done";
			firstTry.SetResult();
			try {
				await Task.Delay(Timeout.Infinite, token);
			} finally {
				firstEnded.SetResult();
			}
			return "not ended";
		}, Token);
		await firstTry.Task.WaitAsync(Token);

		using (gate.Enter()) {
			await firstEnded.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
			await Task.Delay(200, Token);
			Assert.Equal(1, Volatile.Read(ref tries));
		}
		Assert.Equal("done", await work.WaitAsync(TimeSpan.FromSeconds(10), Token));
		Assert.Equal(2, tries);
	}

	[Fact]
	public async Task BackgroundWork_EndsWhenItIsNoLongerWanted()
	{
		var gate = new InteractiveGate(TimeSpan.FromMilliseconds(50));
		using var unwanted = CancellationTokenSource.CreateLinkedTokenSource(Token);
		var work = gate.RunInBackgroundAsync(async token => {
			await Task.Delay(Timeout.Infinite, token);
			return 0;
		}, unwanted.Token);
		unwanted.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
		// The next one is not kept waiting.
		Assert.Equal(1, await gate.RunInBackgroundAsync(_ => Task.FromResult(1), Token).WaitAsync(TimeSpan.FromSeconds(10), Token));
	}
}
