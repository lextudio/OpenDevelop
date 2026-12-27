# Serves the site on this computer: http://localhost:<port>/
#
#   serve.ps1 [-Port 5320] [-Site <folder>]
#
# The page shares memory with its workers, for which the browser wants the two Cross-Origin headers. Port 0 is any that is free. Git's
# requests below /github/ go on to https://github.com/, or to the server that GITHUB names; Site/server.js does that for the published site.
param([int]$Port = 5320, [string]$Site = "$PSScriptRoot/Page/out/wwwroot")

. "$PSScriptRoot/../Shared/files.ps1"

$root = (Get-FullPath $Site) + [IO.Path]::DirectorySeparatorChar
$types = @{
    '.html' = 'text/html'; '.js' = 'text/javascript'; '.css' = 'text/css'; '.json' = 'application/json'; '.wasm' = 'application/wasm'
    '.txt' = 'text/plain'; '.png' = 'image/png'; '.svg' = 'image/svg+xml'; '.ico' = 'image/x-icon'; '.ttf' = 'font/ttf'; '.woff2' = 'font/woff2'
}

$gitHub = $env:GITHUB ? $env:GITHUB : 'https://github.com'
$client = [Net.Http.HttpClient]::new()

<# Git's requests, which GitHub does not take from a page of another site. #>
function Send-GitHubAnswer([Net.HttpListenerContext]$context) {
    $request, $response = $context.Request, $context.Response
    $message = [Net.Http.HttpRequestMessage]::new($request.HttpMethod, $gitHub + $request.RawUrl.Substring('/github'.Length))
    [void]$message.Headers.TryAddWithoutValidation('User-Agent', 'git/2.0 (OpenDevelop for the web)')
    if ($request.HasEntityBody) {
        $message.Content = [Net.Http.StreamContent]::new($request.InputStream)
        [void]$message.Content.Headers.TryAddWithoutValidation('Content-Type', $request.ContentType)
    }
    foreach ($name in 'Accept', 'Authorization', 'Git-Protocol') {
        if ($request.Headers[$name]) { [void]$message.Headers.TryAddWithoutValidation($name, $request.Headers[$name]) }
    }
    return @{ Task = $client.SendAsync($message, 'ResponseHeadersRead'); Request = $request; Response = $response }
}

<# Once GitHub has begun to answer. #>
function Send-GitHubContent([hashtable]$sent) {
    $answer, $response = $sent.Task.Result, $sent.Response
    $response.StatusCode = [int]$answer.StatusCode
    $response.ContentType = "$($answer.Content.Headers.ContentType)"
    # Where a renamed repository is now: git/network.js asks there from then on, as only this first request follows to it.
    if ($sent.Request.HttpMethod -ceq 'GET' -and $answer.RequestMessage.RequestUri.AbsolutePath -cmatch '^/([^/]+/[^/]+)\.git/info/refs$') { $response.Headers['X-Repository'] = $Matches[1] }
    $response.SendChunked = $true
    $stream = $answer.Content.ReadAsStream()
    return @{ Task = $stream.CopyToAsync($response.OutputStream, 64KB); Stream = $stream; Response = $response }
}

<# Starts the answer, and gives the task that sends the file, or nothing when there is no more to send. #>
function Send-Answer([Net.HttpListenerContext]$context) {
    $request, $response = $context.Request, $context.Response
    $response.Headers['Cross-Origin-Opener-Policy'] = 'same-origin'
    $response.Headers['Cross-Origin-Embedder-Policy'] = 'require-corp'
    $response.Headers['Cache-Control'] = 'no-cache'  # It asks whether a file has changed.
    $path = [Uri]::UnescapeDataString($request.Url.AbsolutePath)
    if ($path.StartsWith('/github/')) {
        if ($request.RawUrl -cmatch '^/github/[\w.-]+/[\w.-]+\.git/(info/refs\?service=)?git-(upload|receive)-pack$') { return Send-GitHubAnswer $context }
        $response.StatusCode = 404  # There is no sign-in here.
        return $response.Close()
    }
    if ($path.StartsWith('/open/')) { $path = '/' }  # The page itself reads the rest.
    if ($path.EndsWith('/')) { $path += 'index.html' }
    $file = [IO.FileInfo]::new([IO.Path]::GetFullPath($root + $path.TrimStart('/')))
    if (-not $file.Exists -or -not $file.FullName.StartsWith($root, 'Ordinal')) {
        $response.StatusCode = 404
        return $response.Close()
    }
    $changed = $file.LastWriteTimeUtc.ToString('R')
    $response.Headers['Last-Modified'] = $changed
    if ($request.Headers['If-Modified-Since'] -ceq $changed) {
        $response.StatusCode = 304
        return $response.Close()
    }
    $response.ContentType = $types[$file.Extension] ?? 'application/octet-stream'
    if ($path.Contains('/parts/')) { $response.Headers['Content-Encoding'] = 'zstd' }  # split-site.ps1
    $response.ContentLength64 = $file.Length
    if ($request.HttpMethod -ceq 'HEAD') { return $response.Close() }
    $stream = [IO.FileStream]::new($file.FullName, 'Open', 'Read', 'ReadWrite, Delete', 1MB, $true)
    return @{ Task = $stream.CopyToAsync($response.OutputStream, 1MB); Stream = $stream; Response = $response }
}

$listener = [Net.HttpListener]::new()
if ($Port -eq 0) {
    $free = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $free.Start()
    $Port = $free.LocalEndpoint.Port
    $free.Stop()
}
$listener.Prefixes.Add("http://localhost:$Port/")
$listener.Start()
[Console]::Out.WriteLine("http://localhost:$Port/")
$sending = [Collections.Generic.List[object]]::new()
try {
    # One thread takes the requests; the files are sent beside each other.
    $next = $listener.GetContextAsync()
    while ($true) {
        $tasks = [Threading.Tasks.Task[]]@($next; foreach ($answer in $sending) { $answer.Task })
        $done = [Threading.Tasks.Task]::WaitAny($tasks, 500)  # Not for good: Ctrl+C has to get through.
        if ($done -eq 0) {
            $context = $next.Result
            $next = $listener.GetContextAsync()
            try {
                $answer = Send-Answer $context
                if ($answer) { $sending.Add($answer) }
            }
            catch { $context.Response.Abort() }  # The browser has gone.
        }
        elseif ($done -gt 0) {
            $answer = $sending[$done - 1]
            $sending.RemoveAt($done - 1)
            try {
                if ($answer.Stream) {
                    $answer.Stream.Dispose()
                    $answer.Response.Close()
                }
                else { $sending.Add((Send-GitHubContent $answer)) }
            }
            catch { $answer.Response.Abort() }
        }
    }
}
finally { $listener.Close() }
