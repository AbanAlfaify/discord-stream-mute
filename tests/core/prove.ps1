# Proves the core on the built exe: the watcher, pause, the control messages, the tray, setup and the locks.
#
#   .\tests\core\prove.ps1                    Every scenario.
#   .\tests\core\prove.ps1 -Only Watcher      One or more of: Watcher, Tray, Setup, Locks, Edges.
#   .\tests\core\prove.ps1 -Keep              Leave the scratch folder in place afterwards.
#   .\tests\core\prove.ps1 -OnScreen          Also the checks that show something. Ask whoever is at the PC first.
#
# Nothing here touches Discord or the installed copy. Every copy runs from a fresh folder under %TEMP%, so it
# has its own watcher, locks and settings.txt, and its settings name only DsmAudioProbe, a silent stand-in that
# tools\AudioProbe.cs builds. Setup runs through DsmCoreTests.exe against sandbox folders, never the real
# Startup folder or Start menu. The one setup case that would leave Discord's own devices in a settings.txt
# installs a stand-in watcher that cannot mute. The installed copy's processes and files, the Start menu and
# Startup entries, and Discord's mute state on every playback device are compared before and after, read
# without running the installed exe.
#
# A run shows nothing on screen: every process starts hidden, no command prints into a message box, and the
# tray icon is up only for the seconds a check needs, in the hidden part of the notification area. -OnScreen
# adds what cannot be checked that way: it opens the watcher's real tray menu a few times, for up to 15 s,
# clicks the icon, which opens the real window on screen and closes it again at once, and kills a paused
# watcher, which leaves its icon behind until the mouse passes over it.
param(
    [ValidateSet('Watcher', 'Tray', 'Setup', 'Locks', 'Edges')]
    [string[]]$Only = @('Watcher', 'Tray', 'Setup', 'Locks', 'Edges'),
    [string]$Exe = (Join-Path $PSScriptRoot '..\..\DiscordStreamMute.exe'),
    [switch]$Keep,
    [switch]$OnScreen
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
. (Join-Path $repo 'tools\TrayEntries.ps1')
$exePath = (Resolve-Path -LiteralPath $Exe).Path
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$root = Join-Path ([IO.Path]::GetTempPath()) ('DiscordStreamMute.prove.' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$bin = Join-Path $root 'bin'
$legacyDescription = 'Keeps Discord muted on the Wave:XLR and Arctis playback devices'
$script:failed = 0
$script:probes = @()

function Check([string]$name, [bool]$ok, [string]$evidence = '') {
    if (-not $ok) { $script:failed++ }
    Write-Host ("{0}  {1}{2}" -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $name, $(if ($evidence) { "`n        $evidence" } else { '' }))
}

function Run([string]$file, [string[]]$arguments) {
    return ((& $file @arguments 2>&1 | Out-String).TrimEnd())
}

function First-Line([string]$text) {
    return ($text -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 1)
}

# Milliseconds until the condition held, or -1.
function Wait-Until([scriptblock]$condition, [int]$timeoutMs = 5000, [int]$stepMs = 50) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.ElapsedMilliseconds -lt $timeoutMs) {
        if (& $condition) { return [int]$clock.ElapsedMilliseconds }
        Start-Sleep -Milliseconds $stepMs
    }
    return -1
}

# Milliseconds until a helper's redirected output had a line matching the pattern, or -1. Read beside the
# writer, which keeps the file open.
function Wait-Output([string]$file, [string]$pattern, [int]$timeoutMs = 5000) {
    return Wait-Until { try { $stream = [IO.File]::Open($file, 'Open', 'Read', 'ReadWrite'); try { (New-Object IO.StreamReader $stream).ReadToEnd() -match $pattern } finally { $stream.Close() } } catch { $false } } $timeoutMs 10
}

# A stuck watcher: hold-pass, holding the copy's pass lock before this returns.
function Start-HoldPass([string]$dir, [int]$ms) {
    $said = Join-Path $dir ('hold-pass-' + [Guid]::NewGuid().ToString('N').Substring(0, 6) + '.txt')
    $holder = Start-Process -FilePath (Join-Path $dir 'DsmCoreTests.exe') -ArgumentList "hold-pass $ms" -RedirectStandardOutput $said -WindowStyle Hidden -PassThru
    if ((Wait-Output $said '^holding' 5000) -lt 0) { throw "hold-pass did not take the pass lock in $dir" }
    return $holder
}

# A pass that began on the old settings, started and holding the pass lock before this returns.
function Start-StalePass([string]$dir, [int]$ms) {
    $said = Join-Path $dir ('stale-pass-' + [Guid]::NewGuid().ToString('N').Substring(0, 6) + '.txt')
    $pass = Start-Process -FilePath (Join-Path $dir 'DsmCoreTests.exe') -ArgumentList "stale-pass $ms" -RedirectStandardOutput $said -WindowStyle Hidden -PassThru
    if ((Wait-Output $said '^holding' 5000) -lt 0) { throw "stale-pass did not take the pass lock in $dir" }
    return $pass
}

# Shared with the writer: [IO.File]::ReadAllLines refuses writers while it reads, and these checks poll.
function Log-Lines([string]$dir) {
    $path = Join-Path $dir 'DiscordStreamMute.log'
    if (-not (Test-Path -LiteralPath $path)) { return @() }
    $stream = [IO.File]::Open($path, 'Open', 'Read', 'ReadWrite, Delete')
    try { return @((New-Object IO.StreamReader $stream).ReadToEnd() -split "`r?`n" | Where-Object { $_ }) }
    finally { $stream.Close() }
}

function Log-Count([string]$dir, [string]$pattern) {
    return @(Log-Lines $dir | Where-Object { $_ -match $pattern }).Count
}

function Log-Time([string]$line) {
    return [DateTime]::ParseExact($line.Substring(0, 23), 'yyyy-MM-dd HH:mm:ss.fff', [Globalization.CultureInfo]::InvariantCulture)
}

# 'muted', 'NOT muted' or $null, read from Windows by a copy's --list.
function Probe-State([string]$copyDir, [string]$app = 'DsmAudioProbe') {
    $line = (Run (Join-Path $copyDir 'DiscordStreamMute.exe') @('--list')) -split "`r?`n" | Where-Object { $_ -match "^\s+(\[x\] )?\s*$app\s" } | Select-Object -First 1
    if (-not $line) { return $null }
    if ($line -match 'NOT muted') { return 'NOT muted' }
    return 'muted'
}

# The process id of every audio session on the device, once for each session, by a copy's --list.
function Sessions-On([string]$copyDir, [string]$device) {
    $on = $false
    foreach ($line in ((Run (Join-Path $copyDir 'DiscordStreamMute.exe') @('--list')) -split "`r?`n")) {
        if ($line -match '^\[.\] (.+?)(\s{3}\(.*)?$') { $on = $Matches[1] -eq $device }
        elseif ($on -and $line -match '\spid (\d+)\s') { [int]$Matches[1] }
    }
}

# pid -> 'muted' or 'NOT muted', for every session of the app.
function App-States([string]$copyDir, [string]$app) {
    $states = @{}
    foreach ($line in ((Run (Join-Path $copyDir 'DiscordStreamMute.exe') @('--list')) -split "`r?`n")) {
        if ($line -match "^\s+(\[x\] )?\s*$app\s+pid (\d+)\s.*?(NOT muted|muted)\s*$") { $states[[int]$Matches[2]] = $Matches[3] }
    }
    return $states
}

function New-Copy([string]$name, [string[]]$settings) {
    $dir = Join-Path $root $name
    New-Item -ItemType Directory -Path $dir | Out-Null
    Copy-Item -LiteralPath $exePath -Destination (Join-Path $dir 'DiscordStreamMute.exe')
    Copy-Item -LiteralPath (Join-Path $bin 'DsmCoreTests.exe') -Destination $dir
    if ($settings) { [IO.File]::WriteAllText((Join-Path $dir 'settings.txt'), (($settings -join "`n") + "`n")) }
    return $dir
}

function New-ProbeFile([string]$name) {
    $dir = Join-Path $root ('probe-' + [Guid]::NewGuid().ToString('N').Substring(0, 6))
    New-Item -ItemType Directory -Path $dir | Out-Null
    $file = Join-Path $dir "$name.exe"
    Copy-Item -LiteralPath (Join-Path $bin 'DsmAudioProbe.exe') -Destination $file
    return $file
}

# A probe started from an exe of its own, or from a given one: Windows keeps a mute for each exe path.
function Start-Probe([string]$name = 'DsmAudioProbe', [string]$file = (New-ProbeFile $name)) {
    $probe = Start-Process -FilePath $file -WindowStyle Hidden -PassThru
    $script:probes += $probe
    return $probe
}

function Start-Watcher([string]$dir, [string]$file = 'DiscordStreamMute.exe', [string]$argument = '--watch') {
    return Start-Process -FilePath (Join-Path $dir $file) -ArgumentList $argument -WorkingDirectory $dir -WindowStyle Hidden -PassThru
}

function Tests([string]$dir, [string[]]$arguments) {
    return Run (Join-Path $dir 'DsmCoreTests.exe') $arguments
}

function Watcher-Pid([string]$dir) {
    $status = Run (Join-Path $dir 'DiscordStreamMute.exe') @('--status')
    if ((First-Line $status) -match 'pid (\d+)') { return [int]$Matches[1] }
    return 0
}

function Gone([int]$processId) {
    return $null -eq (Get-Process -Id $processId -ErrorAction SilentlyContinue)
}

# What a run must leave as it was: the installed copy's processes and files, the Start menu and Startup
# entries, and Discord's mute state on every playback device. Read without running the installed exe or
# asking its watcher anything: Discord's sessions come from a scratch copy's --list over every device.
function Outside-State {
    $installedDir = Join-Path $env:LOCALAPPDATA 'DiscordStreamMute'
    $installed = Join-Path $installedDir 'DiscordStreamMute.exe'
    $running = @(Get-Process -Name DiscordStreamMute -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $installed } | ForEach-Object { $_.Id } | Sort-Object)
    $links = @(Get-ChildItem -Path ([Environment]::GetFolderPath('Startup')), ([Environment]::GetFolderPath('Programs')) -Filter 'Discord Stream Mute*.lnk' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
    $files = foreach ($file in @($installed, (Join-Path $installedDir 'settings.txt')) + $links) {
        $info = New-Object IO.FileInfo $file
        $name = "$($info.Directory.Name)\$($info.Name)"
        if ($info.Exists) { "$name $($info.Length) $($info.LastWriteTimeUtc.ToString('o'))" } else { "$name absent" }
    }
    # Mute state only: whether a session is playing changes whenever someone talks.
    $discord = [ordered]@{}
    $device = ''
    $devices = 0
    $listing = Run (Join-Path $outsideReader 'DiscordStreamMute.exe') @('--list', '--device', '*', '--app', 'Discord')
    $code = $LASTEXITCODE
    foreach ($line in ($listing -split "`r?`n")) {
        if ($line -match '^\[.\] (.+?)(\s{3}\(.*)?$') { $device = $Matches[1]; $devices++ }
        elseif ($line -match '^\s+(\[x\] )?\s*Discord\s+pid (\d+)\s.*?(NOT muted|muted)\s*$') { $discord["$device, pid $($Matches[2])"] = $Matches[3] }
    }
    $unread = if ($code -ne 0 -or $devices -eq 0) { "the read of Discord's sessions exited $code and listed $devices devices: $(First-Line $listing)" } else { '' }
    return [pscustomobject]@{ Facts = "installed watcher pid $($running -join ','); " + ($files -join ' / '); Discord = $discord; Unread = $unread }
}

