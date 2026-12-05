using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;

var host = WebAssemblyHostBuilder.CreateDefault(args).Build();
var js = host.Services.GetRequiredService<IJSRuntime>();
_ = Tick(js);
await host.RunAsync();

static async Task Tick(IJSRuntime js)
{
    while (true)
    {
        await js.InvokeVoidAsync("appTick", 2, 3);
        await Task.Delay(500);
    }
}
