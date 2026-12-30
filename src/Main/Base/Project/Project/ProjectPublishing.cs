#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Project.Publishing
{
	// The contract between the publish wizard (src/AddIns/Misc/Publishing) and what other add-ins add to it.
	// See doc/technotes/publish-wizard.md. It is not frozen yet: OpenDevelop.Extensibility gets it once it has proved itself.

	/// <summary>Adds formats to the wizard behind "Publish..." in a project's menu.</summary>
	public interface IPublishProvider
	{
		/// <summary>What the project can become, also what only another system can make, with the reason in <see cref="PublishFormat.Problem"/>. Nothing for a project of others.</summary>
		IEnumerable<PublishFormat> GetFormats(MSBuildBasedProject project);
	}

	/// <summary>All providers, in the order in which they came.</summary>
	public static class PublishProviders
	{
		static readonly List<IPublishProvider> providers = new();

		/// <summary>For an add-in's command that runs at startup.</summary>
		public static void Register(IPublishProvider provider)
		{
			lock (providers) {
				if (!providers.Contains(provider))
					providers.Add(provider);
			}
		}

		public static IReadOnlyList<PublishFormat> GetFormats(MSBuildBasedProject project)
		{
			IPublishProvider[] all;
			lock (providers)
				all = providers.ToArray();
			var formats = new List<PublishFormat>();
			foreach (var provider in all) {
				try {
					formats.AddRange(provider.GetFormats(project));
				} catch (Exception ex) {
					// One add-in must not take the others' formats away
					LoggingService.Error("The publish formats of " + provider.GetType().FullName + " could not be read.", ex);
				}
			}
			return formats;
		}
	}

	/// <summary>One kind of result. The texts may contain ${res:...}.</summary>
	public abstract class PublishFormat
	{
		/// <summary>The name under which the user's choices are kept.</summary>
		public abstract string Id { get; }

		public abstract string Title { get; }

		/// <summary>Why it cannot be made here; null when it can.</summary>
		public virtual string? Problem => null;

		/// <summary>What the user is asked, in this order. The wizard draws it.</summary>
		public abstract IReadOnlyList<PublishField> CreateFields();

		/// <summary>True when <see cref="CreateCustomFiles"/> makes something.</summary>
		public virtual bool CanCustomize => false;

		/// <summary>Files in the project by which the user changes the result; those that exist stay as they are.</summary>
		/// <returns>The files to open.</returns>
		public virtual IReadOnlyList<string> CreateCustomFiles() => Array.Empty<string>();

		/// <summary>Asks for what no field can, such as a certificate that is missing. On the main thread, before the values are saved.</summary>
		/// <returns>False when the user gave up.</returns>
		public virtual Task<bool> PrepareAsync(Window owner, PublishValues values, CancellationToken cancellationToken) => Task.FromResult(true);

		/// <summary>Makes the result. The project file already has the values of its fields.</summary>
		/// <returns>The files or folders in <see cref="PublishRun.Folder"/>, the one to show first.</returns>
		/// <exception cref="PublishException">With a text for the user.</exception>
		public abstract Task<IReadOnlyList<string>> PublishAsync(PublishRun run, CancellationToken cancellationToken);
	}

	public enum PublishFieldKind
	{
		Text,
		/// <summary>One of <see cref="PublishField.Choices"/>.</summary>
		Choice,
		/// <summary>The path of a file that exists.</summary>
		File,
		/// <summary>Never kept and never shown.</summary>
		Secret,
		/// <summary>"true" or nothing.</summary>
		Flag,
	}

	public sealed record PublishChoice(string Value, string Text);

	/// <summary>A question of the wizard.</summary>
	/// <param name="Name">The name in <see cref="PublishValues"/>.</param>
	public sealed record PublishField(string Name, string Label, PublishFieldKind Kind = PublishFieldKind.Text)
	{
		/// <summary>The property of the project file that keeps the value; null for a choice that is the user's own.</summary>
		public string? Property { get; init; }

		/// <summary>The value until the user enters another; for one with a <see cref="Property"/> what the wizard shows.</summary>
		public string Value { get; init; } = "";

		public Func<IReadOnlyList<PublishChoice>>? Choices { get; init; }

		public string? Hint { get; init; }

		/// <summary>As a file dialog wants it.</summary>
		public string? FileFilter { get; init; }

		/// <summary>What is wrong with a value; null for a good one.</summary>
		public Func<string, string?>? Check { get; init; }

		/// <summary>Whether the other values leave a use for it; otherwise it is hidden and not checked.</summary>
		public Func<PublishValues, bool>? IsUsed { get; init; }

		/// <summary>A button beside it.</summary>
		public PublishFieldAction? Action { get; init; }
	}

	/// <param name="Icon">The name of an icon of the IDE.</param>
	/// <param name="Run">Gives the new value, or null; afterwards the choices are read again.</param>
	public sealed record PublishFieldAction(string Icon, string Text, Func<Window, string?> Run);

	/// <summary>The answers by the names of their fields; an empty text for one without.</summary>
	public sealed class PublishValues
	{
		readonly IReadOnlyDictionary<string, string> values;

		public PublishValues(IReadOnlyDictionary<string, string> values) => this.values = values;

		public string this[string name] => values.TryGetValue(name, out string? value) ? value : "";

		public bool IsSet(string name) => this[name] == "true";
	}

	/// <summary>Publishing did not work; the message is for the user.</summary>
	public class PublishException : InvalidOperationException
	{
		public PublishException(string message) : base(message)
		{
		}
	}

	/// <summary>One run of the wizard, with what every format needs.</summary>
	public sealed class PublishRun
	{
		readonly Action<string> report;
		readonly Action<string, int, int>? reportProgress;
		readonly Func<IReadOnlyList<string>, IReadOnlyDictionary<string, string>?, Task<int>> runDotNet;

		/// <param name="report">Shows the user a step.</param>
		/// <param name="runDotNet">Runs dotnet with these arguments and environment variables, and gives its exit code.</param>
		/// <param name="reportProgress">Shows what the step does now, and how much is done of how much.</param>
		public PublishRun(string projectFile, PublishValues values, string folder, string workFolder, Action<string> report, Func<IReadOnlyList<string>, IReadOnlyDictionary<string, string>?, Task<int>> runDotNet, Action<string, int, int>? reportProgress = null)
		{
			(ProjectFile, Values, Folder, WorkFolder) = (projectFile, values, folder, workFolder);
			this.report = report;
			this.runDotNet = runDotNet;
			this.reportProgress = reportProgress;
		}

		public string ProjectFile { get; }

		public PublishValues Values { get; }

		/// <summary>Where the user wants the result. It exists.</summary>
		public string Folder { get; }

		/// <summary>A folder of this run, which is deleted after it.</summary>
		public string WorkFolder { get; }

		/// <summary>Names the step that begins.</summary>
		public void Report(string text) => report(StringParser.Parse(text));

		/// <summary>Says what the step does now, such as the file.</summary>
		/// <param name="total">0 when nobody knows how much there is.</param>
		public void ReportProgress(string detail, int done = 0, int total = 0) => reportProgress?.Invoke(StringParser.Parse(detail), done, total);

		/// <summary>dotnet publish for release, into a new folder below <see cref="WorkFolder"/>.</summary>
		/// <param name="properties">More arguments, those of <see cref="Property"/>.</param>
		/// <param name="environment">For what must not stand in the command line, such as a password.</param>
		/// <returns>The folder.</returns>
		public async Task<string> PublishAsync(string framework, string? runtime, IEnumerable<string> properties, IReadOnlyDictionary<string, string>? environment = null)
		{
			Report("${res:Publishing.Step.Build}");
			string output = Directory.CreateDirectory(Path.Combine(WorkFolder, "publish")).FullName;
			var arguments = new List<string> { "publish", ProjectFile, "-c", "Release", "-f", framework };
			if (runtime != null)
				arguments.AddRange(new[] { "-r", runtime, "--self-contained", "true" });
			arguments.AddRange(properties);
			// With a separator at the end, as MSBuild wants a folder. A quote after a backslash would be part of the text.
			arguments.Add(Property("PublishDir", output.Replace('\\', '/') + "/"));
			if (await runDotNet(arguments, environment).ConfigureAwait(false) != 0)
				throw new PublishException(StringParser.Parse("${res:Publishing.Error.Build}"));
			return output;
		}

		/// <summary>An argument that sets a property to exactly this text.</summary>
		public static string Property(string name, string value) => "-p:" + name + "=" + Regex.Replace(value, "[%$@'();?*,]", match => "%" + ((int)match.Value[0]).ToString("X2"));

		/// <summary>Moves a file or folder to <see cref="Folder"/>, under another name if there is one already.</summary>
		public string MoveToFolder(string path, string? name = null)
		{
			name ??= Path.GetFileName(path);
			string extension = Path.GetExtension(name), target = Path.Combine(Folder, name);
			for (int i = 2; Path.Exists(target); i++)
				target = Path.Combine(Folder, name[..^extension.Length] + " " + i + extension);
			if (Directory.Exists(path)) {
				// Not Directory.Move, which stays on one disk
				foreach (string folder in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories).Prepend(path))
					Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(path, folder)));
				foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
					File.Move(file, Path.Combine(target, Path.GetRelativePath(path, file)));
			} else {
				File.Move(path, target);
			}
			return target;
		}
	}

	/// <summary>The questions about the application that most formats have.</summary>
	public static class PublishFields
	{
		public const string Title = "Title", ApplicationId = "Id", Version = "Version", Build = "Build", Runtime = "Runtime";

		/// <param name="idPrefix">For the proposal when the project has no ID, such as com.example.</param>
		/// <param name="withBuildNumber">Also the number that grows with every release, which macOS and Android want.</param>
		/// <param name="isAndroid">Its IDs have no hyphens, and it reads only ApplicationDisplayVersion.</param>
		public static IReadOnlyList<PublishField> CreateApplication(MSBuildBasedProject project, string framework, string idPrefix = "com.example", bool withBuildNumber = false, bool isAndroid = false)
		{
			var values = project.GetEvaluatedProperties("Release", null, framework, new[] { "ApplicationId", "ApplicationTitle", "ApplicationDisplayVersion", "Version", "ApplicationVersion", "AssemblyName" });
			string Get(string name) => values[name].Value?.Trim() ?? "";
			string assembly = Get("AssemblyName") is { Length: > 0 } text ? text : project.Name;
			// The project's own file decides: an SDK fills the one from the other
			bool isDisplayVersion = isAndroid || values["ApplicationDisplayVersion"].File is { } file && FileUtility.IsEqualFileName(file, project.FileName);
			string version = isDisplayVersion && Get("ApplicationDisplayVersion").Length > 0 ? Get("ApplicationDisplayVersion") : Get("Version");
			var fields = new List<PublishField> {
				new(Title, "${res:Publishing.Field.Title}") {
					Property = "ApplicationTitle", Value = Get("ApplicationTitle") is { Length: > 0 } title ? title : assembly,
					Check = value => value.Length == 0 ? "${res:Publishing.Error.NoName}" : null,
				},
				new(ApplicationId, "${res:Publishing.Field.Id}") {
					Property = "ApplicationId", Value = IsApplicationId(Get("ApplicationId"), isAndroid) ? Get("ApplicationId") : SuggestId(assembly, idPrefix),
					Check = value => IsApplicationId(value, isAndroid) ? null : "${res:Publishing.Error.BadId}",
				},
				new(Version, "${res:Publishing.Field.Version}") {
					Property = isDisplayVersion ? "ApplicationDisplayVersion" : "Version", Value = IsVersion(version) ? version : "1.0.0",
					Check = value => IsVersion(value) ? null : "${res:Publishing.Error.BadVersion}",
				},
			};
			if (withBuildNumber) {
				fields.Add(new PublishField(Build, "${res:Publishing.Field.Build}") {
					Property = "ApplicationVersion", Value = Regex.IsMatch(Get("ApplicationVersion"), isAndroid ? @"^\d+$" : @"^\d+(\.\d+){0,2}$") ? Get("ApplicationVersion") : "1",
					Check = value => Regex.IsMatch(value, isAndroid ? @"^[1-9]\d{0,8}$" : @"^\d+(\.\d+){0,2}$") ? null : "${res:Publishing.Error.BadBuild}",
				});
			}
			return fields;
		}

		/// <summary>The processor, as a runtime identifier. This computer's is proposed.</summary>
		public static PublishField CreateRuntime(string system, string arm64Name = "Arm (arm64)", string x64Name = "Intel/AMD (x64)") => new(Runtime, "${res:Publishing.Field.Processor}", PublishFieldKind.Choice) {
			Value = system + (System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "-arm64" : "-x64"),
			Choices = () => new PublishChoice[] { new(system + "-arm64", arm64Name), new(system + "-x64", x64Name) },
		};

		public static bool IsVersion(string text) => Regex.IsMatch(text, @"^\d+(\.\d+){0,3}(-[0-9A-Za-z.-]+)?$");

		public static bool IsApplicationId(string text, bool isAndroid = false) =>
			Regex.IsMatch(text, isAndroid ? @"^[A-Za-z]\w*(\.[A-Za-z]\w*)+$" : @"^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$", RegexOptions.ECMAScript);

		/// <summary>Good for every system.</summary>
		public static string SuggestId(string name, string prefix)
		{
			string last = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]", "");
			return prefix + "." + (last.Length == 0 || char.IsDigit(last[0]) ? "app" + last : last);
		}
	}
}
