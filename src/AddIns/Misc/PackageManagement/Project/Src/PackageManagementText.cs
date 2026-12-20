// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using ICSharpCode.Core;

namespace ICSharpCode.PackageManagement
{
	/// <summary>
	/// The package dialog's texts from the string resources (key "PackageManagement." + <c>name</c>), or the English text
	/// when the resource service is not running (unit tests) or has no such key.
	/// </summary>
	static class PackageManagementText
	{
		public static string Get(string name, string english) => Resource("PackageManagement." + name, english);

		/// <summary>Any resource by its full key, such as Global.Yes.</summary>
		public static string Resource(string key, string english)
		{
			try {
				return ResourceService.GetString(key) ?? english;
			} catch (Exception) {
				return english;
			}
		}

		public static string Format(string name, string english, params object[] args) => string.Format(Get(name, english), args);
	}
}
