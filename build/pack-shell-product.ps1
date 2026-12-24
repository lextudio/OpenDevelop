<#
.SYNOPSIS
  Builds a Keystone Shell product (doc/technotes/keystone-shell.md) from a built OpenDevelop host.

.DESCRIPTION
  Copies only what the product can reach: the assemblies the host and the product's add-ins reference, directly or not, without
  the ones only solutions need (Roslyn, MSBuild, NuGet, templates, the decompiler), and the native files of one platform.

.PARAMETER HostRoot
  The published host: the folder with OpenDevelop.dll. data/ and AddIns/ are looked up from there upwards, as the host itself does.
.PARAMETER Product
  The folder with product.json, the icon and optionally layout.xml.
.PARAMETER Extension
  Output folders of the extensions product.json lists; none for a product that is a part of the host, such as the decompiler.
.PARAMETER Rid
  The one platform to pack: osx-arm64, win-x64, win-arm64, linux-x64 or linux-arm64.
.PARAMETER Output
  The folder to create. It must not exist, or be one this script made.
.PARAMETER Runtime
  A .NET root (the folder with dotnet, host/ and shared/) of the same platform. Its newest Microsoft.NETCore.App of the host's
  major version is packed with the product, which then needs no installed .NET.
.PARAMETER Bundle
  macOS: makes Output a .app bundle, signed ad hoc. A release signs and notarizes it afterwards.
#>
param(
	[Parameter(Mandatory)] [string] $HostRoot,
	[Parameter(Mandatory)] [string] $Product,
	[string[]] $Extension = @(),
	[Parameter(Mandatory)] [ValidateSet('osx-arm64', 'win-x64', 'win-arm64', 'linux-x64', 'linux-arm64')] [string] $Rid,
	[Parameter(Mandatory)] [string] $Output,
	[string] $Runtime,
	[switch] $Bundle
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$HostRoot = (Resolve-Path $HostRoot).Path
$Product = (Resolve-Path $Product).Path
$definition = Get-Content (Join-Path $Product 'product.json') -Raw | ConvertFrom-Json -AsHashtable
$parts = @($definition['parts'])

$applicationRoot = $HostRoot
while (-not (Test-Path (Join-Path $applicationRoot 'data/resources/languages/LanguageDefinition.xml'))) {
	$applicationRoot = Split-Path $applicationRoot
	if (-not $applicationRoot) { throw "No data/ folder above $HostRoot" }
}

# Output is replaced, so it must be a folder this script made and must not hold what goes into the product.
$separator = [IO.Path]::DirectorySeparatorChar
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output).TrimEnd($separator) + $separator
foreach ($source in @($HostRoot, $Product, $applicationRoot) + @($Extension | ForEach-Object { (Resolve-Path $_).Path }) + @($Runtime | Where-Object { $_ } | ForEach-Object { (Resolve-Path $_).Path })) {
	if (($source.TrimEnd($separator) + $separator).StartsWith($target, [StringComparison]::OrdinalIgnoreCase)) { throw "Output $Output holds the input $source." }
}
$marker = if ($Bundle) { 'Contents/Resources/.shell-product' } else { '.shell-product' }
if (Test-Path -LiteralPath $Output) {
	if (-not (Test-Path -LiteralPath (Join-Path $Output $marker)) -and (Get-ChildItem -LiteralPath $Output -Force)) { throw "$Output exists and was not made by this script." }
	Remove-Item -LiteralPath $Output -Recurse -Force
}
New-Item $Output -ItemType Directory | Out-Null
$package = (Resolve-Path -LiteralPath $Output).Path
New-Item (Join-Path $package $marker) -ItemType File -Force | Out-Null
$Output = $package
if ($Bundle) {
	if ($Rid -notlike 'osx-*') { throw '-Bundle is for macOS.' }
	$Output = (New-Item (Join-Path $package 'Contents/MacOS') -ItemType Directory -Force).FullName
}