function Describe-Outside($state) {
    if ($state.Unread) { return $state.Facts + "; $($state.Unread)" }
    return $state.Facts + "; Discord sessions $($state.Discord.Count) [" + (($state.Discord.Keys | ForEach-Object { "$_ $($state.Discord[$_])" }) -join '; ') + ']'
}

# What changed, or why it cannot be told, or '' when nothing did. Discord may open or close a session of its own
# during a run, and one that was there both times must not have changed. A read that failed or listed nothing,
# or no session that was there both times, proves nothing.
function Outside-Change($before, $after) {
    if ($before.Unread) { return "not checked: before, $($before.Unread)" }
    if ($after.Unread) { return "not checked: after, $($after.Unread)" }
    $both = @($before.Discord.Keys | Where-Object { $after.Discord.Contains($_) })
    if ($before.Discord.Count -gt 0 -and $both.Count -eq 0) { return 'not checked: none of the Discord sessions read before was there after' }
    $changed = @($both | Where-Object { $after.Discord[$_] -ne $before.Discord[$_] } | ForEach-Object { "Discord on $_ was $($before.Discord[$_]), is $($after.Discord[$_])" })
    if ($before.Facts -ne $after.Facts) { $changed += 'the installed copy changed' }
    return $changed -join '; '
}

Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class DsmMenu
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

    // The popup menu a process has open: Windows gives every one the class #32768.
    public static bool Find(uint pid, out RECT rect)
    {
        rect = new RECT();
        IntPtr hwnd = IntPtr.Zero;
        while ((hwnd = FindWindowEx(IntPtr.Zero, hwnd, "#32768", null)) != IntPtr.Zero)
        {
            uint owner;
            GetWindowThreadProcessId(hwnd, out owner);
            if (owner == pid && IsWindowVisible(hwnd)) return GetWindowRect(hwnd, out rect);
        }
        return false;
    }
}
'@
[DsmMenu]::SetProcessDPIAware() | Out-Null

function Menu-Open([int]$processId) {
    $rect = New-Object DsmMenu+RECT
    return [DsmMenu]::Find([uint32]$processId, [ref]$rect)
}

