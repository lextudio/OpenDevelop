# Tests deploy-site.ps1 with small sites and a server on this computer.
#
#   pwsh Tests/deploy-site-test.ps1
#
# With WRANGLER, the path of an installed wrangler's bin/wrangler.js, that is Cloudflare's own server for local use, else a small copy of what matters.
$ErrorActionPreference = 'Stop'
$browser = [IO.Path]::GetDirectoryName($PSScriptRoot)
$forever = 'public, max-age=31536000, immutable'
$env:DEPLOY_MINUTES = '0.02'

# Static assets as Cloudflare sends them: /x.html is at /x, rules of _headers also for a missing file.
$serve = {
    param($listener, $shared)
    while ($listener.IsListening) {
        try { $context = $listener.GetContext() } catch { return }
        $request, $response = $context.Request, $context.Response
        try {
            $path = [Uri]::UnescapeDataString($request.Url.AbsolutePath.TrimStart('/'))
            if ($shared.Closed -and -not $request.Headers['CF-Access-Client-Id']) {
                $response.StatusCode = 302
                $response.Headers['Location'] = 'https://example.cloudflareaccess.com/cdn-cgi/access/login'
                continue
            }
            if ($path.EndsWith('.html')) {
                $response.StatusCode = 307
                $response.Headers['Location'] = '/' + ($path -creplace '(index)?\.html$', '')
                continue
            }
            $file = @($path, "$path.html", "${path}index.html").ForEach({ "$($shared.Folder)/$_" }).Where({ [IO.File]::Exists($_) }, 'First')
            $content = $file -and $path -cne '_headers' ? [IO.File]::ReadAllBytes($file[0]) : [byte[]]@()
            $response.StatusCode = $content.Length ? 200 : 404
            $headers = @{}
            if ($content.Length) { $headers['Cache-Control'] = 'public, max-age=0, must-revalidate' }
            $rules = [IO.File]::Exists("$($shared.Folder)/_headers") ? [IO.File]::ReadAllText("$($shared.Folder)/_headers") : ''
            foreach ($rule in [regex]::Matches($rules, '(?m)^(/.*)\n((?:[ \t].*\n)+)')) {
                if ($request.RawUrl -cnotmatch ('^' + ($rule.Groups[1].Value.Replace('*', '.*') -creplace ':\w+', '[^/]+') + '$')) { continue }
                foreach ($line in $rule.Groups[2].Value.Trim().Split("`n").Trim()) {
                    if ($line.StartsWith('!')) { $headers.Remove($line.Substring(1).Trim()) }
                    else {
                        $name, $value = $line -split ': ', 2
                        $headers[$name] = $value
                    }
                }
            }
            foreach ($name in $headers.Keys) { $response.Headers[$name] = $headers[$name] }
            $response.ContentLength64 = $content.Length
            $response.OutputStream.Write($content, 0, $content.Length)
        }
        finally { try { $response.Close() } catch { } }
    }
}

function Start-Server {
    $free = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $free.Start()
    $script:port = $free.LocalEndpoint.Port
    $free.Stop()
    $script:address = "http://localhost:$port"
    $script:shared = [hashtable]::Synchronized(@{ Closed = $false })
    if (-not $env:WRANGLER) {
        $script:listener = [Net.HttpListener]::new()
        $listener.Prefixes.Add("$address/")
        $listener.Start()
        $script:thread = [powershell]::Create().AddScript($serve).AddArgument($listener).AddArgument($shared)
        [void]$thread.BeginInvoke()
    }
    Publish-Folder (New-Folder)
}

function Stop-Wrangler {
    if ($script:wrangler) {
        $wrangler.Kill($true)
        $wrangler.WaitForExit()
        $script:wrangler = $null
    }
}

function Stop-Server {
    if ($env:WRANGLER) { return Stop-Wrangler }
    $listener.Close()
    $thread.Dispose()
}

