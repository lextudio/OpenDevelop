using System;
using System.Collections.Generic;
using System.Linq;

namespace ICSharpCode.SettingsEditor
{
	/// <summary>The setting types the editor offers, by the names it shows (C# keywords, full names, special types).</summary>
	public sealed class SettingsTypes : ISettingsEntryHost
	{
		static readonly Type[] defaultAvailableTypes = {
			typeof(bool),
			typeof(byte),
			typeof(char),
			typeof(decimal),
			typeof(double),
			typeof(float),
			typeof(int),
			typeof(long),
			typeof(sbyte),
			typeof(short),
			typeof(string),
			typeof(System.Collections.Specialized.StringCollection),
			typeof(DateTime),
			typeof(System.Drawing.Color),
			typeof(System.Drawing.Font),
			typeof(System.Drawing.Point),
			typeof(System.Drawing.Size),
			typeof(Guid),
			typeof(TimeSpan),
			typeof(uint),
			typeof(ulong),
			typeof(ushort)
		};

		// After the type list: static fields initialize in order.
		public static readonly SettingsTypes Instance = new SettingsTypes();

		readonly List<(string Name, Type Type)> types;

		SettingsTypes()
		{
			types = defaultAvailableTypes.Select(t => (GetCSharpName(t), t))
				.Concat(SpecialTypeDescriptor.Descriptors.Select(d => (d.name, d.type)))
				.ToList();
		}

		/// <summary>The names, in the order the editor lists them.</summary>
		public IReadOnlyList<string> Names => types.Select(t => t.Name).ToArray();

		static string GetCSharpName(Type type)
		{
			if (type == typeof(bool)) return "bool";
			if (type == typeof(byte)) return "byte";
			if (type == typeof(char)) return "char";
			if (type == typeof(decimal)) return "decimal";
			if (type == typeof(double)) return "double";
			if (type == typeof(float)) return "float";
			if (type == typeof(int)) return "int";
			if (type == typeof(long)) return "long";
			if (type == typeof(sbyte)) return "sbyte";
			if (type == typeof(short)) return "short";
			if (type == typeof(string)) return "string";
			if (type == typeof(uint)) return "uint";
			if (type == typeof(ulong)) return "ulong";
			if (type == typeof(ushort)) return "ushort";
			if (type == typeof(void)) return "void";
			if (type == typeof(object)) return "object";
			return type.FullName;
		}

		public string GetDisplayNameForType(Type type)
		{
			if (type == null)
				return "(null)";
			foreach (SpecialTypeDescriptor d in SpecialTypeDescriptor.Descriptors) {
				if (type == d.type)
					return d.name;
			}
			return GetCSharpName(type);
		}

		public Type GetTypeByDisplayName(string displayName)
		{
			foreach (var (name, type) in types) {
				if (name == displayName)
					return type;
			}
			return null;
		}
	}
}
