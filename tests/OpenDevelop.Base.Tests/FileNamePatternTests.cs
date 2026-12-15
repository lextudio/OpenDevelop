using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;
using OpenDevelop.Extensibility.Editor;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Files served by name instead of extension, such as Dockerfile.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class FileNamePatternTests
{
	public interface IClosableService : ILanguageService, ILanguageServiceDocumentLifecycle { }

	/// <summary>A language service that only records the files closed.</summary>
	public class RecordingService : System.Reflection.DispatchProxy
	{
		public List<string> Closed { get; } = new();

		protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? arguments)
		{
			if (method!.Name != nameof(ILanguageServiceDocumentLifecycle.CloseDocumentAsync))
				throw new NotSupportedException(method.Name);
			Closed.Add((string)arguments![0]!);
			return Task.CompletedTask;
		}
	}

	static string Pattern(string glob) => DocumentFilter.FromGlobPattern(glob).FileNamePattern!;

	[Theory]
	[InlineData("/project/Dockerfile", true)]
	[InlineData("/project/dockerfile", true)]
	[InlineData(@"C:\project\Dockerfile", true)]
	[InlineData("/project/Dockerfile.dev", true)]
	[InlineData("/project/Dockerfile.cs", false)] // a C# class named Dockerfile stays C#
	[InlineData("/project/MyDockerfile", false)]
	[InlineData("/Dockerfile/readme.txt", false)]
	public void LanguageServiceRegistry_ServesFilesByName(string path, bool served)
	{
		var registry = new LanguageServiceRegistry();
		var csharp = new LanguageServiceRegistry().FallbackService;
		var docker = System.Reflection.DispatchProxy.Create<IClosableService, RecordingService>();
		var closed = ((RecordingService)(object)docker).Closed;
		registry.RegisterExtension(".cs", csharp);
		registry.RegisterFileNamePattern(Pattern("Dockerfile"), _ => docker);
		registry.RegisterFileNamePattern(Pattern("Dockerfile.*"), _ => docker);

		registry.NotifyDocumentClosed(path);
		Assert.Equal(served ? new[] { path } : Array.Empty<string>(), closed);
		if (served) {
			Assert.True(registry.TryGetService(path, out var service));
			Assert.Same(docker, service);
		} else if (path.EndsWith(".cs", StringComparison.Ordinal)) {
			Assert.True(registry.TryGetService(path, out var service));
			Assert.Same(csharp, service);
		} else {
			// Also for a name without an extension: no service, and no exception.
			Assert.False(registry.TryGetService(path, out _));
		}
	}

	[Fact]
	public void LspServerRegistry_PrefersTheExtension()
	{
		var registry = new LspServerRegistry();
		var docker = new LspServerLaunchSpec("dockerfile", "docker-langserver");
		var css = new LspServerLaunchSpec("css", "css-server");
		registry.Register(".css", css);
		registry.RegisterFileNamePattern(Pattern("Dockerfile"), docker);
		registry.RegisterFileNamePattern(Pattern("Dockerfile.*"), docker);

		Assert.True(registry.TryGetLaunchSpecForFile("/project/Dockerfile", out var spec));
		Assert.Same(docker, spec);
		Assert.True(registry.TryGetLaunchSpecForFile("/project/Dockerfile.release", out spec));
		Assert.Same(docker, spec);
		Assert.True(registry.TryGetLaunchSpecForFile("/project/Dockerfile.css", out spec));
		Assert.Same(css, spec);
		Assert.False(registry.TryGetLaunchSpecForFile("/project/Makefile", out _));
	}
}
