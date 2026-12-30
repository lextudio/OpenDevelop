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

using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Hornung.ResourceToolkit.ResourceFileContent
{
	/// <summary>
	/// Describes the content of a .resx resource file. The file is read and changed as text: no type of an entry is loaded, no
	/// file that an entry refers to is opened, and only the entry that changes is written.
	/// </summary>
	public class ResXResourceFileContent : ResourcesResourceFileContent
	{
		ResXDocument document;
		
		public ResXResourceFileContent(string fileName) : base(fileName)
		{
		}
		
		protected override void LoadContent()
		{
			using (FileStream stream = File.Open(this.FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
				this.document = new ResXDocument(stream);
			}
			foreach (ResXDocument.Entry entry in this.document.Entries) {
				this.LoadedData[entry.Name] = IsText(entry) ? entry.Value : new ResXValue(entry.Type ?? entry.MimeType, entry.Value);
			}
		}
		
		static bool IsText(ResXDocument.Entry entry)
		{
			return entry.MimeType == null && (entry.Type == null || entry.Type.Split(',')[0].Trim() == "System.String");
		}
		
		protected override void SaveContent()
		{
			using (FileStream stream = File.Open(this.FileName, FileMode.Open, FileAccess.Write)) {
				this.document.Save(stream);
			}
		}
		
		// The last entry with a name is the one that counts, as for the .NET reader.
		ResXDocument.Entry Find(string key)
		{
			return this.document.Entries.Last(entry => entry.Name == key);
		}
		
		public override void Add(string key, object value)
		{
			if (!this.ContainsKey(key)) {
				this.document.Add(key).SetText((string)value);
			}
			base.Add(key, value);
		}
		
		public override void SetValue(string key, object value)
		{
			if (this.ContainsKey(key)) {
				this.Find(key).SetText((string)value);
			}
			base.SetValue(key, value);
		}
		
		public override void RenameKey(string oldName, string newName)
		{
			if (this.ContainsKey(oldName) && !this.ContainsKey(newName)) {
				this.Find(oldName).Name = newName;
			}
			base.RenameKey(oldName, newName);
		}
		
		public override void RemoveKey(string key)
		{
			if (this.ContainsKey(key)) {
				this.document.Remove(this.Find(key));
			}
			base.RemoveKey(key);
		}
	}

	/// <summary>An entry of a .resx file that is not a text: a picture, a number, a reference to a file.</summary>
	public sealed class ResXValue
	{
		readonly string text;

		public ResXValue(string type, string text)
		{
			this.Type = type;
			this.text = text;
		}

		public string Type { get; }

		public override string ToString()
		{
			return this.text;
		}
	}
}
