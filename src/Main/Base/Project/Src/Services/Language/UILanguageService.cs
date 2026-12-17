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
using System.Collections.ObjectModel;
using System.IO;
using System.Xml;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop
{
	static class UILanguageService
	{
		static string languagePath = Path.Combine(SD.PropertyService.DataDirectory, "resources", "languages");
		
		static ReadOnlyCollection<UILanguage> languages = null;
		
		public static ReadOnlyCollection<UILanguage> Languages {
			get {
				return languages;
			}
		}
		
		public static UILanguage GetLanguage(string code)
		{
			code = NormalizeLanguageCode(code);
			foreach (UILanguage l in languages) {
				if (string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase))
					return l;
			}
			foreach (UILanguage l in languages) {
				if (code.StartsWith(l.Code + "-", StringComparison.OrdinalIgnoreCase))
					return l;
			}
			return languages[0];
		}

		// Windows commonly reports Chinese by region (zh-TW/zh-CN), while the resource files
		// identify a script.  Map both current and legacy SharpDevelop codes so first launch and
		// existing user settings select the intended translation instead of falling back to English.
		static string NormalizeLanguageCode(string code)
		{
			if (string.IsNullOrWhiteSpace(code))
				return "en";

			code = code.Replace('_', '-');
			if (string.Equals(code, "cn-gb", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(code, "zh", StringComparison.OrdinalIgnoreCase)
				|| code.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase)
				|| code.StartsWith("zh-CN", StringComparison.OrdinalIgnoreCase)
				|| code.StartsWith("zh-SG", StringComparison.OrdinalIgnoreCase))
				return "zh-Hans";

			if (string.Equals(code, "cn-big", StringComparison.OrdinalIgnoreCase)
				|| code.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase)
				|| code.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase)
				|| code.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase)
				|| code.StartsWith("zh-MO", StringComparison.OrdinalIgnoreCase))
				return "zh-Hant-TW";

			// SharpDevelop named four languages by country instead of ISO 639-1; settings of earlier versions still hold those
			// codes. Norwegian systems report Bokmål or Nynorsk, while the translation is named by the macrolanguage.
			switch (code.Split('-')[0].ToLowerInvariant()) {
				case "cz": return "cs";
				case "jp": return "ja";
				case "kr": return "ko";
				case "se": return "sv";
				case "nb":
				case "nn": return "no";
			}

			return code;
		}
		
		static UILanguageService()
		{
			List<UILanguage> languages = new List<UILanguage>();
			
			XmlDocument doc = new XmlDocument();
			doc.Load(Path.Combine(languagePath, "LanguageDefinition.xml"));
			
			XmlNodeList nodes = doc.DocumentElement.ChildNodes;
			
			foreach (XmlNode node in nodes) {
				XmlElement el = node as XmlElement;
				if (el != null) {
					languages.Add(new UILanguage(
						el.Attributes["name"].InnerText,
						el.Attributes["code"].InnerText,
						Path.Combine(languagePath, el.Attributes["icon"].InnerText),
						el.GetAttribute("dir") == "rtl"
					));
				}
			}
			UILanguageService.languages = languages.AsReadOnly();
		}
		
		/// <summary>
		/// Ensures that the active language exists
		/// </summary>
		public static void ValidateLanguage()
		{
			SD.ResourceService.Language = GetLanguage(SD.ResourceService.Language).Code;
		}
	}
}
