// Discord Stream Mute
//
// Keeps Discord muted on the playback devices you pick, so friends do not hear
// themselves and your mic while you screen share with Wave Link running.
// Windows tells this program the moment an app opens audio on those devices,
// so it sits idle in between. A slow safety scan catches anything that was
// missed.
//
// Build (the compiler ships with Windows, nothing to install):
//   .\build.ps1
//
// Usage:
//   DiscordStreamMute.exe               Open the window. From a copy that is not installed: install first (copy to %LOCALAPPDATA%\DiscordStreamMute, run at every login, start now). Same as double-clicking.
//   DiscordStreamMute.exe --install     Install or upgrade without opening the window, and print what was set up.
//   DiscordStreamMute.exe --window      Open the window of this copy without installing it.
//   DiscordStreamMute.exe --watch       Run the watcher (this is what the login entry does).
//   DiscordStreamMute.exe --status      Watcher, login entry, whether settings.txt can be used, current mute state, recent log.
//   DiscordStreamMute.exe --list        Every playback device and the apps on it, plus saved devices that are not connected.
//   DiscordStreamMute.exe --add-device "<name or pattern>"      Pick a device to mute on.
//   DiscordStreamMute.exe --remove-device "<name or pattern>"   Unpick it and unmute the apps on it once.
//   DiscordStreamMute.exe --pause       Unmute on the picked devices and stop muting until --resume or the next sign-in.
//   DiscordStreamMute.exe --resume      Mute again after --pause.
//   DiscordStreamMute.exe --once        Mute once and exit.
//   DiscordStreamMute.exe --stop        Stop the watcher until the next login.
//   DiscordStreamMute.exe --unmute      Unmute Discord on the target devices (use --pause or --stop first).
//   DiscordStreamMute.exe --uninstall   Stop the watcher, unmute on the picked devices, remove the shortcuts and files.
//
// What gets muted lives in settings.txt next to the exe (for the installed copy,
// %LOCALAPPDATA%\DiscordStreamMute\settings.txt). It starts with nothing
// picked. The watcher applies edits to it within a second.
// --add-device and --remove-device edit it. Add --device "<pattern>" or --app <name>
// (both repeatable) to --install to save them there, or to --list, --once, --unmute
// and --status to use them for that run only.
//
// In a terminal, end the commands that print something with "| Out-Host"
// (PowerShell) or "| more" (cmd).

using System;
using System.Reflection;
using System.Runtime.CompilerServices;

[assembly: AssemblyTitle(DiscordStreamMute.App.Title)]
[assembly: AssemblyDescription(DiscordStreamMute.App.Description)]
[assembly: AssemblyProduct(DiscordStreamMute.App.Title)]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]

namespace DiscordStreamMute
{
    internal static class Program
    {
        // The watcher's audio calls belong on a multithreaded thread. The
        // window starts its own thread for its user interface.
        [MTAThread]
        private static int Main(string[] args)
        {
            Arguments a = Arguments.Parse(args);
            if (a.Mode == "watch")
            {
                Watcher.Run();
                return 0;
            }
            if (a.Mode == "window") return OpenWindow();
            if (a.Mode == "open")
            {
                if (Instance.Self.IsInstalled) return OpenWindow();
                try
                {
                    Setup.Install(Instance.Installed, Instance.Self.ExePath, a.Devices, a.Apps);
                    Setup.StartWindow(Instance.Installed);
                    return 0;
                }
                catch (Exception ex)
                {
                    Cli.Print("Error: " + ex.Message + Environment.NewLine);
                    return 1;
                }
            }
            return Cli.Run(a);
        }

        // Its own method, never inlined: the watcher runs Main, and must not
        // load the window's libraries by doing so.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int OpenWindow()
        {
            Instance self = Instance.Self;
            return MainWindow.Run(new LiveWorld(self), self.WindowMutex, self.WindowShowEvent);
        }
    }
}
