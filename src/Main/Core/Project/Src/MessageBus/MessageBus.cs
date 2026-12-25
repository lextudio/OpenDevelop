// Copyright (c) 2024 Tom Englert for the SharpDevelop Team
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
using System.Threading;

using TomsToolbox.Essentials;

#nullable enable

namespace ICSharpCode.ILSpy.Util
{
	// From ILSpy. Subscriptions are weak: tree nodes and views subscribe from their constructors, and a strong event
	// would keep every closed one alive.

	public static class MessageBus
	{
		public static void Send<T>(object? sender, T e)
			where T : EventArgs
		{
			MessageBus<T>.Send(sender, e);
		}
	}

	/// <summary>
	/// Simple, minimalistic message bus.
	/// </summary>
	/// <typeparam name="T">The type of the message event arguments</typeparam>
	public static class MessageBus<T>
		where T : EventArgs
	{
		private static readonly WeakEventSource<T> subscriptions = new();

		/// <summary>
		/// Subscribes a handler and returns a deterministic unsubscription token. Prefer this for
		/// long-lived Shell/AddIn objects that have a well-defined disposal boundary; the event
		/// syntax remains available for compatibility with the upstream ILSpy sources.
		/// </summary>
		public static IDisposable Subscribe(EventHandler<T> handler)
		{
			if (handler == null)
				throw new ArgumentNullException(nameof(handler));
			subscriptions.Subscribe(handler);
			return new Subscription(handler);
		}

		public static event EventHandler<T> Subscribers {
			add => subscriptions.Subscribe(value);
			remove => subscriptions.Unsubscribe(value);
		}

		public static void Send(object? sender, T e)
		{
			subscriptions.Raise(sender!, e);
		}

		sealed class Subscription : IDisposable
		{
			EventHandler<T>? handler;

			public Subscription(EventHandler<T> handler) => this.handler = handler;

			public void Dispose()
			{
				var value = Interlocked.Exchange(ref handler, null);
				if (value != null)
					subscriptions.Unsubscribe(value);
			}
		}
	}
}
