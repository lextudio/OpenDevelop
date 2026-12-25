// Copyright (c) 2026 OpenDevelop contributors
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.

using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner
{
	/// <summary>Properties of a component that read a setting of the project (<c>Properties.Settings</c>): the row "(ApplicationSettings)"
	/// of the Properties pad, and the change in the code.</summary>
	public partial class FormsDesignerViewContent
	{
		internal const string SettingsProperty = "ApplicationSettings";
		internal const string SettingsEditorKind = "ApplicationSettings";
		/// <summary>Begins the names of the design host's rows for bindings, such as DataBindings_Text.</summary>
		const string BindingRowPrefix = "DataBindings_";

		/// <summary>Rows that a layout panel or the designer gives to a component, which has no such property in the code.</summary>
		static readonly HashSet<string> notInCode = new(StringComparer.Ordinal) {
			"Name", "Modifiers", "GenerateMember", "Locked", LocalizableProperty, LanguageProperty, "Row", "Column", "RowSpan", "ColumnSpan", "Cell", "CellPosition", "FlowBreak"
		};

		(string Code, List<ProjectResourceClass> Classes, Dictionary<(string Component, string Property), string> Bindings) settingBindings = ("", new(), new());

		/// <summary>The setting of each property of the form's code that has one.</summary>
		Dictionary<(string Component, string Property), string> SettingBindings()
		{
			var code = SourceFiles.FirstOrDefault(source => source.Key == DesignerCodeFile).Value?.Text ?? "";
			if (!code.Contains(".Default.", StringComparison.OrdinalIgnoreCase)) return new();
			var classes = ProjectResourceClasses(GetProjectForFile()).Where(type => type.IsSettings).ToList();
			// The Properties pad asks several times for one selection.
			if (settingBindings.Code != code || !settingBindings.Classes.SequenceEqual(classes))
				settingBindings = (code, classes, SettingsBindingSource.Read(code, IsVisualBasicForm, classes));
			return settingBindings.Bindings;
		}

		bool IsVisualBasicForm => DesignerCodeFile.FileName.ToString().EndsWith(".vb", StringComparison.OrdinalIgnoreCase);

		/// <summary>The name of a component in the code, where the form itself has none.</summary>
		string NameInCode(string componentName)
			=> componentName == RemoteDesignerState?.Components.FirstOrDefault(component => String.IsNullOrEmpty(component.Parent)
				&& component.IsControl && !component.IsTrayComponent)?.Name ? "" : componentName;

		List<ProjectSetting> ProjectSettings()
		{
			var project = GetProjectForFile();
			return ProjectResourceClasses(project).Where(type => type.IsSettings)
				.SelectMany(type => SettingsBindingSource.Settings(type, project.RootNamespace)).ToList();
		}

		/// <summary>The host's rows, where a property that reads a setting cannot be typed in, and the row for the settings. The binding would
		/// overrule a typed value when the program runs.</summary>
		IEnumerable<DesignerPropertyInfo> WithSettings(string componentName, IEnumerable<DesignerPropertyInfo> properties)
		{
			var inCode = NameInCode(componentName);
			var bound = SettingBindings().Where(item => item.Key.Component == inCode).ToDictionary(item => item.Key.Property, item => item.Value, StringComparer.Ordinal);
			foreach (var property in properties) {
				if (property.Name.StartsWith(BindingRowPrefix, StringComparison.Ordinal) && bound.ContainsKey(property.Name.Substring(BindingRowPrefix.Length))) continue;
				yield return bound.TryGetValue(property.Name, out var setting) ? new DesignerPropertyInfo {
					Name = property.Name, DisplayName = property.DisplayName, Category = property.Category, TypeName = property.TypeName, Kind = property.Kind,
					Value = property.Value, IsNull = property.IsNull, ShouldSerialize = property.ShouldSerialize, IsEnum = property.IsEnum, IsReadOnly = true,
					Description = DesignerText.Get("Designer.Settings.BoundTo", "Bound to the application setting:") + " " + setting + "\n" + property.Description
				} : property;
			}
			if (bound.Count > 0 || ProjectSettings().Count > 0)
				yield return new DesignerPropertyInfo {
					Name = SettingsProperty, DisplayName = "(ApplicationSettings)", Category = "Data", TypeName = "System.String", IsReadOnly = true, EditorKind = SettingsEditorKind,
					Description = DesignerText.Get("Designer.Settings.Description", "Binds properties to the application settings of the project."),
					Value = String.Join(", ", bound.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => item.Key + " = " + item.Value))
				};
		}

		/// <summary>The properties of a component that a setting of the project fits, and those that have one.</summary>
		internal IReadOnlyList<SettingChoice> SettingChoices(string componentName)
		{
			var inCode = NameInCode(componentName);
			var bound = SettingBindings();
			var settings = ProjectSettings();
			var result = new List<SettingChoice>();
			var properties = RemoteDesignerState?.Components.FirstOrDefault(component => component.Name == componentName)?.Properties ?? new List<DesignerPropertyInfo>();
			foreach (var property in properties.OrderBy(property => property.Name, StringComparer.Ordinal)) {
				var current = bound.GetValueOrDefault((inCode, property.Name));
				var fitting = settings.Where(setting => setting.TypeName == property.TypeName).ToList();
				if (current == null && (fitting.Count == 0 || property.IsReadOnly || notInCode.Contains(property.Name)
					|| !Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(property.Name) || property.Name.StartsWith(BindingRowPrefix, StringComparison.Ordinal))) continue;
				result.Add(new SettingChoice(property.Name, fitting) { Chosen = current ?? "" });
			}
			return result;
		}

		/// <summary>Takes each named property from the setting, or from none, as one step of the undo history.</summary>
		internal System.Threading.Tasks.Task SetSettingsAsync(string componentName, IReadOnlyList<(string Property, ProjectSetting Setting)> changes)
			=> ReplaceRemoteDocumentsAsync(target => {
				var sourceName = DesignerCodeFile.FileName.ToString();
				// The items of a menu or a toolbar can be bound in some versions of .NET only.
				var bindable = RemoteDesignerState.Components.First(component => component.Name == componentName) is { IsControl: true, IsTrayComponent: false };
				foreach (var (property, setting) in changes)
					target.SourceTexts[sourceName] = SettingsBindingSource.Set(target.SourceTexts[sourceName], IsVisualBasicForm, NameInCode(componentName), property, setting, bindable);
			});
	}
}
