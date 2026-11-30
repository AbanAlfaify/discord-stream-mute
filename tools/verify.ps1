# Rerunnable checks. Each switch exits non-zero on failure.
#
#   .\tools\verify.ps1 -Memory            Run a watcher from a scratch copy of the exe, and beside it one of the
#                                         commit tools\baseline-memory.txt names, built again, and compare their
#                                         private memory: both see the same audio activity of the PC. Without git
#                                         or that commit, compare with the numbers recorded there. Fails if
#                                         WinForms or System.Drawing is loaded in the watcher. The working set is
#                                         printed and not gated: it sits at one of two levels about 1.5 MB apart,
#                                         depending on whether another app opened audio early in the run, for any
#                                         build.
#   .\tools\verify.ps1 -Memory -Record    The same, then write the result as the new baseline.
#   .\tools\verify.ps1 -Unit              Build the test exe and run the presenter tests against the fixtures,
#                                         then the window's LiveWorld over scratch copies in %TEMP%, reading
#                                         Windows audio only and making it fail on demand. Also fails when the
#                                         README's checks table has no row for a check this script has, and when
#                                         two sweeps of stale tray entries at once do not both finish.
#   .\tools\verify.ps1 -Shots             Open the real window over every fixture, dark and light, at 100% and 150%,
#                                         capture each with PrintWindow into -ShotsDir, check that the client corners
#                                         and caption are the Ground token and that no row moves when one is clicked,
#                                         then drive one window through MSAA (tab order, Space, the fold, names),
#                                         then the keyboard checks (focus after each action, arrows, the field) on a
#                                         private desktop that is never switched to, so nothing shows or takes focus.
#   .\tools\verify.ps1 -Soak              One window in the test exe's own process through thousands of snapshots,
#                                         theme and DPI changes, Add app after a theme change, and 40 open/close
#                                         cycles. Fails when GDI or USER objects, private bytes or threads keep
#                                         growing, when a close leaves the window or its pump thread behind, or when
#                                         anything throws on the UI thread.
#   .\tools\verify.ps1 -Live              Run the built exe end to end from a scratch copy: its real watcher and its
#                                         real window, with a silent probe in Discord's place. The window is driven
#                                         through MSAA and posted messages (tests\live\LiveDriver.cs): tick and untick,
#                                         pause and resume, add and remove an app, a killed, a hung and a failing
#                                         watcher, and closing the window. It never shows on screen or takes focus,
#                                         and the run fails if it did.
#
# -Memory runs beside the installed watcher: the copy in the scratch folder has its own watcher mutex, locks
# and settings.txt. It listens on the same devices as the baseline did, and its settings name only its own
# copy of the probe (tools\AudioProbe.cs), a silent stand-in, so it never changes Discord's mute state.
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
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$failed = $false
. (Join-Path $PSScriptRoot 'TrayEntries.ps1')
$checks = @($MyInvocation.MyCommand.Parameters.Values | Where-Object { $_.SwitchParameter -and $_.Name -ne 'Record' } | ForEach-Object { $_.Name })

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

function Build-Probe([string]$folder, [string]$name = 'DsmAudioProbe') {
    $probeExe = Join-Path $folder "$name.exe"
    $built = & $csc /nologo /target:exe /platform:x64 "/out:$probeExe" (Join-Path $PSScriptRoot 'AudioProbe.cs') 2>&1
    if ($LASTEXITCODE -ne 0) { $built | Out-Host; throw 'DsmAudioProbe.exe did not build' }
    return $probeExe
}

