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
using System.Linq;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;

namespace ICSharpCode.AvalonEdit.AddIn.Snippets
{
	/// <summary>
	/// SnippetManager singleton.
	/// </summary>
	public sealed class SnippetManager
	{
		readonly object lockObj = new object();

		/// <summary>The description of a template in the language of the IDE; {0} is the keyword.</summary>
		static string Text(string name, string keyword = null) =>
			StringParser.Format("${res:CodeTemplate." + name + "}", keyword);

		internal readonly List<CodeSnippetGroup> defaultSnippets = new List<CodeSnippetGroup> {
			new CodeSnippetGroup {
				Extensions = ".cs",
				Snippets = {
					new CodeSnippet {
						Name = "for",
						Description = Text("Loop", "for"),
						Text = "for (int ${counter=i} = 0; ${counter} < ${end}; ${counter}++) {\n\t${Selection}\n}",
						Keyword = "for"
					},
					new CodeSnippet {
						Name = "foreach",
						Description = Text("Loop", "foreach"),
						Text = "foreach (${var} ${element} in ${collection}) {\n\t${Selection}\n}",
						Keyword = "foreach"
					},
					/*new CodeSnippet {
						Name = "ff",
						Description = Text("Loop", "foreach"),
						Text = "foreach (var ${toElementName(items)} in ${items}) {\n\t${Selection}\n}",
						Keyword = "foreach"
					},*/
					new CodeSnippet {
						Name = "if",
						Description = Text("Statement", "if"),
						Text = "if (${condition}) {\n\t${Selection}\n}",
						Keyword = "if"
					},
					new CodeSnippet {
						Name = "ifnull",
						Description = Text("Statement", "if-null"),
						Text = "if (${condition} == null) {\n\t${Selection}\n}",
						Keyword = "if"
					},
					new CodeSnippet {
						Name = "ifnotnull",
						Description = Text("Statement", "if-not-null"),
						Text = "if (${condition} != null) {\n\t${Selection}\n}",
						Keyword = "if"
					},
					new CodeSnippet {
						Name = "ifelse",
						Description = Text("Statement", "if-else"),
						Text = "if (${condition}) {\n\t${Selection}\n} else {\n\t${Caret}\n}",
						Keyword = "if"
					},
					new CodeSnippet {
						Name = "while",
						Description = Text("Loop", "while"),
						Text = "while (${condition}) {\n\t${Selection}\n}",
						Keyword = "while"
					},
					new CodeSnippet {
						Name = "prop",
						Description = Text("Property"),
						Text = "public ${Type=object} ${Property=Property} { get; set; }${Caret}",
						Keyword = "event" // properties can be declared where events can be.
					},
					new CodeSnippet {
						Name = "propg",
						Description = Text("PropertyWithPrivateSetter"),
						Text = "public ${Type=object} ${Property=Property} { get; private set; }${Caret}",
						Keyword = "event"
					},
					new CodeSnippet {
						Name = "propfull",
						Description = Text("PropertyWithBackingField"),
						Text = "${type} ${toFieldName(name)};\n\npublic ${type=int} ${name=Property} {\n\tget { return ${toFieldName(name)}; }\n\tset { ${toFieldName(name)} = value; }\n}${Caret}",
						Keyword = "event"
					},
					new CodeSnippet {
						Name = "propall",
						Description = Text("PropertiesForAllFields"),
						Text = "${refactoring:propall}${Caret}",
						Keyword = "event"
					},
					new CodeSnippet {
						Name = "propdp",
						Description = Text("DependencyProperty"),
						Text = "public static readonly DependencyProperty ${name}Property =" + Environment.NewLine
							+ "\tDependencyProperty.Register(\"${name}\", typeof(${type}), typeof(${ClassName})," + Environment.NewLine
							+ "\t                            new FrameworkPropertyMetadata());" + Environment.NewLine
							+ "" + Environment.NewLine
							+ "public ${type=int} ${name=Property} {" + Environment.NewLine
							+ "\tget { return (${type})GetValue(${name}Property); }" + Environment.NewLine
							+ "\tset { SetValue(${name}Property, value); }"
							+ Environment.NewLine + "}${Caret}",
						Keyword = "event"
					},
					new CodeSnippet {
						Name = "ctor",
						Description = Text("Constructor"),
						Text = "public ${ClassName}(${anchor:parameterList})\n{\n\t${refactoring:ctor}\n}",
						Keyword = "event"
					},
					new CodeSnippet {
						Name = "switch",
						Description = Text("Statement", "Switch"),
						Text = "switch (${condition}) {\n\t${Caret}\n}",
						Keyword = "switch"
					},
					new CodeSnippet {
						Name = "try",
						Description = Text("Statement", "Try-catch"),
						Text = "try {\n\t${Selection}\n} catch (Exception) {\n\t${Caret}\n\tthrow;\n}",
						Keyword = "try"
					},
					new CodeSnippet {
						Name = "trycf",
						Description = Text("Statement", "Try-catch-finally"),
						Text = "try {\n\t${Selection}\n} catch (Exception) {\n\t${Caret}\n\tthrow;\n} finally {\n\t\n}",
						Keyword = "try"
					},
					new CodeSnippet {
						Name = "tryf",
						Description = Text("Statement", "Try-finally"),
						Text = "try {\n\t${Selection}\n} finally {\n\t${Caret}\n}",
						Keyword = "try"
					},
					new CodeSnippet {
						Name = "using",
						Description = Text("Statement", "Using"),
						Text = "using (${resource=null}) {\n\t${Selection}\n}",
						Keyword = "try" // using is not a good keyword, because it is usable outside of method bodies as well.
					},
				}
			},
			new CodeSnippetGroup {
				Extensions = ".vb",
				Snippets = {
					new CodeSnippet {
						Name = "If",
						Description = Text("Statement", "If"),
						Text = "If ${condition} Then\n" +
							"\t${Selection}\n" +
							"End If",
						Keyword = "If"
					},
					new CodeSnippet {
						Name = "IfElse",
						Description = Text("Statement", "If-Else"),
						Text = "If ${condition} Then\n" +
							"\t${Selection}\n" +
							"Else\n" +
							"\t${Caret}\n" +
							"End If",
						Keyword = "If"
					},
					new CodeSnippet {
						Name = "For",
						Description = Text("Loop", "For"),
						Text = "For ${counter=i} As ${type=Integer} = ${start=0} To ${end}\n" +
							"\t${Selection}\n" +
							"Next ${counter}",
						Keyword = "For"
					},
					new CodeSnippet {
						Name = "ForStep",
						Description = Text("LoopWithStep", "For"),
						Text = "For ${counter=i} As ${type=Integer} = ${start=0} To ${end} Step ${step=1}\n" +
							"\t${Selection}\n" +
							"Next ${counter}",
						Keyword = "For"
					},
					new CodeSnippet {
						Name = "DoLoopUn",
						Description = Text("Statement", "Do ... Loop Until"),
						Text = "Do\n" +
							"\t${Selection}\n" +
							"Loop Until ${expression}",
						Keyword = "Do"
					},
					new CodeSnippet {
						Name = "DoLoopWh",
						Description = Text("Statement", "Do ... Loop While"),
						Text = "Do\n" +
							"\t${Selection}\n" +
							"Loop While ${expression}",
						Keyword = "Do"
					},
					new CodeSnippet {
						Name = "DoWhile",
						Description = Text("Statement", "Do While ... Loop"),
						Text = "Do While ${expression}\n" +
							"\t${Selection}\n" +
							"Loop",
						Keyword = "Do"
					},
					new CodeSnippet {
						Name = "DoUntil",
						Description = Text("Statement", "Do Until ... Loop"),
						Text = "Do Until ${expression}\n" +
							"\t${Selection}\n" +
							"Loop",
						Keyword = "Do"
					},
					new CodeSnippet {
						Name = "ForEach",
						Description = Text("Statement", "For Each"),
						Text = "For Each ${item} As ${type} In ${collection}\n" +
							"\t${Selection}\n" +
							"Next",
						Keyword = "For"
					},
					new CodeSnippet {
						Name = "IfElseIf",
						Description = Text("Statement", "If ... ElseIf ... End If"),
						Text = @"If ${condition1} Then
	${Selection}
ElseIf ${condition2} Then
	${Caret}
Else

End If",
						Keyword = "If"
					},
					new CodeSnippet {
						Name = "While",
						Description = Text("Statement", "While"),
						Text = @"While ${condition}
	${Selection}
End While",
						Keyword = "While"
					},
					new CodeSnippet {
						Name = "ctor",
						Description = Text("Constructor"),
						Text = @"Public Sub New(${anchor:parameterList})
	${refactoring:ctor}
End Sub",
						Keyword = "Sub"
					},
					new CodeSnippet {
						Name = "Select",
						Description = Text("Statement", "Select"),
						Text = @"Select Case ${variable}
    Case ${case1}
		${Selection}
    Case Else
		${Caret}
End Select",
						Keyword = "Select"
					},
					new CodeSnippet {
						Name = "Try",
						Description = Text("Statement", "Try-catch"),
						Text = "Try\n\t${Selection}\nCatch ${var=ex} As ${Exception=Exception}\n\t${Caret}\n\tThrow\nEnd Try",
						Keyword = "Try"
					},
					new CodeSnippet {
						Name = "TryCF",
						Description = Text("Statement", "Try-catch-finally"),
						Text = "Try\n\t${Selection}\nCatch ${var=ex} As ${Exception=Exception}\n\t${Caret}\n\tThrow\nFinally\n\t\nEnd Try",
						Keyword = "Try"
					},
					new CodeSnippet {
						Name = "TryF",
						Description = Text("Statement", "Try-finally"),
						Text = "Try\n\t${Selection}\nFinally\n\t${Caret}\nEnd Try",
						Keyword = "Try"
					},
					new CodeSnippet {
						Name = "Using",
						Description = Text("Statement", "Using"),
						Text = @"Using ${var=obj} As ${type}
	${Selection}
End Using",
						Keyword = "Using"
					},
					new CodeSnippet {
						Name = "propfull",
						Description = Text("Property"),
						Text = @"Private ${toFieldName(name)} As ${type}
Public Property ${name=Property} As ${type=Integer}
	Get
		Return ${toFieldName(name)}
	End Get
	Set(${value=value} As ${type})
		${toFieldName(name)} = ${value}
	End Set
End Property${Caret}",
						Keyword = "Property"
					},
				}
			}
		};
		
