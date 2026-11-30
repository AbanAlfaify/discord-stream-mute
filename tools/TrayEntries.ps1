# Dot-sourced by tools\verify.ps1 and tests\core\prove.ps1.
#
# Explorer writes a tray icon's entry back some time after it was removed, once the run that showed the icon
# has deleted its scratch folder. These entries point at exes that no longer exist. Each run removes them at
# its start and its end, and only them: entries of copies under the %TEMP%\DiscordStreamMute.verify.*,
# .live.* and .prove.* folders that the two scripts create, whose exe is gone. Returns the paths it removed.
# Another run may sweep at the same moment, so an entry that is gone by the time it is read or removed is
# skipped. -Key points it at a scratch key in a test.
function Remove-StaleTrayEntries([string]$Key = 'HKCU:\Control Panel\NotifyIconSettings') {
    $scratch = '^' + [regex]::Escape((Join-Path ([IO.Path]::GetTempPath()) 'DiscordStreamMute.')) + '(verify|live|prove)\.[^\\]+\\'
    Get-ChildItem $Key -ErrorAction SilentlyContinue | ForEach-Object {
        $path = (Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue).ExecutablePath
        if ($path -and $path -match $scratch -and -not (Test-Path -LiteralPath $path)) {
            Remove-Item -LiteralPath $_.PSPath -Recurse -Force -ErrorAction SilentlyContinue -ErrorVariable removeErrors
            if (-not $removeErrors) { $path }
        }
    }
}
