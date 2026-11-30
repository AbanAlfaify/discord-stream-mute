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
        // was not listed yet on the first look, and after an unmute (see
        // SettleMs).
        private static readonly int[] FollowUpDelaysMs = { 250, 1000 };
        private const string FollowUp = ", follow-up";

        // When sessions of one exe open together where Windows keeps a mute
        // for it, Windows can mute one of them again right after the
        // watcher's unmute. Measured with two to four opening at once: 99 of
        // 186 sessions were muted again once, 35 to 213 ms after the unmute,
        // and none twice. So for this long after its first unmute of a
        // session, a pass that finds the session muted unmutes it once more.
        // Each unmute more is a turn more when another copy's watcher mutes
        // there. The follow-ups after an unmute run at 250 and 1250 ms,
        // inside it.
        private const int SettleMs = 2000;
        private const int MaxUnmutes = 2;

        // Not working takes both: this many failed passes in a row, and this
        // long since the first of them. One or two passes fail when a device
        // is unplugged in the middle of a scan, and passes come in bursts just
        // then, because sessions move to another device.
        private const int FailingAfterPasses = 3;
        private const int FailingAfterMs = 9000;

        // How long a pass waits for a command that unmutes after its save.
        private const int PassLockWaitMs = 2000;

        // Longer than this and the process asking for a pause gives up on the answer.
        private const int PauseLockWaitMs = 500;

        // Set by the test build only: called at the start of every pass with
        // the reason for it, and of a pause with "pause", and may throw to
        // make that fail.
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
        private static string followUpReason;
        private static int failedPasses;
        private static int firstFailureTick;
        private static string lastError;
        private static List<string> letGoErrors = new List<string>();

        // The ids of the devices this watcher has kept the apps muted on,
        // having muted them or found them muted while it muted there. Windows
        // keeps a session's mute for each app and device and starts the app's
        // next session there muted, so a device in here that is no longer
        // picked is one the watcher unmutes on. Kept for the life of the
        // process, and never holds a device the watcher did not keep muted.
        private static readonly List<string> keptMuted = new List<string>();

        // The sessions the watcher has seen not muted, or unmuted itself, on
        // a device it unmutes on. Once a session has settled (see Seen), it
        // leaves it alone, so a mute set on it later, by hand, by --once or
        // by another copy's watcher, stands. Unmuting on every pass, two
        // copies' watchers would take turns on a device for as long as both
        // run. Each key also says why the device is unmuted on, so a device
        // ticked during a pause is unmuted on again. Every pass builds it
        // anew from the sessions it finds, so it holds no session that ended
        // or that a pass muted.
        private static Dictionary<string, Seen> leftUnmuted = new Dictionary<string, Seen>();
        private const string PickedPaused = "picked, paused ";
        private const string LetGo = "let go ";
        private static bool trimmed;

        // A session found not muted has settled. One the watcher unmuted
        // settles SettleMs after the first unmute, or at MaxUnmutes unmutes.
        private sealed class Seen
        {
            // When the watcher first unmuted the session, and how many times
            // in all. None when it found the session not muted.
            public int FirstUnmuteTick;
            public int Unmutes;

            // Not settled yet: a pass that finds it muted unmutes it again.
            public bool Settling(int now)
            {
                return Unmutes > 0 && Unmutes < MaxUnmutes && unchecked(now - FirstUnmuteTick) < SettleMs;
            }
        }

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
            uint timeout = passDue ? 0 : (uint)Math.Max(0, unchecked(nextPassTick - Environment.TickCount));
            // The notification area did not take the icon: the next turn tries again.
            if (trayRefused) timeout = Math.Min(timeout, 2000);

            // 0x04FF = QS_ALLINPUT, 4 = MWMO_INPUTAVAILABLE
            uint woke = Win32.MsgWaitForMultipleObjectsEx(1, handles, timeout, 0x04FF, 4);
            if (woke == 0) OnSignal();
            // Whatever ended the wait: a steady run of messages would otherwise
            // keep ending it first and hold a due pass back.
            else if (unchecked(nextPassTick - Environment.TickCount) <= 0) passDue = true;
        }

        private static void OnSignal()
        {
            passDue = true;
            reason = "session event";
            FollowUpsAfter(reason);
        }

        // The follow-ups start over after a pass for this reason, and are
        // logged as its follow-ups.
        private static void FollowUpsAfter(string passReason)
        {
            followUp = 0;
            followUpReason = passReason.EndsWith(FollowUp) ? passReason : passReason + FollowUp;
        }

        // The next pass: a follow-up while one is due, else a safety scan.
        private static void ScheduleNext()
        {
            int wait = SafetyScanSeconds * 1000;
            if (followUp >= 0 && followUp < FollowUpDelaysMs.Length) wait = FollowUpDelaysMs[followUp++];
            else followUp = -1;
            nextPassTick = unchecked(Environment.TickCount + wait);
            reason = followUp < 0 ? "safety scan" : followUpReason;
        }

        // The tray menu blocks the loop thread until it closes. Windows keeps
        // calling this meanwhile, so passes go on at their usual times.
        private static void WhileMenuOpen()
        {
            if (signal.WaitOne(0)) OnSignal();
            if (unchecked(nextPassTick - Environment.TickCount) <= 0) passDue = true;
            RunPassIfDue();
        }

        private static void RunPassIfDue()
        {
            if (!passDue) return;
            passDue = false;
            string passReason = reason;
            bool unmuted;
            string problem = Pass(ref passReason, mode, PassLockWaitMs, out unmuted);

            // Left alone, .NET lets the leftovers of every pass pile up for a
            // long time before it cleans up (measured: about 0.7 MB per
            // minute). Almost nothing here stays alive between passes, so
            // cleaning up after each one is cheap and keeps memory flat.
            GC.Collect();

            if (problem == null)
            {
                failedPasses = 0;
                lastError = null;
                if (mode == WatcherMode.Failing)
                {
                    mode = WatcherMode.Muting;
                    Log.Write("Muting works again.");
                }
            }
            else
            {
                if (problem != lastError)
                {
                    Log.Write("Scan failed: " + problem);
                    lastError = problem;
                }
                if (failedPasses++ == 0) firstFailureTick = Environment.TickCount;
                int failingForMs = unchecked(Environment.TickCount - firstFailureTick);
                if (mode == WatcherMode.Muting && failedPasses >= FailingAfterPasses && failingForMs >= FailingAfterMs)
                {
                    mode = WatcherMode.Failing;
                    Log.Write("Not working: " + failedPasses + " passes in a row failed, over " + (failingForMs + 500) / 1000 + " seconds.");
                }
            }

            if (unmuted) FollowUpsAfter(passReason);
            ScheduleNext();
        }

        // What a pass in this mode does on a device. Muting keeps the apps
        // muted on the picked devices. Paused, it unmutes them there: Windows
        // starts an app's session muted on a device where the app was muted
        // before, so a session that opens during a pause, or a device ticked
        // during one, would otherwise stay muted. On a device the watcher has
        // let go, it unmutes them in either mode (see keptMuted). An unmute
        // reaches each session until it has settled (see leftUnmuted).
        private static int ActionOn(string deviceId, string deviceName, WatcherMode passMode)
        {
            if (Audio.MatchesAny(live.Current.Devices, deviceName)) return passMode == WatcherMode.Paused ? Audio.ActionUnmute : Audio.ActionMute;
            return keptMuted.Contains(deviceId) ? Audio.ActionUnmute : Audio.ActionNone;
        }

        // A session on a device the watcher unmutes on, with the reason.
        private static string UnmuteKey(SessionInfo s)
        {
            return (Audio.MatchesAny(live.Current.Devices, s.Device) ? PickedPaused : LetGo) + s.Id;
        }

        // One pass, as a watcher in passMode runs it. Null when every session
        // of the apps on a picked device ended as it asked, or was left alone
        // (see leftUnmuted), or else what did not, as when Core Audio threw or
        // Windows did not apply a mute. A device the watcher let go does not
        // fail the pass: each session Windows did not unmute there is logged
        // once for as long as the passes in a row find it so. passReason ends
        // as the reason the pass logged, and unmuted says whether it unmuted
        // a session.
        private static string Pass(ref string passReason, WatcherMode passMode, int lockWaitMs, out bool unmuted)
        {
            unmuted = false;
            bool locked = instance.PassLock.Enter(lockWaitMs);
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
                DeviceAction actionOn = delegate(string id, string name) { return ActionOn(id, name, passMode); };
                Audio.SyncRegistrations(actionOn, registrations, listener, TimeSpan.FromMinutes(RenewMinutes), Log.Write);

                Dictionary<string, Seen> left = leftUnmuted;
                int now = Environment.TickCount;
                Predicate<SessionInfo> leave = delegate(SessionInfo s)
                {
                    Seen seen;
                    return left.TryGetValue(UnmuteKey(s), out seen) && !seen.Settling(now);
                };
                Dictionary<string, Seen> stillLeft = new Dictionary<string, Seen>();
                string notDone = null;
                List<string> letGoNotDone = new List<string>();
                foreach (SessionInfo s in Audio.Scan(live.Current.Apps, actionOn, leave))
                {
                    if (!s.TargetApp) continue;
                    bool mute = actionOn(s.DeviceId, s.Device) == Audio.ActionMute;
                    string key = mute ? null : UnmuteKey(s);
                    Seen seen = null;
                    if (key != null) left.TryGetValue(key, out seen);
                    if (s.Changed) Log.Write((mute ? "Muted " : "Unmuted ") + s.App + " (pid " + s.ProcessId + ") on " + s.Device + " [" + passReason + "]");
                    else if (s.Muted != mute && seen == null)
                    {
                        string what = "Windows did not " + (mute ? "mute " : "unmute ") + s.App + " (pid " + s.ProcessId + ") on " + s.Device;
                        if (Audio.MatchesAny(live.Current.Devices, s.Device)) notDone = what;
                        else letGoNotDone.Add(what);
                    }
                    if (mute && s.Muted && !keptMuted.Contains(s.DeviceId)) keptMuted.Add(s.DeviceId);
                    if (key == null) continue;
                    if (s.Changed)
                    {
                        if (seen == null)
                        {
                            seen = new Seen();
                            seen.FirstUnmuteTick = now;
                        }
                        seen.Unmutes++;
                        unmuted = true;
                    }
                    else if (seen == null && !s.Muted) seen = new Seen();
                    if (seen != null) stillLeft[key] = seen;
                }
                leftUnmuted = stillLeft;
                foreach (string what in letGoNotDone)
                {
                    if (!letGoErrors.Contains(what)) Log.Write(what + ", which is no longer picked.");
                }
                letGoErrors = letGoNotDone;
                return notDone;
            }
            catch (Exception ex) { return ex.Message; }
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
                    Pause();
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
                    // Also reads settings.txt again, whatever its time stamp says.
                    live.MarkDirty();
                    ScanNow("asked");
                    break;
                case WatcherRequest.Quit:
                    quit = true;
                    break;
            }
            return mode;
        }

        // Follow-ups that are due still run after it.
        private static void ScanNow(string why)
        {
            passDue = true;
            reason = why;
            RunPassIfDue();
        }

        // The first paused pass, run before the mode changes. Nothing is
        // written to disk: a pause ends with this process, so the tool is
        // always muting again after a restart.
        //
        // Each pause asked for unmutes on the picked devices, also on a
        // watcher that is paused already: it forgets the sessions the paused
        // passes leave alone, so a mute set there during the pause ends too.
        // An uninstall that cannot read the picks counts on this.
        //
        // When Windows leaves something muted, the watcher is not paused and
        // answers with the mode it was in: "paused, not muted on the picked
        // devices" would not be true, and asking again tries again. One that
        // was paused stays paused.
        private static void Pause()
        {
            Dictionary<string, Seen> letGo = new Dictionary<string, Seen>();
            foreach (KeyValuePair<string, Seen> entry in leftUnmuted)
            {
                if (!entry.Key.StartsWith(PickedPaused, StringComparison.Ordinal)) letGo.Add(entry.Key, entry.Value);
            }
            leftUnmuted = letGo;
            string passReason = "pause";
            bool unmuted;
            string problem = Pass(ref passReason, WatcherMode.Paused, PauseLockWaitMs, out unmuted);
            if (unmuted)
            {
                FollowUpsAfter(passReason);
                ScheduleNext();
            }
            if (problem != null)
            {
                if (mode == WatcherMode.Paused) Log.Write("Still paused. " + problem + ".");
                else Log.Write("Not paused: " + problem + (mode == WatcherMode.Failing ? ". The watcher is still not working." : ". Muting goes on."));
                return;
            }
            if (mode == WatcherMode.Paused) return;
            mode = WatcherMode.Paused;
            failedPasses = 0;
            lastError = null;
            Log.Write("Paused. The watcher mutes nothing until it is resumed or starts again.");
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
            Write(Instance.Self, message);
        }

        // Into another copy's log, such as that of the watcher a window shows.
        public static void Write(Instance instance, string message)
        {
            string path = instance.LogPath;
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
                Append(path, line + Environment.NewLine);
            }
            catch { }
        }

        // The newest lines, read without keeping a line from being written.
        public static string[] Read(Instance instance)
        {
            using (FileStream stream = new FileStream(instance.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader reader = new StreamReader(stream))
            {
                return reader.ReadToEnd().Split(new string[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            }
        }

        // A program that reads the log its own way holds it for a few
        // milliseconds and refuses writers meanwhile. The line waits for it:
        // the reason for "Not working" is written once and nowhere else.
        private static void Append(string path, string text)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using (FileStream stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    using (StreamWriter writer = new StreamWriter(stream))
                    {
                        writer.Write(text);
                    }
                    return;
                }
                catch (IOException)
                {
                    if (attempt == 9) return;
                }
                Thread.Sleep(15);
            }
        }
    }
}
