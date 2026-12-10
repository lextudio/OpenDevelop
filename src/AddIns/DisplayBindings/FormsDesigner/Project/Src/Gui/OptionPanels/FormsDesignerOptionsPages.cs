using System;
using System.ComponentModel.Design.Serialization;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace ICSharpCode.FormsDesigner.Gui.OptionPanels
{
	/// <summary>Tools &gt; Options &gt; Windows Forms Designer &gt; General.</summary>
	[Contribution]
	public sealed class FormsDesignerGeneralOptionsProvider : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("formsDesignerGeneral",
			"${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GeneralOptionsPanel.PanelName}", Category, new ExternalSetting[] {
				new ExternalSetting.Category("general", "${res:Dialog.Options.IDEOptions.TextEditor.General.GeneralOptionsGroupBox}", new ExternalSetting[] {
					InProcessSettings.Boolean("useSmartTags", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.SmartTagsCheckBox}", () => FormsDesignerOptions.UseSmartTags, value => FormsDesignerOptions.UseSmartTags = value),
					InProcessSettings.Boolean("inPlaceEditing", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.InPlaceEditCheckBox}", () => FormsDesignerOptions.EnableInPlaceEditing, value => FormsDesignerOptions.EnableInPlaceEditing = value),
					InProcessSettings.Boolean("smartTagAutoShow", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.SmartTagAutoShowCheckBox}", () => FormsDesignerOptions.SmartTagAutoShow, value => FormsDesignerOptions.SmartTagAutoShow = value),
					InProcessSettings.Boolean("optimizedCodeGeneration", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.OptimizedCodeGenerationCheckBox}", () => FormsDesignerOptions.UseOptimizedCodeGeneration, value => FormsDesignerOptions.UseOptimizedCodeGeneration = value),
					InProcessSettings.Boolean("insertTodoComment", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.InsertTodoCommentInEventHandlers}", () => FormsDesignerOptions.InsertTodoComment, value => FormsDesignerOptions.InsertTodoComment = value),
					InProcessSettings.Boolean("visualStudioStyleEventHandlers", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GenerateVisualStudioStyleEventHandlers}", () => FormsDesignerOptions.GenerateVisualStudioStyleEventHandlers, value => FormsDesignerOptions.GenerateVisualStudioStyleEventHandlers = value),
				}),
				new ExternalSetting.Category("propertyPad", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.PropertyGridGroupBox}", new ExternalSetting[] {
					InProcessSettings.Boolean("sortAlphabetical", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.PropertyGridSortCheckBox}", () => FormsDesignerOptions.SortPropertiesAlphabetically, value => FormsDesignerOptions.SortPropertiesAlphabetically = value),
				}),
				new ExternalSetting.Category("host", "${res:FormsDesigner.General.OutOfProcessHost}", new ExternalSetting[] {
					new ExternalSetting.Integer("loadingTimeoutSeconds", "${res:FormsDesigner.General.LoadingTimeout}") {
						Minimum = 1, Description = "${res:FormsDesigner.General.LoadingTimeoutHelp}",
					}.BoundTo(() => FormsDesignerOptions.LoadingTimeoutSeconds, value => FormsDesignerOptions.LoadingTimeoutSeconds = value),
				}),
			}) { Order = 1 };

		/// <summary>The designer's node of Tools &gt; Options.</summary>
		internal static SettingCategory Category { get; } = new("formsDesigner", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.PanelName}");
	}

	/// <summary>Tools &gt; Options &gt; Windows Forms Designer &gt; Grid.</summary>
	[Contribution]
	public sealed class FormsDesignerGridOptionsProvider : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("formsDesignerGrid",
			"${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.PanelName}", FormsDesignerGeneralOptionsProvider.Category, new ExternalSetting[] {
				new ExternalSetting.Enum("alignMode", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.SnapModeGroupBox}", new[] {
					new EnumSettingEntry(Grid, "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.SnapToGridRadioButton}"),
					new EnumSettingEntry(SnapLines, "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.SnapLinesRadioButton}"),
				}).BoundTo(() => FormsDesignerOptions.UseSnapLines ? SnapLines : Grid, value => FormsDesignerOptions.UseSnapLines = value == SnapLines),
				new ExternalSetting.Category("grid", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.GridPropertiesGroupBox}", new ExternalSetting[] {
					new ExternalSetting.Integer("gridWidth", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.WidthLabel}") { Minimum = 1, EnabledWhen = InGridMode }
						.BoundTo(() => FormsDesignerOptions.GridWidth, value => FormsDesignerOptions.GridWidth = value),
					new ExternalSetting.Integer("gridHeight", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.HeightLabel}") { Minimum = 1, EnabledWhen = InGridMode }
						.BoundTo(() => FormsDesignerOptions.GridHeight, value => FormsDesignerOptions.GridHeight = value),
					new ExternalSetting.Boolean("showGrid", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.ShowGridComboBox}") { EnabledWhen = InGridMode }
						.BoundTo(() => FormsDesignerOptions.ShowGrid, value => FormsDesignerOptions.ShowGrid = value),
					new ExternalSetting.Boolean("snapToGrid", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.GridOptionsPanel.SnapToGridRadioButton}") { EnabledWhen = InGridMode }
						.BoundTo(() => FormsDesignerOptions.SnapToGrid, value => FormsDesignerOptions.SnapToGrid = value),
				}),
			}) { Order = 2 };

		const string Grid = "grid";
		const string SnapLines = "snapLines";

		static SettingRule InGridMode => SettingRule.Equal("alignMode", Grid);
	}

	/// <summary>Tools &gt; Options &gt; Windows Forms Designer &gt; Localization.</summary>
	[Contribution]
	public sealed class FormsDesignerLocalizationOptionsProvider : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("formsDesignerLocalization",
			"${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.LocalizationModelOptionsPanel.PanelName}", FormsDesignerGeneralOptionsProvider.Category, new ExternalSetting[] {
				new ExternalSetting.Enum("defaultLocalizationModel", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.LocalizationModelOptionsPanel.DefaultLocalizationModel}", new[] {
					new EnumSettingEntry(nameof(CodeDomLocalizationModel.PropertyReflection), "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.LocalizationModelOptionsPanel.ReflectionRadioButton}"),
					new EnumSettingEntry(nameof(CodeDomLocalizationModel.PropertyAssignment), "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.LocalizationModelOptionsPanel.AssignmentRadioButton}"),
				}).BoundTo(() => FormsDesignerOptions.DefaultLocalizationModel == CodeDomLocalizationModel.PropertyAssignment
						? nameof(CodeDomLocalizationModel.PropertyAssignment) : nameof(CodeDomLocalizationModel.PropertyReflection),
					value => FormsDesignerOptions.DefaultLocalizationModel = Enum.Parse<CodeDomLocalizationModel>(value)),
				InProcessSettings.Boolean("keepLocalizationModel", "${res:ICSharpCode.SharpDevelop.FormDesigner.Gui.OptionPanels.LocalizationModelOptionsPanel.KeepModelCheckBox}", () => FormsDesignerOptions.KeepLocalizationModel, value => FormsDesignerOptions.KeepLocalizationModel = value),
			}) { Order = 3 };
	}
}