# A scratch copy of an exe for -Memory, with its own settings and probe, the probe started.
function Start-MemoryCopy([string]$exePath) {
    $folder = Join-Path ([IO.Path]::GetTempPath()) ('DiscordStreamMute.verify.' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $folder | Out-Null
    $copy = Join-Path $folder 'DiscordStreamMute.exe'
    Copy-Item -LiteralPath $exePath -Destination $copy

    # Written here so every build is measured on the same devices, whatever its built-in defaults are.
    # Named for this copy. Another run's probe on the same device is then not this watcher's to mute.
    # Muting a session that appears later brings pages back that the watcher had handed to Windows, and
    # the working set stays about 2 MB higher for the rest of the run (measured: 7.6 MB alone, 10.0 MB
    # beside a second run when both muted every DsmAudioProbe).
    $probeName = 'DsmMemory' + [Guid]::NewGuid().ToString('N').Substring(0, 6)
    $lines = @($Devices | ForEach-Object { "device = $_" }) + "app = $probeName"
    [IO.File]::WriteAllText((Join-Path $folder 'settings.txt'), (($lines -join "`n") + "`n"))

    # The probe plays silence on the default playback device. When that is one of the devices, the watcher
    # has a real session to keep muted, as the baseline had Discord's.
    $probe = Start-Process -FilePath (Build-Probe $folder $probeName) -WindowStyle Hidden -PassThru
    return [pscustomobject]@{ Folder = $folder; Copy = $copy; ProbeName = $probeName; Probe = $probe; Watcher = $null; CpuStart = $null; CpuSeconds = 0
        WorkingSet = (New-Object System.Collections.Generic.List[double]); Private = (New-Object System.Collections.Generic.List[double]) }
}

# The build under test stops its own watcher. Another build's watcher is ended as the process this started: the
# --stop of an old build may end every process called DiscordStreamMute, the installed watcher among them.
function Stop-MemoryCopy($run, [bool]$tested) {
    if ($run.Watcher) {
        if ($tested -and -not $run.Watcher.HasExited) { & $run.Copy --stop | Out-Null }
        if (-not $run.Watcher.WaitForExit(3000)) { $run.Watcher.Kill(); $run.Watcher.WaitForExit(3000) | Out-Null }
    }
    if (-not $run.Probe.HasExited) { $run.Probe.Kill(); $run.Probe.WaitForExit(3000) | Out-Null }
    Remove-Item -LiteralPath $run.Folder -Recurse -Force -ErrorAction SilentlyContinue
}

# The exe of the commit the baseline was recorded from, built again in a scratch folder, or $null when it
# cannot be. Other apps' audio sessions make every watcher run more passes and hold more memory (measured:
# 0.5 to 0.7 MB more private memory for two builds alike), so the build under test is gated against this one
# run beside it, which sees the same audio activity. Only a commit whose every copy has a watcher of its own:
# an older one's watcher takes the installed watcher's lock, and its --stop ends every copy on the PC.
function Build-Baseline([string]$commit) {
    $repo = Join-Path $PSScriptRoot '..'
    $folder = Join-Path ([IO.Path]::GetTempPath()) ('DiscordStreamMute.verify.' + [Guid]::NewGuid().ToString('N'))
    $zip = "$folder.zip"
    try {
        $instance = (git -C $repo show "${commit}:src/core/Instance.cs" 2>&1 | Out-String)
        if ($LASTEXITCODE -ne 0 -or $instance -notmatch 'WatcherMutex = name \+ "\.Watcher" \+ Scope;') { return $null }
        git -C $repo archive --format=zip -o $zip $commit 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { return $null }
        # Not Expand-Archive: a Windows PowerShell started from PowerShell 7 loads 7's copy of it, which fails.
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $folder)
        & (Join-Path $folder 'build.ps1') | Out-Null
        return [pscustomobject]@{ Folder = $folder; Exe = (Resolve-Path -LiteralPath (Join-Path $folder 'DiscordStreamMute.exe')).Path }
    }
    catch {
        Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
        return $null
    }
    finally { Remove-Item -LiteralPath $zip -ErrorAction SilentlyContinue }
}