# Only solutions need these. The host never loads them when it runs as a product. The decompiler and what it uses come with
# the part "decompiler"; its Roslyn runs in a process of its own, from RoslynHost/.
$decompiler = if ($parts -contains 'decompiler') { '' } else { 'ICSharpCode\.Decompiler|' }
$excluded = '^(Microsoft\.CodeAnalysis|Microsoft\.Build|Microsoft\.TemplateEngine|NuGet\.(?!Versioning$)|ICSharpCode\.ILSpyX|Humanizer|Mono\.Cecil|' + $decompiler +
	'ICSharpCode\.LanguageServices\.Roslyn|Microsoft\.DiaSymReader|Microsoft\.VisualStudio\.Composition|System\.Windows\.Forms(\.|$)|LibreWinForms|OpenAvalon\.WinForms$|ICSharpCode\.Core\.WinForms$|SkiaSharp$)'

function Get-References([string] $file) {
	$stream = [IO.File]::OpenRead($file)
	try {
		$pe = [Reflection.PortableExecutable.PEReader]::new($stream)
		if (-not $pe.HasMetadata) { return @() }
		$metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
		return @($metadata.AssemblyReferences | ForEach-Object { $metadata.GetString($metadata.GetAssemblyReference($_).Name) })
	} finally { $stream.Dispose() }
}

function Copy-Into([string] $file, [string] $relative) {
	$target = Join-Path $Output $relative
	New-Item (Split-Path $target) -ItemType Directory -Force | Out-Null
	Copy-Item -LiteralPath $file $target -Force
}

# Folders a rid's files may come from, most general first (the runtime's own fallback order).
$ridFolders = switch -Wildcard ($Rid) {
	'osx-*'   { 'unix', 'osx', $Rid }
	'linux-*' { 'unix', 'linux', $Rid }
	'win-*'   { 'win', $Rid }
}
$foreign = '(^|/)(runtimes/(?!(' + (($ridFolders | ForEach-Object { [regex]::Escape($_) }) -join '|') + ')/)[^/]+|ref|refs|Roslyn[^/]*)/'
# Native files no product uses: static libraries, Dawn (the device provider of the phones; the desktop uses wgpu), and Skia,
# which only System.Drawing's bitmaps need.
$unusedNative = '\.a$|/native/sdk/|dawn\.|native_dawn|SkiaSharp'
$satellite = '^([^/]+)/([^/]+)\.resources\.dll$'

