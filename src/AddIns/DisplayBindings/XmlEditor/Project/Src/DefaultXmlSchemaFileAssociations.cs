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
using ICSharpCode.Core;

namespace ICSharpCode.XmlEditor
{
	public class DefaultXmlSchemaFileAssociations : List<XmlSchemaFileAssociation>
	{
		const string MSBuild = "http://schemas.microsoft.com/developer/msbuild/2003";

		/// <summary>The XML editor's default associations of file extensions with schema namespaces.</summary>
		public DefaultXmlSchemaFileAssociations()
		{
			Add(new XmlSchemaFileAssociation(".addin", "http://www.icsharpcode.net/2005/addin"));
			Add(new XmlSchemaFileAssociation(".booproj", MSBuild));
			Add(new XmlSchemaFileAssociation(".config", "urn:app-config"));
			Add(new XmlSchemaFileAssociation(".csproj", MSBuild));
			Add(new XmlSchemaFileAssociation(".fsproj", MSBuild));
			Add(new XmlSchemaFileAssociation(".manifest", "urn:schemas-microsoft-com:asm.v1"));
			Add(new XmlSchemaFileAssociation(".nuspec", "http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd"));
			Add(new XmlSchemaFileAssociation(".proj", MSBuild));
			Add(new XmlSchemaFileAssociation(".pyproj", MSBuild));
			Add(new XmlSchemaFileAssociation(".rbproj", MSBuild));
			Add(new XmlSchemaFileAssociation(".vbproj", MSBuild));
			Add(new XmlSchemaFileAssociation(".vcxproj", MSBuild));
			Add(new XmlSchemaFileAssociation(".wixproj", MSBuild));
			Add(new XmlSchemaFileAssociation(".wxi", "http://schemas.microsoft.com/wix/2003/01/wi"));
			Add(new XmlSchemaFileAssociation(".wxl", "http://schemas.microsoft.com/wix/2006/localization"));
			Add(new XmlSchemaFileAssociation(".wxs", "http://schemas.microsoft.com/wix/2003/01/wi"));
			Add(new XmlSchemaFileAssociation(".xaml", "http://schemas.microsoft.com/winfx/avalon/2005"));
			Add(new XmlSchemaFileAssociation(".xsd", "http://www.w3.org/2001/XMLSchema", "xs"));
			Add(new XmlSchemaFileAssociation(".xsl", "http://www.w3.org/1999/XSL/Transform"));
		}
		
		public DefaultXmlSchemaFileAssociations(AddInTreeNode node)
		{
			GetDefaultAssociations(node);
		}
		
		void GetDefaultAssociations(AddInTreeNode node)
		{
			if (node != null) {
				foreach (Codon codon in node.Codons) {
					string fileExtension = codon.Id;
					string namespaceUri = codon.Properties["namespaceUri"];
					string namespacePrefix = codon.Properties["namespacePrefix"];
					Add(new XmlSchemaFileAssociation(fileExtension, namespaceUri, namespacePrefix));
				}			
			}
		}

		public XmlSchemaFileAssociation Find(string fileExtension)
		{
			fileExtension = fileExtension.ToLowerInvariant();
			foreach (XmlSchemaFileAssociation schemaAssociation in this) {
				if (schemaAssociation.FileExtension == fileExtension) {
					return schemaAssociation;
				}
			}
			return new XmlSchemaFileAssociation(String.Empty, String.Empty);
		}
	}
}
