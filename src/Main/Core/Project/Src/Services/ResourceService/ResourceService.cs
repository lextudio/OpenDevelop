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
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Resources;
using System.Threading;

namespace ICSharpCode.Core
{
	/// <summary>
	/// Compatibility class; forwards calls to the IResourceService.
	/// TODO: Remove
	/// </summary>
	public static class ResourceService
	{
		static IResourceService Service {
			get { return ServiceSingleton.GetRequiredService<IResourceService>(); }
		}
		
		public static string GetString(string resourceName)
		{
			return Service.GetString(resourceName);
		}
		
		public static string Language {
			get { return Service.Language; }
		}
	}
	
	/// <summary>
	/// This Class contains two ResourceManagers, which handle string and image resources
	/// for the application. It do handle localization strings on this level.
	/// </summary>
	public class ResourceServiceImpl : IResourceService
	{
		const string uiLanguageProperty = "CoreProperties.UILanguage";
		
		const string stringResources = "StringResources";
		const string imageResources = "BitmapResources";
		
		string resourceDirectory;
		IPropertyService propertyService;
		
		public ResourceServiceImpl(string resourceDirectory, IPropertyService propertyService)
		{
			if (resourceDirectory == null)
				throw new ArgumentNullException("resourceDirectory");
			if (propertyService == null)
				throw new ArgumentNullException("propertyService");
			
			this.resourceDirectory = resourceDirectory;
			this.propertyService = propertyService;
			propertyService.PropertyChanged += new PropertyChangedEventHandler(OnPropertyChange);
			LoadLanguageResources(this.Language);
		}
		
		public string Language {
			get {
				return propertyService.Get(uiLanguageProperty, Thread.CurrentThread.CurrentUICulture.Name);
			}
			set {
				if (Language != value) {
					propertyService.Set(uiLanguageProperty, value);
				}
			}
		}
		
		readonly object loadLock = new object();
		
		/// <summary>English strings (list of resource managers)</summary>
		List<ResourceManager> strings = new List<ResourceManager>();
		/// <summary>Neutral/English images (list of resource managers)</summary>
		List<ResourceManager> icons  = new List<ResourceManager>();
		
		/// <summary>Hashtable containing the local strings from the main application.</summary>
		Hashtable localStrings = null;
		Hashtable localIcons  = null;
		
		/// <summary>Strings resource managers for the current language</summary>
		List<ResourceManager> localStringsResMgrs = new List<ResourceManager>();
		/// <summary>Image resource managers for the current language</summary>
		List<ResourceManager> localIconsResMgrs  = new List<ResourceManager>();
		
		/// <summary>List of ResourceAssembly</summary>
		List<ResourceAssembly> resourceAssemblies = new List<ResourceAssembly>();
		
		class ResourceAssembly
		{
			ResourceServiceImpl service;
			Assembly assembly;
			string baseResourceName;
			bool isIcons;
			
			public ResourceAssembly(ResourceServiceImpl service, Assembly assembly, string baseResourceName, bool isIcons)
			{
				this.service = service;
				this.assembly = assembly;
				this.baseResourceName = baseResourceName;
				this.isIcons = isIcons;
			}
			
			ResourceManager TrySatellite(string language)
			{
				// ResourceManager should automatically use satellite assemblies, but it doesn't work
				// and we have to do it manually.
				string fileName = FindSatellite(assembly.Location, language, File.Exists);
				if (fileName != null) {
					LoggingService.Info("Loging resources " + baseResourceName + " loading from satellite " + language);
					// Name the satellite's own resource (base.<language>), as the main-assembly case above does, so
					// the lookup finds it whatever the calling thread's UI culture is.
					return new ResourceManager(baseResourceName + "." + language, Assembly.LoadFrom(fileName));
				} else {
					return null;
				}
			}
			
