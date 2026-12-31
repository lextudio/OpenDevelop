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
using System.CodeDom;
using System.CodeDom.Compiler;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.TypeSystem;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Parser;
using ICSharpCode.AvalonEdit.Document;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Registered in /SharpDevelop/CustomTools/
	/// </summary>
	public interface ICustomTool
	{
		void GenerateCode(FileProjectItem item, CustomToolContext context);
	}
	
	#region CustomToolContext
	/// <summary>
	/// Provides ProgressMonitor and MessageView to custom tools.
	/// Also provides helper methods that are useful for custom tools.
	/// </summary>
	public sealed class CustomToolContext
	{
		IProject project;
		IProgressMonitor progressMonitor;
		internal bool RunningSeparateThread;
		
		public CustomToolContext(IProject project)
			: this(project, new DummyProgressMonitor())
		{
		}
		
		public CustomToolContext(IProject project, IProgressMonitor progressMonitor)
		{
			if (project == null)
				throw new ArgumentNullException("project");
			this.project = project;
			this.ProgressMonitor = progressMonitor;
		}
		
		/// <summary>
		/// Returns the project the custom tool is being run for. The IProject interface
		/// is not thread-safe!
		/// </summary>
		public IProject Project {
			get { return project; }
		}
		
		public string OutputNamespace { get; set; }
		
		/// <summary>
		/// Runs a method asynchronously. Prevents another CustomTool invocation
		/// on the same file while action is running.
		/// </summary>
		public void Run(Action action)
		{
			RunAsync(() => {
				action();
				return Task.CompletedTask;
			});
		}

		/// <summary>
		/// Like <see cref="Run"/> for a method that awaits: no thread is held while it does. Another CustomTool
		/// invocation on the same file waits until its task has finished.
		/// </summary>
		public void RunAsync(Func<Task> action)
		{
			RunningSeparateThread = true;
			Task.Run(async () => {
				try {
					await action().ConfigureAwait(false);
				} catch (Exception ex) {
					SD.MessageService.ShowException(ex);
				} finally {
					CustomToolsService.NotifyAsyncFinish(this);
				}
			}).FireAndForget();
		}
		
		static MessageViewCategory customToolMessageView;
		
		internal static MessageViewCategory StaticMessageView {
			get {
				if (customToolMessageView == null) {
					MessageViewCategory.Create(ref customToolMessageView, "Custom Tool");
				}
				return customToolMessageView;
			}
		}
		
		/// <summary>
		/// Returns the message view where custom tools can write to. This member is thread-safe.
		/// </summary>
		public MessageViewCategory MessageView {
			get {
				return StaticMessageView;
			}
		}
		
		public string GetOutputFileName(FileProjectItem baseItem, string additionalExtension)
		{
			return GetOutputFileName(baseItem, additionalExtension, true);
		}
		
		public string GetOutputFileName(FileProjectItem baseItem, string additionalExtension, bool isPrimaryOutput)
		{
			if (baseItem == null)
				throw new ArgumentNullException("baseItem");
			if (baseItem.Project != project)
				throw new ArgumentException("baseItem is not from project this CustomToolContext belongs to");
			
			if (isPrimaryOutput) {
				string lastGenOutput = baseItem.GetEvaluatedMetadata("LastGenOutput");
				if (!string.IsNullOrEmpty(lastGenOutput)) {
					return Path.Combine(Path.GetDirectoryName(baseItem.FileName), lastGenOutput);
				}
			}
			
			string newExtension = null;
			var codeDomProvider = project.CreateCodeDomProvider();
			if (codeDomProvider != null) {
				newExtension = codeDomProvider.FileExtension;
			}
			if (string.IsNullOrEmpty(newExtension)) {
				if (string.IsNullOrEmpty(additionalExtension)) {
					newExtension = ".unknown";
				} else {
					newExtension = additionalExtension;
					additionalExtension = "";
				}
			}
			if (!newExtension.StartsWith(".", StringComparison.Ordinal)) {
				newExtension = "." + newExtension;
			}
			
			string newFileName = Path.ChangeExtension(baseItem.FileName, additionalExtension + newExtension);
			int retryIndex = 0;
			while (true) {
				FileProjectItem item = project.FindFile(FileName.Create(newFileName));
				// If the file does not exist in the project, we can use that name.
				if (item == null)
					return newFileName;
				// If the file already exists in the project, use it only if it belongs to our base item
				if (string.Equals(item.DependentUpon, Path.GetFileName(baseItem.FileName), StringComparison.OrdinalIgnoreCase))
					return newFileName;
				// Otherwise, find another free file name
				retryIndex++;
				newFileName = Path.ChangeExtension(baseItem.FileName, additionalExtension + retryIndex + newExtension);
			}
		}
		
		public FileProjectItem EnsureOutputFileIsInProject(FileProjectItem baseItem, string outputFileName)
		{
			return EnsureOutputFileIsInProject(baseItem, outputFileName, true);
		}
		
		public FileProjectItem EnsureOutputFileIsInProject(FileProjectItem baseItem, string outputFileName, bool isPrimaryOutput)
		{
			if (baseItem == null)
				throw new ArgumentNullException("baseItem");
			if (baseItem.Project != project)
				throw new ArgumentException("baseItem is not from project this CustomToolContext belongs to");
			
			SD.MainThread.VerifyAccess();
			bool saveProject = false;
			// Setting metadata may create the items of the project again: the item of the caller can be an old one.
			FileProjectItem currentBaseItem = project.FindFile(baseItem.FileName) ?? baseItem;
			if (isPrimaryOutput) {
				if (currentBaseItem.GetEvaluatedMetadata("LastGenOutput") != Path.GetFileName(outputFileName)) {
					saveProject = true;
					CustomToolsService.SetMetadata(currentBaseItem, "LastGenOutput", Path.GetFileName(outputFileName));
				}
			}
			FileProjectItem outputItem = project.FindFile(FileName.Create(outputFileName));
			if (outputItem == null && project is MSBuildBasedProject msbuildProject) {
				// The wildcards of an SDK-style project include the new file by themselves; naming it again would include it twice.
				msbuildProject.PerformUpdateOnProjectFile(() => { });
				outputItem = project.FindFile(FileName.Create(outputFileName));
			}
			if (outputItem != null) {
				// Recording LastGenOutput above can have brought the file into the project already, so being there says nothing about its metadata.
				if (!string.Equals(outputItem.DependentUpon, Path.GetFileName(baseItem.FileName), StringComparison.OrdinalIgnoreCase)) {
					CustomToolsService.SetMetadata(outputItem, "AutoGen", "True");
					outputItem = project.FindFile(FileName.Create(outputFileName));
					CustomToolsService.SetMetadata(outputItem, "DependentUpon", Path.GetFileName(baseItem.FileName));
					outputItem = project.FindFile(FileName.Create(outputFileName));
					SD.FileService.FireFileCreated(outputFileName, false);
					saveProject = true;
					ProjectBrowserPad.RefreshView();
				}
			} else {
				outputItem = new FileProjectItem(project, ItemType.Compile);
				outputItem.FileName = FileName.Create(outputFileName);
				outputItem.DependentUpon = Path.GetFileName(baseItem.FileName);
				outputItem.SetEvaluatedMetadata("AutoGen", "True");
				project.Items.Add(outputItem);
				SD.FileService.FireFileCreated(outputFileName, false);
				saveProject = true;
				ProjectBrowserPad.RefreshView();
			}
			if (saveProject) {
				project.Save();
				// The project has the file by now, so ProjectFilesMonitor finds nothing new.
				ICSharpCode.ILSpy.Util.MessageBus.Send(this, new ProjectFilesChangedMessageEventArgs(new[] { project }));
			}
			return outputItem;
		}
		
		public void WriteCodeDomToFile(FileProjectItem baseItem, string outputFileName, CodeCompileUnit ccu)
		{
			SD.MainThread.VerifyAccess();
			
			string codeOutput;
			using (StringWriter writer = new StringWriter()) {
				project.GenerateCodeFromCodeDom(ccu, writer);
				codeOutput = writer.ToString();
			}
			
			FileUtility.ObservedSave(delegate(FileName fileName) {
			                         	File.WriteAllText(fileName, codeOutput, Encoding.UTF8);
			                         },
			                         FileName.Create(outputFileName), FileErrorPolicy.Inform);
			EnsureOutputFileIsInProject(baseItem, outputFileName);
			SD.ParserService.ParseAsync(FileName.Create(outputFileName), new StringTextSource(codeOutput)).FireAndForget();
		}
		
		public void GenerateCodeDom(FileProjectItem baseItem, string outputFileName, Func<CodeCompileUnit> func)
		{
			Run(delegate {
			         	CodeCompileUnit ccu = func();
			         	SD.MainThread.InvokeAsyncAndForget(() => WriteCodeDomToFile(baseItem, outputFileName, ccu));
			         });
		}
		
		/// <summary>
		/// Gets/Sets the progress monitor this tool can report progress to. This property can never be null.
		/// </summary>
		public IProgressMonitor ProgressMonitor {
			get { return progressMonitor; }
			set {
				if (value == null)
					throw new ArgumentNullException("value");
				progressMonitor = value;
			}
		}
	}
	#endregion
	
	#region CustomToolDescriptor
	sealed class CustomToolDescriptor
	{
		string name;
		string fileNamePattern;
		string className;
		ICustomTool tool;
		AddIn addIn;
		
		public string Name {
			get { return name; }
		}
		
		public ICustomTool Tool {
			get {
				if (tool == null) {
					var creator = CustomToolsService.AddInTypeToolCreator;
					Type type = creator != null ? addIn.FindType(className) : null;
					tool = (type != null ? creator(type) : null) ?? (ICustomTool)addIn.CreateObject(className);
				}
				return tool;
			}
		}
		
		/// <summary>Whether a new file the tool can run on gets it as its Generator (the codon's defaultForNewFiles).</summary>
		public bool DefaultForNewFiles { get; set; }

		public bool CanRunOnFile(string fileName)
		{
			if (string.IsNullOrEmpty(fileNamePattern)) // no regex specified
				return true;
			return Regex.IsMatch(fileName, fileNamePattern, RegexOptions.IgnoreCase);
		}
		
		public CustomToolDescriptor(string name, string fileNamePattern, string className, AddIn addIn)
		{
			this.name = name;
			this.fileNamePattern = fileNamePattern;
			this.className = className;
			this.addIn = addIn;
		}
	}
	#endregion
	
	#region CustomToolDoozer
	/// <summary>
	/// Creates CustomToolDescriptor objects.
	/// </summary>
	/// <attribute name="id" use="required">
	/// ID used to identify the custom tool.
	/// </attribute>
	/// <attribute name="class" use="required">
	/// Name of the ICustomTool class.
	/// </attribute>
	/// <attribute name="fileNamePattern" use="optional">
	/// Regular expression that specifies the file names for which the custom tool
	/// can be used. Example: "\.res(x|ources)$"
	/// </attribute>
	/// <usage>Only in /SharpDevelop/CustomTools</usage>
	/// <returns>
	/// An CustomToolDescriptor object that wraps a ICustomTool object.
	/// </returns>
	/// <example title="Strongly typed resource generator">
	/// &lt;Path name = "/SharpDevelop/CustomTools"&gt;
	/// 	&lt;CustomTool id    = "ResXFileCodeGenerator"
	/// 	            class = "ResourceEditor.ResourceCodeGeneratorTool"
	/// 	            fileNamePattern = "\.res(x|ources)$"/&gt;
	/// &lt;/Path&gt;
	/// </example>
