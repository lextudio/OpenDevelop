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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Resources;
using System.Text;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>
	/// Manages the resource files that belong to an open forms designer view.
	/// </summary>
	internal sealed class ResourceStore : IDisposable
	{
		readonly FormsDesignerViewContent viewContent;
		
		public ResourceStore(FormsDesignerViewContent viewContent)
		{
			if (viewContent == null)
				throw new ArgumentNullException("viewContent");
			this.viewContent = viewContent;
		}
		
		// Culture name (or empty string) => Resources
		readonly Dictionary<string, ResourceStorage> resources = new Dictionary<string, ResourceStorage>();
		readonly Dictionary<OpenedFile, ResourceStorage> resourceByFile = new Dictionary<OpenedFile, ResourceStorage>();
		
		ResourceStorage GetResourceStorage(CultureInfo culture)
		{
			ResourceStorage storage;
			if (!resources.TryGetValue(culture.Name, out storage)) {
				storage = resources[culture.Name] = new ResourceStorage(culture.Name, viewContent.PrimaryFileName);
				string fileName = CalcResourceFileName(viewContent.PrimaryFileName, culture.Name);
				CreateOpenedFileForStorage(storage, fileName, File.Exists(fileName));
			}
			return storage;
		}
		
		public IResourceReader GetReader(CultureInfo info)
		{
			return this.GetResourceStorage(info).GetReader();
		}
		
		public IResourceWriter GetWriter(CultureInfo info)
		{
			return this.GetResourceStorage(info).GetWriter();
		}

		/// <summary>Creates the neutral form resource in the designer's in-memory document set,
		/// if it is not already present. The file is deliberately not written or added to the
		/// project here: the owning designer save performs both operations after its source and
		/// resource snapshots have been accepted together by the remote host.</summary>
		public OpenedFile GetOrCreateNeutralResource()
		{
			var storage = GetResourceStorage(CultureInfo.InvariantCulture);
			if (storage.IsNewFile)
				storage.InitializeEmptyResx();
			return storage.OpenedFile;
		}

		/// <summary>Registers the .resx files of a language: the default one, that of each parent culture that has one, and its
		/// own. A file that does not exist yet starts empty, and is only written when something is in it.</summary>
		public void OpenLanguage(string cultureName)
		{
			GetOrCreateNeutralResource();
			for (var culture = CultureInfo.GetCultureInfo(cultureName); culture.Name.Length > 0; culture = culture.Parent) {
				if (culture.Name != cultureName && !resources.ContainsKey(culture.Name) && !File.Exists(CalcResourceFileName(viewContent.PrimaryFileName, culture.Name)))
					continue;
				var storage = GetResourceStorage(culture);
				if (storage.IsNewFile) storage.InitializeEmptyResx();
			}
		}

		/// <summary>The registered files that <paramref name="cultureName"/> takes its values from, in the order in which a later one
		/// hides an earlier one.</summary>
		public IReadOnlyList<OpenedFile> FilesOfLanguage(string cultureName)
		{
			var names = new List<string>();
			for (var culture = CultureInfo.GetCultureInfo(cultureName); culture.Name.Length > 0; culture = culture.Parent)
				names.Insert(0, culture.Name);
			names.Insert(0, "");
			return names.Where(resources.ContainsKey).Select(name => resources[name].OpenedFile).ToList();
		}

		/// <summary>The languages that the form already has a .resx file for.</summary>
		public IEnumerable<string> ExistingLanguages()
		{
			var neutral = Path.GetFileNameWithoutExtension(CalcResourceFileName(viewContent.PrimaryFileName, ""));
			var directory = Path.GetDirectoryName(viewContent.PrimaryFileName);
			var onDisk = Directory.Exists(directory)
				? Directory.EnumerateFiles(directory, neutral + ".*.resx").Select(file => Path.GetFileNameWithoutExtension(file).Substring(neutral.Length + 1))
				: Enumerable.Empty<string>();
			return onDisk.Concat(resources.Keys.Where(name => name.Length > 0)).Distinct(StringComparer.OrdinalIgnoreCase);
		}

		/// <summary>Registers the form's existing neutral resource file for snapshotting. The
		/// out-of-process child can only read resources that the IDE deliberately includes; unlike
		/// <see cref="GetResourceStorage"/>, this never creates a new resource file.</summary>
		public void RegisterExistingNeutralResource()
		{
			if (resources.ContainsKey(CultureInfo.InvariantCulture.Name))
				return;
			string fileName = CalcResourceFileName(viewContent.PrimaryFileName, CultureInfo.InvariantCulture.Name);
			if (!File.Exists(fileName))
				return;
			var storage = resources[CultureInfo.InvariantCulture.Name] = new ResourceStorage(CultureInfo.InvariantCulture.Name, viewContent.PrimaryFileName);
			CreateOpenedFileForStorage(storage, fileName, isExistingFile: true);
		}
		
		void CreateOpenedFileForStorage(ResourceStorage storage, string fileName, bool isExistingFile)
		{
			storage.OpenedFile = SD.FileService.GetOrCreateOpenedFile(fileName);
			storage.IsNewFile = !isExistingFile;
			if (!isExistingFile && storage.OpenedFile.RegisteredViewContents.Count == 0) {
				storage.OpenedFile.SetData(new byte[0]);
			}
			resourceByFile[storage.OpenedFile] = storage;
			// adding the opened file to the view content will load the file content into ResourceStorage.buffer
			viewContent.AddResourceFile(storage.OpenedFile);
		}
		
		public void Dispose()
		{
			foreach (ResourceStorage rs in this.resources.Values) {
				rs.Dispose();
			}
			this.resources.Clear();
			this.resourceByFile.Clear();
		}
		
		public void Load(OpenedFile file, Stream stream)
		{
			resourceByFile[file].Load(stream);
		}
		
		public void Save(OpenedFile file, Stream stream)
		{
			resourceByFile[file].Save(stream, this);
		}

		/// <summary>Gets the authoritative in-memory bytes for a registered resource file.
		/// Remote snapshots and undo must use this rather than <see cref="OpenedFile.OpenRead"/>,
		/// because the latter can fall back to stale on-disk data after an editor view closes.</summary>
		public bool TryGetBytes(OpenedFile file, out byte[] bytes)
		{
			if (!resourceByFile.TryGetValue(file, out var storage)) {
				bytes = null;
				return false;
			}
			bytes = storage.GetBytes();
			return true;
		}

		/// <summary>Restores a registered resource as one logical in-memory value. Keeping the
		/// store buffer and OpenedFile cache together prevents a later Save from overwriting an
		/// undo-restored preview with stale resource bytes.</summary>
		public bool Restore(OpenedFile file, byte[] bytes)
		{
			if (!resourceByFile.TryGetValue(file, out var storage))
				return false;
			if (!storage.WouldChange(bytes))
				return true;
			// A separately opened .resx editor owns the bytes that OpenedFile will save. Do not
			// silently replace only our cache and let that editor write its stale document later.
			if (file.CurrentView != null && !ReferenceEquals(file.CurrentView, viewContent))
				throw new InvalidOperationException("Cannot restore a designer resource while it is open in another editor: " + file.FileName);
			storage.ReplaceBytes(bytes);
			file.SetData(bytes);
			return true;
		}

		public bool WouldRestoreChange(OpenedFile file, byte[] bytes)
		{
			return resourceByFile.TryGetValue(file, out var storage) && storage.WouldChange(bytes);
		}

		/// <summary>Whether a file that becomes active in the designer has nothing new, so that it need not be loaded.</summary>
		public bool IsUnchanged(OpenedFile file, byte[] bytes)
		{
			return resourceByFile.TryGetValue(file, out var storage) && storage.IsUnchanged(bytes);
		}

		public bool Contains(OpenedFile file)
		{
			return resourceByFile.ContainsKey(file);
		}

		/// <summary>Builds, but does not apply, an update for a supported existing image resource.
		/// The caller owns the surrounding source/resource transaction and child reload.</summary>
		public byte[] CreateExistingImageReplacement(OpenedFile file, string resourceKey, byte[] imageBytes)
		{
			if (!resourceByFile.ContainsKey(file))
				throw new InvalidOperationException("The resource file is not owned by this designer: " + file.FileName);
			if (!String.Equals(Path.GetExtension(file.FileName), ".resx", StringComparison.OrdinalIgnoreCase))
				throw new NotSupportedException("Only .resx image resources are supported.");
			if (!TryGetBytes(file, out var resourceBytes))
				throw new InvalidOperationException("The resource bytes are unavailable: " + file.FileName);
			return ResxImageResourceEditor.ReplaceExistingImage(resourceBytes, resourceKey, imageBytes);
		}

		/// <summary>Builds, but does not apply, a .resx with the binary-formatted object <paramref name="value"/> (an ImageList's
		/// <c>ImageStream</c>, as the designer host serialized it) stored under <paramref name="resourceKey"/>.</summary>
		public byte[] CreateBinaryObjectEntry(OpenedFile file, string resourceKey, string value)
		{
			if (!resourceByFile.ContainsKey(file) || !String.Equals(Path.GetExtension(file.FileName), ".resx", StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException("The resource file is not an owned .resx document.");
			if (!TryGetBytes(file, out var resourceBytes)) throw new InvalidOperationException("The resource bytes are unavailable: " + file.FileName);
			return ResxImageResourceEditor.SetBinaryObject(resourceBytes, resourceKey, value);
		}

		/// <summary>Builds, but does not apply, a .resx without the binary-formatted object entry <paramref name="resourceKey"/>.</summary>
		public byte[] RemoveBinaryObjectEntry(OpenedFile file, string resourceKey)
		{
			if (!resourceByFile.ContainsKey(file) || !String.Equals(Path.GetExtension(file.FileName), ".resx", StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException("The resource file is not an owned .resx document.");
			if (!TryGetBytes(file, out var resourceBytes)) throw new InvalidOperationException("The resource bytes are unavailable: " + file.FileName);
			return ResxImageResourceEditor.RemoveBinaryObject(resourceBytes, resourceKey);
		}

		public byte[] CreateImageEntry(OpenedFile file, string resourceKey, string resourceType, byte[] imageBytes)
		{
			if (!resourceByFile.ContainsKey(file) || !String.Equals(Path.GetExtension(file.FileName), ".resx", StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException("The resource file is not an owned .resx document.");
			if (!TryGetBytes(file, out var resourceBytes)) throw new InvalidOperationException("The resource bytes are unavailable: " + file.FileName);
			return ResxImageResourceEditor.AddImage(resourceBytes, resourceKey, resourceType, imageBytes);
		}
		
		public void MarkResourceFilesAsDirty()
		{
			foreach (ResourceStorage rs in resourceByFile.Values) {
				if (rs.HasPendingChanges && rs.OpenedFile != null) {
					// Without a view of its own the file saves what it was given.
					if (rs.OpenedFile.CurrentView == null)
						rs.OpenedFile.SetData(rs.GetBytes());
					rs.OpenedFile.MakeDirty();
				}
			}
		}
		
		public void CommitAllResourceChanges()
		{
			foreach (ResourceStorage rs in this.resources.Values) {
				rs.WriteResourcesToBuffer();
			}
		}
		
		#region ResourceStorage
		sealed class ResourceStorage
		{
			MemoryStream stream;
			IResourceWriter writer;
			byte[] buffer;
			bool hasLocalChanges;
			// What a new file starts with. As long as it has nothing else, there is no reason to write it.
			byte[] emptyDocument;
			readonly string cultureName;
			FileName parentDesignerSourceFileName;
			internal OpenedFile OpenedFile;
			internal bool IsNewFile;
			
			public ResourceStorage(string cultureName, FileName parentDesignerSourceFileName)
			{
				this.cultureName = cultureName;
				this.parentDesignerSourceFileName = parentDesignerSourceFileName;
			}
			
			public void Dispose()
			{
				if (this.stream != null) {
					this.writer.Dispose();
					this.stream.Dispose();
					this.writer = null;
					this.stream = null;
				}
				this.buffer = null;
			}
			
			/// <summary>
			/// Writes the byte array containing the most recent version of the resource
			/// represented by this instance into the private field "buffer", if a
			/// resource writer has previously been requested for this resource.
			/// </summary>
			public void WriteResourcesToBuffer()
			{
				if (this.stream != null) {
					this.writer.Close();
					this.writer.Dispose();
					this.buffer = this.stream.ToArray();
					this.writer = null;
					this.stream.Dispose();
					this.stream = null;
				}
			}

			public byte[] GetBytes()
			{
				WriteResourcesToBuffer();
				return buffer != null ? (byte[])buffer.Clone() : ReadFile();
			}

			public void ReplaceBytes(byte[] bytes)
			{
				WriteResourcesToBuffer();
				buffer = (byte[])bytes.Clone();
				hasLocalChanges = true;
			}

			public void InitializeEmptyResx()
			{
				// An empty buffer is what loading the new file's empty placeholder leaves behind; it is not a
				// document, so it must not stop the real ResX being generated.
				if (!IsNewFile || (buffer != null && buffer.Length != 0))
					return;
				// ResxImageResourceEditor works structurally, so a new file must start with a
				// real ResX document rather than the empty OpenedFile placeholder used while
				// legacy designer code is still deciding whether it needs resources.
				GetWriter().Generate();
				WriteResourcesToBuffer();
				emptyDocument = buffer;
				OpenedFile.SetData((byte[])buffer.Clone());
			}

			public bool HasPendingChanges {
				get {
					if (!hasLocalChanges)
						return false;
					if (stream != null)
						return true;
					if (IsNewFile && emptyDocument != null && BytesEqual(buffer, emptyDocument))
						return false;
					return !BytesEqual(buffer, ReadDiskBytes());
				}
			}

			public bool WouldChange(byte[] bytes)
			{
				if (stream != null)
					return true;
				return !BytesEqual(buffer ?? ReadFile(), bytes);
			}

			byte[] ReadFile()
			{
				using var stream = OpenFileContentAsMemoryStream(OpenedFile);
				return Corrected(stream.ToArray());
			}

			// Every reader of the store gets the corrected types. They are a change that waits for the first edit of the form: opening it
			// does not make the file dirty.
			byte[] Corrected(byte[] bytes)
			{
				var corrected = ResxImageResourceEditor.CorrectImageTypes(bytes);
				if (!ReferenceEquals(corrected, bytes)) {
					buffer ??= corrected;
					hasLocalChanges = true;
				}
				return corrected;
			}

			public bool IsUnchanged(byte[] bytes)
			{
				bytes = Corrected(bytes);
				// A new file is not on disk yet, and OpenedFile has given up its data at this point: it cannot be read again.
				if (buffer == null && IsNewFile && !File.Exists(OpenedFile.FileName) ? stream != null || bytes.Length != 0 : WouldChange(bytes))
					return false;
				buffer ??= bytes;
				return true;
			}

			byte[] ReadDiskBytes()
			{
				return File.Exists(OpenedFile.FileName) ? File.ReadAllBytes(OpenedFile.FileName) : null;
			}

			static bool BytesEqual(byte[] left, byte[] right)
			{
				if (ReferenceEquals(left, right))
					return true;
				if (left == null || right == null || left.Length != right.Length)
					return false;
				for (int i = 0; i < left.Length; i++)
					if (left[i] != right[i])
						return false;
				return true;
			}
			
			// load from OpenedFile into memory
			public void Load(Stream stream)
			{
				Dispose();
				
				this.buffer = new byte[stream.Length];
				int pos = 0;
				while (pos < buffer.Length)
					pos += stream.Read(buffer, pos, buffer.Length - pos);
				hasLocalChanges = false;
				buffer = Corrected(buffer);
			}
			
			/// <summary>
			/// Returns a new resource reader for this resource based on the most recent
			/// version available (either in memory or on disk).
			/// </summary>
			public IResourceReader GetReader()
			{
				if (this.buffer == null) {
					if (OpenedFile != null) {
						return CreateResourceReader(OpenFileContentAsMemoryStream(OpenedFile), GetResourceType(OpenedFile.FileName));
					} else {
						return null;
					}
				} else {
					ResourceType type = (OpenedFile != null) ? GetResourceType(OpenedFile.FileName) : ResourceType.Resx;
					return CreateResourceReader(new MemoryStream(this.buffer, false), type);
				}
			}
			
			static MemoryStream OpenFileContentAsMemoryStream(OpenedFile file)
			{
				Stream stream = file.OpenRead();
				MemoryStream ms = stream as MemoryStream;
				if (ms == null) {
					// copy stream content to memory
					try {
						ms = new MemoryStream();
						byte[] buffer = new byte[4096];
						int c;
						do {
							c = stream.Read(buffer, 0, buffer.Length);
							ms.Write(buffer, 0, c);
						} while (c > 0);
						ms.Position = 0;
					} finally {
						stream.Dispose();
					}
				}
				return ms;
			}
			
			/// <summary>
			/// Returns a new resource writer for this resource.
			/// According to the SDK documentation of IResourceService.GetResourceWriter,
			/// a new writer needs to be returned every time one is requested, discarding any
			/// data written by previously returned writers.
			/// </summary>
			public IResourceWriter GetWriter()
			{
				this.stream = new MemoryStream();
				this.writer = CreateResourceWriter(this.stream, GetResourceType(OpenedFile.FileName), parentDesignerSourceFileName);
				this.hasLocalChanges = true;
				return this.writer;
			}
			
			public void Save(Stream stream, ResourceStore resourceStore)
			{
				this.WriteResourcesToBuffer();
				// The file has been made already. Left empty, it would not build, and an existing one would lose its resources.
				if (buffer == null && !IsNewFile)
					buffer = GetBytes();
				if (buffer == null || buffer.Length == 0) {
					GetWriter().Generate();
					WriteResourcesToBuffer();
				}
				stream.Write(buffer, 0, buffer.Length);
				// SD2-1588:
				// The possible call to AddFileToProject below
				// can cause a Subversion add command for the file to be issued.
				// For this command to succeed,
				// Subversion seems to require delete access to the file.
				// Since the OpenedFile implementation does not grant
				// delete access (what is very reasonable imho),
				// close the stream here to "unlock" it.
				// Of course this only works as long as the OpenedFile
				// implementation does not require the stream to be left open
				// after the save operation.
				stream.Close();
				
				// Check for file existance before adding it to the project
				// because this may as well be a save operation to a
				// MemoryStream before the file has been written to disk
				// for the first time.
				if (IsNewFile && File.Exists(this.OpenedFile.FileName)) {
					resourceStore.AddFileToProject(this);
					IsNewFile = false;
				}
			}
		}
		#endregion
		
		internal enum ResourceType {
			Resx = 0,
			Resources = 1
		};
		
		void AddFileToProject(ResourceStorage storage)
		{
			FileName resourceFileName = storage.OpenedFile.FileName;
			FileName formFileName = viewContent.PrimaryFileName;
			IProject project = SD.ProjectService.FindProjectContainingFile(formFileName);
			
			if (project != null && IncludesResourcesItself(project, resourceFileName)) {
				// An item of its own would be a second one, and the build refuses that (NETSDK1022).
				SD.FileService.FireFileCreated(resourceFileName, false);
				return;
			}

			// Add this resource file to the project
			if (project != null && !project.IsFileInProject(resourceFileName)) {
				FileProjectItem newFileProjectItem = new FileProjectItem(project, ItemType.EmbeddedResource);
				newFileProjectItem.DependentUpon = Path.GetFileName(formFileName);
				newFileProjectItem.Include = FileUtility.GetRelativePath(project.Directory, resourceFileName);
				project.Items.Add(newFileProjectItem);
				SD.FileService.FireFileCreated(resourceFileName, false);

				// Nesting the new resource file under the form's node in the project tree is out
				// of MVP scope: ProjectBrowserPad is now a stub with no ProjectBrowserControl/
				// FindFileNode (see the ProjectBrowser addin cleanup notes) - the resource file
				// still gets added to the project and saved below, just without that tree nesting.
				project.Save();
			}
		}

		/// <summary>Whether the SDK of the project takes in every .resx file below the project's folder.</summary>
		static bool IncludesResourcesItself(IProject project, FileName fileName)
		{
			return project is MSBuildBasedProject { IsSdkStyleProject: true } sdkProject
				&& fileName.HasExtension(".resx") && FileUtility.IsBaseDirectory(project.Directory, fileName)
				&& IsOn("EnableDefaultItems") && IsOn("EnableDefaultEmbeddedResourceItems");

			bool IsOn(string property) => !"false".Equals(sdkProject.GetEvaluatedProperty(property), StringComparison.OrdinalIgnoreCase);
		}
		
		static string CalcResourceFileName(FileName formFileName, string cultureName)
		{
			StringBuilder resourceFileName = null;
			IProject project = SD.ProjectService.FindProjectContainingFile(formFileName);
			
			if (formFileName != null) {
				resourceFileName = new StringBuilder(Path.GetDirectoryName(formFileName));
			} else if (project != null) {
				resourceFileName = new StringBuilder(project.Directory);
			} else {
				// required for untitled files. Untitled files should NOT save their resources.
				resourceFileName = new StringBuilder(Path.GetTempPath());
			}
			resourceFileName.Append(Path.DirectorySeparatorChar);
			string sourceFileName = null;
			if (project != null && formFileName != null) {
				// Try to find the source file name by using the project dependencies first.
				FileProjectItem sourceItem = project.FindFile(formFileName);
				if (sourceItem != null && sourceItem.DependentUpon != null && sourceItem.DependentUpon.Length > 0) {
					sourceFileName = Path.GetFileNameWithoutExtension(sourceItem.DependentUpon);
				}
			}
			if (sourceFileName == null) {
				// If the source file name cannot be found using the project dependencies,
				// assume the resource file name to be equal to the current source file name.
				// Remove the ".Designer" part if present.
				sourceFileName = Path.GetFileNameWithoutExtension(formFileName);
				if (sourceFileName != null && sourceFileName.EndsWith(".designer", StringComparison.OrdinalIgnoreCase)) {
					sourceFileName = sourceFileName.Substring(0, sourceFileName.Length - 9);
				}
			}
			resourceFileName.Append(sourceFileName);
			
			if (!string.IsNullOrEmpty(cultureName)) {
				resourceFileName.Append('.');
				resourceFileName.Append(cultureName);
			}
			
			// Use .resources filename if file exists.
			if (File.Exists(resourceFileName.ToString() + ".resources")) {
				resourceFileName.Append(".resources");
			} else {
				resourceFileName.Append(".resx");
			}
			
			return resourceFileName.ToString();
		}
		
		internal static IResourceReader CreateResourceReader(Stream stream, ResourceType type)
		{
			if (stream.Length == 0)
				return null;
			if (type == ResourceType.Resources) {
				return new ResourceReader(stream);
			}
			return new ResXResourceReader(stream);
		}
		
		internal static IResourceWriter CreateResourceWriter(Stream stream, ResourceType type, FileName parentDesignerSourceFileName)
		{
			if (type == ResourceType.Resources) {
				return new ResourceWriter(stream);
			}
			return new ResXResourceWriter(stream, t => ResXConverter.ConvertTypeName(t, parentDesignerSourceFileName));
		}
		
		internal static ResourceType GetResourceType(FileName fileName)
		{
			if (fileName.HasExtension(".resx")) {
				return ResourceType.Resx;
			}
			return ResourceType.Resources;
		}
	}
}
