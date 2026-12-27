#Requires -Version 7.5
# Prepares the folders that web-deploy.yml gives to Cloudflare, and checks what its server sends.
#
#   deploy-site.ps1 guarded <address>                 Fails when anybody can open the address.
#   deploy-site.ps1 prepare <address> <site> <work>   The site is one that stamp-site.ps1 has finished. Makes <work>/first and <work>/second.
#   deploy-site.ps1 check <address> <folder>          Waits until the server sends the new version's files as they are in the folder.
#   deploy-site.ps1 back <address> <work> [<version>] Makes <work>/second with the page of the version before, or of this one.
#
# A deployment replaces all files, and it does not reach every place at once. So there are two:
#
# 1. first has the page as it is now, and beside it the folder of the new version.
# 2. second has the new page. Everything that the page asks for is there already.
#
# Both keep the folders of earlier versions, for the tabs that are still open and for the way back. The files come from the server itself, as
# versions.json there names them with their hashes. roots/<version>/ has a copy of what each version has outside its folder.
#
# An address with Cloudflare Access wants CLOUDFLARE_ACCESS_CLIENT_ID and CLOUDFLARE_ACCESS_CLIENT_SECRET in the environment. No message has
# the address in it. DEPLOY_MINUTES is how long check waits.
param(
    [Parameter(Mandatory)][ValidateSet('guarded', 'prepare', 'check', 'back')][string]$Command,
    [Parameter(Mandatory)][string]$Address,
    [string]$First,
    [string]$Second
)

. "$PSScriptRoot/../Shared/files.ps1"
Add-Type -AssemblyName System.Net.Http

# A tab asks for a newer version when it is shown again after an hour, and when a file is missing. One that still wants files after this time
# was asleep all the while, and gets the offer to load the newer version.
$days = 14
$mostFiles = 19000  # Cloudflare's free plan takes 20,000.
$list = 'versions.json'
$roots = 'roots'
$minutes = $env:DEPLOY_MINUTES ? [double]::Parse($env:DEPLOY_MINUTES, [cultureinfo]::InvariantCulture) : 15
$base = [Uri]::new($Address.TrimEnd('/') + '/')
$client = [Net.Http.HttpClient]::new([Net.Http.SocketsHttpHandler]@{ AllowAutoRedirect = $false; AutomaticDecompression = 'None'; UseCookies = $false })
$client.Timeout = [timespan]::FromSeconds(60)

<# The status, the headers and the bytes as they were sent. #>
function Get-Answer([Net.Http.HttpClient]$client, [Uri]$base, [string]$path, [switch]$WithoutAccess) {
    $target = [Uri]::new($base, ($path.Split('/').ForEach({ [Uri]::EscapeDataString($_) }) -join '/'))
    for ($attempt = 0; ; $attempt++) {
        $problem = $null
        try {
            $next = $target
            for ($redirects = 0; $redirects -lt 10 -and $next; $redirects++) {
                $request = [Net.Http.HttpRequestMessage]::new('GET', $next)
                $headers = @{
                    'User-Agent' = 'opendevelop-web-deploy/1.0'
                    'Accept-Encoding' = $path.Contains('/parts/') ? 'gzip, deflate, br, zstd' : 'identity'  # A part has to arrive as a browser gets it.
                    'Cache-Control' = 'no-cache'
                }
                if (-not $WithoutAccess -and $env:CLOUDFLARE_ACCESS_CLIENT_ID) {
                    $headers['CF-Access-Client-Id'] = $env:CLOUDFLARE_ACCESS_CLIENT_ID
                    $headers['CF-Access-Client-Secret'] = $env:CLOUDFLARE_ACCESS_CLIENT_SECRET
                }
                foreach ($name in $headers.Keys) { [void]$request.Headers.TryAddWithoutValidation($name, $headers[$name]) }
                $response = $client.Send($request)
                try {
                    $answer = @{ Status = [int]$response.StatusCode; Headers = @{}; Content = $response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult() }
                    foreach ($all in $response.Headers.NonValidated, $response.Content.Headers.NonValidated) {
                        foreach ($header in $all) { $answer.Headers[$header.Key] = $header.Value.ToString() }
                    }
                }
                finally { $response.Dispose() }
                $next = $answer.Status -in 301, 302, 303, 307, 308 -and $answer.Headers['Location'] ? [Uri]::new($next, $answer.Headers['Location']) : $null
                # Another server must not get the headers, and what it sends is not ours.
                if ($next -and $next.GetLeftPart('Authority') -cne $base.GetLeftPart('Authority')) { $next = $null }
            }
            if ($answer.Status -lt 500 -or $attempt -eq 3) { return $answer }
        }
        catch { $problem = $_.Exception.GetBaseException().GetType().Name }
        if ($problem -and $attempt -eq 3) { throw "/${path}: no answer ($problem)" }
        Start-Sleep -Seconds ([Math]::Pow(2, $attempt))
    }
}
$getAnswer = ${function:Get-Answer}.ToString()  # For the threads.

