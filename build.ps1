# Builds DiscordStreamMute.exe with the C# compiler that ships with Windows.
#
#   .\build.ps1            Build only.
#   .\build.ps1 -Install   Build, then install it to run at every login and start it.
#   .\build.ps1 -Release   Build, then publish the exe as a GitHub release. Commit and push first.
#   .\build.ps1 -Test      Build, then the two test exes from the same sources plus tests\, so no test
#                          mode ships in the exe: DiscordStreamMute.Tests.exe, entered at
#                          tests\ui\TestProgram.cs, and DiscordStreamMute.Live.exe, entered at
#                          tests\live\LiveDriver.cs. tools\verify.ps1 runs them.
#
# The watcher is src\core plus src\Program.cs and must stay small, so src\core is
# compiled alone first, against System.dll only. A WinForms or System.Drawing
# reference in core fails that compile, and with it the build.
param([switch]$Install, [switch]$Release, [switch]$Test)

$ErrorActionPreference = 'Stop'

$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    throw "C# compiler not found at $csc"
}

$source = Join-Path $PSScriptRoot 'src'
$output = Join-Path $PSScriptRoot 'DiscordStreamMute.exe'

$gate = Join-Path ([IO.Path]::GetTempPath()) ('DiscordStreamMute.core.' + [Guid]::NewGuid().ToString('N') + '.dll')
try {
    $log = & $csc /nologo /noconfig /target:library /r:System.dll "/out:$gate" "/recurse:$source\core\*.cs" 2>&1
    if ($LASTEXITCODE -ne 0) {
        $log | Out-Host
        throw 'Gate failed: src\core must compile alone against System.dll, with no WinForms or System.Drawing.'
    }
}
finally {
    Remove-Item -LiteralPath $gate -ErrorAction SilentlyContinue
}
'Gate passed: src\core compiles against System.dll alone'

# The watcher's tray icons, embedded under their file names. tools\make-icons.ps1 draws them.
$assets = Join-Path $PSScriptRoot 'assets'
$resources = Get-ChildItem -LiteralPath $assets -Filter 'tray-*.ico' |
    ForEach-Object { "/resource:$($_.FullName),$($_.Name)" }

# The manifest makes the window per-monitor DPI aware (PerMonitorV2), so Windows never stretches it.
$win32 = @("/win32icon:$assets\app.ico", "/win32manifest:$assets\app.manifest")

& $csc /nologo /target:winexe /platform:x64 /optimize+ @win32 "/out:$output" $resources "/recurse:$source\*.cs"
if ($LASTEXITCODE -ne 0) {
    throw "Build failed (csc exit code $LASTEXITCODE)"
}
"Built $output"

if ($Test) {
    $tests = Join-Path $PSScriptRoot 'DiscordStreamMute.Tests.exe'
    & $csc /nologo /target:exe /platform:x64 @win32 "/out:$tests" /main:DiscordStreamMute.Tests.TestProgram "/recurse:$source\*.cs" $resources "/recurse:$PSScriptRoot\tests\ui\*.cs"
    if ($LASTEXITCODE -ne 0) {
        throw "Test build failed (csc exit code $LASTEXITCODE)"
    }
    "Built $tests"

    $live = Join-Path $PSScriptRoot 'DiscordStreamMute.Live.exe'
    & $csc /nologo /target:exe /platform:x64 @win32 "/out:$live" /main:DiscordStreamMute.Tests.LiveDriver "/recurse:$source\*.cs" $resources "/recurse:$PSScriptRoot\tests\ui\*.cs" "/recurse:$PSScriptRoot\tests\live\*.cs"
    if ($LASTEXITCODE -ne 0) {
        throw "Live driver build failed (csc exit code $LASTEXITCODE)"
    }
    "Built $live"
}

if ($Install) {
    # The exe has no window, so pipe its output to see it.
    & $output --install | Out-Host
}

if ($Release) {
    if (git status --porcelain -- $PSScriptRoot) { throw 'Commit and push first' }
    if ((git rev-parse HEAD) -ne (git rev-parse '@{u}')) { throw 'Commit and push first' }

    $version = ((Get-Item $output).VersionInfo.FileVersion -split '\.')[0..2] -join '.'
    gh release create "v$version" $output `
        --repo AbanAlfaify/discord-stream-mute `
        --target (git rev-parse HEAD) `
        --title "Discord Stream Mute $version" `
        --notes 'Download DiscordStreamMute.exe and double-click it to install. Setup and commands: https://github.com/AbanAlfaify/discord-stream-mute#readme'
    if ($LASTEXITCODE -ne 0) { throw "gh release create failed (exit code $LASTEXITCODE)" }
}
