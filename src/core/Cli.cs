using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DiscordStreamMute
{
    internal sealed class Arguments
    {
        // "open" stands for no option: a double-click, or the Start menu.
        public string Mode = "open";
        public string PickTarget;
        public List<string> Devices = new List<string>();
        public List<string> Apps = new List<string>();

        public static Arguments Parse(string[] args)
        {
            Arguments a = new Arguments();
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i].ToLowerInvariant();
                if (arg == "--device" && i + 1 < args.Length) a.Devices.Add(Audio.CleanName(args[++i]));
                else if (arg == "--app" && i + 1 < args.Length) a.Apps.Add(args[++i]);
                else if ((arg == "--add-device" || arg == "--remove-device") && i + 1 < args.Length)
                {
                    a.Mode = arg.Substring(2);
                    a.PickTarget = args[++i];
                }
                else if (arg.StartsWith("--")) a.Mode = arg.Substring(2);
                else a.Mode = "help";
            }
            return a;
        }
    }

    // The commands that print something and exit. Each acts on the copy it is
    // run from: its settings.txt and its watcher. Only --install and
    // --uninstall reach for the installed copy.
    internal static class Cli
    {
        public static int Run(Arguments a)
        {
            StringBuilder output = new StringBuilder();
            string notConnected = a.Devices.Count == 0 ? "(saved, not connected)" : "(not connected)";
            int exitCode = 0;
            bool usedThisCopy = true;
            try
            {
                switch (a.Mode)
                {
                    case "list": ShowList(output, OneShot(a, output, null), notConnected); break;
                    case "once":
                        Settings once = OneShot(a, output, null);
                        if (once == null)
                        {
                            exitCode = 1;
                            break;
                        }
                        if (WatcherLink.Send(WatcherRequest.Query) == WatcherStatus.Paused && WatcherActsOn(a.Devices))
                        {
                            output.AppendLine("Warning: the watcher is paused and may unmute Discord again. Use --resume first.");
                        }
                        Act(output, once, Audio.ActionMute, notConnected);
                        break;
                    case "unmute":
                        Settings unmute = OneShot(a, output, null);
                        if (unmute == null)
                        {
                            exitCode = 1;
                            break;
                        }
                        WatcherStatus watcher = WatcherLink.Send(WatcherRequest.Query);
                        if (watcher != WatcherStatus.NotRunning && watcher != WatcherStatus.Paused && WatcherActsOn(a.Devices))
                        {
                            output.AppendLine("Warning: the watcher is running and will mute Discord again within seconds. Use --pause or --stop first.");
                        }
                        Act(output, unmute, Audio.ActionUnmute, notConnected);
                        break;
                    case "status": ShowStatus(output, a, notConnected); break;
                    case "add-device": PickDevice(output, a.PickTarget, true); break;
                    case "remove-device": PickDevice(output, a.PickTarget, false); break;
                    case "pause": exitCode = Ask(output, WatcherRequest.Pause); break;
                    case "resume": exitCode = Ask(output, WatcherRequest.Resume); break;
                    case "stop":
                        switch (Setup.StopWatcher(Instance.Self))
                        {
                            case StopResult.Stopped: output.AppendLine("Stopped the watcher. It starts again at the next login, or with --install."); break;
                            case StopResult.NotRunning: output.AppendLine("The watcher was not running."); break;
                            default:
                                output.AppendLine("The watcher is still running: it could not be stopped. It may have been started as administrator: run --stop from an administrator terminal.");
                                exitCode = 1;
                                break;
                        }
                        break;
                    case "install":
                        Setup.Describe(output, Setup.Install(Instance.Installed, Instance.Self.ExePath, a.Devices, a.Apps));
                        usedThisCopy = false;
                        break;
                    case "uninstall":
                        Setup.Uninstall(Instance.Installed, output);
                        usedThisCopy = false;
                        break;
                    default:
                        ShowHelp(output);
                        usedThisCopy = false;
                        break;
                }
            }
            catch (Exception ex)
            {
                output.AppendLine("Error: " + ex.Message);
                exitCode = 1;
            }
            if (usedThisCopy && !Instance.Self.IsInstalled)
            {
                output.AppendLine();
                output.AppendLine("This is not the installed copy. It used " + Instance.Self.SettingsPath + " and the watcher started from that folder.");
            }
            Print(output.ToString());
            return exitCode;
        }

        // The saved settings, with --device and --app in their place for this
        // run. Null when settings.txt cannot be used and no --device stands
        // in for it: nothing can be said about what is picked then, and the
        // output says why, as the window does, and what the watcher keeps,
        // from its answer (watcher, or a query when that is null).
        private static Settings OneShot(Arguments a, StringBuilder o, WatcherStatus? watcher)
        {
            Settings settings;
            string why;
            if (!SettingsFile.TryRead(Instance.Self.SettingsPath, out settings, out why))
            {
                if (a.Devices.Count == 0)
                {
                    bool missing = !File.Exists(Instance.Self.SettingsPath);
                    o.AppendLine("The settings file cannot be used: " + why + ". " + Keeps(watcher ?? WatcherLink.Send(WatcherRequest.Query)) + " "
                        + (missing ? "Put it back, or --add-device to start a new one with only that device picked." : SettingsFile.FixHint));
                    return null;
                }
                settings = SettingsFile.Defaults();
            }
            if (a.Devices.Count > 0) settings.Devices = a.Devices;
            if (a.Apps.Count > 0) settings.Apps = a.Apps;
            return settings;
        }

        // A running watcher keeps the picks it last read while settings.txt
        // cannot be used. One that started on an unusable file never read any
        // and applies none, so nothing is said about muting.
        private static string Keeps(WatcherStatus watcher)
        {
            switch (watcher)
            {
                case WatcherStatus.NotRunning: return "No watcher is running.";
                case WatcherStatus.NotResponding: return "The watcher does not answer.";
                default: return "The running watcher keeps the picks it last read from the file, or none if it never could read it.";
            }
        }

        // Whether the watcher acts on a device of this run: one settings.txt
        // picks. Muting, it mutes there and undoes --unmute. Paused, it
        // unmutes there and may undo --once. False for devices given with
        // --device that nothing saved covers. Whether it let a device go, and
        // so unmutes there, is not known here.
        private static bool WatcherActsOn(List<string> oneRunDevices)
        {
            if (oneRunDevices.Count == 0) return true;

            Settings saved;
            string problem;
            if (!SettingsFile.TryRead(Instance.Self.SettingsPath, out saved, out problem)) return true;
            List<DeviceInfo> rows = DevicePicker.List(saved);
            return rows.Exists(delegate(DeviceInfo row) { return row.Picked && Audio.MatchesAny(oneRunDevices, row.Name); });
        }

        private static string FormatSession(SessionInfo s)
        {
            return string.Format("{0,-22} pid {1,-7} {2,-9} {3,3}%  {4}", s.App, s.ProcessId, s.State, s.Volume, s.Muted ? "muted" : "NOT muted");
        }

        private static int CompareSessions(SessionInfo a, SessionInfo b)
        {
            int byName = string.Compare(a.App, b.App, StringComparison.OrdinalIgnoreCase);
            return byName != 0 ? byName : a.ProcessId.CompareTo(b.ProcessId);
        }

        // Null settings: settings.txt cannot be used, so what is picked is not
        // known, and nothing is marked.
        private static void ShowList(StringBuilder o, Settings settings, string notConnected)
        {
            bool marks = settings != null;
            if (!marks) settings = new Settings();
            List<SessionInfo> sessions = Audio.Scan(settings, Audio.ActionReport);
            o.AppendLine(marks ? "Playback devices and the apps on them. [x] marks what gets muted." : "Playback devices and the apps on them.");
            o.AppendLine();
            foreach (DeviceInfo device in DevicePicker.List(settings))
            {
                string id = device.Id;
                if (!device.Connected)
                {
                    o.AppendLine("[x] " + device.Name + "   " + notConnected);
                    o.AppendLine();
                    continue;
                }
                o.AppendLine((marks ? (device.Picked ? "[x] " : "[ ] ") : "") + device.Name + (device.VoiceChat ? "   (the call itself plays here: leave it unpicked)" : ""));
                List<SessionInfo> mine = sessions.FindAll(delegate(SessionInfo s) { return s.DeviceId == id; });
                mine.Sort(CompareSessions);
                if (mine.Count == 0) o.AppendLine("        (no app sessions)");
                foreach (SessionInfo s in mine)
                {
                    o.AppendLine("    " + (device.Picked && s.TargetApp ? "[x] " : "    ") + FormatSession(s));
                }
                o.AppendLine();
            }
        }

        private static void Act(StringBuilder o, Settings settings, int action, string notConnected)
        {
            List<DeviceInfo> targets = DevicePicker.List(settings).FindAll(delegate(DeviceInfo d) { return d.Picked; });
            if (targets.Count == 0)
            {
                o.AppendLine("No devices picked. Use --list to see the device names and --add-device to pick one.");
                return;
            }
            List<SessionInfo> hits = Audio.Scan(settings, action).FindAll(delegate(SessionInfo s) { return s.TargetApp; });
            hits.Sort(CompareSessions);
            foreach (DeviceInfo target in targets)
            {
                if (!target.Connected)
                {
                    o.AppendLine(target.Name + "   " + notConnected);
                    continue;
                }
                string id = target.Id;
                o.AppendLine(target.Name);
                List<SessionInfo> mine = hits.FindAll(delegate(SessionInfo s) { return s.DeviceId == id; });
                if (mine.Count == 0) o.AppendLine("    no " + string.Join(" / ", settings.Apps.ToArray()) + " session here right now");
                foreach (SessionInfo s in mine)
                {
                    string note = "";
                    if (s.Changed) note = action == Audio.ActionUnmute ? "   <- unmuted just now" : "   <- muted just now";
                    o.AppendLine("    " + FormatSession(s) + note);
                }
            }
        }

        private static void PickDevice(StringBuilder o, string name, bool picked)
        {
            name = Audio.CleanName(name ?? "");
            if (name.Length == 0)
            {
                throw new InvalidOperationException("--add-device and --remove-device need a device name or pattern. Use --list to see the names.");
            }
            // A pick starts a missing settings.txt again, once it can be
            // saved. An unpick has nothing to take out of one, and says so.
            PickResult result = DevicePicker.SetPicked(Instance.Self, name, picked, picked ? SettingsFile.Defaults() : null);
            if (result.StartedFile) o.AppendLine(SettingsFile.FileName + " did not exist, so this started a new one with nothing else picked.");
            string entries = string.Join(" | ", result.Entries.ToArray());
            string covering = string.Join(" | ", result.CoveredBy.ToArray());

            switch (result.Outcome)
            {
                case PickOutcome.Picked:
                    o.AppendLine("Picked: " + entries);
                    foreach (DeviceInfo d in result.Devices)
                    {
                        const string later = "not connected right now, muted once it connects";
                        if (!string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) o.AppendLine("    covers " + d.Name + (d.Connected ? "" : " (" + later + ")"));
                        else if (!d.Connected) o.AppendLine("    " + later);
                    }
                    break;
                case PickOutcome.AlreadyPicked:
                    o.AppendLine("Already picked: " + name);
                    if (!string.Equals(covering, name, StringComparison.OrdinalIgnoreCase)) o.AppendLine("    covered by " + covering + " in " + SettingsFile.FileName);
                    break;
                case PickOutcome.NotPicked:
                    o.AppendLine("Nothing saved covers \"" + name + "\". Saved devices:");
                    foreach (string saved in SettingsFile.Load(Instance.Self).Devices) o.AppendLine("    " + saved);
                    break;
                case PickOutcome.Unpicked:
                case PickOutcome.StillCovered:
                    if (entries.Length > 0) o.AppendLine("Unpicked: " + entries);
                    foreach (SessionInfo s in result.Unmuted) o.AppendLine("    unmuted " + s.App + " (pid " + s.ProcessId + ") on " + s.Device);
                    if (result.Outcome == PickOutcome.Unpicked) SayCovered(o, result);
                    foreach (SessionInfo s in result.StillMuted)
                    {
                        o.AppendLine("Warning: Windows did not unmute " + s.App + " (pid " + s.ProcessId + ") on " + s.Device + ", so it is still muted there.");
                        o.AppendLine("    To try again: --unmute --device \"" + s.Device + "\" --app \"" + s.App + "\"");
                    }
                    if (result.UnmuteFailure != null)
                    {
                        o.AppendLine("Warning: could not unmute (" + result.UnmuteFailure.Message + "), so Discord may still be muted there.");
                        o.AppendLine((Audio.DidNotAnswer(result.UnmuteFailure) ? "    Once Windows audio answers, while Discord plays there: " : "    To unmute it, while Discord plays there: ") + "--unmute --device \"" + name + "\"");
                    }
                    if (result.Outcome == PickOutcome.StillCovered)
                    {
                        o.AppendLine("Still picked: " + name + " is covered by the pattern " + covering + " in " + SettingsFile.FileName + ", which also covers other devices.");
                        o.AppendLine("    Edit " + Instance.Self.SettingsPath + " to change the pattern.");
                    }
                    // A device picked again is muted by the next pass, as it should be.
                    bool unpicked = result.Covered.Exists(delegate(CoveredDevice c) { return c.State == CoveredState.Looked || c.State == CoveredState.NotLooked; });
                    if (result.WatcherBusy && unpicked)
                    {
                        o.AppendLine("Warning: the watcher did not finish its pass in " + DevicePicker.UnpickWaitMs / 1000 + " seconds, so it may mute Discord there once more. Its next pass unmutes it again.");
                        o.AppendLine("    If it stays muted, while Discord plays there: --unmute --device \"" + name + "\"");
                    }
                    break;
            }

            foreach (DeviceInfo d in result.Devices)
            {
                if (!d.VoiceChat) continue;
                o.AppendLine("Warning: Discord plays the call itself on " + d.Name + ". With it picked, you no longer hear voice chat.");
                foreach (string entry in d.CoveredBy)
                {
                    if (!string.Equals(entry, name, StringComparison.OrdinalIgnoreCase))
                    {
                        o.AppendLine("    It is picked by the pattern " + entry + ": edit " + SettingsFile.FileName + " to change it, or --remove-device \"" + entry + "\"");
                    }
                    else if (result.Outcome == PickOutcome.Picked) o.AppendLine("    Undo with --remove-device \"" + name + "\"");
                    else o.AppendLine("    Unpick it with --remove-device \"" + name + "\"");
                }
            }
        }

        // What the unpick did on each connected device the removed entries
        // covered. Only an unmute that looked can say what is there, and not
        // while the watcher was busy: its pass may still mute there.
        private static void SayCovered(StringBuilder o, PickResult result)
        {
            if (result.Covered.Count == 0) o.AppendLine("    nothing to unmute");
            List<string> said = new List<string>();
            foreach (CoveredDevice covered in result.Covered)
            {
                string name = covered.Device.Name;
                Predicate<string> same = delegate(string other) { return string.Equals(other, name, StringComparison.OrdinalIgnoreCase); };
                Predicate<SessionInfo> there = delegate(SessionInfo s) { return same(s.Device); };
                // Windows can list two devices under one clean name.
                if (said.Exists(same)) continue;
                said.Add(name);
                if (covered.State == CoveredState.StillPicked) o.AppendLine("    " + name + " is still picked, so nothing was unmuted there");
                else if (covered.State == CoveredState.PickedAgain) o.AppendLine("    " + name + " is picked again, so nothing was unmuted there");
                else if (covered.State == CoveredState.Looked && !result.WatcherBusy && !result.Unmuted.Exists(there) && !result.StillMuted.Exists(there))
                {
                    o.AppendLine("    no muted session on " + name + " right now");
                }
            }
        }

        private static int Ask(StringBuilder o, WatcherRequest request)
        {
            WatcherStatus status = WatcherLink.Send(request);
            if (request == WatcherRequest.Pause && status == WatcherStatus.Muting)
            {
                o.AppendLine("Not paused: Windows did not unmute everything, so muting goes on. --status shows the log.");
                return 1;
            }
            if (request == WatcherRequest.Pause && status == WatcherStatus.Failing)
            {
                o.AppendLine("Not paused: the pause did not go through, and the watcher is not working. --status shows why.");
                return 1;
            }
            switch (status)
            {
                case WatcherStatus.Paused:
                    o.AppendLine("Paused. The watcher mutes nothing until --resume, or until it starts again at the next sign-in. --status shows what is muted on the picked devices.");
                    return 0;
                case WatcherStatus.Muting:
                    o.AppendLine("Muting. Discord stays muted on the picked devices.");
                    return 0;
                case WatcherStatus.Failing:
                    o.AppendLine("The watcher is running, but muting is not working. --status shows the log.");
                    return 1;
                case WatcherStatus.NotResponding:
                    o.AppendLine("The watcher is not responding. --stop ends it. One that was started as administrator answers only an administrator terminal.");
                    return 1;
                default:
                    o.AppendLine("The watcher is not running.");
                    return 1;
            }
        }

        private static void ShowStatus(StringBuilder o, Arguments a, string notConnected)
        {
            Instance me = Instance.Self;
            WatcherStatus status = WatcherLink.Send(WatcherRequest.Query);
            string state;
            switch (status)
            {
                case WatcherStatus.Muting: state = "running, muting"; break;
                case WatcherStatus.Paused: state = "running, paused: mutes nothing until --resume or the next sign-in"; break;
                case WatcherStatus.Failing: state = "running, not working: the log below says why"; break;
                case WatcherStatus.NotResponding: state = "not responding: --stop ends it (from an administrator terminal, if it was started as administrator)"; break;
                default: state = "not running"; break;
            }
            o.AppendLine("Watcher:      " + state + Memory(WatcherLink.ProcessId(me)));

            if (!LoginEntry.Exists(me)) o.AppendLine("Login entry:  " + (File.Exists(me.StartMenuLink) ? "off" : "not installed"));
            else o.AppendLine("Login entry:  " + me.StartupLink + (LoginEntry.IsOn(me) ? "" : "   (turned off in Windows' startup apps)"));
            o.AppendLine("Settings:     " + me.SettingsPath);
            o.AppendLine();
            Settings settings = OneShot(a, o, status);
            if (settings != null) Act(o, settings, Audio.ActionReport, notConnected);

            if (File.Exists(me.LogPath))
            {
                string[] lines = Log.Read(me);
                o.AppendLine();
                o.AppendLine("Recent log:");
                for (int i = Math.Max(0, lines.Length - 8); i < lines.Length; i++) o.AppendLine("    " + lines[i]);
            }
        }

        private static string Memory(int pid)
        {
            if (pid == 0) return "";
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    return string.Format(" (pid {0}, {1:0.0} MB in RAM, {2:0.0} MB private)", p.Id, p.WorkingSet64 / 1048576.0, p.PrivateMemorySize64 / 1048576.0);
                }
            }
            catch { return ""; }
        }

        private static void ShowHelp(StringBuilder o)
        {
            o.AppendLine(App.Title);
            o.AppendLine();
            o.AppendLine("  (no option)   Open the window. From a copy that is not installed: install it first");
            o.AppendLine("                (copy to " + Instance.Installed.Dir + ", run at every login, start now).");
            o.AppendLine("  --install     Install or upgrade without opening the window, and print what was set up.");
            o.AppendLine("  --window      Open the window of this copy without installing it.");
            o.AppendLine("  --watch       Run the watcher. This is what the login entry does.");
            o.AppendLine("  --status      Watcher, login entry, whether settings.txt can be used, current mute state, recent log.");
            o.AppendLine("  --list        Every playback device and the apps on it, plus saved devices that are not connected.");
            o.AppendLine("  --add-device \"<name or pattern>\"      Pick a device to mute on.");
            o.AppendLine("  --remove-device \"<name or pattern>\"   Unpick it, and unmute the apps where they play on it now.");
            o.AppendLine("  --pause       Unmute on the picked devices, and mute nothing until --resume or the next sign-in.");
            o.AppendLine("  --resume      Mute again after --pause.");
            o.AppendLine("  --once        Mute once and exit.");
            o.AppendLine("  --stop        Stop the watcher until the next login.");
            o.AppendLine("  --unmute      Unmute on the target devices (use --pause or --stop first).");
            o.AppendLine("  --uninstall   Stop the watcher, unmute where the apps play on the picked devices, remove the shortcuts and files.");
            o.AppendLine();
            o.AppendLine("  What gets muted is saved in " + Instance.Self.SettingsPath + ".");
            o.AppendLine("  --device \"<pattern>\" and --app <name> go with --install to save them there,");
            o.AppendLine("  or with --list, --once, --unmute and --status to use them for that run only.");
        }

        // Writes to the pipe or file when output is redirected, to the parent
        // terminal when there is one, and to a message box otherwise.
        public static void Print(string text)
        {
            IntPtr handle = GetStdHandle(-11);
            bool redirected = handle != IntPtr.Zero && handle != new IntPtr(-1) && GetFileType(handle) != 0;
            if (!redirected)
            {
                if (!AttachConsole(-1))
                {
                    MessageBoxW(IntPtr.Zero, text, App.Title, 0x40);
                    return;
                }
                text = Environment.NewLine + text;
            }
            using (Stream stdout = Console.OpenStandardOutput())
            {
                byte[] bytes = Encoding.UTF8.GetBytes(text);
                stdout.Write(bytes, 0, bytes.Length);
                stdout.Flush();
            }
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetStdHandle(int which);

        [DllImport("kernel32.dll")]
        private static extern uint GetFileType(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
    }
}
