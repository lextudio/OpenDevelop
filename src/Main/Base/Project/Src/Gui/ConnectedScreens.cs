// Copyright (c) 2026 LeXtudio Inc.
// This code is distributed under the MIT license (for details please see \doc\license.txt)

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Gui
{
	/// <summary>The screens that are connected now. WPF itself names only the primary one and the rectangle around all of them.</summary>
	static class ConnectedScreens
	{
		/// <summary>The work areas of all screens, the primary one first, in the units of the window's position.</summary>
		public static IReadOnlyList<Rect> WorkAreas(Window window)
		{
			try {
				var areas = OperatingSystem.IsWindows() ? OfWindows(VisualTreeHelper.GetDpi(window))
					: OperatingSystem.IsMacOS() || OperatingSystem.IsLinux() ? OfOpenAvalon() : new List<Rect>();
				if (areas.Count > 0)
					return areas;
			} catch (Exception ex) {
				// The primary screen will do.
				LoggingService.Warn("The connected screens cannot be read", ex);
			}
			return new[] { SystemParameters.WorkArea };
		}

		// A method of its own, so that its types are looked up only where they are needed.
		[MethodImpl(MethodImplOptions.NoInlining)]
		static List<Rect> OfOpenAvalon()
			=> new System.Windows.Media.ProGPU.Platform.SilkNetWpfMonitorService().GetMonitors().OrderByDescending(screen => screen.IsPrimary)
				.Select(screen => {
					double scale = screen.UsesLogicalCoordinates || !(screen.DpiScale > 0) ? 1 : screen.DpiScale;
					return screen.WorkAreaWidth > 0 && screen.WorkAreaHeight > 0
						? new Rect(screen.WorkAreaX / scale, screen.WorkAreaY / scale, screen.WorkAreaWidth / scale, screen.WorkAreaHeight / scale)
						: new Rect(screen.X / scale, screen.Y / scale, Math.Max(0, screen.Width / scale), Math.Max(0, screen.Height / scale));
				})
				.Where(area => area.Width > 0 && area.Height > 0).ToList();

		// Windows counts in pixels over all screens, and WPF turns a position into pixels by the scale of the screen the window is on at that moment.
		static List<Rect> OfWindows(DpiScale scale)
		{
			var areas = new List<Rect>();
			EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) => {
				var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
				if (GetMonitorInfo(monitor, ref info)) {
					var work = info.Work;
					areas.Insert((info.Flags & Primary) != 0 ? 0 : areas.Count, new Rect(work.Left / scale.DpiScaleX, work.Top / scale.DpiScaleY,
						(work.Right - work.Left) / scale.DpiScaleX, (work.Bottom - work.Top) / scale.DpiScaleY));
				}
				return true;
			}, IntPtr.Zero);
			return areas;
		}

		const int Primary = 1;

		delegate bool MonitorCallback(IntPtr monitor, IntPtr deviceContext, IntPtr bounds, IntPtr data);

		[StructLayout(LayoutKind.Sequential)]
		struct NativeRect { public int Left, Top, Right, Bottom; }

		[StructLayout(LayoutKind.Sequential)]
		struct MonitorInfo { public int Size; public NativeRect Screen, Work; public int Flags; }

		[DllImport("user32.dll")]
		[return: MarshalAs(UnmanagedType.Bool)]
		static extern bool EnumDisplayMonitors(IntPtr deviceContext, IntPtr clip, MonitorCallback callback, IntPtr data);

		[DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
		[return: MarshalAs(UnmanagedType.Bool)]
		static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
	}
}
