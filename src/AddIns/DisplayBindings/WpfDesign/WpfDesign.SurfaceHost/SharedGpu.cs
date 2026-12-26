// Copyright (c) 2026 LeXtudio Inc. (https://www.lextudio.com)
// This code is distributed under the MIT license (for details please see \doc\license.txt)

using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.ProGPU;
using System.Windows.Media.ProGPU.Composition.Mil;
using ProGPU.Backend;
using ProGPU.Scene;
using Silk.NET.WebGPU;

namespace ICSharpCode.WpfDesign.SurfaceHost;

/// <summary>The GPU device that all documents of this process draw with.</summary>
/// <remarks>The compiled shaders belong to the device. With one for each document, every page that was opened compiled them again,
/// which takes many seconds on Windows. Only used on the WPF thread, where all documents are drawn.</remarks>
sealed class SharedGpu
{
	// For tests: the draws, counted from 1, before which the device is reported lost.
	static readonly int[] lossesForTests = (Environment.GetEnvironmentVariable("OPENDEVELOP_WPF_LOSE_GPU_AT") ?? "")
		.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();

	WgpuContext? context;
	int draws;

	/// <summary>Reads the frames of the present device.</summary>
	public FrameReadback Readback { get; private set; } = NewReadback();

	static FrameReadback NewReadback() => new(TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(2));

	/// <summary>Whether the device is lost and a new one is worth a try: this one has worked. A new device that is lost before its first
	/// frame is not replaced, so a broken driver does not end in a loop. A late readback of the lost device must have ended.</summary>
	public bool CanReplaceDevice => Readback.HasSucceeded && !Readback.IsPending && context is { IsDeviceLost: true };

	/// <summary>The target to draw a document with: <paramref name="current"/>, or a new one when it has none or its device was
	/// replaced since.</summary>
	public ProGpuWpfCompositionTarget TargetFor(ProGpuWpfCompositionTarget? current)
	{
		if (CanReplaceDevice) {
			// The lost device is not disposed: other documents still have targets that belong to it.
			Console.Error.WriteLine("WpfDesign.SurfaceHost: the GPU device was lost; making a new one.");
			Readback = NewReadback();
			context = NewContext();
		}
		context ??= NewContext();
		if (lossesForTests.Contains(++draws))
			context.ReportDeviceLost(DeviceLostReason.Unknown, "Asked for by a test.");
		if (current != null && ReferenceEquals(current.Context, context))
			return current;
		current?.Dispose();
		return new ProGpuWpfCompositionTarget(context, new Compositor(context, TextureFormat.Rgba8Unorm, ProGpuWpfMultisampling.DefaultOptions),
			ownsContext: false, ownsCompositor: true) {
			// A target without a window has none, and draws nothing for an Image.
			WpfImageSourceAdapter = new WpfBitmapSourceImageAdapter(),
		};
	}

	static WgpuContext NewContext()
	{
		var context = new WgpuContext();
		context.Initialize(null);
		return context;
	}

	/// <summary>Disposes the target of a closed document. A readback that is still under way holds the device's lock, for up to 30 seconds:
	/// the other documents do not wait for it.</summary>
	public void Release(ProGpuWpfCompositionTarget target, WpfHeadlessDispatcher dispatcher)
	{
		if (!Readback.IsPending)
			Dispose();
		else
			_ = Readback.LateReadback.ContinueWith(_ => dispatcher.Dispatcher.BeginInvoke(Dispose), TaskScheduler.Default);

		void Dispose()
		{
			try {
				target.Dispose();
			} catch (Exception e) {
				Console.Error.WriteLine("WpfDesign.SurfaceHost: the GPU target of a closed document was not disposed: " + e);
			}
		}
	}
}
