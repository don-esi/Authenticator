<#
.SYNOPSIS
  Launch Authenticator.Wpf (Debug), CPU-sample with dotnet-trace, drive the FlaUI day tour.

.DESCRIPTION
  Builds Debug WPF + UiTests, enables SkipUnlock, starts the app, attaches
  `dotnet-trace collect --profile cpu-sampling` to the WPF PID, then runs
  Authenticator.UiTests in attach mode (AUTHN_UI_ATTACH_PID).

  Prerequisites:
  - Windows desktop session (UI automation)
  - SQL Express / connection.json already working for this machine
  - Unlock methods configured so SkipUnlock can unwrap the DEK
  - dotnet-trace: `dotnet tool install -g dotnet-trace`

.PARAMETER Configuration
  Build configuration (must be Debug for SkipUnlock). Default: Debug.

.PARAMETER SkipBuild
  Skip `dotnet build` if binaries are already fresh.

.PARAMETER ConvertSpeedscope
  Also convert the .nettrace to speedscope JSON via `dotnet-trace convert`.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug')]
    [string] $Configuration = 'Debug',
    [switch] $SkipBuild,
    [switch] $ConvertSpeedscope
)

$ErrorActionPreference = 'Stop'
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
Set-Location $repoRoot

function Find-DotnetTrace {
    $cmd = Get-Command dotnet-trace -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $toolPath = Join-Path $env:USERPROFILE '.dotnet\tools\dotnet-trace.exe'
    if (Test-Path $toolPath) { return $toolPath }
    return $null
}

$traceExe = Find-DotnetTrace
if (-not $traceExe) {
    Write-Error @"
dotnet-trace not found. Install with:
  dotnet tool install -g dotnet-trace
Then re-run this script (ensure %USERPROFILE%\.dotnet\tools is on PATH).
"@
}

if (-not $SkipBuild) {
    Write-Host "Building Authenticator.Wpf ($Configuration)..."
    dotnet build (Join-Path $repoRoot 'Authenticator.Wpf\Authenticator.Wpf.csproj') -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "Building Authenticator.UiTests ($Configuration)..."
    dotnet build (Join-Path $repoRoot 'Authenticator.UiTests\Authenticator.UiTests.csproj') -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$exeCandidates = @(
    Join-Path $repoRoot "Authenticator.Wpf\bin\$Configuration\net11.0-windows10.0.19041.0\Authenticator.Wpf.exe"
)
$wpfExe = $exeCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $wpfExe) {
    $found = Get-ChildItem -Path (Join-Path $repoRoot "Authenticator.Wpf\bin\$Configuration") -Filter Authenticator.Wpf.exe -Recurse -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($found) { $wpfExe = $found.FullName }
}
if (-not $wpfExe) {
    Write-Error "Authenticator.Wpf.exe not found under Authenticator.Wpf\bin\$Configuration. Build Debug first."
}

# --- SkipUnlock bootstrap (restore on exit) ---
$prefsDir = Join-Path $env:LOCALAPPDATA 'Authenticator'
$prefsPath = Join-Path $prefsDir 'debug-preferences.json'
New-Item -ItemType Directory -Force -Path $prefsDir | Out-Null
$hadPrefs = Test-Path $prefsPath
$previousPrefs = if ($hadPrefs) { Get-Content -Raw -Path $prefsPath } else { $null }
$uiPrefsPath = Join-Path $prefsDir 'codes-ui-preferences.json'
$hadUiPrefs = Test-Path $uiPrefsPath
$previousUiPrefs = if ($hadUiPrefs) { Get-Content -Raw -Path $uiPrefsPath } else { $null }
$hooksMarker = Join-Path $prefsDir 'ui-test-hooks.on'
$hadHooksMarker = Test-Path $hooksMarker

