using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenDevelop.Chat.Sessions;

public interface IChatProviderRegistry
{
	IReadOnlyList<IChatSessionProvider> Providers { get; }
	void Register(IChatSessionProvider provider);
	event EventHandler ProvidersChanged;
}

public sealed class ChatProviderRegistry : IChatProviderRegistry
{
	readonly object gate = new();
	readonly List<IChatSessionProvider> providers = new();

	public IReadOnlyList<IChatSessionProvider> Providers {
		get {
			lock (gate)
				return providers.ToArray();
		}
	}

	public event EventHandler? ProvidersChanged;

	public void Register(IChatSessionProvider provider)
	{
		ArgumentNullException.ThrowIfNull(provider);
		if (string.IsNullOrWhiteSpace(provider.Id))
			throw new ArgumentException("A chat provider must have an id.", nameof(provider));

		lock (gate) {
			if (providers.Any(candidate => string.Equals(candidate.Id, provider.Id, StringComparison.Ordinal)))
				throw new InvalidOperationException($"A chat provider with id '{provider.Id}' is already registered.");
			providers.Add(provider);
		}
		ProvidersChanged?.Invoke(this, EventArgs.Empty);
	}
}