		public static readonly SnippetManager Instance = new SnippetManager();
		
		readonly List<ISnippetElementProvider> snippetElementProviders;
		
		public List<ISnippetElementProvider> SnippetElementProviders {
			get { return snippetElementProviders; }
		}
		
		private SnippetManager()
		{
			foreach (var g in defaultSnippets)
				g.Freeze();
			// The editor's own providers; the AddIn tree path they were listed in had no other contributors.
			snippetElementProviders = new List<ISnippetElementProvider> { new DefaultSnippetElementProvider(), new AnchorSnippetElementProvider() };
		}
		
		/// <summary>
		/// Loads copies of all code snippet groups.
		/// </summary>
		public List<CodeSnippetGroup> LoadGroups()
		{
			var savedSnippets = new List<CodeSnippetGroup>(SD.PropertyService.GetList<CodeSnippetGroup>("CodeSnippets"));
			
			// HACK: clone all groups to ensure we use instances independent from the PropertyService
			// this can be removed in SD5 where PropertyService.Get deserializes a new instance on every call.
			savedSnippets = savedSnippets.Select(g => new CodeSnippetGroup(g)).ToList();
			
			foreach (var group in savedSnippets) {
				var defaultGroup = defaultSnippets.FirstOrDefault(i => i.Extensions == group.Extensions);
				if (defaultGroup != null) {
					var merged = group.Snippets.Concat(
						defaultGroup.Snippets.Except(
							group.Snippets,
							new ByMemberComparer<CodeSnippet, string>(s => s.Name)
						).Select(s => new CodeSnippet(s)) // clone snippets so that defaultGroup is not modified
					).OrderBy(s => s.Name).ToList();
					group.Snippets.Clear();
					group.Snippets.AddRange(merged);
				}
			}
			
			foreach (var group in defaultSnippets.Except(savedSnippets, new ByMemberComparer<CodeSnippetGroup, string>(g => g.Extensions))) {
				savedSnippets.Add(new CodeSnippetGroup(group));
			}
			
			return savedSnippets;
		}
		
