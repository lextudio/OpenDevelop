using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.SettingsEditor
{
	/// <summary>
	/// Keeps a project's app.config in step with its .settings file, as Visual Studio does: registers the settings
	/// sections and writes each setting's value under the generated class's full name.
	/// </summary>
	public static class AppConfigUpdater
	{
		/// <summary>An app.config with nothing in it yet, for a project that has none.</summary>
		public const string EmptyAppConfig = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n</configuration>\n";

		public static void Update(XDocument appConfigDoc, SettingsDocument setDoc, IEnumerable<SettingsEntry> allEntries)
		{
			var entries = allEntries.ToList();
			var userEntries = entries.Where(e => e.Scope == SettingScope.User).ToList();
			var appEntries = entries.Where(e => e.Scope == SettingScope.Application).ToList();

			XElement configuration = appConfigDoc.Root;
			XElement configSections = configuration.Element("configSections");
			if (configSections == null) {
				configSections = configuration.AddFirstWithIndentation(new XElement("configSections"));
			}
			RegisterAppConfigSection(configSections, setDoc, userEntries.Any(), appEntries.Any());
			XElement userSettings = configuration.Element("userSettings");
			if (userSettings == null && userEntries.Any()) {
				userSettings = configuration.AddWithIndentation(new XElement("userSettings"));
			}
			if (userSettings != null) {
				UpdateSettings(userSettings, setDoc, userEntries);
			}

			XElement appSettings = configuration.Element("applicationSettings");
			if (appSettings == null && appEntries.Any()) {
				appSettings = configuration.AddWithIndentation(new XElement("applicationSettings"));
			}
			if (appSettings != null) {
				UpdateSettings(appSettings, setDoc, appEntries);
			}
		}

		static void RegisterAppConfigSection(XElement configSections, SettingsDocument setDoc, bool hasUserEntries, bool hasAppEntries)
		{
			if (hasUserEntries) {
				XElement userSettings = configSections.Elements("sectionGroup").FirstOrDefault(e => (string)e.Attribute("name") == "userSettings");
				if (userSettings == null) {
					userSettings = configSections.AddWithIndentation(new XElement("sectionGroup", new XAttribute("name", "userSettings")));
					userSettings.Add(new XAttribute("type", "System.Configuration.UserSettingsGroup, System, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));
				}
				RegisterAppConfigSectionInGroup(userSettings, setDoc, SettingScope.User);
			}
			if (hasAppEntries) {
				XElement appSettings = configSections.Elements("sectionGroup").FirstOrDefault(e => (string)e.Attribute("name") == "applicationSettings");
				if (appSettings == null) {
					appSettings = configSections.AddWithIndentation(new XElement("sectionGroup", new XAttribute("name", "applicationSettings")));
					appSettings.Add(new XAttribute("type", "System.Configuration.ApplicationSettingsGroup, System, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));
				}
				RegisterAppConfigSectionInGroup(appSettings, setDoc, SettingScope.Application);
			}
		}

		static void RegisterAppConfigSectionInGroup(XElement sectionGroup, SettingsDocument setDoc, SettingScope scope)
		{
			if (!sectionGroup.Elements("section").Any(e => (string)e.Attribute("name") == setDoc.GeneratedFullClassName)) {
				XElement section = new XElement("section", new XAttribute("name", setDoc.GeneratedFullClassName));
				section.Add(new XAttribute("type", "System.Configuration.ClientSettingsSection, System, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));
				if (scope == SettingScope.User) {
					section.Add(new XAttribute("allowExeDefinition", "MachineToLocalUser"));
				}
				section.Add(new XAttribute("requirePermission", false));
				sectionGroup.AddWithIndentation(section);
			}
		}

		static void UpdateSettings(XElement settingsContainer, SettingsDocument setDoc, IEnumerable<SettingsEntry> entries)
		{
			XElement settings = settingsContainer.Element(setDoc.GeneratedFullClassName);
			if (settings == null) {
				settings = settingsContainer.AddWithIndentation(new XElement(setDoc.GeneratedFullClassName));
			}
			settings.RemoveAll();
			foreach (SettingsEntry entry in entries) {
				XElement setting = new XElement("setting", new XAttribute("name", entry.Name));
				setting.Add(new XAttribute("serializeAs", "String"));
				setting.Add(new XElement("value", entry.SerializedValue));
				settings.Add(setting);
			}
			settings.ReplaceWith(settings.FormatXml(2));
		}
	}
}
