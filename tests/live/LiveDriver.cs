using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DiscordStreamMute.Tests
{
    // The shipped exe, end to end, as a copy in a scratch folder: its real
    // watcher and its real window, with a silent probe standing in for
    // Discord. The window is driven the way Narrator would drive it, through
    // MSAA and posted messages, and every result is read back from Windows:
    // the probe's mute state from Core Audio, the watcher through its control
    // window, settings.txt and the log from disk.
    //
    // This is DiscordStreamMute.Live.exe, which build.ps1 -Test builds from
    // src, tests\ui (for its MSAA reader) and tests\live. Its one argument is
    // the folder, which holds DiscordStreamMute.exe, DsmCoreTests.exe and
    // DsmAudioProbe.exe (tools\verify.ps1 -Live puts them there). The copy has
    // its own watcher, locks and settings.txt, so the installed copy and
    // Discord are never touched.
    //
    // Nothing shows on screen or takes focus (see Launch). A guard samples
    // the desktop throughout. If the window ever becomes the foreground
    // window, the guard ends it within 10 ms, which hands the foreground back,
    // and the run fails. Two buttons are never pressed: Open log would open
    // Notepad, and Start with Windows would write the real Startup folder.
    internal sealed class LiveDriver
    {
        private const int Second = 1000;

        private readonly Instance copy;
        private readonly string folder;
        private readonly string appA, appB;
        private readonly List<Process> started = new List<Process>();
        private readonly Guard guard = new Guard();
        private static Guard running;
        private string device;
        private LiveWindow window;
        private Process windowProcess;
        private int failures;
        private int notChecked;

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 0 || !File.Exists(Path.Combine(args[0], App.Name + ".exe")))
            {
                Console.WriteLine("DiscordStreamMute.Live.exe <folder holding a copy of the exe> [idle <seconds>]. Run it through tools\\verify.ps1 -Live.");
                return 2;
            }
            LiveDriver driver = new LiveDriver(Path.GetFullPath(args[0]));
            if (args.Length == 3 && args[1] == "idle") return driver.Idle(int.Parse(args[2]));
            Outside before = Outside.Read();
            Console.WriteLine("Scratch copy: " + driver.folder + " (scope " + driver.copy.Scope + ")");
            Console.WriteLine("Before: " + before);
            running = driver.guard;
            try { driver.Scenarios(); }
            catch (Exception ex) { driver.Check("the run got to its end", false, ex.ToString()); }
            finally { driver.Stop(); }

            Console.WriteLine();
            driver.guard.Report(driver);
            Outside after = Outside.Read();
            Console.WriteLine("After:  " + after);
            driver.Check("the installed copy, Discord, the Startup folder and the Start menu are as they were", after.Same(before), "");
            List<string> left = driver.LeftRunning();
            driver.Check("nothing from the scratch copy is left running", left.Count == 0, string.Join(", ", left.ToArray()));

            Console.WriteLine();
            if (driver.failures == 0 && driver.notChecked == 0) Console.WriteLine("Live: every check held.");
            else Console.WriteLine("Live: " + driver.failures + " check(s) FAILED, " + driver.notChecked + " not checked.");
            return driver.failures == 0 && driver.notChecked == 0 ? 0 : 1;
        }

        // The window's memory while nobody touches it: the scenarios read
        // its controls through MSAA fifty times a second, which the window
        // pays for. Prints a sample every 10 s.
        private int Idle(int seconds)
        {
            try
            {
                windowProcess = Launch(copy.ExePath, out window);
                guard.Watch(window.Hwnd, windowProcess.Id, copy);
                for (int waited = 0; waited <= seconds; waited += 10)
                {
                    if (waited > 0) Thread.Sleep(10 * Second);
                    if (guard.Tripped) return 1;
                    windowProcess.Refresh();
                    Console.WriteLine("open for " + waited + " s: working set " + (windowProcess.WorkingSet64 / 1048576.0).ToString("0.0") + " MB, private "
                        + (windowProcess.PrivateMemorySize64 / 1048576.0).ToString("0.0") + " MB");
                }
                Win.PostMessage(window.Hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
                windowProcess.WaitForExit(5 * Second);
            }
            finally { Stop(); }
            guard.Report(this);
            return failures == 0 ? 0 : 1;
        }

        private LiveDriver(string folder)
        {
            this.folder = folder;
            copy = Instance.Of(folder);
            // Named for this run: another test run's watcher mutes anything called DsmAudioProbe.
            string run = Guid.NewGuid().ToString("N").Substring(0, 6);
            appA = "DsmLive" + run + "A";
            appB = "DsmLive" + run + "B";
        }

        internal void Check(string name, bool ok, string evidence)
        {
            if (!ok) failures++;
            Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name);
            if (!string.IsNullOrEmpty(evidence)) Console.WriteLine("        " + evidence.Replace("\n", "\n        "));
        }

        // A check whose premise never held, so it proves nothing either way.
        // The run does not pass with one.
        private void NotChecked(string name, string evidence)
        {
            notChecked++;
            Console.WriteLine("NOT CHECKED  " + name);
            Console.WriteLine("        " + evidence.Replace("\n", "\n        "));
        }

        private static string Opened(bool? muted)
        {
            return muted == true ? "muted" : muted == false ? "not muted" : "no session";
        }

        // The watcher's log line for unmuting this probe's session on the
        // event of the session opening, or null. Not exact, also in a
        // follow-up of that event.
        private string SessionEventUnmute(Process probe, bool exact)
        {
            string line = LastLogged("Unmuted " + appA + " \\(pid " + probe.Id + "\\) on .*\\[session event" + (exact ? "\\]" : ""));
            return line == "(nothing)" ? null : line;
        }

        private void Scenarios()
        {
            string probeExe = Path.Combine(folder, "DsmAudioProbe.exe");
            string testsExe = Path.Combine(folder, "DsmCoreTests.exe");
            File.Copy(probeExe, Path.Combine(folder, appA + ".exe"));
            File.Copy(probeExe, Path.Combine(folder, appB + ".exe"));

            Section("Start: probe, watcher, window");
            Process probe = Start(Path.Combine(folder, appA + ".exe"), "");
            if (Until(delegate { return (device = DeviceOf(appA)) != null; }, 5 * Second) < 0) throw new InvalidOperationException("The probe has no audio session. Is there a default playback device?");
            Console.WriteLine("The probe " + appA + " plays on: " + device);
            WriteSettings(device, appA);

            Start(copy.ExePath, "--watch");
            int ms = Until(delegate { return Muted(appA) == true; }, 5 * Second);
            Check("the copy's watcher mutes the probe", ms >= 0, ms + " ms after the watcher was started; watcher " + Watcher());

            IntPtr foreground = Native.GetForegroundWindow();
            windowProcess = Launch(copy.ExePath, out window);
            guard.Watch(window.Hwnd, windowProcess.Id, copy);
            Native.RECT rect;
            Native.GetWindowRect(window.Hwnd, out rect);
            Check("the real window started minimized and not activated, and now sits beyond the last monitor",
                !Native.IsIconic(window.Hwnd) && !Guard.OnScreen(rect) && Native.GetForegroundWindow() != window.Hwnd,
                "window at " + rect.Left + "," + rect.Top + ", screens end at x " + Guard.ScreensRight() + "; foreground window unchanged: " + (Native.GetForegroundWindow() == foreground));

            ms = Until(delegate { return Status().StartsWith("On. ") && RowIs(true, "Muted"); }, 5 * Second);
            Check("the window says On, and the probe's device is ticked and Muted", ms >= 0, Status() + "\n" + Describe(Row()));

            Section("Tick and untick the row");
            Row().DoDefault();
            ms = Until(delegate { return Muted(appA) == false; }, 3 * Second);
            int ui = Until(delegate { return Status().StartsWith("Not set up. ") && RowIs(false, "Not muted"); }, 3 * Second);
            Check("unticking the row unmutes the probe within a second", ms >= 0 && ms < Second && ui >= 0 && !Saved().Contains("device = " + device),
                "probe unmuted " + ms + " ms after the click; window after " + ui + " ms: " + Status() + "\n" + Describe(Row()) + "\nsettings.txt: " + Saved());
            Row().DoDefault();
            ms = Until(delegate { return Muted(appA) == true; }, 3 * Second);
            ui = Until(delegate { return Status().StartsWith("On. ") && RowIs(true, "Muted"); }, 3 * Second);
            Check("ticking it mutes the probe within a second", ms >= 0 && ms < Second && ui >= 0 && Saved().Contains("device = " + device),
                "probe muted " + ms + " ms after the click; window after " + ui + " ms: " + Status() + "\n" + Describe(Row()) + "\nsettings.txt: " + Saved());

            Section("Pause and Resume");
            Press("Pause muting");
            ms = Until(delegate { return Muted(appA) == false; }, 3 * Second);
            ui = Until(delegate { return Status().StartsWith("Paused. ") && RowIs(true, "Paused"); }, 3 * Second);
            int tray = Until(delegate { return Logged("Tray icon shown \\(paused\\)") > 0; }, 3 * Second);
            Check("Pause muting unmutes the probe, the window says Paused, and the tray icon is up per the log",
                ms >= 0 && ms < Second && ui >= 0 && tray >= 0 && Watcher() == WatcherStatus.Paused,
                "probe unmuted " + ms + " ms after the click; window after " + ui + " ms: " + Status() + "\n" + Describe(Row()) + "\nlog: " + LastLogged("Tray icon"));
            Press("Resume muting");
            ms = Until(delegate { return Muted(appA) == true; }, 3 * Second);
            ui = Until(delegate { return Status().StartsWith("On. ") && RowIs(true, "Muted"); }, 3 * Second);
            tray = Until(delegate { return Logged("Tray icon removed") > 0; }, 3 * Second);
            Check("Resume muting mutes it again within a second, and the tray icon goes",
                ms >= 0 && ms < Second && ui >= 0 && tray >= 0 && Watcher() == WatcherStatus.Muting,
                "probe muted " + ms + " ms after the click; window after " + ui + " ms: " + Status() + "\nlog: " + LastLogged("Tray icon"));

            // Windows keeps a session's mute for each exe and device, and applies it to the app's next session
            // there. Each step below closes the probe, so the next session of it opens muted. The driver's first
            // read races the watcher, so the watcher's own unmute of that session, logged on the event of its
            // opening, is what shows that it opened muted. When Windows opened it not muted, the step is set up
            // again a few times, and then reported as not checked.
            Section("Mutes Windows keeps");
            const int Tries = 3;
            string name = "paused with the probe closed, its next session on the picked device opens muted and the watcher unmutes it within a few seconds";
            string unmute = null, evidence = null;
            bool? opened = null;
            for (int attempt = 1; attempt <= Tries; attempt++)
            {
                End(probe);
                Press("Pause muting");
                ui = Until(delegate { return Status().StartsWith("Paused. ") && Watcher() == WatcherStatus.Paused; }, 3 * Second);
                probe = Start(Path.Combine(folder, appA + ".exe"), "");
                opened = null;
                Until(delegate { return (opened = Muted(appA)) != null; }, 5 * Second);
                ms = Until(delegate { return Muted(appA) == false; }, 5 * Second);
                Thread.Sleep(Second);
                bool stays = Muted(appA) == false;
                int row = Until(delegate { return RowIs(true, "Paused") && Status() == "Paused. Discord is not muted anywhere. Your playback device will be muted again when you resume, or the next time you sign in."; }, 3 * Second);
                unmute = SessionEventUnmute(probe, false);
                evidence = "try " + attempt + ": paused after " + ui + " ms; the driver's first read: " + Opened(opened) + "; read not muted " + ms + " ms later, and still a second after: " + stays
                    + "\nlog: " + (unmute ?? "no unmute of pid " + probe.Id + " on a session event") + "\n" + Status() + "\n" + Describe(Row());
                if (unmute != null || opened == true)
                {
                    Check(name, unmute != null && ui >= 0 && ms >= 0 && ms < 3 * Second && stays && row >= 0, evidence);
                    break;
                }
                if (attempt == Tries)
                {
                    NotChecked(name, "the new session opened not muted in each of " + Tries + " tries, so there was no mute to end. Last " + evidence);
                    break;
                }
                // The watcher mutes the running probe, and Windows keeps that mute for its next session.
                Press("Resume muting");
                Until(delegate { return Muted(appA) == true && Status().StartsWith("On. "); }, 3 * Second);
            }
            Press("Resume muting");
            Until(delegate { return Muted(appA) == true && Status().StartsWith("On. "); }, 3 * Second);

            Row().DoDefault();
            Until(delegate { return Muted(appA) == false && Status().StartsWith("Not set up. "); }, 3 * Second);
            // Not set up offers no Pause muting button: paused from a terminal, as --pause does.
            WatcherLink.Send(copy, WatcherRequest.Pause);
            Until(delegate { return Status().StartsWith("Paused. "); }, 3 * Second);
            // A mute left on a device that is not picked, as one from before the last sign-in is. Set once the
            // untick's unmute has settled, 2 s after it, so that only the tick can end it.
            Thread.Sleep(2500);
            bool mutedBefore = false;
            for (int attempt = 1; attempt <= Tries && !mutedBefore; attempt++)
            {
                Audio.Scan(Only(device, appA), Audio.ActionMute);
                mutedBefore = Until(delegate { return Muted(appA) == true; }, Second) >= 0;
            }
            name = "ticking a device during a pause unmutes Discord there within a second";
            if (!mutedBefore) NotChecked(name, "the probe did not read muted after " + Tries + " mutes by hand, so there was no mute for the tick to end");
            else
            {
                Row().DoDefault();
                ms = Until(delegate { return Muted(appA) == false; }, 3 * Second);
                ui = Until(delegate { return RowIs(true, "Paused"); }, 3 * Second);
                Check(name, ms >= 0 && ms < Second && ui >= 0 && Saved().Contains("device = " + device),
                    "muted by hand before the tick; not muted " + ms + " ms after the tick; window after " + ui + " ms: " + Status() + "\n" + Describe(Row()) + "\nsettings.txt: " + Saved() + "\nlog: " + LastLogged("Unmuted " + appA));
            }
            if (!Saved().Contains("device = " + device))
            {
                Row().DoDefault();
                Until(delegate { return RowIs(true, "Paused"); }, 3 * Second);
            }
            Press("Resume muting");
            Until(delegate { return Muted(appA) == true && Status().StartsWith("On. "); }, 3 * Second);

            // The watcher has kept the probe muted on the device, so it ends that mute once the device is let go,
            // on the event of the session opening and so well before the 5 s safety scan. Only the pass of that
            // event counts, not a follow-up: a follow-up of the untick's own pass would reach the session too.
            name = "unticked while the probe is closed, its next session on that device opens muted and the watcher unmutes it as it opens";
            for (int attempt = 1; attempt <= Tries; attempt++)
            {
                End(probe);
                int changes = Logged("  Settings changed\\. ");
                Row().DoDefault();
                ui = Until(delegate { return Status().StartsWith("Not set up. ") && !Saved().Contains("device = " + device); }, 3 * Second);
                // 1.5 s after the watcher read the untick, past the follow-ups of that pass at 250 and 1250 ms.
                Until(delegate { return Logged("  Settings changed\\. ") > changes; }, 3 * Second);
                string changed = LastLogged("  Settings changed\\. ");
                DateTime read;
                if (!DateTime.TryParseExact(changed.Length >= 23 ? changed.Substring(0, 23) : "", "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out read)) read = DateTime.Now;
                int rest = 1500 - (int)(DateTime.Now - read).TotalMilliseconds;
                if (rest > 0) Thread.Sleep(rest);
                probe = Start(Path.Combine(folder, appA + ".exe"), "");
                opened = null;
                Until(delegate { return (opened = Muted(appA)) != null; }, 5 * Second);
                ms = Until(delegate { return Muted(appA) == false; }, 7 * Second);
                Thread.Sleep(Second);
                bool stays = Muted(appA) == false;
                unmute = SessionEventUnmute(probe, true);
                evidence = "try " + attempt + ": unpicked after " + ui + " ms; the driver's first read: " + Opened(opened) + "; read not muted " + ms + " ms later, and still a second after: " + stays
                    + "\nlog: " + (unmute ?? "no unmute of pid " + probe.Id + " on a session event");
                if (unmute != null || opened == true)
                {
                    Check(name, unmute != null && ui >= 0 && ms >= 0 && ms < 3 * Second && stays, evidence);
                    break;
                }
                if (attempt == Tries)
                {
                    NotChecked(name, "the new session opened not muted in each of " + Tries + " tries, so there was no mute to end. Last " + evidence);
                    break;
                }
                // Picked again, the watcher mutes the running probe, and Windows keeps that mute for its next session.
                Row().DoDefault();
                Until(delegate { return Muted(appA) == true && Status().StartsWith("On. ") && RowIs(true, "Muted"); }, 3 * Second);
            }
            Row().DoDefault();
            Until(delegate { return Muted(appA) == true && Status().StartsWith("On. ") && RowIs(true, "Muted"); }, 3 * Second);

            Section("Add app and Remove app");
            Process second = Start(Path.Combine(folder, appB + ".exe"), "");
            Until(delegate { return Muted(appB) == false; }, 5 * Second);
            Press("Add app");
            Acc box = null;
            Until(delegate { return (box = window.All().Find(delegate(Acc a) { return Native.ClassOf(a.Hwnd).Contains("EDIT") && Win.IsWindowVisible(a.Hwnd); })) != null; }, 3 * Second);
            if (box == null) throw new InvalidOperationException("Add app opened no text box.");
            Native.SetText(box.Hwnd, appB + ".exe");
            window.KeyTo(box, 0x0D);
            ms = Until(delegate { return Muted(appB) == true; }, 3 * Second);
            ui = Until(delegate { return Has(AccRole.PushButton, "Remove " + appB); }, 3 * Second);
            Check("Add app: a name typed into the box and Enter, and the new app is muted within a second",
                ms >= 0 && ms < Second && ui >= 0 && Saved().Contains("app = " + appB),
                "typed \"" + appB + ".exe\"; second probe muted " + ms + " ms after Enter; the window has a \"Remove " + appB + "\" button after " + ui + " ms\nsettings.txt: " + Saved());
            Press("Remove " + appB);
            ms = Until(delegate { return Muted(appB) == false; }, 3 * Second);
            ui = Until(delegate { return !Has(AccRole.PushButton, "Remove " + appB); }, 3 * Second);
            Check("Remove app unmutes it once and takes it out of settings.txt",
                ms >= 0 && ms < Second && ui >= 0 && !Saved().Contains(appB) && Muted(appA) == true,
                "second probe unmuted " + ms + " ms after the click; first probe still muted: " + Muted(appA) + "\nsettings.txt: " + Saved());
            End(second);

            Section("Untick while settings.txt is missing");
            const string elsewhere = "DsmLive Other Headset (Nowhere)";
            File.WriteAllText(copy.SettingsPath, "device = " + device + "\ndevice = " + elsewhere + "\napp = " + appA + "\n");
            Until(delegate { return Status().Contains(elsewhere + " is not connected."); }, 3 * Second);
            File.Delete(copy.SettingsPath);
            ui = Until(delegate { return Status().StartsWith("Not working. The settings file cannot be used.") && RowIs(true, "Muted"); }, 3 * Second);
            Row().DoDefault();
            ms = Until(delegate { return Muted(appA) == false; }, 3 * Second);
            int saved = Until(delegate { return File.Exists(copy.SettingsPath) && Saved() == "device = " + elsewhere + " / app = " + appA; }, 3 * Second);
            Check("unticking a row while settings.txt is missing unmutes the probe and leaves every other pick as the window showed it",
                ui >= 0 && ms >= 0 && ms < Second && saved >= 0 && Until(delegate { return RowIs(false, "Not muted"); }, 3 * Second) >= 0,
                "window said the file cannot be used after " + ui + " ms; probe unmuted " + ms + " ms after the click\nsettings.txt: " + (File.Exists(copy.SettingsPath) ? Saved() : "(none)") + "\n" + Status() + "\n" + Describe(Row()));
            WriteSettings(device, appA);
            Until(delegate { return Status().StartsWith("On. ") && RowIs(true, "Muted"); }, 3 * Second);

            Section("A pick that does not go through cleanly");
            string was = Status();
            WriteSettings("*", appA);
            Until(delegate { return Status() != was; }, 3 * Second);
            Row().DoDefault();
            ui = Until(delegate { return Says(" is still picked. It is covered by the pattern * in settings.txt."); }, 3 * Second);
            Check("unticking a device that a saved pattern still covers leaves it ticked and names the pattern",
                ui >= 0 && RowIs(true, "Muted") && Muted(appA) == true && Saved().Contains("device = *"), Status() + "\n" + Describe(Row()) + "\nsettings.txt: " + Saved());
            WriteSettings(device, appA);
            ui = Until(delegate { return Status().StartsWith("On. "); }, 3 * Second);
            Check("once the pattern is gone from settings.txt, so is the notice", ui >= 0, "after " + ui + " ms: " + Status());

            Process holder = HoldPass(testsExe, 18000);
            Row().DoDefault();
            ui = Until(delegate { return Says(" is unpicked. Discord Stream Mute was busy"); }, 20 * Second);
            Check("an unpick that finds the watcher busy for 15 s still unmutes, and says the watcher may mute once more",
                ui > 14 * Second && ui < 19 * Second && Muted(appA) == false && RowIs(false, "Not muted"), "after " + ui + " ms: " + Status() + "\n" + Describe(Row()));
            End(holder);
            // As --add-device does, outside the window.
            WriteSettings(device, appA);
            ms = Until(delegate { return Muted(appA) == true; }, 3 * Second);
            ui = Until(delegate { return Status().StartsWith("On. ") && RowIs(true, "Muted"); }, 3 * Second);
            Check("picking it again outside the window clears the notice and mutes", ms >= 0 && ui >= 0, "probe muted after " + ms + " ms; window after " + ui + " ms: " + Status());

            Section("A watcher whose passes fail (the test build's watcher, forced)");
            int real = WatcherLink.ProcessId(copy);
            WatcherLink.Send(copy, WatcherRequest.Quit);
            ui = Until(delegate { return Status().StartsWith("Not working. Discord Stream Mute is not running."); }, 4 * Second);
            Check("a watcher that was told to quit shows as Not working, not running", ui >= 0 && Gone(real), "after " + ui + " ms: " + Status());
            Start(testsExe, "watch");
            ui = Until(delegate { return Watcher() == WatcherStatus.Muting && Status().StartsWith("On. "); }, 8 * Second);
            string flag = Path.Combine(folder, "fail-passes");
            File.WriteAllText(flag, "");
            ms = Until(delegate { return Watcher() == WatcherStatus.Failing; }, 25 * Second);
            ui = Until(delegate { return Status().StartsWith("Not working. The Windows audio service is not responding.") && Has(AccRole.PushButton, "Try again"); }, 3 * Second);
            tray = Until(delegate { return Logged("Tray icon shown \\(not working\\)") > 0; }, 3 * Second);
            Check("passes that fail for about ten seconds turn the window to Not working with Try again, and the tray icon is up per the log",
                ms >= 0 && ui >= 0 && ui < 2 * Second && tray >= 0,
                "failing after " + ms + " ms; window " + ui + " ms later: " + Status() + "\nlog: " + LastLogged("Not working|Tray icon shown"));
            File.Delete(flag);
            int asked = Logged("Pass \\[asked\\]");
            Press("Try again");
            ms = Until(delegate { return Watcher() == WatcherStatus.Muting; }, 3 * Second);
            ui = Until(delegate { return Status().StartsWith("On. "); }, 3 * Second);
            Check("Try again runs a pass at once, and the window is On again",
                ms >= 0 && ms < Second && ui >= 0 && Logged("Pass \\[asked\\]") == asked + 1 && Logged("Tray icon removed") > 1,
                "muting " + ms + " ms after the click; window after " + ui + " ms: " + Status() + "\nlog: " + LastLogged("Pass \\[asked\\]|Muting works again"));

            Section("Kill the watcher, then Start muting");
            int killed = WatcherLink.ProcessId(copy);
            using (Process victim = Process.GetProcessById(killed)) victim.Kill();
            ui = Until(delegate { return Status().StartsWith("Not working. Discord Stream Mute is not running.") && Has(AccRole.PushButton, "Start muting"); }, 5 * Second);
            Check("a killed watcher shows as Not working within 2 s", ui >= 0 && ui < 2 * Second, "after " + ui + " ms: " + Status());
            Audio.Scan(Only(device, appA), Audio.ActionUnmute);
            bool unmuted = Muted(appA) == false;
            // A watcher that starts with no settings.txt starts one with nothing picked.
            File.Delete(copy.SettingsPath);
            Thread.Sleep(1500);
            Press("Start muting");
            ms = Until(delegate { return Muted(appA) == true; }, 8 * Second);
            ui = Until(delegate { return Status().StartsWith("On. ") && RowIs(true, "Muted"); }, 4 * Second);
            int fresh = WatcherLink.ProcessId(copy);
            Check("Start muting with settings.txt deleted starts the copy's own watcher on what the window shows, which mutes the probe again",
                unmuted && ms >= 0 && ui >= 0 && fresh != 0 && fresh != killed && string.Equals(PathOf(fresh), copy.ExePath, StringComparison.OrdinalIgnoreCase) && Saved() == "device = " + device + " / app = " + appA,
                "the probe was unmuted by hand first; muted " + ms + " ms after the click by pid " + fresh + " (" + Path.GetFileName(PathOf(fresh) ?? "?") + " --watch); " + Status() + "\nsettings.txt: " + (File.Exists(copy.SettingsPath) ? Saved() : "(none)"));

            Section("Suspend the watcher, then Try again");
            int hung = fresh;
            Native.Suspend(hung);
            ui = Until(delegate { return Status().StartsWith("Not working. Discord Stream Mute is not responding.") && Has(AccRole.PushButton, "Try again"); }, 8 * Second);
            Check("a watcher that is running and does not answer shows as not responding", ui >= 0, "after " + ui + " ms: " + Status());
            Press("Try again");
            ui = Until(delegate { return Status().StartsWith("On. ") && Gone(hung); }, 12 * Second);
            fresh = WatcherLink.ProcessId(copy);
            Check("Try again ends the hung watcher and starts a new one",
                ui >= 0 && fresh != 0 && fresh != hung && Watcher() == WatcherStatus.Muting && Muted(appA) == true,
                "after " + ui + " ms: old pid " + hung + " gone, new pid " + fresh + "; " + Status());

            Section("Close the window");
            windowProcess.Refresh();
            Console.WriteLine("The window's process, open for " + (int)(DateTime.Now - windowProcess.StartTime).TotalSeconds + " s: working set "
                + (windowProcess.WorkingSet64 / 1048576.0).ToString("0.0") + " MB, private " + (windowProcess.PrivateMemorySize64 / 1048576.0).ToString("0.0") + " MB");
            Win.PostMessage(window.Hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
            bool exited = windowProcess.WaitForExit(5 * Second);
            List<Processes.Copy> left = Processes.Of(copy.ExePath);
            Check("closing the window ends its process and leaves only the watcher, still muting",
                exited && left.Count == 1 && left[0].Watcher && left[0].Pid == fresh && Watcher() == WatcherStatus.Muting && Muted(appA) == true,
                "window process exited: " + exited + "; processes of the copy's exe: " + left.Count + " (pid " + (left.Count > 0 ? left[0].Pid.ToString() : "none") + ", --watch); watcher " + Watcher());

            bool stopped = Setup.StopWatcher(copy) == StopResult.Stopped;
            ms = Until(delegate { return Gone(fresh); }, 4 * Second);
            Check("asked to quit, the watcher ends and logs it", stopped && ms >= 0 && Logged("Watcher stopped\\.") > 0, "gone after " + ms + " ms; log: " + LastLogged("Watcher stopped"));
        }

        private void Section(string title)
        {
            guard.Section = title;
            Console.WriteLine();
            Console.WriteLine("== " + title + " ==");
        }

        // Milliseconds until the condition held, or -1. A control that is
        // rebuilt halfway through a read counts as "not yet".
        private static int Until(Func<bool> condition, int timeoutMs)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (true)
            {
                if (running != null && running.Tripped) throw new InvalidOperationException("Stopped: the window came to the front. The guard ended it.");
                try
                {
                    if (condition()) return (int)clock.ElapsedMilliseconds;
                }
                catch (COMException) { }
                catch (InvalidOperationException) { }
                catch (NullReferenceException) { }
                if (clock.ElapsedMilliseconds >= timeoutMs) return -1;
                Thread.Sleep(20);
            }
        }

        // The status panel is the form's own child. Group headers are static text too, deeper down.
        private string Status()
        {
            foreach (Acc a in window.All())
            {
                if (a.Role == AccRole.StaticText && Native.GetParent(a.Hwnd) == window.Hwnd) return a.Name;
            }
            return "";
        }

        private Acc Row()
        {
            return window.Rows().Find(delegate(Acc r) { return r.Name == device || r.Name.StartsWith(device + ", ", StringComparison.Ordinal); });
        }

        // state is the text after the device's name.
        private bool RowIs(bool ticked, string state)
        {
            Acc row = Row();
            return row != null && row.Checked == ticked && row.Name == device + ", " + state;
        }

        private static string Describe(Acc acc)
        {
            return acc == null ? "(no such row)" : acc.Describe();
        }

        private bool Has(int role, string nameStart)
        {
            return window.All().Exists(delegate(Acc a) { return a.Role == role && a.Name.StartsWith(nameStart, StringComparison.Ordinal) && Win.IsWindowVisible(a.Hwnd); });
        }

        private void Press(string button)
        {
            Acc found = null;
            Until(delegate { found = window.Find(AccRole.PushButton, button); return true; }, 3 * Second);
            if (found == null) throw new InvalidOperationException("The window has no \"" + button + "\" button. Status: " + Status());
            found.DoDefault();
        }

        private static Settings Only(string devicePattern, string app)
        {
            Settings settings = new Settings();
            settings.Devices.Add(devicePattern);
            settings.Apps.Add(app);
            return settings;
        }

        // What Windows says about the app's audio sessions: null when it has none.
        private static bool? Muted(string app)
        {
            bool? muted = null;
            foreach (SessionInfo s in Audio.Scan(Only("*", app), Audio.ActionReport))
            {
                if (!s.TargetApp) continue;
                if (!s.Muted) return false;
                muted = true;
            }
            return muted;
        }

        private static string DeviceOf(string app)
        {
            foreach (SessionInfo s in Audio.Scan(Only("*", app), Audio.ActionReport))
            {
                if (s.TargetApp) return s.Device;
            }
            return null;
        }

        private WatcherStatus Watcher()
        {
            return WatcherLink.Send(copy, WatcherRequest.Query);
        }

        // A Check this status about the probe's device. The window names it
        // in full only when another row shares its short name, such as a
        // second "Headphones", so either form is the device.
        private bool Says(string rest)
        {
            string name, adapter;
            DeviceSnapshot.SplitName(device, out name, out adapter);
            string status = Status();
            return status.StartsWith("Check this. " + device + rest) || status.StartsWith("Check this. " + name + rest);
        }

        private void WriteSettings(string devicePattern, string app)
        {
            File.WriteAllText(copy.SettingsPath, "device = " + devicePattern + "\napp = " + app + "\n");
        }

        private string Saved()
        {
            List<string> lines = new List<string>();
            foreach (string line in File.ReadAllLines(copy.SettingsPath))
            {
                if (line.Length > 0 && line[0] != '#') lines.Add(line);
            }
            return string.Join(" / ", lines.ToArray());
        }

        private string[] LogLines()
        {
            if (!File.Exists(copy.LogPath)) return new string[0];
            using (FileStream stream = new FileStream(copy.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader reader = new StreamReader(stream))
            {
                return reader.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            }
        }

        private int Logged(string pattern)
        {
            int count = 0;
            foreach (string line in LogLines())
            {
                if (Regex.IsMatch(line, pattern)) count++;
            }
            return count;
        }

        private string LastLogged(string pattern)
        {
            string last = "(nothing)";
            foreach (string line in LogLines())
            {
                if (Regex.IsMatch(line, pattern)) last = line;
            }
            return last;
        }

        private Process Start(string file, string arguments, bool readOutput = false)
        {
            ProcessStartInfo info = new ProcessStartInfo(file, arguments);
            info.WorkingDirectory = folder;
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = readOutput;
            Process process = Process.Start(info);
            started.Add(process);
            guard.Add(process.Id);
            return process;
        }

        // A stuck watcher: hold-pass, holding the copy's pass lock before this returns.
        private Process HoldPass(string testsExe, int ms)
        {
            Process holder = Start(testsExe, "hold-pass " + ms, true);
            string said = holder.StandardOutput.ReadLine();
            if (said != "holding") throw new InvalidOperationException("hold-pass did not take the pass lock: " + (said ?? "it printed nothing"));
            return holder;
        }

        private static void End(Process process)
        {
            try
            {
                if (!process.HasExited) process.Kill();
                process.WaitForExit(3 * Second);
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        private static bool Gone(int pid)
        {
            try
            {
                using (Process process = Process.GetProcessById(pid)) return process.HasExited;
            }
            catch (ArgumentException) { return true; }
        }

        internal static string PathOf(int pid)
        {
            try
            {
                using (Process process = Process.GetProcessById(pid)) return process.MainModule.FileName;
            }
            catch (Exception) { return null; }
        }

        // Every process whose exe is in the scratch folder.
        private List<string> LeftRunning()
        {
            List<string> left = new List<string>();
            foreach (Process process in Process.GetProcesses())
            {
                string path = PathOf(process.Id);
                if (path != null && path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)) left.Add(Path.GetFileName(path) + " pid " + process.Id);
                process.Dispose();
            }
            return left;
        }

        private void Stop()
        {
            guard.Stop();
            try { Setup.StopWatcher(copy); } catch (Exception) { }
            if (windowProcess != null) End(windowProcess);
            foreach (Process process in started) End(process);
            foreach (Process process in Process.GetProcesses())
            {
                string path = PathOf(process.Id);
                if (path != null && path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)) End(process);
                process.Dispose();
            }
        }

        // Starts the copy's window the only way that never shows it: minimized
        // and not activated by its startup information, which Windows applies
        // to the first window the process shows. While it is minimized it
        // loses its taskbar button, turns fully transparent, and is marked
        // never to be activated. Only then is it restored, still not
        // activated, to the bottom of the window order beyond the last
        // monitor. There it is a normal visible window to itself: it reads the
        // world once a second, which a minimized window does not.
        //
        // The no-activate mark matters. Whenever the window in front closes or
        // minimizes, Windows hands the foreground to the next window in line,
        // unless that window carries the mark, and a freshly restored window
        // is near the front of the line. The first run of this driver, made
        // without the mark, ended with this window as the foreground window.
        private static Process Launch(string exe, out LiveWindow window)
        {
            Native.STARTUPINFO startup = new Native.STARTUPINFO();
            startup.cb = Marshal.SizeOf(typeof(Native.STARTUPINFO));
            startup.dwFlags = 1;        // STARTF_USESHOWWINDOW
            startup.wShowWindow = 7;    // SW_SHOWMINNOACTIVE
            Native.PROCESS_INFORMATION started;
            if (!Native.CreateProcess(exe, new StringBuilder("\"" + exe + "\" --window"), IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, Path.GetDirectoryName(exe), ref startup, out started))
                throw new System.ComponentModel.Win32Exception();
            Native.CloseHandle(started.hThread);
            Native.CloseHandle(started.hProcess);
            Process process = Process.GetProcessById(started.dwProcessId);
            try
            {
                IntPtr hwnd = IntPtr.Zero;
                if (Until(delegate { return (hwnd = Native.WindowTitled(process.Id, App.Title)) != IntPtr.Zero; }, 10 * Second) < 0)
                    throw new TimeoutException("The window never showed.");
                if (!Native.IsIconic(hwnd)) throw new InvalidOperationException("The window did not start minimized. Stopped it before anything else.");

                Native.ITaskbarList taskbar = (Native.ITaskbarList)new Native.TaskbarList();
                taskbar.HrInit();
                taskbar.DeleteTab(hwnd);

                // Without WS_EX_APPWINDOW a no-activate window is in neither the taskbar nor Alt+Tab.
                long style = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
                Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr((style | Native.WS_EX_LAYERED | Native.WS_EX_NOACTIVATE) & ~Native.WS_EX_APPWINDOW));
                // 2 = LWA_ALPHA
                if (!Native.SetLayeredWindowAttributes(hwnd, 0, 0, 2) || !Native.NeverActivated(hwnd))
                    throw new InvalidOperationException("The window could not be made transparent and no-activate, so it was not restored.");

                Native.ShowWindowAsync(hwnd, 4);    // SW_SHOWNOACTIVATE
                if (Until(delegate { return !Native.IsIconic(hwnd); }, 3 * Second) < 0) throw new TimeoutException("The window did not restore.");
                // 1 = HWND_BOTTOM, 0x11 = SWP_NOSIZE | SWP_NOACTIVATE
                if (!Native.SetWindowPos(hwnd, new IntPtr(1), Guard.ScreensRight() + 200, 0, 0, 0, 0x11)) throw new InvalidOperationException("The window could not be moved off the screens.");
                window = new LiveWindow(hwnd);
                return process;
            }
            catch
            {
                End(process);
                throw;
            }
        }

        // The window as MSAA shows it from another process: every child control's OBJID_CLIENT.
        internal sealed class LiveWindow
        {
            public readonly IntPtr Hwnd;

            public LiveWindow(IntPtr hwnd)
            {
                Hwnd = hwnd;
            }

            public List<Acc> All()
            {
                List<Acc> list = new List<Acc>();
                Win.EnumChildWindows(Hwnd, delegate(IntPtr child, IntPtr unused)
                {
                    Acc acc = Win.AccFromWindow(child);
                    if (acc != null) list.Add(acc);
                    return true;
                }, IntPtr.Zero);
                return list;
            }

            public List<Acc> Rows()
            {
                return All().FindAll(delegate(Acc a) { return a.Role == AccRole.CheckButton && a.Name != "Start with Windows" && Win.IsWindowVisible(a.Hwnd); });
            }

            public Acc Find(int role, string nameStart)
            {
                foreach (Acc a in All())
                {
                    if (a.Role == role && a.Name.StartsWith(nameStart, StringComparison.Ordinal) && Win.IsWindowVisible(a.Hwnd)) return a;
                }
                throw new InvalidOperationException("No " + role + " named " + nameStart);
            }

            // Posts a key press to one control's window, without giving it focus.
            public void KeyTo(Acc control, int vk)
            {
                uint scan = Win.MapVirtualKey((uint)vk, 0);
                Win.PostMessage(control.Hwnd, 0x0100, (IntPtr)vk, (IntPtr)(1 | (scan << 16)));
                Win.PostMessage(control.Hwnd, 0x0101, (IntPtr)vk, (IntPtr)(1 | (scan << 16) | (3u << 30)));
            }
        }

        // Samples the desktop every 10 ms from the moment the window is placed.
        internal sealed class Guard
        {
            public volatile string Section = "";
            public volatile bool Tripped;
            private readonly HashSet<int> pids = new HashSet<int>();
            private readonly List<string> offenses = new List<string>();
            private readonly object gate = new object();
            private Thread thread;
            private volatile bool stop;
            private readonly Stopwatch clock = new Stopwatch();
            private IntPtr main;
            private int mainPid;
            private Instance copy;
            private int samples, foregroundChanges;

            public void Add(int pid)
            {
                lock (gate) pids.Add(pid);
            }

            // Called once the window is beyond the last monitor.
            public void Watch(IntPtr mainWindow, int pid, Instance instance)
            {
                main = mainWindow;
                mainPid = pid;
                copy = instance;
                Add(pid);
                clock.Start();
                thread = new Thread(Loop);
                thread.IsBackground = true;
                thread.Start();
            }

            public void Stop()
            {
                stop = true;
                if (thread != null) thread.Join(2 * Second);
            }

            public static int ScreensRight()
            {
                // 76 = SM_XVIRTUALSCREEN, 78 = SM_CXVIRTUALSCREEN
                return Native.GetSystemMetrics(76) + Native.GetSystemMetrics(78);
            }

            public static bool OnScreen(Native.RECT r)
            {
                int left = Native.GetSystemMetrics(76), top = Native.GetSystemMetrics(77);
                int right = left + Native.GetSystemMetrics(78), bottom = top + Native.GetSystemMetrics(79);
                return r.Right > left && r.Left < right && r.Bottom > top && r.Top < bottom && r.Right > r.Left && r.Bottom > r.Top;
            }

            private void Loop()
            {
                IntPtr lastForeground = Native.GetForegroundWindow();
                while (!stop)
                {
                    // A watcher the window started is found through the copy's control window.
                    int watcher = WatcherLink.ProcessId(copy);
                    if (watcher != 0) Add(watcher);
                    HashSet<int> ours;
                    lock (gate) ours = new HashSet<int>(pids);

                    IntPtr foreground = Native.GetForegroundWindow();
                    if (foreground != lastForeground) foregroundChanges++;
                    lastForeground = foreground;
                    if (foreground != IntPtr.Zero && ours.Contains(Native.PidOf(foreground)))
                    {
                        // Ending the window in front makes Windows activate the one that was in front before it.
                        string what = Native.Describe(foreground);
                        try
                        {
                            using (Process window = Process.GetProcessById(mainPid)) window.Kill();
                        }
                        catch (Exception) { }
                        Tripped = true;
                        Offense("a window of the copy was the foreground window: " + what + ". Ended it at once.");
                    }

                    if (Native.IsWindow(main) && !Native.NeverActivated(main)) Offense("the window lost its no-activate mark");
                    foreach (IntPtr hwnd in Native.VisibleTopWindows())
                    {
                        if (!ours.Contains(Native.PidOf(hwnd))) continue;
                        Native.RECT rect;
                        Native.GetWindowRect(hwnd, out rect);
                        if (OnScreen(rect)) Offense("a window of the copy was on a screen: " + Native.Describe(hwnd) + " at " + rect.Left + "," + rect.Top);
                    }
                    samples++;
                    Thread.Sleep(10);
                }
            }

            private void Offense(string what)
            {
                lock (gate)
                {
                    if (!offenses.Exists(delegate(string seen) { return seen.StartsWith(what, StringComparison.Ordinal); }))
                        offenses.Add(what + " (first at " + clock.ElapsedMilliseconds + " ms, during \"" + Section + "\")");
                }
            }

            public void Report(LiveDriver driver)
            {
                driver.Check("no window of the copy was ever in front or on a screen", samples > 0 && offenses.Count == 0,
                    samples + " samples over " + clock.ElapsedMilliseconds / 1000 + " s, from the moment the window was placed. The foreground window changed " + foregroundChanges + " times in that time"
                    + (offenses.Count > 0 ? ".\n" + string.Join("\n", offenses.ToArray()) : ", never to the copy."));
            }
        }

        // What the run must leave alone, read without running anything of the installed copy.
        private sealed class Outside
        {
            private readonly List<string> facts = new List<string>();
            private readonly Dictionary<string, bool> discordMuted = new Dictionary<string, bool>();
            private string discord;

            // Discord may open or close a session of its own during a run. One that was there both times must not have changed.
            public bool Same(Outside other)
            {
                foreach (KeyValuePair<string, bool> session in discordMuted)
                {
                    bool then;
                    if (other.discordMuted.TryGetValue(session.Key, out then) && then != session.Value) return false;
                }
                return string.Join("|", facts.ToArray()) == string.Join("|", other.facts.ToArray());
            }

            public static Outside Read()
            {
                Outside o = new Outside();
                Instance installed = Instance.Installed;
                List<string> pids = new List<string>();
                foreach (Processes.Copy p in Processes.Of(installed.ExePath)) pids.Add(p.Pid.ToString());
                pids.Sort();
                o.facts.Add("installed processes " + (pids.Count == 0 ? "none" : string.Join(",", pids.ToArray())));
                o.facts.Add("installed settings.txt " + Stamp(installed.SettingsPath));
                o.facts.Add("installed exe " + Stamp(installed.ExePath));

                // Mute state only: whether a session is playing changes whenever someone talks.
                List<string> discord = new List<string>();
                foreach (SessionInfo s in Audio.Scan(Only("*", "Discord"), Audio.ActionReport))
                {
                    if (!s.TargetApp) continue;
                    discord.Add(s.Device + " pid " + s.ProcessId + (s.Muted ? " muted" : " NOT muted"));
                    o.discordMuted[s.DeviceId + " " + s.ProcessId] = s.Muted;
                }
                discord.Sort(StringComparer.Ordinal);
                o.discord = "Discord sessions " + discord.Count + " [" + string.Join("; ", discord.ToArray()) + "]";

                foreach (Environment.SpecialFolder place in new[] { Environment.SpecialFolder.Startup, Environment.SpecialFolder.Programs })
                {
                    List<string> links = new List<string>();
                    foreach (string file in Directory.GetFiles(Environment.GetFolderPath(place), App.Title + "*.lnk")) links.Add(Path.GetFileName(file) + " " + Stamp(file));
                    links.Sort(StringComparer.Ordinal);
                    o.facts.Add(place + " [" + string.Join("; ", links.ToArray()) + "]");
                }
                return o;
            }

            private static string Stamp(string file)
            {
                FileInfo info = new FileInfo(file);
                return info.Exists ? info.Length + " bytes " + info.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ss") : "absent";
            }

            public override string ToString()
            {
                return string.Join(" | ", facts.ToArray()) + " | " + discord;
            }
        }

        internal static class Native
        {
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct STARTUPINFO
            {
                public int cb;
                public string lpReserved, lpDesktop, lpTitle;
                public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
                public short wShowWindow, cbReserved2;
                public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct PROCESS_INFORMATION
            {
                public IntPtr hProcess, hThread;
                public int dwProcessId, dwThreadId;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct RECT { public int Left, Top, Right, Bottom; }

            [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            public interface ITaskbarList
            {
                void HrInit();
                void AddTab(IntPtr hwnd);
                void DeleteTab(IntPtr hwnd);
                void ActivateTab(IntPtr hwnd);
                void SetActiveAlt(IntPtr hwnd);
            }

            [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
            public class TaskbarList { }

            public const int GWL_EXSTYLE = -20;
            public const long WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000, WS_EX_APPWINDOW = 0x40000;

            private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

            [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);

            public static bool NeverActivated(IntPtr hwnd)
            {
                return (GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_NOACTIVATE) != 0;
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inherit, int flags, IntPtr environment, string directory, ref STARTUPINFO startup, out PROCESS_INFORMATION started);
            [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
            [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
            [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr process);
            [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
            [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr hwnd);
            [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hwnd);
            [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
            [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr hwnd, int command);
            [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
            [DllImport("user32.dll")] public static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
            [DllImport("user32.dll")] public static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
            [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
            [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
            [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam, string lParam, uint flags, uint timeoutMs, out IntPtr result);

            public static int PidOf(IntPtr hwnd)
            {
                uint pid;
                Win.GetWindowThreadProcessId(hwnd, out pid);
                return (int)pid;
            }

            public static string TitleOf(IntPtr hwnd)
            {
                StringBuilder text = new StringBuilder(200);
                GetWindowText(hwnd, text, text.Capacity);
                return text.ToString();
            }

            public static string ClassOf(IntPtr hwnd)
            {
                StringBuilder text = new StringBuilder(200);
                GetClassName(hwnd, text, text.Capacity);
                return text.ToString();
            }

            public static string Describe(IntPtr hwnd)
            {
                return "\"" + TitleOf(hwnd) + "\" (" + ClassOf(hwnd) + ", pid " + PidOf(hwnd) + ")";
            }

            public static List<IntPtr> VisibleTopWindows()
            {
                List<IntPtr> found = new List<IntPtr>();
                EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
                {
                    if (Win.IsWindowVisible(hwnd)) found.Add(hwnd);
                    return true;
                }, IntPtr.Zero);
                return found;
            }

            public static IntPtr WindowTitled(int pid, string title)
            {
                foreach (IntPtr hwnd in VisibleTopWindows())
                {
                    if (PidOf(hwnd) == pid && TitleOf(hwnd) == title) return hwnd;
                }
                return IntPtr.Zero;
            }

            // WM_SETTEXT is one of the messages Windows carries between
            // processes with its text, so no key is pressed anywhere.
            public static void SetText(IntPtr hwnd, string text)
            {
                IntPtr result;
                // 0x000C = WM_SETTEXT, 2 = SMTO_ABORTIFHUNG
                SendMessageTimeout(hwnd, 0x000C, IntPtr.Zero, text, 2, 2000, out result);
            }

            public static void Suspend(int pid)
            {
                // 0x0800 = PROCESS_SUSPEND_RESUME
                IntPtr process = OpenProcess(0x0800, false, (uint)pid);
                if (process == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
                try { NtSuspendProcess(process); }
                finally { CloseHandle(process); }
            }
        }
    }
}
