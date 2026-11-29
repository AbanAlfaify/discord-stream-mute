using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace DiscordStreamMute
{
    internal static partial class Program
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

        // Kept in fields so the garbage collector cannot take them while the
        // watcher loop runs. A local that is never read again is collected, and
        // a collected mutex lets a second watcher start.
        private static Mutex watcherMutex;
        private static FileSystemWatcher settingsWatcher;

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

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);
    }
}
