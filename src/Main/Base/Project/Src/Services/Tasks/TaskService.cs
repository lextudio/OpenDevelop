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
using System.IO;
using System.Linq;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Parser;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop
{
	public class TaskService
	{
		static List<SDTask> tasks = new List<SDTask>();
		
		static Dictionary<TaskType, int> taskCount = new Dictionary<TaskType, int>();
		
		static MessageViewCategory buildMessageViewCategory = new MessageViewCategory("Build", "${res:MainWindow.Windows.OutputWindow.BuildCategory}");
		
		public static MessageViewCategory BuildMessageViewCategory {
			get {
				return buildMessageViewCategory;
			}
		}
		
		public static int TaskCount {
			get {
				return tasks.Count - GetCount(TaskType.Comment);
			}
		}
		
		public static IEnumerable<SDTask> Tasks {
			get {
				foreach (SDTask task in tasks) {
					if (task.TaskType != TaskType.Comment) {
						yield return task;
					}
				}
			}
		}
		
		public static IEnumerable<SDTask> CommentTasks {
			get {
				foreach (SDTask task in tasks) {
					if (task.TaskType == TaskType.Comment) {
						yield return task;
					}
				}
			}
		}
		
		public static int GetCount(TaskType type)
		{
			if (!taskCount.ContainsKey(type)) {
				return 0;
			}
			return taskCount[type] - tasks.Count(task => task.TaskType == type && IsRepeatedByBuild(task));
		}
		
		/// <summary>The Error List's scope and source choice.</summary>
		public static ErrorListFilter ErrorListFilter { get; } = new ErrorListFilter();

		/// <summary>The number of tasks of a type within the Error List's scope and source.</summary>
		public static int ListedCount(TaskType type) => tasks.Count(t => t.TaskType == type && ErrorListFilter.Matches(t));

		static HashSet<(FileName, int, int, string)> buildKeys;

		/// <summary>True for a live task the last build reports too; it is listed and counted once, as the build's.</summary>
		public static bool IsRepeatedByBuild(SDTask task)
		{
			if (!task.IsLive)
				return false;
			buildKeys ??= tasks.Where(t => !t.IsLive).Select(t => (t.FileName, t.Line, t.Column, t.Description)).ToHashSet();
			return buildKeys.Contains((task.FileName, task.Line, task.Column, task.Description));
		}

		/// <summary>
		/// After <paramref name="changed"/>, a build's task, was added or removed: puts its live twins into or takes
		/// them out of <paramref name="listed"/>, as <paramref name="shows"/> says now.
		/// </summary>
		public static void UpdateLiveTwins(IList<SDTask> listed, SDTask changed, Func<SDTask, bool> shows)
		{
			if (changed.IsLive)
				return;
			foreach (SDTask task in tasks) {
				if (!task.IsLive || task.Line != changed.Line || task.Column != changed.Column
				    || task.FileName != changed.FileName || task.Description != changed.Description)
					continue;
				if (!shows(task))
					listed.Remove(task);
				else if (!listed.Contains(task))
					listed.Add(task);
			}
		}

		/// <summary>
		/// Replaces the live tasks of <paramref name="owner"/> (an open editor) with <paramref name="current"/>, keeping
		/// those that did not change; an empty list removes them all.
		/// </summary>
		public static void SetLiveTasks(object owner, IEnumerable<SDTask> current)
		{
			ArgumentNullException.ThrowIfNull(owner);
			// Looked up by key: searching the old list for every new task took 9 s of UI thread for the 15,000
			// diagnostics of one file (doc/technotes/avalonedit-performance.md). Equal tasks pair up in list order,
			// the first old one with the first new one, as that search did.
			var old = new Dictionary<(TaskType, int, int, FileName, string), Queue<SDTask>>();
			var removed = new HashSet<SDTask>();
			foreach (SDTask task in tasks) {
				if (!ReferenceEquals(task.LiveOwner, owner))
					continue;
				var key = (task.TaskType, task.Line, task.Column, task.FileName, task.Description);
				if (!old.TryGetValue(key, out var same))
					old[key] = same = new Queue<SDTask>();
				same.Enqueue(task);
				removed.Add(task);
			}
			var added = new List<SDTask>();
			foreach (SDTask task in current) {
				if (old.TryGetValue((task.TaskType, task.Line, task.Column, task.FileName, task.Description), out var same) && same.Count > 0) {
					removed.Remove(same.Dequeue());
				} else {
					task.LiveOwner = owner;
					added.Add(task);
				}
			}
			// In list order, as before; the list changes while they are removed.
			foreach (SDTask task in tasks.Where(removed.Contains).ToList())
				Remove(task);
			foreach (SDTask task in added)
				Add(task);
		}

		/// <summary>Errors or warnings of a build or another command; live tasks do not count.</summary>
		public static bool SomethingWentWrong {
			get {
				return tasks.Any(t => !t.IsLive && t.TaskType is TaskType.Error or TaskType.Warning);
			}
		}
		
		public static bool HasCriticalErrors(bool treatWarningsAsErrors)
		{
			if (treatWarningsAsErrors) {
				return SomethingWentWrong;
			} else {
				return tasks.Any(t => !t.IsLive && t.TaskType == TaskType.Error);
			}
		}
		
		internal static void Initialize()
		{
			// avoid trouble with double initialization
			SD.ParserService.ParseInformationUpdated -= ParserService_ParseInformationUpdated;
			SD.ParserService.ParseInformationUpdated += ParserService_ParseInformationUpdated;
			MessageBus<SolutionClosedMessageEventArgs>.Subscribers -= ProjectServiceSolutionClosed;
			MessageBus<SolutionClosedMessageEventArgs>.Subscribers += ProjectServiceSolutionClosed;
		}
		
		static void ParserService_ParseInformationUpdated(object sender, ParseInformationEventArgs e)
		{
			if (e.NewUnresolvedFile == SD.ParserService.GetExistingUnresolvedFile(e.FileName)) {
				// Call UpdateCommentTags only for the main parse information (if a file is in multiple projects),
				// and only if the results haven't already been replaced with a more recent ParseInformation.
				if (e.NewParseInformation != null) {
					UpdateCommentTags(e.FileName, e.NewParseInformation.TagComments);
				} else {
					UpdateCommentTags(e.FileName, new List<TagComment>());
				}
			}
		}
		
		static void ProjectServiceSolutionClosed(object sender, EventArgs e)
		{
			Clear();
		}
		
		public static void Clear()
		{
			taskCount.Clear();
			tasks.Clear();
			buildKeys = null;
			OnCleared(EventArgs.Empty);
		}
		
		public static void ClearExceptCommentTasks()
		{
			bool wasInUpdate = InUpdate;
			InUpdate = true;
			try {
				List<SDTask> kept = tasks.Where(t => t.TaskType == TaskType.Comment || t.IsLive).ToList();
				Clear();
				foreach (SDTask t in kept) {
					Add(t);
				}
			} finally {
				InUpdate = wasInUpdate;
			}
		}
		
		public static void Add(SDTask task)
		{
			tasks.Add(task);
			if (!task.IsLive)
				buildKeys = null;
			if (!taskCount.ContainsKey(task.TaskType)) {
				taskCount[task.TaskType] = 1;
			} else {
				taskCount[task.TaskType]++;
			}
			OnAdded(new TaskEventArgs(task));
		}
		
		public static void AddRange(IEnumerable<SDTask> tasks)
		{
			foreach (SDTask task in tasks) {
				Add(task);
			}
		}
		
		public static void Remove(SDTask task)
		{
			if (tasks.Contains(task)) {
				tasks.Remove(task);
				if (!task.IsLive)
					buildKeys = null;
				taskCount[task.TaskType]--;
				OnRemoved(new TaskEventArgs(task));
			}
		}
		
		/// <summary>Removes the errors and warnings that builds reported and that match; comment, live and other tasks stay.</summary>
		internal static void RemoveBuildErrors(Func<BuildError, bool> matches)
		{
			foreach (SDTask task in tasks.Where(t => t.BuildError != null && !t.IsLive && matches(t.BuildError)).ToList())
				Remove(task);
		}

		public static void UpdateCommentTags(FileName fileName, IEnumerable<TagComment> tagComments)
		{
			List<SDTask> newTasks = new List<SDTask>();
			foreach (TagComment tag in tagComments) {
				newTasks.Add(new SDTask(fileName,
				                        tag.Key + tag.CommentString,
				                        tag.Region.BeginColumn,
				                        tag.Region.BeginLine,
				                        TaskType.Comment));
			}
			List<SDTask> oldTasks = new List<SDTask>();
			
			foreach (SDTask task in CommentTasks) {
				if (task.FileName == fileName) {
					oldTasks.Add(task);
				}
			}
			
			for (int i = 0; i < newTasks.Count; ++i) {
				for (int j = 0; j < oldTasks.Count; ++j) {
					if (oldTasks[j] != null &&
					    newTasks[i].Line        == oldTasks[j].Line &&
					    newTasks[i].Column      == oldTasks[j].Column &&
					    newTasks[i].Description == oldTasks[j].Description)
					{
						newTasks[i] = null;
						oldTasks[j] = null;
						break;
					}
				}
			}
			
			foreach (SDTask task in newTasks) {
				if (task != null) {
					Add(task);
				}
			}
			
			foreach (SDTask task in oldTasks) {
				if (task != null) {
					Remove(task);
				}
			}
		}

		static void OnCleared(EventArgs e)
		{
			if (Cleared != null) {
				Cleared(null, e);
			}
		}
		
		static void OnAdded(TaskEventArgs e)
		{
			if (Added != null) {
				Added(null, e);
			}
		}
		
		static void OnRemoved(TaskEventArgs e)
		{
			if (Removed != null) {
				Removed(null, e);
			}
		}
		
		public static event TaskEventHandler Added;
		public static event TaskEventHandler Removed;
		public static event EventHandler     Cleared;
		
		static bool inUpdate;
		
		public static bool InUpdate {
			get {
				return inUpdate;
			}
			set {
				if (inUpdate != value) {
					inUpdate = value;
					
					if (InUpdateChanged != null) {
						InUpdateChanged(null, EventArgs.Empty);
					}
				}
			}
		}
		
		public static event EventHandler InUpdateChanged;
	}

	public sealed class TaskListService : ITaskListService
	{
		public void Add(HostTask task)
		{
			var taskType = task.TaskType switch {
				HostTaskType.Error   => TaskType.Error,
				HostTaskType.Warning => TaskType.Warning,
				_                    => TaskType.Message
			};
			var sdTask = new SDTask(task.FileName, task.Message, task.Column, task.Line, taskType);
			ICSharpCode.SharpDevelop.TaskService.Add(sdTask);
		}

		public void ClearExceptCommentTasks()
			=> ICSharpCode.SharpDevelop.TaskService.ClearExceptCommentTasks();

		public bool SomethingWentWrong
			=> ICSharpCode.SharpDevelop.TaskService.SomethingWentWrong;

		public bool HasCriticalErrors(bool treatWarningsAsErrors)
			=> ICSharpCode.SharpDevelop.TaskService.HasCriticalErrors(treatWarningsAsErrors);
	}
}
