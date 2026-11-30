using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace DiscordStreamMute
{
    // The always-running part: one loop on one thread that mutes, waits, and
    // answers the control window. That thread alone reads and writes the mode,
    // so pause and health need no lock.
    internal static class Watcher
    {
        // Fallback check in case Windows did not send a notification.
        private const int SafetyScanSeconds = 5;

        // How often the notification hookup on each device is replaced with a
        // fresh one, in case the old one silently stopped working.
        private const int RenewMinutes = 10;

        // Extra checks shortly after a notification, in case the new session
        // was not listed yet on the first look.
        private static readonly int[] FollowUpDelaysMs = { 250, 1000 };

        // About ten seconds of failed passes. One or two happen when a device
        // is unplugged in the middle of a scan.
        private const int FailingAfterPasses = 3;

        // Longer than this and the process asking for a pause gives up on the answer.
        private const int PauseLockWaitMs = 500;

        // Set by the test build only: called at the start of every pass with
        // the reason for it, and may throw to make the pass fail.
        internal static Action<string> PassHook = null;

        // Kept in fields so the garbage collector cannot take them while the
        // loop runs. A collected mutex lets a second watcher start.
        private static Mutex watcherMutex;
        private static FileSystemWatcher settingsWatcher;

        private static Instance instance;
        private static LiveSettings live;
        private static AutoResetEvent signal;
        private static SessionListener listener;
        private static Dictionary<string, Registration> registrations;

        private static WatcherMode mode = WatcherMode.Muting;
        private static bool quit;
        private static bool passDue;
        private static string reason;
        private static int nextPassTick;
        private static int followUp = -1;
        private static int failedPasses;
        private static string lastError;
        private static bool trimmed;

        public static void Run()
        {
            instance = Instance.Self;
            bool owned;
            watcherMutex = new Mutex(true, instance.WatcherMutex, out owned);
            if (!owned) return; // a watcher is already running

            // Opened before anything slow, so a command sent right after the
            // start finds a watcher that answers.
            ControlWindow control = null;
            try { control = new ControlWindow(instance, Handle, WhileMenuOpen); }
            catch (Exception ex)
            {
                Log.Write("Cannot open the control window (" + ex.Message + "). Muting works, but pause, stop and the tray icon do not.");
            }

            live = new LiveSettings(instance, Log.Write);
            Log.Write("Watcher started (pid " + Win32.GetCurrentProcessId() + "). " + Describe(live.Current));

            signal = new AutoResetEvent(false);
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
                Log.Write("Cannot watch " + SettingsFile.FileName + " (" + ex.Message + "). Edits apply within " + SafetyScanSeconds + " seconds instead.");
            }
            listener = new SessionListener(signal);
            registrations = new Dictionary<string, Registration>();
            IntPtr[] handles = { signal.SafeWaitHandle.DangerousGetHandle() };

            passDue = true;
            reason = "startup";
            while (!quit)
            {
                RunPassIfDue();
                if (control != null)
                {
                    bool hadIcon = control.Tray.Visible;
                    // A request that arrives inside Show can change the mode.
                    WatcherMode shown;
                    do
                    {
                        shown = mode;
                        control.Tray.Show(shown);
                    }
                    while (shown != mode);
                    // Showing the icon loads the shell's libraries. Back to
                    // muting, they are not needed until the next pause.
                    if (hadIcon && !control.Tray.Visible) TrimMemory();
                }
                if (quit) break;
                Wait(handles, control != null && control.Tray.Refused);
                if (control != null) control.Pump();

                // Once, after the first full turn: by now everything a turn
                // runs has been compiled. Trimming earlier lets the rest of
                // the turn pull the compiler back into memory, where it then
                // stays (measured: 1.4 MB of working set).
                if (!trimmed)
                {
                    trimmed = true;
                    TrimMemory();
                }
            }

            if (control != null)
            {
                control.Tray.Show(WatcherMode.Muting);
                control.Destroy();
            }
            Audio.DropRegistrations(registrations, listener);
            Log.Write("Watcher stopped.");
        }

        // Sleeps until a pass is due, the audio or settings signal fires, or a
        // window message arrives. Only the first two make a pass due: a status
        // query or a tray click never starts a scan.
        private static void Wait(IntPtr[] handles, bool trayRefused)
        {
            const uint Infinite = 0xFFFFFFFF;
            uint timeout;
            if (mode == WatcherMode.Paused) timeout = trayRefused ? 2000 : Infinite;
            else if (passDue) timeout = 0;
            else timeout = (uint)Math.Max(0, unchecked(nextPassTick - Environment.TickCount));

            // 0x04FF = QS_ALLINPUT, 4 = MWMO_INPUTAVAILABLE
            uint woke = Win32.MsgWaitForMultipleObjectsEx(1, handles, timeout, 0x04FF, 4);
            if (woke == 0) OnSignal();
            // 258 = WAIT_TIMEOUT
            else if (woke == 258 && mode != WatcherMode.Paused) passDue = true;
        }

        private static void OnSignal()
        {
            passDue = true;
            reason = "session event";
            followUp = 0;
        }

        // The tray menu blocks the loop thread until it closes. Windows keeps
        // calling this meanwhile, so passes go on at their usual times.
        private static void WhileMenuOpen()
        {
            if (signal.WaitOne(0)) OnSignal();
            if (mode != WatcherMode.Paused && unchecked(nextPassTick - Environment.TickCount) <= 0) passDue = true;
            RunPassIfDue();
        }

        private static void RunPassIfDue()
        {
            if (!passDue || mode == WatcherMode.Paused) return;
            passDue = false;
            bool ok = RunPass(reason);

            // Left alone, .NET lets the leftovers of every pass pile up for a
            // long time before it cleans up (measured: about 0.7 MB per
            // minute). Almost nothing here stays alive between passes, so
            // cleaning up after each one is cheap and keeps memory flat.
            GC.Collect();

            if (ok)
            {
                failedPasses = 0;
                if (mode == WatcherMode.Failing)
                {
                    mode = WatcherMode.Muting;
                    Log.Write("Muting works again.");
                }
            }
            else if (++failedPasses >= FailingAfterPasses && mode == WatcherMode.Muting)
            {
                mode = WatcherMode.Failing;
                Log.Write("Not working: " + failedPasses + " passes in a row failed.");
            }

            int wait = SafetyScanSeconds * 1000;
            if (followUp >= 0 && followUp < FollowUpDelaysMs.Length) wait = FollowUpDelaysMs[followUp++];
            else followUp = -1;
            nextPassTick = unchecked(Environment.TickCount + wait);
            reason = followUp < 0 ? "safety scan" : "session event, follow-up";
        }

        // One mute pass. False when Core Audio threw, or when a session that
        // should be muted is still playing after the pass.
        private static bool RunPass(string passReason)
        {
            bool locked = instance.PassLock.Enter(2000);
            try
            {
                if (PassHook != null) PassHook(passReason);

                // Looked at first on every pass, so a pass never runs on
                // settings older than the file.
                if (live.Refresh())
                {
                    passReason = "settings changed";
                    Log.Write("Settings changed. " + Describe(live.Current));
                }
                Settings settings = live.Current;
                Audio.SyncRegistrations(settings.Devices, registrations, listener, TimeSpan.FromMinutes(RenewMinutes), Log.Write);

                string notMuted = null;
                foreach (SessionInfo s in Audio.Scan(settings, Audio.ActionMute))
                {
                    if (s.Changed) Log.Write("Muted " + s.App + " (pid " + s.ProcessId + ") on " + s.Device + " [" + passReason + "]");
                    else if (s.TargetApp && !s.Muted) notMuted = s.App + " (pid " + s.ProcessId + ") on " + s.Device;
                }
                if (notMuted != null) throw new InvalidOperationException("Windows did not mute " + notMuted);
                lastError = null;
                return true;
            }
            catch (Exception ex)
            {
                if (ex.Message != lastError)
                {
                    Log.Write("Scan failed: " + ex.Message);
                    lastError = ex.Message;
                }
                return false;
            }
            finally
            {
                if (locked) instance.PassLock.Exit();
            }
        }

        // Runs on the loop thread, called by the control window. Besides the
        // loop's own pump, that happens inside Shell_NotifyIcon and inside the
        // tray menu, never inside a pass, so the work is done here and the
        // answer is the mode after it. Every request is safe to repeat.
        private static WatcherMode Handle(WatcherRequest request)
        {
            switch (request)
            {
                case WatcherRequest.Pause:
                    if (mode != WatcherMode.Paused) Pause();
                    break;
                case WatcherRequest.Resume:
                    if (mode == WatcherMode.Paused)
                    {
                        mode = WatcherMode.Muting;
                        failedPasses = 0;
                        Log.Write("Resumed.");
                        ScanNow("resumed");
                    }
                    break;
                case WatcherRequest.ScanNow:
                    if (mode != WatcherMode.Paused)
                    {
                        // Also reads settings.txt again, whatever its time stamp says.
                        live.MarkDirty();
                        ScanNow("asked");
                    }
                    break;
                case WatcherRequest.Quit:
                    quit = true;
                    break;
            }
            return mode;
        }

        private static void ScanNow(string why)
        {
            passDue = true;
            reason = why;
            followUp = -1;
            RunPassIfDue();
        }

        // Unmutes what the watcher muted and stops listening. Nothing is
        // written to disk: a pause ends with this process, so the tool is
        // always muting again after a restart.
        private static void Pause()
        {
            bool locked = instance.PassLock.Enter(PauseLockWaitMs);
            try
            {
                live.Refresh();
                foreach (SessionInfo s in Audio.Scan(live.Current, Audio.ActionUnmute))
                {
                    if (s.Changed) Log.Write("Unmuted " + s.App + " (pid " + s.ProcessId + ") on " + s.Device + " [paused]");
                }
            }
            catch (Exception ex)
            {
                Log.Write("Could not unmute for the pause: " + ex.Message);
            }
            finally
            {
                if (locked) instance.PassLock.Exit();
            }
            Audio.DropRegistrations(registrations, listener);
            mode = WatcherMode.Paused;
            passDue = false;
            failedPasses = 0;
            lastError = null;
            Log.Write("Paused. Nothing is muted until it is resumed or the watcher starts again.");
        }

        // Startup code and data are not needed again, so hand that memory back.
        private static void TrimMemory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Win32.SetProcessWorkingSetSize(Win32.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }

        private static string Describe(Settings settings)
        {
            string devices = settings.Devices.Count == 0 ? "none picked" : string.Join(" | ", settings.Devices.ToArray());
            return "Devices: " + devices + ". Apps: " + string.Join(", ", settings.Apps.ToArray()) + ".";
        }
    }

    // The log beside the running exe. Kept short: the newest 200 lines once it
    // passes 256 KB.
    internal static class Log
    {
        public static void Write(string message)
        {
            string path = Instance.Self.LogPath;
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message;
            try
            {
                FileInfo info = new FileInfo(path);
                if (info.Exists && info.Length > 256 * 1024)
                {
                    string[] lines = File.ReadAllLines(path);
                    int keep = Math.Min(lines.Length, 200);
                    string[] tail = new string[keep];
                    Array.Copy(lines, lines.Length - keep, tail, 0, keep);
                    File.WriteAllLines(path, tail);
                }
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch { }
        }
    }
}
