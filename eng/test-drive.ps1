#requires -Version 7.0
<#
.SYNOPSIS
  Exercise the real stdin/stdout bridge against an original, locally generated VRM. -Window requires a desktop.
#>
[CmdletBinding()]
param([switch]$Window, [string]$PreviewDll = 'samples/FuFuVrm.Preview/bin/Release/net11.0/FuFuVrm.Preview.dll')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$folder = Join-Path $root ('artifacts/stdio-' + [guid]::NewGuid().ToString('N'))
$child = [Diagnostics.Process]::new()
$started = $false
function Exchange($message, [bool]$ok = $true) {
    $child.StandardInput.WriteLine(($message | ConvertTo-Json -Compress -Depth 10))
    $line = $child.StandardOutput.ReadLineAsync().WaitAsync([timespan]::FromSeconds(15)).GetAwaiter().GetResult()
    if (!$line) { throw "Missing reply to $($message.op)." }
    $result = $line | ConvertFrom-Json
    if ($result.version -ne 1 -or $result.ok -ne $ok) { throw "Unexpected $($message.op) reply: $line" }
    return $result
}
try {
    node (Join-Path $root 'tools/assetcheck/scripts/generate-doll.mjs') --out $folder | Out-Null
    if ($LASTEXITCODE) { throw 'Fixture generation failed.' }
    $file = Join-Path $folder 'mannequin.vrm'
    $mode = if ($Window) { '--drive-window' } else { '--drive-stdio' }
    $app = [IO.Path]::GetFullPath($PreviewDll, $root)
    $deps = Get-Content -LiteralPath ([IO.Path]::ChangeExtension($app, 'deps.json')) -Raw | ConvertFrom-Json -AsHashtable
    if ($deps.libraries.Keys -match '^FuFuVrm\.Stage/') { throw 'The standalone viewer must not depend on the optional Stage package.' }
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $start.RedirectStandardOutput = $true
    $start.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    foreach ($arg in $app, $mode, '--vrm', $file) { $start.ArgumentList.Add($arg) }
    $child.StartInfo = $start
    $started = $child.Start()
    if (!$started) { throw 'Could not launch preview.' }
    $child.StandardInput.AutoFlush = $true
    $caps = Exchange @{op='capabilities'}
    if ($caps.payload.bones.Count -ne 55 -or $caps.payload.allowTicks -eq [bool]$Window) { throw 'Unexpected rig or tick owner.' }
    $null = Exchange @{op='begin'; session=1;turn=1}
    $packet = @{op='frame'; frame=@{session=1;turn=1;source='gait';sequence=1;atUs=0;holdUs=2000000;
        walk=@{velocity=@{z=0.7};facingDegrees=0};expressions=@(@{name='happy';weight=0.5})}}
    $null = Exchange $packet
    if ($Window) {
        $null = Exchange @{op='tick'} $false
        Start-Sleep -Milliseconds 850
        $active = Exchange @{op='state'}
    } else { $active = Exchange @{op='tick';steps=60} }
    if ($active.state.rootWorld.z -le 0 -or $active.state.applied -ne 1) { throw 'No delivered root motion.' }
    $null = Exchange @{op='cancel';session=1;turn=1}
    $null = Exchange $packet $false
    if ($Window) {
        Start-Sleep -Milliseconds 450
        $final = Exchange @{op='state'}
    } else { $final = Exchange @{op='tick';steps=120} }
    if ($final.state.activeChannels -ne 0 -or $final.state.dropped -ne 1 -or $final.state.open) { throw 'Stale channels survived cancellation.' }
    $child.StandardInput.Close()
    if (!$child.WaitForExit(10000) -or $child.ExitCode -ne 0) { throw 'Preview failed to exit cleanly on EOF.' }
    Write-Host "$mode OK: bones=55 z=$($active.state.rootWorld.z) applied=1 dropped=1 activeAfterRelease=0"
} finally {
    if ($started -and !$child.HasExited) { $child.Kill($true) }
    $child.Dispose()
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
}
