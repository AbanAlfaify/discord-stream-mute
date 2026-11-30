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
- Mutes the `Discord` process on the playback devices you pick. Until you pick
  others, that is:
  - `Elgato Wave:XLR (Elgato Virtual Audio)`
  - `Headphones (Elgato Wave:XLR)`
  - `Headphones (Arctis Nova Pro Wireless)`
- Every device is optional. One that is unplugged or switched off is skipped,
  and picked up again within about 5 seconds of coming back.
- Follows edits to its settings while it runs. Picking or unpicking a device
  takes effect within a second, with no restart.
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
| `DiscordStreamMute.exe` | Open the window. From a copy that is not installed, install it first (copy to `%LOCALAPPDATA%\DiscordStreamMute`, run at every login, start now). Same as double-clicking. |
| `--install` | Install or upgrade without opening the window, and print what was set up. |
| `--window` | Open the window of this copy without installing it. |
| `--watch` | Run the watcher. This is what the login entry does. |
| `--status` | Whether the watcher is muting, paused, not working, not responding or not running, then the login entry, current mute state and recent log. |
| `--list` | Every playback device and the apps on it. Picked devices are marked `[x]`, and saved ones that are not connected are listed at the end. |
| `--add-device "<name or pattern>"` | Pick a device. Give a name from `--list`. |
| `--remove-device "<name or pattern>"` | Unpick a device and unmute the apps on it once. A pattern must be written exactly as it is saved. |
| `--pause` | Unmute Discord on the picked devices and stop muting until `--resume` or the next sign-in. A tray icon shows while it is paused. |
| `--resume` | Mute again after `--pause`. |
| `--once` | Mute once and exit. |
| `--stop` | Stop the watcher until the next login. |
| `--unmute` | Unmute Discord on the target devices. Use `--pause` or `--stop` first. |
| `--uninstall` | Stop the watcher, unmute Discord on the picked devices, and remove the login entry, the Start menu entry and the installed files. |

Every command acts on the copy it is run from: that copy's `settings.txt` and
its own watcher. Only `--install` and `--uninstall` reach for the installed
copy. A copy that is not installed says so after each command.

Check on the installed copy:

```powershell
& "$env:LOCALAPPDATA\DiscordStreamMute\DiscordStreamMute.exe" --status | Out-Host
```

## Choosing the devices and apps

What gets muted is saved in `settings.txt` next to the exe, which is
`%LOCALAPPDATA%\DiscordStreamMute\settings.txt` for the installed copy. The
first run writes it from the built-in defaults, so nothing changes until you
edit it. The running watcher applies a change within a second.

```
# Lines starting with # are comments.
device = Headphones (Arctis Nova Pro Wireless)
device = Elgato Wave:XLR (Elgato Virtual Audio)
app = Discord
```

- `device` is a playback device name as `--list` shows it. Windows puts a
  counter such as `2- ` into some names and changes it later, so the program
  leaves the counter out everywhere: Windows' `Headphones (2- Elgato Wave:XLR)`
  is `Headphones (Elgato Wave:XLR)` here. A name you write with its counter
  still works.
- A `device` line can also be a pattern, where `*` is any run of characters
  and `?` is one. `Headphones (*)` picks every device that Windows calls
  headphones.
- `app` is a process name without `.exe`.
- A line that is not `device = ...` or `app = ...` is ignored, and the watcher
  logs it. A file that is empty, locked, half-written or deleted is not
  applied: the watcher keeps the last good settings and logs why.
- The program rewrites the whole file when you pick or unpick a device, so
  comments you add by hand are lost then.

To pick without editing the file, use the commands. `--add-device` saves the
name and does nothing for a device that is already picked. Commands that run
at the same time do not lose each other's changes.

```powershell
.\DiscordStreamMute.exe --list | Out-Host
.\DiscordStreamMute.exe --add-device "Headphones (Elgato Wave:XLR)" | Out-Host
.\DiscordStreamMute.exe --remove-device "Headphones (Elgato Wave:XLR)" | Out-Host
```

Unpicking a device unmutes Discord on it once. The watcher only ever mutes, so
a device you removed is not left muted. If the watcher is stuck for 15 seconds
while you unpick, the command warns that the mute may come back once.

`--remove-device` with a device name removes that name and every pattern that
covers only that device. A pattern that also covers another connected device
stays, and the command says the device is still picked and names the pattern.
Edit `settings.txt` to change such a pattern, or remove the whole pattern by
giving its exact text to `--remove-device`.

`--list` shows every active playback device. A saved device that is unplugged
shows as `(saved, not connected)` so it can still be removed. `--status` shows
it too. Endpoints Windows lists as unplugged or disabled are not shown until
they are active again.

On another PC, without editing the file, this saves the targets at install.
Both options repeat. Installing again keeps the picks unless you pass them.
That includes an install from version 1.1.0, which kept them in the login
entry. If `settings.txt` cannot be read, the install stops before it changes
anything, and a running watcher keeps running.

```powershell
.\DiscordStreamMute.exe --install --device "Headphones (*My Headset)" --app Discord
```

`--list`, `--once`, `--unmute` and `--status` also take `--device` and `--app`,
and then use them for that run only.

## Publishing a release

Bump the version in `src/Program.cs`, commit, push, then run
`.\build.ps1 -Release`. It builds the exe and publishes it as a GitHub release.

## Watch out

This assumes Discord's own output device is Wave Link's `Voice chat` channel.
If Discord is ever pointed straight at one of the target devices, for example
the Arctis, the watcher mutes voice chat itself. Run `--stop` first in that
case.

For the same reason, do not pick `Voice chat (Elgato Virtual Audio)`. With it
picked you no longer hear the call. `--list` marks that device, and
`--add-device` warns when you pick it.

## License

MIT. See [LICENSE](LICENSE).

## How it works

It talks to the Windows Core Audio API directly through COM:
`IMMDeviceEnumerator` to find the playback devices, `IAudioSessionManager2` and
`IAudioSessionNotification` to hear about new audio sessions, and
`ISimpleAudioVolume` to mute them. There are no dependencies beyond the .NET
Framework that is part of Windows 10 and 11.
