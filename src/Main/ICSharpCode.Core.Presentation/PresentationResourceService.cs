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
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace ICSharpCode.Core.Presentation
{
	/// <summary>
	/// Creates WPF ImageSource objects from images in the ResourceService.
	/// </summary>
	public static class PresentationResourceService
	{
		static readonly Dictionary<string, ImageSource> imageCache = new Dictionary<string, ImageSource>();

		// VS2026 Image Library glyphs are exported with a monochrome base
		// (#202020 and friends) that the host is expected to recolor from the
		// active theme; left as-is they are invisible on the dark theme.
		//
		// Every recoloured glyph gets its OWN brushes, registered here so a theme switch can
		// repaint them in place. Two earlier attempts each failed one half of the problem:
		// sharing two mutable brushes across all glyphs died as soon as any icon was frozen,
		// because freezing an object freezes its whole Freezable subgraph and the shared
		// brushes went read-only ("Cannot set a property on object '#FF000000' ...");
		// rebuilding icons from cache on a theme switch could not repaint anything already on
		// screen, because a menu or toolbar holds its ImageSource and never asks again, so
		// Dark -> Light left most of the UI with unreadable dark glyphs. Per-icon brushes give
		// both: nothing is shared, so one frozen icon cannot poison another, and the instances
		// stay alive in the visual tree, so updating their Color repaints what the user sees.
		static Color themedForegroundColor = Colors.Black;
		static Color themedMutedColor = Colors.Gray;
		static bool themeColorsResolved;

		// Weak so an icon that is no longer cached or displayed can be collected. Accent is the
		// glyph's original saturated color for an accent brush (null for a gray one).
		static readonly List<(WeakReference<SolidColorBrush> Brush, bool Muted, Color? Accent)> themedBrushes =
			new List<(WeakReference<SolidColorBrush>, bool, Color?)>();

		static SolidColorBrush RegisterThemedBrush(bool muted)
		{
			var brush = new SolidColorBrush(muted ? themedMutedColor : themedForegroundColor);
			lock (themedBrushes)
				themedBrushes.Add((new WeakReference<SolidColorBrush>(brush), muted, null));
			return brush;
		}

		static SolidColorBrush RegisterAccentBrush(Color accent)
		{
			var brush = new SolidColorBrush(ThemedAccent(accent));
			lock (themedBrushes)
				themedBrushes.Add((new WeakReference<SolidColorBrush>(brush), false, accent));
			return brush;
		}

		// The library's saturated accents (#006CBF blue above all, also its red/green/amber) are
		// light-theme colors: on a dark background they read as too dark. VS's own dark icons keep
		// the hue and raise the lightness, so do the same - HSL lightness floor, dark theme only.
		const double DarkThemeAccentMinLightness = 0.65;

		static bool IsDarkTheme => (themedForegroundColor.R * 299 + themedForegroundColor.G * 587 + themedForegroundColor.B * 114) / 1000 > 0x80;

		static Color ThemedAccent(Color accent)
		{
			if (!IsDarkTheme)
				return accent;
			double r = accent.R / 255.0, g = accent.G / 255.0, b = accent.B / 255.0;
			double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
			double lightness = (max + min) / 2;
			if (lightness >= DarkThemeAccentMinLightness)
				return accent;
			double delta = max - min;
			double saturation = delta / (1 - Math.Abs(2 * lightness - 1));
			double hue = max == r ? 60 * (((g - b) / delta) % 6)
				: max == g ? 60 * ((b - r) / delta + 2)
				: 60 * ((r - g) / delta + 4);
			if (hue < 0)
				hue += 360;
			double chroma = (1 - Math.Abs(2 * DarkThemeAccentMinLightness - 1)) * saturation;
			double x = chroma * (1 - Math.Abs(hue / 60 % 2 - 1));
			double m = DarkThemeAccentMinLightness - chroma / 2;
			(double r1, double g1, double b1) = hue < 60 ? (chroma, x, 0.0) : hue < 120 ? (x, chroma, 0.0)
				: hue < 180 ? (0.0, chroma, x) : hue < 240 ? (0.0, x, chroma)
				: hue < 300 ? (x, 0.0, chroma) : (chroma, 0.0, x);
			return Color.FromArgb(accent.A, ToByte(r1 + m), ToByte(g1 + m), ToByte(b1 + m));
		}

		static byte ToByte(double channel) => (byte)Math.Round(Math.Clamp(channel, 0, 1) * 255);

		/// <summary>Count of registered brushes, used to tell whether a glyph was recoloured.</summary>
		static int ThemedBrushCount {
			get { lock (themedBrushes) return themedBrushes.Count; }
		}

		static readonly IReadOnlyDictionary<string, string> xamlResourceAliases = new Dictionary<string, string> {
			{ "Icons.16x16.Error", "BuildErrorList" },
			// Forms designer Format menu: the VS 2026 library names these commands differently.
			{ "Icons.16x16.FormsDesigner.AlignCenters", "AlignCenter" },
			{ "Icons.16x16.FormsDesigner.EqualizeHorizontalSpace", "DistributeHorizontalCenter" },
			{ "Icons.16x16.FormsDesigner.EqualizeVerticalSpace", "DistributeVerticalCenter" },
			{ "Icons.16x16.FormsDesigner.MakeSameWidth", "AlignHorizontalStretch" },
			{ "Icons.16x16.FormsDesigner.MakeSameSize", "AutoSizeStretch" },
			{ "Icons.16x16.FormsDesigner.SizeToGrid", "GridGuide" },
			// The toolbox "Pointer" row: VS draws it with the Cursor glyph; there is no Pointer icon.
			{ "Icons.16x16.FormsDesigner.PointerIcon", "Cursor" },
			{ "Icons.16x16.Warning", "StatusWarning" },
			{ "Icons.16x16.Information", "StatusInformation" },
			{ "Icons.16x16.Question", "HelpApplication" },
			{ "Icons.16x16.Print", "Print" },
			{ "Icons.16x16.PreView", "PrintPreview" },
			{ "Icons.16x16.CancelIcon", "Stop" },
			{ "Icons.16x16.FindNextIcon", "FindNext" },
			{ "Icons.16x16.ReplaceIcon", "FindinFiles" },
			{ "Icons.16x16.CommentRegion", "CommentCode" },
			{ "Icons.16x16.SelectionArrow", "Run" },
			{ "Icons.16x16.DeleteHistory", "ClearWindowContent" },
			{ "Icons.16x16.BrowserBefore", "Backward" },
			{ "Icons.16x16.BrowserAfter", "Forward" },
			{ "Icons.16x16.BrowserCancel", "Stop" },
			{ "Icons.16x16.BrowserHome", "Home" },
			{ "Icons.16x16.BrowserWindow", "Application" },
			{ "Icons.22x22.Browser", "Application" },
			{ "Icons.16x16.WebSearchIcon", "FindinFiles" },
			{ "ProjectBrowser.Toolbar.Refresh", "Refresh" },
			{ "ProjectBrowser.SolutionFolder.CreateNew", "NewFolder" },
			{ "ProjectBrowser.CodeBehind", "CSFile" },
			{ "PadIcons.ProjectBrowser", "SolutionFolderSwitch" },
			{ "PadIcons.ClassBrowser", "Class" },
			{ "PadIcons.Toolbar", "Settings" },
			{ "PadIcons.ErrorList", "BuildErrorList" },
			{ "PadIcons.TaskList", "TaskList" },
			{ "PadIcons.Output", "Output" },
			{ "PadIcons.FileBrowser", "FolderOpen" },
			{ "PadIcons.FindResults", "FindinFiles" },
			{ "PadIcons.Bookmarks", "Bookmark" },
			{ "PadIcons.DefinitionView", "Method" },
			{ "PadIcons.BreakPoints", "BreakpointEnable" },
			{ "PadIcons.CallStack", "Thread" },
			{ "PadIcons.LoadedModules", "Library" },
			{ "PadIcons.Threads", "Thread" },
			{ "PadIcons.ParallelStacks", "ParallelCallStack" },
			{ "PadIcons.ParallelWatch", "Watch" },
			{ "PadIcons.Memory", "MemoryWindow" },
			{ "PadIcons.Registers", "RegistersWindow" },
			{ "PadIcons.Snapshots", "Camera" },
			{ "PadIcons.Disassembly", "DisassemblyWindow" },
			{ "PadIcons.LocalVariables", "LocalVariable" },
			{ "PadIcons.Watches", "Watch" },
			{ "Bookmarks.GotoPrev", "PreviousBookmark" },
			{ "Bookmarks.GotoNext", "NextBookmark" },
			{ "Bookmarks.PrevBreakpoint", "PreviousBookmark" },
			{ "Bookmarks.NextBreakpoint", "NextBookmark" },
			{ "Bookmarks.EnableDisableAll", "BreakpointDisable" },
			{ "Bookmarks.DisableAllBreakpoints", "BreakpointDisable" },
			{ "Bookmarks.DeleteMark", "ClearBookmark" },
			{ "Bookmarks.DeleteAllMarks", "ClearBookmark" },
			{ "Bookmarks.DeleteAllBreakpoints", "ClearBookmark" },
			{ "Icons.16x16.TextFileIcon", "TextFile" },
			{ "Icons.16x16.XMLFileIcon", "XMLFile" },
			{ "Icons.16x16.HTMLIcon", "HTMLFile" },
			{ "Icons.16x16.CSSIcon", "StyleSheet" },
			{ "Icons.16x16.ResourceFileIcon", "ResourceSymbols" },
			{ "Icons.16x16.StrongNameKeyFileIcon", "Key" },
			{ "Icons.16x16.Debug.Assembly", "Assembly" },
			{ "Icons.16x16.WatchAdd", "Watch" },
			{ "Icons.16x16.WatchDelete", "DeleteWatch" },
			{ "Icons.16x16.WatchesDelete", "ClearWindowContent" },
			{ "C#.FileIcon", "CSFile" },
			{ "C#.ProjectIcon", "CS" },
			{ "VB.FileIcon", "VB" },
			{ "VB.ProjectIcon", "VB" },
			{ "F#.FileIcon", "FS" },
			{ "F#.ProjectIcon", "FS" },
			{ "TextTemplate.ProjectBrowser.File", "TextFile" },
			{ "TypeScript.ProjectBrowser.File", "JSScript" },
			{ "TypeScript.Template.EmptyFile", "JSScript" },
			{ "C#.File.MvcRazorFile.Small", "CSRazorFile" },
			{ "VBNet.File.MvcRazorFile.Small", "VBRazorFile" },
			{ "ILSpy", "Assembly" }
		};
		static readonly IReadOnlyDictionary<string, string> xamlResourceMap = new Dictionary<string, string> {
			{ "ProjectBrowser.LinkedFileOverlay", "Resources/OpenDevelop/LinkedFileBadge_16x.xaml" },
			// Unit Tests Pad result icons (Visual Studio Test Explorer semantics).
			{ "UnitTesting.Status.NotRun", "Resources/VS2026/StatusAlert/StatusAlertOutline_16x.xaml" },
			{ "UnitTesting.Status.Passed", "Resources/VS2026/StatusOK/StatusOK_16x.xaml" },
			{ "UnitTesting.Status.Failed", "Resources/VS2026/StatusCriticalError/StatusCriticalError_16x.xaml" },
			{ "UnitTesting.Status.Skipped", "Resources/VS2026/StatusWarning/StatusWarning_16x.xaml" },
			// Shared widgets.
			{ "Widgets.ZoomIn", "Resources/VS2026/ZoomIn/ZoomIn_16x.xaml" },
			{ "Widgets.ZoomOut", "Resources/VS2026/ZoomOut/ZoomOut_16x.xaml" },
			// Designer and editor affordances.
			{ "WpfDesigner.StatusCriticalError", "Resources/VS2026/StatusCriticalError/StatusCriticalError_16x.xaml" },
			{ "AvalonEdit.ContextActions", "Resources/VS2026/Lightbulb/Lightbulb_16x.xaml" },
			// AddIn Manager.
			{ "AddInManager.Installed", "Resources/VS2026/StatusOK/StatusOK_16x.xaml" },
			{ "AddInManager.Warning", "Resources/VS2026/StatusWarning/StatusWarning_16x.xaml" },
			// Profiler report toolbars. Glyphs follow the Visual Studio profiler's own choices where the
			// image library has them (call tree, function, thread, filter, find) and the nearest
			// neighbour where it has none (flame graph, just my code, blocked samples).
			{ "Profiler.CallTree", "Resources/VS2026/TreeView/TreeView_16x.xaml" },
			{ "Profiler.BottomUp", "Resources/VS2026/CallFrom/CallFrom_16x.xaml" },
			{ "Profiler.Functions", "Resources/VS2026/Method/Method_16x.xaml" },
			{ "Profiler.CallerCallee", "Resources/VS2026/Relationship/Relationship_16x.xaml" },
			{ "Profiler.FlameGraph", "Resources/VS2026/Timeline/Timeline_16x.xaml" },
			{ "Profiler.RingDiagram", "Resources/VS2026/Ellipse/Ellipse_16x.xaml" },
			{ "Profiler.JustMyCode", "Resources/VS2026/User/User_16x.xaml" },
			{ "Profiler.IncludeBlocked", "Resources/VS2026/Pause/Pause_16x.xaml" },
			{ "Profiler.Thread", "Resources/VS2026/Thread/Thread_16x.xaml" },
			{ "Profiler.ExpandHotPath", "Resources/VS2026/ExpandAll/ExpandAll_16x.xaml" },
			{ "Profiler.CollapseAll", "Resources/VS2026/CollapseAll/CollapseAll_16x.xaml" },
			{ "Profiler.ShowWholeCapture", "Resources/VS2026/FitToScreen/FitToScreen_16x.xaml" },
			{ "Profiler.Find", "Resources/VS2026/Search/Search_16x.xaml" },
			{ "Profiler.FindNext", "Resources/VS2026/Next/Next_16x.xaml" },
			{ "Profiler.FindPrevious", "Resources/VS2026/Previous/Previous_16x.xaml" },
			{ "Profiler.Close", "Resources/VS2026/Close/Close_16x.xaml" },
			{ "Profiler.Export", "Resources/VS2026/Export/Export_16x.xaml" },
			{ "Profiler.Counters", "Resources/VS2026/Timer/Timer_16x.xaml" },
			{ "Profiler.Copy", "Resources/VS2026/Copy/Copy_16x.xaml" },
			{ "Profiler.Filter", "Resources/VS2026/Filter/Filter_16x.xaml" },
			{ "Profiler.Compare", "Resources/VS2026/SwitchSourceOrTarget/SwitchSourceOrTarget_16x.xaml" },
			{ "Profiler.Stop", "Resources/VS2026/Stop/Stop_16x.xaml" },
			{ "AddInManager.Search", "Resources/VS2026/Search/Search_16x.xaml" },
			{ "AddInManager.Previous", "Resources/VS2026/Previous/Previous_16x.xaml" },
			{ "AddInManager.Next", "Resources/VS2026/Next/Next_16x.xaml" },
			{ "AddInManager.Package", "Resources/VS2026/Package/Package_16x.xaml" },
			{ "AddInManager.AddIn", "Resources/VS2026/AddIn/AddIn_16x.xaml" },
			{ "AddInManager.Extension", "Resources/VS2026/Extension/Extension_16x.xaml" },
			// Data tools.
			{ "Data.Error", "Resources/VS2026/StatusCriticalError/StatusCriticalError_16x.xaml" },
			{ "Data.Warning", "Resources/VS2026/StatusWarning/StatusWarning_16x.xaml" },
			{ "Data.Refresh", "Resources/VS2026/Refresh/Refresh_16x.xaml" },
			{ "Data.Database", "Resources/VS2026/Database/Database_16x.xaml" },
			{ "Data.ConnectToDatabase", "Resources/VS2026/ConnectToDatabase/ConnectToDatabase_16x.xaml" },
			{ "Data.Table", "Resources/VS2026/Table/Table_16x.xaml" },
			{ "Data.Column", "Resources/VS2026/DatabaseColumn/DatabaseColumn_16x.xaml" },
			{ "Data.ForeignKey", "Resources/VS2026/ForeignKey/ForeignKey_16x.xaml" },
			{ "Data.Key", "Resources/VS2026/Key/Key_16x.xaml" },
			{ "Data.StoredProcedure", "Resources/VS2026/DatabaseStoredProcedure/DatabaseStoredProcedure_16x.xaml" },
			// QuickClassBrowser icons (RoslynSymbolIcons).
			{ "Icons.16x16.Class", "Resources/VS2026/Class/Class_16x.xaml" },
			{ "Icons.16x16.Interface", "Resources/VS2026/Interface/Interface_16x.xaml" },
			{ "Icons.16x16.Struct", "Resources/VS2026/Structure/Structure_16x.xaml" },
			{ "Icons.16x16.Enum", "Resources/VS2017/Enumerator/Enumerator_16x.xaml" },
			{ "Icons.16x16.Delegate", "Resources/VS2026/Delegate/Delegate_16x.xaml" },
			{ "Icons.16x16.Method", "Resources/VS2026/Method/Method_16x.xaml" },
			{ "Icons.16x16.ExtensionMethod", "Resources/VS2026/ExtensionMethod/ExtensionMethod_16x.xaml" },
			{ "Icons.16x16.Operator", "Resources/VS2026/Operator/Operator_16x.xaml" },
			{ "Icons.16x16.Property", "Resources/VS2026/Property/Property_16x.xaml" },
			{ "Icons.16x16.GroupBy", "Resources/VS2026/GroupBy/GroupBy_16x.xaml" },
			{ "Icons.16x16.SortAscending", "Resources/VS2026/SortAscending/SortAscending_16x.xaml" },
			{ "Icons.16x16.Settings", "Resources/VS2026/Settings/Settings_16x.xaml" },
			{ "Icons.16x16.Filter", "Resources/VS2026/Filter/Filter_12x_16x.xaml" },
			{ "Icons.16x16.Clear", "Resources/VS2026/Close/Close_16x.xaml" },
			{ "Icons.16x16.Search", "Resources/VS2026/Search/Search_16x.xaml" },
			{ "Icons.16x16.FitToScreen", "Resources/VS2026/FitToScreen/FitToScreen_16x.xaml" },
			{ "Icons.16x16.GridGuide", "Resources/VS2026/GridGuide/GridGuide_16x.xaml" },
			{ "Icons.16x16.DarkTheme", "Resources/VS2026/DarkTheme/DarkTheme_16x.xaml" },
			{ "Icons.16x16.Field", "Resources/VS2026/Field/Field_16x.xaml" },
			{ "Icons.16x16.Event", "Resources/VS2026/Event/Event_16x.xaml" },
			{ "Icons.16x16.Parameter", "Resources/VS2026/Parameter/Parameter_16x.xaml" },
			{ "Icons.16x16.Local", "Resources/VS2026/LocalVariable/LocalVariable_16x.xaml" },
			// Symbol kinds a language server names and the library has no icon of its own for.
			{ "Icons.16x16.Function", "Resources/VS2026/Method/Method_16x.xaml" },
			{ "Icons.16x16.Constructor", "Resources/VS2026/Method/Method_16x.xaml" },
			{ "Icons.16x16.Variable", "Resources/VS2026/LocalVariable/LocalVariable_16x.xaml" },
			{ "Icons.16x16.NameSpace", "Resources/VS2026/Namespace/Namespace_16x.xaml" },
			{ "Icons.16x16.Indexer", "Resources/VS2017/Indexer/Indexer_16x.xaml" },
			{ "Icons.16x16.Literal", "Resources/VS2026/Literal/Literal_16x.xaml" },
			{ "Icons.16x16.Keyword", "Resources/VS2026/IntelliSenseKeyword/IntelliSenseKeyword_16x.xaml" },

			{ "Icons.16x16.NewDocumentIcon", "Resources/VS2017/NewFile/NewFile_16x.xaml" },
			{ "Icons.16x16.NewProjectIcon", "Resources/VS2026/CS/CS_ProjectSENode_16x.xaml" },
			{ "Icons.16x16.SolutionIcon", "Resources/VS2026/SolutionFolderSwitch/SolutionFolderSwitch_16x.xaml" },
			{ "Icons.16x16.MiscFiles", "Resources/VS2026/Document/Document_16x.xaml" },
			{ "Icons.16x16.OpenFileIcon", "Resources/VS2026/OpenFile/OpenFile_16x.xaml" },
			{ "Icons.16x16.OpenProjectIcon", "Resources/VS2026/ProjectFolderOpen/ProjectFolderOpen_16x.xaml" },
			{ "Icons.16x16.SaveIcon", "Resources/VS2026/Save/Save_16x.xaml" },
			{ "Icons.16x16.SaveAllIcon", "Resources/VS2026/SaveAll/SaveAll_16x.xaml" },
			{ "Icons.16x16.CutIcon", "Resources/VS2026/Cut/Cut_16x.xaml" },
			{ "Icons.16x16.CopyIcon", "Resources/VS2026/Copy/Copy_16x.xaml" },
			{ "Icons.16x16.PasteIcon", "Resources/VS2026/Paste/Paste_16x.xaml" },
			{ "Icons.16x16.DeleteIcon", "Resources/VS2026/Remove/Remove_16x.xaml" },
			{ "Icons.16x16.UndoIcon", "Resources/VS2026/Undo/Undo_16x.xaml" },
			{ "Icons.16x16.RedoIcon", "Resources/VS2026/Redo/Redo_16x.xaml" },
			{ "Icons.16x16.BuildCombine", "Resources/VS2026/BuildSolution/BuildSolution_16x.xaml" },
			{ "Icons.16x16.BuildCurrentSelectedProject", "Resources/VS2026/BuildSelection/BuildSelection_16x.xaml" },
			{ "Icons.16x16.RunProgramIcon", "Resources/VS2026/Run/Run_16x.xaml" },
			{ "Icons.16x16.RunAllIcon", "Resources/VS2026/RunTest/RunTest_16x.xaml" },
			{ "Icons.16x16.Debug.Bug", "Resources/VS2026/Bug/Bug_16x.xaml" },
			{ "Icons.16x16.Debug.StartWithoutDebugging", "Resources/VS2017/StartWithoutDebug/StartWithoutDebug_16x.xaml" },
			{ "Icons.16x16.Debug.Continue", "Resources/VS2026/Run/Run_16x.xaml" },
			{ "Icons.16x16.Debug.Break", "Resources/VS2026/Pause/Pause_16x.xaml" },
			{ "Icons.16x16.Debug.StopProcess", "Resources/VS2026/Stop/Stop_16x.xaml" },
			{ "Icons.16x16.StopProcess", "Resources/VS2026/Stop/Stop_16x.xaml" },
			{ "Icons.16x16.Debug.StepOver", "Resources/VS2026/StepOver/StepOver_16x.xaml" },
			{ "Icons.16x16.Debug.StepInto", "Resources/VS2026/StepIn/StepIn_16x.xaml" },
			{ "Icons.16x16.Debug.StepOut", "Resources/VS2026/StepOut/StepOut_16x.xaml" },
			{ "Icons.16x16.NavigateBack", "Resources/VS2026/Backward/Backward_16x.xaml" },
			{ "Icons.16x16.NavigateForward", "Resources/VS2026/Forward/Forward_16x.xaml" },
			{ "Icons.16x16.FindIcon", "Resources/VS2026/FindinFiles/FindinFiles_16x.xaml" },
			{ "Icons.16x16.FindInFiles", "Resources/VS2026/FindinFiles/FindinFiles_16x.xaml" },
			{ "Icons.16x16.BrowserRefresh", "Resources/VS2026/Refresh/Refresh_16x.xaml" },
			{ "Icons.16x16.PropertiesIcon", "Resources/VS2026/Property/Property_16x.xaml" },
			{ "ProjectBrowser.Toolbar.ShowHiddenFiles", "Resources/VS2026/ShowAllFiles/ShowAllFiles_16x.xaml" },
			{ "Icons.16x16.NewFolderIcon", "Resources/VS2026/Folder/Folder_16x.xaml" },
			{ "Icons.16x16.ClosedFolderBitmap", "Resources/VS2026/Folder/Folder_16x.xaml" },
			{ "Icons.16x16.OpenFolderBitmap", "Resources/VS2026/FolderOpen/FolderOpen_16x.xaml" },
			{ "Icons.16x16.HelpIcon", "Resources/VS2026/HelpApplication/HelpApplication_16x.xaml" },
			{ "Icons.16x16.CloseFileIcon", "Resources/VS2026/Close/Close_16x.xaml" },
			{ "Icons.16x16.CloseAllDocuments", "Resources/VS2026/Close/Close_16x.xaml" },
			{ "Icons.16x16.FullScreen", "Resources/VS2026/ExtendToFullScreen/ExtendToFullScreen_16x.xaml" },
			{ "Icons.16x16.NextWindowIcon", "Resources/VS2026/NewWindow/NewWindow_16x.xaml" },
			{ "Icons.16x16.PrevWindowIcon", "Resources/VS2026/NewWindow/NewWindow_16x.xaml" },
			{ "Icons.16x16.AboutIcon", "Resources/VS2026/UIAboutBox/UIAboutBox_16x.xaml" },
			{ "Icons.16x16.LowerToUpperCase", "Resources/VS2026/TextFile/TextFile_16x.xaml" },
			{ "Icons.16x16.UpperToLowerCase", "Resources/VS2026/TextFile/TextFile_16x.xaml" },
			{ "Icons.16x16.ArrowUp", "Resources/VS2026/PreviousBookmark/PreviousBookmark_16x.xaml" },
			{ "Icons.16x16.ArrowDown", "Resources/VS2026/NextBookmark/NextBookmark_16x.xaml" },
			{ "Icons.16x16.CombineIcon", "Resources/VS2026/SolutionFolderSwitch/SolutionFolderSwitch_16x.xaml" },
			{ "Icons.16x16.Workspace", "Resources/VS2026/SolutionFolderSwitch/SolutionFolderSwitch_16x.xaml" },
			{ "Icons.16x16.AssemblyError", "Resources/VS2026/Assembly/Assembly_16x.xaml" },
			{ "Icons.16x16.AssemblyUnpinned", "Resources/VS2026/Assembly/Assembly_16x.xaml" },

			// Solution Explorer file-type icons (SolutionExplorerIconService). Folder names here
			// match the VS2017 Image Library base names 1:1.
			{ "Icons.16x16.CSFile", "Resources/VS2026/CSFile/CSFile_16x.xaml" },
			{ "Icons.16x16.CSSourceFile", "Resources/VS2026/CSSourceFile/CSSourceFile_16x.xaml" },
			{ "Icons.16x16.Control", "Resources/VS2026/Control/Control_16x.xaml" },
			{ "Icons.16x16.JSONFile", "Resources/VS2026/JSONFile/JSONFile_16x.xaml" },
			{ "Icons.16x16.XMLFile", "Resources/VS2026/XMLFile/XMLFile_16x.xaml" },
			{ "Icons.16x16.HTMLFile", "Resources/VS2026/HTMLFile/HTMLFile_16x.xaml" },
			{ "Icons.16x16.StyleSheet", "Resources/VS2026/StyleSheet/StyleSheet_16x.xaml" },
			{ "Icons.16x16.JSScript", "Resources/VS2026/JSScript/JSScript_16x.xaml" },
			{ "Icons.16x16.MarkdownFile", "Resources/VS2026/MarkdownFile/MarkdownFile_16x.xaml" },
			{ "Icons.16x16.SQLFile", "Resources/VS2017/SQLFile/SQLFile_16x.xaml" },
			{ "Icons.16x16.ResourceSymbols", "Resources/VS2026/ResourceSymbols/ResourceSymbols_16x.xaml" },
			{ "Icons.16x16.SettingsFile", "Resources/VS2026/SettingsFile/SettingsFile_16x.xaml" },
			{ "Icons.16x16.TextFile", "Resources/VS2026/TextFile/TextFile_16x.xaml" },
			{ "Icons.16x16.Image", "Resources/VS2026/Image/Image_16x.xaml" },
			{ "Icons.16x16.CSRazorFile", "Resources/VS2026/CSRazorFile/CSRazorFile_16x.xaml" },
			{ "Icons.16x16.ASPXFile", "Resources/VS2026/ASPXFile/ASPXFile_16x.xaml" },
			{ "Icons.16x16.MasterPage", "Resources/VS2026/MasterPage/MasterPage_16x.xaml" },
			{ "Icons.16x16.SkinFile", "Resources/VS2026/SkinFile/SkinFile_16x.xaml" },
			{ "Icons.16x16.Manifest", "Resources/VS2026/Manifest/Manifest_16x.xaml" },
			{ "Icons.16x16.BinaryFile", "Resources/VS2026/BinaryFile/BinaryFile_16x.xaml" },
			{ "Icons.16x16.VBFile", "Resources/VS2026/VB/VB_16x.xaml" },
			{ "Icons.16x16.FSFile", "Resources/VS2026/FS/FS_FileSENode_16x.xaml" },
			{ "Icons.16x16.CPPSourceFile", "Resources/VS2026/CPPSourceFile/CPPSourceFile_16x.xaml" },
			{ "Icons.16x16.CPPHeaderFile", "Resources/VS2026/CPPHeaderFile/CPPHeaderFile_16x.xaml" },
			{ "Icons.16x16.CSClassLibrary", "Resources/VS2026/CSClassLibrary/CSClassLibrary_16x.xaml" },
			{ "Icons.16x16.SolutionFolderSwitch", "Resources/VS2026/SolutionFolderSwitch/SolutionFolderSwitch_16x.xaml" },

			// Solution Explorer CPS/reference-tree node icons.
			{ "Icons.16x16.Reference", "Resources/VS2026/Reference/Reference_16x.xaml" },
			{ "Icons.16x16.Library", "Resources/VS2026/Library/Library_16x.xaml" },
			{ "Icons.16x16.Assembly", "Resources/VS2026/Assembly/Assembly_16x.xaml" },
			{ "Icons.16x16.Analyzers", "Resources/VS2026/CodeAnalysisWindow/CodeAnalysisWindow_16x.xaml" },
			{ "Icons.16x16.Frameworks", "Resources/VS2026/MSNETFrameworkDependencies/MSNETFrameworkDependencies_16x.xaml" },
			{ "Icons.16x16.Application", "Resources/VS2026/Application/Application_16x.xaml" },
			{ "Icons.16x16.Component", "Resources/VS2026/Component/Component_16x.xaml" },

			// Output Pad toolbar icons.
			{ "OutputPad.Toolbar.ClearOutputWindow", "Resources/VS2026/ClearWindowContent/ClearWindowContent_16x.xaml" },
			{ "OutputPad.Toolbar.ToggleWordWrap", "Resources/VS2026/WordWrap/WordWrap_16x.xaml" },

			// Unit Tests Pad toolbar icons.
			{ "Icons.16x16.OpenCollection", "Resources/VS2026/ExpandAll/ExpandAll_16x.xaml" },
			{ "Icons.16x16.Collection", "Resources/VS2026/CollapseAll/CollapseAll_16x.xaml" },
			{ "Icons.16x16.Options", "Resources/VS2026/Settings/Settings_16x.xaml" },
			{ "PadIcons.NUnitTest", "Resources/VS2026/Test/Test_16x.xaml" },

			// Code Coverage Pad icons.
			{ "CodeCoverage.Icons.16x16.Pad", "Resources/VS2026/CodeCoverage/CodeCoverage_16x.xaml" },
			{ "CodeCoverage.Icons.16x16.File", "Resources/VS2026/CodeCoverage/CodeCoverage_16x.xaml" },
			{ "CodeCoverage.Icons.16x16.Run", "Resources/VS2026/CodeCoverage/CodeCoverage_16x.xaml" },

			// Version control context-menu icons.
			{ "Svn.Commit", "Resources/VS2026/Commit/Commit_16x.xaml" },
			{ "Svn.Diff", "Resources/VS2017/Compare/Compare_16x.xaml" },

			// IconBarMargin/Bookmark margin icons (breakpoints, bookmarks).
			// Mapped via "Bookmarks.*" resource name used by BreakpointBookmark / BookmarkBase.
			{ "Bookmarks.Breakpoint", "Resources/VS2026/Breakpoint/BreakpointEnable_16x.xaml" },
			{ "Bookmarks.BreakpointConditional", "Resources/VS2026/Breakpoint/BreakpointEnable_16x.xaml" },
			{ "Bookmarks.DisabledBreakpoint", "Resources/VS2026/Breakpoint/BreakpointDisable_16x.xaml" },
			{ "Bookmarks.UnhealthyBreakpoint", "Resources/VS2026/BreakpointBound/BreakpointBound_16x.xaml" },
			{ "Bookmarks.UnhealthyBreakpointConditional", "Resources/VS2026/BreakpointBound/BreakpointBound_16x.xaml" },
			{ "Bookmarks.CurrentLine", "Resources/VS2026/CurrentInstructionPointer/CurrentInstructionPointer_16x.xaml" },
			{ "Bookmarks.PrevBreakpoint", "Resources/VS2026/Bookmark/PreviousBookmark_16x.xaml" },
			{ "Bookmarks.NextBreakpoint", "Resources/VS2026/Bookmark/NextBookmark_16x.xaml" },
			{ "Bookmarks.EnableDisableAll", "Resources/VS2026/Breakpoint/BreakpointDisable_16x.xaml" },
			{ "Bookmarks.DisableAllBreakpoints", "Resources/VS2026/Breakpoint/BreakpointDisable_16x.xaml" },
			{ "Bookmarks.DeleteMark", "Resources/VS2026/Bookmark/ClearBookmark_16x.xaml" },
			{ "Bookmarks.DeleteAllMarks", "Resources/VS2026/Bookmark/ClearBookmark_16x.xaml" },
			{ "Bookmarks.DeleteAllBreakpoints", "Resources/VS2026/Bookmark/ClearBookmark_16x.xaml" },
			{ "Bookmarks.ToggleMark", "Resources/VS2026/Bookmark/Bookmark_16x.xaml" },
			{ "Bookmarks.GotoPrevInFile", "Resources/VS2026/Bookmark/PreviousBookmark_16x.xaml" },
			{ "Bookmarks.GotoNextInFile", "Resources/VS2026/Bookmark/NextBookmark_16x.xaml" },
			{ "Bookmarks.ClearAll", "Resources/VS2026/Bookmark/ClearBookmark_16x.xaml" },
			{ "PadIcons.BreakPoints", "Resources/VS2026/Breakpoint/BreakpointEnable_16x.xaml" }
		};
		static readonly IResourceService resourceService;
		
		static PresentationResourceService()
		{
			resourceService = ServiceSingleton.GetRequiredService<IResourceService>();
			resourceService.LanguageChanged += OnLanguageChanged;
		}
		
		static void OnLanguageChanged(object sender, EventArgs e)
		{
			lock (imageCache) {
				imageCache.Clear();
			}
		}
		
		/// <summary>
		/// Creates a new System.Windows.Controls.Image object containing the image with the
		/// specified resource name.
		/// </summary>
		/// <param name="name">
		/// The name of the requested bitmap.
		/// </param>
		/// <exception cref="ResourceNotFoundException">
		/// Is thrown when the GlobalResource manager can't find a requested resource.
		/// </exception>
		[Obsolete("Use SD.ResourceService.GetImage(name).CreateImage() instead, or just create the image manually")]
		public static System.Windows.Controls.Image GetImage(string name)
		{
			return new System.Windows.Controls.Image {
				Source = GetImageSource(name)
			};
		}
		
		/// <summary>
		/// Returns an ImageSource from the resource database, it handles localization
		/// transparent for the user.
		/// </summary>
		/// <param name="name">
		/// The name of the requested bitmap.
		/// </param>
		/// <returns>The image, or null if no resource is registered under <paramref name="name"/>.</returns>
		public static ImageSource GetImageSource(string name)
		{
			if (resourceService == null)
				throw new ArgumentNullException("resourceService");
			lock (imageCache) {
				ImageSource imageSource;
				if (imageCache.TryGetValue(name, out imageSource))
					return imageSource;
				if (TryGetXamlImageSource(name, out imageSource)) {
					imageCache[name] = imageSource;
					return imageSource;
				}
				return null;
			}
		}

		/// <summary>
		/// Loads a fresh, uncached copy of the named icon in the current theme's colors. For an
		/// icon that will be frozen by its consumer - anything stored in
		/// <c>Application.Resources</c>, which WPF freezes on first read - and therefore cannot
		/// follow <see cref="RefreshThemeColors"/>: the consumer re-loads it after each theme
		/// switch instead of sharing the cached instance, which freezing would take out of the
		/// repaint for every other user too.
		/// </summary>
		public static ImageSource LoadThemedImageSource(string name)
		{
			if (resourceService == null)
				throw new ArgumentNullException("resourceService");
			EnsureThemeColors();
			return TryGetXamlImageSource(name, out var imageSource) ? imageSource : null;
		}

		/// <summary>
		/// Compatibility wrapper for old callers. New code should use <see cref="GetImageSource"/>.
		/// </summary>
		public static ImageSource GetBitmapSource(string name)
		{
			return GetImageSource(name);
		}

		static bool TryGetXamlImageSource(string name, out ImageSource imageSource)
		{
			string resourcePath = GetXamlResourcePath(name);
			if (resourcePath == null) {
				imageSource = null;
				return false;
			}
			// Asking WPF for a file that is not there throws. The designers ask for an icon by the name of any type, a control of the user too.
			if (!resourceFiles.Value.Contains(resourcePath)) {
				LoggingService.Warn("There is no XAML icon '" + name + "' ('" + resourcePath + "').");
				imageSource = null;
				return false;
			}
			
			var themedBrushesBeforeLoad = ThemedBrushCount;
			try {
				using (Stream stream = OpenXamlIconStream(resourcePath)) {
					if (stream == null) {
						imageSource = null;
						return false;
					}
					imageSource = LoadXamlImageSource(stream);
				}
				if (imageSource == null)
					return false;
				// An icon holding theme brushes must stay mutable, or the brushes freeze with it
				// and can never follow a theme switch. Whether this glyph was recoloured is
				// decided by whether loading it registered any brush - exact, unlike walking the
				// drawing tree looking for them, which missed cases such as an OpacityMask.
				if (ThemedBrushCount == themedBrushesBeforeLoad)
					imageSource.Freeze();
				return true;
			} catch (Exception ex) {
				LoggingService.Warn("Could not load XAML icon '" + name + "' from '" + resourcePath + "'.", ex);
				imageSource = null;
				return false;
			}
		}

		/// <summary>The paths of this assembly's resource files.</summary>
		static readonly Lazy<HashSet<string>> resourceFiles = new Lazy<HashSet<string>>(() => {
			var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var assembly = typeof(PresentationResourceService).Assembly;
			using (var reader = new System.Resources.ResourceReader(assembly.GetManifestResourceStream(assembly.GetName().Name + ".g.resources"))) {
				for (var entries = reader.GetEnumerator(); entries.MoveNext(); )
					paths.Add((string)entries.Key);
			}
			return paths;
		});

		static Stream OpenXamlIconStream(string resourcePath)
		{
			var resourceUri = new Uri("pack://application:,,,/ICSharpCode.Core.Presentation;component/" + resourcePath, UriKind.Absolute);
			var resourceInfo = Application.GetResourceStream(resourceUri);
			return resourceInfo != null ? resourceInfo.Stream : null;
		}

		/// <summary>
		/// The prefix of an extension's ImageMoniker.KnownValues: <c>KnownMonikers.Save</c> is the Image Library's Save glyph,
		/// whatever the older names (aliases, an "Icon" suffix) would make of <c>Icons.16x16.Save</c>.
		/// </summary>
		public const string KnownMonikerPrefix = "KnownMonikers.";

		static string GetXamlResourcePath(string name)
		{
			if (name != null && name.StartsWith(KnownMonikerPrefix, StringComparison.Ordinal))
				return GetResourcePathForIconName(name.Substring(KnownMonikerPrefix.Length));
			string resourcePath;
			if (xamlResourceMap.TryGetValue(name, out resourcePath))
				return resourcePath;
			
			string iconName;
			if (xamlResourceAliases.TryGetValue(name, out iconName))
				return GetResourcePathForIconName(iconName);
			
			iconName = GetIconNameFromResourceName(name);
			return string.IsNullOrWhiteSpace(iconName) ? null : GetResourcePathForIconName(iconName);
		}

		static string GetResourcePathForIconName(string iconName)
		{
			if (string.IsNullOrWhiteSpace(iconName))
				return null;
			return "Resources/VS2026/" + iconName + "/" + iconName + "_16x.xaml";
		}

		static string GetIconNameFromResourceName(string name)
		{
			if (string.IsNullOrWhiteSpace(name))
				return null;
			int lastDot = name.LastIndexOf('.');
			string iconName = lastDot >= 0 ? name.Substring(lastDot + 1) : name;
			return iconName.EndsWith("Icon", StringComparison.Ordinal) && iconName.Length > "Icon".Length
				? iconName.Substring(0, iconName.Length - "Icon".Length)
				: iconName;
		}

		static ImageSource LoadXamlImageSource(Stream stream)
		{
			var root = XamlReader.Load(CreateCleanXamlStream(stream));
			var image = root as System.Windows.Controls.Image;
			if (image != null)
				return image.Source;
			var drawingImage = root as DrawingImage;
			if (drawingImage != null)
				return drawingImage;
			var drawing = root as Drawing;
			if (drawing != null)
				return new DrawingImage(drawing);
			var viewbox = root as Viewbox;
			if (viewbox != null)
				return GetImageSource(viewbox.Child);
			return GetImageSource(root as DependencyObject);
		}

		static Stream CreateCleanXamlStream(Stream stream)
		{
			using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true)) {
				string xaml = reader.ReadToEnd();
				int start = FindXamlStart(xaml);
				if (start > 0)
					xaml = xaml.Substring(start);
				return new MemoryStream(Encoding.UTF8.GetBytes(xaml));
			}
		}

		static int FindXamlStart(string xaml)
		{
			if (string.IsNullOrEmpty(xaml))
				return 0;
			int start = xaml.IndexOf('<');
			return start >= 0 ? start : xaml.Length;
		}

		/// <summary>
		/// Converts a loaded XAML element into an ImageSource, supporting both the
		/// legacy VS2017 Image Library format (a Shape whose Fill is a
		/// DrawingBrush) and the current VS2026 format
		/// (&lt;Viewbox&gt;&lt;Canvas&gt;&lt;Path Data Fill/&gt;&lt;/Canvas&gt;&lt;/Viewbox&gt;,
		/// where each Shape carries a plain Brush fill and/or stroke).
		/// </summary>
		static ImageSource GetImageSource(DependencyObject element)
		{
			var drawing = GetDrawing(element);
			return drawing == null ? null : new DrawingImage(drawing);
		}

		static Drawing GetDrawing(DependencyObject element)
		{
			if (element == null)
				return null;
			var shape = element as System.Windows.Shapes.Shape;
			if (shape != null) {
				// Legacy VS2017 format: the geometry lives inside a DrawingBrush.
				// Its colors are already baked for the active theme, so leave it
				// untouched.
				var drawingBrush = shape.Fill as DrawingBrush;
				if (drawingBrush != null && drawingBrush.Drawing != null)
					return drawingBrush.Drawing;
				// VS2026 format: a real Shape with a geometry and a plain brush.
				Geometry geometry = shape is System.Windows.Shapes.Path path ? path.Data : null;
				if (geometry == null) {
					try { geometry = shape.RenderedGeometry; } catch { geometry = null; }
				}
				if (geometry == null)
					return null;
				var fill = ThemedBrush(shape.Fill);
				var strokeBrush = ThemedBrush(shape.Stroke);
				var pen = strokeBrush == null ? null : new Pen(strokeBrush, shape.StrokeThickness);
				if (fill == null && pen == null)
					return null;
				return new GeometryDrawing(fill, pen, geometry);
			}
			var decorator = element as Decorator;
			if (decorator != null)
				return GetDrawing(decorator.Child);
			var panel = element as Panel;
			if (panel != null) {
				// A VS2026 Canvas can hold several Paths; combine every child
				// instead of stopping at the first (the old behavior).
				var group = new DrawingGroup();
				// Keep the glyph's artboard (the Canvas's 16x16), as the VS2017 format does with its transparent
				// first rectangle. Without it the image is only as big as its paths, so a narrow or small glyph
				// gets a smaller image, and anything that scales the image to a fixed size enlarges it: icons of
				// one nominal size then render at different sizes and leave buttons of different widths.
				if (panel.Width > 0 && panel.Height > 0 && !double.IsInfinity(panel.Width) && !double.IsInfinity(panel.Height))
					group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, panel.Width, panel.Height))));
				int glyphCount = 0;
				foreach (UIElement child in panel.Children) {
					var childDrawing = GetDrawing(child);
					if (childDrawing != null) {
						group.Children.Add(childDrawing);
						glyphCount++;
					}
				}
				return glyphCount > 0 ? group : null;
			}
			return null;
		}

		/// <summary>
		/// VS2026 glyphs use a grayscale base color (dominantly #202020) as a
		/// placeholder the host recolors from the theme. Map those grays onto the
		/// shared theme brushes - dark to <c>Foreground</c>, mid to
		/// <c>MutedForeground</c> - leave light grays (counters/holes) alone, and
		/// lighten saturated accent colors on a dark theme (see <see cref="ThemedAccent"/>). Legacy VS2017 glyphs never reach this.
		/// </summary>
		static Brush ThemedBrush(Brush brush)
		{
			if (brush is SolidColorBrush solid
			    && solid.Color.R == solid.Color.G && solid.Color.G == solid.Color.B) {
				EnsureThemeColors();
				byte luminance = solid.Color.R;
				if (luminance <= 0x60)
					return RegisterThemedBrush(muted: false);
				if (luminance <= 0xB0)
					return RegisterThemedBrush(muted: true);
			} else if (brush is SolidColorBrush accent) {
				EnsureThemeColors();
				return RegisterAccentBrush(accent.Color);
			}
			return brush;
		}

		static void EnsureThemeColors()
		{
			if (themeColorsResolved)
				return;
			themeColorsResolved = true;
			ApplyThemeColors();
		}

		static void ApplyThemeColors()
		{
			themedForegroundColor = ResolveThemeColor("Foreground", Colors.Black);
			themedMutedColor = ResolveThemeColor("MutedForeground", themedForegroundColor);

			// Repaint the glyphs that are already loaded - including the ones currently on
			// screen, which is the whole point of keeping their brush instances.
			lock (themedBrushes) {
				for (var i = themedBrushes.Count - 1; i >= 0; i--) {
					if (!themedBrushes[i].Brush.TryGetTarget(out var brush)) {
						themedBrushes.RemoveAt(i);
						continue;
					}
					// A frozen brush belongs to an icon something else froze; it can no longer
					// follow the theme, so drop it and let a reload replace that icon.
					if (brush.IsFrozen) {
						themedBrushes.RemoveAt(i);
						continue;
					}
					var entry = themedBrushes[i];
					brush.Color = entry.Accent is Color accent ? ThemedAccent(accent)
						: entry.Muted ? themedMutedColor : themedForegroundColor;
				}
			}
		}

		static Color ResolveThemeColor(string key, Color fallback)
		{
			if (Application.Current != null
			    && Application.Current.TryFindResource(key) is SolidColorBrush brush)
				return brush.Color;
			return fallback;
		}

		/// <summary>
		/// Re-reads the theme's Foreground/MutedForeground and repaints every loaded glyph in
		/// place, including the ones already on screen. Call after swapping the application
		/// theme dictionary (see <c>IdeThemeService.Apply</c>).
		/// </summary>
		public static void RefreshThemeColors()
		{
			themeColorsResolved = true;
			ApplyThemeColors();
		}

	}
}