function Publish-Folder([string]$folder) {
    $shared.Folder = $folder
    if (-not $env:WRANGLER) { return }
    Stop-Wrangler
    $place = New-Folder
    $start = [Diagnostics.ProcessStartInfo]@{ FileName = 'node'; WorkingDirectory = $place; RedirectStandardInput = $true; RedirectStandardOutput = $true; RedirectStandardError = $true }
    foreach ($argument in $env:WRANGLER, 'dev', '--ip', '127.0.0.1', '--port', "$port", '--assets', $folder, '--compatibility-date', '2026-12-01') { $start.ArgumentList.Add($argument) }
    $start.Environment['WRANGLER_SEND_METRICS'] = 'false'
    $start.Environment['WRANGLER_LOG_PATH'] = $place
    $start.Environment['CI'] = '1'
    $script:wrangler = [Diagnostics.Process]::Start($start)
    $wrangler.StandardInput.Close()
    $wrangler.BeginOutputReadLine()
    $wrangler.BeginErrorReadLine()
    for ($i = 0; $i -lt 150; $i++) {
        Start-Sleep -Milliseconds 200
        $probe = [Net.Sockets.TcpClient]::new()
        try {
            $probe.Connect('127.0.0.1', $port)
            return
        }
        catch { }
        finally { $probe.Dispose() }
    }
    throw 'wrangler does not listen'
}

function New-Folder {
    $script:count++
    return [IO.Directory]::CreateDirectory("$work/$count").FullName
}

<# Runs one of the scripts as the workflow does. With -Fails the text is what it has to say. #>
function Invoke-Script([string]$name, [string[]]$arguments, [string]$Fails) {
    $text = & pwsh -NoProfile -NonInteractive -File "$browser/$name" @arguments 2>&1 | Out-String -Width 1000
    if ($Fails) {
        if ($LASTEXITCODE -eq 0 -or ($text -creplace '\e\[[0-9;]*m', '') -cnotmatch [regex]::Escape($Fails)) { throw "$name $arguments did not fail with '$Fails': $text" }
    }
    elseif ($LASTEXITCODE -ne 0) { throw "$name $arguments failed: $text" }
    return $text.Trim()
}

<# A finished site, and the name of its version. #>
function New-Site([string]$text) {
    $site = New-Folder
    $zstd = [Convert]::FromHexString('28b52ffd0401110000') + [Text.Encoding]::UTF8.GetBytes("xx$text")  # The start of a zstd file; nobody unpacks it here.
    $files = @{
        'index.html' = "<!doctype html>`n<base href=`"/`"><link rel=`"stylesheet`" href=`"page.css`">`n<p>$text"; 'page.css' = 'p {}'; 'start.js' = $text; 'parts/0123' = $zstd
        '_framework/a b+c.wasm' = 'wasm'; 'licenses/index.html' = "<p>Licenses of $text"; 'licenses/MIT.txt' = 'MIT'
    }
    foreach ($path in $files.Keys) {
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName("$site/$path"))
        [IO.File]::WriteAllBytes("$site/$path", ($files[$path] -is [string] ? [Text.Encoding]::UTF8.GetBytes($files[$path]) : $files[$path]))
    }
    return $site, (Invoke-Script stamp-site.ps1 $site)
}

function Deploy-Site([string]$text) {
    $site, $version = New-Site $text
    $script:deployed = New-Folder
    [void](Invoke-Script deploy-site.ps1 prepare, $address, $site, $deployed)
    foreach ($step in 'first', 'second') {
        Publish-Folder "$deployed/$step"
        [void](Invoke-Script deploy-site.ps1 check, $address, "$deployed/$step")
    }
    return $version
}

function Get-Page([string]$path) {
    return Invoke-WebRequest "$address/$($path.Split('/').ForEach({ [Uri]::EscapeDataString($_) }) -join '/')" -SkipHttpErrorCheck
}

function Get-Text([string]$path) {
    $content = (Get-Page $path).Content
    return $content -is [byte[]] ? [Text.Encoding]::UTF8.GetString($content) : $content
}

function Assert-Equal($expected, $actual) {
    if ("$expected" -cne "$actual") { throw "Expected '$expected', not '$actual'" }
}

function Assert-Page([string]$text) { Assert-Equal $text ((Get-Text '') -split '<p>')[-1] }

function Copy-Deployment([string]$source) {
    $folder = New-Folder
    Copy-Item "$source/*" $folder -Recurse
    return $folder
}

function Get-Versions { return (Get-Text 'versions.json' | ConvertFrom-Json -AsHashtable).versions.Keys | Sort-Object }

