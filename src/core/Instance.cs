using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace DiscordStreamMute
{
    internal static class App
    {
        public const string Name = "DiscordStreamMute";
        public const string Title = "Discord Stream Mute";
        public const string Description = "Keeps Discord muted on the playback devices you pick";
    }

    // One copy of the program: the folder its exe sits in, with settings.txt
    // and the log beside it, and every name Windows knows it by. Two copies
    // share none of these, so a copy in a build or test folder runs its own
    // watcher beside the installed one and cannot stop it or edit its picks.
    internal sealed class Instance
    {
        private static readonly string InstalledDir = Paths.Canonical(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), App.Name));

        public static readonly Instance Installed = Of(InstalledDir);

        // The running exe, under the name it has now: a download may be
        // called "DiscordStreamMute (1).exe".
        public static readonly Instance Self = At(Assembly.GetExecutingAssembly().Location);

        public readonly string Dir;
        public readonly string ExePath;
        public readonly string SettingsPath;
        public readonly string LogPath;

        // Empty for the installed copy, so it shares the watcher mutex of a
        // version 1.1 watcher and an upgrade sees it. A dot and eight hex
        // digits from the folder's path for every other copy.
        public readonly string Scope;

        public readonly string WatcherMutex;
        public readonly string WindowMutex;
        public readonly string WindowShowEvent;
        public readonly string ControlClass;
        public readonly SettingsLock SettingsLock;
        public readonly PassLock PassLock;

        public readonly string StartupLink;
        public readonly string StartMenuLink;

        // Under HKEY_CURRENT_USER. Windows flags a startup entry here when it
        // is turned off in Task Manager or Settings.
        public readonly string StartupApprovedKey;

        public bool IsInstalled
        {
            get { return Scope.Length == 0; }
        }

        public static Instance Of(string dir)
        {
            return At(Path.Combine(dir, App.Name + ".exe"));
        }

        private static Instance At(string exePath)
        {
            return new Instance(
                exePath,
                Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StartupApproved\\StartupFolder");
        }

        // Of covers every copy on a real PC. The setup tests call this to keep
        // the shortcuts and the startup flag out of the real Startup folder,
        // Start menu and registry key.
        internal Instance(string exePath, string startupFolder, string programsFolder, string startupApprovedKey)
        {
            // One folder is one copy, however the path to it was spelled.
            ExePath = Paths.Canonical(exePath);
            Dir = Path.GetDirectoryName(ExePath);
            SettingsPath = Path.Combine(Dir, SettingsFile.FileName);
            LogPath = Path.Combine(Dir, App.Name + ".log");
            Scope = string.Equals(Dir, InstalledDir, StringComparison.OrdinalIgnoreCase) ? "" : "." + Hash(Dir.ToLowerInvariant());

            string name = "Local\\" + App.Name;
            WatcherMutex = name + ".Watcher" + Scope;
            WindowMutex = name + ".Window" + Scope;
            WindowShowEvent = name + ".Window.Show" + Scope;
            ControlClass = App.Name + ".Control" + Scope;
            SettingsLock = new SettingsLock(name + ".Settings" + Scope);
            PassLock = new PassLock(name + ".Pass" + Scope);

            StartupLink = Path.Combine(startupFolder, App.Title + Scope + ".lnk");
            StartMenuLink = Path.Combine(programsFolder, App.Title + Scope + ".lnk");
            StartupApprovedKey = startupApprovedKey;
        }

        // FNV-1a, 32 bits. string.GetHashCode differs between runs and builds.
        private static string Hash(string text)
        {
            uint hash = 2166136261;
            foreach (char c in text)
            {
                hash = unchecked((hash ^ c) * 16777619);
            }
            return hash.ToString("x8");
        }
    }

    internal static class Paths
    {
        // The path Windows itself resolves to. A folder reached through a
        // junction, a symbolic link or a substituted drive has several
        // spellings, and a running process reports its exe under this one.
        // For a file that does not exist yet, the nearest folder that does
        // is resolved and the rest is kept as written.
        public static string Canonical(string path)
        {
            string full = Path.GetFullPath(path);
            string rest = "";
            for (string existing = full; existing != null; existing = Path.GetDirectoryName(existing))
            {
                string resolved = Resolve(existing);
                if (resolved != null) return rest.Length == 0 ? resolved : Path.Combine(resolved, rest);
                rest = Path.Combine(Path.GetFileName(existing), rest);
            }
            return full;
        }

        private static string Resolve(string path)
        {
            // No access asked for, so a file in use opens too. 7 = share
            // everything, 3 = OPEN_EXISTING, 0x02000000 = FILE_FLAG_BACKUP_SEMANTICS,
            // which opens a folder.
            IntPtr handle = Win32.CreateFile(path, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
            if (handle == new IntPtr(-1)) return null;
            try
            {
                StringBuilder text = new StringBuilder(1024);
                uint length = Win32.GetFinalPathNameByHandle(handle, text, (uint)text.Capacity, 0);
                if (length == 0 || length >= text.Capacity) return null;
                string resolved = text.ToString();
                if (resolved.StartsWith("\\\\?\\UNC\\", StringComparison.Ordinal)) return "\\\\" + resolved.Substring(8);
                return resolved.StartsWith("\\\\?\\", StringComparison.Ordinal) ? resolved.Substring(4) : resolved;
            }
            finally { Win32.CloseHandle(handle); }
        }
    }
}