			public void Load()
			{
				string currentLanguage = service.currentLanguage;
				string logMessage = "Loading resources " + baseResourceName + "." + currentLanguage + ": ";
				ResourceManager manager = null;
				foreach (string language in GetLanguageFallbacks(currentLanguage)) {
					if (assembly.GetManifestResourceInfo(baseResourceName + "." + language + ".resources") != null) {
						LoggingService.Info(logMessage + " loading from main assembly (" + language + ")");
						manager = new ResourceManager(baseResourceName + "." + language, assembly);
						break;
					}
				}
				if (manager == null) {
					foreach (string language in GetLanguageFallbacks(currentLanguage)) {
						manager = TrySatellite(language);
						if (manager != null)
							break;
					}
				}
				// The neutral resource set is embedded in the main assembly.  A culture
				// such as en-US has no satellite of its own, so use that set after all
				// culture-specific candidates have been exhausted.  Without this
				// fallback, localized markup extensions resolve to an empty value in an
				// English process even though their neutral strings are available.
				if (manager == null && assembly.GetManifestResourceInfo(baseResourceName + ".resources") != null) {
					LoggingService.Info(logMessage + " loading neutral resources from main assembly");
					manager = new ResourceManager(baseResourceName, assembly);
				}
				if (manager == null) {
					LoggingService.Warn(logMessage + "NOT FOUND");
				} else {
					if (isIcons)
						service.localIconsResMgrs.Add(manager);
					else
						service.localStringsResMgrs.Add(manager);
				}
			}
		}
		
		/// <summary>
		/// Registers string resources in the resource service.
		/// </summary>
		/// <param name="baseResourceName">The base name of the resource file embedded in the assembly.</param>
		/// <param name="assembly">The assembly which contains the resource file.</param>
		/// <example><c>ResourceService.RegisterStrings("TestAddin.Resources.StringResources", GetType().Assembly);</c></example>
		public void RegisterStrings(string baseResourceName, Assembly assembly)
		{
			RegisterNeutralStrings(new ResourceManager(baseResourceName, assembly));
			ResourceAssembly ra = new ResourceAssembly(this, assembly, baseResourceName, false);
			resourceAssemblies.Add(ra);
			ra.Load();
		}
		
		public void RegisterNeutralStrings(ResourceManager stringManager)
		{
			strings.Add(stringManager);
		}
		
		/// <summary>
		/// Registers image resources in the resource service.
		/// </summary>
		/// <param name="baseResourceName">The base name of the resource file embedded in the assembly.</param>
		/// <param name="assembly">The assembly which contains the resource file.</param>
		/// <example><c>ResourceService.RegisterImages("TestAddin.Resources.BitmapResources", GetType().Assembly);</c></example>
		public void RegisterImages(string baseResourceName, Assembly assembly)
		{
			RegisterNeutralImages(new ResourceManager(baseResourceName, assembly));
			ResourceAssembly ra = new ResourceAssembly(this, assembly, baseResourceName, true);
			resourceAssemblies.Add(ra);
			ra.Load();
		}
		
		public void RegisterNeutralImages(ResourceManager imageManager)
		{
			icons.Add(imageManager);
		}
		
		void OnPropertyChange(object sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName == uiLanguageProperty) {
				LoadLanguageResources(Language);
				EventHandler handler = LanguageChanged;
				if (handler != null)
					handler(this, e);
			}
		}
		
		public event EventHandler LanguageChanged;
		string currentLanguage;
		
		void LoadLanguageResources(string language)
		{
			lock (loadLock) {
				System.Globalization.CultureInfo uiCulture = null;
				try {
					uiCulture = new System.Globalization.CultureInfo(language);
				} catch (Exception) {
					try {
						uiCulture = new System.Globalization.CultureInfo(language.Split('-')[0]);
					} catch (Exception) {}
				}
				if (uiCulture != null) {
					Thread.CurrentThread.CurrentUICulture = uiCulture;
					// Also make it the process-wide default, so threads created after the UI
					// language is applied (background work, resources loaded off the UI thread)
					// resolve the same culture instead of the OS locale.
					System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = uiCulture;
				}
				
				localStrings = LoadWithLanguageFallback(stringResources, language);
				localIcons = LoadWithLanguageFallback(imageResources, language);
				
				localStringsResMgrs.Clear();
				localIconsResMgrs.Clear();
				currentLanguage = language;
				foreach (ResourceAssembly ra in resourceAssemblies) {
					ra.Load();
				}
			}
		}
		
		Hashtable Load(string fileName)
		{
			if (File.Exists(fileName)) {
				Hashtable resources = new Hashtable();
				ResourceReader rr = new ResourceReader(fileName);
				foreach (DictionaryEntry entry in rr) {
					resources.Add(entry.Key, entry.Value);
				}
				rr.Close();
				return resources;
			}
			return null;
		}
		
		Hashtable Load(string name, string language)
		{
			return Load(resourceDirectory + Path.DirectorySeparatorChar + name + "." + language + ".resources");
		}

