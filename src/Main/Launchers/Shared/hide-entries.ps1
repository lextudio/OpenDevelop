# Takes entries that a platform cannot serve out of the manifests (.addin) below a folder:
#
#   hide-entries.ps1 <folder with AddIns> <list>...
#
# Each list is a text file as hidden-entries.txt beside this script, whose entries no launcher without processes can serve.
param([Parameter(Mandatory)][string]$Folder, [Parameter(Mandatory)][string[]]$Lists)

. "$PSScriptRoot/files.ps1"

$wanted = [Collections.Generic.HashSet[string]]::new()
foreach ($line in $Lists.ForEach({ [IO.File]::ReadAllLines((Get-FullPath $_)) })) {
    if ($line.Trim() -and -not $line.StartsWith('#')) { [void]$wanted.Add((-split $line) -join ' ') }
}
$missing = [Collections.Generic.HashSet[string]]::new($wanted)

<# The IDE draws a page of settings from the list in this attribute. Gives whether something was hidden. #>
function Hide-Settings([Xml.Linq.XElement]$page, [string]$path) {
    $attribute = $page.Attribute('extensionSettings')
    if (-not $attribute) { return $false }
    $settings = @(ConvertFrom-Json $attribute.Value -AsHashtable)
    $hidden = $settings.Where({ $wanted.Contains("$path $($_['Id'])") })
    if ($hidden.Count -eq 0) { return $false }
    foreach ($setting in $hidden) { [void]$missing.Remove("$path $($setting['Id'])") }
    $attribute.Value = ConvertTo-Json @($settings.Where({ $_ -notin $hidden })) -Depth 50 -Compress
    return $true
}

function Hide-Entries([Xml.Linq.XElement]$parent, [string]$path) {
    $changed = $false
    foreach ($element in @($parent.Elements())) {
        $id = $element.Attribute('id')
        $key = "$path $($id.Value)"
        if ($id -and $wanted.Contains($key)) {
            if ($element.NextNode -is [Xml.Linq.XText]) { $element.NextNode.Remove() }
            $element.Remove()
            [void]$missing.Remove($key)
            $changed = $true
        }
        else {
            # A condition has no id and adds nothing to the path of what it holds.
            $inner = $id.Value ? "$path/$($id.Value)" : $path
            if (Hide-Settings $element $inner) { $changed = $true }
            if (Hide-Entries $element $inner) { $changed = $true }
        }
    }
    return $changed
}

$format = [Xml.XmlWriterSettings]@{ Encoding = [Text.UTF8Encoding]::new($false); NewLineHandling = 'None' }
foreach ($file in [IO.Directory]::GetFiles((Get-FullPath $Folder), '*.addin', [IO.SearchOption]::AllDirectories)) {
    $manifest = [Xml.Linq.XDocument]::Load($file, [Xml.Linq.LoadOptions]::PreserveWhitespace)
    $changed = $false
    foreach ($path in $manifest.Root.Elements('Path')) {
        # The IDE takes the only attribute of a Path, whatever its name.
        if (Hide-Entries $path $path.FirstAttribute.Value.TrimEnd('/')) { $changed = $true }
    }
    if ($changed) {
        $writer = [Xml.XmlWriter]::Create($file, $format)
        try { $manifest.Save($writer) } finally { $writer.Dispose() }
    }
}
if ($missing.Count -gt 0) { throw "No manifest has these entries of $($Lists -join " and "): $(($missing | Sort-Object) -join ', ')" }
"$($wanted.Count) menu entries, pads and settings hidden"
