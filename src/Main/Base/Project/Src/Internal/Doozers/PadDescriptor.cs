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
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>
	/// Indicates the default position for a pad.
	/// This is a bit-flag enum, Hidden can be combined with the directions.
	/// </summary>
	[Flags]
	public enum DefaultPadPositions
	{
		None = 0,
		Right = 1,
		Left = 2,
		Bottom = 4,
		Top = 8,
		Hidden = 16,
		/// <summary>Shown in its own floating window the first time (combined with a docking side it returns to).</summary>
		Floating = 32
	}
	
	/// <summary>
	/// Describes a pad.
	/// </summary>
	public class PadDescriptor : IDisposable
	{
		string @class;
		string title;
		string icon;
		string category;
		string shortcut;
		string id;
		
		AddIn addIn;
		Type padType;
		
		string serviceInterfaceName;
		Type serviceInterface;
		string toolPaneClass;
		
		IPadContent padContent;
		bool        padContentCreated;
		
		/// <summary>
		/// Creates a new pad descriptor from the AddIn tree.
		/// </summary>
		public PadDescriptor(Codon codon)
		{
			if (codon == null)
				throw new ArgumentNullException("codon");
			addIn = codon.AddIn;
			id = codon.Id;
			shortcut = codon.Properties["shortcut"];
			category = codon.Properties["category"];
			icon = codon.Properties["icon"];
			title = codon.Properties["title"];
			@class = codon.Properties["class"];
			serviceInterfaceName = codon.Properties["serviceInterface"];
			toolPaneClass = codon.Properties["toolPane"];
			if (!string.IsNullOrEmpty(codon.Properties["defaultPosition"])) {
				DefaultPosition = (DefaultPadPositions)Enum.Parse(typeof(DefaultPadPositions), codon.Properties["defaultPosition"]);
			}
			if (!string.IsNullOrEmpty(codon.Properties["dockedTo"]))
				DockedTo = codon.Properties["dockedTo"];
		}
		
		/// <summary>
		/// Creates a pad descriptor for the specified pad type.
		/// </summary>
		public PadDescriptor(Type padType, string title, string icon)
		{
			if (padType == null)
				throw new ArgumentNullException("padType");
			if (title == null)
				throw new ArgumentNullException("title");
			if (icon == null)
				throw new ArgumentNullException("icon");
			this.padType = padType;
			this.@class = padType.FullName;
			this.title = title;
			this.icon = icon;
			this.category = "none";
			this.shortcut = "";
			this.serviceInterface = null;
		}
		
		/// <summary>
		/// Returns the title of the pad.
		/// </summary>
		public string Title {
			get {
				return StringParser.Parse(title);
			}
		}
		
		/// <summary>
		/// Returns the icon bitmap resource name of the pad. May be an empty string
		/// if the pad has no icon defined.
		/// </summary>
		public string Icon {
			get {
				return icon;
			}
		}
		
		/// <summary>
		/// Returns the category (this is used for defining where the menu item to
		/// this pad goes)
		/// </summary>
		public string Category {
			get {
				return category;
			}
			set {
				if (value == null)
					throw new ArgumentNullException("value");
				category = value;
			}
		}
		
		/// <summary>
		/// Returns the menu shortcut for the view menu item.
		/// </summary>
		/// <summary>The id of the &lt;Pad&gt; codon this pad was declared with; null for a pad created from a type.</summary>
		public string Id {
			get { return id; }
		}

		public string Shortcut {
			get {
				return shortcut;
			}
			set {
				if (value == null)
					throw new ArgumentNullException("value");
				shortcut = value;
			}
		}
		
		/// <summary>
		/// Creates the tool pane model an extension's pad declared (its codon's <c>toolPane</c> class), or returns null when it
		/// declared none.
		/// </summary>
		public object CreateToolPane()
		{
			return string.IsNullOrEmpty(toolPaneClass) || addIn == null ? null : addIn.CreateObject(toolPaneClass);
		}

		/// <summary>
		/// Gets the name of the pad class.
		/// </summary>
		public string Class {
			get {
				return @class;
			}
		}
		
		/// <summary>
		/// Gets the type of the service interface.
		/// </summary>
		public Type ServiceInterface {
			get {
				if (serviceInterface == null && addIn != null && !string.IsNullOrEmpty(serviceInterfaceName)) {
					serviceInterface = addIn.FindType(serviceInterfaceName);
				}
				return serviceInterface;
			}
		}
		
		/// <summary>
		/// Gets/sets the default position of the pad.
		/// </summary>
		public DefaultPadPositions DefaultPosition { get; set; }

		/// <summary>
		/// The class of the pad this one is first shown beside, as a tab of the same pane (an extension tool window's
		/// DockedTo placement); null to dock at <see cref="DefaultPosition"/>, which is also the fallback when that pad is
		/// not shown.
		/// </summary>
		public string DockedTo { get; set; }
		
		/// <summary>
		/// The conditions under which the pad is shown, for a pad whose codon says <c>visibleWhen="dynamic"</c> (an
		/// extension tool window's VisibleWhen); null for any other pad. The workbench re-evaluates them.
		/// </summary>
		public System.Collections.Generic.IReadOnlyList<ICondition> VisibleWhen { get; set; }

		/// <summary>True when the pad has no <see cref="VisibleWhen"/> conditions or they all hold now.</summary>
		public bool IsVisibleNow(object parameter)
			=> VisibleWhen == null || Condition.GetFailedAction(VisibleWhen, parameter) == ConditionFailedAction.Nothing;

		public IPadContent PadContent {
			get {
				CreatePad();
				return padContent;
			}
		}
		
		public void Dispose()
		{
			if (padContent != null) {
				padContent.Dispose();
				padContent = null;
			}
		}
		
		/// <summary>
		/// Creates the content of a pad whose class is an AddIn type, or returns null to let the class be instantiated
		/// as usual. The IDE installs the OpenDevelop.Extensibility tool window hook here.
		/// </summary>
		public static Func<Type, IPadContent> AddInTypePadCreator { get; set; }

		public void CreatePad()
		{
			if (SD.MainThread.InvokeRequired) {
				throw new InvalidOperationException("This action could trigger pad creation and is only valid on the main thread!");
			}
			if (!padContentCreated) {
				padContentCreated = true;
				try {
					if (addIn != null) {
						LoggingService.Debug("Creating pad " + Class + "...");
						Type type = AddInTypePadCreator != null ? addIn.FindType(Class) : null;
						padContent = (type != null ? AddInTypePadCreator(type) : null) ?? (IPadContent)addIn.CreateObject(Class);
					} else {
						padContent = (IPadContent)Activator.CreateInstance(padType);
					}
				} catch (Exception ex) {
					SD.MessageService.ShowException(ex, "Error creating pad instance");
				}
			}
		}
		
		public void BringPadToFront() => BringPadToFront(activate: true);

		/// <param name="activate">Whether the pad gets the keyboard; else it stays where it is.</param>
		public void BringPadToFront(bool activate)
		{
			CreatePad();
			if (padContent == null) return;
			if (activate)
				SD.Workbench.ActivatePad(this);
			else
				SD.Workbench.BringPadForward(this);
		}
		
		public override string ToString()
		{
			return "[PadDescriptor " + this.Class + "]";
		}
	}
}
