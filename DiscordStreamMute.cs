// Discord Stream Mute
//
// Keeps Discord muted on the playback devices you pick (the Wave:XLR and Arctis
// until you pick others), so friends do not hear themselves and your mic while you
// screen share with Wave Link running. Windows tells this program the moment an
// app opens audio on those devices, so it sits idle in between. A slow safety
// scan catches anything that was missed.
//
// Build (the compiler ships with Windows, nothing to install):
//   C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /platform:x64 /optimize+ /out:DiscordStreamMute.exe DiscordStreamMute.cs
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
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

[assembly: AssemblyTitle("Discord Stream Mute")]
[assembly: AssemblyDescription(DiscordStreamMute.Program.Description)]
[assembly: AssemblyProduct("Discord Stream Mute")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace DiscordStreamMute
{
    internal static class Program
    {
        // ---- Tuning ---------------------------------------------------------

        // Fallback check in case Windows did not send a notification.
        private const int SafetyScanSeconds = 5;

        // How often the notification hookup on each device is replaced with a
        // fresh one, in case the old one silently stopped working.
        private const int RenewMinutes = 10;

        // Extra checks shortly after a notification, in case the new session
        // was not listed yet on the first look.
        private static readonly int[] FollowUpDelaysMs = { 250, 1000 };

        // ---------------------------------------------------------------------

        private const string AppName = "DiscordStreamMute";
        private const string Title = "Discord Stream Mute";
        internal const string Description = "Keeps Discord muted on the playback devices you pick";

        private static readonly string SelfPath = Assembly.GetExecutingAssembly().Location;
        private static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
        private static readonly string InstalledExe = Path.Combine(InstallDir, AppName + ".exe");
        private static readonly string InstalledSource = Path.Combine(InstallDir, AppName + ".cs");
        private static readonly string InstalledLog = Path.Combine(InstallDir, AppName + ".log");
        private static readonly string InstalledSettings = Path.Combine(InstallDir, SettingsFile.FileName);
        private static readonly string StartupLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Title + ".lnk");
        private static readonly string LogPath = Path.Combine(Path.GetDirectoryName(SelfPath), AppName + ".log");

        // Kept in fields so the garbage collector cannot take them while the
        // watcher loop runs. A local that is never read again is collected, and
        // a collected mutex lets a second watcher start.
        private static Mutex watcherMutex;
        private static FileSystemWatcher settingsWatcher;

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

        // ---- Watcher --------------------------------------------------------

        private static void RunWatcher()
        {
            bool owned;
            watcherMutex = new Mutex(true, "Local\\" + AppName + ".Watcher", out owned);
            if (!owned) return; // a watcher is already running

            LiveSettings live = new LiveSettings(SettingsFile.DefaultPath, Log);
            Log("Watcher started (pid " + GetCurrentProcessId() + "). " + Describe(live.Current));

            AutoResetEvent signal = new AutoResetEvent(false);
            try
            {
                settingsWatcher = SettingsFile.Watch(live.FilePath, delegate
                {
                    live.MarkDirty();
                    signal.Set();
                });
            }
            catch (Exception ex)
            {
                Log("Cannot watch " + SettingsFile.FileName + " (" + ex.Message + "). Edits apply within " + SafetyScanSeconds + " seconds instead.");
            }
            SessionListener listener = new SessionListener(signal);
            Dictionary<string, Registration> registrations = new Dictionary<string, Registration>();

            string reason = "startup";
            string lastError = null;
            int followUp = -1;
            bool trimmed = false;

            while (true)
            {
                bool locked = PassLock.Enter(2000);
                try
                {
                    // Looked at first on every pass, so a pass never runs on
                    // settings older than the file.
                    string passReason = reason;
                    if (live.Refresh())
                    {
                        passReason = "settings changed";
                        Log("Settings changed. " + Describe(live.Current));
                    }
                    Settings settings = live.Current;
                    Audio.SyncRegistrations(settings.Devices, registrations, listener, TimeSpan.FromMinutes(RenewMinutes), Log);
                    foreach (SessionInfo s in Audio.Scan(settings, Audio.ActionMute))
                    {
                        if (s.Changed) Log("Muted " + s.App + " (pid " + s.ProcessId + ") on " + s.Device + " [" + passReason + "]");
                    }
                    lastError = null;
                }
                catch (Exception ex)
                {
                    if (ex.Message != lastError)
                    {
                        Log("Scan failed: " + ex.Message);
                        lastError = ex.Message;
                    }
                }
                finally
                {
                    if (locked) PassLock.Exit();
                }

                // Left alone, .NET lets the leftovers of every pass pile up for a
                // long time before it cleans up (measured: about 0.7 MB per
                // minute). Almost nothing here stays alive between passes, so
                // cleaning up after each one is cheap and keeps memory flat.
                GC.Collect();

                if (!trimmed)
                {
                    trimmed = true;
                    TrimMemory();
                }

                int wait = SafetyScanSeconds * 1000;
                if (followUp >= 0 && followUp < FollowUpDelaysMs.Length) wait = FollowUpDelaysMs[followUp++];
                else followUp = -1;

                if (signal.WaitOne(wait))
                {
                    reason = "session event";
                    followUp = 0;
                }
                else
                {
                    reason = followUp < 0 ? "safety scan" : "session event, follow-up";
                }
            }
        }

        // Startup code and data are not needed again, so hand that memory back.
        private static void TrimMemory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }

        private static void Log(string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message;
            try
            {
                FileInfo info = new FileInfo(LogPath);
                if (info.Exists && info.Length > 256 * 1024)
                {
                    string[] lines = File.ReadAllLines(LogPath);
                    int keep = Math.Min(lines.Length, 200);
                    string[] tail = new string[keep];
                    Array.Copy(lines, lines.Length - keep, tail, 0, keep);
                    File.WriteAllLines(LogPath, tail);
                }
                File.AppendAllText(LogPath, line + Environment.NewLine);
            }
            catch { }
        }

        private static string Describe(Settings settings)
        {
            return "Devices: " + string.Join(" | ", settings.Devices.ToArray()) + ". Apps: " + string.Join(", ", settings.Apps.ToArray()) + ".";
        }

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
            if (string.IsNullOrEmpty(name))
            {
                throw new InvalidOperationException("--add-device and --remove-device need a device name or pattern. Use --list to see the names.");
            }
            name = Audio.CleanName(name);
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

        private static void Install(StringBuilder o, List<string> devices, List<string> apps)
        {
            Directory.CreateDirectory(InstallDir);

            // Settled before anything is stopped or replaced, so a settings.txt
            // that cannot be used leaves the running watcher as it is.
            Settings settings;
            SettingsLock.Enter();
            try
            {
                string problem;
                settings = InstalledTargets(out problem);
                if (settings == null)
                {
                    throw new InvalidOperationException(InstalledSettings + ": " + problem + ". Nothing was installed or stopped. Fix the file, or delete it to restore the defaults, then install again.");
                }
                if (devices.Count > 0) settings.Devices = devices;
                if (apps.Count > 0) settings.Apps = apps;
                if (devices.Count > 0 || apps.Count > 0 || !File.Exists(InstalledSettings)) SettingsFile.Save(InstalledSettings, settings);
            }
            finally { SettingsLock.Exit(); }

            StopOthers();

            if (!SamePath(SelfPath, InstalledExe))
            {
                File.Copy(SelfPath, InstalledExe, true);
                string source = Path.ChangeExtension(SelfPath, ".cs");
                if (File.Exists(source)) File.Copy(source, InstalledSource, true);
            }

            CreateShortcut(StartupLnk, InstalledExe, "--watch", InstallDir, Description);

            // Start it through the shortcut, exactly the way Windows does at login.
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(explorer, "\"" + StartupLnk + "\"");

            Process started = null;
            for (int i = 0; i < 20 && started == null; i++)
            {
                Thread.Sleep(500);
                List<Process> running = OtherInstances();
                if (running.Count > 0) started = running[0];
            }

            List<string> matched = new List<string>();
            List<string> missing = new List<string>();
            foreach (DeviceInfo d in DevicePicker.List(settings))
            {
                if (d.Picked) (d.Connected ? matched : missing).Add(d.Name);
            }

            o.AppendLine(started != null
                ? "Discord Stream Mute is installed and running. It starts again at every login."
                : "Discord Stream Mute is installed, but the watcher did NOT start. Run --status in a terminal to see why.");
            o.AppendLine();
            if (matched.Count > 0)
            {
                o.AppendLine("Mutes Discord on:");
                foreach (string name in matched) o.AppendLine("    " + name);
            }
            else
            {
                o.AppendLine("None of its playback devices are connected right now. Run --list in a terminal to see this PC's device names.");
            }
            if (missing.Count > 0)
            {
                o.AppendLine();
                o.AppendLine("Not connected right now, muted once they connect:");
                foreach (string pattern in missing) o.AppendLine("    " + pattern);
            }
            o.AppendLine();
            o.AppendLine("Installed to: " + InstallDir);
        }

        private static void Uninstall(StringBuilder o)
        {
            List<string> notes = new List<string>();
            int stopped;
            SettingsLock.Enter();
            try
            {
                // Read first: once the files are gone, nothing knows which
                // devices were picked, and Discord would stay muted on them.
                string problem = null;
                bool installed = File.Exists(StartupLnk) || File.Exists(InstalledSettings);
                Settings settings = installed ? InstalledTargets(out problem) : null;

                stopped = StopOthers();
                try
                {
                    if (settings != null)
                    {
                        foreach (SessionInfo s in Audio.Scan(settings, Audio.ActionUnmute))
                        {
                            if (s.Changed) notes.Add("Unmuted " + s.App + " (pid " + s.ProcessId + ") on " + s.Device);
                        }
                    }
                }
                catch (Exception ex) { problem = ex.Message; }
                if (problem != null) notes.Add("Could not unmute (" + problem + "). Anything the watcher muted stays muted until that app restarts.");

                if (File.Exists(StartupLnk)) File.Delete(StartupLnk);
                foreach (string file in new string[] { InstalledLog, InstalledSettings, InstalledSettings + ".tmp", InstalledSource, InstalledExe })
                {
                    if (File.Exists(file) && !SamePath(file, SelfPath))
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
            }
            finally { SettingsLock.Exit(); }
            if (Directory.Exists(InstallDir) && Directory.GetFileSystemEntries(InstallDir).Length == 0) Directory.Delete(InstallDir);

            o.AppendLine("Stopped " + stopped + " watcher(s) and removed the login entry.");
            foreach (string note in notes) o.AppendLine(note);
            if (Directory.Exists(InstallDir)) o.AppendLine("Delete this folder to finish: " + InstallDir);
        }

        // What the installed copy mutes, or null and the problem when its
        // settings.txt cannot be used. Version 1.1.0 had no settings.txt and
        // kept custom targets in the login entry, as
        // --watch --device "X" --app "Y", so an install without the file is
        // read from there.
        private static Settings InstalledTargets(out string problem)
        {
            Settings settings;
            if (File.Exists(InstalledSettings)) return SettingsFile.TryRead(InstalledSettings, out settings, out problem) ? settings : null;

            problem = null;
            settings = SettingsFile.Defaults();
            List<string> devices = new List<string>();
            List<string> apps = new List<string>();
            List<string> arguments = SplitArguments(ShortcutArguments(StartupLnk));
            for (int i = 0; i + 1 < arguments.Count; i++)
            {
                if (arguments[i] == "--device") devices.Add(Audio.CleanName(arguments[++i]));
                else if (arguments[i] == "--app") apps.Add(arguments[++i]);
            }
            if (devices.Count > 0) settings.Devices = devices;
            if (apps.Count > 0) settings.Apps = apps;
            return settings;
        }

        private static List<string> SplitArguments(string text)
        {
            List<string> parts = new List<string>();
            StringBuilder part = new StringBuilder();
            bool quoted = false;
            foreach (char c in text + " ")
            {
                if (c == '"') quoted = !quoted;
                else if (c != ' ' || quoted) part.Append(c);
                else if (part.Length > 0)
                {
                    parts.Add(part.ToString());
                    part.Length = 0;
                }
            }
            return parts;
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

        // ---- Plumbing -------------------------------------------------------

        private static List<Process> OtherInstances()
        {
            List<Process> result = new List<Process>();
            int self = (int)GetCurrentProcessId();
            foreach (Process p in Process.GetProcessesByName(AppName))
            {
                if (p.Id != self) result.Add(p);
            }
            return result;
        }

        private static int StopOthers()
        {
            List<Process> others = OtherInstances();
            foreach (Process p in others)
            {
                try
                {
                    p.Kill();
                    p.WaitForExit(3000);
                }
                catch { }
            }
            return others.Count;
        }

        private static bool SamePath(string a, string b)
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }

        private static void CreateShortcut(string linkPath, string target, string arguments, string workingDirectory, string description)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(shellType);
            try
            {
                object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { linkPath });
                try
                {
                    Type linkType = link.GetType();
                    linkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
                    linkType.InvokeMember("Arguments", BindingFlags.SetProperty, null, link, new object[] { arguments });
                    linkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { workingDirectory });
                    linkType.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { description });
                    linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                }
                finally { Marshal.ReleaseComObject(link); }
            }
            finally { Marshal.ReleaseComObject(shell); }
        }

        // Empty when there is no shortcut or it cannot be read.
        private static string ShortcutArguments(string linkPath)
        {
            if (!File.Exists(linkPath)) return "";
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(shellType);
                try
                {
                    object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { linkPath });
                    try { return (string)link.GetType().InvokeMember("Arguments", BindingFlags.GetProperty, null, link, null) ?? ""; }
                    finally { Marshal.ReleaseComObject(link); }
                }
                finally { Marshal.ReleaseComObject(shell); }
            }
            catch { return ""; }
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
        private static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetStdHandle(int which);

        [DllImport("kernel32.dll")]
        private static extern uint GetFileType(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
    }

    // =========================================================================
    // Settings
    // =========================================================================

    // What gets muted. Devices are playback device names without Windows' counter
    // (see Audio.CleanName), where * stands for any run of characters and ? for
    // one. Apps are process names without .exe.
    internal sealed class Settings
    {
        public List<string> Devices = new List<string>();
        public List<string> Apps = new List<string>();

        // Lines the parser did not understand. Reported, never saved back.
        public List<string> Ignored = new List<string>();

        public bool SameTargets(Settings other)
        {
            return SameList(Devices, other.Devices) && SameList(Apps, other.Apps);
        }

        private static bool SameList(List<string> a, List<string> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }
    }

    // settings.txt: one "device = <pattern>" or "app = <name>" per line. Blank
    // lines and lines starting with # are skipped. Any other line is ignored and
    // listed in Settings.Ignored. Saving rewrites the whole file, so comments
    // added by hand do not survive a pick or unpick.
    internal static class SettingsFile
    {
        public const string FileName = "settings.txt";

        // Next to the running exe, like the log: the installed copy keeps its
        // settings in %LOCALAPPDATA%\DiscordStreamMute, a dev build in its own folder.
        public static readonly string DefaultPath = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), FileName);

        // Every device is optional: one that is unplugged or switched off is
        // skipped, and picked up again within a few seconds of coming back.
        public static Settings Defaults()
        {
            Settings settings = new Settings();
            settings.Devices.Add("Elgato Wave:XLR (Elgato Virtual Audio)");
            settings.Devices.Add("Headphones (Elgato Wave:XLR)");
            settings.Devices.Add("Headphones (Arctis Nova Pro Wireless)");
            settings.Apps.Add("Discord");
            return settings;
        }

        // A missing file is created from the defaults. A file that exists but
        // cannot be used throws, so nothing is overwritten by mistake.
        public static Settings Load(string path)
        {
            if (!File.Exists(path))
            {
                SettingsLock.Enter();
                try
                {
                    // Looked at again under the lock: another process may
                    // have created the file and picked into it meanwhile.
                    if (!File.Exists(path))
                    {
                        Settings seeded = Defaults();
                        Save(path, seeded);
                        return seeded;
                    }
                }
                finally { SettingsLock.Exit(); }
            }
            Settings settings;
            string problem;
            if (!TryRead(path, out settings, out problem))
            {
                throw new InvalidOperationException(path + ": " + problem + ". Fix it, or delete it to restore the defaults.");
            }
            return settings;
        }

        // An empty file counts as a problem: an editor that truncates before it
        // writes would otherwise look like "mute nothing". Saved files always
        // start with comments, so a deliberate empty list is never zero bytes.
        public static bool TryRead(string path, out Settings settings, out string problem)
        {
            settings = null;
            string text;
            try
            {
                // Shared, so an editor that still has the file open does not block this.
                using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
                {
                    text = reader.ReadToEnd();
                }
            }
            catch (FileNotFoundException) { problem = FileName + " does not exist"; return false; }
            catch (DirectoryNotFoundException) { problem = FileName + " does not exist"; return false; }
            catch (IOException ex) { problem = "cannot read " + FileName + " (" + ex.Message + ")"; return false; }
            catch (UnauthorizedAccessException ex) { problem = "cannot read " + FileName + " (" + ex.Message + ")"; return false; }

            if (text.Trim().Length == 0)
            {
                problem = FileName + " is empty";
                return false;
            }
            settings = Parse(text);
            problem = null;
            return true;
        }

        private static Settings Parse(string text)
        {
            Settings settings = new Settings();
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;

                int equals = line.IndexOf('=');
                string key = equals > 0 ? line.Substring(0, equals).Trim().ToLowerInvariant() : "";
                string value = equals > 0 ? line.Substring(equals + 1).Trim() : "";
                List<string> target = null;
                if (key == "device")
                {
                    target = settings.Devices;
                    value = Audio.CleanName(value);
                }
                else if (key == "app") target = settings.Apps;

                if (target == null || value.Length == 0) settings.Ignored.Add(line);
                else if (!target.Exists(delegate(string existing) { return string.Equals(existing, value, StringComparison.OrdinalIgnoreCase); })) target.Add(value);
            }
            return settings;
        }

        // Calls onChange from a thread-pool thread whenever the file is written,
        // replaced or deleted. Some editors fire several events for one save.
        public static FileSystemWatcher Watch(string path, Action onChange)
        {
            FileSystemWatcher watcher = new FileSystemWatcher(Path.GetDirectoryName(path), Path.GetFileName(path));
            watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime;
            FileSystemEventHandler changed = delegate(object sender, FileSystemEventArgs e) { onChange(); };
            watcher.Changed += changed;
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Renamed += delegate(object sender, RenamedEventArgs e) { onChange(); };
            watcher.EnableRaisingEvents = true;
            return watcher;
        }

        // Written to a temp file first, so a reader never sees half of it.
        public static void Save(string path, Settings settings)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("# Discord Stream Mute settings. The watcher applies edits to this file within a second.");
            text.AppendLine("# device = <playback device name>  As --list shows it: without the counter, such as \"2- \", that");
            text.AppendLine("#                                  Windows adds to some names. * is any run of characters, ? is one.");
            text.AppendLine("# app = <process name>             Without .exe.");
            text.AppendLine("# Other lines are ignored. Picking devices in the program rewrites this file, which drops added comments.");
            text.AppendLine();
            foreach (string device in settings.Devices) text.AppendLine("device = " + device);
            foreach (string app in settings.Apps) text.AppendLine("app = " + app);

            // Every writer stages through the same .tmp, so the lock is taken
            // here too, for a caller that saves without having read first.
            SettingsLock.Enter();
            try
            {
                string temp = path + ".tmp";
                File.WriteAllText(temp, text.ToString(), new UTF8Encoding(false));

                // File.Replace leaves a moment where the file does not exist.
                // This swaps it in one step, so the watcher never sees a gap.
                // Windows refuses the swap while any program has settings.txt
                // open, even just to read it, so a reader passing by is
                // waited out for half a second.
                int error = 0;
                bool busy = true;
                for (int attempt = 0; attempt < 20 && busy; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(25);
                    // 1 = MOVEFILE_REPLACE_EXISTING
                    if (MoveFileEx(temp, path, 1)) return;
                    error = Marshal.GetLastWin32Error();
                    // 5 = ERROR_ACCESS_DENIED, 32 = ERROR_SHARING_VIOLATION
                    busy = error == 5 || error == 32;
                }

                try { File.Delete(temp); } catch { }
                throw new IOException("Cannot save " + path + " (" + new System.ComponentModel.Win32Exception(error).Message + ")."
                    + (busy ? " Another program may have the file open. Close it and try again." : ""));
            }
            finally { SettingsLock.Exit(); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string from, string to, uint flags);
    }

    // The settings the watcher is running on. Refresh follows edits to the file
    // and keeps the last good settings whenever the file cannot be used, which
    // is the case halfway through a save and for an empty or deleted file.
    internal sealed class LiveSettings
    {
        // No file has this length, and neither does a missing one (-1).
        private const long NeverRead = -2;

        public readonly string FilePath;
        private readonly LogWriter log;
        private DateTime stampTime;
        private long stampLength;
        private volatile bool dirty;
        private string lastProblem;
        private string lastIgnored = "";

        public Settings Current { get; private set; }

        public LiveSettings(string path, LogWriter log)
        {
            FilePath = path;
            this.log = log;
            ReadStamp(out stampTime, out stampLength);
            try
            {
                Current = SettingsFile.Load(path);
                NoteIgnored(Current);
            }
            catch (Exception ex)
            {
                Current = SettingsFile.Defaults();
                // The stamp read above belongs to a file that was never
                // applied. A lock that is let go does not change the stamp, so
                // keeping it would leave the defaults in place until the next
                // write. Forgetting it makes every pass try again.
                stampLength = NeverRead;
                lastProblem = ex.Message;
                log("Settings not applied: " + ex.Message + " Using the built-in defaults until it is fixed.");
            }
        }

        // Called when the file system reports a write, which a timestamp can miss.
        public void MarkDirty()
        {
            dirty = true;
        }

        // True when the settings now differ from the ones before.
        public bool Refresh()
        {
            DateTime time;
            long length;
            ReadStamp(out time, out length);
            if (!dirty && time == stampTime && length == stampLength) return false;
            dirty = false;

            Settings fresh;
            string problem;
            if (!SettingsFile.TryRead(FilePath, out fresh, out problem))
            {
                // The stamp stays old, so every pass tries again until the file is good.
                if (problem != lastProblem)
                {
                    lastProblem = problem;
                    log("Settings not applied: " + problem + ". Keeping the last good settings.");
                }
                return false;
            }

            stampTime = time;
            stampLength = length;
            if (lastProblem != null)
            {
                lastProblem = null;
                log(SettingsFile.FileName + " is readable again.");
            }
            NoteIgnored(fresh);
            bool changed = !fresh.SameTargets(Current);
            Current = fresh;
            return changed;
        }

        private void NoteIgnored(Settings settings)
        {
            string ignored = string.Join(" / ", settings.Ignored.ToArray());
            if (ignored == lastIgnored) return;
            lastIgnored = ignored;
            if (ignored.Length > 0) log("Ignored lines in " + SettingsFile.FileName + ": " + ignored);
        }

        private void ReadStamp(out DateTime time, out long length)
        {
            FileInfo info = new FileInfo(FilePath);
            time = info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue;
            length = info.Exists ? info.Length : -1;
        }
    }

    // =========================================================================
    // Picking devices
    // =========================================================================

    internal enum PickOutcome
    {
        // The name or pattern was saved.
        Picked,

        // A saved entry already covers it. Nothing changed.
        AlreadyPicked,

        // Its saved entries were removed.
        Unpicked,

        // It is still picked: a pattern in settings.txt that also covers other
        // connected devices was left in place.
        StillCovered,

        // Nothing saved covers it. Nothing changed.
        NotPicked
    }

    internal sealed class PickResult
    {
        public PickOutcome Outcome;

        // The saved entries this call added or removed. Empty when
        // settings.txt was left as it was.
        public List<string> Entries = new List<string>();

        // The saved entries that cover the device after the call.
        public List<string> CoveredBy = new List<string>();

        // After a pick: the rows the entry covers.
        public List<DeviceInfo> Devices = new List<DeviceInfo>();

        // Sessions that were muted on a device just unpicked and are unmuted now.
        public List<SessionInfo> Unmuted = new List<SessionInfo>();

        // After an unpick: the watcher was stuck in a pass that began on the
        // old settings, so it may still mute the device once more. Nothing
        // unmutes it again after that.
        public bool WatcherBusy;
    }

    // Everything a device picker UI calls. All of it does COM and file work,
    // so call it off the UI thread: a few milliseconds as a rule, and up to
    // UnpickWaitMs for an unpick that meets a stuck watcher.
    internal static class DevicePicker
    {
        public const int UnpickWaitMs = 15000;

        // Devices Discord plays the call itself on. Muting Discord on a
        // headphone device only keeps the call out of a screen share. Muting it
        // on one of these silences the call for the user.
        private static readonly string[] VoiceChatDevices = { "Voice chat (Elgato Virtual Audio)" };

        public static bool IsVoiceChat(string deviceName)
        {
            return Audio.MatchesAny(VoiceChatDevices, deviceName);
        }

        // One row per active playback device, then one per saved entry that
        // covers none of them, marked not connected so an unplugged headset
        // can still be unpicked.
        public static List<DeviceInfo> List(Settings settings)
        {
            List<DeviceInfo> rows = new List<DeviceInfo>();
            foreach (KeyValuePair<string, string> device in Audio.ActiveDevices())
            {
                string name = device.Value;
                DeviceInfo row = new DeviceInfo();
                row.Id = device.Key;
                row.Name = name;
                row.Connected = true;
                row.VoiceChat = IsVoiceChat(name);
                row.CoveredBy = settings.Devices.FindAll(delegate(string entry) { return Audio.Matches(entry, name); });
                rows.Add(row);
            }
            foreach (string entry in settings.Devices)
            {
                string saved = entry;
                if (rows.Exists(delegate(DeviceInfo present) { return present.CoveredBy.Contains(saved); })) continue;
                DeviceInfo row = new DeviceInfo();
                row.Name = saved;
                row.VoiceChat = IsVoiceChat(saved);
                row.CoveredBy.Add(saved);
                rows.Add(row);
            }
            return rows;
        }

        // Picks or unpicks a device in settings.txt, which the running watcher
        // follows. Give it the Name of a row. Text with * or ? in it is a
        // pattern, which the command line allows: it is saved as it is, and
        // unpicking it removes only the saved entry with that exact text.
        public static PickResult SetPicked(string nameOrPattern, bool picked)
        {
            SettingsLock.Enter();
            try
            {
                string path = SettingsFile.DefaultPath;
                Settings settings = SettingsFile.Load(path);
                string text = Audio.CleanName(nameOrPattern);
                return picked ? Pick(path, settings, text) : Unpick(path, settings, text);
            }
            finally { SettingsLock.Exit(); }
        }

        private static PickResult Pick(string path, Settings settings, string text)
        {
            PickResult result = new PickResult();
            result.CoveredBy = settings.Devices.FindAll(delegate(string entry) { return Covers(entry, text); });
            result.Outcome = PickOutcome.AlreadyPicked;
            if (result.CoveredBy.Count == 0)
            {
                settings.Devices.Add(text);
                SettingsFile.Save(path, settings);
                result.Outcome = PickOutcome.Picked;
                result.Entries.Add(text);
                result.CoveredBy.Add(text);
            }
            result.Devices = List(settings).FindAll(delegate(DeviceInfo row) { return Audio.Matches(text, row.Name); });
            return result;
        }

        // Unpicking also unmutes the apps on the device once. The file is
        // saved first, then the apps are unmuted, with the watcher held between
        // passes: no pass can mute again from the old settings. A pass that
        // is still running after UnpickWaitMs is not waited for any longer,
        // and the result says so.
        private static PickResult Unpick(string path, Settings settings, string text)
        {
            PickResult result = new PickResult();
            List<DeviceInfo> before = List(settings);
            foreach (string entry in settings.Devices)
            {
                if (!Covers(entry, text)) continue;
                string pattern = entry;
                // One row must not switch off its neighbours: a pattern that
                // also covers another connected device stays, and the caller
                // is told which one.
                bool shared = !HasWildcard(text) && HasWildcard(pattern) && before.Exists(delegate(DeviceInfo other)
                {
                    return other.Connected && other.CoveredBy.Contains(pattern) && !string.Equals(other.Name, text, StringComparison.OrdinalIgnoreCase);
                });
                (shared ? result.CoveredBy : result.Entries).Add(entry);
            }
            if (result.Entries.Count == 0)
            {
                result.Outcome = result.CoveredBy.Count > 0 ? PickOutcome.StillCovered : PickOutcome.NotPicked;
                return result;
            }
            result.Outcome = result.CoveredBy.Count > 0 ? PickOutcome.StillCovered : PickOutcome.Unpicked;
            settings.Devices.RemoveAll(delegate(string entry) { return result.Entries.Contains(entry); });

            List<string> unpickedIds = new List<string>();
            foreach (DeviceInfo device in before)
            {
                if (device.Connected && device.Picked && !Audio.MatchesAny(settings.Devices, device.Name)) unpickedIds.Add(device.Id);
            }

            bool locked = PassLock.Enter(UnpickWaitMs);
            result.WatcherBusy = !locked;
            try
            {
                SettingsFile.Save(path, settings);
                if (unpickedIds.Count > 0)
                {
                    foreach (SessionInfo s in Audio.UnmuteOn(unpickedIds, settings.Apps))
                    {
                        if (s.Changed) result.Unmuted.Add(s);
                    }
                }
            }
            finally
            {
                if (locked) PassLock.Exit();
            }
            return result;
        }

        // A device name is covered by every saved entry that matches it. A
        // pattern is covered only by the saved entry with the same text.
        private static bool Covers(string entry, string text)
        {
            return HasWildcard(text) ? string.Equals(entry, text, StringComparison.OrdinalIgnoreCase) : Audio.Matches(entry, text);
        }

        private static bool HasWildcard(string text)
        {
            return text.IndexOf('*') >= 0 || text.IndexOf('?') >= 0;
        }
    }

    // settings.txt has several writers: picks from a window and from a
    // terminal, an install, and whichever process creates the file. Each holds
    // this from reading the file to saving it, so none of them overwrites
    // another's change.
    //
    // It is a second lock, not PassLock, because the two fail differently. A
    // watcher that cannot get PassLock runs its pass anyway, since it must
    // never stop muting. A writer that cannot get this one gives up, since it
    // must never save over a change it has not read. Sharing one lock would
    // also make every pick wait for a slow pass.
    //
    // Order: this lock first, PassLock inside it. A watcher pass holds only
    // PassLock and only reads settings.txt, so no path takes them the other
    // way round.
    internal static class SettingsLock
    {
        // Longer than an unpick can hold it while it waits for the watcher.
        private const int WaitMs = DevicePicker.UnpickWaitMs + 15000;

        private static readonly Mutex mutex = new Mutex(false, "Local\\DiscordStreamMute.Settings");

        public static void Enter()
        {
            try
            {
                if (!mutex.WaitOne(WaitMs)) throw new TimeoutException("Another Discord Stream Mute command is still changing " + SettingsFile.FileName + ". Try again.");
            }
            // The last holder died. Its save is a single rename, so the file
            // is whole either way.
            catch (AbandonedMutexException) { }
        }

        public static void Exit()
        {
            mutex.ReleaseMutex();
        }
    }

    // The watcher holds this for the length of one pass, and an unpick holds it
    // while it saves and unmutes. A pass that started on the old settings has
    // finished by the time the unmute runs.
    internal static class PassLock
    {
        private static readonly Mutex mutex = new Mutex(false, "Local\\DiscordStreamMute.Pass");

        public static bool Enter(int timeoutMs)
        {
            try { return mutex.WaitOne(timeoutMs); }
            catch (AbandonedMutexException) { return true; }
        }

        public static void Exit()
        {
            mutex.ReleaseMutex();
        }
    }

    // =========================================================================
    // Windows Core Audio
    // =========================================================================

    // One row of the device list: a playback device. A saved entry that covers
    // no active device is a row too, so it can be unpicked: Id is null, Name
    // is the entry, Connected is false.
    internal sealed class DeviceInfo
    {
        public string Id;
        public string Name;
        public bool Connected;

        // Picking this one mutes the call itself (see DevicePicker.IsVoiceChat).
        public bool VoiceChat;

        // The saved entries that cover this device: its own name, or patterns
        // written by hand in settings.txt.
        public List<string> CoveredBy = new List<string>();

        public bool Picked
        {
            get { return CoveredBy.Count > 0; }
        }
    }

    internal sealed class SessionInfo
    {
        public string DeviceId;
        public string Device;
        public bool TargetDevice;
        public string App;
        public bool TargetApp;
        public uint ProcessId;
        public string State;
        public int Volume;
        public bool Muted;
        public bool Changed;
    }

    // One playback device this program is listening on. The COM objects must
    // stay referenced or Windows stops sending notifications.
    internal sealed class Registration
    {
        public string Name;
        public DateTime Created;
        public IAudioSessionManager2 Manager;
        public IAudioSessionEnumerator Sessions;
    }

    // Called by Windows on its own thread when any app opens audio on a device
    // we listen on. It only wakes the main loop, which does the actual work.
    [ComVisible(true)]
    public sealed class SessionListener : IAudioSessionNotification
    {
        private readonly AutoResetEvent signal;

        public SessionListener(AutoResetEvent signal)
        {
            this.signal = signal;
        }

        public int OnSessionCreated(IntPtr newSession)
        {
            signal.Set();
            return 0;
        }
    }

    internal delegate void LogWriter(string message);

    internal static class Audio
    {
        public const int ActionReport = 0;
        public const int ActionMute = 1;
        public const int ActionUnmute = 2;

        private static readonly string[] StateNames = { "Inactive", "Active", "Expired" };

        private delegate void DeviceVisitor(IMMDevice device, string id, string name);

        // Id and name of every active playback device. Unplugged and disabled
        // endpoints are not listed. Measured on this PC: 12 active against 31
        // with them, and the extra 19 are mostly disabled virtual devices and
        // old monitors that would bury the real ones. A device that was picked
        // and is unplugged now still shows up through its saved entry (see
        // DevicePicker.List). NOTPRESENT ghosts are left out in any case.
        public static List<KeyValuePair<string, string>> ActiveDevices()
        {
            List<KeyValuePair<string, string>> results = new List<KeyValuePair<string, string>>();
            ForEachRenderDevice(delegate(IMMDevice device, string id, string name)
            {
                results.Add(new KeyValuePair<string, string>(id, name));
            });
            return results;
        }

        // Unmutes the given apps on the devices with these ids, once. Returns
        // every session it looked at.
        public static List<SessionInfo> UnmuteOn(ICollection<string> deviceIds, IEnumerable<string> appPatterns)
        {
            List<SessionInfo> results = new List<SessionInfo>();
            ForEachRenderDevice(delegate(IMMDevice device, string id, string name)
            {
                if (deviceIds.Contains(id)) ScanDevice(device, id, name, true, appPatterns, ActionUnmute, results);
            });
            return results;
        }

        // Report mode lists the sessions of every playback device. Mute and
        // unmute only look at matching devices and only touch matching apps.
        public static List<SessionInfo> Scan(Settings settings, int action)
        {
            List<SessionInfo> results = new List<SessionInfo>();
            ForEachRenderDevice(delegate(IMMDevice device, string id, string name)
            {
                bool target = MatchesAny(settings.Devices, name);
                if (action != ActionReport && !target) return;
                ScanDevice(device, id, name, target, settings.Apps, action, results);
            });
            return results;
        }

        // Makes sure we are listening on every matching device that exists
        // right now, and lets go of devices that disappeared, stopped matching
        // or went stale.
        public static void SyncRegistrations(IEnumerable<string> devicePatterns, Dictionary<string, Registration> registrations, IAudioSessionNotification listener, TimeSpan renewAfter, LogWriter log)
        {
            List<string> present = new List<string>();
            DateTime now = DateTime.UtcNow;
            ForEachRenderDevice(delegate(IMMDevice device, string id, string name)
            {
                if (!MatchesAny(devicePatterns, name)) return;
                present.Add(id);

                bool renewing = false;
                Registration existing;
                if (registrations.TryGetValue(id, out existing))
                {
                    if (now - existing.Created < renewAfter) return;
                    // Old registrations are replaced now and then, in case a
                    // restart of the Windows audio service left them dead.
                    // Asking Windows on every pass whether one still works
                    // leaks about 5 KB per call, so that is not done.
                    Drop(existing, listener);
                    registrations.Remove(id);
                    renewing = true;
                }

                Guid iid = typeof(IAudioSessionManager2).GUID;
                object activated;
                // 23 = CLSCTX_ALL
                if (device.Activate(ref iid, 23, IntPtr.Zero, out activated) != 0 || activated == null) return;
                IAudioSessionManager2 manager = (IAudioSessionManager2)activated;
                IAudioSessionEnumerator sessions = null;
                if (manager.RegisterSessionNotification(listener) != 0 ||
                    manager.GetSessionEnumerator(out sessions) != 0 || sessions == null)
                {
                    Release(sessions);
                    Release(manager);
                    return;
                }
                // Windows only starts sending notifications once the sessions
                // have been counted.
                int count;
                sessions.GetCount(out count);

                Registration registration = new Registration();
                registration.Name = name;
                registration.Manager = manager;
                registration.Sessions = sessions;
                registration.Created = now;
                registrations[id] = registration;
                if (!renewing) log("Listening on " + name);
            });

            List<string> gone = new List<string>();
            foreach (string id in registrations.Keys)
            {
                if (!present.Contains(id)) gone.Add(id);
            }
            foreach (string id in gone)
            {
                log("Stopped listening on " + registrations[id].Name + " (gone or no longer picked)");
                Drop(registrations[id], listener);
                registrations.Remove(id);
            }
        }

        private static void Drop(Registration registration, IAudioSessionNotification listener)
        {
            try { registration.Manager.UnregisterSessionNotification(listener); } catch { }
            Release(registration.Sessions);
            Release(registration.Manager);
        }

        private static void ForEachRenderDevice(DeviceVisitor visit)
        {
            IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
            IMMDeviceCollection devices = null;
            try
            {
                // 0 = eRender (playback), 1 = DEVICE_STATE_ACTIVE
                int hr = enumerator.EnumAudioEndpoints(0, 1, out devices);
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                uint count;
                devices.GetCount(out count);
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice device = null;
                    try
                    {
                        if (devices.Item(i, out device) != 0 || device == null) continue;
                        string id;
                        device.GetId(out id);
                        visit(device, id ?? "", FriendlyName(device));
                    }
                    finally { Release(device); }
                }
            }
            finally
            {
                Release(devices);
                Release(enumerator);
            }
        }

        private static void ScanDevice(IMMDevice device, string id, string name, bool target, IEnumerable<string> appPatterns, int action, List<SessionInfo> results)
        {
            Guid iid = typeof(IAudioSessionManager2).GUID;
            object activated;
            if (device.Activate(ref iid, 23, IntPtr.Zero, out activated) != 0 || activated == null) return;
            IAudioSessionManager2 manager = (IAudioSessionManager2)activated;
            IAudioSessionEnumerator sessions = null;
            try
            {
                if (manager.GetSessionEnumerator(out sessions) != 0 || sessions == null) return;
                int count;
                sessions.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl2 control = null;
                    try
                    {
                        if (sessions.GetSession(i, out control) != 0 || control == null) continue;

                        uint pid;
                        control.GetProcessId(out pid);
                        bool systemSounds = control.IsSystemSoundsSession() == 0;
                        int state;
                        control.GetState(out state);

                        // Same COM object, second interface. Released once below.
                        ISimpleAudioVolume volume = (ISimpleAudioVolume)control;
                        bool muted;
                        volume.GetMute(out muted);
                        float level;
                        volume.GetMasterVolume(out level);

                        SessionInfo info = new SessionInfo();
                        info.DeviceId = id;
                        info.Device = name;
                        info.TargetDevice = target;
                        info.App = systemSounds ? "System Sounds" : ProcessName(pid);
                        info.TargetApp = !systemSounds && MatchesAny(appPatterns, info.App);
                        info.ProcessId = pid;
                        info.State = state >= 0 && state < StateNames.Length ? StateNames[state] : state.ToString();
                        info.Volume = (int)Math.Round(level * 100);

                        if (target && info.TargetApp)
                        {
                            Guid context = Guid.Empty;
                            if (action == ActionMute && !muted)
                            {
                                info.Changed = volume.SetMute(true, ref context) == 0;
                                if (info.Changed) muted = true;
                            }
                            else if (action == ActionUnmute && muted)
                            {
                                info.Changed = volume.SetMute(false, ref context) == 0;
                                if (info.Changed) muted = false;
                            }
                        }

                        info.Muted = muted;
                        results.Add(info);
                    }
                    catch (InvalidCastException) { }
                    finally { Release(control); }
                }
            }
            finally
            {
                Release(sessions);
                Release(manager);
            }
        }

        private static string FriendlyName(IMMDevice device)
        {
            IPropertyStore store = null;
            try
            {
                // 0 = STGM_READ
                if (device.OpenPropertyStore(0, out store) != 0 || store == null) return "";
                PROPERTYKEY key = new PROPERTYKEY();
                key.fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0");
                key.pid = 14; // PKEY_Device_FriendlyName
                PROPVARIANT value;
                if (store.GetValue(ref key, out value) != 0) return "";
                try
                {
                    // 31 = VT_LPWSTR
                    return value.vt == 31 ? CleanName(Marshal.PtrToStringUni(value.pointer) ?? "") : "";
                }
                finally { PropVariantClear(ref value); }
            }
            finally { Release(store); }
        }

        // Windows numbers a device when it has seen another copy of it, as in
        // "2- Elgato Wave:XLR (Elgato Virtual Audio)" and "Headphones (2- Elgato
        // Wave:XLR)". The number comes and goes with driver reinstalls and USB
        // ports, so a saved name that contains it stops matching. It is removed
        // from every name on the way in (from Windows, settings.txt and the
        // command line), and nothing else in the program ever sees it.
        public static string CleanName(string name)
        {
            name = name.Trim();
            StringBuilder clean = null;
            int copied = 0;
            for (int i = 0; i < name.Length; i++)
            {
                if (i > 0 && name[i - 1] != '(') continue;
                int end = i;
                while (end < name.Length && name[end] >= '0' && name[end] <= '9') end++;
                if (end == i || end + 1 >= name.Length || name[end] != '-' || name[end + 1] != ' ') continue;

                if (clean == null) clean = new StringBuilder(name.Length);
                clean.Append(name, copied, i - copied);
                copied = end + 2;
                i = copied - 1;
            }
            return clean == null ? name : clean.Append(name, copied, name.Length - copied).ToString();
        }

        // File name of the process without ".exe", for example "Discord".
        private static string ProcessName(uint pid)
        {
            // 0x1000 = PROCESS_QUERY_LIMITED_INFORMATION
            IntPtr process = OpenProcess(0x1000, false, pid);
            if (process == IntPtr.Zero) return "(exited)";
            try
            {
                StringBuilder path = new StringBuilder(1024);
                uint size = (uint)path.Capacity;
                if (!QueryFullProcessImageName(process, 0, path, ref size)) return "(unknown)";
                return Path.GetFileNameWithoutExtension(path.ToString());
            }
            finally { CloseHandle(process); }
        }

        public static bool MatchesAny(IEnumerable<string> patterns, string value)
        {
            foreach (string pattern in patterns)
            {
                if (!string.IsNullOrEmpty(pattern) && Matches(pattern, value ?? "")) return true;
            }
            return false;
        }

        // Case-insensitive match where * is any run of characters and ? is one.
        public static bool Matches(string pattern, string text)
        {
            int p = 0, t = 0, star = -1, mark = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && pattern[p] == '*')
                {
                    star = p++;
                    mark = t;
                }
                else if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])))
                {
                    p++;
                    t++;
                }
                else if (star != -1)
                {
                    p = star + 1;
                    t = ++mark;
                }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        private static void Release(object comObject)
        {
            if (comObject == null) return;
            try { Marshal.ReleaseComObject(comObject); } catch { }
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT value);

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref uint size);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }

    // ---- COM declarations ---------------------------------------------------
    // Interfaces only declare the vtable slots up to the last one that is used.

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointer;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [ComImport, Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionNotification
    {
        [PreserveSig] int OnSessionCreated(IntPtr newSession);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionManager2
    {
        [PreserveSig] int UnusedGetAudioSessionControl();
        [PreserveSig] int UnusedGetSimpleAudioVolume();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        [PreserveSig] int RegisterSessionNotification(IAudioSessionNotification notification);
        [PreserveSig] int UnregisterSessionNotification(IAudioSessionNotification notification);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int UnusedGetDisplayName();
        [PreserveSig] int UnusedSetDisplayName();
        [PreserveSig] int UnusedGetIconPath();
        [PreserveSig] int UnusedSetIconPath();
        [PreserveSig] int UnusedGetGroupingParam();
        [PreserveSig] int UnusedSetGroupingParam();
        [PreserveSig] int UnusedRegisterAudioSessionNotification();
        [PreserveSig] int UnusedUnregisterAudioSessionNotification();
        [PreserveSig] int UnusedGetSessionIdentifier();
        [PreserveSig] int UnusedGetSessionInstanceIdentifier();
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
