using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DiscordStreamMute
{
    internal static partial class Program
    {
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

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();
    }
}
