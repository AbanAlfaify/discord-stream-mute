# Discord Stream Mute

Keeps Discord muted on chosen playback devices, so a Discord screen share does
not send voice chat and my mic back to the people watching.

## The problem

My audio runs through Elgato Wave Link 3 with a Wave:XLR. When I share my
screen on Discord, friends hear themselves and my mic. Muting Discord on the
headphone playback devices in the Windows volume mixer fixes it, but that mute
is gone after every restart, so it had to be redone by hand every day.

This tool applies the mute automatically.

## What it does

- Starts hidden at login. No window, about 8 MB of RAM.
- Mutes the `Discord` process on these playback devices:
  - `*Elgato Wave:XLR (Elgato Virtual Audio)`
  - `Headphones (*Elgato Wave:XLR)`
  - `Headphones (*Arctis Nova Pro Wireless)`
- Every device is optional. One that is unplugged or switched off is skipped,
  and picked up again within about 5 seconds of coming back.
- Windows notifies it the moment an app opens audio on one of those devices, so
  it reacts within milliseconds and sits idle in between. A safety scan every
  5 seconds catches anything that was not announced.
- It leaves every other device alone, including Wave Link's `Voice chat`
  channel, so voice chat itself is not affected.

## Install

[Download DiscordStreamMute.exe](https://github.com/AbanAlfaify/discord-stream-mute/releases/latest/download/DiscordStreamMute.exe)
and double-click it. Older versions are on the
[releases page](https://github.com/AbanAlfaify/discord-stream-mute/releases).

Windows SmartScreen shows "Windows protected your PC" because the exe is not
signed. Click More info, then Run anyway.

The exe copies itself to `%LOCALAPPDATA%\DiscordStreamMute`, adds a
`Discord Stream Mute` shortcut to the Startup folder, starts the watcher, and
shows which devices it mutes Discord on. The downloaded copy can be deleted
afterwards.

From source, run `.\build.ps1 -Install`. Nothing needs to be installed first,
because the C# compiler it uses ships with Windows.

## Commands

The exe has no window. In a terminal, end the commands that print something
with `| Out-Host`.

| Command | What it does |
|---|---|
| `DiscordStreamMute.exe` | Install (copy to `%LOCALAPPDATA%\DiscordStreamMute`, run at every login, start now). Same as double-clicking. |
| `--watch` | Run the watcher. This is what the login entry does. |
| `--install` | Same as no option. |
| `--status` | Watcher, login entry, current mute state, recent log. |
| `--list` | Every playback device and the apps on it. |
| `--once` | Mute once and exit. |
| `--stop` | Stop the watcher until the next login. |
| `--unmute` | Unmute Discord on the target devices. Use `--stop` first. |
| `--uninstall` | Stop the watcher and remove the login entry. |

Check on the installed copy:

```powershell
& "$env:LOCALAPPDATA\DiscordStreamMute\DiscordStreamMute.exe" --status | Out-Host
```

## Changing the devices or apps

Edit `devicePatterns` and `appPatterns` at the top of `DiscordStreamMute.cs`,
then run `.\build.ps1 -Install` again. `*` and `?` are wildcards. Use `--list`
to see the exact device names Windows reports.

On another PC, without rebuilding, run this. It saves the targets into the
login entry. Both options repeat.

```powershell
.\DiscordStreamMute.exe --install --device "Headphones (*My Headset)" --app Discord
```

## Publishing a release

Bump the version in `DiscordStreamMute.cs`, commit, push, then run
`.\build.ps1 -Release`. It builds the exe, signs it if a certificate is
configured, and publishes it as a GitHub release. Without a certificate it
publishes the exe unsigned and says so.

### Signing

Once a code signing certificate is in `Cert:\CurrentUser\My`, give
`build.ps1` its SHA-1 thumbprint. Either set it for the session:

```powershell
$env:DSM_SIGN_THUMBPRINT = '<thumbprint>'
```

or save it in `signing.json` next to `build.ps1`, which git ignores:

```json
{ "thumbprint": "<thumbprint>" }
```

From then on every build is signed with signtool from the Windows SDK, with a
SHA-256 digest and an RFC 3161 timestamp from `http://time.certum.pl`. Set
`DSM_TIMESTAMP_URL`, or `timestampUrl` in `signing.json`, to use another
timestamp server. The build fails unless the signature is valid, comes from
that certificate and is timestamped, so `-Release` cannot publish an unsigned
or broken exe while a certificate is configured. A `signing.json` or timestamp
setting without a valid 40 character thumbprint stops the build.

## Watch out

This assumes Discord's own output device is Wave Link's `Voice chat` channel.
If Discord is ever pointed straight at one of the target devices, for example
the Arctis, the watcher mutes voice chat itself. Run `--stop` first in that
case.

## License

MIT. See [LICENSE](LICENSE).

## How it works

It talks to the Windows Core Audio API directly through COM:
`IMMDeviceEnumerator` to find the playback devices, `IAudioSessionManager2` and
`IAudioSessionNotification` to hear about new audio sessions, and
`ISimpleAudioVolume` to mute them. There are no dependencies beyond the .NET
Framework that is part of Windows 10 and 11.
