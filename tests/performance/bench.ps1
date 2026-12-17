#Requires -Version 5.1
<#
.SYNOPSIS
    PICXY benchmark harness. Measures the selected scenario and appends a JSON line to results\.

.DESCRIPTION
    Requires: a Windows host with the PICXY engine installed, at least one created device,
    adb.exe and the picxy-monitor tool (artifacts\bin\picxy-monitor.exe or the app's tools folder).

.EXAMPLE
    .\bench.ps1 -Scenario ColdBoot -DeviceName "PICXY Device"
#>
param(
    [ValidateSet('ColdBoot', 'QuickBoot', 'Idle', 'Fps', 'Install', 'Storage', 'Multi')]
    [string]$Scenario = 'ColdBoot',
    [string]$DeviceName = 'PICXY Device',
    [string]$Serial = 'emulator-5554',
    [string]$PicxyExe = '',
    [string]$AdbPath = "$env:LOCALAPPDATA\PICXY\Emulator\tools\platform-tools\adb.exe",
    [string]$MonitorExe = '',
    [string]$ApkPath = '',
    [int]$Samples = 30,
    [int]$IntervalMs = 1000
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
if (-not $MonitorExe) {
    $candidates = @(
        (Join-Path $root 'artifacts\bin\picxy-monitor.exe'),
        (Join-Path $root 'src\Rust\target\release\picxy-monitor.exe'),
        (Join-Path $root 'artifacts\app\tools\picxy-monitor.exe')
    )
    $MonitorExe = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if ($Scenario -in 'Idle', 'Multi' -and -not $MonitorExe) { throw "picxy-monitor.exe not found." }
if (-not (Test-Path $AdbPath)) { throw "adb.exe not found at $AdbPath" }

$resultsDir = Join-Path $PSScriptRoot 'results'
New-Item -ItemType Directory -Force -Path $resultsDir | Out-Null

function Get-HostInfo {
    $cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
    $os = Get-CimInstance Win32_OperatingSystem
    [ordered]@{
        cpu            = $cpu.Name
        logicalCores   = [int]$cpu.NumberOfLogicalProcessors
        ramBytes       = [int64]$os.TotalVisibleMemorySize * 1KB
        windowsVersion = $os.Caption
        windowsBuild   = [int]$os.BuildNumber
    }
}

function Wait-ForBoot([int]$TimeoutSeconds = 600) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        $state = & $AdbPath -s $Serial shell getprop sys.boot_completed 2>$null
        if ($state.Trim() -eq '1') { return $sw.Elapsed.TotalSeconds }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

$result = [ordered]@{
    scenario   = $Scenario
    timestamp  = (Get-Date).ToUniversalTime().ToString('o')
    version    = '0.1.0-alpha'
    device     = $DeviceName
    host       = Get-HostInfo
}

switch ($Scenario) {
    'ColdBoot' {
        $seconds = Wait-ForBoot
        if (-not $seconds) { throw "Device did not finish booting." }
        $result['coldBootSeconds'] = [math]::Round($seconds, 2)
    }
    'QuickBoot' {
        $seconds = Wait-ForBoot
        if (-not $seconds) { throw "Device did not finish booting." }
        $result['quickBootSeconds'] = [math]::Round($seconds, 2)
    }
    { $_ -in 'Idle', 'Multi' } {
        $pids = @(Get-Process -Name 'qemu-system-x86_64' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
        if ($pids.Count -eq 0) { throw "No emulator process is running." }
        $args = @('--samples', $Samples, '--interval-ms', $IntervalMs)
        foreach ($processId in $pids) { $args += @('--pid', $processId) }
        $lines = & $MonitorExe @args
        $samples = $lines | ForEach-Object { $_ | ConvertFrom-Json }
        $cpu = @(); $memory = @()
        foreach ($sample in $samples) {
            foreach ($p in $sample.processes) {
                if ($p.alive) { $cpu += $p.cpuPercent; $memory += $p.workingSetBytes }
            }
        }
        $result['instances'] = $pids.Count
        $result['samples'] = $Samples
        $result['avgCpuPercentTotal'] = if ($cpu.Count) { [math]::Round(($cpu | Measure-Object -Average).Average, 2) } else { $null }
        $result['avgWorkingSetPerInstanceMB'] = if ($memory.Count) { [math]::Round((($memory | Measure-Object -Average).Average) / 1MB, 1) } else { $null }
    }
    'Fps' {
        $frames = @()
        for ($i = 0; $i -lt $Samples; $i++) {
            $latency = & $AdbPath -s $Serial shell dumpsys SurfaceFlinger --latency 2>$null
            if ($latency) {
                $rows = $latency -split "`n" | Select-Object -Skip 1
                $stamps = @()
                foreach ($row in $rows) {
                    $cols = $row -split "`t"
                    if ($cols.Count -ge 2 -and [int64]$cols[1] -gt 0) { $stamps += [int64]$cols[1] }
                }
                if ($stamps.Count -ge 5) {
                    $stamps = $stamps | Sort-Object
                    $deltas = for ($j = 1; $j -lt $stamps.Count; $j++) { ($stamps[$j] - $stamps[$j - 1]) / 1e6 }
                    $frames += $deltas
                }
            }
            Start-Sleep -Milliseconds 500
        }
        if ($frames.Count) {
            $avg = ($frames | Measure-Object -Average).Average
            $sorted = $frames | Sort-Object
            $p95 = $sorted[[int]($sorted.Count * 0.95)]
            $result['frameTimeAvgMs'] = [math]::Round($avg, 2)
            $result['frameTimeP95Ms'] = [math]::Round($p95, 2)
            $result['avgFps'] = [math]::Round(1000 / $avg, 1)
            $result['samples'] = $frames.Count
        }
    }
    'Install' {
        if (-not $ApkPath -or -not (Test-Path $ApkPath)) { throw "Provide -ApkPath for the Install scenario." }
        $size = (Get-Item $ApkPath).Length
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        & $AdbPath -s $Serial install -r $ApkPath | Out-Null
        $sw.Stop()
        $result['apk'] = (Split-Path $ApkPath -Leaf)
        $result['apkBytes'] = $size
        $result['installSeconds'] = [math]::Round($sw.Elapsed.TotalSeconds, 2)
    }
    'Storage' {
        $instancesRoot = Join-Path $env:LOCALAPPDATA 'PICXY\Emulator\instances'
        if (-not (Test-Path $instancesRoot)) { throw "Instances folder not found: $instancesRoot" }
        $total = (Get-ChildItem $instancesRoot -Recurse -File -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum
        $result['instancesFolderBytes'] = [int64]$total
        $result['instancesFolderMB'] = [math]::Round($total / 1MB, 1)
    }
}

$line = $result | ConvertTo-Json -Depth 5 -Compress
$outFile = Join-Path $resultsDir ("bench-{0}.jsonl" -f $Scenario.ToLowerInvariant())
Add-Content -Path $outFile -Value $line
Write-Host $line
Write-Host ""
Write-Host "Recorded in $outFile"
