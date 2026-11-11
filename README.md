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

- Starts hidden at login. No window, about 6 MB of RAM.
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

```powershell
.\build.ps1 -Install
```

This builds `DiscordStreamMute.exe`, copies it to
`%LOCALAPPDATA%\DiscordStreamMute`, adds a `Discord Stream Mute` shortcut to the
Startup folder, and starts the watcher. Nothing needs to be installed first:
the C# compiler it uses ships with Windows.

## Commands

The exe has no window. In a terminal, end the commands that print something
with `| Out-Host`.

| Command | What it does |
|---|---|
| `DiscordStreamMute.exe` | Run the watcher. This is what the login entry does. |
| `--install` | Copy to `%LOCALAPPDATA%\DiscordStreamMute`, run at every login, start now. |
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

## Watch out

This assumes Discord's own output device is Wave Link's `Voice chat` channel.
If Discord is ever pointed straight at one of the target devices, for example
the Arctis, the watcher mutes voice chat itself. Run `--stop` first in that
case.

## How it works

It talks to the Windows Core Audio API directly through COM:
`IMMDeviceEnumerator` to find the playback devices, `IAudioSessionManager2` and
`IAudioSessionNotification` to hear about new audio sessions, and
`ISimpleAudioVolume` to mute them. There are no dependencies beyond the .NET
Framework that is part of Windows 10 and 11.
