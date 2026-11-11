# Builds DiscordStreamMute.exe with the C# compiler that ships with Windows.
#
#   .\build.ps1            Build only.
#   .\build.ps1 -Install   Build, then install it to run at every login and start it.
param([switch]$Install)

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