function Test-Memory {
    Remove-StaleTrayEntries | Out-Null
    $exePath = (Resolve-Path -LiteralPath $Exe).Path
    $base = $null
    if (Test-Path -LiteralPath $baselinePath) {
        $base = @{}
        foreach ($line in [IO.File]::ReadAllLines($baselinePath)) {
            if ($line -match '^(\w+):\s*(.+)$') { $base[$Matches[1]] = $Matches[2] }
        }
    }
    $beside = if (-not $Record -and $base -and $base['commit']) { Build-Baseline $base['commit'] } else { $null }

    $runs = @(Start-MemoryCopy $exePath)
    if ($beside) { $runs += Start-MemoryCopy $beside.Exe }
    $tested = $runs[0]
    try {
        foreach ($run in $runs) { $run.Watcher = Start-Process -FilePath $run.Copy -ArgumentList '--watch' -WorkingDirectory $run.Folder -WindowStyle Hidden -PassThru }
        Start-Sleep -Seconds $WarmupSeconds
        foreach ($run in $runs) {
            if ($run.Watcher.HasExited) { throw "A watcher exited during the warmup (exit code $($run.Watcher.ExitCode)): $($run.Copy)" }
        }

        $log = Join-Path $tested.Folder 'DiscordStreamMute.log'
        $logText = if (Test-Path -LiteralPath $log) { [IO.File]::ReadAllText($log) } else { '' }
        $listening = ([regex]::Matches($logText, 'Listening on ')).Count
        if ($listening -eq 0) {
            throw 'The watcher is not listening on any of the devices, so the numbers would leave out the audio registrations. Connect one of the devices, or pass -Devices.'
        }

        foreach ($run in $runs) { $run.Watcher.Refresh(); $run.CpuStart = $run.Watcher.TotalProcessorTime }
        $count = [int][Math]::Floor($Seconds / $IntervalSeconds) + 1
        for ($i = 0; $i -lt $count; $i++) {
            if ($i -gt 0) { Start-Sleep -Seconds $IntervalSeconds }
            foreach ($run in $runs) {
                $run.Watcher.Refresh()
                if ($run.Watcher.HasExited) { throw "A watcher exited while it was being sampled: $($run.Copy)" }
                $run.WorkingSet.Add([double]$run.Watcher.WorkingSet64)
                $run.Private.Add([double]$run.Watcher.PrivateMemorySize64)
            }
        }
        foreach ($run in $runs) { $run.Watcher.Refresh(); $run.CpuSeconds = ($run.Watcher.TotalProcessorTime - $run.CpuStart).TotalSeconds }
        $watcher = $tested.Watcher
        $modules = @($watcher.Modules | ForEach-Object { $_.ModuleName })
        $muted = ([regex]::Matches([IO.File]::ReadAllText($log), "Muted $($tested.ProbeName)")).Count

        # Not gated: what one pause costs. Showing the tray icon loads the shell's libraries.
        $phases = foreach ($phase in @(@('--pause', 'paused, tray icon up'), @('--resume', 'muting again after the pause'))) {
            & $tested.Copy $phase[0] | Out-Null
            Start-Sleep -Seconds 10
            $watcher.Refresh()
            "{0}: working set {1} MB, private {2} MB" -f $phase[1], (Format-Mb (Mb $watcher.WorkingSet64)), (Format-Mb (Mb $watcher.PrivateMemorySize64))
        }
        $modulesAfterPause = @($watcher.Modules | ForEach-Object { $_.ModuleName })
    }
    finally {
        foreach ($run in $runs) { Stop-MemoryCopy $run ($run -eq $tested) }
        if ($beside) { Remove-Item -LiteralPath $beside.Folder -Recurse -Force -ErrorAction SilentlyContinue }
        Remove-StaleTrayEntries | Out-Null
    }

    $cpuSeconds = $tested.CpuSeconds
    $ws = $tested.WorkingSet
    $pv = $tested.Private
    $result = [ordered]@{
        working_set_mb_min    = Format-Mb (Mb (($ws | Measure-Object -Minimum).Minimum))
        working_set_mb_median = Format-Mb (Mb (Median $ws))
        working_set_mb_max    = Format-Mb (Mb (($ws | Measure-Object -Maximum).Maximum))
        private_mb_min        = Format-Mb (Mb (($pv | Measure-Object -Minimum).Minimum))
        private_mb_median     = Format-Mb (Mb (Median $pv))
        private_mb_max        = Format-Mb (Mb (($pv | Measure-Object -Maximum).Maximum))
    }

    $forbidden = @(@($modules) + @($modulesAfterPause) | Where-Object { $_ -like 'System.Windows.Forms*' -or $_ -like 'System.Drawing*' } | Select-Object -Unique)

    Write-Host "State: idle and muting. $($pv.Count) samples, every $IntervalSeconds s, after $WarmupSeconds s of warmup."
    Write-Host "Devices listened on: $listening. Probe sessions muted: $muted. Watcher CPU over the sampling window: $([Math]::Round($cpuSeconds, 2)) s."
    Write-Host "Working set MB, min / median / max: $($result.working_set_mb_min) / $($result.working_set_mb_median) / $($result.working_set_mb_max)"
    Write-Host "Private MB,     min / median / max: $($result.private_mb_min) / $($result.private_mb_median) / $($result.private_mb_max)"
    Write-Host "Modules loaded: $($modules.Count), after a pause $($modulesAfterPause.Count). WinForms or System.Drawing among them: $($forbidden.Count)"
    $phases | ForEach-Object { Write-Host "Then $_" }

    if ($forbidden.Count -gt 0) { Fail "the watcher loaded $($forbidden -join ', ')" }

    if ($Record) {
        $sha = (git -C $PSScriptRoot rev-parse --short HEAD)
        $exeHash = (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash.Substring(0, 12)
        $out = @(
            '# Memory baseline of the watcher, written by .\tools\verify.ps1 -Memory -Record.',
            '# State: idle and muting on the devices below, with the exe run from a scratch folder.',
            "# The gate for a later build: median private MB within 0.5 of this commit's, built again and run beside it.",
            "# The numbers below are this commit's alone, for reading, and the gate when it cannot be built.",
            "commit: $sha",
            "exe_sha256_prefix: $exeHash",
            "measured: $((Get-Date).ToString('yyyy-MM-dd HH:mm'))",
            "warmup_seconds: $WarmupSeconds",
            "interval_seconds: $IntervalSeconds",
            "samples: $($pv.Count)",
            "devices_listening: $listening",
            "cpu_seconds_over_window: $([Math]::Round($cpuSeconds, 2))",
            "modules_loaded: $($modules.Count)"
        ) + ($result.GetEnumerator() | ForEach-Object { "$($_.Key): $($_.Value)" })
        [IO.File]::WriteAllText($baselinePath, (($out -join "`n") + "`n"))
        Write-Host "Recorded $baselinePath"
    }
    elseif ($base) {
        $inv = [Globalization.CultureInfo]::InvariantCulture
        $private = [double]::Parse($result.private_mb_median, $inv)
        $wsDelta = [double]::Parse($result.working_set_mb_median, $inv) - [double]::Parse($base['working_set_mb_median'], $inv)
        if ($beside) {
            $besideRun = $runs[1]
            $privateDelta = $private - (Mb (Median $besideRun.Private))
            Write-Host ("The baseline's commit $($base['commit']), built again and run beside it: private median {0} MB, watcher CPU {1} s (recorded alone: {2} MB, {3} s)." -f (Format-Mb (Mb (Median $besideRun.Private))), [Math]::Round($besideRun.CpuSeconds, 2), $base['private_mb_median'], $base['cpu_seconds_over_window'])
            Write-Host ("Against it: private median {0:+0.00;-0.00} MB (gate 0.5). Working set median against the recorded one {1:+0.00;-0.00} MB (not gated)." -f $privateDelta, $wsDelta)
        }
        else {
            $privateDelta = $private - [double]::Parse($base['private_mb_median'], $inv)
            Write-Host "The baseline's commit $($base['commit']) could not be built again, or its watcher would not be a copy's own, so this is against its recorded numbers, which other apps' audio sessions during this run can move."
            Write-Host ("Against the baseline: private median {0:+0.00;-0.00} MB (gate 0.5), working set median {1:+0.00;-0.00} MB (not gated)." -f $privateDelta, $wsDelta)
        }
        if ($privateDelta -gt 0.5) { Fail "median private memory grew $($privateDelta.ToString('0.00')) MB over the baseline" }
    }
    else {
        Write-Host "No baseline at $baselinePath to compare with. Run once with -Record."
    }
}

function Build-Tests {
    & (Join-Path $PSScriptRoot '..\build.ps1') -Test | Out-Host
    return (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\DiscordStreamMute.Tests.exe')).Path
}

# The checks the README's table of checks has no row for. A mention elsewhere in the README is not a row.
function Missing-Rows([string]$readme) {
    return @($checks | Where-Object { $readme -notmatch ('(?m)^\| `\.\\tools\\verify\.ps1 -' + $_ + '`') })
}

function Test-Unit([string]$testsExe) {
    & $testsExe unit | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail "the presenter tests failed (exit code $LASTEXITCODE)" }
    $readme = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\README.md'))
    $missing = Missing-Rows $readme
    if ($missing.Count -gt 0) { Fail "README.md's checks table has no row for .\tools\verify.ps1 -$($missing -join ', -')" }
    else { Write-Host "README.md's checks table has a row for every check: -$($checks -join ', -')." }
    foreach ($check in $checks) {
        $without = (($readme -split "`n") | Where-Object { $_ -notmatch ('^\| `\.\\tools\\verify\.ps1 -' + $check + '`') }) -join "`n"
        if ((Missing-Rows $without) -notcontains $check) { Fail "the README check does not notice that the -$check row is gone" }
    }
    $protected = Get-Process | Where-Object { -not $_.StartTime } | Select-Object -First 1
    if ($protected) {
        $name = "sweep.$($protected.Id).1.00000000"
        try {
            if (Sweep-KeyInUse $name) { Fail "a sweep key of $($protected.ProcessName), whose start time cannot be read, counts as in use" }
            else { Write-Host "A sweep key of $($protected.ProcessName) (pid $($protected.Id)), whose start time cannot be read, is not in use." }
        }
        catch { Fail "Sweep-KeyInUse threw for $name ($($protected.ProcessName)): $($_.Exception.Message)" }
    }
    Test-SweepRace
}

# Whether a scratch key of a run of Test-SweepRace may still be in use. Its name carries the run's process
# id and start time, so a key whose process is gone, or whose id now belongs to a later process, is not. Keys
# of older code carry no start time, and the oldest no process id: such a key is in use while it was written
# in the last 10 minutes, which is far longer than a run. A run is this user's own PowerShell, so a process
# whose start time this user cannot read, such as a service, is not one.
function Sweep-KeyInUse([string]$name) {
    if ($name -match '^sweep\.(\d+)\.(\d+)\.') {
        $owner = Get-Process -Id ([int]$Matches[1]) -ErrorAction SilentlyContinue
        return $owner -and $owner.StartTime -and $owner.StartTime.ToFileTimeUtc() -eq [long]$Matches[2]
    }
    if (-not ('DsmVerify.Registry' -as [type])) {
        Add-Type -Namespace DsmVerify -Name Registry -MemberDefinition '[DllImport("advapi32.dll", CharSet = CharSet.Unicode)] public static extern int RegQueryInfoKey(IntPtr key, IntPtr className, IntPtr classLength, IntPtr reserved, IntPtr subKeys, IntPtr maxSubKeyLength, IntPtr maxClassLength, IntPtr values, IntPtr maxValueNameLength, IntPtr maxValueLength, IntPtr securityDescriptor, out long lastWriteTime);'
    }
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("Software\DiscordStreamMute.Tests\$name")
    if (-not $key) { return $false }
    try {
        $written = 0L
        if ([DsmVerify.Registry]::RegQueryInfoKey($key.Handle.DangerousGetHandle(), [IntPtr]::Zero, [IntPtr]::Zero, [IntPtr]::Zero, [IntPtr]::Zero, [IntPtr]::Zero, [IntPtr]::Zero, [IntPtr]::Zero, [IntPtr]::Zero, [IntPtr]::Zero, [IntPtr]::Zero, [ref]$written) -ne 0) { return $true }
        return ([DateTime]::UtcNow - [DateTime]::FromFileTimeUtc($written)).TotalMinutes -lt 10
    }
    finally { $key.Close() }
}

# Two runs that sweep stale tray entries at the same moment, as two test runs on one PC may, must both
# finish: an entry the other run removed first is skipped. Under a scratch key, never Explorer's own, named
# after this run's process. A run that was killed leaves its key behind, so keys no run uses are removed first.
function Test-SweepRace {
    $tests = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\DiscordStreamMute.Tests')
    if ($tests) {
        $names = $tests.GetSubKeyNames()
        $tests.Close()
        foreach ($name in $names) {
            if ($name -notmatch '^sweep\.' -or (Sweep-KeyInUse $name)) { continue }
            [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree("Software\DiscordStreamMute.Tests\$name", $false)
            Write-Host "Removed HKCU\Software\DiscordStreamMute.Tests\$name, which a stopped run left behind."
        }
    }
    $started = (Get-Process -Id $PID).StartTime.ToFileTimeUtc()
    $key = "HKCU:\Software\DiscordStreamMute.Tests\sweep.$PID.$started." + [Guid]::NewGuid().ToString('N').Substring(0, 8)
    $gone = Join-Path ([IO.Path]::GetTempPath()) ('DiscordStreamMute.verify.' + [Guid]::NewGuid().ToString('N') + '\gone.exe')
    $count = 1500
    $created = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($key.Substring(6))
    try {
        for ($i = 0; $i -lt $count; $i++) {
            $entry = $created.CreateSubKey("$i")
            $entry.SetValue('ExecutablePath', $gone)
            $entry.Close()
        }
        $start = [DateTime]::UtcNow.AddSeconds(3).Ticks
        $sweep = ". '$PSScriptRoot\TrayEntries.ps1'; `$ErrorActionPreference = 'Stop'; while ([DateTime]::UtcNow.Ticks -lt $start) { }; try { Remove-StaleTrayEntries '$key' | Out-Null; exit 0 } catch { [Console]::Error.WriteLine(`$_); exit 3 }"
        $runs = @(1, 2 | ForEach-Object { Start-Process powershell.exe -ArgumentList '-NoProfile', '-Command', $sweep -WindowStyle Hidden -PassThru })
        # Without a handle taken now, PowerShell cannot read the exit code later.
        $runs | ForEach-Object { $null = $_.Handle }
        $runs | ForEach-Object { $_.WaitForExit(120000) | Out-Null }
        $codes = ($runs | ForEach-Object { $_.ExitCode }) -join ' and '
        $left = $created.SubKeyCount
        if ($codes -ne '0 and 0' -or $left -ne 0) { Fail "two sweeps at once exited $codes and left $left of $count stale entries" }
        else { Write-Host "Two sweeps at once both finished and left none of $count stale entries." }
    }
    finally {
        $created.Close()
        [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($key.Substring(6), $false)
        $tests = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\DiscordStreamMute.Tests')
        if ($tests) {
            $empty = $tests.SubKeyCount -eq 0 -and $tests.ValueCount -eq 0
            $tests.Close()
            if ($empty) { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey('Software\DiscordStreamMute.Tests', $false) }
        }
    }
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

# The scratch copy gets the test build of the core beside it, DsmCoreTests.exe, built as tests\core\prove.ps1
# builds it. Run as the copy's watcher, it is the only watcher whose passes can be made to fail.
function Test-Live {
    $driver = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\DiscordStreamMute.Live.exe')).Path
    $repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
    Remove-StaleTrayEntries | Out-Null
    $folder = Join-Path ([IO.Path]::GetTempPath()) ('DiscordStreamMute.live.' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Path $folder | Out-Null
    try {
        Copy-Item -LiteralPath (Resolve-Path -LiteralPath $Exe).Path -Destination (Join-Path $folder 'DiscordStreamMute.exe')
        Build-Probe $folder | Out-Null
        $resources = Get-ChildItem -LiteralPath (Join-Path $repo 'assets') -Filter 'tray-*.ico' | ForEach-Object { "/resource:$($_.FullName),$($_.Name)" }
        $built = & $csc /nologo /noconfig /r:System.dll /target:winexe /platform:x64 /optimize+ /main:DiscordStreamMute.CoreTestProgram "/out:$folder\DsmCoreTests.exe" $resources "/recurse:$repo\src\core\*.cs" "$repo\tests\core\CoreTestProgram.cs" 2>&1
        if ($LASTEXITCODE -ne 0) { $built | Out-Host; throw 'DsmCoreTests.exe did not build' }

        & $driver $folder | Out-Host
        if ($LASTEXITCODE -ne 0) { Fail "the live run failed (exit code $LASTEXITCODE)" }
    }
    finally {
        # Only what runs from this run's own folder, which no other run shares. Never by name: every other
        # copy on this PC is called DiscordStreamMute.exe too.
        $left = @(Get-Process | Where-Object { $_.Path -like "$folder\*" })
        if ($left.Count -gt 0) {
            $left | Stop-Process -Force
            Fail "$($left.Count) process(es) of the scratch copy outlived the run (pid $($left.Id -join ', ')); stopped them"
        }
        Start-Sleep -Milliseconds 300
        Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
        Remove-StaleTrayEntries | Out-Null
    }
}

if (-not ($Unit -or $Shots -or $Soak -or $Live -or $Memory)) {
    Write-Host 'Pick a check: -Unit, -Shots, -Soak, -Live or -Memory.'
    exit 2
}
if ($Unit -or $Shots -or $Soak -or $Live) { $testsExe = Build-Tests }
if ($Unit) { Test-Unit $testsExe }
if ($Shots) { Test-Shots $testsExe }
if ($Soak) { Test-Soak $testsExe }
if ($Live) { Test-Live }
if ($Memory) { Test-Memory }

if ($failed) { exit 1 }
Write-Host 'OK'
