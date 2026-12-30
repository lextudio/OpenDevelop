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

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
	/// <summary>
	/// Lets long background work give way to what the user waits for, such as the completion list: both need the same processors.
	/// The work is ended when such a request begins and starts again once none has run for a moment. What Roslyn has computed until
	/// then stays, so the next try is shorter. One piece of work runs at a time.
	/// </summary>
	internal sealed class InteractiveGate
	{
		readonly TimeSpan quietTime;
		readonly SemaphoreSlim oneAtATime = new(1);
		readonly object sync = new();
		int interactive;
		long? lastInteractive;
		CancellationTokenSource? background;

		public InteractiveGate(TimeSpan quietTime) => this.quietTime = quietTime;

		/// <summary>The user waits for this until the result is disposed.</summary>
		public IDisposable Enter()
		{
			CancellationTokenSource? running;
			lock (sync)
			{
				interactive++;
				running = background;
				background = null;
			}
			try
			{
				running?.Cancel();
			}
			catch (ObjectDisposedException)
			{
				// It has ended meanwhile.
			}
			return new Interaction(this);
		}

		void Leave()
		{
			lock (sync)
			{
				interactive--;
				lastInteractive = Environment.TickCount64;
			}
		}

		public async Task<T> RunInBackgroundAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
		{
			await oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
			try
			{
				while (true)
				{
					using var pause = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
					var wait = TryBegin(pause);
					if (wait > TimeSpan.Zero)
					{
						await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
						continue;
					}
					try
					{
						return await work(pause.Token).ConfigureAwait(false);
					}
					catch (OperationCanceledException) when (pause.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
					{
					}
					finally
					{
						lock (sync)
							if (background == pause)
								background = null;
					}
				}
			}
			finally
			{
				oneAtATime.Release();
			}
		}

		// How long to wait before the next try; zero when the work may run now.
		TimeSpan TryBegin(CancellationTokenSource pause)
		{
			lock (sync)
			{
				if (interactive > 0)
					return quietTime;
				if (lastInteractive is { } last && quietTime - TimeSpan.FromMilliseconds(Environment.TickCount64 - last) is var rest && rest > TimeSpan.Zero)
					return rest;
				background = pause;
				return TimeSpan.Zero;
			}
		}

		sealed class Interaction(InteractiveGate gate) : IDisposable
		{
			int left;

			public void Dispose()
			{
				if (Interlocked.Exchange(ref left, 1) == 0)
					gate.Leave();
			}
		}
	}
}
