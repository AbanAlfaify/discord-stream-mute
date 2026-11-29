# Builds DiscordStreamMute.exe with the C# compiler that ships with Windows.
#
#   .\build.ps1            Build only.
#   .\build.ps1 -Install   Build, then install it to run at every login and start it.
#   .\build.ps1 -Release   Build, then publish the exe as a GitHub release. Commit and push first.
#
# Signing: when a code signing certificate is configured, every build is signed and
# verified, and a build that cannot be signed fails. Configure it with environment
# variables or an untracked signing.json next to this script (see README.md):
#
#   DSM_SIGN_THUMBPRINT   SHA-1 thumbprint of the certificate in Cert:\CurrentUser\My.
#   DSM_TIMESTAMP_URL     RFC 3161 timestamp server. Defaults to Certum's.
param([switch]$Install, [switch]$Release)

$ErrorActionPreference = 'Stop'

function Get-SigningConfig {
    $file = Join-Path $PSScriptRoot 'signing.json'
    $envThumbprint = $env:DSM_SIGN_THUMBPRINT
    $envTimestamp = $env:DSM_TIMESTAMP_URL
    $hasFile = Test-Path -LiteralPath $file
    if ([string]::IsNullOrEmpty($envThumbprint) -and [string]::IsNullOrEmpty($envTimestamp) -and -not $hasFile) {
        return $null
    }

    $saved = $null
    if ($hasFile) {
        $text = Get-Content -Raw -LiteralPath $file
        if ([string]::IsNullOrWhiteSpace($text)) { throw "Signing is configured but $file is empty." }
        $saved = $text | ConvertFrom-Json
    }

    # Once signing is configured, a missing or malformed thumbprint must fail the
    # build, not quietly produce an unsigned exe that -Release would publish.
    if (-not [string]::IsNullOrEmpty($envThumbprint)) {
        $raw = $envThumbprint
        $where = 'the DSM_SIGN_THUMBPRINT environment variable'
    } else {
        $raw = if ($saved -is [pscustomobject]) { $saved.thumbprint } else { $null }
        $where = if ($hasFile) { $file } else { 'the DSM_SIGN_THUMBPRINT environment variable (not set)' }
    }
    # Thumbprints copied from certificate dialogs carry spaces, lowercase and
    # invisible direction marks.
    $thumbprint = ([string]$raw -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()
    if ($thumbprint.Length -ne 40) {
        throw "Signing is configured but the thumbprint in $where is not a 40 character SHA-1 hex string (found $($thumbprint.Length) hex characters)."
    }

    $timestampUrl = if ($envTimestamp) { $envTimestamp }
        elseif ($saved -is [pscustomobject] -and $saved.timestampUrl) { $saved.timestampUrl }
        else { 'http://time.certum.pl' }

    [pscustomobject]@{
        Thumbprint   = $thumbprint
        TimestampUrl = $timestampUrl
    }
}

function Find-SignTool {
    $onPath = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }

    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $newest = Get-ChildItem -Path "$kits\10.*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Where-Object { $v = $null; [version]::TryParse($_.Directory.Parent.Name, [ref]$v) } |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending |
        Select-Object -First 1
    if (-not $newest) {
        throw "signtool.exe not found on PATH or under $kits. Install the Windows SDK signing tools."
    }
    $newest.FullName
}

function Assert-Signed([string]$path, $signing) {
    $signature = Get-AuthenticodeSignature -LiteralPath $path
    if ($signature.Status -ne 'Valid') {
        throw "Signature check failed for ${path}: $($signature.Status). $($signature.StatusMessage)"
    }
    # A catalog signature only vouches for this machine's copy and does not
    # travel with the published file.
    if ($signature.SignatureType -ne 'Authenticode') {
        throw "Signature on $path is $($signature.SignatureType), not an embedded Authenticode signature"
    }
    if ($signature.SignerCertificate.Thumbprint -ne $signing.Thumbprint) {
        throw "Signed by $($signature.SignerCertificate.Thumbprint), expected $($signing.Thumbprint)"
    }
    if (-not $signature.TimeStamperCertificate) {
        throw "Signature on $path has no timestamp"
    }
}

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

$signing = Get-SigningConfig
if ($signing) {
    $signtool = Find-SignTool
    # /td must follow /tr, or signtool asks the timestamp server for a SHA-1 timestamp.
    & $signtool sign /sha1 $signing.Thumbprint /fd sha256 /tr $signing.TimestampUrl /td sha256 $output
    if ($LASTEXITCODE -ne 0) { throw "Signing failed (signtool exit code $LASTEXITCODE)" }
    Assert-Signed $output $signing
    "Signed $output"
}

if ($Install) {
    # The exe has no window, so pipe its output to see it.
    & $output --install | Out-Host
}

if ($Release) {
    if (git status --porcelain -- $PSScriptRoot) { throw 'Commit and push first' }
    if ((git rev-parse HEAD) -ne (git rev-parse '@{u}')) { throw 'Commit and push first' }
    if (-not $signing) {
        Write-Warning 'Publishing an unsigned exe: no signing certificate is configured.'
    }

    $version = ((Get-Item $output).VersionInfo.FileVersion -split '\.')[0..2] -join '.'
    gh release create "v$version" $output `
        --repo AbanAlfaify/discord-stream-mute `
        --target (git rev-parse HEAD) `
        --title "Discord Stream Mute $version" `
        --notes 'Download DiscordStreamMute.exe and double-click it to install. Setup and commands: https://github.com/AbanAlfaify/discord-stream-mute#readme'
    if ($LASTEXITCODE -ne 0) { throw "gh release create failed (exit code $LASTEXITCODE)" }
}
