# Discord Stream Mute

Keeps Discord muted on chosen playback devices, so a Discord screen share does
not send voice chat and my mic back to the people watching.

## The problem

My audio runs through Elgato Wave Link 3 with a Wave:XLR. When I share my
screen on Discord, friends hear themselves and my mic. Muting Discord on the
headphone playback devices in the Windows volume mixer fixes it, but Windows
keeps that mute only for the Discord exe it was set on, and each Discord
update installs a new one, so it had to be redone by hand again and again.

This tool applies the mute automatically.

## What it does

- A window lets you pick the playback devices and shows whether muting works.
  Open it from the Start menu.
- A watcher does the muting. It starts hidden at login and keeps running after
  you close the window.
- The watcher mutes the `Discord` process on the devices you pick. A fresh
  install has nothing picked.
- Every device is optional. The watcher skips a device that is unplugged or
  switched off, and mutes on it again within about 5 seconds of its return.
- A pick or unpick takes effect within a second, with no restart.
- Windows notifies the watcher the moment an app opens audio on a picked
  device, so it reacts within milliseconds and sits idle in between. A safety
  scan every 5 seconds catches anything that was not announced.
- The watcher mutes only on the devices you pick. On a device you unpick
  after it kept Discord muted there, it only unmutes Discord, as
  [settings.txt](#settingstxt) says. It leaves every other device alone,
  including Wave Link's `Voice chat` channel, so voice chat itself is not
  affected.

The watcher is the only part that runs all the time. Measured with
`.\tools\verify.ps1 -Memory`, idle and muting on three devices, it holds
13.6 MB of private memory and 7.6 MB of working set. The working set rises to
about 10 MB once it has had new audio sessions to mute. Task Manager's
Memory column shows a smaller number, the private working set, which leaves
out the pages the watcher shares with other programs. The 7.6 MB is its
Working set (memory) column, which can be added on the Details tab. The
window is a second process of the same exe. Open and left alone it holds
49 MB of working set, and nothing after you close it.

## The window

The top of the window states one of five things, in a headline and a
sentence under it, with the buttons that apply.

| Status | Meaning | Buttons |
|---|---|---|
| On | Discord stays muted on the picked devices that are connected. | Pause muting |
| Not set up | No device is picked yet. | |
| Paused | You paused muting. The watcher mutes nothing until you resume or sign in again. The headline says where Discord is still muted, if anywhere. | Resume muting |
| Not working | The watcher has not been able to mute for about 10 seconds, is not running, or does not answer. Or Windows audio does not answer the window, Windows has kept Discord unmuted on a picked device for 6 seconds, or `settings.txt` cannot be used. | Try again, Start muting or Resume muting, and Open log. Only Open log when `settings.txt` cannot be used, or when Try again could not end a watcher that does not answer. |
| Check this | Something needs a decision, such as `Voice chat` being picked, a device that a pattern in `settings.txt` still covers, or a change that did not go through. | Depends on the case, such as Unpick Voice chat and Pause muting |

Below the status, "Where should Discord stay muted?" lists the playback
devices. Tick a device to pick it. Each row shows what Windows reports for
Discord on that device right now, such as Muted, Not muted, Paused, Not
connected, or No Discord audio. The picked devices and the devices Discord
plays on come first. **Show all playback devices** opens the rest, grouped by
adapter.

Under the list:

- **Apps to mute** lists the process names the watcher mutes. **Add app** adds
  one, and the button beside a name removes it. The first name has no
  button.
- **Start with Windows** turns the login entry on or off.
- **Open log** opens the watcher's log.

While muting is paused or not working, the watcher also shows an icon in the
notification area. Its menu has Resume muting or Try again, Open Discord
Stream Mute, and Quit, and Open log when muting is not working. The icon is
gone while muting works.

Opening the window twice brings the first one forward. Closing it stops
nothing.

## Install

[Download DiscordStreamMute.exe](https://github.com/AbanAlfaify/discord-stream-mute/releases/latest/download/DiscordStreamMute.exe)
and double-click it. Older versions are on the
[releases page](https://github.com/AbanAlfaify/discord-stream-mute/releases).

Windows SmartScreen shows "Windows protected your PC" because the exe is not
signed. Click More info, then Run anyway.

The exe copies itself to `%LOCALAPPDATA%\DiscordStreamMute`, adds a
`Discord Stream Mute` entry to the Start menu and a shortcut to the Startup
folder, starts the watcher, and opens the window. You can delete the
downloaded copy afterwards.

To upgrade, download the new exe and double-click it. An upgrade keeps your
devices and your apps, also from version 1.1, which had its three devices
built in. It keeps your choice for Start with Windows too. The install counts
as an upgrade when it finds the installed exe and either its Start menu entry
or its Startup shortcut. Start with Windows turned off in the window removes
the Startup shortcut, so with the Start menu entry gone as well, the install
counts as a first one and turns Start with Windows on.

From source, run `.\build.ps1 -Install`. Nothing needs to be installed first,
because the C# compiler it uses ships with Windows.

## Commands

Picking devices and pausing can also be done in a terminal, and `--status`
shows whether the watcher is muting and whether `settings.txt` can be used.
Adding or removing one app is done in the window or in `settings.txt`, and
Start with Windows only in the window. The exe is a windowed program, so in
PowerShell end the commands that print something with `| Out-Host`.

| Command | What it does |
|---|---|
| `DiscordStreamMute.exe` | Open the window. From a copy that is not installed, install it first (copy to `%LOCALAPPDATA%\DiscordStreamMute`, run at every login, start now). Same as double-clicking. |
| `--install` | Install or upgrade without opening the window, and print what was set up. |
| `--window` | Open the window of this copy without installing it. |
| `--watch` | Run the watcher. This is what the login entry does. |
| `--status` | Whether the watcher is muting, paused, not working, not responding or not running, then the login entry, whether `settings.txt` can be used, current mute state and recent log. |
| `--list` | Every playback device and the apps on it. Picked devices are marked `[x]`, and saved ones that are not connected are listed at the end. While `settings.txt` cannot be used, nothing is marked. |
| `--add-device "<name or pattern>"` | Pick a device. Give a name from `--list`. |
| `--remove-device "<name or pattern>"` | Unpick a device and unmute Discord's session on it, if Discord has one there now. If the running watcher kept Discord muted there since it started, it also unmutes each later Discord session there as it opens, as [settings.txt](#settingstxt) says. A pattern must be written exactly as it is saved. |
| `--pause` | Stop muting until `--resume` or the next sign-in. The watcher unmutes Discord on the picked devices as the pause starts, and again each time `--pause` is run while it is paused. During the pause it also unmutes a Discord session that opens muted on them, and Discord on a device you tick. A mute set during the pause, by hand, by `--once` or by another copy, stands until `--pause` is run again, unless it comes within 2 seconds of the watcher's own unmute of that session. A tray icon shows while it is paused. If Windows leaves something muted as the pause starts, the watcher is not paused and the command says so. |
| `--resume` | Mute again after `--pause`. |
| `--once` | Mute once and exit. |
| `--stop` | Stop the watcher until the next login. A watcher that was started as administrator needs an administrator terminal. |
| `--unmute` | Unmute Discord's sessions on the target devices. Use `--pause` or `--stop` first. |
| `--uninstall` | Stop the watcher, unmute Discord's sessions on the picked devices, and remove the login entry, the Start menu entry and the installed files. Where Discord has no session, a mute Windows keeps stays, as [settings.txt](#settingstxt) says. |

Every command acts on the copy it is run from: that copy's `settings.txt` and
its own watcher. Only `--install` and `--uninstall` reach for the installed
copy. A copy that is not installed says so after each command.

Check on the installed copy:

```powershell
& "$env:LOCALAPPDATA\DiscordStreamMute\DiscordStreamMute.exe" --status | Out-Host
```

## settings.txt

The picks are saved in `settings.txt` next to the exe, which is
`%LOCALAPPDATA%\DiscordStreamMute\settings.txt` for the installed copy. The
window and the commands write it, and you can edit it by hand. The running
watcher applies a change within a second, and the window shows it within
another.

```
# Lines starting with # are comments.
device = Headphones (Arctis Nova Pro Wireless)
device = Elgato Wave:XLR (Elgato Virtual Audio)
app = Discord
```

- `device` is a playback device name as the window and `--list` show it.
  Windows puts a counter such as `2- ` into some names and changes it later,
  so the program leaves the counter out everywhere: Windows'
  `Headphones (2- Elgato Wave:XLR)` is `Headphones (Elgato Wave:XLR)` here. A
  name you write with its counter still works.
- A `device` line can also be a pattern, where `*` is any run of characters
  and `?` is one. `Headphones (*)` picks every device that Windows calls
  headphones. Only a hand edit or `--add-device` saves a pattern. The window
  saves full names.
- `app` is a process name without `.exe`.
- A line that is not `device = ...` or `app = ...` is ignored, and the watcher
  logs it. A file that is empty, cannot be read, or has been deleted is not
  applied: a running watcher keeps the last good settings it read, or has none
  if it started on such a file, and logs why. The window and `--status` say
  that the settings file cannot be used, and `--list` marks no device. A pick or
  app change fails until an empty or unreadable file is fixed or deleted.
  After a delete, a tick or untick in the window, a change to its apps, or
  Start muting first puts back the picks and apps the window shows, so no
  other row changes.
  `--add-device` starts a new file with only that device picked, and
  `--remove-device` changes nothing until the file is back. A change that
  fails, as when Windows audio does not answer, starts no file. A watcher that
  starts with no file starts one with nothing picked. Reading the file never
  writes it, so the window, `--status` and `--list` leave a deleted file
  deleted.
- A device that drops out of the file this way, or by a hand edit, is no
  longer picked, and the watcher lets it go as it lets go of an unticked one,
  described below.
- The program rewrites the whole file when you pick or unpick, so comments you
  add by hand are lost then.

A fresh install starts the file with only `app = Discord`. Writers that run
at the same time, such as a tick in the window and a command in a terminal,
do not lose each other's changes.

```powershell
.\DiscordStreamMute.exe --list | Out-Host
.\DiscordStreamMute.exe --add-device "Headphones (Elgato Wave:XLR)" | Out-Host
.\DiscordStreamMute.exe --remove-device "Headphones (Elgato Wave:XLR)" | Out-Host
```

Discord has an audio session on a device once it has played there, and keeps
it, playing or silent, for as long as it runs. Unpicking a device unmutes
Discord's session there, if it has one at that moment. Windows also keeps a
mute for each app's exe and device, and starts that app's next session there
muted, even after the app restarts. So the watcher remembers every device it
has kept Discord muted on since it started. Once such a device is no longer
picked, by an untick, `--remove-device` or an edit of `settings.txt`, the
watcher unmutes Discord there, paused or not, for as long as it runs. It
unmutes each Discord session there as the device is let go or as the session
opens. When two Discord sessions open together, Windows can mute one of them
again right after that, so for 2 seconds after its first unmute of a session
the watcher unmutes it again if it finds it muted, at most twice more. Later
it tries again only when Windows did not apply the unmute. After that it
leaves the session alone, so a mute set there later, by hand in the volume
mixer, by `--once` or by another copy's watcher, stands until that Discord
session ends. Ticking the device again ends all this. The watcher then mutes
there again, or, while it is paused, unmutes Discord there until the pause
ends.

That does not reach a mute the running watcher never kept: one on a device
unpicked before the last sign-in, one on a device where Discord had no
session while it was picked since the watcher started, one on an app removed
from the list while its device was let go, and every one after an uninstall.
Discord then starts muted on that device until Discord updates, since the
mute belongs to one Discord exe and an update installs a new one. To end it
sooner, while Discord has a session on that device, tick and untick it in the
window, or run `--unmute --device "<name>"`. Neither does anything while
Discord has no session there.

If the watcher is stuck for 15 seconds while you unpick, the window and the
command warn that the mute may come back once.

`--remove-device` follows one rule, and so does unticking a row. With a device
name, it removes that name and every saved pattern that covers no other
connected device. A pattern that also covers another connected device stays,
the device stays picked, and the command names the pattern. If the device is
not connected and such a pattern covers it, nothing is removed. With a
pattern, only the saved entry with exactly that text goes. A pattern that
besides the named device covers only unplugged devices is removed too.

The window and `--list` show every active playback device. A saved device that
is unplugged stays in the list as not connected, so you can still unpick it.
Endpoints Windows lists as unplugged or disabled are not shown until they are
active again.

To save the picks at install without the window, pass them. Both options
repeat. An install without them keeps the saved picks. If `settings.txt`
cannot be read, the install stops before it changes anything, and a running
watcher keeps running.

```powershell
.\DiscordStreamMute.exe --install --device "Headphones (*My Headset)" --app Discord
```

`--list`, `--once`, `--unmute` and `--status` also take `--device` and `--app`,
and then use them for that run only.

## Watch out

This assumes Discord's own output device is Wave Link's `Voice chat` channel.
If Discord is ever pointed straight at one of the picked devices, for example
the Arctis, the watcher mutes voice chat itself. Pause muting first in that
case.

For the same reason, do not pick `Voice chat (Elgato Virtual Audio)`. With it
picked you no longer hear the call. The window marks that device and turns to
"Check this" when it is picked, `--list` marks it, and `--add-device` warns.

A pause never survives a sign-in. After a restart the watcher is muting again,
whatever it was doing before.

## How it works

One exe runs as two processes. The watcher (`--watch`) talks to the Windows
Core Audio API directly through COM: `IMMDeviceEnumerator` to find the
playback devices, `IAudioSessionManager2` and `IAudioSessionNotification` to
hear about new audio sessions, and `ISimpleAudioVolume` to mute them. It owns
the pause, the tray icon and a hidden control window that answers the window
and the commands. It never loads WinForms, and the build fails if the code
under `src\core` refers to it.

The window (`src\ui`) is WinForms. It reads `settings.txt` and the audio
sessions itself once a second, so a row shows what Windows reports and not
what the watcher believes.

There are no dependencies beyond the .NET Framework that is part of Windows 10
and 11.

## Checking a build

`.\build.ps1` builds the exe. `.\build.ps1 -Test` also builds the test exes.
Each check below exits with a code other than 0 when it fails. None opens a
window on a screen or takes focus, and none changes the installed copy or
Discord.

| Check | What it proves |
|---|---|
| `.\tools\verify.ps1 -Unit` | Every status sentence, row state and button, from fixtures, and the window's world over scratch copies of `settings.txt`, with Windows audio made to fail. Also that this table has a row for every check `verify.ps1` has, and that two runs can sweep stale tray entries at the same time. |
| `.\tools\verify.ps1 -Shots` | The window's pixels for every state, dark and light, at 100% and 150%. |
| `.\tools\verify.ps1 -Soak` | One window through thousands of snapshots, theme and DPI changes and 40 open and close cycles, failing when GDI or USER objects, private bytes or threads keep growing. |
| `.\tools\verify.ps1 -Live` | The built exe end to end from a scratch copy: its watcher, its window driven through MSAA, and a silent probe in Discord's place. |
| `.\tools\verify.ps1 -Memory` | The watcher's private memory against that of the commit `tools\baseline-memory.txt` names, built again and run beside it, and that it loaded neither WinForms nor System.Drawing. |
| `.\tests\core\prove.ps1` | The watcher, pause, the tray, install, upgrade and uninstall in sandbox folders. |

Run one check at a time. Two runs at once on one PC disturb each other's
timing.

## Publishing a release

Bump the version in `src/Program.cs`, commit, push, then run
`.\build.ps1 -Release`. It builds the exe and publishes it as a GitHub release.

## License

MIT. See [LICENSE](LICENSE).
