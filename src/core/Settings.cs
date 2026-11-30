using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DiscordStreamMute
{
    // What gets muted. Devices are playback device names without Windows' counter
    // (see Audio.CleanName), where * stands for any run of characters and ? for
    // one. Apps are process names without .exe.
    internal sealed class Settings
    {
        public List<string> Devices = new List<string>();
        public List<string> Apps = new List<string>();

        // Lines the parser did not understand. Reported, never saved back.
        public List<string> Ignored = new List<string>();

        public Settings Clone()
        {
            Settings copy = new Settings();
            copy.Devices.AddRange(Devices);
            copy.Apps.AddRange(Apps);
            copy.Ignored.AddRange(Ignored);
            return copy;
        }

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

        // Follows the reason a file cannot be used.
        public const string FixHint = "Fix it, or delete it and pick a device to start a new one.";

        // Follows "settings.txt does not exist" in the window.
        public const string MissingHint = "Put it back, or tick or untick a device or change the apps here, and a new one starts with what this window shows.";

        // Nothing is picked until the user picks it.
        public static Settings Defaults()
        {
            Settings settings = new Settings();
            settings.Apps.Add("Discord");
            return settings;
        }

        // For a command that only reads. A missing file reads as the defaults
        // and is not written: a running watcher keeps muting on what it last
        // read, and a new file would make it drop that. A file that exists
        // but cannot be used throws.
        public static Settings Load(Instance instance)
        {
            if (!File.Exists(instance.SettingsPath)) return Defaults();
            return Read(instance.SettingsPath);
        }

        private static Settings Read(string path)
        {
            Settings settings;
            string problem;
            if (!TryRead(path, out settings, out problem))
            {
                throw new InvalidOperationException(path + ": " + problem + ". " + FixHint);
            }
            return settings;
        }

        // The one way to change settings.txt. Reads the file, runs change on
        // what it holds and saves when that altered what gets muted, holding
        // the copy's SettingsLock throughout, so a pick in the window, a
        // command in a terminal and an install never save over each other.
        // Returns the settings as they are now.
        public static Settings Update(Instance instance, Action<Settings> change)
        {
            bool started;
            return Update(instance, change, null, out started);
        }

        // The same, for a missing file too: whenMissing is what a new one
        // starts from, and started says one was. It is saved only once change
        // has run, so a change that throws leaves no new file for a watcher
        // to read and drop its picks over. With whenMissing null, a missing
        // file throws and nothing is written.
        public static Settings Update(Instance instance, Action<Settings> change, Settings whenMissing, out bool started)
        {
            instance.SettingsLock.Enter();
            try
            {
                started = !File.Exists(instance.SettingsPath);
                if (started && whenMissing == null) throw new FileNotFoundException(instance.SettingsPath + " does not exist, so nothing was changed.", instance.SettingsPath);
                Settings settings = started ? whenMissing.Clone() : Read(instance.SettingsPath);
                Settings before = settings.Clone();
                change(settings);
                if (started || !settings.SameTargets(before)) Save(instance, settings);
                return settings;
            }
            finally { instance.SettingsLock.Exit(); }
        }

        // Starts settings.txt from these settings when it does not exist, and
        // says whether it did. A file that exists, usable or not, is left as
        // it is.
        public static bool CreateIfMissing(Instance instance, Settings from)
        {
            instance.SettingsLock.Enter();
            try
            {
                if (File.Exists(instance.SettingsPath)) return false;
                Save(instance, from);
                return true;
            }
            finally { instance.SettingsLock.Exit(); }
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
        // Update and CreateIfMissing call it, holding the copy's SettingsLock.
        private static void Save(Instance instance, Settings settings)
        {
            string path = instance.SettingsPath;
            StringBuilder text = new StringBuilder();
            text.AppendLine("# Discord Stream Mute settings. The watcher applies edits to this file within a second.");
            text.AppendLine("# device = <playback device name>  As --list shows it: without the counter, such as \"2- \", that");
            text.AppendLine("#                                  Windows adds to some names. * is any run of characters, ? is one.");
            text.AppendLine("# app = <process name>             Without .exe.");
            text.AppendLine("# Other lines are ignored. Picking devices in the program rewrites this file, which drops added comments.");
            text.AppendLine();
            foreach (string device in settings.Devices) text.AppendLine("device = " + device);
            foreach (string app in settings.Apps) text.AppendLine("app = " + app);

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
            string hint = "";
            if (busy)
            {
                // Windows answers "access denied" for a read-only file too.
                bool readOnly = false;
                try { readOnly = (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0; } catch { }
                hint = readOnly
                    ? " The file is read-only. Clear that in its properties and try again."
                    : " Another program may have the file open. Close it and try again.";
            }
            throw new IOException("Cannot save " + path + " (" + new System.ComponentModel.Win32Exception(error).Message + ")." + hint);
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

        public LiveSettings(Instance instance, LogWriter log)
        {
            FilePath = instance.SettingsPath;
            this.log = log;
            ReadStamp(out stampTime, out stampLength);

            Settings read = null;
            string problem = null;
            try
            {
                // A watcher that starts with no file starts one, with nothing
                // picked. With a file it takes no lock: one that another
                // process holds would hold up the start, or fail it.
                if (!File.Exists(FilePath)) SettingsFile.CreateIfMissing(instance, SettingsFile.Defaults());
                SettingsFile.TryRead(FilePath, out read, out problem);
            }
            catch (Exception ex) { problem = ex.Message; }

            if (read != null)
            {
                Current = read;
                NoteIgnored(Current);
                return;
            }
            Current = SettingsFile.Defaults();
            // The stamp read above belongs to a file that was never applied. A
            // program that closes the file does not change the stamp, so
            // keeping it would leave nothing picked until the next write.
            // Forgetting it makes every pass try again.
            stampLength = NeverRead;
            // The text Refresh compares with, so the first pass does not log
            // the same problem a second time.
            lastProblem = problem;
            log("Settings not applied: " + problem + ". The watcher mutes nothing until it is fixed.");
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
                    log("Settings not applied: " + problem + ". Keeping the settings in use.");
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
}
