// Copyright (c) 2022 AlphaSierraPapa for the SharpDevelop Team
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
using System.IO;

namespace ICSharpCode.ILSpy
{
	internal class ILSpySettingsFilePathProvider
	{
		public string GetSettingsFilePath()
		{
			// Integration runs use a private configuration directory. ILSpy has its own
			// settings provider, so it must opt into the same isolation as the workbench.
			var testSettings = Environment.GetEnvironmentVariable("OD_TEST_ILSPY_SETTINGS_FILE");
			if (Environment.GetEnvironmentVariable("OD_TEST_MODE") == "1" && !String.IsNullOrWhiteSpace(testSettings))
				return testSettings;

			if (App.CommandLineArguments.ConfigFile != null)
				return App.CommandLineArguments.ConfigFile;

			var assemblyLocation = typeof(MainWindow).Assembly.Location;
			if (!String.IsNullOrWhiteSpace(assemblyLocation))
			{
				string localPath = Path.Combine(Path.GetDirectoryName(assemblyLocation), "ILSpy.xml");
				if (File.Exists(localPath))
					return localPath;
			}

			return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "ICSharpCode", "ILSpy.xml");
		}
	}
}
