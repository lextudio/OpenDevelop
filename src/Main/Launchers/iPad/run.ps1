#!/usr/bin/env pwsh
# Installs what sign.ps1 signed on the iPad that is connected with a cable, starts it and shows its log until it ends or Ctrl+C is pressed.
#
#   run.ps1 [-NoInstall] [-Port 9299] [name=value ...]
#
# name=value is environment of the IDE, such as OD_TEST_MODE=1. With DEVFLOW_ENABLE=1 the port of the DevFlow agent is reachable on this
# computer meanwhile, as -Port. It prints no identifier of the iPad.
param(
    [switch]$NoInstall,
    [int]$Port = 9299,
    [Parameter(ValueFromRemainingArguments)][string[]]$Settings = @()
)

. "$PSScriptRoot/../Shared/files.ps1"

$repository = Get-FullPath "$PSScriptRoot/../../../.."
$app = "$repository/artifacts/ipad/OpenDevelop.app"
if (-not [IO.File]::Exists("$app/embedded.mobileprovision")) { throw "$app is missing or not signed. Use build.ps1 and sign.ps1." }
$id = & plutil -extract CFBundleIdentifier raw "$app/Info.plist"

$list = [IO.Path]::GetTempFileName()
try {
    & xcrun devicectl list devices --quiet --json-output $list | Out-Null
    $devices = @(([IO.File]::ReadAllText($list) | ConvertFrom-Json).result.devices.Where({
        $_.hardwareProperties.deviceType -eq 'iPad' -and $_.hardwareProperties.reality -eq 'physical' -and $_.connectionProperties.transportType -eq 'wired' }))
}
finally { [IO.File]::Delete($list) }
if ($devices.Count -ne 1) { throw "$($devices.Count) iPads are connected with a cable; it has to be one, unlocked." }
$device = $devices[0].hardwareProperties.udid

$identifiers = @($devices[0].identifier) + @($devices[0].hardwareProperties.psobject.Properties.Where({ $_.Name -in 'udid', 'ecid', 'serialNumber' }).Value)
$pattern = $identifiers.Where({ $_ }).ForEach({ [regex]::Escape("$_") }) -join '|'
function Hide-Identifier { process { "$_" -replace $pattern, '<iPad>' } }

$agentPort = 9299
foreach ($setting in $Settings) {
    $name, $value = $setting.Split('=', 2)
    if ($null -eq $value) { throw "Unknown argument $setting" }
    if ($name -ceq 'DEVFLOW_AGENT_PORT') { $agentPort = [int]$value }
    [Environment]::SetEnvironmentVariable("DEVICECTL_CHILD_$name", $value)
}

# Through the cable with the debugger's own code.
Add-Type -TypeDefinition ([IO.File]::ReadAllText("$repository/src/AddIns/Debugger/Debugger.AddIn/Service/Ios/UsbMux.cs") + @'

namespace OpenDevelop.Launchers.iPad
{
    using System.Net;

    public static class Forward
    {
        public static void Start(string device, int localPort, int devicePort)
        {
            var listener = new TcpListener(IPAddress.Loopback, localPort);
            listener.Start();
            _ = Task.Run(async () => {
                while (true)
                    _ = Serve(await listener.AcceptTcpClientAsync(), device, devicePort);
            });
        }

        static async Task Serve(TcpClient client, string device, int port)
        {
            using (client) {
                try {
                    using var there = await Debugger.AddIn.Ios.UsbMux.ConnectAsync(device, port, CancellationToken.None);
                    if (there == null)
                        return; // Nothing listens yet.
                    var here = client.GetStream();
                    await Task.WhenAny(here.CopyToAsync(there), there.CopyToAsync(here));
                } catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException) {
                    // The caller sees a closed connection, and may ask again.
                }
            }
        }
    }
}
'@)
[OpenDevelop.Launchers.iPad.Forward]::Start($device, $Port, $agentPort)

if (-not $NoInstall) {
    & xcrun devicectl device install app --device $device $app 2>&1 | Hide-Identifier
    if ($LASTEXITCODE -ne 0) { throw 'The application was not installed.' }
}

& xcrun devicectl device process launch --console --terminate-existing --device $device $id 2>&1 | Hide-Identifier
