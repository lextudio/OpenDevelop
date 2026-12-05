using Microsoft.AspNetCore.Routing;

var app = WebApplication.CreateBuilder(args).Build();
app.MapStaticAssets();
// MapStaticAssets serves the script under its fingerprinted name (js/site.<hash>.js); the page links that name,
// as @Assets[...] would, so the browser session must map the fingerprinted URL back to wwwroot/js/site.js.
app.MapGet("/", (EndpointDataSource endpoints) =>
{
    var script = endpoints.Endpoints.OfType<RouteEndpoint>()
        .Select(e => e.RoutePattern.RawText ?? "")
        .First(p => p.StartsWith("js/site.", StringComparison.Ordinal) && p.EndsWith(".js", StringComparison.Ordinal) && p != "js/site.js");
    return Results.Content("<!DOCTYPE html><html><head><title>page</title></head><body><script src=\"/" + script + "\"></script></body></html>", "text/html");
});
app.MapGet("/script-url", (EndpointDataSource endpoints) => string.Join("\n", endpoints.Endpoints.OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText)));
app.Run();
