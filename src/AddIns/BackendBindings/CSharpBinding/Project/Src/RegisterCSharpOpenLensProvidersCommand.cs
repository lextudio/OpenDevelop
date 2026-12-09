using System;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices.OpenLens;

namespace CSharpBinding
{
	public sealed class RegisterCSharpOpenLensProvidersCommand : IDisposable
	{
		IDisposable anchorRegistration;
		IDisposable providerRegistration;

		public void Run()
		{
			var registry = SD.GetRequiredService<OpenLensProviderRegistry>();
			anchorRegistration = registry.RegisterAnchorProvider(new LanguageOpenLensAnchorProvider("CSharp", ".cs"));
			providerRegistration = registry.RegisterProvider(new LanguageOpenLensProvider("CSharp", ".cs"));
		}

		public void Dispose()
		{
			anchorRegistration?.Dispose();
			providerRegistration?.Dispose();
		}
	}
}
