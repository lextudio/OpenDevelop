using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Dom;
using Microsoft.Build.Exceptions;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// A shared project (<c>.shproj</c>): a list of files, kept in its <c>.projitems</c>, that other projects import
	/// and compile. It has no output of its own, so building it does nothing.
	/// </summary>
	public sealed class SharedProject : AbstractProject
	{
		readonly SharedProjectItemsFile itemsFile;
		readonly ItemCollection items;
		bool loading;

		public SharedProject(ProjectLoadInformation information)
			: base(AsSharedProject(information))
		{
			items = new ItemCollection(this);
			try {
				var guid = XDocument.Load(information.FileName).Descendants()
					.FirstOrDefault(e => e.Name.LocalName == "ProjectGuid");
				if (guid != null && Guid.TryParse(guid.Value, out var idGuid))
					base.IdGuid = idGuid;
				itemsFile = new SharedProjectItemsFile(SharedProjectItemsFile.Locate(information.FileName));
			} catch (XmlException ex) {
				throw new ProjectLoadException(ex.Message, ex);
			} catch (InvalidProjectFileException ex) {
				throw new ProjectLoadException(ex.Message, ex);
			} catch (IOException ex) {
				throw new ProjectLoadException(ex.Message, ex);
			}
			LoadItems();
		}

		// The solution writers take the type from the load information, which .slnx does not fill in.
		static ProjectLoadInformation AsSharedProject(ProjectLoadInformation information)
		{
			information.TypeGuid = ProjectTypeGuids.SharedProject;
			return information;
		}

		/// <summary>The full path of the <c>.projitems</c> file.</summary>
		public string ItemsFileName => itemsFile.FilePath;

		public override IMutableModelCollection<ProjectItem> Items {
			get {
				// The .projitems can change under us (a source control update, say); the project watcher
				// only watches the .shproj.
				if (!loading && !SD.MainThread.InvokeRequired && itemsFile.ChangedOnDisk)
					ReloadItems();
				return items;
			}
		}

		// A half written file or one with merge conflicts keeps the old list; the next version is read again.
		void ReloadItems()
		{
			try {
				itemsFile.Reload();
			} catch (Exception ex) when (ex is InvalidProjectFileException || ex is IOException || ex is UnauthorizedAccessException) {
				LoggingService.Warn("Cannot reload " + itemsFile.FilePath + ": " + ex.Message);
				return;
			}
			LoadItems();
		}

		void LoadItems()
		{
			loading = true;
			try {
				using (items.BatchUpdate()) {
					items.Clear();
					ClearFindFileCache();

					foreach (var entry in itemsFile.Entries) {
						var store = new ItemStore(this, entry);
						items.Add(new FileProjectItem(this, (IProjectItemBackendStore)store));
					}
				}
			} finally {
				loading = false;
			}
		}

		public override void Save(string fileName)
		{
			// The .shproj only imports the files, so there is nothing in it to write.
			try {
				lock (SyncRoot) {
					itemsFile.Save();
				}
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
				SD.MessageService.ShowErrorFormatted("${res:ProjectBrowser.SharedProject.SaveFailed}", Name, ex.Message);
				// What is on disk wins, so the list shows it and edits can be made again.
				ReloadItems();
			}
		}

		public override string RootNamespace {
			get { return string.IsNullOrEmpty(itemsFile.RootNamespace) ? Name : itemsFile.RootNamespace; }
			set { }
		}

		public override ItemType GetDefaultItemType(string fileName)
		{
			switch (Path.GetExtension(fileName).ToLowerInvariant()) {
				case ".cs":
				case ".vb":
					return ItemType.Compile;
				case ".xaml":
					return ItemType.Page;
				case ".resx":
					return ItemType.EmbeddedResource;
				default:
					return ItemType.None;
			}
		}

		public override IEnumerable<ReferenceProjectItem> ResolveAssemblyReferences(CancellationToken cancellationToken)
			=> Enumerable.Empty<ReferenceProjectItem>();

		public override Task<bool> BuildAsync(ProjectBuildOptions options, IBuildFeedbackSink feedbackSink, IProgressMonitor progressMonitor)
			=> Task.FromResult(true);

		protected override ProjectBehavior GetOrCreateBehavior()
		{
			// Like ErrorProject: the AddIn tree's behaviors are for projects that build and run.
			lock (SyncRoot) {
				if (projectBehavior == null)
					projectBehavior = new DefaultProjectBehavior(this);
				return projectBehavior;
			}
		}

		public override void Dispose()
		{
			base.Dispose();
			itemsFile?.Dispose();
		}

		void ItemAdded(ProjectItem item)
		{
			if (item.Project != this)
				throw new ArgumentException("item does not belong to this project", "item");
			if (item.IsAddedToProject)
				throw new ArgumentException("item is already added to project", "item");
			var metadata = item.MetadataNames.Select(name => new KeyValuePair<string, string>(name, item.GetMetadata(name))).ToArray();
			var entry = itemsFile.Add(item.ItemType.ItemName, Path.Combine(Directory, item.Include), metadata);
			item.BuildItem = new ItemStore(this, entry);
			ClearFindFileCache();
			SD.GetService<IProjectServiceRaiseEvents>()?.RaiseProjectItemAdded(new ProjectItemEventArgs(this, item));
		}

		void ItemRemoved(ProjectItem item)
		{
			var store = (ItemStore)item.BuildItem;
			// Detaching copies the values the item has now, so it must happen before the element goes.
			item.BuildItem = null;
			itemsFile.Remove(store.Entry);
			ClearFindFileCache();
			SD.GetService<IProjectServiceRaiseEvents>()?.RaiseProjectItemRemoved(new ProjectItemEventArgs(this, item));
		}

		sealed class ItemCollection : NullSafeSimpleModelCollection<ProjectItem>
		{
			readonly SharedProject project;

			public ItemCollection(SharedProject project)
			{
				this.project = project;
			}

			protected override void OnAdd(ProjectItem item)
			{
				if (!project.loading) {
					project.ThreadAffinity.VerifyAccess();
					project.ItemAdded(item);
				}
				base.OnAdd(item);
			}

			protected override void OnRemove(ProjectItem item)
			{
				if (!project.loading) {
					project.ThreadAffinity.VerifyAccess();
					project.ItemRemoved(item);
				}
				base.OnRemove(item);
			}
		}

		sealed class ItemStore : IProjectItemBackendStore
		{
			readonly SharedProject project;
			public readonly SharedProjectItemsFile.Entry Entry;

			public ItemStore(SharedProject project, SharedProjectItemsFile.Entry entry)
			{
				this.project = project;
				this.Entry = entry;
			}

			public IProject Project => project;

			public string UnevaluatedInclude {
				get { return Entry.UnevaluatedInclude; }
				set { EvaluatedInclude = value; }
			}

			// Relative to the project's folder, as for every other project item.
			public string EvaluatedInclude {
				get { return Path.GetRelativePath(project.Directory, Entry.FullPath); }
				set { project.itemsFile.SetFullPath(Entry, Path.Combine(project.Directory, value)); }
			}

			public ItemType ItemType {
				get { return new ItemType(Entry.ItemType); }
				set { project.itemsFile.SetItemType(Entry, value.ItemName); }
			}

			public string GetEvaluatedMetadata(string name)
			{
				var value = Entry.GetMetadata(name);
				return value == null ? null : MSBuildInternals.Unescape(value);
			}

			public string GetMetadata(string name) => Entry.GetMetadata(name) ?? string.Empty;

			public bool HasMetadata(string name) => Entry.GetMetadata(name) != null;

			public void RemoveMetadata(string name) => project.itemsFile.SetMetadata(Entry, name, null);

			public void SetEvaluatedMetadata(string name, string value) => SetMetadata(name, MSBuildInternals.Escape(value));

			public void SetMetadata(string name, string value) => project.itemsFile.SetMetadata(Entry, name, value);

			public IEnumerable<string> MetadataNames => Entry.MetadataNames.ToArray();
		}
	}
}
