# Rerunnable checks. Each switch exits non-zero on failure.
#
#   .\tools\verify.ps1 -Memory            Run a watcher from a scratch copy of the exe and compare its memory
#                                         with tools\baseline-memory.txt. Fails if WinForms or System.Drawing
#                                         is loaded in the watcher.
#   .\tools\verify.ps1 -Memory -Record    The same, then write the result as the new baseline.
#   .\tools\verify.ps1 -Unit              Build the test exe and run the presenter tests against the fixtures.
#   .\tools\verify.ps1 -Shots             Open the real window over every fixture, dark and light, at 100% and 150%,
#                                         capture each with PrintWindow into -ShotsDir, check that the client corners
#                                         and caption are the Ground token and that no row moves when one is clicked,
#                                         then drive one window through MSAA (tab order, Space, the fold, names),
#                                         then the keyboard checks (focus after each action, arrows, the field) on a
#                                         private desktop that is never switched to, so nothing shows or takes focus.
#   .	oolserify.ps1 -Soak              One window in the test exe's own process through thousands of snapshots,
#                                         theme and DPI changes, Add app after a theme change, and 40 open/close
#                                         cycles. Fails when GDI or USER objects, private bytes or threads keep
#                                         growing, when a close leaves the window or its pump thread behind, or when
#                                         anything throws on the UI thread.
#   -Live                                 Not built yet.
#
# The watcher mutex is machine-wide until the core unit scopes it per copy, so -Memory refuses to run while any
# DiscordStreamMute process is running. Stop the installed watcher first with its own exe and --stop, and
# start it again afterwards.
param(
    [switch]$Unit,
    [switch]$Shots,
    [switch]$Soak,
    [switch]$Live,
    [switch]$Memory,
    [switch]$Record,
    [string]$Exe = (Join-Path $PSScriptRoot '..\DiscordStreamMute.exe'),
    [string]$ShotsDir = (Join-Path ([IO.Path]::GetTempPath()) 'DiscordStreamMute.shots'),
    [int]$WarmupSeconds = 60,
    [int]$Seconds = 180,
    [int]$IntervalSeconds = 5,
    [string[]]$Devices = @('Elgato Wave:XLR (Elgato Virtual Audio)', 'Headphones (Elgato Wave:XLR)', 'Headphones (Arctis Nova Pro Wireless)')
)

$ErrorActionPreference = 'Stop'
$baselinePath = Join-Path $PSScriptRoot 'baseline-memory.txt'
$failed = $false

function Fail([string]$message) {
    Write-Host "FAIL: $message"
    $script:failed = $true
}

function Median([double[]]$values) {
    $sorted = $values | Sort-Object
    $mid = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2 -eq 1) { return $sorted[$mid] }
    return ($sorted[$mid - 1] + $sorted[$mid]) / 2
}

function Mb([double]$bytes) {
    return [Math]::Round($bytes / 1MB, 2)
}

function Format-Mb([double]$value) {
    return $value.ToString('0.00', [Globalization.CultureInfo]::InvariantCulture)
}

