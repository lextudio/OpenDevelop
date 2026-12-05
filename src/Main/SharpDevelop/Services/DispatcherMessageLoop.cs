// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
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

using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

// This class is the dispatcher adapter behind IMessageLoop: calling the WPF Dispatcher is its job, so the
// "use SwitchToMainThreadAsync" analyzer rule does not apply here. Callers go through IMessageLoop/SD.JoinableTaskFactory.
#pragma warning disable VSTHRD001

namespace ICSharpCode.SharpDevelop
{
	sealed class DispatcherMessageLoop : IMessageLoop, ISynchronizeInvoke
	{
		readonly Dispatcher dispatcher;
		readonly SynchronizationContext synchronizationContext;
		readonly Microsoft.VisualStudio.Threading.JoinableTaskContext joinableTaskContext;
		
		public DispatcherMessageLoop(Dispatcher dispatcher, SynchronizationContext synchronizationContext)
		{
			this.dispatcher = dispatcher;
			this.synchronizationContext = synchronizationContext;
			// One context for the whole IDE, bound to the dispatcher thread. Main-thread switches post through
			// the dispatcher's synchronization context (normal priority), like Dispatcher.InvokeAsync does.
			this.joinableTaskContext = new Microsoft.VisualStudio.Threading.JoinableTaskContext(dispatcher.Thread, synchronizationContext);
		}

		public Microsoft.VisualStudio.Threading.JoinableTaskContext JoinableTaskContext {
			get { return joinableTaskContext; }
		}
		
		public Thread Thread {
			get { return dispatcher.Thread; }
		}
		
		public Dispatcher Dispatcher {
			get { return dispatcher; }
		}
		
		public SynchronizationContext SynchronizationContext {
			get { return synchronizationContext; }
		}
		
		public ISynchronizeInvoke SynchronizingObject {
			get { return this; }
		}
		
		public bool InvokeRequired {
			get { return !dispatcher.CheckAccess(); }
		}
		
		public bool CheckAccess()
		{
			return dispatcher.CheckAccess();
		}
		
		public void VerifyAccess()
		{
			dispatcher.VerifyAccess();
		}
		
		public void InvokeIfRequired(Action callback)
		{
			if (dispatcher.CheckAccess())
				callback();
			else
				dispatcher.Invoke(callback);
		}
		
		public void InvokeIfRequired(Action callback, DispatcherPriority priority)
		{
			if (dispatcher.CheckAccess())
				callback();
			else
				dispatcher.Invoke(callback, priority);
		}
		
		public void InvokeIfRequired(Action callback, DispatcherPriority priority, CancellationToken cancellationToken)
		{
			if (dispatcher.CheckAccess())
				callback();
			else
				dispatcher.Invoke(callback, priority, cancellationToken);
		}
		
		public T InvokeIfRequired<T>(Func<T> callback)
		{
			if (dispatcher.CheckAccess())
				return callback();
			else
				return dispatcher.Invoke(callback);
		}
		
		public T InvokeIfRequired<T>(Func<T> callback, DispatcherPriority priority)
		{
			if (dispatcher.CheckAccess())
				return callback();
			else
				return dispatcher.Invoke(callback, priority);
		}
		
		public T InvokeIfRequired<T>(Func<T> callback, DispatcherPriority priority, CancellationToken cancellationToken)
		{
			if (dispatcher.CheckAccess())
				return callback();
			else
				return dispatcher.Invoke(callback, priority, cancellationToken);
		}
		
		// The overloads without a priority run as joinable tasks, so a JoinableTaskFactory.Run on the main thread
		// that waits for them does not deadlock. alwaysYield keeps Dispatcher.InvokeAsync's ordering: the callback
		// is queued even when the caller is already on the main thread.
		public Task InvokeAsync(Action callback)
		{
			return RunJoinableAsync(callback, CancellationToken.None);
		}

		// JoinableTaskFactory posts through the dispatcher's synchronization context, which runs at Normal priority.
		// A request for Normal priority is therefore served as a joinable task; any other priority keeps the plain
		// dispatcher operation, which JoinableTaskFactory.Run cannot help with (documented on IMessageLoop).
		static bool IsJoinablePriority(DispatcherPriority priority) => priority == DispatcherPriority.Normal;

		Task<T> RunJoinableAsync<T>(Func<T> callback, CancellationToken cancellationToken)
		{
			var factory = joinableTaskContext.Factory;
			return factory.RunAsync(async () => {
				await factory.SwitchToMainThreadAsync(alwaysYield: true, cancellationToken);
				return callback();
			}).Task;
		}

		Task RunJoinableAsync(Action callback, CancellationToken cancellationToken)
		{
			var factory = joinableTaskContext.Factory;
			return factory.RunAsync(async () => {
				await factory.SwitchToMainThreadAsync(alwaysYield: true, cancellationToken);
				callback();
			}).Task;
		}
		
		public Task InvokeAsync(Action callback, DispatcherPriority priority)
		{
			if (IsJoinablePriority(priority))
				return RunJoinableAsync(callback, CancellationToken.None);
			return dispatcher.InvokeAsync(callback, priority).Task;
		}
		
		public Task InvokeAsync(Action callback, DispatcherPriority priority, CancellationToken cancellationToken)
		{
			if (IsJoinablePriority(priority))
				return RunJoinableAsync(callback, cancellationToken);
			return dispatcher.InvokeAsync(callback, priority, cancellationToken).Task;
		}
		
		public Task<T> InvokeAsync<T>(Func<T> callback)
		{
			return RunJoinableAsync(callback, CancellationToken.None);
		}
		
		public Task<T> InvokeAsync<T>(Func<T> callback, DispatcherPriority priority)
		{
			if (IsJoinablePriority(priority))
				return RunJoinableAsync(callback, CancellationToken.None);
			return dispatcher.InvokeAsync(callback, priority).Task;
		}
		
		public Task<T> InvokeAsync<T>(Func<T> callback, DispatcherPriority priority, CancellationToken cancellationToken)
		{
			if (IsJoinablePriority(priority))
				return RunJoinableAsync(callback, cancellationToken);
			return dispatcher.InvokeAsync(callback, priority, cancellationToken).Task;
		}
		
		public void InvokeAsyncAndForget(Action callback)
		{
			_ = dispatcher.BeginInvoke(callback);
		}
		
		public void InvokeAsyncAndForget(Action callback, DispatcherPriority priority)
		{
			_ = dispatcher.BeginInvoke(callback, priority);
		}
		
		public async void CallLater(TimeSpan delay, Action method)
		{
			await Task.Delay(delay).ConfigureAwait(false);
			InvokeAsyncAndForget(method);
		}
		
		IAsyncResult ISynchronizeInvoke.BeginInvoke(Delegate method, object[] args)
		{
			return dispatcher.BeginInvoke(method, args).Task;
		}
		
		object ISynchronizeInvoke.EndInvoke(IAsyncResult result)
		{
			return ((Task<object>)result).Result;
		}
		
		object ISynchronizeInvoke.Invoke(Delegate method, object[] args)
		{
			return dispatcher.Invoke(method, args);
		}
	}
}
