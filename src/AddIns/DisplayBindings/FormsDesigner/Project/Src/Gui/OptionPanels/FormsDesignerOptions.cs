using System.ComponentModel.Design.Serialization;
using ICSharpCode.SharpDevelop;
using ICSharpCode.Core;

namespace ICSharpCode.FormsDesigner.Gui.OptionPanels
{
	/// <summary>The user's Windows Forms designer options, as Tools &gt; Options stores them.</summary>
	public static class FormsDesignerOptions
	{
		const string Prefix = "FormsDesigner.DesignerOptions.";

		/// <summary>Whether designers show smart tags.</summary>
		public static bool UseSmartTags {
			get => SD.PropertyService.Get(Prefix + "UseSmartTags", true);
			set => SD.PropertyService.Set(Prefix + "UseSmartTags", value);
		}

		/// <summary>Whether a smart tag opens when its control is added.</summary>
		public static bool SmartTagAutoShow {
			get => SD.PropertyService.Get(Prefix + "ObjectBoundSmartTagAutoShow", true);
			set => SD.PropertyService.Set(Prefix + "ObjectBoundSmartTagAutoShow", value);
		}

		/// <summary>Whether ToolStrips are edited in place.</summary>
		public static bool EnableInPlaceEditing {
			get => SD.PropertyService.Get(Prefix + "EnableInSituEditing", true);
			set => SD.PropertyService.Set(Prefix + "EnableInSituEditing", value);
		}

		/// <summary>Whether the generated code is optimized.</summary>
		public static bool UseOptimizedCodeGeneration {
			get => SD.PropertyService.Get(Prefix + "UseOptimizedCodeGeneration", true);
			set => SD.PropertyService.Set(Prefix + "UseOptimizedCodeGeneration", value);
		}

		/// <summary>Whether a new event handler gets a TODO comment.</summary>
		public static bool InsertTodoComment {
			get => SD.PropertyService.Get(Prefix + "InsertTodoComment", false);
			set => SD.PropertyService.Set(Prefix + "InsertTodoComment", value);
		}

		/// <summary>Whether event handlers are named and subscribed as Visual Studio does.</summary>
		public static bool GenerateVisualStudioStyleEventHandlers {
			get => SD.PropertyService.Get(Prefix + "GenerateVisualStudioStyleEventHandlers", false);
			set => SD.PropertyService.Set(Prefix + "GenerateVisualStudioStyleEventHandlers", value);
		}

		/// <summary>Whether the property pad starts sorted by name.</summary>
		public static bool SortPropertiesAlphabetically {
			get => SD.PropertyService.Get(Prefix + "PropertyGridSortAlphabetical", false);
			set => SD.PropertyService.Set(Prefix + "PropertyGridSortAlphabetical", value);
		}

		/// <summary>How long the IDE waits for the out-of-process WinForms designer host to
		/// answer session/open or session/update before treating it as hung and restarting it
		/// (<see cref="ICSharpCode.SharpDevelop.Designer.Remote.DesignerHostProcessClient"/>'s
		/// default is a fixed 30s). Large real-world forms with hundreds of components can
		/// legitimately need longer than that, so this is user-configurable rather than a
		/// silent hard-coded ceiling.</summary>
		public static int LoadingTimeoutSeconds {
			get => SD.PropertyService.Get(Prefix + "LoadingTimeoutSeconds", 30);
			set => SD.PropertyService.Set(Prefix + "LoadingTimeoutSeconds", value);
		}

		/// <summary>Whether controls align with snap lines instead of the grid.</summary>
		public static bool UseSnapLines {
			get => SD.PropertyService.Get(Prefix + "UseSnapLines", true);
			set => SD.PropertyService.Set(Prefix + "UseSnapLines", value);
		}

		/// <summary>The width of a grid cell.</summary>
		public static int GridWidth {
			get => SD.PropertyService.Get(Prefix + "GridSizeWidth", 8);
			set => SD.PropertyService.Set(Prefix + "GridSizeWidth", value);
		}

		/// <summary>The height of a grid cell.</summary>
		public static int GridHeight {
			get => SD.PropertyService.Get(Prefix + "GridSizeHeight", 8);
			set => SD.PropertyService.Set(Prefix + "GridSizeHeight", value);
		}

		/// <summary>Whether the grid is drawn.</summary>
		public static bool ShowGrid {
			get => SD.PropertyService.Get(Prefix + "ShowGrid", false);
			set => SD.PropertyService.Set(Prefix + "ShowGrid", value);
		}

		/// <summary>Whether controls snap to the grid when it is the align mode.</summary>
		public static bool SnapToGrid {
			get => SD.PropertyService.Get(Prefix + "SnapToGrid", true);
			set => SD.PropertyService.Set(Prefix + "SnapToGrid", value);
		}

		/// <summary>The localization model of a newly localized form.</summary>
		public static CodeDomLocalizationModel DefaultLocalizationModel {
			get => SD.PropertyService.Get(Prefix + "DefaultLocalizationModel", CodeDomLocalizationModel.PropertyReflection);
			set => SD.PropertyService.Set(Prefix + "DefaultLocalizationModel", value);
		}

		/// <summary>Whether a form keeps the localization model it has.</summary>
		public static bool KeepLocalizationModel {
			get => SD.PropertyService.Get(Prefix + "KeepLocalizationModel", true);
			set => SD.PropertyService.Set(Prefix + "KeepLocalizationModel", value);
		}
	}
}
