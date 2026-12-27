#requires -Version 7.0
<#
.SYNOPSIS
  Compare the Release .NET renderer against the pinned local three-vrm runner, offline.
  Requires Node, a local browser, a desktop GL session and one prior run of setup-deps.mjs.
#>
[CmdletBinding()]
param([string]$OutDir, [string]$Vrm, [string]$Vrma,
      [string]$PreviewDll = 'samples/FuFuVrm.Preview/bin/Release/net11.0/FuFuVrm.Preview.dll')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $root
try {
    if (!$OutDir) { $OutDir = 'artifacts/assetcheck/run-' + [datetime]::Now.ToString('yyyyMMdd-HHmmss') }
    $dir = [IO.Path]::GetFullPath($OutDir, $root)
    if (Test-Path -LiteralPath $dir) { throw "Choose a fresh evidence directory: $dir" }
    $tools = Join-Path $root 'tools/assetcheck/scripts'
    $app = [IO.Path]::GetFullPath($PreviewDll, $root)
    if (!(Test-Path -LiteralPath $app)) { throw 'Build FuFuVrm.sln -c Release first.' }
    $fixture = !$Vrm
    if ($fixture) {
        if ($Vrma) { throw 'Supply --vrm as well, or use the generated pair.' }
        node "$tools/generate-doll.mjs" --out "$dir/doll" | Out-Null
        if ($LASTEXITCODE) { throw 'Failed to generate fixture.' }
        $Vrm = "$dir/doll/mannequin.vrm"
        $Vrma = "$dir/doll/mannequin-check.vrma"
    }
    $frames = @('rest')
    $clips = @()
    if ($Vrma) { $frames += '0.25','0.5','0.75'; $clips = @('--vrma',$Vrma,'--times','0.25,0.5,0.75') }
    node "$tools/capture-three-vrm.mjs" --vrm $Vrm --out "$dir/three" --views front --width 640 --height 960 @clips | Out-Null
    if ($LASTEXITCODE) { throw 'Reference capture failed: verify local dependencies/browser and capture report.' }
    $reference = "$dir/three/three-vrm-capture.json"
    $reports = foreach ($frame in $frames) {
        $extra = @(); $refPng = 'three-vrm-rest-front.png'
        if ($frame -ne 'rest') {
            $refPng = "three-vrm-pose-t$frame-front.png"
            $extra = @('--vrma', $Vrma, '--sample', $frame)
        }
        $stem = "$dir/formal-$frame"
        dotnet $app --capture "$stem.png" --vrm $Vrm --reference $reference --width 640 --height 960 --repeat 2 --timeout 20 @extra | Out-Null
        if ($LASTEXITCODE) { throw "GL capture failed at $frame. See $stem.json" }
        $report = Get-Content -LiteralPath "$stem.json" -Raw | ConvertFrom-Json
        if (!$report.isRealModelCapture -or !$report.repeatIdentical) { throw "Fallback/unstable capture at $frame" }
        $c = $report.comparison
        $bones = @($c.positionErrorMm.psobject.Properties)
        $rotations = @($c.rotationErrorDegrees.psobject.Properties)
        $expressions = @($c.expressionError.psobject.Properties)
        $maxMm = ($bones.Value | Measure-Object -Maximum).Maximum
        $maxDegrees = ($rotations.Value | Measure-Object -Maximum).Maximum
        $maxWeight = ($expressions.Value | Measure-Object -Maximum).Maximum
        node "$tools/diff-foreground.mjs" --a "$stem.png" --b "$dir/three/$refPng" --out "$dir/diff-$frame" | Out-Null
        if ($LASTEXITCODE) { throw "Image comparison failed at $frame" }
        $diff = Get-Content -LiteralPath "$dir/diff-$frame/image-diff.json" -Raw | ConvertFrom-Json
        if (!$diff.metrics.foregroundA -or !$diff.metrics.foregroundB) { throw 'Empty foreground.' }
        # The synthetic pair has a known, complete mapping. Other assets are observational, not universal pass/fail.
        $ok = $bones.Count -eq 55 -and $rotations.Count -eq 55 -and $expressions.Count -eq 14 -and
            $maxMm -le 1 -and $maxDegrees -le 0.1 -and $maxWeight -le 1e-4 -and
            !$c.missing.Count -and !$c.diagnostics.Count
        [pscustomobject]@{sample=$frame; bones=$bones.Count; maxMm=$maxMm; rotations=$rotations.Count;
            maxDegrees=$maxDegrees; expressions=$expressions.Count;
            maxWeightError=$maxWeight; maskIoU=$diff.metrics.maskIoU; missing=$c.missing.Count; diagnostics=$c.diagnostics.Count;
            fixturePass=if ($fixture) { $ok } else { $null }; stable=$report.repeatIdentical}
    }
    $reports | ConvertTo-Json -AsArray | Set-Content -LiteralPath "$dir/summary.json" -Encoding utf8
    $reports | Format-Table -AutoSize | Out-Host
    Write-Host "Reports: $dir"
    if ($fixture -and @($reports | Where-Object { !$_.fixturePass }).Count) { throw 'A measured pose is outside the fixture tolerances.' }
} finally { Pop-Location }
