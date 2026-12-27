# Takes out of the packed files what the tablet cannot do: entries of menus and options, pads, and templates.
#
#   hide-unsupported.ps1 <folder of the IDE> [<folder of the .NET SDK>]
param([Parameter(Mandatory)][string]$Ide, [string]$Sdk)

. "$PSScriptRoot/../Shared/files.ps1"

# The shared list is for debuggers in the program's own process. Here the program has another one, whose registers can be read.
$shared = [IO.Path]::GetTempFileName()
try {
    $lines = [IO.File]::ReadAllLines("$PSScriptRoot/../Shared/hidden-entries.txt")
    [IO.File]::WriteAllLines($shared, $lines.Where({ $_ -cnotlike '* ICSharpCode.SharpDevelop.Gui.Pads.RegistersPad' }))
    & "$PSScriptRoot/../Shared/hide-entries.ps1" $Ide $shared, "$PSScriptRoot/hidden-entries.txt"
}
finally { [IO.File]::Delete($shared) }

# Extensions have a process of their own, F# projects are not compiled, `dotnet run` takes no single file (Native/dotnet.c), and there is no Node.
$unsupported = 'Extension*', '*-fsharp', 'FileBasedApp', 'NodeProject*'
$removed = 0
foreach ($folder in [IO.Directory]::GetDirectories((Get-FullPath $Ide), '.template.config', [IO.EnumerationOptions]@{ RecurseSubdirectories = $true; AttributesToSkip = 0 })) {
    $template = [IO.Path]::GetDirectoryName($folder)
    if (Test-Pattern ([IO.Path]::GetFileName($template)) $unsupported) {
        [IO.Directory]::Delete($template, $true)
        $removed++
    }
}

# Those of the SDK also need browsers, protoc or the WebAssembly SDK, which are not packed.
$unsupported = '*-FSharp*', 'Playwright-*', 'GrpcService-*', 'BlazorWasm*', 'BlazorWebWorker-*', 'ComponentsWebAssembly-*'
if ($Sdk) {
    foreach ($package in [IO.Directory]::GetFiles("$(Get-FullPath $Sdk)/templates", '*.nupkg', [IO.SearchOption]::AllDirectories)) {
        $archive = [IO.Compression.ZipFile]::Open($package, 'Update')
        try {
            foreach ($entry in @($archive.Entries)) {
                # The packages for the web have the templates at their root.
                if (-not (Test-Pattern ($entry.FullName -creplace '^content/') $unsupported.ForEach({ "$_/*" }))) { continue }
                if ($entry.Name -eq 'template.json') { $removed++ }
                $entry.Delete()
            }
        }
        finally { $archive.Dispose() }
    }
}
if ($removed -eq 0) { throw 'No template was removed: have they other names?' }
"$removed templates removed"
