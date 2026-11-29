// Discord Stream Mute
//
// Keeps Discord muted on the playback devices you pick (the Wave:XLR and Arctis
// until you pick others), so friends do not hear themselves and your mic while you
// screen share with Wave Link running. Windows tells this program the moment an
// app opens audio on those devices, so it sits idle in between. A slow safety
// scan catches anything that was missed.
//
// Build (the compiler ships with Windows, nothing to install):
//   .\build.ps1
//
// Usage:
//   DiscordStreamMute.exe               Install (copy to %LOCALAPPDATA%\DiscordStreamMute, run at every login, start now). Same as double-clicking.
//   DiscordStreamMute.exe --watch       Run the watcher (this is what the login entry does).
//   DiscordStreamMute.exe --install     Same as no option.
//   DiscordStreamMute.exe --status      Watcher, login entry, current mute state, recent log.
//   DiscordStreamMute.exe --list        Every playback device and the apps on it, plus saved devices that are not connected.
//   DiscordStreamMute.exe --add-device "<name or pattern>"      Pick a device to mute on.
//   DiscordStreamMute.exe --remove-device "<name or pattern>"   Unpick it and unmute the apps on it once.
//   DiscordStreamMute.exe --once        Mute once and exit.
//   DiscordStreamMute.exe --stop        Stop the watcher until the next login.
//   DiscordStreamMute.exe --unmute      Unmute Discord on the target devices (use --stop first).
//   DiscordStreamMute.exe --uninstall   Stop the watcher, unmute on the picked devices, remove the login entry and files.
//
// What gets muted lives in settings.txt next to the exe (for the installed copy,
// %LOCALAPPDATA%\DiscordStreamMute\settings.txt). It is created from the built-in
// defaults when missing. The watcher applies edits to it within a second.
// --add-device and --remove-device edit it. Add --device "<pattern>" or --app <name>
// (both repeatable) to --install to save them there, or to --list, --once, --unmute
// and --status to use them for that run only.
//
// This program has no window. In a terminal, end the commands that print
// something with "| Out-Host" (PowerShell) or "| more" (cmd).

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

[assembly: AssemblyTitle("Discord Stream Mute")]
[assembly: AssemblyDescription(DiscordStreamMute.Program.Description)]
[assembly: AssemblyProduct("Discord Stream Mute")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace DiscordStreamMute
{
    internal static partial class Program
    {
        [MTAThread]
        private static int Main(string[] args)
        {
            string mode = "install";
            string pickTarget = null;
            List<string> devices = new List<string>();
            List<string> apps = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i].ToLowerInvariant();
                if (arg == "--device" && i + 1 < args.Length) devices.Add(Audio.CleanName(args[++i]));
                else if (arg == "--app" && i + 1 < args.Length) apps.Add(args[++i]);
                else if ((arg == "--add-device" || arg == "--remove-device") && i + 1 < args.Length)
                {
                    mode = arg.Substring(2);
                    pickTarget = args[++i];
                }
                else if (arg.StartsWith("--")) mode = arg.Substring(2);
                else mode = "help";
            }

            if (mode == "watch")
            {
                RunWatcher();
                return 0;
            }

            StringBuilder output = new StringBuilder();
            string notConnected = devices.Count == 0 ? "(saved, not connected)" : "(not connected)";
            int exitCode = 0;
            try
            {
                switch (mode)
                {
                    case "list": ShowList(output, OneShot(devices, apps), notConnected); break;
                    case "once": Act(output, OneShot(devices, apps), Audio.ActionMute, notConnected); break;
                    case "unmute":
                        if (OtherInstances().Count > 0)
                        {
                            output.AppendLine("Warning: the watcher is running and will mute Discord again within seconds. Use --stop first.");
                        }
                        Act(output, OneShot(devices, apps), Audio.ActionUnmute, notConnected);
                        break;
                    case "status": ShowStatus(output, OneShot(devices, apps), notConnected); break;
                    case "add-device": PickDevice(output, pickTarget, true); break;
                    case "remove-device": PickDevice(output, pickTarget, false); break;
                    case "stop":
                        output.AppendLine("Stopped " + StopOthers() + " watcher(s). It starts again at the next login, or with --install.");
                        break;
                    case "install": Install(output, devices, apps); break;
                    case "uninstall": Uninstall(output); break;
                    default: ShowHelp(output); break;
                }
            }
            catch (Exception ex)
            {
                output.AppendLine("Error: " + ex.Message);
                exitCode = 1;
            }
            Print(output.ToString());
            return exitCode;
        }
    }
}