function Get-HashOf([byte[]]$content) { return [Convert]::ToHexStringLower([Security.Cryptography.SHA256]::HashData($content)) }

function Get-RelativeFiles([string]$folder) {
    [string[]]$files = [IO.Directory]::GetFiles($folder, '*', [IO.SearchOption]::AllDirectories).ForEach({ $_.Substring($folder.Length + 1).Replace('\', '/') })
    [Array]::Sort($files, [StringComparer]::Ordinal)
    return $files
}

<# The same files in another folder, without their bytes once more. #>
function Add-Links([string]$source, [string]$target) {
    foreach ($file in Get-RelativeFiles $source) {
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName("$target/$file"))
        [void](New-Item -ItemType HardLink -Path "$target/$file" -Value "$source/$file")
    }
}

function Get-VersionOf([byte[]]$page) {
    if ([Text.Encoding]::UTF8.GetString($page) -cmatch '<base href="/?(v-[0-9a-f]+)/">') { return $Matches[1] }
}

<# What the server has: versions.json, or an empty one when nobody has deployed there. #>
function Get-Live {
    $answer = Get-Answer $client $base $list
    if ($answer.Status -eq 200) {
        try {
            $state = ConvertFrom-Json ([Text.Encoding]::UTF8.GetString($answer.Content)) -AsHashtable -DateKind String
            if ($state['current'] -and $state['versions'].Contains($state['current'])) { return $state }
        }
        catch { }  # A new Worker may send the same text for each address.
    }
    elseif ($answer.Status -ne 404) { throw "/${list}: $($answer.Status)" }
    $answer = Get-Answer $client $base ''
    if ($answer.Status -notin 200, 404 -or (Get-VersionOf $answer.Content)) {
        throw "The server has a page ($($answer.Status)) but no usable $list, so its files cannot be kept. Nothing is changed."
    }
    return @{ current = $null; versions = @{} }
}

<# Gets the files of all versions from the server into a new folder, and makes sure that they are the ones that were deployed. #>
function Get-Kept($state, [string]$work) {
    $kept = "$work/kept"
    [void](New-Item -ItemType Directory $kept)
    $wanted = foreach ($version in $state.versions.Values) { $version.files.GetEnumerator() }
    $wanted | ForEach-Object -ThrottleLimit 8 -Parallel {
        ${function:Get-Answer} = $using:getAnswer
        $path = $_.Key
        $answer = Get-Answer $using:client $using:base $path
        if ($answer.Status -ne 200 -or [Convert]::ToHexStringLower([Security.Cryptography.SHA256]::HashData($answer.Content)) -cne $_.Value) {
            "/${path}: $($answer.Status), and not the file that was deployed. Nothing is changed."
            return
        }
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName("$using:kept/$path"))
        [IO.File]::WriteAllBytes("$using:kept/$path", $answer.Content)
    } | ForEach-Object { throw $_ }
    return $kept
}

<# Keeps the version of the page, the one before it, and what was replaced lately. #>
function Remove-Old($state, [DateTimeOffset]$now) {
    $versions, $current = $state.versions, $state.current
    $count = $current ? $versions[$current].files.Count : 0
    $index = 0
    foreach ($name in @($versions.Keys).Where({ $_ -cne $current }) | Sort-Object { [DateTimeOffset]$versions[$_].replaced } -Descending) {
        $count += $versions[$name].files.Count
        $age = $now - [DateTimeOffset]$versions[$name].replaced
        if ($index++ -gt 0 -and ($age.Days -ge $days -or $count -gt $mostFiles / 2)) { $versions.Remove($name) }  # The new version needs its place, too.
    }
}

<# The rule for the folders of versions, once for each: a file that is missing must not be kept, which a rule for /v-* would allow. #>
function Get-Headers([string]$text, $versions) {
    $rules = [regex]::Matches($text, '(?m)^/v-\*\n((?:[ \t].*\n)+)')
    if ($rules.Count -ne 1) { throw '_headers has no rule for /v-*, or more than one' }
    $lines = foreach ($name in @($versions.Keys) | Sort-Object) { "/$name/*`n$($rules[0].Groups[1].Value)" }
    return $text.Substring(0, $rules[0].Index) + (-join $lines) + $text.Substring($rules[0].Index + $rules[0].Length)
}

<# The files of all versions, and the page of the current one. #>
function New-Deployment([string]$folder, [string]$kept, $state, [string]$headers) {
    [void][IO.Directory]::CreateDirectory($folder)
    Add-Links $kept $folder
    if ($state.current) { Add-Links "$kept/$roots/$($state.current)" $folder }
    [IO.File]::WriteAllText("$folder/_headers", (Get-Headers $headers $state.versions))
    [IO.File]::WriteAllText("$folder/$list", (ConvertTo-Json $state -Depth 5))
    $count = (Get-RelativeFiles $folder).Length
    if ($count -gt $mostFiles) { throw "$count files are too many" }
    "$([IO.Path]::GetFileName($folder)): page of $($state.current ?? 'no version yet'), folders of $((@($state.versions.Keys) | Sort-Object) -join ', '), $count files"
}

function Set-Current($state, [string]$name, [string]$now) {
    if ($state.current) { $state.versions[$state.current].replaced = $now }
    $state.versions[$name].replaced = $null
    $state.current = $name
}

function Test-Guarded {
    $answer = Get-Answer $client $base '' -WithoutAccess
    $target = $answer.Headers['Location'] ? [Uri]::new($base, $answer.Headers['Location']).Host : ''
    if ($answer.Status -notin 401, 403 -and -not ($answer.Status -in 302, 303, 307 -and $target.EndsWith('.cloudflareaccess.com', 'Ordinal'))) {
        throw "Without a sign-in the private address answers $($answer.Status) instead of asking for one. Protect it with Cloudflare Access first."
    }
}

function New-Deployments([string]$site, [string]$work) {
    $now = [DateTimeOffset]::UtcNow
    $new = Get-VersionOf ([IO.File]::ReadAllBytes("$site/index.html"))
    if (-not $new -or -not [IO.Directory]::Exists("$site/$new")) { throw 'stamp-site.ps1 has not finished this site' }
    $headers = [IO.File]::ReadAllText("$site/_headers")
    $state = Get-Live
    if ($state.current -ceq $new) { throw "$new is the version of the page already" }
    $state.versions.Remove($new)  # After a way back it may be there.
    Remove-Old $state $now
    $kept = Get-Kept $state $work

    $files = [ordered]@{}
    foreach ($path in Get-RelativeFiles $site) {
        if ($path -cin '_headers', 'server.js') { continue }
        $target = $path.StartsWith("$new/", 'Ordinal') ? $path : "$roots/$new/$path"
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName("$kept/$target"))
        [IO.File]::Copy("$site/$path", "$kept/$target", $true)
        $files[$target] = Get-HashOf ([IO.File]::ReadAllBytes("$kept/$target"))
    }
    # Until the second deployment it counts as one that was replaced.
    $state.versions[$new] = [ordered]@{ since = $now.ToString('o'); replaced = $now.ToString('o'); files = $files }
    New-Deployment "$work/first" $kept $state $headers
    Set-Current $state $new $now.ToString('o')
    New-Deployment "$work/second" $kept $state $headers
}

