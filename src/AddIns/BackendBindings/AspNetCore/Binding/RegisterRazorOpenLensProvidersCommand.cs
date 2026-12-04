using System;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices.OpenLens;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>Connects Razor document outlines and language-service lens counts to OpenLens.</summary>
public sealed class RegisterRazorOpenLensProvidersCommand : AbstractCommand, IDisposable
{
	IDisposable anchorRegistration;
	IDisposable providerRegistration;

	public override void Run()
	{
		var registry = SD.GetRequiredService<OpenLensProviderRegistry>();
		anchorRegistration = registry.RegisterAnchorProvider(new LanguageOpenLensAnchorProvider("Razor", ".razor"));
		var cshtmlAnchor = registry.RegisterAnchorProvider(new LanguageOpenLensAnchorProvider("RazorPages", ".cshtml"));
		providerRegistration = registry.RegisterProvider(new LanguageOpenLensProvider("Razor", ".razor"));
		var cshtmlProvider = registry.RegisterProvider(new LanguageOpenLensProvider("RazorPages", ".cshtml"));
		anchorRegistration = new CompositeDisposable(anchorRegistration, cshtmlAnchor);
		providerRegistration = new CompositeDisposable(providerRegistration, cshtmlProvider);
	}

	public void Dispose()
	{
		anchorRegistration?.Dispose();
		providerRegistration?.Dispose();
	}

	sealed class CompositeDisposable : IDisposable
	{
		readonly IDisposable first, second;
		public CompositeDisposable(IDisposable first, IDisposable second) { this.first = first; this.second = second; }
		public void Dispose() { first.Dispose(); second.Dispose(); }
	}
}
