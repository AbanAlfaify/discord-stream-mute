using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DiscordStreamMute
{
    internal static partial class Program
    {
        private static Settings OneShot(List<string> devices, List<string> apps)
        {
            Settings settings = SettingsFile.Load(SettingsFile.DefaultPath);
            if (devices.Count > 0) settings.Devices = devices;
            if (apps.Count > 0) settings.Apps = apps;
            return settings;
        }

        // ---- Command line modes ---------------------------------------------

        private static string FormatSession(SessionInfo s)
        {
            return string.Format("{0,-22} pid {1,-7} {2,-9} {3,3}%  {4}", s.App, s.ProcessId, s.State, s.Volume, s.Muted ? "muted" : "NOT muted");
        }

        private static int CompareSessions(SessionInfo a, SessionInfo b)
        {
            int byName = string.Compare(a.App, b.App, StringComparison.OrdinalIgnoreCase);
            return byName != 0 ? byName : a.ProcessId.CompareTo(b.ProcessId);
        }

        private static void ShowList(StringBuilder o, Settings settings, string notConnected)
        {
            List<SessionInfo> sessions = Audio.Scan(settings, Audio.ActionReport);
            o.AppendLine("Playback devices and the apps on them. [x] marks what gets muted.");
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
                o.AppendLine((device.Picked ? "[x] " : "[ ] ") + device.Name + (device.VoiceChat ? "   (the call itself plays here: leave it unpicked)" : ""));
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
            PickResult result = DevicePicker.SetPicked(name, picked);
            string entries = string.Join(" | ", result.Entries.ToArray());
            string covering = string.Join(" | ", result.CoveredBy.ToArray());

            switch (result.Outcome)
            {
                case PickOutcome.Picked:
                    o.AppendLine("Picked: " + entries);
                    foreach (DeviceInfo d in result.Devices)
                    {
                        if (!d.Connected) o.AppendLine("    not connected right now, muted once it connects");
                        else if (!string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) o.AppendLine("    covers " + d.Name);
                    }
                    break;
                case PickOutcome.AlreadyPicked:
                    o.AppendLine("Already picked: " + name);
                    if (!string.Equals(covering, name, StringComparison.OrdinalIgnoreCase)) o.AppendLine("    covered by " + covering + " in " + SettingsFile.FileName);
                    break;
                case PickOutcome.NotPicked:
                    o.AppendLine("Nothing saved covers \"" + name + "\". Saved devices:");
                    foreach (string saved in SettingsFile.Load(SettingsFile.DefaultPath).Devices) o.AppendLine("    " + saved);
                    break;
                case PickOutcome.Unpicked:
                case PickOutcome.StillCovered:
                    if (entries.Length > 0) o.AppendLine("Unpicked: " + entries);
                    foreach (SessionInfo s in result.Unmuted) o.AppendLine("    unmuted " + s.App + " (pid " + s.ProcessId + ") on " + s.Device);
                    if (result.Outcome == PickOutcome.Unpicked && result.Unmuted.Count == 0) o.AppendLine("    nothing to unmute");
                    if (result.Outcome == PickOutcome.StillCovered)
                    {
                        o.AppendLine("Still picked: " + name + " is covered by the pattern " + covering + " in " + SettingsFile.FileName + ", which also covers other devices.");
                        o.AppendLine("    Edit " + SettingsFile.DefaultPath + " to change the pattern.");
                    }
                    if (result.WatcherBusy)
                    {
                        o.AppendLine("Warning: the watcher did not finish its pass in " + DevicePicker.UnpickWaitMs / 1000 + " seconds, so it may mute Discord there once more.");
                        o.AppendLine("    If it stays muted: --unmute --device \"" + name + "\"");
                    }
                    break;
            }

            foreach (DeviceInfo d in result.Devices)
            {
                if (!d.VoiceChat) continue;
                o.AppendLine("Warning: Discord plays the call itself on " + d.Name + ". With it picked, you no longer hear voice chat.");
                o.AppendLine("    Undo with --remove-device \"" + name + "\"");
            }
        }

        private static void ShowStatus(StringBuilder o, Settings settings, string notConnected)
        {
            List<Process> watchers = OtherInstances();
            if (watchers.Count == 0) o.AppendLine("Watcher:      not running");
            foreach (Process p in watchers)
            {
                p.Refresh();
                o.AppendLine(string.Format("Watcher:      running (pid {0}, {1:0.0} MB in RAM, {2:0.0} MB private)", p.Id, p.WorkingSet64 / 1048576.0, p.PrivateMemorySize64 / 1048576.0));
            }
            o.AppendLine("Login entry:  " + (File.Exists(StartupLnk) ? StartupLnk : "not installed"));
            o.AppendLine("Settings:     " + SettingsFile.DefaultPath);
            o.AppendLine();
            Act(o, settings, Audio.ActionReport, notConnected);

            string log = File.Exists(InstalledLog) ? InstalledLog : LogPath;
            if (File.Exists(log))
            {
                string[] lines = File.ReadAllLines(log);
                o.AppendLine();
                o.AppendLine("Recent log:");
                for (int i = Math.Max(0, lines.Length - 8); i < lines.Length; i++) o.AppendLine("    " + lines[i]);
            }
        }

        private static void ShowHelp(StringBuilder o)
        {
            o.AppendLine(Title);
            o.AppendLine();
            o.AppendLine("  (no option)   Install (copy to " + InstallDir + ", run at every login, start now).");
            o.AppendLine("  --watch       Run the watcher. This is what the login entry does.");
            o.AppendLine("  --install     Same as no option.");
            o.AppendLine("  --status      Watcher, login entry, current mute state, recent log.");
            o.AppendLine("  --list        Every playback device and the apps on it, plus saved devices that are not connected.");
            o.AppendLine("  --add-device \"<name or pattern>\"      Pick a device to mute on.");
            o.AppendLine("  --remove-device \"<name or pattern>\"   Unpick it and unmute the apps on it once.");
            o.AppendLine("  --once        Mute once and exit.");
            o.AppendLine("  --stop        Stop the watcher until the next login.");
            o.AppendLine("  --unmute      Unmute on the target devices (use --stop first).");
            o.AppendLine("  --uninstall   Stop the watcher, unmute on the picked devices, remove the login entry and files.");
            o.AppendLine();
            o.AppendLine("  What gets muted is saved in " + SettingsFile.DefaultPath + ".");
            o.AppendLine("  --device \"<pattern>\" and --app <name> go with --install to save them there,");
            o.AppendLine("  or with --list, --once, --unmute and --status to use them for that run only.");
        }

        // Writes to the pipe or file when output is redirected, to the parent
        // terminal when there is one, and to a message box otherwise.
        private static void Print(string text)
        {
            IntPtr handle = GetStdHandle(-11);
            bool redirected = handle != IntPtr.Zero && handle != new IntPtr(-1) && GetFileType(handle) != 0;
            if (!redirected)
            {
                if (!AttachConsole(-1))
                {
                    MessageBoxW(IntPtr.Zero, text, Title, 0x40);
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