try {
    $root = [ordered]@{ SkipUnlock = $true }
    if ($previousPrefs) {
        try {
            $parsed = $previousPrefs | ConvertFrom-Json
            foreach ($p in $parsed.PSObject.Properties) {
                if ($p.Name -eq 'SkipUnlock') { continue }
                $root[$p.Name] = $p.Value
            }
        } catch {
            # replace corrupt file
        }
    }
    $root['SkipUnlock'] = $true
    ($root | ConvertTo-Json -Depth 4) | Set-Content -Path $prefsPath -Encoding UTF8

    # Keep the shell expanded/pinned for FlaUI (mirrors SkipUnlockBootstrap).
    $uiRoot = [ordered]@{}
    if ($previousUiPrefs) {
        try {
            $parsedUi = $previousUiPrefs | ConvertFrom-Json
            foreach ($p in $parsedUi.PSObject.Properties) { $uiRoot[$p.Name] = $p.Value }
        } catch { }
    }
    $uiRoot['WindowDockPosition'] = 'None'
    $uiRoot['IsWindowCollapsed'] = $false
    $uiRoot['DockPinned'] = $true
    ($uiRoot | ConvertTo-Json -Depth 6) | Set-Content -Path $uiPrefsPath -Encoding UTF8

    $artifacts = Join-Path $repoRoot 'artifacts\ui-profile'
    New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $nettrace = Join-Path $artifacts "tour-$stamp.nettrace"

    # Marker file — WinExe often ignores AUTHN_UI_TEST_HOOKS from the parent shell.
    Set-Content -Path $hooksMarker -Value '1' -Encoding UTF8

    Write-Host "Starting $wpfExe ..."
    $env:AUTHN_UI_TEST_HOOKS = '1'
    $proc = Start-Process -FilePath $wpfExe -PassThru
    $wpfPid = $proc.Id
    Write-Host "WPF PID=$wpfPid — waiting for main window..."

    # Give startup / SkipUnlock a head start before attach + tour.
    Start-Sleep -Seconds 8
    if ($proc.HasExited) {
        Write-Error "Authenticator.Wpf exited early (code $($proc.ExitCode)). Check SQL / unlock setup."
    }

    Write-Host "Starting CPU sampling → $nettrace"
    $traceOut = Join-Path $artifacts "trace-$stamp.log"
    $traceProc = Start-Process -FilePath $traceExe `
        -ArgumentList @('collect', '-p', "$wpfPid", '--profile', 'cpu-sampling', '-o', $nettrace) `
        -NoNewWindow -PassThru -RedirectStandardOutput $traceOut -RedirectStandardError $traceOut

    # Brief settle so the collector attaches before UI load spikes.
    Start-Sleep -Seconds 2

    $env:AUTHN_UI_ATTACH_PID = "$wpfPid"
    $env:AUTHN_UI_EXE = $wpfExe
    Write-Host "Running UiTests day tour (attach mode)..."
    $testExit = 0
    try {
        dotnet test (Join-Path $repoRoot 'Authenticator.UiTests\Authenticator.UiTests.csproj') `
            -c $Configuration --nologo -- --filter-trait 'Category=Ui'
        $testExit = $LASTEXITCODE
    } finally {
        Remove-Item Env:AUTHN_UI_ATTACH_PID -ErrorAction SilentlyContinue
        Remove-Item Env:AUTHN_UI_EXE -ErrorAction SilentlyContinue
    }

    Write-Host "Stopping WPF (triggers trace finalize)..."
    if (-not $proc.HasExited) {
        Stop-Process -Id $wpfPid -Force -ErrorAction SilentlyContinue
    }

    if (-not $traceProc.HasExited) {
        # Wait for collector to flush after target exit.
        $null = $traceProc.WaitForExit(60000)
        if (-not $traceProc.HasExited) {
            Stop-Process -Id $traceProc.Id -Force -ErrorAction SilentlyContinue
        }
    }

    if (Test-Path $nettrace) {
        Write-Host "Trace written: $nettrace"
        Write-Host "Open in Visual Studio (Diagnostic Tools / Performance Profiler), PerfView, or convert:"
        Write-Host "  dotnet-trace convert `"$nettrace`" --format Speedscope"
        if ($ConvertSpeedscope) {
            $speedscope = [IO.Path]::ChangeExtension($nettrace, 'speedscope.json')
            & $traceExe convert $nettrace --format Speedscope -o $speedscope
            if ($LASTEXITCODE -eq 0) {
                Write-Host "Speedscope: $speedscope"
            }
        }
    } else {
        Write-Warning "Expected nettrace missing. See $traceOut"
    }

    exit $testExit
}
finally {
    try {
        if ($hadPrefs -and $null -ne $previousPrefs) {
            Set-Content -Path $prefsPath -Value $previousPrefs -Encoding UTF8
        } elseif ((Test-Path $prefsPath) -and -not $hadPrefs) {
            Remove-Item -Path $prefsPath -Force -ErrorAction SilentlyContinue
        }
    } catch {
        Write-Warning "Could not restore debug-preferences.json: $_"
    }
    try {
        if ($hadUiPrefs -and $null -ne $previousUiPrefs) {
            Set-Content -Path $uiPrefsPath -Value $previousUiPrefs -Encoding UTF8
        } elseif ((Test-Path $uiPrefsPath) -and -not $hadUiPrefs) {
            Remove-Item -Path $uiPrefsPath -Force -ErrorAction SilentlyContinue
        }
    } catch {
        Write-Warning "Could not restore codes-ui-preferences.json: $_"
    }
    try {
        if (-not $hadHooksMarker -and (Test-Path $hooksMarker)) {
            Remove-Item -Path $hooksMarker -Force -ErrorAction SilentlyContinue
        }
    } catch {
        Write-Warning "Could not remove ui-test-hooks.on: $_"
    }
}
