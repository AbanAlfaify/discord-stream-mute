using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace DiscordStreamMute
{
    internal sealed class InstallResult
    {
        public Instance Target;
        public Settings Settings;

        // A copy was installed there already.
        public bool Upgrade;
        public bool WatcherStarted;
    }

    internal enum StopResult
    {
        NotRunning,
        Stopped,

        // It could not be ended, which is the case for a watcher that was
        // started as administrator when the caller was not.
        StillRunning
    }

    // Install, upgrade, uninstall, and starting and stopping a copy's
    // watcher. Every step looks at what is there and changes only the
    // difference, so a run that stopped halfway is finished by running it again.
    internal static class Setup
    {
        // Version 1.1 had these built in, had no settings.txt, and kept
        // custom targets in its login entry as --watch --device "X" --app "Y".
        private static readonly string[] LegacyDevices =
        {
            "Elgato Wave:XLR (Elgato Virtual Audio)",
            "Headphones (Elgato Wave:XLR)",
            "Headphones (Arctis Nova Pro Wireless)"
        };
        private const string LegacyDescription = "Keeps Discord muted on the Wave:XLR and Arctis playback devices";

        // Installs sourceExe as the target copy, or upgrades the copy that is
        // there, and starts its watcher. devices and apps, when given,
        // replace the saved ones.
        public static InstallResult Install(Instance target, string sourceExe, List<string> devices, List<string> apps)
        {
            InstallResult result = new InstallResult();
            result.Target = target;
            // What only a finished install leaves decides: the Start menu
            // entry, which every install of this version adds last, or a
            // Startup shortcut, which version 1.1 has. An exe and settings.txt
            // alone are left by a first install that stopped partway, and by
            // an uninstall run from the installed copy, which cannot delete
            // its own exe.
            result.Upgrade = File.Exists(target.ExePath) && (File.Exists(target.StartMenuLink) || File.Exists(target.StartupLink));
            Directory.CreateDirectory(target.Dir);

            // Settled before anything is stopped or replaced, so a settings.txt
            // that cannot be used leaves the running watcher as it is.
            try
            {
                // A fresh install starts with nothing picked. An upgrade from
                // 1.1 keeps what 1.1 muted.
                if (!File.Exists(target.SettingsPath)) SettingsFile.CreateIfMissing(target, LegacyTargets(target) ?? SettingsFile.Defaults());
                result.Settings = SettingsFile.Update(target, delegate(Settings settings)
                {
                    if (devices.Count > 0) settings.Devices = new List<string>(devices);
                    if (apps.Count > 0) settings.Apps = new List<string>(apps);
                });
            }
            catch (InvalidOperationException ex)
            {
                throw new InvalidOperationException(ex.Message + " Nothing was installed or stopped.");
            }

            if (StopAll(target) == StopResult.StillRunning)
            {
                throw new InvalidOperationException("The watcher that is running could not be stopped, so the exe was not replaced. It may have been started as administrator: run --stop from an administrator terminal, then install again.");
            }
            try
            {
                if (!SamePath(sourceExe, target.ExePath)) CopyExe(sourceExe, target.ExePath);
                // 1.1 kept its one source file beside the exe.
                TryDelete(Path.Combine(target.Dir, App.Name + ".cs"));

                // Only a first install turns "Start with Windows" on. An upgrade
                // keeps the user's choice, and drops the targets 1.1 kept in the
                // entry now that they are in settings.txt. Before the Start menu
                // entry, so a first install that stops in between finishes it
                // as an upgrade and keeps the login entry.
                if (!result.Upgrade) LoginEntry.Set(target, true);
                else if (File.Exists(target.StartupLink)) Shortcut.Create(target.StartupLink, target.ExePath, "--watch", target.Dir, App.Description);
                Shortcut.Create(target.StartMenuLink, target.ExePath, "", target.Dir, App.Description);
            }
            catch (Exception ex)
            {
                // The watcher was stopped above. The exe in place is the old
                // one or the new one, and either mutes, so it is started
                // and the error says what is true now.
                bool running = File.Exists(target.ExePath) && (StartWatcher(target) || WatcherLink.IsRunning(target));
                string now = result.Upgrade
                    ? (running ? " The install did not finish. The watcher that was installed is running again." : " The install did not finish, and no watcher is running: run the install again.")
                    : (running ? " The install did not finish, but its watcher is running: run the install to finish it." : " The install did not finish, and no watcher is running: run the install to finish it.");
                throw new InvalidOperationException(ex.Message + now, ex);
            }

            result.WatcherStarted = StartWatcher(target);
            return result;
        }

        // The text --install prints. Double-clicking opens the window instead.
        public static void Describe(StringBuilder o, InstallResult result)
        {
            Instance target = result.Target;
            string login = LoginEntry.IsOn(target) ? "It starts again at every login." : "It does not start at login: Start with Windows is off.";
            o.AppendLine(result.WatcherStarted
                ? App.Title + " is installed and running. " + login
                : App.Title + " is installed, but the watcher did NOT start. Run --status in a terminal to see why.");
            o.AppendLine();

            List<DeviceInfo> picked = DevicePicker.List(result.Settings).FindAll(delegate(DeviceInfo d) { return d.Picked; });
            List<DeviceInfo> connected = picked.FindAll(delegate(DeviceInfo d) { return d.Connected; });
            string apps = string.Join(" / ", result.Settings.Apps.ToArray());
            if (picked.Count == 0)
            {
                o.AppendLine("No devices picked. Open " + App.Title + " from the Start menu to pick them, or run --list in a terminal to see the device names and --add-device to pick one.");
            }
            else if (connected.Count > 0)
            {
                o.AppendLine("Mutes " + apps + " on:");
                foreach (DeviceInfo d in connected) o.AppendLine("    " + d.Name);
            }
            else
            {
                o.AppendLine("None of its playback devices are connected right now. Run --list in a terminal to see this PC's device names.");
            }
            if (picked.Count > connected.Count)
            {
                o.AppendLine();
                o.AppendLine("Not connected right now, muted once they connect:");
                foreach (DeviceInfo d in picked)
                {
                    if (!d.Connected) o.AppendLine("    " + d.Name);
                }
            }
            foreach (DeviceInfo d in picked)
            {
                if (!d.VoiceChat) continue;
                o.AppendLine();
                o.AppendLine("Warning: Discord plays the call itself on " + d.Name + ". With it picked, you no longer hear voice chat.");
                o.AppendLine("    Picked by " + string.Join(" | ", d.CoveredBy.ToArray()) + " in " + target.SettingsPath);
            }
            o.AppendLine();
            o.AppendLine("Installed to: " + target.Dir);
        }

        public static void Uninstall(Instance target, StringBuilder o)
        {
            List<string> notes = new List<string>();
            StopResult stopped;
            target.SettingsLock.Enter();
            try
            {
                // Read first: once the files are gone, nothing knows which
                // devices were picked, and Discord would stay muted on them.
                Settings settings = null;
                string problem = null;
                bool installed = File.Exists(target.SettingsPath) || File.Exists(target.StartupLink) || File.Exists(target.ExePath);
                if (File.Exists(target.SettingsPath)) SettingsFile.TryRead(target.SettingsPath, out settings, out problem);
                else if (installed)
                {
                    settings = LegacyTargets(target);
                    if (settings == null) problem = SettingsFile.FileName + " is missing";
                }

                // A watcher that has lost its settings.txt still mutes what it
                // last read from it. Only that watcher knows what that is, so
                // it is asked to pause, which unmutes it where it plays.
                bool picked = settings != null && settings.Devices.Count > 0;
                if (problem != null && WatcherLink.Send(target, WatcherRequest.Pause) == WatcherStatus.Paused)
                {
                    notes.Add("Could not read the picks (" + problem + "), so the watcher unmuted Discord where it plays on the devices it was muting.");
                    problem = null;
                    picked = true;
                }

                stopped = StopAll(target);
                if (stopped == StopResult.StillRunning) notes.Add("The watcher is still running: it could not be stopped. It may have been started as administrator: run --stop from an administrator terminal.");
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
                // Windows keeps a mute for each app's exe and device, and
                // only a session that exists can be unmuted: the app is open
                // and has played on that device since it started.
                if (problem != null) notes.Add("Could not unmute (" + problem + "). Anything the watcher muted stays muted, even after the app restarts, until it updates or you unmute it in the volume mixer while it plays.");
                else if (picked) notes.Add("Where Discord was not playing on a picked device, it may stay muted: Windows starts it muted there until it updates, or until you unmute it in the volume mixer while it plays.");

                LoginEntry.Set(target, false);
                TryDelete(target.StartMenuLink);
                foreach (string file in new string[] { target.LogPath, target.SettingsPath, target.SettingsPath + ".tmp", Path.Combine(target.Dir, App.Name + ".cs"), target.ExePath })
                {
                    if (!SamePath(file, Instance.Self.ExePath)) TryDelete(file);
                }
            }
            finally { target.SettingsLock.Exit(); }
            if (Directory.Exists(target.Dir) && Directory.GetFileSystemEntries(target.Dir).Length == 0) Directory.Delete(target.Dir);

            o.AppendLine((stopped == StopResult.Stopped ? "Stopped the watcher and removed" : "Removed") + " the login entry and the Start menu entry.");
            foreach (string note in notes) o.AppendLine(note);
            if (Directory.Exists(target.Dir)) o.AppendLine("Delete this folder to finish: " + target.Dir);
        }

        // True once the copy's watcher answers. Starts it when none runs.
        public static bool StartWatcher(Instance instance)
        {
            WatcherStatus status = WatcherLink.Send(instance, WatcherRequest.Query);
            if (status == WatcherStatus.NotRunning)
            {
                // Through the shell, so the watcher inherits none of this
                // process's handles: a pipe this command prints into would
                // otherwise stay open for as long as the watcher runs.
                Start(instance, "--watch");
                for (int i = 0; i < 50 && !Answers(status); i++)
                {
                    Thread.Sleep(100);
                    status = WatcherLink.Send(instance, WatcherRequest.Query);
                }
            }
            return Answers(status);
        }

        public static void StartWindow(Instance instance)
        {
            Start(instance, "--window");
        }

        // The watcher is asked to quit, so it takes its tray icon with it,
        // and ended by force when it does not answer or has no control
        // window, as a version 1.1 watcher does not. Stopped is said only
        // once its mutex is gone, which goes with its process.
        public static StopResult StopWatcher(Instance instance)
        {
            int pid = WatcherLink.ProcessId(instance);
            WatcherStatus status = WatcherLink.Send(instance, WatcherRequest.Quit);
            if (status == WatcherStatus.NotRunning) return StopResult.NotRunning;
            if (pid != 0 && Answers(status) && Processes.WaitForExit(pid, 3000)) return StopResult.Stopped;

            if (pid != 0) Processes.Kill(pid);
            foreach (Processes.Copy copy in Processes.Of(instance.ExePath))
            {
                if (copy.Watcher) Processes.Kill(copy.Pid);
            }
            return WatcherLink.IsRunning(instance) ? StopResult.StillRunning : StopResult.Stopped;
        }

        // Stops the copy's watcher and ends its window and anything else
        // running from its exe file. Says what became of the watcher.
        public static StopResult StopAll(Instance instance)
        {
            StopResult watcher = StopWatcher(instance);
            foreach (Processes.Copy copy in Processes.Of(instance.ExePath)) Processes.Kill(copy.Pid);
            return watcher;
        }

        // What a version 1.1 install mutes, read from its login entry. Null
        // when the entry is not one of 1.1's: a later version's settings.txt
        // that has gone missing is not a reason to fall back on devices this
        // version never picked.
        private static Settings LegacyTargets(Instance target)
        {
            string arguments, description;
            if (!Shortcut.Read(target.StartupLink, out arguments, out description)) return null;

            List<string> devices = new List<string>();
            List<string> apps = new List<string>();
            List<string> parts = SplitArguments(arguments);
            for (int i = 0; i + 1 < parts.Count; i++)
            {
                if (parts[i] == "--device") devices.Add(Audio.CleanName(parts[++i]));
                else if (parts[i] == "--app") apps.Add(parts[++i]);
            }
            if (devices.Count == 0 && apps.Count == 0 && description != LegacyDescription) return null;

            Settings settings = SettingsFile.Defaults();
            settings.Devices = devices.Count > 0 ? devices : new List<string>(LegacyDevices);
            if (apps.Count > 0) settings.Apps = apps;
            return settings;
        }

        internal static List<string> SplitArguments(string text)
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

        internal static bool SamePath(string a, string b)
        {
            return string.Equals(Paths.Canonical(a), Paths.Canonical(b), StringComparison.OrdinalIgnoreCase);
        }

        private static bool Answers(WatcherStatus status)
        {
            return status == WatcherStatus.Muting || status == WatcherStatus.Failing || status == WatcherStatus.Paused;
        }

        private static void Start(Instance instance, string arguments)
        {
            ProcessStartInfo info = new ProcessStartInfo(instance.ExePath, arguments);
            info.WorkingDirectory = instance.Dir;
            info.UseShellExecute = true;
            using (Process.Start(info)) { }
        }

        // Windows lets go of a stopped process's exe file a moment after the
        // process has ended.
        private static void CopyExe(string from, string to)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Copy(from, to, true);
                    return;
                }
                catch (IOException)
                {
                    if (attempt == 14) throw;
                }
                catch (UnauthorizedAccessException)
                {
                    if (attempt == 14) throw;
                }
                Thread.Sleep(200);
            }
        }

        // Gives up quietly after a second: an exe stays locked for a moment
        // after its process has ended, and longer when it is this process.
        private static void TryDelete(string file)
        {
            for (int attempt = 0; attempt < 10 && File.Exists(file); attempt++)
            {
                try
                {
                    File.Delete(file);
                    return;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                Thread.Sleep(100);
            }
        }
    }

    // "Start with Windows": a shortcut in the Startup folder that runs the
    // watcher, which Task Manager and Settings can also switch off by
    // flagging it in the registry while the shortcut stays where it is.
    internal static class LoginEntry
    {
        public static bool Exists(Instance instance)
        {
            return File.Exists(instance.StartupLink);
        }

        public static bool IsOn(Instance instance)
        {
            return Exists(instance) && !TurnedOffInWindows(instance);
        }

        // Safe to repeat. Either way the flag is dropped: it would keep a
        // new shortcut off, and it means nothing without one.
        public static void Set(Instance instance, bool on)
        {
            if (on) Shortcut.Create(instance.StartupLink, instance.ExePath, "--watch", instance.Dir, App.Description);
            else if (File.Exists(instance.StartupLink)) File.Delete(instance.StartupLink);

            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(instance.StartupApprovedKey, true))
            {
                if (key != null) key.DeleteValue(Path.GetFileName(instance.StartupLink), false);
            }
        }

        private static bool TurnedOffInWindows(Instance instance)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(instance.StartupApprovedKey))
            {
                byte[] flag = key == null ? null : key.GetValue(Path.GetFileName(instance.StartupLink)) as byte[];
                // The first byte is even for on (2, 6) and odd for off (3, 7).
                return flag != null && flag.Length > 0 && (flag[0] & 1) != 0;
            }
        }
    }

    internal static class Shortcut
    {
        public static void Create(string linkPath, string target, string arguments, string workingDirectory, string description)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(linkPath));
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

        // False when there is no shortcut or it cannot be read.
        public static bool Read(string linkPath, out string arguments, out string description)
        {
            arguments = "";
            description = "";
            if (!File.Exists(linkPath)) return false;
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(shellType);
                try
                {
                    object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { linkPath });
                    try
                    {
                        arguments = (string)link.GetType().InvokeMember("Arguments", BindingFlags.GetProperty, null, link, null) ?? "";
                        description = (string)link.GetType().InvokeMember("Description", BindingFlags.GetProperty, null, link, null) ?? "";
                        return true;
                    }
                    finally { Marshal.ReleaseComObject(link); }
                }
                finally { Marshal.ReleaseComObject(shell); }
            }
            catch { return false; }
        }
    }

    // Other processes of one exe file. A copy's processes are found by the
    // path of their exe, never by name alone: every copy is called
    // DiscordStreamMute.exe.
    internal static class Processes
    {
        public struct Copy
        {
            public int Pid;

            // Started with --watch.
            public bool Watcher;
        }

        public static List<Copy> Of(string exePath)
        {
            List<Copy> found = new List<Copy>();
            int self = (int)Win32.GetCurrentProcessId();
            foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exePath)))
            {
                int pid = process.Id;
                process.Dispose();
                if (pid == self) continue;

                // 0x1000 = PROCESS_QUERY_LIMITED_INFORMATION
                IntPtr handle = Win32.OpenProcess(0x1000, false, (uint)pid);
                if (handle == IntPtr.Zero) continue;
                try
                {
                    StringBuilder path = new StringBuilder(1024);
                    uint size = (uint)path.Capacity;
                    if (!Win32.QueryFullProcessImageName(handle, 0, path, ref size) || !Setup.SamePath(path.ToString(), exePath)) continue;

                    Copy copy;
                    copy.Pid = pid;
                    copy.Watcher = Setup.SplitArguments(CommandLine(handle)).Exists(delegate(string part) { return string.Equals(part, "--watch", StringComparison.OrdinalIgnoreCase); });
                    found.Add(copy);
                }
                finally { Win32.CloseHandle(handle); }
            }
            return found;
        }

        // True when the process is gone.
        public static bool WaitForExit(int pid, int milliseconds)
        {
            try
            {
                using (Process process = Process.GetProcessById(pid)) return process.WaitForExit(milliseconds);
            }
            catch (ArgumentException) { return true; }
            catch (Exception) { return false; }
        }

        public static void Kill(int pid)
        {
            try
            {
                using (Process process = Process.GetProcessById(pid))
                {
                    process.Kill();
                    process.WaitForExit(3000);
                }
            }
            catch { }
        }

        private static string CommandLine(IntPtr process)
        {
            const int Size = 0x4000;
            IntPtr buffer = Marshal.AllocHGlobal(Size);
            try
            {
                int returned;
                // 60 = ProcessCommandLineInformation: a UNICODE_STRING, with its text behind it.
                if (Win32.NtQueryInformationProcess(process, 60, buffer, Size, out returned) != 0) return "";
                int bytes = (ushort)Marshal.ReadInt16(buffer);
                IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return Marshal.PtrToStringUni(text, bytes / 2);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }
}
