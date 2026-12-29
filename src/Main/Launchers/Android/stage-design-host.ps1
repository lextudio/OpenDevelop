# Copies the managed files of the IDE's WPF design host, without those that the package of the launcher has itself.
#
#   stage-design-host.ps1 <Host folder of the WpfDesign add-in> <output folder>
param([Parameter(Mandatory)][string]$Source, [Parameter(Mandatory)][string]$Output)

. "$PSScriptRoot/../Shared/files.ps1"

# WPF, and stand-ins for libraries of Windows. ProGPU.* and PrintingTools.* are leftovers of an older version in a folder that was built more than once.
$inPackage = 'OpenAvalon.*', 'Presentation*', 'ProGPU*', 'PrintingTools.*', 'System.*', 'WindowsBase.*'
$windows = 'user32.dll', 'kernel32.dll', 'gdi32.dll', 'gdiplus.dll', 'shell32.dll', 'uxtheme.dll', 'dwmapi.dll', 'comdlg32.dll'

$Source = Get-FullPath $Source
$Output = Get-FullPath $Output
if (-not [IO.File]::Exists("$Source/WpfDesign.SurfaceHost.dll")) { throw "$Source has no design host. Build the WPF designer first: ./build.ps1" }
[void][IO.Directory]::CreateDirectory($Output)
$count = 0
foreach ($file in [IO.Directory]::GetFiles($Source)) {
    $name = [IO.Path]::GetFileName($file)
    if ($name -clike '*.dll' -and $name -cnotin $windows -and -not (Test-Pattern $name $inPackage)) {
        Copy-Into $file $Output
        $count++
    }
}
"$count assemblies of the design host"
