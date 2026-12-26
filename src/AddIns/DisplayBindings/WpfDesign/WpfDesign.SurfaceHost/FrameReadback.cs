// Copyright (c) 2026 LeXtudio Inc. (https://www.lextudio.com)
// This code is distributed under the MIT license (for details please see \doc\license.txt)

using System;
using System.Threading.Tasks;

namespace ICSharpCode.WpfDesign.SurfaceHost
{
	/// <summary>Reads frames back from the GPU without waiting for longer than a limit.</summary>
	/// <remarks>The first readback of a process is slow, not blocked: it brings up the GPU device, which takes many
	/// seconds on a machine with few processors or no real GPU. It has a limit of its own. A readback that is late is waited for
	/// in the background, and until it ends no other may start, because it holds the device's lock.</remarks>
	internal sealed class FrameReadback
	{
		readonly TimeSpan firstLimit;
		readonly TimeSpan limit;
		volatile bool warm;
		volatile bool pending;
		volatile bool failed;

		public FrameReadback(TimeSpan firstLimit, TimeSpan limit)
		{
			this.firstLimit = firstLimit;
			this.limit = limit;
		}

		/// <summary>A late readback has not ended yet: nothing may be drawn.</summary>
		public bool IsPending => pending;

		/// <summary>A late readback ended with an error: another try would only cost the same wait again.</summary>
		public bool HasFailed => failed;

		/// <summary>A readback has brought its pixels, in time or late.</summary>
		public bool HasSucceeded => warm;

		/// <summary>Ends with the last late readback; ended when there was none.</summary>
		public Task LateReadback { get; private set; } = Task.CompletedTask;

		/// <summary>The pixels, or null when they did not come in time. An error of <paramref name="read"/> is thrown.</summary>
		public byte[]? Read(Func<byte[]> read)
		{
			var readback = Task.Run(read);
			if (Task.WaitAny(new Task[] { readback }, warm ? limit : firstLimit) == 0) {
				var pixels = readback.GetAwaiter().GetResult();
				warm = true;
				return pixels;
			}
			pending = true;
			LateReadback = readback.ContinueWith(task => {
				if (task.Exception == null)
					warm = true;
				else
					failed = true;
				pending = false;
			}, TaskScheduler.Default);
			return null;
		}
	}
}
