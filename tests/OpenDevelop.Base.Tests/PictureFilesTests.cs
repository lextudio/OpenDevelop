// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A picture opens in the system's program for it, unless something in the IDE edits it.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class PictureFilesTests : IDisposable
{
	public void Dispose() => SD.InitializeForUnitTests();

	[Theory]
	[InlineData("/p/Pic.png", "AutoDetect", true)]
	[InlineData("/p/App.ICO", "AutoDetect", true)]
	[InlineData("/p/Pic.png", null, true)]
	[InlineData("/p/Pic.png", "PictureEditor", false)]
	[InlineData("/p/Program.cs", "AutoDetect", false)]
	[InlineData("/p/Logo.svg", "AutoDetect", false)]
	public void OnlyAPictureThatNothingClaims_HasNoEditor(string path, string? binding, bool expected)
	{
		SD.InitializeForUnitTests();
		var editor = FileChangeWatcherTests.Answering<IDisplayBinding>.Create((_, _) => null);
		SD.Services.AddService(typeof(IDisplayBindingService), FileChangeWatcherTests.Answering<IDisplayBindingService>.Create((name, _) =>
			name == "GetDefaultCodonPerFileName" && binding != null ? new DisplayBindingDescriptor(editor) { Id = binding } : null));

		Assert.Equal(expected, PictureFiles.HasNoEditor(FileName.Create(path)));
	}
}
