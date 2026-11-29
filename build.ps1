# Builds DiscordStreamMute.exe with the C# compiler that ships with Windows.
#
#   .\build.ps1            Build only.
#   .\build.ps1 -Install   Build, then install it to run at every login and start it.
#   .\build.ps1 -Release   Build, then publish the exe as a GitHub release. Commit and push first.
param([switch]$Install, [switch]$Release)

$ErrorActionPreference = 'Stop'

$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    throw "C# compiler not found at $csc"
}

$source = Join-Path $PSScriptRoot 'DiscordStreamMute.cs'
$output = Join-Path $PSScriptRoot 'DiscordStreamMute.exe'

& $csc /nologo /target:winexe /platform:x64 /optimize+ "/out:$output" $source
if ($LASTEXITCODE -ne 0) {
    throw "Build failed (csc exit code $LASTEXITCODE)"
}
"Built $output"

if ($Install) {
    # The exe has no window, so pipe its output to see it.
    & $output --install | Out-Host
}

if ($Release) {
    if (git status --porcelain -- $PSScriptRoot) { throw 'Commit and push first' }
    if ((git rev-parse HEAD) -ne (git rev-parse '@{u}')) { throw 'Commit and push first' }

    $version = ((Get-Item $output).VersionInfo.FileVersion -split '\.')[0..2] -join '.'
    gh release create "discord-stream-mute-v$version" $output `
        --repo AbanAlfaify/tools `
        --target (git rev-parse HEAD) `
        --title "Discord Stream Mute $version" `
        --notes 'Download DiscordStreamMute.exe and double-click it to install. Setup and commands: https://github.com/AbanAlfaify/tools/tree/main/discord-stream-mute'
    if ($LASTEXITCODE -ne 0) { throw "gh release create failed (exit code $LASTEXITCODE)" }
}
