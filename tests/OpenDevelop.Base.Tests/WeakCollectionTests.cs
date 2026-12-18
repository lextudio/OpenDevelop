using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using ICSharpCode.Core;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class WeakCollectionTests
{
	[Fact]
	public void EveryLiveItemStaysWhileManyAreAdded()
	{
		var collection = new WeakCollection<object>();
		var kept = new List<object>();
		for (int i = 0; i < 1000; i++) {
			var item = new object();
			kept.Add(item);
			collection.Add(item);
		}

		Assert.Equal(1000, collection.Count());
		Assert.True(kept.ToHashSet().SetEquals(collection));
	}

	[Fact]
	public void CollectedItemsAreDroppedWhenTheCollectionGrows()
	{
		var collection = new WeakCollection<object>();
		AddUnreferenced(collection, 200);
		GC.Collect();
		GC.WaitForPendingFinalizers();
		GC.Collect();

		var kept = new List<object>();
		for (int i = 0; i < 300; i++) {
			var item = new object();
			kept.Add(item);
			collection.Add(item);
		}

		Assert.Equal(300, collection.Count());
		GC.KeepAlive(kept);
	}

	[Fact]
	public void ClearedCollectionTakesItemsAgain()
	{
		var collection = new WeakCollection<object>();
		var kept = Enumerable.Range(0, 100).Select(_ => new object()).ToList();
		kept.ForEach(collection.Add);

		collection.Clear();
		Assert.Empty(collection);

		kept.ForEach(collection.Add);
		Assert.Equal(100, collection.Count());
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	static void AddUnreferenced(WeakCollection<object> collection, int count)
	{
		for (int i = 0; i < count; i++)
			collection.Add(new object());
	}
}