		Hashtable LoadWithLanguageFallback(string name, string language)
		{
			foreach (string candidate in GetLanguageFallbacks(language)) {
				Hashtable resources = Load(name, candidate);
				if (resources != null)
					return resources;
			}
			// English is the neutral resource set (StringResources.resources), not a
			// separate StringResources.en.resources satellite.  A real en-US/en locale
			// must therefore fall back to this file after its culture candidates fail;
			// otherwise all localized XAML values become empty in an English process.
			return Load(resourceDirectory + Path.DirectorySeparatorChar + name + ".resources");
		}

		/// <summary>The satellite assembly for a language code of the settings, or null. Its folder has the code as it is, or as
		/// .NET spells it (pt-BR for pt-br), which is another folder on a case-sensitive file system.</summary>
		public static string FindSatellite(string assemblyPath, string language, Func<string, bool> exists)
		{
			string directory = Path.GetDirectoryName(assemblyPath);
			string fileName = Path.GetFileNameWithoutExtension(assemblyPath) + ".resources.dll";
			string path = Path.Combine(directory, language, fileName);
			if (exists(path))
				return path;
			try {
				path = Path.Combine(directory, System.Globalization.CultureInfo.GetCultureInfo(language).Name, fileName);
			} catch (System.Globalization.CultureNotFoundException) {
				return null;
			}
			return exists(path) ? path : null;
		}

		internal static IEnumerable<string> GetLanguageFallbacks(string language)
		{
			for (string candidate = language; !string.IsNullOrEmpty(candidate); ) {
				yield return candidate;
				int separator = candidate.LastIndexOf('-');
				if (separator < 0)
					break;
				candidate = candidate.Substring(0, separator);
			}
		}
		
		/// <summary>
		/// Returns a string from the resource database, it handles localization
		/// transparent for the user.
		/// </summary>
		/// <returns>
		/// The string in the (localized) resource database.
		/// </returns>
		/// <param name="name">
		/// The name of the requested resource.
		/// </param>
		/// <exception cref="ResourceNotFoundException">
		/// Is thrown when the GlobalResource manager can't find a requested resource.
		/// </exception>
		public string GetString(string name)
		{
			name = NameForSystem(name, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS());
			lock (loadLock) {
				if (localStrings != null && localStrings[name] != null) {
					return localStrings[name].ToString();
				}
				
				string s = null;
				foreach (ResourceManager resourceManger in localStringsResMgrs) {
					try {
						// Each manager already holds one language's resources. Asking with the thread's UI
						// culture made the lookup depend on the caller: a thread or async flow whose culture
						// was not the chosen language fell through to the English neutral strings, which is
						// why the status bar and Error List stayed English while menus were translated.
						s = resourceManger.GetString(name, CultureInfo.InvariantCulture);
					}
					catch (Exception) { }

					if (s != null) {
						break;
					}
				}
				
				if (s == null) {
					foreach (ResourceManager resourceManger in strings) {
						try {
							s = resourceManger.GetString(name);
						}
						catch (Exception) { }
						
						if (s != null) {
							break;
						}
					}
				}
				if (s == null) {
					throw new ResourceNotFoundException("string >" + name + "<");
				}
				
				return s;
			}
		}
		
		/// <summary>
		/// The text that names the file manager of this system: a menu's text is fixed when the add-in is built, so
		/// "...InExplorer" stands for "...InFinder" on macOS and "...InFileManager" on Linux.
		/// </summary>
		internal static string NameForSystem(string name, bool isWindows, bool isMacOS)
		{
			const string explorer = "InExplorer";
			if (isWindows || name == null || !name.EndsWith(explorer, StringComparison.Ordinal))
				return name;
			return string.Concat(name.AsSpan(0, name.Length - explorer.Length), isMacOS ? "InFinder" : "InFileManager");
		}

		public object GetImageResource(string name)
		{
			lock (loadLock) {
				object iconobj = null;
				if (localIcons != null && localIcons[name] != null) {
					iconobj = localIcons[name];
				} else {
					foreach (ResourceManager resourceManger in localIconsResMgrs) {
						iconobj = resourceManger.GetObject(name);
						if (iconobj != null) {
							break;
						}
					}
					
					if (iconobj == null) {
						foreach (ResourceManager resourceManger in icons) {
							try {
								iconobj = resourceManger.GetObject(name);
							}
							catch (Exception) { }

							if (iconobj != null) {
								break;
							}
						}
					}
				}
				return iconobj;
			}
		}
	}
}
