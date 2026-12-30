// Copyright (c) 2026 LeXtudio Inc.
// This code is distributed under the MIT license (for details please see \doc\license.txt)

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

using AvalonDock.Controls;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>Keeps the docking marks over the docking area while a pad is dragged on a screen that is not at 100 %.</summary>
	/// <remarks>AvalonDock moves the window with the marks twice: through WPF, which is right, and by SetWindowPos with the same numbers,
	/// which are WPF's units and not pixels. Each such move brings the window nearer to the corner of the screen. The second move is
	/// refused here.</remarks>
	static class DockingMarksPosition
	{
		const int WindowPosChanging = 0x46; // WM_WINDOWPOSCHANGING
		const uint NoSize = 1, NoMove = 2; // SWP_NOSIZE, SWP_NOMOVE

		static readonly ConditionalWeakTable<OverlayWindow, object> known = new();

		public static void Connect()
		{
			if (!OperatingSystem.IsWindows())
				return;
			// The first layout is the first moment that a class handler sees the window with its handle.
			EventManager.RegisterClassHandler(typeof(OverlayWindow), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((sender, _) => {
				if (sender is OverlayWindow window && !known.TryGetValue(window, out object _)
				    && HwndSource.FromHwnd(new WindowInteropHelper(window).Handle) is { } source) {
					known.Add(window, source);
					source.AddHook((IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled) => {
						if (message == WindowPosChanging && IsScaled(window))
							RefuseMoveInUnits(window, lParam);
						return IntPtr.Zero;
					});
				}
			}));
		}

		static bool IsScaled(OverlayWindow window) => VisualTreeHelper.GetDpi(window).DpiScaleX != 1;

		static void RefuseMoveInUnits(OverlayWindow window, IntPtr lParam)
		{
			var move = Marshal.PtrToStructure<WindowPos>(lParam);
			if ((move.Flags & (NoSize | NoMove)) == NoSize && move.X == (int)window.Left && move.Y == (int)window.Top) {
				move.Flags |= NoMove;
				Marshal.StructureToPtr(move, lParam, false);
			}
		}

		[StructLayout(LayoutKind.Sequential)]
		struct WindowPos
		{
			public IntPtr Window, InsertAfter;
			public int X, Y, Width, Height;
			public uint Flags;
		}
	}
}