function Test-Memory {
    $exePath = (Resolve-Path -LiteralPath $Exe).Path

    $running = @(Get-Process -Name DiscordStreamMute -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) {
        throw "A DiscordStreamMute process is running (pid $($running.Id -join ', ')). Its watcher mutex is machine-wide, so a second watcher would exit at once. Stop it first."
    }

    $folder = Join-Path ([IO.Path]::GetTempPath()) ('DiscordStreamMute.verify.' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $folder | Out-Null
    $copy = Join-Path $folder 'DiscordStreamMute.exe'
    Copy-Item -LiteralPath $exePath -Destination $copy

    # Written here so every build is measured on the same devices, whatever its built-in defaults are.
    $lines = @($Devices | ForEach-Object { "device = $_" }) + 'app = Discord'
    [IO.File]::WriteAllText((Join-Path $folder 'settings.txt'), (($lines -join "`n") + "`n"))

    $watcher = Start-Process -FilePath $copy -ArgumentList '--watch' -WorkingDirectory $folder -PassThru
    try {
        Start-Sleep -Seconds $WarmupSeconds
        if ($watcher.HasExited) { throw "The watcher exited during the warmup (exit code $($watcher.ExitCode))." }

        $log = Join-Path $folder 'DiscordStreamMute.log'
        $logText = if (Test-Path -LiteralPath $log) { [IO.File]::ReadAllText($log) } else { '' }
        $listening = ([regex]::Matches($logText, 'Listening on ')).Count
        if ($listening -eq 0) {
            throw 'The watcher is not listening on any of the devices, so the numbers would leave out the audio registrations. Connect one of the devices, or pass -Devices.'
        }

        $samples = New-Object System.Collections.Generic.List[object]
        $watcher.Refresh()
        $cpuStart = $watcher.TotalProcessorTime
        $count = [int][Math]::Floor($Seconds / $IntervalSeconds) + 1
        for ($i = 0; $i -lt $count; $i++) {
            if ($i -gt 0) { Start-Sleep -Seconds $IntervalSeconds }
            $watcher.Refresh()
            if ($watcher.HasExited) { throw 'The watcher exited while it was being sampled.' }
            $samples.Add([pscustomobject]@{ WorkingSet = [double]$watcher.WorkingSet64; Private = [double]$watcher.PrivateMemorySize64 })
        }
        $cpuSeconds = ($watcher.TotalProcessorTime - $cpuStart).TotalSeconds
        $modules = @($watcher.Modules | ForEach-Object { $_.ModuleName })
    }
    finally {
        if (-not $watcher.HasExited) { $watcher.Kill(); $watcher.WaitForExit(3000) | Out-Null }
        Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
    }

    $ws = $samples | ForEach-Object { $_.WorkingSet }
    $pv = $samples | ForEach-Object { $_.Private }
    $result = [ordered]@{
        working_set_mb_min    = Format-Mb (Mb (($ws | Measure-Object -Minimum).Minimum))
        working_set_mb_median = Format-Mb (Mb (Median $ws))
        working_set_mb_max    = Format-Mb (Mb (($ws | Measure-Object -Maximum).Maximum))
        private_mb_min        = Format-Mb (Mb (($pv | Measure-Object -Minimum).Minimum))
        private_mb_median     = Format-Mb (Mb (Median $pv))
        private_mb_max        = Format-Mb (Mb (($pv | Measure-Object -Maximum).Maximum))
    }

    $forbidden = @($modules | Where-Object { $_ -like 'System.Windows.Forms*' -or $_ -like 'System.Drawing*' })

    Write-Host "State: idle and muting. $($samples.Count) samples, every $IntervalSeconds s, after $WarmupSeconds s of warmup."
    Write-Host "Devices listened on: $listening. Watcher CPU over the sampling window: $([Math]::Round($cpuSeconds, 2)) s."
    Write-Host "Working set MB, min / median / max: $($result.working_set_mb_min) / $($result.working_set_mb_median) / $($result.working_set_mb_max)"
    Write-Host "Private MB,     min / median / max: $($result.private_mb_min) / $($result.private_mb_median) / $($result.private_mb_max)"
    Write-Host "Modules loaded: $($modules.Count). WinForms or System.Drawing among them: $($forbidden.Count)"

    if ($forbidden.Count -gt 0) { Fail "the watcher loaded $($forbidden -join ', ')" }

    if ($Record) {
        $sha = (git -C $PSScriptRoot rev-parse --short HEAD)
        $exeHash = (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash.Substring(0, 12)
        $out = @(
            '# Memory baseline of the watcher, written by .\tools\verify.ps1 -Memory -Record.',
            '# State: idle and muting on the devices below, with the exe run from a scratch folder.',
            "# The gate for a later build: median private MB within 0.5 of this, median working set MB within 1.",
            "commit: $sha",
            "exe_sha256_prefix: $exeHash",
            "measured: $((Get-Date).ToString('yyyy-MM-dd HH:mm'))",
            "warmup_seconds: $WarmupSeconds",
            "interval_seconds: $IntervalSeconds",
            "samples: $($samples.Count)",
            "devices_listening: $listening",
            "cpu_seconds_over_window: $([Math]::Round($cpuSeconds, 2))",
            "modules_loaded: $($modules.Count)"
        ) + ($result.GetEnumerator() | ForEach-Object { "$($_.Key): $($_.Value)" })
        [IO.File]::WriteAllText($baselinePath, (($out -join "`n") + "`n"))
        Write-Host "Recorded $baselinePath"
    }
    elseif (Test-Path -LiteralPath $baselinePath) {
        $base = @{}
        foreach ($line in [IO.File]::ReadAllLines($baselinePath)) {
            if ($line -match '^(\w+):\s*(.+)$') { $base[$Matches[1]] = $Matches[2] }
        }
        $inv = [Globalization.CultureInfo]::InvariantCulture
        $privateDelta = [double]::Parse($result.private_mb_median, $inv) - [double]::Parse($base['private_mb_median'], $inv)
        $wsDelta = [double]::Parse($result.working_set_mb_median, $inv) - [double]::Parse($base['working_set_mb_median'], $inv)
        Write-Host ("Against the baseline: private median {0:+0.00;-0.00} MB (gate 0.5), working set median {1:+0.00;-0.00} MB (gate 1)." -f $privateDelta, $wsDelta)
        if ($privateDelta -gt 0.5) { Fail "median private memory grew $($privateDelta.ToString('0.00')) MB over the baseline" }
        if ($wsDelta -gt 1) { Fail "median working set grew $($wsDelta.ToString('0.00')) MB over the baseline" }
    }
    else {
        Write-Host "No baseline at $baselinePath to compare with. Run once with -Record."
    }
}

function Build-Tests {
    & (Join-Path $PSScriptRoot '..\build.ps1') -Test | Out-Host
    return (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\DiscordStreamMute.Tests.exe')).Path
}

function Test-Unit([string]$testsExe) {
    & $testsExe unit | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail "the presenter tests failed (exit code $LASTEXITCODE)" }
}

# The test windows open off every screen, never activated and without a taskbar button, so a run
# never gets in the way of whoever is using the PC. None may outlive the run. Only this run's exe
# is looked at: another copy's run, in another worktree, may be going at the same time.
function Stop-Leftovers([string]$testsExe) {
    $left = @(Get-Process -Name 'DiscordStreamMute.Tests' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $testsExe })
    if ($left.Count -gt 0) {
        $left | Stop-Process -Force
        Fail "$($left.Count) test window process(es) outlived the run (pid $($left.Id -join ', ')); stopped them"
    }
}

function Test-Shots([string]$testsExe) {
    if (Test-Path -LiteralPath $ShotsDir) { Remove-Item -LiteralPath $ShotsDir -Recurse -Force }
    New-Item -ItemType Directory -Path $ShotsDir | Out-Null
    & $testsExe shots $ShotsDir | Where-Object { $_ -notlike 'Saved *' } | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail "a window invariant failed (exit code $LASTEXITCODE)" }
    $transcript = Join-Path $ShotsDir 'msaa.txt'
    & $testsExe msaa on | Tee-Object -FilePath $transcript | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail "the MSAA drive failed (exit code $LASTEXITCODE)" }
    & $testsExe focus | Tee-Object -FilePath (Join-Path $ShotsDir 'focus.txt') | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail "the keyboard checks failed (exit code $LASTEXITCODE)" }
    Write-Host "PNGs and the MSAA and focus transcripts are in $ShotsDir. Look at each PNG beside its C artboard."
    Stop-Leftovers $testsExe
}

function Test-Soak([string]$testsExe) {
    & $testsExe soak | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail "the soak failed (exit code $LASTEXITCODE)" }
    Stop-Leftovers $testsExe
}

if (-not ($Unit -or $Shots -or $Soak -or $Live -or $Memory)) {
    Write-Host 'Pick a check: -Unit, -Shots, -Soak or -Memory (-Live is not built yet).'
    exit 2
}
if ($Live) { Fail '-Live is not built yet' }
if ($Unit -or $Shots -or $Soak) { $testsExe = Build-Tests }
if ($Unit) { Test-Unit $testsExe }
if ($Shots) { Test-Shots $testsExe }
if ($Soak) { Test-Soak $testsExe }
if ($Memory) { Test-Memory }

if ($failed) { exit 1 }
Write-Host 'OK'