function Menu-Shot([int]$processId, [string]$file) {
    $rect = New-Object DsmMenu+RECT
    if (-not [DsmMenu]::Find([uint32]$processId, [ref]$rect)) { return $false }
    $bitmap = New-Object System.Drawing.Bitmap ($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, $bitmap.Size)
    $graphics.Dispose()
    $bitmap.Save($file, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    return $true
}

function Tray-Entry([string]$exe) {
    $found = $null
    Get-ChildItem 'HKCU:\Control Panel\NotifyIconSettings' -ErrorAction SilentlyContinue | ForEach-Object {
        $entry = Get-ItemProperty $_.PSPath
        if ($entry.ExecutablePath -eq $exe) { $found = "tooltip '$($entry.InitialTooltip)'" }
    }
    return $found
}

function Scenario-Watcher([string]$device) {
    Write-Host "`n== Watcher: muting, pause, resume, status, stop =="
    $dir = New-Copy 'watcher' @("device = $device", 'app = DsmAudioProbe')
    $exe = Join-Path $dir 'DiscordStreamMute.exe'

    $watcher = Start-Watcher $dir
    $ms = Wait-Until { (Log-Count $dir 'Muted DsmAudioProbe .*\[startup\]') -gt 0 } 3000
    Check 'the startup pass mutes the probe' ($ms -ge 0 -and (Probe-State $dir) -eq 'muted') ((Log-Lines $dir | Select-Object -Last 1))
    Check '--status says running, muting' ((First-Line (Run $exe @('--status'))) -match 'running, muting') (First-Line (Run $exe @('--status')))
    # An elevated watcher that kept settings.txt's lock open would block every pick that is not elevated.
    $settingsLock = Tests $dir @('exists', 'Settings'); $passLock = Tests $dir @('exists', 'Pass')
    # One that starts with no settings.txt takes the lock to start the file.
    $bare = New-Copy 'watcher-no-file'
    Start-Watcher $bare | Out-Null
    $made = Wait-Until { Test-Path -LiteralPath (Join-Path $bare 'settings.txt') } 3000
    Start-Sleep -Milliseconds 300
    $bareLock = Tests $bare @('exists', 'Settings')
    Run (Join-Path $bare 'DiscordStreamMute.exe') @('--stop') | Out-Null
    Check 'a running watcher keeps the lock on settings.txt closed between uses' ($settingsLock -eq 'False' -and $passLock -eq 'True' -and $made -ge 0 -and $bareLock -eq 'False') "the Settings mutex exists: $settingsLock, and for a watcher that started settings.txt: $bareLock (file after $made ms); the Pass mutex, which the watcher keeps: $passLock"

    $script:probes[-1].Kill()
    $second = Start-Probe
    $ms = Wait-Until { (Log-Count $dir "Muted DsmAudioProbe \(pid $($second.Id)\)") -gt 0 } 5000 20
    $line = Log-Lines $dir | Where-Object { $_ -match "Muted DsmAudioProbe \(pid $($second.Id)\)" } | Select-Object -First 1
    $sinceStart = if ($line) { [int]((Log-Time $line) - $second.StartTime).TotalMilliseconds } else { -1 }
    Check 'a new probe session is muted within a second' ($ms -ge 0 -and $sinceStart -lt 1000) "$sinceStart ms from the probe process starting to: $line"

    $again = Start-Watcher $dir
    Check 'a second --watch exits at once and the first keeps running' ($again.WaitForExit(3000) -and -not $watcher.HasExited) "second exited: $($again.HasExited), first pid $($watcher.Id) alive: $(-not $watcher.HasExited)"

    # A query must not start a scan. Windows sends no event when a session is unmuted from outside, so after
    # --unmute the probe stays unmuted until the next pass. Queries in between must not bring that pass forward.
    # The first unmute only finds the rhythm: once the safety scan has muted again, the next one is 5 s away.
    # Any app that opens audio on the probe's device meanwhile starts a pass of its own and its follow-ups, and
    # moves the next safety scan, so the probe is muted at another time. Such a pass is logged as a session event
    # when it mutes the probe, then or in a follow-up. A try that logs one anywhere proves nothing either way and
    # is made again. A query that started a pass would be logged as a safety scan.
    for ($try = 1; $try -le 3; $try++) {
        Start-Sleep -Milliseconds 1600
        $scans = Log-Count $dir 'Muted DsmAudioProbe .*\[safety scan\]'
        $from = (Log-Lines $dir).Count
        Run $exe @('--unmute') | Out-Null
        Wait-Until { (Log-Count $dir 'Muted DsmAudioProbe .*\[safety scan\]') -gt $scans } 7000 20 | Out-Null
        Run $exe @('--unmute') | Out-Null
        $muted = Log-Count $dir 'Muted DsmAudioProbe'
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $answers = 0
        while ($clock.ElapsedMilliseconds -lt 2500) { if ((Tests $dir @('send', 'query', '20')) -eq 'Muting') { $answers += 20 } }
        $stateAfterQueries = Probe-State $dir
        $mutedAfterQueries = Log-Count $dir 'Muted DsmAudioProbe'
        $ms = Wait-Until { (Log-Count $dir 'Muted DsmAudioProbe') -gt $muted } 7000 20
        $line = Log-Lines $dir | Where-Object { $_ -match 'Muted DsmAudioProbe' } | Select-Object -Skip $muted -First 1
        $disturbed = @(Log-Lines $dir | Select-Object -Skip $from | Where-Object { $_ -match 'Muted DsmAudioProbe .*\[session event' }).Count -gt 0
        if (-not $disturbed) { break }
    }
    $tries = [Math]::Min($try, 3)
    $said = if ($disturbed) { "not checked: an app that opened audio moved the passes in all $tries tries; last: $line" } else { "try $tries of 3: $answers queries answered in 2.5 s, probe still $stateAfterQueries; then: $line" }
    Check 'queries do not start a pass' (-not $disturbed -and $stateAfterQueries -eq 'NOT muted' -and $mutedAfterQueries -eq $muted -and $line -match '\[safety scan\]') $said

    $out = Run $exe @('--pause')
    Check '--pause unmutes the probe, says the watcher mutes nothing until --resume, and that --status shows the picked devices' ((First-Line $out) -match '^Paused\. The watcher mutes nothing until --resume.* --status shows what is muted on the picked devices\.$' -and (Probe-State $dir) -eq 'NOT muted') (First-Line $out)
    Check '--status says paused, and that the watcher mutes nothing' ((First-Line (Run $exe @('--status'))) -match 'running, paused: mutes nothing until --resume') (First-Line (Run $exe @('--status')))
    $ms = Wait-Until { (Log-Count $dir 'Tray icon shown \(paused\)') -gt 0 } 3000
    Check 'the tray icon is added while paused' ($ms -ge 0 -and (Tray-Entry $exe)) ("log: " + (Log-Lines $dir | Where-Object { $_ -match 'Tray icon' } | Select-Object -Last 1) + "; Windows lists the icon: " + (Tray-Entry $exe))
    # The paused watcher has unmuted the probe's session, so once that has settled, 2 s after the unmute, it leaves
    # a mute set on it later alone.
    Start-Sleep -Milliseconds 2500
    $out = Run $exe @('--once')
    Start-Sleep -Milliseconds 6000
    $state = Probe-State $dir
    Check '--once during a pause warns that the paused watcher may unmute, and its mute stands past a safety scan' ((First-Line $out) -match '^Warning: the watcher is paused and may unmute Discord again\. Use --resume first\.' -and $out -match 'muted just now' -and $state -eq 'muted') ((First-Line $out) + "; probe $state 6 s later")
    $out = Run $exe @('--pause')
    $state = Probe-State $dir
    Check '--pause again while paused unmutes what --once muted, and is still one pause' ((First-Line $out) -match '^Paused\.' -and $state -eq 'NOT muted' -and (Log-Count $dir '  Paused\.') -eq 1) ((First-Line $out) + "; probe $state; 'Paused.' lines in the log: $(Log-Count $dir '  Paused\.')")
    $out = Run $exe @('--once', '--device', 'Made Up Headset')
    Check '--once during a pause on a device that settings.txt does not pick does not warn about the paused watcher' ($out -notmatch 'Warning' -and $out -match '(?m)^Made Up Headset\s+\(not connected\)') (First-Line $out)

    $out = Run $exe @('--resume')
    $state = Probe-State $dir
    $ms = Wait-Until { (Log-Count $dir 'Tray icon removed') -gt 0 } 3000
    Check '--resume mutes again and removes the icon' ((First-Line $out) -match '^Muting' -and $state -eq 'muted' -and $ms -ge 0) ((First-Line $out) + ' / ' + (Log-Lines $dir | Select-Object -Last 1))
    Run $exe @('--resume') | Out-Null
    Check '--resume twice is one resume' ((Log-Count $dir '  Resumed\.') -eq 1)

    $out = Tests $dir @('app', 'remove', 'DsmAudioProbe')
    Check 'removing the app unmutes it once' ($out -match 'Unpicked' -and $out -match 'unmuted DsmAudioProbe' -and (Probe-State $dir) -eq 'NOT muted') ($out -replace "`r?`n", ' / ')
    $out = Tests $dir @('app', 'add', 'DsmAudioProbe.exe')
    $ms = Wait-Until { (Probe-State $dir) -eq 'muted' } 3000
    Check 'adding the app back mutes it again' ($out -match '^Picked' -and $ms -ge 0) "$out, muted after $ms ms"

    Tests $dir @('suspend', "$($watcher.Id)") | Out-Null
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $status = First-Line (Run $exe @('--status'))
    Check 'a hung watcher reads as not responding' ($status -match 'not responding' -and (Tests $dir @('send', 'query')) -eq 'NotResponding') "$status (answered in $($clock.ElapsedMilliseconds) ms)"
    $out = Tests $dir @('recover', 'WatcherHung')
    $fresh = Watcher-Pid $dir
    Check 'Try again on a hung watcher ends it and starts a new one' ($out -eq 'Muting' -and $fresh -ne 0 -and $fresh -ne $watcher.Id -and (Gone $watcher.Id)) "answer $out, old pid $($watcher.Id) gone: $(Gone $watcher.Id), new pid $fresh"

    $out = Run $exe @('--stop')
    $gone = Wait-Until { Gone $fresh } 4000
    $status = First-Line (Run $exe @('--status'))
    Check '--stop ends the watcher' ((First-Line $out) -match '^Stopped the watcher' -and $gone -ge 0 -and $status -match 'not running' -and (Log-Lines $dir)[-1] -match 'Watcher stopped') ((First-Line $out) + ' / ' + $status + ' / ' + (Log-Lines $dir)[-1])
    Check 'with no watcher the answer is not running' ((Tests $dir @('send', 'query')) -eq 'NotRunning' -and (First-Line (Run $exe @('--stop'))) -match 'was not running') (First-Line (Run $exe @('--stop')))
    Check '--pause without a watcher says so' ((First-Line (Run $exe @('--pause'))) -match 'not running')

    $clock = [Diagnostics.Stopwatch]::StartNew()
    $out = Tests $dir @('recover', 'WatcherStopped')
    Check 'Try again on a stopped watcher starts it, and the command still returns' ($out -eq 'Muting' -and (Watcher-Pid $dir) -ne 0) "answer $out after $($clock.ElapsedMilliseconds) ms"
    Run $exe @('--stop') | Out-Null
    return $dir
}

function Scenario-Tray([string]$device) {
    Write-Host "`n== Tray: queries and the failing mode, on a watcher whose passes are logged =="
    $dir = New-Copy 'tray' @("device = $device", 'app = DsmAudioProbe')
    $exe = Join-Path $dir 'DiscordStreamMute.exe'
    $flag = Join-Path $dir 'fail-passes'

    $watcher = Start-Watcher $dir 'DsmCoreTests.exe' 'watch'
    Wait-Until { (Log-Count $dir 'Pass \[safety scan\]') -gt 0 } 9000 20 | Out-Null
    $passes = Log-Count $dir 'Pass \['
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $answer = Tests $dir @('send', 'query', '2000')
    Check 'no pass runs on a query' ((Log-Count $dir 'Pass \[') -eq $passes -and $answer -eq 'Muting') "2000 queries in $($clock.ElapsedMilliseconds) ms, passes before and after: $passes and $(Log-Count $dir 'Pass \[')"

    New-Item -ItemType File -Path $flag | Out-Null
    $ms = Wait-Until { (Log-Count $dir 'Tray icon shown \(not working\)') -gt 0 } 20000
    Check 'failed passes over about ten seconds turn it to not working, with the icon' ($ms -ge 0 -and (Tests $dir @('send', 'query')) -eq 'Failing') ((Log-Lines $dir | Where-Object { $_ -match 'Not working|Tray icon shown' } | Select-Object -Last 2) -join ' / ')
    Check '--status says not working' ((First-Line (Run $exe @('--status'))) -match 'not working') (First-Line (Run $exe @('--status')))

    Remove-Item -LiteralPath $flag
    $answer = Tests $dir @('recover', 'Audio')
    $removed = Wait-Until { (Log-Count $dir 'Tray icon removed') -gt 0 } 2000
    Check 'Try again on failing audio scans at once, and the icon goes' ($answer -eq 'Muting' -and $removed -ge 0) "answer $answer; $((Log-Lines $dir | Where-Object { $_ -match 'Pass \[asked\]|Muting works|Tray icon removed' } | Select-Object -Last 3) -join ' / ')"

    Tests $dir @('send', 'pause') | Out-Null
    $paused = Probe-State $dir
    Tests $dir @('send', 'quit') | Out-Null
    $exited = $watcher.WaitForExit(4000)
    $tail = (Log-Lines $dir | Select-Object -Last 2) -join ' / '
    $watcher = Start-Watcher $dir
    $ms = Wait-Until { (Probe-State $dir) -eq 'muted' } 4000
    Check 'a pause ends with the watcher: quit takes the icon along, and the next start is muting' ($paused -eq 'NOT muted' -and $exited -and $tail -match 'Tray icon removed.*Watcher stopped' -and $ms -ge 0 -and (Tests $dir @('send', 'query')) -eq 'Muting') "paused: probe $paused; $tail; restarted: muted after $ms ms"
    Run $exe @('--stop') | Out-Null
}

# Everything that cannot be checked without showing something: the tray menu is a real popup, a click on the
# icon opens the window, and a watcher that is ended by force while paused leaves its icon behind until the
# mouse passes over it.
function Scenario-OnScreen([string]$device) {
    Write-Host "`n== On screen: the tray menu, a click on the icon, a watcher killed while paused =="
    $dir = New-Copy 'onscreen' @("device = $device", 'app = DsmAudioProbe')
    $exe = Join-Path $dir 'DiscordStreamMute.exe'
    $flag = Join-Path $dir 'fail-passes'
    $watcher = Start-Watcher $dir 'DsmCoreTests.exe' 'watch'

    New-Item -ItemType File -Path $flag | Out-Null
    Wait-Until { (Tests $dir @('send', 'query')) -eq 'Failing' } 20000 200 | Out-Null
    Tests $dir @('tray', 'menu', '300', '300') | Out-Null
    $ms = Wait-Until { Menu-Open $watcher.Id } 3000
    Menu-Shot $watcher.Id (Join-Path $root 'menu-not-working.png') | Out-Null
    $before = Log-Count $dir 'Pass \['
    Start-Sleep -Seconds 11
    $during = @(Log-Lines $dir | Where-Object { $_ -match 'Pass \[' } | Select-Object -Skip $before)
    Check 'passes keep running while the menu is open' ($ms -ge 0 -and (Menu-Open $watcher.Id) -and $during.Count -ge 2) "$($during.Count) passes in 11 s with the menu open: $(($during | ForEach-Object { $_.Substring(11, 12) }) -join ', ')"
    Check 'the watcher answers while the menu is open' ((Tests $dir @('send', 'query')) -eq 'Failing')

    Remove-Item -LiteralPath $flag
    $ms = Wait-Until { (Log-Count $dir 'Muting works again') -gt 0 } 8000
    $closed = Wait-Until { -not (Menu-Open $watcher.Id) } 2000
    $removed = Wait-Until { (Log-Count $dir 'Tray icon removed') -gt 0 } 2000
    Check 'one good pass under the open menu ends not working, closes the menu and removes the icon' ($ms -ge 0 -and $closed -ge 0 -and $removed -ge 0 -and (Tests $dir @('send', 'query')) -eq 'Muting') ((Log-Lines $dir | Select-Object -Last 2) -join ' / ')

    Tests $dir @('send', 'pause') | Out-Null
    Tests $dir @('tray', 'menu', '300', '300') | Out-Null
    Wait-Until { Menu-Open $watcher.Id } 3000 | Out-Null
    Menu-Shot $watcher.Id (Join-Path $root 'menu-paused.png') | Out-Null
    $answer = Tests $dir @('send', 'resume')
    $state = Probe-State $dir
    $closed = Wait-Until { -not (Menu-Open $watcher.Id) } 2000
    Check 'a resume from elsewhere works under the open menu and closes it' ($answer -eq 'Muting' -and $state -eq 'muted' -and $closed -ge 0) "answer $answer, probe $state, menu closed after $closed ms"

    Tests $dir @('send', 'pause') | Out-Null
    Tests $dir @('tray', 'menu', '300', '300') | Out-Null
    Wait-Until { Menu-Open $watcher.Id } 3000 | Out-Null
    $resumed = Log-Count $dir '  Resumed\.'
    # Down, Down, Enter: past the status line to "Resume muting".
    Tests $dir @('key', '28', '28', '0D') | Out-Null
    $ms = Wait-Until { (Log-Count $dir '  Resumed\.') -gt $resumed } 3000
    Check 'Resume muting in the menu resumes' ($ms -ge 0 -and (Probe-State $dir) -eq 'muted')

    Tests $dir @('send', 'pause') | Out-Null
    Tests $dir @('tray', 'menu', '300', '300') | Out-Null
    Wait-Until { Menu-Open $watcher.Id } 3000 | Out-Null
    # Down four times, Enter: "Quit".
    Tests $dir @('key', '28', '28', '28', '28', '0D') | Out-Null
    $exited = $watcher.WaitForExit(4000)
    Check 'Quit in the menu removes the icon and ends the watcher' ($exited -and (Log-Lines $dir)[-1] -match 'Watcher stopped' -and (Log-Lines $dir)[-2] -match 'Tray icon removed') ((Log-Lines $dir | Select-Object -Last 2) -join ' / ')

    $watcher = Start-Watcher $dir
    Wait-Until { (Tests $dir @('send', 'query')) -eq 'Muting' } 4000 | Out-Null
    Tests $dir @('send', 'pause') | Out-Null
    Tests $dir @('tray', 'click') | Out-Null
    $ms = Wait-Until { @(Get-Process | Where-Object { $_.Path -eq $exe -and $_.Id -ne $watcher.Id }).Count -gt 0 } 4000 20
    Check 'a click on the icon starts this copy with --window' ($ms -ge 0)
    foreach ($window in @(Get-Process | Where-Object { $_.Path -eq $exe -and $_.Id -ne $watcher.Id })) {
        Wait-Until { $window.Refresh(); $window.MainWindowHandle -ne [IntPtr]::Zero } 3000 | Out-Null
        if (-not ($window.CloseMainWindow() -and $window.WaitForExit(3000))) { $window.Kill(); $window.WaitForExit(3000) | Out-Null }
    }

    $paused = Probe-State $dir
    $watcher.Kill(); $watcher.WaitForExit(3000) | Out-Null
    $watcher = Start-Watcher $dir
    $ms = Wait-Until { (Probe-State $dir) -eq 'muted' } 4000
    Check 'a watcher killed while paused: the next start is muting' ($paused -eq 'NOT muted' -and $ms -ge 0 -and (Tests $dir @('send', 'query')) -eq 'Muting') "paused: probe $paused; killed; restarted: muted after $ms ms"
    Run $exe @('--stop') | Out-Null
}

function Scenario-Setup([string]$device, [string]$observer) {
    Write-Host "`n== Setup: install, upgrade, re-install and uninstall in sandbox folders =="
    $tests = Join-Path $bin 'DsmCoreTests.exe'
    $observerExe = Join-Path $observer 'DiscordStreamMute.exe'

    $fresh = Join-Path $root 'install-fresh'
    $out = Run $tests @('install', $fresh, $exePath)
    $state = Run $tests @('state', $fresh)
    Write-Host ($state -replace '(?m)^', '        ')
    Check 'a fresh install picks nothing, adds both shortcuts and starts the watcher' ($out -match 'installed and running' -and $out -match 'No devices picked' -and $state -match 'Watcher:\s+Muting' -and $state -match 'Startup\\Discord Stream Mute\.\w+\.lnk\s+arguments "--watch"' -and $state -match 'Programs\\Discord Stream Mute\.\w+\.lnk\s+arguments ""' -and $state -match 'settings.txt: app = Discord' -and $state -notmatch 'settings.txt: device' -and $state -match 'Start with Windows: on') (First-Line $out)

    $before = [int]([regex]::Match($state, 'pid (\d+)').Groups[1].Value)
    Run $tests @('login', $fresh, 'off') | Out-Null
    Run $tests @('install', $fresh, $exePath) | Out-Null
    $state = Run $tests @('state', $fresh)
    $after = [int]([regex]::Match($state, 'pid (\d+)').Groups[1].Value)
    Check 're-installing restarts the watcher and keeps Start with Windows off' ($after -ne $before -and (Gone $before) -and $state -match 'Other copies: 1' -and $state -match 'Start with Windows: off' -and $state -notmatch 'Startup\\Discord Stream Mute') "watcher pid $before then $after; $(($state -split "`r?`n" | Where-Object { $_ -match 'Start with' }))"
    $flagged = Run $tests @('login', $fresh, 'on'); $flagged += ' / ' + (Run $tests @('login', $fresh, 'flag-off')); $flagged += ' / ' + (Run $tests @('login', $fresh, 'on'))
    Check 'the Start with Windows flag that Task Manager writes is read and cleared' ($flagged -eq 'Start with Windows: on / Start with Windows: off / Start with Windows: on') $flagged
    $out = Run $tests @('uninstall', $fresh)
    Check 'uninstall leaves nothing behind' (-not (Test-Path (Join-Path $fresh 'Installed')) -and @(Get-ChildItem (Join-Path $fresh 'Startup'), (Join-Path $fresh 'Programs')).Count -eq 0 -and (Gone $after)) (First-Line $out)

    # Version 1.1 with no arguments means Discord on its three built-in devices. The copy installed here is the
    # stand-in watcher, which answers and cannot mute, and the sandbox is removed by hand, never uninstalled.
    $plain = Join-Path $root 'upgrade-plain'
    New-Item -ItemType Directory -Path (Join-Path $plain 'Installed') | Out-Null
    Copy-Item -LiteralPath $tests -Destination (Join-Path $plain 'Installed\DiscordStreamMute.exe')
    Run $tests @('shortcut', $plain, '--watch', $legacyDescription) | Out-Null
    $old = Start-Watcher (Join-Path $plain 'Installed') 'DiscordStreamMute.exe' '--watch legacy'
    Start-Sleep -Milliseconds 500
    $out = Run $tests @('install', $plain, $tests)
    $state = Run $tests @('state', $plain)
    Write-Host ($state -replace '(?m)^', '        ')
    $devices = @($state -split "`r?`n" | Where-Object { $_ -match 'settings.txt: device' })
    Check 'an upgrade from 1.1 keeps its three devices, ends its watcher by exe path and rewrites the login entry' ((Gone $old.Id) -and $devices.Count -eq 3 -and $state -match 'device = Headphones \(Arctis Nova Pro Wireless\)' -and $state -match 'settings.txt: app = Discord' -and $state -match 'Startup\\.*arguments "--watch", description "Keeps Discord muted on the playback devices you pick"' -and $state -match 'Programs\\Discord Stream Mute' -and $state -match 'Watcher:\s+Muting') "1.1 stand-in pid $($old.Id) gone: $(Gone $old.Id)"
    Remove-Item -LiteralPath (Join-Path $plain 'Installed\settings.txt')
    Get-Process | Where-Object { $_.Path -like "$plain\*" } | Stop-Process -Force

    $custom = Join-Path $root 'upgrade-custom'
    New-Item -ItemType Directory -Path (Join-Path $custom 'Installed') | Out-Null
    Copy-Item -LiteralPath $tests -Destination (Join-Path $custom 'Installed\DiscordStreamMute.exe')
    $numbered = $device -replace '\((?=[^()]*\)$)', '(2- '
    Run $tests @('shortcut', $custom, "--watch --device '$numbered' --app DsmAudioProbe", $legacyDescription) | Out-Null
    $old = Start-Watcher (Join-Path $custom 'Installed') 'DiscordStreamMute.exe' '--watch legacy'
    Start-Sleep -Milliseconds 500
    Run $observerExe @('--unmute') | Out-Null
    $out = Run $tests @('install', $custom, $exePath)
    $state = Run $tests @('state', $custom)
    $ms = Wait-Until { (Probe-State $observer) -eq 'muted' } 3000
    Check 'an upgrade from 1.1 with --device and --app in its login entry moves them into settings.txt' ((Gone $old.Id) -and $state -match [regex]::Escape("settings.txt: device = $device") -and $state -match 'settings.txt: app = DsmAudioProbe' -and $state -notmatch 'app = Discord' -and $ms -ge 0) "login entry had --device `"$numbered`"; probe muted by the installed copy after $ms ms"
    $out = Run $tests @('uninstall', $custom)
    Check 'uninstall unmutes the picks where they play, says what may stay muted, and removes the copy' ($out -match 'Unmuted DsmAudioProbe' -and $out -match 'Where Discord was not playing on a picked device, it may stay muted' -and (Probe-State $observer) -eq 'NOT muted' -and -not (Test-Path (Join-Path $custom 'Installed'))) ($out -replace "`r?`n", ' / ')

    # A watcher keeps muting its last picks when settings.txt is deleted. Uninstall must not fall back on
    # devices nobody picked: the watcher is asked to unmute what it muted.
    $other = Start-Probe 'DsmOtherProbe'
    Wait-Until { (Probe-State $observer 'DsmOtherProbe') } 3000 | Out-Null
    $lost = Join-Path $root 'uninstall-lost-settings'
    Run $tests @('install', $lost, $exePath, '--device', $device, '--app', 'DsmAudioProbe') | Out-Null
    Wait-Until { (Probe-State $observer) -eq 'muted' } 3000 | Out-Null
    Run $observerExe @('--once', '--app', 'DsmOtherProbe') | Out-Null
    Remove-Item -LiteralPath (Join-Path $lost 'Installed\settings.txt')
    Start-Sleep -Milliseconds 1500
    $held = Probe-State $observer
    $out = Run $tests @('uninstall', $lost)
    Check 'uninstall with settings.txt deleted has the watcher unmute what it was muting, and nothing else' ($held -eq 'muted' -and $out -match 'the watcher unmuted Discord where it plays on the devices it was muting' -and (Probe-State $observer) -eq 'NOT muted' -and (Probe-State $observer 'DsmOtherProbe') -eq 'muted') ($out -replace "`r?`n", ' / ')

    # The same with the watcher paused already, and a mute set during the pause, which the paused watcher leaves alone.
    $pausedRoot = Join-Path $root 'uninstall-lost-settings-paused'
    Run $tests @('install', $pausedRoot, $exePath, '--device', $device, '--app', 'DsmAudioProbe') | Out-Null
    $pausedExe = Join-Path $pausedRoot 'Installed\DiscordStreamMute.exe'
    Wait-Until { (Probe-State $observer) -eq 'muted' } 3000 | Out-Null
    $paused = First-Line (Run $pausedExe @('--pause'))
    # Past the 2 s in which the watcher unmutes again a session it has just unmuted.
    Start-Sleep -Milliseconds 2500
    $once = Run $pausedExe @('--once')
    Remove-Item -LiteralPath (Join-Path $pausedRoot 'Installed\settings.txt')
    Start-Sleep -Milliseconds 1500
    $held = Probe-State $observer
    $out = Run $tests @('uninstall', $pausedRoot)
    $after = Probe-State $observer
    Check 'uninstall with settings.txt deleted and the watcher paused also ends a mute set during the pause' ($paused -match '^Paused\.' -and $once -match 'muted just now' -and $held -eq 'muted' -and $out -match 'the watcher unmuted Discord where it plays on the devices it was muting' -and $after -eq 'NOT muted') ("$paused / --once: $(First-Line $once); probe $held before the uninstall, $after after: " + ($out -replace "`r?`n", ' / '))

    $dead = Join-Path $root 'uninstall-lost-settings-no-watcher'
    Run $tests @('install', $dead, $exePath, '--device', $device, '--app', 'DsmAudioProbe') | Out-Null
    Wait-Until { (Probe-State $observer) -eq 'muted' } 3000 | Out-Null
    Run (Join-Path $dead 'Installed\DiscordStreamMute.exe') @('--stop') | Out-Null
    Remove-Item -LiteralPath (Join-Path $dead 'Installed\settings.txt')
    $out = Run $tests @('uninstall', $dead)
    Check 'with no watcher either, uninstall says it could not unmute' ($out -match 'Could not unmute \(settings.txt is missing\)' -and (Probe-State $observer 'DsmOtherProbe') -eq 'muted') ($out -replace "`r?`n", ' / ')
    Run $observerExe @('--unmute') | Out-Null
    Run $observerExe @('--unmute', '--app', 'DsmOtherProbe') | Out-Null
    $other.Kill()

    foreach ($sandbox in $fresh, $plain, $custom, $lost, $pausedRoot, $dead) { Run $tests @('cleanup', $sandbox) | Out-Null }
}

function Scenario-Locks([string[]]$connected) {
    Write-Host "`n== Locks: a stuck watcher delays one unmute and no other command =="
    $dir = New-Copy 'locks' (@($connected | ForEach-Object { "device = $_" }) + 'device = Made Up Headset' + 'app = DsmAudioProbe')
    $exe = Join-Path $dir 'DiscordStreamMute.exe'
    $holder = Start-HoldPass $dir 40000

    $commands = @($connected | ForEach-Object { "--remove-device `"$_`"" }) + '--add-device "Another Made Up Headset"' + '--remove-device "Made Up Headset"'
    $jobs = @()
    foreach ($command in $commands) {
        $out = Join-Path $dir ("out-" + $jobs.Count + ".txt")
        $process = Start-Process -FilePath $exe -ArgumentList $command -RedirectStandardOutput $out -WindowStyle Hidden -PassThru
        # Without a handle taken now, PowerShell cannot read the exit code later.
        $null = $process.Handle
        $jobs += [pscustomobject]@{ Name = $command; Out = $out; Process = $process }
        Start-Sleep -Milliseconds 200
    }
    $rows = foreach ($job in $jobs) {
        $job.Process.WaitForExit(60000) | Out-Null
        [pscustomobject]@{ Command = $job.Name; Ms = [int]($job.Process.ExitTime - $job.Process.StartTime).TotalMilliseconds; Exit = $job.Process.ExitCode; Says = (([IO.File]::ReadAllText($job.Out)).Trim() -split "`r?`n" | Select-Object -First 2) -join ' / ' }
    }
    $rows | ForEach-Object { Write-Host ("        {0,6} ms  exit {1}  {2}  ->  {3}" -f $_.Ms, $_.Exit, $_.Command, $_.Says) }
    $removes = @($rows | Select-Object -First $connected.Count)
    $add = $rows[$connected.Count]
    $unplugged = $rows[$connected.Count + 1]
    Check 'every unpick of a connected device waits its own 15 s, not the ones before it' (@($removes | Where-Object { $_.Exit -eq 0 -and $_.Ms -gt 14000 -and $_.Ms -lt 18000 }).Count -eq $connected.Count) (($removes | ForEach-Object { "$($_.Ms) ms" }) -join ', ')
    Check 'a pick behind them is saved at once' ($add.Exit -eq 0 -and $add.Ms -lt 3000 -and $add.Says -match '^Picked') "$($add.Ms) ms, exit $($add.Exit)"
    Check 'an unpick with nothing to unmute does not wait or warn' ($unplugged.Exit -eq 0 -and $unplugged.Ms -lt 3000 -and $unplugged.Says -match 'nothing to unmute' -and ([IO.File]::ReadAllText($jobs[-1].Out)) -notmatch 'Warning') "$($unplugged.Ms) ms: $($unplugged.Says)"
    $saved = ([IO.File]::ReadAllLines((Join-Path $dir 'settings.txt')) | Where-Object { $_ -match '^(device|app) =' }) -join ' / '
    Check 'no change was lost' ($saved -eq 'device = Another Made Up Headset / app = DsmAudioProbe') $saved
    if (-not $holder.HasExited) { $holder.Kill() }
}

# What the review of the core found, kept as checks. Each one failed on the build before its fix.
function Scenario-Edges([string]$device) {
    Write-Host "`n== Edges: a burst of failed passes, a pause that cannot unmute, the log, the tray icon's memory =="
    $name = 'DsmEdge' + [Guid]::NewGuid().ToString('N').Substring(0, 6)
    $first = Start-Probe $name
    $dir = New-Copy 'edges' @("device = $device", "app = $name")
    $exe = Join-Path $dir 'DiscordStreamMute.exe'
    $flag = Join-Path $dir 'fail-passes'
    $watcher = Start-Watcher $dir 'DsmCoreTests.exe' 'watch'
    Wait-Until { (Log-Count $dir 'Pass \[safety scan\]') -gt 0 } 9000 20 | Out-Null
    Start-Sleep -Milliseconds 1500

    # A session that opens while passes fail: the pass for it and its two follow-ups fail within a second.
    New-Item -ItemType File -Path $flag | Out-Null
    $sessionsBefore = @(Sessions-On $dir $device)
    $before = (Log-Lines $dir).Count
    $second = Start-Probe $name
    Start-Sleep -Milliseconds 2000
    $sessionsAfter = @(Sessions-On $dir $device)
    $ms = Wait-Until { (Log-Count $dir 'Not working: ') -gt 0 } 25000 20
    $since = @(Log-Lines $dir | Select-Object -Skip $before)
    $passes = @($since | Where-Object { $_ -match 'Pass \[' })
    $notWorking = $since | Where-Object { $_ -match 'Not working: ' } | Select-Object -First 1
    # From the pass for the probe's session: one an app's session event started before it is not one of its burst.
    # Windows may tell of the probe's session twice, a few milliseconds apart. Another app's session that opened on
    # the device in the burst adds passes of its own, and then this proves nothing.
    $events = @($passes | Where-Object { $_ -match 'Pass \[session event\]' -and (Log-Time $_) -ge $second.StartTime })
    $start = if ($events) { Log-Time $events[0] } else { $null }
    $burst = if ($start) { @($passes | Where-Object { $at = ((Log-Time $_) - $start).TotalMilliseconds; $at -ge 0 -and $at -lt 1500 }).Count } else { 0 }
    $others = New-Object System.Collections.Generic.List[int]
    foreach ($id in $sessionsAfter) { if ($id -ne $second.Id) { $others.Add($id) } }
    foreach ($id in $sessionsBefore) { $others.Remove($id) | Out-Null }
    $took = if ($notWorking -and $start) { [int]((Log-Time $notWorking) - $start).TotalMilliseconds } else { -1 }
    $said = if (-not $start) { "not checked: no pass for a session event after the probe started; $($passes.Count) passes" }
        elseif ($others.Count -gt 0) { "not checked: another app opened audio on the device in the burst, pid $($others -join ', pid ')" }
        else { "$burst failed passes in the 1.5 s from the probe's session event; not working $took ms after it: $notWorking" }
    Check 'three failed passes within a second do not make it not working: that takes about 9 s of failing' ($start -and $others.Count -eq 0 -and $burst -ge 3 -and $took -ge 9000 -and $took -lt 17000) $said

    $answer = Tests $dir @('send', 'pause')
    $said = First-Line (Run $exe @('--pause'))
    $logged = Log-Lines $dir | Where-Object { $_ -match 'Not paused' } | Select-Object -Last 1
    Check 'a pause that cannot unmute is not a pause, and says that the watcher is not working, not that muting goes on' ($answer -eq 'Failing' -and $said -match '^Not paused: the pause did not go through, and the watcher is not working\.' -and (Log-Count $dir 'Not paused: ') -eq 2 -and $logged -match 'still not working' -and $logged -notmatch 'Muting goes on') "answer $answer; --pause says: $said; log: $logged"
    Remove-Item -LiteralPath $flag
    $answer = Tests $dir @('send', 'pause')
    Check 'asking again pauses once the unmute works' ($answer -eq 'Paused' -and (Probe-State $dir $name) -eq 'NOT muted') "answer $answer, probe $(Probe-State $dir $name)"

    # A reload of the icon on every setting change used to pile up, back when a paused watcher ran no passes and
    # so collected nothing. Setting changes start no pass, so they still arrive between collections.
    $watcher.Refresh(); $privateBefore = $watcher.PrivateMemorySize64
    Tests $dir @('setting-change', '600') | Out-Null
    $watcher.Refresh(); $grew = [Math]::Round(($watcher.PrivateMemorySize64 - $privateBefore) / 1MB, 2)
    Check 'setting changes while paused do not grow the watcher' ($grew -lt 1) "private memory grew $grew MB over 600 WM_SETTINGCHANGE"
    Tests $dir @('send', 'resume') | Out-Null

    # A program that reads the log the plain way refuses writers while it holds the file. This one holds it
    # half of the time, 30 ms at a stretch.
    $log = Join-Path $dir 'DiscordStreamMute.log'
    $reader = Start-Process -FilePath powershell.exe -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile', '-Command', "while (`$true) { try { `$held = [IO.File]::Open('$log', 'Open', 'Read', 'Read'); Start-Sleep -Milliseconds 30; `$held.Close() } catch { }; Start-Sleep -Milliseconds 30 }"
    try {
        Start-Sleep -Milliseconds 1500
        $paused = Log-Count $dir '  Paused\.'; $resumed = Log-Count $dir '  Resumed\.'
        for ($i = 0; $i -lt 8; $i++) { Tests $dir @('send', 'pause') | Out-Null; Tests $dir @('send', 'resume') | Out-Null }
        Start-Sleep -Milliseconds 400
        $paused = (Log-Count $dir '  Paused\.') - $paused; $resumed = (Log-Count $dir '  Resumed\.') - $resumed
    }
    finally { if (-not $reader.HasExited) { $reader.Kill() } }
    Check 'no log line is lost while another program keeps reading the log' ($paused -eq 8 -and $resumed -eq 8) "8 pauses and 8 resumes while a reader held the log half of the time: $paused 'Paused.' and $resumed 'Resumed.' lines"
    Tests $dir @('send', 'quit') | Out-Null
    $watcher.WaitForExit(4000) | Out-Null
    $first.Kill(); $second.Kill()

    Write-Host "`n== Edges: two copies' watchers on one device =="
    # A second copy, such as a build tried from the repo, runs a watcher of its own. Once that copy unpicks the
    # device it kept muted, or pauses, it unmutes there, while the first copy keeps muting there. If it unmuted
    # on every pass, the two would take turns for as long as both run, and Discord would be heard most of the time.
    foreach ($act in 'unpick', 'pause') {
        $fight = 'DsmFight' + [Guid]::NewGuid().ToString('N').Substring(0, 6)
        $probe = Start-Probe $fight
        $x = New-Copy "fight-$act-x" @("device = $device", "app = $fight")
        $y = New-Copy "fight-$act-y" @("device = $device", "app = $fight")
        Wait-Until { (Probe-State $x $fight) } 3000 | Out-Null
        $xWatcher = Start-Watcher $x
        $yWatcher = Start-Watcher $y 'DsmCoreTests.exe' 'watch'
        $ready = Wait-Until { (Log-Count $y 'Pass \[startup\]') -gt 0 -and (Log-Count $x 'Watcher started') -gt 0 -and (Probe-State $x $fight) -eq 'muted' } 5000
        Start-Sleep -Milliseconds 500
        $xFrom = (Log-Lines $x).Count; $yFrom = (Log-Lines $y).Count
        $said = if ($act -eq 'unpick') { Run (Join-Path $y 'DiscordStreamMute.exe') @('--remove-device', $device) } else { Run (Join-Path $y 'DiscordStreamMute.exe') @('--pause') }
        $states = Tests $y @('mute-states', $fight, '20000')
        $xMuted = @(Log-Lines $x | Select-Object -Skip $xFrom | Where-Object { $_ -match "Muted $fight" }).Count
        $yUnmuted = @(Log-Lines $y | Select-Object -Skip $yFrom | Where-Object { $_ -match "Unmuted $fight" }).Count
        $settled = $states -match '^(\d+) turns to not muted, (\d+) of (\d+) readings not muted, the last at (-?\d+) ms: [Mn-]*M$' -and [int]$Matches[1] -le 2 -and [int]$Matches[4] -lt 12000
        Check "after the second copy's $act, the two watchers do not take turns on the device: the first copy's mute holds" ($ready -ge 0 -and $settled) ("ready after $ready ms; the second copy said: $(First-Line $said)`n        over 20 s after it: $states`n        first copy's Muted lines: $xMuted, second copy's Unmuted lines: $yUnmuted")
        Run (Join-Path $x 'DiscordStreamMute.exe') @('--stop') | Out-Null
        Tests $y @('send', 'quit') | Out-Null
        $xWatcher.WaitForExit(4000) | Out-Null; $yWatcher.WaitForExit(4000) | Out-Null
        $probe.Kill()
    }

    Write-Host "`n== Edges: two sessions of the app that open together where Windows keeps a mute =="
    # Windows keeps a mute for each exe and device and starts the exe's next session there muted. When two
    # sessions open together, it mutes one of them again right after the watcher's unmute. On a device the
    # watcher unmutes on, let go or picked during a pause, both must end not muted. Each run first leaves a kept
    # mute: another copy's --once mutes a session of the exe, which then ends.
    foreach ($act in 'unpick', 'pause') {
        $pair = 'DsmPair' + [Guid]::NewGuid().ToString('N').Substring(0, 6)
        $pairFile = New-ProbeFile $pair
        $w = New-Copy "pair-$act-w" @("device = $device", "app = $pair")
        $h = New-Copy "pair-$act-h" @("device = $device", "app = $pair")
        $wWatcher = Start-Watcher $w 'DsmCoreTests.exe' 'watch'
        Wait-Until { (Log-Count $w 'Pass \[startup\]') -gt 0 } 5000 | Out-Null
        $probe = Start-Probe $pair $pairFile
        $ready = Wait-Until { (Probe-State $w $pair) -eq 'muted' } 4000
        $said = if ($act -eq 'pause') { Run (Join-Path $w 'DiscordStreamMute.exe') @('--pause') } else { Run (Join-Path $w 'DiscordStreamMute.exe') @('--remove-device', $device) }
        Start-Sleep -Milliseconds 500
        $probe.Kill(); $probe.WaitForExit()
        $runs = 15; $premise = 0; $stuck = 0; $again = 0; $missed = 0
        $notes = @()
        for ($i = 1; $i -le $runs; $i++) {
            $probe = Start-Probe $pair $pairFile
            Wait-Until { (App-States $w $pair).ContainsKey($probe.Id) } 4000 30 | Out-Null
            Start-Sleep -Milliseconds 300
            Run (Join-Path $h 'DiscordStreamMute.exe') @('--once') | Out-Null
            $probe.Kill(); $probe.WaitForExit()
            Start-Sleep -Milliseconds 300
            $from = (Log-Lines $w).Count
            $batch = @((Start-Probe $pair $pairFile), (Start-Probe $pair $pairFile))
            Start-Sleep -Milliseconds 2500
            $states = App-States $w $pair
            $unmutes = @(Log-Lines $w | Select-Object -Skip $from | ForEach-Object { if ($_ -match "Unmuted $pair \(pid (\d+)\)") { [int]$Matches[1] } })
            $held = $true
            $run = foreach ($p in $batch) {
                $times = @($unmutes | Where-Object { $_ -eq $p.Id }).Count
                $state = $states[$p.Id]
                if ($times -eq 0) { $held = $false; if ($state -ne 'NOT muted') { $missed++ } }
                elseif ($state -ne 'NOT muted') { $stuck++ }
                if ($times -ge 2) { $again++ }
                "$($p.Id) unmuted ${times}x, now $state"
            }
            if ($held) { $premise++ }
            $notes += "run ${i}: " + ($run -join ', ')
            foreach ($p in $batch) { $p.Kill(); $p.WaitForExit() }
        }
        # Both opened muted and were unmuted by the watcher in most runs, and Windows muted one again at least once,
        # or nothing here was tested.
        $ok = $ready -ge 0 -and $premise -ge 12 -and $stuck -eq 0 -and $again -ge 1
        Check "after the $act, two sessions that open together where Windows keeps a mute both end not muted" $ok ("the $act said: $(First-Line $said); $premise of $runs runs opened both muted and the watcher unmuted both; $stuck sessions it unmuted still muted 2.5 s after they opened; $again unmuted again after Windows muted them again; $missed never unmuted and muted`n        " + ($notes -join "`n        "))
        Tests $w @('send', 'quit') | Out-Null
        $wWatcher.WaitForExit(4000) | Out-Null
    }

    Write-Host "`n== Edges: removing an app entry =="
    $apps = New-Copy 'edge-apps' @("device = $device", "app = $name", "app = $($name.Substring(0, 9))*")
    $probe = Start-Probe $name
    Wait-Until { (Probe-State $apps $name) } 3000 | Out-Null
    Run (Join-Path $apps 'DiscordStreamMute.exe') @('--once') | Out-Null
    $out = Tests $apps @('app', 'remove', "$($name.Substring(0, 9))*")
    Check 'removing a pattern leaves an app muted that another entry still picks' ($out -match '^Unpicked' -and $out -notmatch 'unmuted' -and (Probe-State $apps $name) -eq 'muted') (($out -replace "`r?`n", ' / ') + "; probe $(Probe-State $apps $name)")
    $out = Tests $apps @('app', 'remove', $name)
    Check 'removing the last entry that picks it unmutes it' ($out -match "unmuted $name" -and (Probe-State $apps $name) -eq 'NOT muted') ($out -replace "`r?`n", ' / ')
    $probe.Kill()

    # A pass that began on the old settings mutes the app after its removal was saved, while the app was not
    # muted yet, as when its session has just opened. The removal waits for that pass and then unmutes.
    $stale = New-Copy 'edge-apps-stale' @("device = $device", "app = $name", 'app = NoSuchApp')
    $probe = Start-Probe $name
    Wait-Until { (Probe-State $stale $name) -eq 'NOT muted' } 3000 | Out-Null
    $pass = Start-StalePass $stale 1500
    $out = Tests $stale @('app', 'remove', $name)
    $pass.WaitForExit(5000) | Out-Null
    $state = Probe-State $stale $name
    Check 'removing an app that is not muted yet waits for a pass on the old settings, then unmutes' ($out -match "unmuted $name" -and $state -eq 'NOT muted') (($out -replace "`r?`n", ' / ') + "; probe $state once the pass is over")
    $probe.Kill()

    # The same pass, and a session of the app that opens only after the removal was saved.
    $late = New-Copy 'edge-apps-late' @("device = $device", "app = $name", 'app = NoSuchApp')
    $lateFile = Join-Path $late 'settings.txt'
    $pass = Start-StalePass $late 3000
    $removal = Start-Process -FilePath (Join-Path $late 'DsmCoreTests.exe') -ArgumentList "app remove $name" -RedirectStandardOutput (Join-Path $late 'removal.txt') -WindowStyle Hidden -PassThru
    $saved = Wait-Until { try { [IO.File]::ReadAllText($lateFile) -notmatch "(?m)^app = $name\s*$" } catch { $false } } 3000 10
    $probe = Start-Probe $name
    $removal.WaitForExit(20000) | Out-Null
    $pass.WaitForExit(5000) | Out-Null
    $out = ([IO.File]::ReadAllText((Join-Path $late 'removal.txt'))).Trim()
    $state = Probe-State $late $name
    Check 'removing an app waits for a pass on the old settings also for a session that opens after the save, then unmutes it' ($saved -ge 0 -and $out -match "unmuted $name" -and $state -eq 'NOT muted') (($out -replace "`r?`n", ' / ') + "; saved $saved ms into the removal, then the probe started; probe $state once the pass is over")
    $probe.Kill()

    # A device's unpick from a terminal and the app's removal from the window both land during one pass that
    # began on the settings before either. That pass mutes the app on the device after both are saved, and
    # whichever of the two unmutes last must still unmute it, in either order of the saves.
    foreach ($first in 'removal', 'unpick') {
        $both = New-Copy "edge-both-$first" @("device = $device", "app = $name", 'app = NoSuchApp')
        $bothFile = Join-Path $both 'settings.txt'
        $probe = Start-Probe $name
        Wait-Until { (Probe-State $both $name) -eq 'NOT muted' } 3000 | Out-Null
        $pass = Start-StalePass $both 3000
        $removal = @{ FilePath = (Join-Path $both 'DsmCoreTests.exe'); ArgumentList = "app remove $name"; RedirectStandardOutput = (Join-Path $both 'removal.txt'); WindowStyle = 'Hidden'; PassThru = $true }
        $unpick = @{ FilePath = (Join-Path $both 'DiscordStreamMute.exe'); ArgumentList = "--remove-device `"$device`""; RedirectStandardOutput = (Join-Path $both 'unpick.txt'); WindowStyle = 'Hidden'; PassThru = $true }
        $earlier, $later = if ($first -eq 'removal') { $removal, $unpick } else { $unpick, $removal }
        $one = Start-Process @earlier
        Wait-Until { try { $text = [IO.File]::ReadAllText($bothFile); ($first -eq 'removal' -and $text -notmatch "(?m)^app = $name\s*$") -or ($first -eq 'unpick' -and $text -notmatch '(?m)^device = ') } catch { $false } } 3000 10 | Out-Null
        $two = Start-Process @later
        $one.WaitForExit(20000) | Out-Null; $two.WaitForExit(20000) | Out-Null; $pass.WaitForExit(5000) | Out-Null
        $state = Probe-State $both $name
        $removalSaid = ([IO.File]::ReadAllText((Join-Path $both 'removal.txt'))).Trim() -replace "`r?`n", ' / '
        $unpickSaid = (([IO.File]::ReadAllText((Join-Path $both 'unpick.txt'))).Trim() -split "`r?`n" | Select-Object -First 3) -join ' / '
        $said = "removal: $removalSaid; unpick: $unpickSaid"
        Check "an app's removal and a device's unpick saved during one pass on the old settings, the $first first, leave the app unmuted" ($state -eq 'NOT muted') "probe $state once the pass is over; $said"
        $probe.Kill()
    }

    $idle = New-Copy 'edge-apps-idle' @('device = Made Up Headset', "app = $name", 'app = NoSuchApp')
    $holder = Start-HoldPass $idle 20000
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $out = Tests $idle @('app', 'remove', 'NoSuchApp')
    Check 'removing an app with nothing to unmute does not wait for a busy watcher' ($out -eq 'Unpicked' -and $clock.ElapsedMilliseconds -lt 3000) "$out after $($clock.ElapsedMilliseconds) ms, with the pass lock held"
    if (-not $holder.HasExited) { $holder.Kill() }

    # The unmute after the save cannot open the pass lock, as when the watcher was started as administrator.
    $denied = New-Copy 'edge-denied' @("device = $device", 'app = DsmAudioProbe')
    $ready = Join-Path $denied 'deny.txt'
    $holder = Start-Process -FilePath (Join-Path $denied 'DsmCoreTests.exe') -ArgumentList 'deny-pass 20000' -RedirectStandardOutput $ready -WindowStyle Hidden -PassThru
    Wait-Output $ready 'denied' 5000 | Out-Null
    $out = Run (Join-Path $denied 'DiscordStreamMute.exe') @('--remove-device', $device)
    $code = $LASTEXITCODE
    if (-not $holder.HasExited) { $holder.Kill() }
    $saved = ([IO.File]::ReadAllLines((Join-Path $denied 'settings.txt')) | Where-Object { $_ -match '^(device|app) =' }) -join ' / '
    Check '--remove-device whose unmute may not open the pass lock is saved, warns and says how to unmute' ($code -eq 0 -and $out -match '(?m)^Unpicked: ' -and $out -match 'Warning: could not unmute \(Access to the path .* is denied\.\), so Discord may still be muted there\.' -and $out -match ([regex]::Escape("To unmute it, while Discord plays there: --unmute --device `"$device`"")) -and $out -notmatch '(?m)^Error:' -and $saved -eq 'app = DsmAudioProbe') ("exit ${code}: " + ($out -replace "`r?`n", ' / ') + "; settings.txt: $saved")

    Write-Host "`n== Edges: an unpick that leaves the device picked =="
    # Nothing is unmuted on a device that stays picked, so the command must not say that no muted session is there:
    # the app stays muted there. It says so for each device the removed entry covered. No watcher runs here.
    $probe = Start-Probe $name
    $stillPicked = "(?m)^    $([regex]::Escape($device)) is still picked, so nothing was unmuted there\s*$"
    $pickedAgain = "(?m)^    $([regex]::Escape($device)) is picked again, so nothing was unmuted there\s*$"
    $pattern = $device.Substring(0, $device.Length - 1) + '?'
    $overlap = New-Copy 'edge-unpick-pattern' @("device = $device", "device = $pattern", "app = $name")
    Wait-Until { (Probe-State $overlap $name) } 3000 | Out-Null
    Run (Join-Path $overlap 'DiscordStreamMute.exe') @('--once') | Out-Null
    $out = Run (Join-Path $overlap 'DiscordStreamMute.exe') @('--remove-device', $pattern)
    $state = Probe-State $overlap $name
    Check '--remove-device of a pattern beside the exact name says the device is still picked, and the app stays muted there' ($out -match "(?m)^Unpicked: $([regex]::Escape($pattern))\s*$" -and $out -match $stillPicked -and $out -notmatch 'no muted session' -and $state -eq 'muted') ((($out -split "`r?`n" | Select-Object -First 3) -join ' / ') + "; probe $state")

    # A wildcard beside the exact name that also covers the other connected devices: those lose their pick.
    $wide = New-Copy 'edge-unpick-wildcard' @("device = $device", 'device = *', "app = $name")
    Run (Join-Path $wide 'DiscordStreamMute.exe') @('--once') | Out-Null
    $out = Run (Join-Path $wide 'DiscordStreamMute.exe') @('--remove-device', '*')
    $state = Probe-State $wide $name
    Check '--remove-device of a wildcard that also covers other devices says which device is still picked, and the app stays muted there' ($out -match '(?m)^Unpicked: \*\s*$' -and $out -match $stillPicked -and $out -match '(?m)^    no muted session on .+ right now\s*$' -and $out -notmatch "no muted session (there|on $([regex]::Escape($device)))" -and $state -eq 'muted') ((($out -split "`r?`n" | Select-Object -First 4) -join ' / ') + "; probe $state")

    $unpicks = @(
        @{ Name = 'edge-unpick-picked-again'; Saved = $device; Entry = $device; Hold = 3000
            Says = '--remove-device whose device is picked again before its unmute says so, and the app stays muted there' },
        @{ Name = 'edge-unpick-wildcard-again'; Saved = '*'; Entry = '*'; Hold = 3000
            Says = '--remove-device of a wildcard whose one device is picked again before its unmute says so for that device, and the app stays muted there' },
        @{ Name = 'edge-unpick-busy-again'; Saved = $device; Entry = $device; Hold = 17000
            Says = '--remove-device that waits out a busy watcher while its device is picked again says so, not that the next pass unmutes it' })
    foreach ($case in $unpicks) {
        $copy = New-Copy $case.Name @("device = $($case.Saved)", "app = $name")
        $copyFile = Join-Path $copy 'settings.txt'
        $copyExe = Join-Path $copy 'DiscordStreamMute.exe'
        Run $copyExe @('--once') | Out-Null
        $holder = Start-HoldPass $copy $case.Hold
        $unpick = Start-Process -FilePath $copyExe -ArgumentList "--remove-device `"$($case.Entry)`"" -RedirectStandardOutput (Join-Path $copy 'unpick.txt') -WindowStyle Hidden -PassThru
        $saved = Wait-Until { try { [IO.File]::ReadAllText($copyFile) -notmatch '(?m)^device = ' } catch { $false } } 3000 10
        $picked = First-Line (Run $copyExe @('--add-device', $device))
        $unpick.WaitForExit(30000) | Out-Null
        $out = ([IO.File]::ReadAllText((Join-Path $copy 'unpick.txt'))).Trim()
        $state = Probe-State $copy $name
        Check $case.Says ($saved -ge 0 -and $picked -match '^Picked' -and $out -match $pickedAgain -and $out -notmatch "no muted session (there|on $([regex]::Escape($device)))" -and $out -notmatch 'Its next pass unmutes it again' -and $state -eq 'muted') ("saved after $saved ms, then: $picked; the unpick said: " + (($out -split "`r?`n" | Select-Object -First 3) -join ' / ') + "; probe $state")
        if (-not $holder.HasExited) { $holder.Kill() }
    }
    $probe.Kill()

    Write-Host "`n== Edges: settings.txt deleted =="
    $deleted = New-Copy 'edge-deleted' @('device = Made Up Headset', 'app = DsmAudioProbe')
    $deletedExe = Join-Path $deleted 'DiscordStreamMute.exe'
    $deletedFile = Join-Path $deleted 'settings.txt'
    Remove-Item -LiteralPath $deletedFile
    $out = Run $deletedExe @('--remove-device', 'Made Up Headset')
    $code = $LASTEXITCODE
    Check '--remove-device with settings.txt deleted changes nothing and says so' ($code -ne 0 -and $out -match 'does not exist, so nothing was changed' -and -not (Test-Path -LiteralPath $deletedFile)) "exit ${code}: $(First-Line $out)"
    $status = Run $deletedExe @('--status')
    $listed = Run $deletedExe @('--list')
    # No watcher runs from this copy, and one that started on an unusable file would mute nothing: neither may be
    # said to keep muting. With nothing known about the picks, --list marks no device.
    $said = 'The settings file cannot be used: settings\.txt does not exist\. No watcher is running\.'
    $marked = @($listed -split "`r?`n" | Where-Object { $_ -match '^\[[x ]\] |\[x\] marks' })
    Check '--status and --list with settings.txt deleted say the file cannot be used, not that nothing is picked or that muting goes on' ($status -match $said -and $status -notmatch 'No devices picked|keeps muting' -and $status -match '(?m)^Watcher:' -and $listed -match $said -and $listed -notmatch 'keeps muting' -and -not (Test-Path -LiteralPath $deletedFile)) (($status -split "`r?`n" | Where-Object { $_ -match 'cannot be used|No devices' }) -join ' / ')
    Check '--list with settings.txt deleted marks no device and has no [x] legend' ($marked.Count -eq 0 -and $listed -match '(?m)^Playback devices and the apps on them\.\s*$') ("marked lines: " + ($marked -join ' / ') + "; first line: " + (First-Line $listed))

    # The pick lists the devices before it saves. When Windows audio does not answer, it is not saved, and a
    # missing settings.txt is not started either: a running watcher would read the new file and drop its picks.
    $failing = New-Copy 'edge-deleted-no-audio'
    New-Item -ItemType File -Path (Join-Path $failing 'fail-audio') | Out-Null
    $out = Tests $failing @('cli', '--add-device', 'Made Up Headset')
    $code = $LASTEXITCODE
    Check '--add-device on a missing settings.txt that fails leaves no new file' ($code -ne 0 -and $out -match '(?m)^Error: The audio service did not answer' -and $out -notmatch 'started a new one' -and -not (Test-Path -LiteralPath (Join-Path $failing 'settings.txt'))) ("exit ${code}: " + ($out -replace "`r?`n", ' / ') + "; settings.txt exists: " + (Test-Path -LiteralPath (Join-Path $failing 'settings.txt')))

    $out = Run $deletedExe @('--add-device', 'Made Up Headset')
    $saved = if (Test-Path -LiteralPath $deletedFile) { ([IO.File]::ReadAllLines($deletedFile) | Where-Object { $_ -match '^(device|app) =' }) -join ' / ' } else { 'no file' }
    Check '--add-device with settings.txt deleted starts a new file with only that device picked, and says so' ($out -match 'did not exist, so this started a new one with nothing else picked' -and $out -match 'Picked: Made Up Headset' -and $saved -eq 'device = Made Up Headset / app = Discord') (($out -replace "`r?`n", ' / ') + "; settings.txt: $saved")

    Write-Host "`n== Edges: install =="
    $tests = Join-Path $bin 'DsmCoreTests.exe'

    # An uninstall run from the installed copy cannot delete its own exe.
    $again = Join-Path $root 'edge-reinstall'
    Run $tests @('install', $again, $tests) | Out-Null
    $out = Run (Join-Path $again 'Installed\DiscordStreamMute.exe') @('uninstall', $again)
    $left = @(Get-ChildItem (Join-Path $again 'Installed') | ForEach-Object { $_.Name }) -join ', '
    $out = Run $tests @('install', $again, $tests)
    $state = Run $tests @('state', $again)
    Check 'installing again after an uninstall that left the exe is a first install: Start with Windows is on' ($left -match 'DiscordStreamMute.exe' -and $out -match 'It starts again at every login' -and $state -match 'Start with Windows: on' -and $state -match 'Startup\\Discord Stream Mute') "the uninstall left: $left; then: $(First-Line $out)"
    Run $tests @('uninstall', $again) | Out-Null

    # A first install that stops partway, once at the Start menu entry and once at the login entry. It does
    # not speak of an earlier install, and run again it finishes with Start with Windows on.
    $halves = @()
    foreach ($cut in 'Programs', 'Startup') {
        $half = Join-Path $root ('edge-first-install-' + $cut.ToLowerInvariant())
        $halves += $half
        New-Item -ItemType Directory -Path $half | Out-Null
        New-Item -ItemType File -Path (Join-Path $half $cut) | Out-Null
        $first = Run $tests @('install', $half, $tests)
        Remove-Item -LiteralPath (Join-Path $half $cut)
        $out = Run $tests @('install', $half, $tests)
        $state = Run $tests @('state', $half)
        Check "a first install cut short at its $cut folder finishes when run again, with Start with Windows on" ($first -match '^Error: .*The install did not finish' -and $first -notmatch 'again' -and $out -match 'It starts again at every login' -and $state -match 'Start with Windows: on' -and $state -match 'Programs\\Discord Stream Mute') ((First-Line $first) + ' / then: ' + (First-Line $out))
        Run $tests @('uninstall', $half) | Out-Null
    }

    # A folder reached through a junction. Windows reports a running exe under the folder's real path.
    $real = Join-Path $root 'edge-real'
    $link = Join-Path $root 'edge-link'
    New-Item -ItemType Directory -Path (Join-Path $real 'Installed') | Out-Null
    New-Item -ItemType Junction -Path $link -Target $real | Out-Null
    Copy-Item -LiteralPath $tests -Destination (Join-Path $real 'Installed\DiscordStreamMute.exe')
    Run $tests @('shortcut', $link, '--watch', $legacyDescription) | Out-Null
    $old = Start-Watcher (Join-Path $link 'Installed') 'DiscordStreamMute.exe' '--watch legacy'
    Start-Sleep -Milliseconds 500
    $scopes = @((Run $tests @('state', $link)), (Run $tests @('state', $real)) | ForEach-Object { [regex]::Match($_, 'Scope:\s+(\S+)').Groups[1].Value })
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $out = Run $tests @('install', $link, $tests)
    $state = Run $tests @('state', $link)
    Check 'an upgrade from 1.1 through a junction finds the old watcher by its file, ends it and installs' ($out -match 'installed and running' -and (Gone $old.Id) -and $state -match 'Watcher:\s+Muting' -and $scopes[0] -eq $scopes[1]) "$(First-Line $out) after $($clock.ElapsedMilliseconds) ms; 1.1 stand-in gone: $(Gone $old.Id); scope by the junction $($scopes[0]), by the real path $($scopes[1])"
    Get-Process | Where-Object { $_.Path -like "$real\*" } | Stop-Process -Force
    Start-Sleep -Milliseconds 300
    [IO.Directory]::Delete($link)

    # The exe cannot be replaced: something the installer cannot end holds it open.
    $stuck = Join-Path $root 'edge-copy-fails'
    Run $tests @('install', $stuck, $tests) | Out-Null
    $held = [IO.File]::Open((Join-Path $stuck 'Installed\DiscordStreamMute.exe'), 'Open', 'Read', 'Read')
    try { $out = Run $tests @('install', $stuck, $tests) }
    finally { $held.Close() }
    $state = Run $tests @('state', $stuck)
    Check 'an install that cannot replace the exe starts the installed watcher again and says so' ($out -match '^Error: .*The watcher that was installed is running again' -and $state -match 'Watcher:\s+Muting') (($out -replace "`r?`n", ' / ') + ' / ' + (($state -split "`r?`n") | Where-Object { $_ -match '^Watcher' }))
    Run $tests @('uninstall', $stuck) | Out-Null

    foreach ($sandbox in @($again, $link, $real, $stuck) + $halves) { Run $tests @('cleanup', $sandbox) | Out-Null }
}

New-Item -ItemType Directory -Path $bin | Out-Null
try {
    $resources = Get-ChildItem -LiteralPath (Join-Path $repo 'assets') -Filter 'tray-*.ico' | ForEach-Object { "/resource:$($_.FullName),$($_.Name)" }
    $log = & $csc /nologo /noconfig /r:System.dll /target:winexe /platform:x64 /optimize+ /main:DiscordStreamMute.CoreTestProgram "/out:$bin\DsmCoreTests.exe" $resources "/recurse:$repo\src\core\*.cs" "$repo\tests\core\CoreTestProgram.cs" 2>&1
    if ($LASTEXITCODE -ne 0) { $log | Out-Host; throw 'DsmCoreTests.exe did not build' }
    $log = & $csc /nologo /target:exe /platform:x64 "/out:$bin\DsmAudioProbe.exe" "$repo\tools\AudioProbe.cs" 2>&1
    if ($LASTEXITCODE -ne 0) { $log | Out-Host; throw 'DsmAudioProbe.exe did not build' }

    $outsideReader = Join-Path $root 'outside-reader'
    New-Item -ItemType Directory -Path $outsideReader | Out-Null
    Copy-Item -LiteralPath $exePath -Destination (Join-Path $outsideReader 'DiscordStreamMute.exe')
    [IO.File]::WriteAllText((Join-Path $outsideReader 'settings.txt'), "app = DsmNothingHere`n")
    $outsideBefore = Outside-State
    Write-Host "Scratch folder: $root"
    Write-Host "Removed $(@(Remove-StaleTrayEntries).Count) tray entries that earlier runs left behind."
    Write-Host "Before: $(Describe-Outside $outsideBefore)"

    $probe = Start-Probe
    $observer = New-Copy 'observer' @('app = DsmAudioProbe')
    $listing = ''
    Wait-Until { $script:listing = Run (Join-Path $observer 'DiscordStreamMute.exe') @('--list'); $script:listing -match 'DsmAudioProbe\s+pid' } 5000 200 | Out-Null
    $device = $null
    $connected = @()
    foreach ($line in ($script:listing -split "`r?`n")) {
        if ($line -match '^\[.\] (.+?)(\s{3}\(.*)?$') { $current = $Matches[1]; $connected += $current }
        elseif ($line -match 'DsmAudioProbe\s+pid' -and -not $device) { $device = $current }
    }
    if (-not $device) { throw 'The probe has no audio session. Is there a default playback device?' }
    Write-Host "The probe plays on: $device"
    [IO.File]::WriteAllText((Join-Path $observer 'settings.txt'), "device = $device`napp = DsmAudioProbe`n")

    if ($Only -contains 'Watcher') { Scenario-Watcher $device | Out-Null }
    if ($Only -contains 'Tray') { Scenario-Tray $device }
    if ($OnScreen) { Scenario-OnScreen $device }
    else { Write-Host "`nSKIP  the tray menu, a click on the icon and a watcher killed while paused: they show on screen (-OnScreen)" }
    if ($Only -contains 'Setup') { Scenario-Setup $device $observer }
    if ($Only -contains 'Locks') { Scenario-Locks @($connected | Where-Object { $_ -ne $device } | Select-Object -First 3) }
    if ($Only -contains 'Edges') { Scenario-Edges $device }

    Write-Host ''
    $outsideAfter = Outside-State
    Write-Host "After:  $(Describe-Outside $outsideAfter)"
    $change = Outside-Change $outsideBefore $outsideAfter
    Check 'the installed copy and Discord are as they were' (-not $change) $change
}
finally {
    # By path, never by name: every other copy on this PC is called DiscordStreamMute.exe too.
    Get-Process | Where-Object { $_.Path -like "$root\*" } | Stop-Process -Force -ErrorAction SilentlyContinue
    Get-ChildItem 'HKCU:\Control Panel\NotifyIconSettings' -ErrorAction SilentlyContinue | ForEach-Object {
        if ((Get-ItemProperty $_.PSPath).ExecutablePath -like "$root\*") { Remove-Item -LiteralPath $_.PSPath -Recurse -Force }
    }
    if (Test-Path 'HKCU:\Software\DiscordStreamMute.Tests') {
        Get-ChildItem 'HKCU:\Software\DiscordStreamMute.Tests' | Where-Object { $_.PSChildName -like "$(Split-Path $root -Leaf).*" } | Remove-Item -Recurse -Force
        if (@(Get-ChildItem 'HKCU:\Software\DiscordStreamMute.Tests').Count -eq 0) { Remove-Item 'HKCU:\Software\DiscordStreamMute.Tests' -Force }
    }
    if ($Keep) { Write-Host "Kept $root" }
    else {
        Start-Sleep -Milliseconds 500
        Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
        Remove-StaleTrayEntries | Out-Null
    }
}

if ($script:failed -gt 0) { Write-Host "`n$($script:failed) check(s) FAILED"; exit 1 }
Write-Host "`nOK"