$tests = [ordered]@{
    'No visitor gets files of two versions' = {
        $old = Deploy-Site one
        $site, $new = New-Site two
        $folder = New-Folder
        [void](Invoke-Script deploy-site.ps1 prepare, $address, $site, $folder)
        Publish-Folder "$folder/first"
        Assert-Page one
        Assert-Equal '<p>Licenses of one' (Get-Text 'licenses/')
        Assert-Equal one (Get-Text "$old/start.js")
        Assert-Equal two (Get-Text "$new/start.js")
        Publish-Folder "$folder/second"
        Assert-Page two
        Assert-Equal '<p>Licenses of two' (Get-Text 'licenses/')
        Assert-Equal one (Get-Text "$old/start.js")
        Assert-Equal wasm (Get-Text "$new/_framework/a b+c.wasm")
    }
    'A missing file is not kept' = {
        $version = Deploy-Site one
        Assert-Equal $forever (Get-Page "$version/start.js").Headers['Cache-Control']
        $answer = Get-Page 'v-0123456789ab/start.js'
        Assert-Equal 404 $answer.StatusCode
        Assert-Equal $false ("$($answer.Headers['Cache-Control'])".Contains('immutable'))
    }
    'Goes back and forward again' = {
        $old, $new = (Deploy-Site one), (Deploy-Site two)
        foreach ($step in @(@(), 'one'), @(@($new), 'two')) {
            $folder = New-Folder
            [void](Invoke-Script deploy-site.ps1 (@('back', $address, $folder) + $step[0]))
            Publish-Folder "$folder/second"
            [void](Invoke-Script deploy-site.ps1 check, $address, "$folder/second")
            Assert-Page $step[1]
            foreach ($version in $old, $new) { Assert-Equal 200 (Get-Page "$version/start.js").StatusCode }
        }
        [void](Deploy-Site three)
        Assert-Page three
    }
    'Forgets what nobody needs' = {
        $versions = 'one', 'two', 'three' | ForEach-Object { Deploy-Site $_ }
        Assert-Equal ($versions | Sort-Object) (Get-Versions)
        $folder = Copy-Deployment "$deployed/second"
        $state = Get-Content -Raw "$folder/versions.json" | ConvertFrom-Json -AsHashtable -DateKind String
        $state.versions[$versions[0]].replaced = '2020-01-01T00:00:00+00:00'
        $state.versions[$versions[1]].replaced = '2020-01-02T00:00:00+00:00'
        ConvertTo-Json $state -Depth 5 | Set-Content "$folder/versions.json"
        Publish-Folder $folder
        $fourth = Deploy-Site four
        Assert-Equal ($versions[1], $versions[2], $fourth | Sort-Object) (Get-Versions)
    }
    'Stops before it loses files' = {
        [void](Deploy-Site one)
        $folder = Copy-Deployment "$deployed/second"
        Remove-Item "$folder/versions.json"
        Publish-Folder $folder
        $site = (New-Site two)[0]
        [void](Invoke-Script deploy-site.ps1 prepare, $address, $site, (New-Folder) -Fails 'no usable versions.json')
    }
    'Sees a file that is not the one deployed' = {
        $version = Deploy-Site one
        $folder = Copy-Deployment "$deployed/second"
        Set-Content "$folder/$version/start.js" other
        Publish-Folder $folder
        [void](Invoke-Script deploy-site.ps1 prepare, $address, (New-Site two)[0], (New-Folder) -Fails 'not the file that was deployed')
    }
    'Sees a part with other bytes' = {
        [void](Deploy-Site one)
        $site, $version = New-Site two
        $folder = New-Folder
        [void](Invoke-Script deploy-site.ps1 prepare, $address, $site, $folder)
        $broken = Copy-Deployment "$folder/first"
        Set-Content "$broken/$version/parts/0123" unpacked
        Publish-Folder $broken
        [void](Invoke-Script deploy-site.ps1 check, $address, "$folder/first" -Fails '1 files are not right')
    }
    'Wants a sign-in for the private address' = {
        [void](Invoke-Script deploy-site.ps1 guarded, $address -Fails 'Protect it')
        if (-not $env:WRANGLER) {
            $shared.Closed = $true
            [void](Invoke-Script deploy-site.ps1 guarded, $address)
        }
    }
}

$failed = 0
foreach ($name in $tests.Keys) {
    $work = [IO.Directory]::CreateTempSubdirectory('deploy-site-').FullName
    $count = 0
    try {
        Start-Server
        & $tests[$name]
        "passed  $name"
    }
    catch {
        $failed++
        "FAILED  $name`: $_ $($_.ScriptStackTrace)"
    }
    finally {
        Stop-Server
        [IO.Directory]::Delete($work, $true)
    }
}
"$($tests.Count - $failed) of $($tests.Count) passed"
exit $failed
