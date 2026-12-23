using System;
using System.IO;
using System.Reflection;
using ICSharpCode.Core;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The settings file: written as a whole or not at all, and only when something changed.</summary>
public sealed class SettingsFileTests : IDisposable
{
	readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("opendevelop-settings-test-");
	public void Dispose() => folder.Delete(recursive: true);

	[Fact]
	public void AFailedSaveKeepsTheOldFile()
	{
		var file = FileName.Create(Path.Combine(folder.FullName, "settings.xml"));
		var properties = new Properties();
		properties.Set("a", 1);
		properties.Save(file);
		string old = File.ReadAllText(file);

		properties.Set("bad", "\u0001"); // XML cannot hold it: the writer stops half way
		Assert.ThrowsAny<Exception>(() => properties.Save(file));
		Assert.Equal(old, File.ReadAllText(file));

		properties.Set("bad", "good");
		properties.Save(file);
		Assert.Equal("good", Properties.Load(file).Get("bad", ""));
		Assert.Equal(new[] { file.ToString() }, Directory.GetFiles(folder.FullName));
	}

	[Fact]
	public void OnlyChangedSettingsAreWritten()
	{
		var type = Assembly.Load("OpenDevelop").GetType("ICSharpCode.SharpDevelop.PropertyService", throwOnError: true)!;
		var config = DirectoryName.Create(Path.Combine(folder.FullName, "new profile")); // not there yet, as at the first start
		object Create() => Activator.CreateInstance(type, config, config, "Test")!;
		void SaveChanges(object service) => type.GetMethod("SaveChanges", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(service, null);
		string file = Path.Combine(config, "Test.xml");

		var first = (PropertyServiceImpl)Create();
		SaveChanges(first);
		Assert.False(File.Exists(file));
		first.NestedProperties("Nested").Set("a", "1");
		SaveChanges(first);
		Assert.Contains("Nested", File.ReadAllText(file));

		// Loading is no change, writing ends one, and the next change counts again.
		var second = (PropertyServiceImpl)Create();
		File.Delete(file);
		SaveChanges(second);
		Assert.False(File.Exists(file));
		second.NestedProperties("Nested").Set("a", "2");
		SaveChanges(second);
		File.Delete(file);
		SaveChanges(second);
		Assert.False(File.Exists(file));
		second.NestedProperties("Nested").Set("a", "3");
		SaveChanges(second);
		Assert.True(File.Exists(file));
	}
}