function New-WayBack([string]$work, [string]$name) {
    $state = Get-Live
    $versions, $current = $state.versions, $state.current
    if (-not $name) {
        $earlier = $current ? @($versions.Keys).Where({ [DateTimeOffset]$versions[$_].since -lt [DateTimeOffset]$versions[$current].since }) : @()
        if (-not $earlier) { throw 'The server has no earlier version' }
        $name = $earlier | Sort-Object { [DateTimeOffset]$versions[$_].since } | Select-Object -Last 1
    }
    if (-not $versions.Contains($name) -or $name -ceq $current) { throw "The server has $((@($versions.Keys) | Sort-Object) -join ', '), and the page is of $current" }
    $kept = Get-Kept $state $work
    Set-Current $state $name ([DateTimeOffset]::UtcNow.ToString('o'))
    New-Deployment "$work/second" $kept $state ([IO.File]::ReadAllText("$PSScriptRoot/Site/_headers"))
}

function Wait-Files([string]$folder) {
    $state = ConvertFrom-Json ([IO.File]::ReadAllText("$folder/$list")) -AsHashtable -DateKind String
    $newest = @($state.versions.Keys) | Sort-Object { [DateTimeOffset]$state.versions[$_].since } | Select-Object -Last 1
    $left = @($state.versions[$newest].files.Keys).Where({ $_ -clike 'v-*' }) + $list
    if ($state.current) { $left += 'index.html' }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        # What is wrong with a file on the server.
        $problems = @($left | ForEach-Object -ThrottleLimit 8 -Parallel {
            ${function:Get-Answer} = $using:getAnswer
            $path = $_
            $isPart = $path.Contains('/parts/')
            $answer = Get-Answer $using:client $using:base ($path -ceq 'index.html' ? '' : $path)
            $headers = $answer.Headers
            $wanted = [ordered]@{ 'Cross-Origin-Opener-Policy' = 'same-origin'; 'Cross-Origin-Embedder-Policy' = 'require-corp' }
            if ($path -clike 'v-*') { $wanted['Cache-Control'] = 'public, max-age=31536000, immutable' }
            if ($isPart) { $wanted['Content-Encoding'] = 'zstd' }
            $text = if ($answer.Status -ne 200) { "$($answer.Status)" }
            elseif (-not [Linq.Enumerable]::SequenceEqual[byte]($answer.Content, [IO.File]::ReadAllBytes("$using:folder/$path"))) {
                'other bytes' + ($isPart ? ", with Content-Encoding $($headers['Content-Encoding'])" : '')
            }
            else { @($wanted.Keys).Where({ $headers[$_] -cne $wanted[$_] }, 'First').ForEach({ "$_ is $($headers[$_])" }) }
            if ($text) { @{ Path = $path; Text = $text } }
        })
        if ($problems.Count -eq 0) {
            return "The server sends the files of $newest and the page of $($state.current ?? 'no version yet')"
        }
        if ($watch.Elapsed.TotalMinutes -gt $minutes) {
            $problems | Select-Object -First 20 | ForEach-Object { [Console]::Out.WriteLine("/$($_.Path): $($_.Text)") }
            throw "$($problems.Count) files are not right after $minutes minutes"
        }
        $left = $problems.ForEach({ $_.Path })
        Start-Sleep -Seconds ([Math]::Min(10, $minutes * 6))
    }
}

if ($Command -cne 'guarded') {
    if (-not $First) { throw "$Command needs a folder" }
    $First = Get-FullPath $First
}
switch ($Command) {
    'guarded' { Test-Guarded }
    'prepare' {
        if (-not $Second) { throw 'prepare needs the site and a folder for its work' }
        New-Deployments $First (Get-FullPath $Second)
    }
    'check' { Wait-Files $First }
    'back' { New-WayBack $First $Second }
}
