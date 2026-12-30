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
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.FormsDesigner
{
	/// <summary>The language that the designer shows and edits. The host gets the .resx files from the default language to that one
	/// and writes into the last. Choosing a language changes no file and is no step of undo.</summary>
	public partial class FormsDesignerViewContent
	{
		const string LanguageProperty = "Language";
		const string LocalizableProperty = "Localizable";
		const string DefaultLanguage = "(Default)";

		static readonly Lazy<IReadOnlyList<string>> languageNames = new(() => CultureInfo.GetCultures(CultureTypes.AllCultures)
			.Where(culture => culture.Name.Length > 0).Select(LanguageText).OrderBy(text => text, StringComparer.CurrentCultureIgnoreCase).ToList());

		string designLanguage = "";

		static string LanguageText(CultureInfo culture) => culture.Name.Length == 0 ? DefaultLanguage : culture.EnglishName + " [" + culture.Name + "]";

		/// <summary>The culture of a text from the list, or of a name such as fr-CA that the user typed.</summary>
		static string CultureOf(string text)
		{
			text = (text ?? "").Trim();
			if (text.Length == 0 || text == DefaultLanguage) return "";
			var bracket = text.LastIndexOf('[');
			if (bracket >= 0) text = text.Substring(bracket + 1).TrimEnd(']');
			try {
				return CultureInfo.GetCultureInfo(text, predefinedOnly: true).Name;
			} catch (CultureNotFoundException) {
				throw new ArgumentException("Unknown language: " + text);
			}
		}

		/// <summary>The host describes Localizable for the form only, and not for a user control's children.</summary>
		bool IsRootWithLanguages(string componentName) => RemoteDesignerState?.Components.FirstOrDefault(component => component.Name == componentName)
			?.Properties?.Any(property => property.Name == LocalizableProperty) == true;

		bool IsLocalizable(string componentName) => RemoteDesignerState?.Components.FirstOrDefault(component => component.Name == componentName)
			?.Properties?.Any(property => property.Name == LocalizableProperty && property.Value == "True") == true;

		/// <summary>The Language row of the Properties pad: the languages that the form has come first, then all others.</summary>
		DesignerPropertyInfo DescribeLanguage()
		{
			var property = new DesignerPropertyInfo {
				Name = LanguageProperty, DisplayName = LanguageProperty, Category = "Design", Kind = "Enum", TypeName = "System.String",
				Description = DesignerText.Get("Designer.Properties.Language", "The language that the designer shows. Texts and layout that you change are stored for this language."),
				Value = LanguageText(CultureInfo.GetCultureInfo(designLanguage))
			};
			var existing = resourceStore.ExistingLanguages().Select(name => languageNames.Value.FirstOrDefault(text => text.EndsWith(" [" + name + "]", StringComparison.OrdinalIgnoreCase)))
				.Where(text => text != null).OrderBy(text => text, StringComparer.CurrentCultureIgnoreCase).ToList();
			property.AllowedValues.Add(DefaultLanguage);
			property.AllowedValues.AddRange(existing);
			property.AllowedValues.AddRange(languageNames.Value.Except(existing));
			return property;
		}

		/// <summary>One operation of the queue, so that whoever waits for the edits also waits for the whole of it.</summary>
		Task<FormsPropertyEditOutcome> SetLocalizationAsync(string componentName, string propertyName, string value)
		{
			if (remoteControl != null && !remoteControl.Dispatcher.CheckAccess())
				return remoteControl.Dispatcher.InvokeAsync(() => SetLocalizationAsync(componentName, propertyName, value)).Task.Unwrap();
			_ = RunRemoteEditAsync(async () => {
				if (propertyName == LocalizableProperty) {
					// The host writes into the .resx of the default language, so the form must have one.
					await ShowLanguageAsync(designLanguage);
					return await ApplyRemoteEditAsync(() => remoteClient.SetPropertyAsync(remoteDocumentVersion, componentName, propertyName, value, CancellationToken.None));
				}
				var language = CultureOf(value);
				if (language.Length > 0 && !IsLocalizable(componentName)) {
					// As in Visual Studio, a language makes the form localizable.
					await ShowLanguageAsync(designLanguage);
					await ApplyRemoteEditAsync(() => remoteClient.SetPropertyAsync(remoteDocumentVersion, componentName, LocalizableProperty, "True", CancellationToken.None));
				}
				return await ShowLanguageAsync(language);
			});
			return ReportPropertyEditAsync(lastRemoteEdit);
		}

		/// <summary>Part of an operation: loads the form with the values of <paramref name="language"/>.</summary>
		async Task<DesignerSessionState> ShowLanguageAsync(string language)
		{
			EnsureRemoteDesignerLoaded();
			var client = remoteClient;
			var control = remoteControl;
			var previous = designLanguage;
			var loading = inMasterLoadOperation;
			// Registering a file loads it into the store; it must not reload the designer.
			inMasterLoadOperation = true;
			try {
				resourceStore.OpenLanguage(language);
			} finally {
				inMasterLoadOperation = loading;
			}
			designLanguage = language;
			try {
				var state = await client.UpdateAsync(CreateRemoteSnapshot(++remoteDocumentVersion), CancellationToken.None);
				EnsureStillShown(client, control);
				if (!state.Accepted) throw new FormsDesignerLoadException(state.Error);
				control.Show(state);
				QueuePropertyPadRefresh();
				UpdateOutline(state);
				return state;
			} catch {
				designLanguage = previous;
				if (IsStillShown(client, control) && client.IsAlive) {
					lastLoadedDocuments = null;
					LoadRemoteDesigner(force: true);
				}
				throw;
			}
		}

		/// <summary>The resource files for the host: those of the shown language in their order, and any that belong to no language.</summary>
		IEnumerable<OpenedFile> ResourcesForHost() => resourceStore.FilesOfLanguage(designLanguage)
			.Concat(Files.Where(file => !sourceCodeStorage.ContainsFile(file) && !resourceStore.Contains(file)));

		List<(OpenedFile File, byte[] Bytes)> ChangedResources(DesignerEditSet edits)
		{
			var result = new List<(OpenedFile, byte[])>();
			foreach (var edit in edits.Files.Where(edit => edit.Kind.Equals("Resource", StringComparison.OrdinalIgnoreCase) && edit.Base64.Length > 0)) {
				var file = Files.FirstOrDefault(item => resourceStore.Contains(item) && item == hostFiles.Find(edit.FileName));
				if (file == null) continue;
				var bytes = Convert.FromBase64String(edit.Base64);
				if (resourceStore.WouldRestoreChange(file, bytes)) result.Add((file, bytes));
			}
			return result;
		}

		void ApplyRemoteResourceEdits(DesignerEditSet edits)
		{
			foreach (var (file, bytes) in ChangedResources(edits)) {
				resourceStore.Restore(file, bytes);
				file.MakeDirty();
			}
		}
	}
}