#pragma warning disable OD0001 // The IDE's own AddIn tree: the generated manifests are read through it.
	public sealed class CustomToolDoozer : IDoozer
#pragma warning restore OD0001
	{
		/// <summary>
		/// Gets if the doozer handles codon conditions on its own.
		/// If this property return false, the item is excluded when the condition is not met.
		/// </summary>
		public bool HandleConditions {
			get {
				return false;
			}
		}
		
		/// <summary>
		/// Creates an item with the specified sub items. And the current
		/// Condition status for this item.
		/// </summary>
		public object BuildItem(BuildItemArgs args)
		{
			Codon codon = args.Codon;
			return new CustomToolDescriptor(codon.Id, codon.Properties["fileNamePattern"],
			                                codon.Properties["class"], codon.AddIn) {
				DefaultForNewFiles = string.Equals(codon.Properties["defaultForNewFiles"], "true", StringComparison.OrdinalIgnoreCase)
			};
		}
	}
	#endregion
	
	#region CustomToolsService
	public static class CustomToolsService
	{
		/// <summary>
		/// Set by the IDE at startup: given the class a CustomTool codon names, returns the tool for an
		/// OpenDevelop.Extensibility custom tool, or null for an ordinary <see cref="ICustomTool"/> class.
		/// </summary>
		public static Func<Type, ICustomTool> AddInTypeToolCreator { get; set; }

		class CustomToolRun {
			internal CustomToolContext context;
			internal string file;
			internal FileProjectItem baseItem;
			internal ICustomTool customTool;
			internal bool showMessageBoxOnErrors;
			
			public CustomToolRun(CustomToolContext context, string file, FileProjectItem baseItem, ICustomTool customTool, bool showMessageBoxOnErrors)
			{
				this.context = context;
				this.file = file;
				this.baseItem = baseItem;
				this.customTool = customTool;
				this.showMessageBoxOnErrors = showMessageBoxOnErrors;
			}
		}
		
		static bool initialized;
		static Queue<CustomToolRun> toolRuns = new Queue<CustomToolRun>();
		static Dictionary<string, CustomToolDescriptor> toolDict;
		static List<CustomToolDescriptor> customToolList;
		static CustomToolRun activeToolRun;
		static BeforeBuildCustomToolRunner beforeBuildCustomToolRunner;
		
		internal static void Initialize()
		{
			customToolList = AddInTree.BuildItems<CustomToolDescriptor>("/SharpDevelop/CustomTools", null, false);
			toolDict = new Dictionary<string, CustomToolDescriptor>(StringComparer.OrdinalIgnoreCase);
			foreach (CustomToolDescriptor desc in customToolList) {
				toolDict[desc.Name] = desc;
			}
			
			if (!initialized) {
				initialized = true;
				FileUtility.FileSaved += OnFileSaved;
			}
			
			beforeBuildCustomToolRunner = new BeforeBuildCustomToolRunner();
		}
		
		static void OnFileSaved(object sender, FileNameEventArgs e)
		{
			IProject project = SD.ProjectService.FindProjectContainingFile(e.FileName);
			if (project == null) return;
			FileProjectItem item = project.FindFile(e.FileName);
			if (item == null) return;
			if (!string.IsNullOrEmpty(item.CustomTool)) {
				RunCustomTool(item, false);
			}
		}
		
		public static IEnumerable<string> GetCustomToolNames()
		{
			return customToolList.ConvertAll<string>(delegate(CustomToolDescriptor desc) {
			                                         	return desc.Name;
			                                         });
		}
		
		/// <summary>
		/// The custom tool a new file named <paramref name="fileName"/> should get as its Generator: the first tool whose
		/// codon says defaultForNewFiles and whose fileNamePattern matches; null when none does.
		/// </summary>
		public static string GetDefaultCustomToolForNewFile(string fileName)
		{
			if (customToolList == null || string.IsNullOrEmpty(fileName))
				return null;
			return customToolList.FirstOrDefault(desc => desc.DefaultForNewFiles && desc.CanRunOnFile(fileName))?.Name;
		}

		/// <summary>
		/// Gives files that are new in the project, or have a new name, the custom tool that is the default for their names. A tool
		/// that a file has already stays. The caller saves the project; its items may be created again.
		/// </summary>
		public static void SetDefaultCustomTools(IProject project, IEnumerable<string> fileNames)
		{
			foreach (string fileName in fileNames) {
				if (GetDefaultCustomToolForNewFile(fileName) is { } tool
				    && project.FindFile(FileName.Create(fileName)) is { } item && string.IsNullOrEmpty(item.CustomTool))
					SetMetadata(item, "Generator", tool);
			}
		}

		/// <summary>MSBuild refuses to change an item that a wildcard of the SDK brings: the project file gets an Update element for it.</summary>
		internal static void SetMetadata(FileProjectItem item, string name, string value)
		{
			if (item.Project is MSBuildBasedProject project)
				project.SetItemMetadata(item, name, value);
			else
				item.SetEvaluatedMetadata(name, value);
		}

		public static IEnumerable<string> GetCompatibleCustomToolNames(FileProjectItem item)
		{
			string fileName = item.FileName;
			foreach (CustomToolDescriptor desc in customToolList) {
				if (desc.CanRunOnFile(fileName)) {
					yield return desc.Name;
				}
			}
		}
		
		public static ICustomTool GetCustomTool(string name)
		{
			lock (toolDict) {
				CustomToolDescriptor tool;
				if (toolDict.TryGetValue(name, out tool))
					return tool.Tool;
				else
					return null;
			}
		}
		
		/// <summary>
		/// Runs the custom tool specified by the base items' CustomTool property on the base item.
		/// </summary>
		public static void RunCustomTool(FileProjectItem baseItem, bool showMessageBoxOnErrors)
		{
			if (baseItem == null)
				throw new ArgumentNullException("baseItem");
			
			if (string.IsNullOrEmpty(baseItem.CustomTool))
				return;
			
			ICustomTool customTool = GetCustomTool(baseItem.CustomTool);
			if (customTool == null) {
				string message = StringParser.Format("${res:SharpDevelop.CustomTool.NotFound}", baseItem.CustomTool);
				if (!baseItem.CustomTool.StartsWith("MSBuild:")) {
					CustomToolContext.StaticMessageView.AppendLine(message);
				}
				if (showMessageBoxOnErrors) {
					SD.MessageService.ShowError(message);
				}
			} else {
				RunCustomTool(baseItem, customTool, showMessageBoxOnErrors);
			}
		}
		
		/// <summary>
		/// Runs the specified custom tool on the base item.
		/// </summary>
		public static void RunCustomTool(FileProjectItem baseItem, ICustomTool customTool, bool showMessageBoxOnErrors)
		{
			if (baseItem == null)
				throw new ArgumentNullException("baseItem");
			if (customTool == null)
				throw new ArgumentNullException("customTool");
			SD.MainThread.VerifyAccess();
			
			string fileName = baseItem.FileName;
			if (toolRuns.Any(run => FileUtility.IsEqualFileName(run.file, fileName)))
			{
				// file already in queue, do not enqueue it again
				return;
			}
			CustomToolContext context = new CustomToolContext(baseItem.Project);
			context.OutputNamespace = baseItem.GetEvaluatedMetadata("CustomToolNamespace");
			if (string.IsNullOrEmpty(context.OutputNamespace)) {
				context.OutputNamespace = GetDefaultNamespace(baseItem.Project, baseItem.FileName);
			}
			RunCustomTool(new CustomToolRun(context, fileName, baseItem, customTool, showMessageBoxOnErrors));
		}
		
		/// <summary>
		/// Gets the namespace the file should have in the specified project.
		/// </summary>
		public static string GetDefaultNamespace(IProject project, string fileName)
		{
			if (project == null)
				throw new ArgumentNullException("project");
			if (fileName == null)
				throw new ArgumentNullException("fileName");
		
			return project.GetDefaultNamespace(fileName);
		}
		
		static void RunCustomTool(CustomToolRun run)
		{
			if (activeToolRun != null) {
				toolRuns.Enqueue(run);
			} else {
				try {
					run.customTool.GenerateCode(run.baseItem, run.context);
				} catch (Exception ex) {
					LoggingService.Error(ex);
					string message = StringParser.Format("${res:SharpDevelop.CustomTool.Failed}", run.baseItem.CustomTool);
					run.context.MessageView.AppendLine(message);
					if (run.showMessageBoxOnErrors) {
						SD.MessageService.ShowError(message + Environment.NewLine + ex.ToString());
					}
				}
				if (run.context.RunningSeparateThread) {
					activeToolRun = run;
				}
			}
		}
		
		internal static void NotifyAsyncFinish(CustomToolContext context)
		{
			SD.MainThread.InvokeAsyncAndForget(delegate {
				activeToolRun = null;
				if (toolRuns.Count > 0) {
					CustomToolRun nextRun = toolRuns.Dequeue();
					if (nextRun != null) {
						RunCustomTool(nextRun);
					}
				}
			});
		}
	}
	#endregion
	
	// Note: ExecuteCustomToolCommand (WinForms ProjectBrowser FileNode "Run Custom Tool" context-menu
	// command) was removed - it depends on the excluded ExtTreeView-based Solution Explorer FileNode type.
}
