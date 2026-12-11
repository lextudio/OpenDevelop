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
using System.Text.RegularExpressions;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// A display binding class that several codons name, each configuring it through its own attributes: the IDE calls
	/// <see cref="Configure"/> once, right after creating the binding for a codon.
	/// </summary>
	public interface ICodonConfiguredDisplayBinding
	{
		void Configure(Codon codon);
	}

	public class DisplayBindingDescriptor
	{
		object binding;
		bool isSecondary;
		Codon codon;
		
		/// <summary>
		/// Gets the IDisplayBinding or ISecondaryDisplayBinding if it is already loaded,
		/// otherwise returns null.
		/// </summary>
		internal object GetLoadedBinding()
		{
			return binding;
		}
		
		/// <summary>
		/// Asked for the type a display binding codon names before it is created as an object: returns the binding for
		/// an OpenDevelop.Extensibility document editor (which is also an <see cref="ISecondaryDisplayBinding"/>), or
		/// null for an ordinary display binding class.
		/// </summary>
		public static Func<Type, IDisplayBinding> AddInTypeBindingCreator { get; set; }

		public IDisplayBinding Binding {
			get {
				CreateBinding();
				return binding as IDisplayBinding;
			}
		}
		
		public ISecondaryDisplayBinding SecondaryBinding {
			get {
				CreateBinding();
				return binding as ISecondaryDisplayBinding;
			}
		}
		
		void CreateBinding()
		{
			if (codon != null && binding == null) {
				var creator = AddInTypeBindingCreator;
				Type type = creator != null ? codon.AddIn.FindType(codon.Properties["class"]) : null;
				binding = (type != null ? creator(type) : null) ?? codon.AddIn.CreateObject(codon.Properties["class"]);
				// A generic binding that one codon per document kind configures (the design canvas's contributed designers).
				(binding as ICodonConfiguredDisplayBinding)?.Configure(codon);
			}
		}

		public bool IsSecondary {
			get { return isSecondary; }
		}
		
		public string Id { get; set; }
		public string Title { get; set; }
		public string FileNameRegex { get; set; }
		
		public DisplayBindingDescriptor(Codon codon)
		{
			if (codon == null)
				throw new ArgumentNullException("codon");
			
			isSecondary = codon.Properties["type"] == "Secondary";
			if (!isSecondary && codon.Properties["type"] != "" && codon.Properties["type"] != "Primary")
				SD.MessageService.ShowWarning("Unknown display binding type: " + codon.Properties["type"]);
			
			this.codon = codon;
			this.Id = codon.Id;
			
			string title = codon.Properties["title"];
			if (string.IsNullOrEmpty(title))
				this.Title = codon.Id;
			else
				this.Title = title;
			
			this.FileNameRegex = codon.Properties["fileNamePattern"];
		}
		
		public DisplayBindingDescriptor(IDisplayBinding binding)
		{
			if (binding == null)
				throw new ArgumentNullException("binding");
			
			this.isSecondary = false;
			this.binding = binding;
		}
		
		public DisplayBindingDescriptor(ISecondaryDisplayBinding binding)
		{
			if (binding == null)
				throw new ArgumentNullException("binding");
			
			this.isSecondary = true;
			this.binding = binding;
		}
		
		/// <summary>
		/// Gets if the display binding can possibly open the file.
		/// If this method returns false, it cannot open it; if the method returns
		/// true, it *might* open it.
		/// Call Binding.CanCreateContentForFile() to know for sure if the binding
		/// will open the file.
		/// </summary>
		/// <remarks>
		/// This method is used to skip loading addins like the ResourceEditor which cannot
		/// attach to a certain file name for sure.
		/// </remarks>
		public bool CanOpenFile(string fileName)
		{
			string fileNameRegex = StringParser.Parse(this.FileNameRegex);
			if (fileNameRegex == null || fileNameRegex.Length == 0) // no regex specified
				return true;
			if (fileName == null) // regex specified but file has no name
				return false;
			return Regex.IsMatch(fileName, fileNameRegex, RegexOptions.IgnoreCase);
		}
		
		public override string ToString()
		{
			return string.Format("[DisplayBindingDescriptor Id={1} Binding={0}]", binding, Id);
		}

	}
}