		sealed class ByMemberComparer<TObject, TMember> : IEqualityComparer<TObject>
		{
			readonly Func<TObject, TMember> selector;
			readonly IEqualityComparer<TMember> memberComparer = EqualityComparer<TMember>.Default;
			
			public ByMemberComparer(Func<TObject, TMember> selector)
			{
				this.selector = selector;
			}
			
			public bool Equals(TObject x, TObject y)
			{
				return memberComparer.Equals(selector(x), selector(y));
			}
			
			public int GetHashCode(TObject obj)
			{
				return memberComparer.GetHashCode(selector(obj));
			}
		}
		
		/// <summary>
		/// Saves the set of groups.
		/// </summary>
		public void SaveGroups(IEnumerable<CodeSnippetGroup> groups)
		{
			lock (lockObj) {
				activeGroups = null;
				List<CodeSnippetGroup> modifiedGroups = new List<CodeSnippetGroup>();
				
				foreach (var group in groups) {
					var defaultGroup = defaultSnippets.FirstOrDefault(i => i.Extensions == group.Extensions);
					
					IEnumerable<CodeSnippet> saveSnippets = group.Snippets;
					
					if (defaultGroup != null) {
						saveSnippets = group.Snippets.Except(defaultGroup.Snippets, CodeSnippetComparer.Instance);
					}
					
					// save all groups, even if they're empty
					var copy = new CodeSnippetGroup() {
						Extensions = group.Extensions
					};
					copy.Snippets.AddRange(saveSnippets);
					modifiedGroups.Add(copy);
				}
				
				SD.PropertyService.SetList("CodeSnippets", modifiedGroups);
			}
		}
		
		ReadOnlyCollection<CodeSnippetGroup> activeGroups;
		
		public ReadOnlyCollection<CodeSnippetGroup> ActiveGroups {
			get {
				lock (lockObj) {
					if (activeGroups == null) {
						activeGroups = LoadGroups().AsReadOnly();
						foreach (var g in activeGroups)
							g.Freeze();
					}
					return activeGroups;
				}
			}
		}
		
		public CodeSnippetGroup FindGroup(string extension)
		{
			foreach (CodeSnippetGroup g in ActiveGroups) {
				string[] extensions = g.Extensions.Split(';');
				foreach (string gext in extensions) {
					if (gext.Equals(extension, StringComparison.OrdinalIgnoreCase))
						return g;
				}
			}
			return null;
		}
		
		public CodeSnippet FindSnippet(string extension, string name)
		{
			CodeSnippetGroup g = FindGroup(extension);
			if (g != null) {
				return g.Snippets.FirstOrDefault(s => s.Name == name);
			}
			return null;
		}
	}
}