function Copy-AddIn([string] $source, [string] $relative) {
	$source = (Resolve-Path $source).Path
	# -Force: .vsextension (an extension's string resources) is hidden on macOS and Linux.
	foreach ($file in Get-ChildItem $source -Recurse -File -Force) {
		$path = [IO.Path]::GetRelativePath($source, $file.FullName).Replace('\', '/')
		if ($path -match '(^|/)\.DS_Store$') { continue }
		if ($path -match $foreign -or $path -match '\.(pdb|xml)$' -or $path -match '^CliclickSharp' -or $path -match '(^|/)LibreWPF/') { continue }
		# wslcsdk and its like: a folder per Windows architecture.
		if ($path -match '^(x64|arm64|x86)/' -and "win-$($Matches[1])" -ne $Rid) { continue }
		if ($path -match $unusedNative) { continue }
		# What the host has is not needed twice, nor are translations of an assembly that is not here.
		if (Test-Path (Join-Path $HostRoot $path) -PathType Leaf) { continue }
		if ($path -match $satellite -and -not (Test-Path (Join-Path $source "$($Matches[2]).dll"))) { continue }
		if ($path -match '\.dll$' -and [IO.Path]::GetFileNameWithoutExtension($path) -match $excluded) { continue }
		# A Keystone extension's .vsextension folder: codesign takes a folder with a dot in its name for a bundle and refuses
		# to sign the app, so it goes in as vsextension, and the manifest's StringResources points there.
		if ($path -match '^\.vsextension/') { $path = $path.Substring(1) }
		if ($path -match '\.addin$') {
			$target = Join-Path $Output "$relative/$path"
			New-Item (Split-Path $target) -ItemType Directory -Force | Out-Null
			[IO.File]::WriteAllText($target, [IO.File]::ReadAllText($file.FullName).Replace('file=".vsextension/', 'file="vsextension/'))
			continue
		}
		Copy-Into $file.FullName "$relative/$path"
	}
}

# The add-ins: the host's three manifests, the ones behind parts, and the product's own.
Get-ChildItem (Join-Path $applicationRoot 'AddIns') -Filter *.addin -File | ForEach-Object { Copy-Into $_.FullName "AddIns/$($_.Name)" }
if ($parts -contains 'terminal') { Copy-AddIn (Join-Path $applicationRoot 'AddIns/Misc/Terminal') 'AddIns/Terminal' }
if ($parts -contains 'editor') {
	Copy-AddIn (Join-Path $applicationRoot 'AddIns/DisplayBindings/AvalonEdit') 'AddIns/AvalonEdit'
	Copy-AddIn (Join-Path $applicationRoot 'AddIns/Misc/SearchAndReplace') 'AddIns/SearchAndReplace'
}
if ($parts -contains 'decompiler') {
	# Not in AddIns/ before it replaces the ILSpy add-in.
	Copy-AddIn (Join-Path (Split-Path $PSScriptRoot) 'artifacts/assembly-projects') 'AddIns/AssemblyProjects'
}
$listed = [Collections.Generic.HashSet[string]]::new([string[]] @($definition['extensions'] | Where-Object { $_ }))
foreach ($folder in $Extension) {
	$manifest = @(Get-ChildItem $folder -Filter *.addin -File)
	if ($manifest.Count -ne 1) { throw "$folder must hold exactly one .addin file." }
	$identity = ([xml](Get-Content $manifest[0].FullName -Raw)).AddIn.Manifest.Identity.name
	if (-not $listed.Remove($identity)) { throw "$identity ($folder) is not listed in product.json." }
	# No dot in the folder's name: codesign would take it for a bundle.
	Copy-AddIn $folder "AddIns/$($identity.Replace('.', '-'))"
}
if ($listed.Count) { throw "No -Extension folder holds: $($listed -join ', ')" }

# The assemblies reachable from the host and the add-ins.
$queue = [Collections.Generic.Queue[string]]::new()
# Not referenced by name: the entry point, the theme the platform picks, and what the host loads by name.
'OpenDevelop', 'PresentationFramework.Aero2', 'PresentationFramework.Fluent', 'PresentationUI', 'System.Windows.Controls.Ribbon', 'AvalonDock.Themes.VS' | ForEach-Object { $queue.Enqueue($_) }
Get-ChildItem (Join-Path $Output 'AddIns') -Recurse -Filter *.dll | ForEach-Object { Get-References $_.FullName | ForEach-Object { $queue.Enqueue($_) } }
Get-ChildItem (Join-Path $HostRoot 'ExtensibilityHost') -Filter *.dll | ForEach-Object { Get-References $_.FullName | ForEach-Object { $queue.Enqueue($_) } }
$runtimeFolders = @($ridFolders | ForEach-Object { Join-Path $HostRoot "runtimes/$_/lib" } | Where-Object { Test-Path $_ })
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
while ($queue.Count) {
	$name = $queue.Dequeue()
	if (-not $seen.Add($name) -or $name -match $excluded) { continue }
	$found = @(Join-Path $HostRoot "$name.dll" | Where-Object { Test-Path $_ })
	foreach ($folder in $runtimeFolders) { $found += @(Get-ChildItem $folder -Recurse -Filter "$name.dll" | ForEach-Object FullName) }
	foreach ($file in $found) {
		Copy-Into $file ([IO.Path]::GetRelativePath($HostRoot, $file))
		Get-References $file | ForEach-Object { $queue.Enqueue($_) }
	}
}

# Files that are not assemblies: native libraries of this platform, configuration, the extension process, the host's data.
foreach ($folder in $ridFolders) {
	$native = Join-Path $HostRoot "runtimes/$folder/native"
	if (-not (Test-Path $native)) { continue }
	foreach ($file in Get-ChildItem $native -Recurse -File) {
		$path = [IO.Path]::GetRelativePath($HostRoot, $file.FullName).Replace('\', '/')
		if ($path -notmatch $unusedNative) { Copy-Into $file.FullName $path }
	}
}
# Translations of the interface: the host's own strings, docking, and the edit commands of WPF.
foreach ($file in Get-ChildItem $HostRoot -Directory | Get-ChildItem -Filter *.resources.dll -File | Where-Object Name -match '^(OpenDevelop|AvalonDock|PresentationCore)\.resources') {
	Copy-Into $file.FullName "$($file.Directory.Name)/$($file.Name)"
}
foreach ($name in 'OpenDevelop', 'OpenDevelop.runtimeconfig.json', 'OpenDevelop.deps.json', 'OpenDevelop.dll.config') {
	$file = Join-Path $HostRoot $name
	if (Test-Path $file -PathType Leaf) { Copy-Into $file $name }
}
Get-ChildItem (Join-Path $HostRoot 'ExtensibilityHost') -File | Where-Object Extension -notin '.pdb', '.xml' | ForEach-Object {
	$own = Join-Path $Output $_.Name
	# The extension process shares a dozen assemblies with the host. Windows needs a privilege to make links, so it gets copies.
	if ($Rid -notlike 'win-*' -and (Test-Path $own) -and (Get-FileHash $own).Hash -eq (Get-FileHash $_.FullName).Hash) {
		New-Item (Join-Path $Output 'ExtensibilityHost') -ItemType Directory -Force | Out-Null
		New-Item (Join-Path $Output "ExtensibilityHost/$($_.Name)") -ItemType SymbolicLink -Target "../$($_.Name)" | Out-Null
	} else { Copy-Into $_.FullName "ExtensibilityHost/$($_.Name)" }
}
if ($parts -contains 'decompiler') {
	# The C# language service of the decompiled code. Visual Basic and the refactorings of Roslynator have nothing to do there,
	# but the host process loads the former by reference.
	$roslyn = Join-Path $HostRoot 'RoslynHost'
	foreach ($file in Get-ChildItem $roslyn -Recurse -File) {
		$path = [IO.Path]::GetRelativePath($roslyn, $file.FullName).Replace('\', '/')
		if ($file.Extension -in '.pdb', '.xml' -or $path -match $foreign -or $path -match '^Roslynator/') { continue }
		Copy-Into $file.FullName "RoslynHost/$path"
	}
}
$data = Join-Path $applicationRoot 'data'
foreach ($file in Get-ChildItem $data -Recurse -File) {
	$path = [IO.Path]::GetRelativePath($data, $file.FullName).Replace('\', '/')
	# Fonts: the interface uses the system's; the terminal draws its symbols with one bundled face
	# (its italics are slanted from it).
	if ($path -match '^fonts/' -and -not ($parts -contains 'terminal' -and $path -match '^fonts/OpenMonoNerd/(?!.*Italic)')) { continue }
	# The string tables are compiled into the satellites above.
	if ($path -match '^resources/([^/]+\.resx$|InstallerBitmaps/)') { continue }
	if ($path -match '^(templates|ConversionStyleSheets|schemas|modes|CodeCompletionData|layouts)/') { continue }
	Copy-Into $file.FullName "data/$path"
}

# The product itself. Its first layout replaces the IDE's.
Copy-Into (Join-Path $Product 'product.json') 'product.json'
Copy-Into (Join-Path $Product $definition['icon']) $definition['icon']
Copy-Into (Join-Path $data 'layouts/LayoutConfig.xml') 'data/layouts/LayoutConfig.xml'
$layouts = Join-Path $Output 'data/layouts'
$layout = Join-Path $Product 'layout.xml'
foreach ($template in Get-ChildItem (Join-Path $data 'layouts') -Filter *.xml | Where-Object Name -ne 'LayoutConfig.xml') {
	if (Test-Path $layout) { Copy-Item $layout (Join-Path $layouts $template.Name) } else { Copy-Item $template.FullName $layouts }
}

if ($Runtime) {
	$major = ((Get-Content (Join-Path $Output 'OpenDevelop.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions.framework.version -split '\.')[0]
	$shared = Get-ChildItem (Join-Path $Runtime 'shared/Microsoft.NETCore.App') -Directory | Where-Object Name -match "^$major\.\d+\.\d+$" |
		Sort-Object { [version]$_.Name } | Select-Object -Last 1
	if (-not $shared) { throw "$Runtime has no released .NET $major runtime." }
	$private = if ($Bundle) { '../Resources/dotnet' } else { 'dotnet' } # where the executable looks (SharpDevelop.csproj)
	$resolver = Join-Path $Runtime "host/fxr/$($shared.Name)"
	if (-not (Test-Path $resolver)) { throw "$Runtime has no host/fxr/$($shared.Name)." }
	Get-ChildItem $Runtime -File | Where-Object Name -match '^(dotnet(\.exe)?|LICENSE\.txt|ThirdPartyNotices\.txt)$' | ForEach-Object { Copy-Into $_.FullName "$private/$($_.Name)" }
	$Runtime = (Resolve-Path $Runtime).Path
	foreach ($folder in $shared.FullName, $resolver) {
		foreach ($file in Get-ChildItem $folder -Recurse -File) { Copy-Into $file.FullName "$private/$([IO.Path]::GetRelativePath($Runtime, $file.FullName))" }
	}
}

# The licences of what is packed go with it.
$notices = Join-Path (Split-Path $PSScriptRoot) 'LICENSE'
if (Test-Path $notices) { Copy-Into $notices 'LICENSE' }

# The executable carries the product's name: it is what the system's process and window lists show.
$executable = Join-Path $Output 'OpenDevelop'
$name = $definition['name'] -replace '[^\w .-]', ''
if (Test-Path $executable) { Move-Item $executable (Join-Path $Output $name) }

if ($Bundle) {
	$resources = (New-Item (Join-Path $package 'Contents/Resources') -ItemType Directory -Force).FullName
	$iconset = Join-Path ([IO.Path]::GetTempPath()) "$([Guid]::NewGuid()).iconset"
	New-Item $iconset -ItemType Directory | Out-Null
	foreach ($edge in 16, 32, 128, 256) {
		sips -z $edge $edge (Join-Path $Output $definition['icon']) --out (Join-Path $iconset "icon_${edge}x${edge}.png") | Out-Null
	}
	iconutil -c icns $iconset -o (Join-Path $resources 'product.icns')
	if ($LASTEXITCODE) { throw 'iconutil failed.' }
	Remove-Item $iconset -Recurse
	$values = @{ CFBundleIdentifier = $definition['id']; CFBundleName = $definition['name']; CFBundleDisplayName = $definition['name']
		CFBundleExecutable = $name; CFBundleIconFile = 'product.icns'; CFBundlePackageType = 'APPL'; CFBundleInfoDictionaryVersion = '6.0'
		CFBundleShortVersionString = ($definition['version'] -split '-')[0]; CFBundleVersion = ($definition['version'] -split '-')[0]; LSMinimumSystemVersion = '13.0' }
	$entries = $values.GetEnumerator() | Sort-Object Key | ForEach-Object { "<key>$($_.Key)</key><string>$([Security.SecurityElement]::Escape($_.Value))</string>" }
	Set-Content (Join-Path $package 'Contents/Info.plist') ('<?xml version="1.0" encoding="UTF-8"?><plist version="1.0"><dict>' + ($entries -join '') + '<key>NSHighResolutionCapable</key><true/></dict></plist>')
	$signing = codesign --force --deep --sign - $package 2>&1
	if ($LASTEXITCODE) { throw "codesign failed: $signing" }
}

$size = (Get-ChildItem $package -Recurse -File | Measure-Object Length -Sum).Sum
'{0} {1} for {2}: {3:N1} MB in {4}' -f $definition['name'], $definition['version'], $Rid, ($size / 1MB), $package
