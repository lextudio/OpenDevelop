// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace ICSharpCode.SharpDevelop.Project
{
	// Changes to the profiles that are there. Like AddProfile, each one replaces only the bytes it is about.
	public static partial class LaunchSettingsEditor
	{
		/// <summary>An object's members, in file order, with the byte offsets of their parts.</summary>
		sealed class ObjectSpan
		{
			public int OpenEnd;
			public int CloseStart;
			public readonly List<MemberSpan> Members = new();
		}

		sealed class MemberSpan
		{
			public string Name = string.Empty;
			public int Start, NameEnd, ValueStart, ValueEnd;
			public JsonTokenType Type;
			public ObjectSpan? Object;
		}

		/// <summary>The names of every profile, whatever its kind.</summary>
		/// <exception cref="LaunchSettingsEditException">The text is not valid JSON.</exception>
		public static IReadOnlyList<string> GetProfileNames(string text)
		{
			string body = WithoutMark(text, out _);
			if (string.IsNullOrWhiteSpace(body))
				return Array.Empty<string>();
			return Profiles(Encoding.UTF8.GetBytes(body))?.Members.Select(m => m.Name).ToArray() ?? Array.Empty<string>();
		}

		/// <summary>Removes a profile, with the comments between it and the one before it.</summary>
		/// <exception cref="LaunchSettingsEditException">There is no such profile, or the text is not valid JSON.</exception>
		public static string RemoveProfile(string text, string name)
			=> Edit(text, name, (bytes, profiles, profile) => RemoveMember(bytes, profiles, profile));

		/// <exception cref="LaunchSettingsEditException">There is no such profile, or one has the new name already.</exception>
		public static string RenameProfile(string text, string name, string newName)
			=> Edit(text, name, (bytes, profiles, profile) => {
				CheckNew(profiles, newName, except: profile);
				return Replace(bytes, profile.Start, profile.NameEnd, Quote(newName));
			});

		/// <summary>Adds a copy of a profile, with its comments, after the last one.</summary>
		/// <exception cref="LaunchSettingsEditException">There is no such profile, or one has the new name already.</exception>
		public static string DuplicateProfile(string text, string name, string newName)
			=> Edit(text, name, (bytes, profiles, profile) => {
				CheckNew(profiles, newName, except: null);
				int end = profiles.Members[^1].ValueEnd;
				string copy = Encoding.UTF8.GetString(bytes, profile.ValueStart, profile.ValueEnd - profile.ValueStart);
				return Replace(bytes, end, end, "," + Separator(bytes, profile) + Quote(newName) + ": " + copy);
			});

		/// <summary>
		/// Sets a property of a profile, or removes it (<paramref name="value"/> null). A property that holds a number or a
		/// boolean keeps its kind when the new value has it too; a new one holding <c>true</c> or <c>false</c> is a boolean.
		/// </summary>
		/// <exception cref="LaunchSettingsEditException">There is no such profile, or the property is an object or an array.</exception>
		public static string SetProfileProperty(string text, string name, string property, string? value)
			=> Edit(text, name, (bytes, profiles, profile) => {
				ObjectSpan members = profile.Object ?? throw new LaunchSettingsEditException("The launch profile '" + name + "' is not an object; it was not changed.");
				MemberSpan? member = members.Members.FirstOrDefault(m => m.Name == property);
				if (member?.Type is JsonTokenType.StartObject or JsonTokenType.StartArray)
					throw new LaunchSettingsEditException("The property '" + property + "' of the launch profile '" + name + "' is not a text; it was not changed.");
				if (value == null)
					return member == null ? Encoding.UTF8.GetString(bytes) : RemoveMember(bytes, members, member);
				if (member != null)
					return Replace(bytes, member.ValueStart, member.ValueEnd, Literal(value, member.Type));
				string added = Quote(property) + ": " + Literal(value, JsonTokenType.True);
				if (members.Members.Count > 0)
					return Replace(bytes, members.Members[^1].ValueEnd, members.Members[^1].ValueEnd, "," + Separator(bytes, members.Members[^1]) + added);
				string indent = Separator(bytes, profile);
				return Replace(bytes, members.OpenEnd, members.OpenEnd, indent + (indent.Contains('\n') ? "  " : "") + added + (members.CloseStart == members.OpenEnd ? indent : ""));
			});

		static string Edit(string text, string name, Func<byte[], ObjectSpan, MemberSpan, string> edit)
		{
			string body = WithoutMark(text, out string mark);
			byte[] bytes = Encoding.UTF8.GetBytes(body);
			ObjectSpan? profiles = string.IsNullOrWhiteSpace(body) ? null : Profiles(bytes);
			MemberSpan profile = profiles?.Members.FirstOrDefault(m => m.Name == name)
				?? throw new LaunchSettingsEditException("launchSettings.json has no profile named '" + name + "'.");
			return mark + edit(bytes, profiles!, profile);
		}

		static string WithoutMark(string text, out string mark)
		{
			bool marked = !string.IsNullOrEmpty(text) && text[0] == '﻿';
			mark = marked ? "﻿" : string.Empty;
			return marked ? text.Substring(1) : text ?? string.Empty;
		}

		static void CheckNew(ObjectSpan profiles, string newName, MemberSpan? except)
		{
			if (string.IsNullOrWhiteSpace(newName))
				throw new ArgumentException("A profile needs a name.", nameof(newName));
			if (profiles.Members.Any(m => m != except && m.Name == newName))
				throw new LaunchSettingsEditException("launchSettings.json already has a profile named '" + newName + "'.");
		}

		static string RemoveMember(byte[] bytes, ObjectSpan owner, MemberSpan member)
		{
			int index = owner.Members.IndexOf(member);
			if (index > 0) // with the comma before it; one after it stays valid
				return Replace(bytes, owner.Members[index - 1].ValueEnd, member.ValueEnd, string.Empty);
			if (owner.Members.Count > 1)
				return Replace(bytes, member.Start, owner.Members[1].Start, string.Empty);
			return Replace(bytes, owner.OpenEnd, owner.CloseStart, string.Empty);
		}

		static string Literal(string value, JsonTokenType kind)
		{
			if (kind is JsonTokenType.True or JsonTokenType.False && value is "true" or "false")
				return value;
			if (kind == JsonTokenType.Number && decimal.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint,
					System.Globalization.CultureInfo.InvariantCulture, out decimal number))
				return number.ToString(System.Globalization.CultureInfo.InvariantCulture);
			return Quote(value);
		}

		/// <summary>What goes before a member that is added beside <paramref name="sibling"/>: its line break and indentation, or a space on one line.</summary>
		static string Separator(byte[] bytes, MemberSpan sibling)
		{
			string? indent = LineIndent(bytes, sibling.Start);
			if (indent == null)
				return " ";
			return (Encoding.UTF8.GetString(bytes).Contains("\r\n") ? "\r\n" : "\n") + indent;
		}

		static string Replace(byte[] bytes, int start, int end, string replacement)
			=> Encoding.UTF8.GetString(bytes, 0, start) + replacement + Encoding.UTF8.GetString(bytes, end, bytes.Length - end);

		/// <summary>The <c>profiles</c> object, or null when the file has none.</summary>
		static ObjectSpan? Profiles(byte[] bytes)
		{
			try {
				var reader = new Utf8JsonReader(bytes, ReaderOptions);
				if (!ReadSkippingComments(ref reader) || reader.TokenType != JsonTokenType.StartObject)
					throw new LaunchSettingsEditException("launchSettings.json is not a JSON object; it was not changed.");
				ObjectSpan root = ReadObject(ref reader);
				while (reader.Read()) { } // throws on anything after the object
				return root.Members.FirstOrDefault(m => m.Name == "profiles")?.Object;
			} catch (JsonException ex) {
				throw new LaunchSettingsEditException("launchSettings.json is not valid JSON (" + ex.Message + "); it was not changed.");
			}
		}

		static ObjectSpan ReadObject(ref Utf8JsonReader reader)
		{
			var span = new ObjectSpan { OpenEnd = (int)reader.BytesConsumed };
			while (ReadSkippingComments(ref reader) && reader.TokenType == JsonTokenType.PropertyName) {
				int start = (int)reader.TokenStartIndex;
				// BytesConsumed is after the colon; the name ends with its quote.
				var member = new MemberSpan { Name = reader.GetString()!, Start = start, NameEnd = start + reader.ValueSpan.Length + 2 };
				if (!ReadSkippingComments(ref reader))
					break;
				member.ValueStart = (int)reader.TokenStartIndex;
				member.Type = reader.TokenType;
				if (reader.TokenType == JsonTokenType.StartObject)
					member.Object = ReadObject(ref reader);
				else if (reader.TokenType == JsonTokenType.StartArray)
					reader.Skip();
				member.ValueEnd = (int)reader.BytesConsumed;
				span.Members.Add(member);
			}
			span.CloseStart = (int)reader.TokenStartIndex;
			return span;
		}
	}
}
