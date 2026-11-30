using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace DiscordStreamMute.Tests
{
    // LiveWorld, the window's real world, over a scratch copy in %TEMP%: its
    // own settings.txt, locks and watcher names, a Startup and a Start menu
    // folder inside the copy, and a registry key that is never created.
    // Windows audio is only read: the settings name an app no process is
    // called. Audio.WalkHook makes Windows audio fail when a test says so.
    // Nothing here opens a window.
    internal static partial class PresenterTests
    {
        private const string FakeDevice = "DsmWorld Fake Headset (Nowhere)";
        private const string OtherDevice = "DsmWorld Other Headset (Nowhere)";

        private sealed class ScratchCopy : IDisposable
        {
            public readonly string Dir;
            public readonly Instance Instance;
            public readonly string App;
            public readonly LiveWorld World;
            public readonly RowLedger Ledger = new RowLedger();

            // Lines of settings.txt, where "app = {app}" names this copy's app. No lines, no file.
            public ScratchCopy(params string[] lines)
            {
                string tag = Guid.NewGuid().ToString("N").Substring(0, 8);
                Dir = Path.Combine(Path.GetTempPath(), "DiscordStreamMute.unit." + tag);
                Directory.CreateDirectory(Dir);
                App = "DsmWorld" + tag;
                // Not called DiscordStreamMute.exe, so no lookup by process name finds any other copy's processes.
                Instance = new Instance(Path.Combine(Dir, "DsmWorldTest.exe"), Path.Combine(Dir, "Startup"), Path.Combine(Dir, "Programs"),
                    "Software\\DiscordStreamMute.Tests\\unit." + tag + "\\StartupFolder");
                if (lines.Length > 0) Write(lines);
                World = new LiveWorld(Instance);
            }

            public void Write(params string[] lines)
            {
                List<string> text = new List<string>();
                foreach (string line in lines) text.Add(line.Replace("{app}", App));
                File.WriteAllText(Instance.SettingsPath, string.Join("\n", text.ToArray()) + "\n");
            }

            // The device and app lines of settings.txt, or "no file".
            public string Saved()
            {
                if (!File.Exists(Instance.SettingsPath)) return "no file";
                List<string> lines = new List<string>();
                foreach (string line in File.ReadAllLines(Instance.SettingsPath))
                {
                    if (line.StartsWith("device = ") || line.StartsWith("app = ")) lines.Add(line);
                }
                return string.Join(" / ", lines.ToArray());
            }

            // Read and observed by the window's ledger. No watcher runs from the copy, so by default
            // the snapshot is shown as a window beside a muting watcher shows it.
            public WindowView Show(out Snapshot s, bool asIfMuting = true)
            {
                s = World.Read();
                if (asIfMuting && s.Watcher == WatcherStatus.NotRunning) s.Watcher = WatcherStatus.Muting;
                Ledger.Observe(s, DateTime.UtcNow);
                return Presenter.Present(s, Ledger);
            }

            public void Dispose()
            {
                Audio.WalkHook = null;
                try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        // Windows audio stops answering while `failing` says so.
        private static void FailAudio(Func<bool> failing)
        {
            Audio.WalkHook = delegate
            {
                if (failing()) throw new COMException("The audio service did not answer (forced by the test).", unchecked((int)0x8889000A));
            };
        }

        // An active playback device of this PC that is not Voice chat, or null.
        private static string AnyDevice()
        {
            foreach (KeyValuePair<string, string> device in Audio.ActiveDevices())
            {
                if (!DevicePicker.IsVoiceChat(device.Value)) return device.Value;
            }
            return null;
        }

        private static bool Failed(Snapshot s)
        {
            return s.CommandProblem != null && s.CommandProblem.Kind == CommandProblemKind.Failed;
        }

        private static string Problem(Snapshot s)
        {
            return s.CommandProblem == null ? "none" : s.CommandProblem.Kind + " \"" + s.CommandProblem.Message + "\"";
        }

        private static void WorldPickWhileAudioFails()
        {
            using (ScratchCopy copy = new ScratchCopy("app = {app}"))
            {
                copy.World.Read();
                FailAudio(delegate { return true; });
                copy.World.Do(Command.Pick(FakeDevice));
                Snapshot s = copy.World.Read();
                bool saved = copy.Saved().Contains("device = " + FakeDevice);
                True(!(saved && Failed(s)), "a tick that was saved is not called failed: settings.txt " + copy.Saved() + ", problem " + Problem(s));
                True(!saved && Failed(s), "while Windows audio fails a tick is not saved, and the window says it did not go through: settings.txt " + copy.Saved() + ", problem " + Problem(s));
            }
        }

        private static void WorldRemoveAppWhileAudioFails()
        {
            using (ScratchCopy copy = new ScratchCopy("device = " + FakeDevice, "app = {app}", "app = {app}B"))
            {
                copy.World.Read();
                // From the moment the removal is saved.
                FailAudio(delegate { return !copy.Saved().Contains("app = " + copy.App + "B"); });
                copy.World.Do(Command.App(copy.App + "B", false));
                Snapshot s = copy.World.Read();
                Equal("device = " + FakeDevice + " / app = " + copy.App, copy.Saved(), "the removal is saved");
                Equal("NotUnmuted \"The audio service did not answer (forced by the test).\"", Problem(s), "a saved removal is not called failed: the unmute after the save met Windows audio failing");
                Audio.WalkHook = null;
                WindowView v = copy.Show(out s);
                Equal(copy.App + "B is removed.", v.Status.Headline, "once audio is back the window says the app is removed");
                Equal("Windows audio did not answer, so " + copy.App + "B may still be muted. If you cannot hear it once audio is back, unmute it in the volume mixer.",
                    v.Status.Sub, "and that it may still be muted");
            }
        }

        private static void WorldUnpickWhileAudioFails()
        {
            string device = AnyDevice();
            if (device == null)
            {
                Console.WriteLine("      skipped: this PC has no active playback device");
                return;
            }
            using (ScratchCopy copy = new ScratchCopy("device = " + device, "app = {app}"))
            {
                Snapshot s;
                copy.Show(out s);
                // The unpick lists the devices first, then saves, then unmutes: audio fails from the save on.
                FailAudio(delegate { return !copy.Saved().Contains("device = " + device); });
                copy.World.Do(Command.Unpick(device));
                s = copy.World.Read();
                Equal("app = " + copy.App, copy.Saved(), "the unpick is saved");
                True(!Failed(s), "a saved unpick is not called failed: " + Problem(s));
                Audio.WalkHook = null;
                WindowView v = copy.Show(out s);
                True(v.Status.Headline.EndsWith(" is unpicked."), "once audio is back the window says the device is unpicked: " + v.Status.Headline);
                Equal("Windows audio did not answer, so Discord may still be muted there. If you cannot hear it once audio is back, unmute Discord in the volume mixer.",
                    v.Status.Sub, "and that Discord may still be muted there");
            }
        }

        // The unmute after an unpick or an app's removal cannot open the copy's PassLock, as when an elevated
        // watcher holds it. The change is saved, so it is not called failed, and the reason is not Windows audio.
        private static void WorldUnmuteThatCannotOpenThePassLock()
        {
            string device = AnyDevice();
            if (device == null)
            {
                Console.WriteLine("      skipped: this PC has no active playback device");
                return;
            }
            using (ScratchCopy copy = new ScratchCopy("device = " + device, "app = {app}", "app = {app}B"))
            using (new DeniedMutex("Local\\" + DiscordStreamMute.App.Name + ".Pass" + copy.Instance.Scope))
            {
                Snapshot s;
                copy.Show(out s);
                copy.World.Do(Command.Unpick(device));
                WindowView v = copy.Show(out s);
                Equal("app = " + copy.App + " / app = " + copy.App + "B", copy.Saved(), "the unpick is saved");
                True(!Failed(s), "a saved unpick whose lock is denied is not called failed: " + Problem(s));
                True(s.CommandProblem != null && !s.CommandProblem.AudioDown, "and Windows audio is not blamed: " + Problem(s));
                True(v.Status.Headline.EndsWith(" is unpicked."), "the window says the device is unpicked: " + v.Status.Headline);
                True(v.Status.Sub.StartsWith("The unmute did not run (Access to the path ") && v.Status.Sub.EndsWith(" is denied), so Discord may still be muted there. If you cannot hear it, unmute Discord in the volume mixer."),
                    "and why the unmute did not run: " + v.Status.Sub);

                copy.Write("device = " + device, "app = {app}", "app = {app}B");
                copy.Show(out s);
                copy.World.Do(Command.App(copy.App + "B", false));
                v = copy.Show(out s);
                Equal("device = " + device + " / app = " + copy.App, copy.Saved(), "the app's removal is saved");
                True(s.CommandProblem != null && s.CommandProblem.Kind == CommandProblemKind.NotUnmuted && !s.CommandProblem.AudioDown, "its unmute did not run, and not for Windows audio: " + Problem(s));
                Equal(copy.App + "B is removed.", v.Status.Headline, "the window says the app is removed");
                True(v.Status.Sub.StartsWith("The unmute did not run (Access to the path ") && v.Status.Sub.EndsWith(" is denied), so " + copy.App + "B may still be muted. If you cannot hear it, unmute it in the volume mixer."),
                    "and why the unmute did not run: " + v.Status.Sub);
            }
        }

        // An unpick that waited 15 s for a watcher stuck in a pass says the watcher may mute once more, and
        // that is over once the device is picked again outside the window.
        private static void WorldWatcherBusyEndsWhenPickedAgain()
        {
            string device = AnyDevice();
            if (device == null)
            {
                Console.WriteLine("      skipped: this PC has no active playback device");
                return;
            }
            using (ScratchCopy copy = new ScratchCopy("device = " + device, "app = {app}"))
            using (new MutexHolder("Local\\" + DiscordStreamMute.App.Name + ".Pass" + copy.Instance.Scope))
            {
                Snapshot s;
                copy.Show(out s);
                copy.World.Do(Command.Unpick(device));
                WindowView v = copy.Show(out s);
                Equal("Discord Stream Mute was busy and may have muted Discord there once more. If you cannot hear it, unmute Discord in the volume mixer.", v.Status.Sub,
                    "an unpick that met a busy watcher says it may mute once more");
                copy.Show(out s);
                True(s.CommandProblem != null && s.CommandProblem.Kind == CommandProblemKind.WatcherBusy, "and keeps saying so while the device stays unpicked: " + Problem(s));
                // As --add-device does.
                copy.Write("device = " + device, "app = {app}");
                v = copy.Show(out s);
                True(s.CommandProblem == null, "once the device is picked again outside the window, the notice is gone: " + Problem(s) + ", " + v.Status.Headline);
            }
        }

        // An unpick whose unmute did not run says Discord may still be muted there. Once the row reads Not muted,
        // that is over. This process plays silence, and the copy's app is this process, so the row has a session.
        private static void WorldNotUnmutedEndsWhenNotMuted()
        {
            using (Silence silence = new Silence())
            {
                if (silence.Device == null)
                {
                    Console.WriteLine("      skipped: this process got no audio session to stand in for Discord");
                    return;
                }
                using (ScratchCopy copy = new ScratchCopy("device = " + silence.Device, "app = " + Silence.App))
                {
                    Snapshot s;
                    copy.Show(out s);
                    FailAudio(delegate { return !copy.Saved().Contains("device = " + silence.Device); });
                    copy.World.Do(Command.Unpick(silence.Device));
                    s = copy.World.Read();
                    True(s.CommandProblem != null && s.CommandProblem.Kind == CommandProblemKind.NotUnmuted, "the unpick's unmute did not run: " + Problem(s));
                    Audio.WalkHook = null;
                    WindowView v = copy.Show(out s);
                    DeviceSnapshot row = s.Devices.Find(delegate(DeviceSnapshot d) { return d.PickName == silence.Device; });
                    True(row != null && row.Audio == DiscordAudio.NotMuted, "the row reads Not muted: " + (row == null ? "no row" : row.Audio.ToString()));
                    True(s.CommandProblem == null, "so the notice that it may still be muted is gone: " + Problem(s) + ", " + v.Status.Headline);
                }
            }
        }

        // A refused pause whose first read after it cannot use Windows audio. Whether the watcher paused does not
        // depend on audio or settings.txt, so that read judges it too, and the notice is there once audio is back.
        private static void WorldFailedPauseSurvivesABadRead()
        {
            using (ScratchCopy copy = new ScratchCopy("device = " + FakeDevice, "app = {app}"))
            using (StandIn watcher = new StandIn(copy.Instance))
            {
                watcher.RefusePause = true;
                Snapshot s = copy.World.Read();
                copy.World.Do(Command.Of(CommandKind.Pause));
                FailAudio(delegate { return true; });
                s = copy.World.Read();
                True(s.AudioProblem != null && Failed(s), "the first read after the refused pause cannot use audio: " + Problem(s));
                Audio.WalkHook = null;
                WindowView v = copy.Show(out s);
                Equal("That change did not go through.", v.Status.Headline, "once audio is back the refused pause is shown, since the watcher is still muting");
                File.WriteAllText(copy.Instance.SettingsPath, "");
                s = copy.World.Read();
                File.WriteAllText(copy.Instance.SettingsPath, "device = " + FakeDevice + "\napp = " + copy.App + "\n");
                v = copy.Show(out s);
                Equal("That change did not go through.", v.Status.Headline, "and after a read that could not use settings.txt");
            }
        }

        // A tick while settings.txt is missing and Windows audio fails is not saved, and starts no file either:
        // a running watcher would read it and drop the picks it keeps.
        private static void WorldFailedPickStartsNoFile()
        {
            using (ScratchCopy copy = new ScratchCopy("device = " + FakeDevice, "app = {app}"))
            {
                copy.World.Read();
                File.Delete(copy.Instance.SettingsPath);
                copy.World.Read();
                FailAudio(delegate { return true; });
                copy.World.Do(Command.Pick(OtherDevice));
                Snapshot s = copy.World.Read();
                True(Failed(s), "the tick fails: " + Problem(s));
                Equal("no file", copy.Saved(), "and leaves settings.txt missing");
            }
        }

        // A notice that something may still be muted ends once it is picked or listed again outside the window.
        private static void WorldNotUnmutedEndsWhenPickedAgain()
        {
            string device = AnyDevice();
            if (device == null)
            {
                Console.WriteLine("      skipped: this PC has no active playback device");
                return;
            }
            using (ScratchCopy copy = new ScratchCopy("device = " + device, "app = {app}"))
            {
                Snapshot s;
                copy.Show(out s);
                FailAudio(delegate { return !copy.Saved().Contains("device = " + device); });
                copy.World.Do(Command.Unpick(device));
                Audio.WalkHook = null;
                WindowView v = copy.Show(out s);
                True(v.Status.Headline.EndsWith(" is unpicked."), "the unpick whose unmute could not run says so: " + v.Status.Headline);
                copy.Show(out s);
                True(s.CommandProblem != null, "and keeps saying so while the device stays unpicked");
                // As --add-device does.
                copy.Write("device = " + device, "app = {app}");
                v = copy.Show(out s);
                True(s.CommandProblem == null, "once the device is picked again outside the window, the notice is gone: " + Problem(s) + ", " + v.Status.Headline);
            }
            using (ScratchCopy copy = new ScratchCopy("device = " + FakeDevice, "app = {app}", "app = {app}B"))
            {
                copy.World.Read();
                FailAudio(delegate { return !copy.Saved().Contains("app = " + copy.App + "B"); });
                copy.World.Do(Command.App(copy.App + "B", false));
                Audio.WalkHook = null;
                Snapshot s;
                WindowView v = copy.Show(out s);
                Equal(copy.App + "B is removed.", v.Status.Headline, "the removal whose unmute could not run says so");
                copy.Write("device = " + FakeDevice, "app = {app}", "app = {app}B");
                v = copy.Show(out s);
                True(s.CommandProblem == null, "once the app is listed again outside the window, the notice is gone: " + Problem(s) + ", " + v.Status.Headline);
            }
        }

        // One read that cannot use Windows audio or settings.txt neither keeps nor ends a failed tick's notice.
        private static void WorldFailedPickSurvivesABadRead()
        {
            using (ScratchCopy copy = new ScratchCopy("device = " + FakeDevice, "app = {app}"))
            {
                copy.World.Read();
                File.SetAttributes(copy.Instance.SettingsPath, FileAttributes.ReadOnly);
                try
                {
                    copy.World.Do(Command.Pick(OtherDevice));
                    Snapshot s = copy.World.Read();
                    True(Failed(s), "a tick that cannot be saved fails: " + Problem(s));
                    FailAudio(delegate { return true; });
                    s = copy.World.Read();
                    True(s.AudioProblem != null && Failed(s), "a read while Windows audio fails keeps the notice: " + Problem(s));
                    Audio.WalkHook = null;
                    WindowView v = copy.Show(out s);
                    Equal("That change did not go through.", v.Status.Headline, "once audio is back the notice is still shown, since the file is still read-only");
                    using (new FileStream(copy.Instance.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        s = copy.World.Read();
                        True(s.SettingsProblem != null && Failed(s), "a read that cannot open settings.txt keeps it too: " + Problem(s));
                    }
                    v = copy.Show(out s);
                    Equal("That change did not go through.", v.Status.Headline, "and so does the next read that can");
                    File.SetAttributes(copy.Instance.SettingsPath, FileAttributes.Normal);
                    copy.Write("device = " + FakeDevice, "device = " + OtherDevice, "app = {app}");
                    v = copy.Show(out s);
                    True(s.CommandProblem == null, "once the device is picked some other way, the notice is gone: " + Problem(s));
                }
                finally { File.SetAttributes(copy.Instance.SettingsPath, FileAttributes.Normal); }
            }
        }

        private static void WorldFailedPickOutlivesItsCause()
        {
            using (ScratchCopy copy = new ScratchCopy("device = " + FakeDevice, "app = {app}"))
            {
                copy.World.Read();
                File.WriteAllText(copy.Instance.SettingsPath, "");
                copy.World.Read();
                copy.World.Do(Command.Pick(OtherDevice));
                Snapshot s = copy.World.Read();
                True(Failed(s) && s.SettingsProblem != null, "a tick while settings.txt is empty fails: " + Problem(s));
                s = copy.World.Read();
                True(Failed(s), "and says so while the file stays empty");
                copy.Write("device = " + FakeDevice, "app = {app}");
                WindowView v = copy.Show(out s);
                True(s.CommandProblem == null, "once the file is fixed the failure is no longer shown: " + Problem(s));
                Equal("On", v.Status.Eyebrow, "the status is the watcher's again");
            }
        }

        private static void WorldFailedPauseOutlivesItsCause()
        {
            using (ScratchCopy copy = new ScratchCopy("device = " + FakeDevice, "app = {app}"))
            using (StandIn watcher = new StandIn(copy.Instance))
            {
                watcher.RefusePause = true;
                Snapshot s = copy.World.Read();
                Equal(WatcherStatus.Muting, s.Watcher, "the stand-in watcher answers");
                copy.World.Do(Command.Of(CommandKind.Pause));
                s = copy.World.Read();
                True(Failed(s), "a pause Windows refused fails: " + Problem(s));
                s = copy.World.Read();
                True(Failed(s), "and says so while the watcher keeps muting");
                // Paused from a terminal: --pause.
                watcher.Mode = WatcherMode.Paused;
                WindowView v = copy.Show(out s);
                True(s.CommandProblem == null, "once the watcher is paused some other way the failure is no longer shown: " + Problem(s));
                Equal("Paused. Discord is not muted anywhere.", v.Status.Headline, "the window says Paused");
            }
        }

        private static void WorldWildcardWhileAudioFailsAtOpen()
        {
            string device = AnyDevice();
            if (device == null)
            {
                Console.WriteLine("      skipped: this PC has no active playback device");
                return;
            }
            string pattern = device.Substring(0, device.Length - 1) + "*";
            using (ScratchCopy copy = new ScratchCopy("device = " + pattern, "app = {app}"))
            {
                bool failing = true;
                FailAudio(delegate { return failing; });
                Snapshot s;
                copy.Show(out s);
                True(s.AudioProblem != null, "the first read fails");
                failing = false;
                WindowView v = copy.Show(out s);
                List<string> away = new List<string>();
                foreach (RowView row in v.AllRows)
                {
                    if (row.Checked && row.State == RowState.NotConnected) away.Add(row.Name);
                }
                Equal("", string.Join(", ", away.ToArray()), "no ticked row is left Not connected once audio answers, for the pattern " + pattern);
                Equal("Nothing needs your attention.", v.Status.Sub, "the status counts no device as away");
            }
        }

        private static void WorldWatcherThatCannotBeEnded()
        {
            using (ScratchCopy copy = new ScratchCopy("device = " + FakeDevice, "app = {app}"))
            using (MutexHolder holder = new MutexHolder(copy.Instance.WatcherMutex))
            {
                Snapshot s = copy.World.Read();
                Equal(WatcherStatus.NotResponding, s.Watcher, "a watcher that holds its mutex and never answers is not responding");
                copy.World.Do(Command.Of(CommandKind.RestartWatcher));
                WindowView v = copy.Show(out s, false);
                Equal(WatcherStatus.NotResponding, s.Watcher, "Try again could not end it");
                Status(v, "Not working", "Discord Stream Mute is not responding.",
                    "It could not be ended. It may have been started as administrator: run --stop from an administrator terminal, or sign out and in again.",
                    null, null, "Open log");
                // Open log runs the same way, but opens the log on screen.
                foreach (Command other in new Command[] { Command.Of(CommandKind.ScanNow), Command.Pick(OtherDevice), Command.Unpick(OtherDevice) })
                {
                    copy.World.Do(other);
                    v = copy.Show(out s, false);
                    Equal("It could not be ended. It may have been started as administrator: run --stop from an administrator terminal, or sign out and in again.", v.Status.Sub,
                        "after " + other + " the window still says Try again could not end it, and offers no Try again");
                }
                holder.Dispose();
                v = copy.Show(out s, false);
                Equal("Discord Stream Mute is not running.", v.Status.Headline, "once it is gone the window says so, and the notice with it");
                True(s.CommandProblem == null, "no notice is left: " + Problem(s));
            }
        }

        private static void WorldDeletedSettings()
        {
            using (ScratchCopy copy = new ScratchCopy("device = " + FakeDevice, "app = {app}"))
            {
                Snapshot s = copy.World.Read();
                File.Delete(copy.Instance.SettingsPath);
                s = copy.World.Read();
                Equal("no file", copy.Saved(), "reading never writes settings.txt");
                Equal("settings.txt does not exist. Put it back, or tick or untick a device or change the apps here, and a new one starts with what this window shows.", s.SettingsProblem, "a deleted file is reported");
                Equal(FakeDevice, string.Join(" | ", s.SavedDevices.ToArray()), "the rows keep the picks the window last read, as the watcher keeps them");
                WindowView v = copy.Show(out s);
                Equal("The settings file cannot be used.", v.Status.Headline, "the window never says Nothing is muted for a deleted file");

                copy.World.Do(Command.Pick(OtherDevice));
                s = copy.World.Read();
                Equal("device = " + FakeDevice + " / device = " + OtherDevice + " / app = " + copy.App, copy.Saved(), "a tick starts a new file from what the window shows, so no other row changes");
                True(s.SettingsProblem == null, "and the problem goes with it");
            }
            using (ScratchCopy copy = new ScratchCopy())
            {
                Snapshot s = copy.World.Read();
                Equal("no file", copy.Saved(), "a window opened with no settings.txt does not write one");
                True(s.SettingsProblem != null, "and says the file does not exist");
            }
        }

        // Every change the window makes while settings.txt is missing starts from the picks and apps it shows.
        private static void WorldChangesWhileSettingsMissing()
        {
            string[] lines = { "device = " + FakeDevice, "device = " + OtherDevice, "app = {app}", "app = {app}B" };
            Command[] changes = { Command.Unpick(FakeDevice), Command.App("{app}C", true), Command.App("{app}B", false) };
            string[] expected =
            {
                "device = " + OtherDevice + " / app = {app} / app = {app}B",
                "device = " + FakeDevice + " / device = " + OtherDevice + " / app = {app} / app = {app}B / app = {app}C",
                "device = " + FakeDevice + " / device = " + OtherDevice + " / app = {app}"
            };
            for (int i = 0; i < changes.Length; i++)
            {
                using (ScratchCopy copy = new ScratchCopy(lines))
                {
                    copy.World.Read();
                    File.Delete(copy.Instance.SettingsPath);
                    copy.World.Read();
                    Command change = changes[i];
                    if (change.Text != null) change.Text = change.Text.Replace("{app}", copy.App);
                    copy.World.Do(change);
                    Snapshot s = copy.World.Read();
                    Equal(expected[i].Replace("{app}", copy.App), copy.Saved(), change + " while settings.txt is missing changes only what it is about");
                    True(s.CommandProblem == null && s.SettingsProblem == null, change + " goes through, and the file is back: " + Problem(s) + ", " + s.SettingsProblem);
                }
            }
        }

        // A deleted settings.txt, or one edited by hand, can leave Discord muted where nothing is picked now.
        private static void NothingPickedWhileMuted()
        {
            FixtureWorld world = FixtureWorld.Create("first-run");
            Find(world, FixtureWorld.HeadphonesXlr).Audio = DiscordAudio.Muted;
            WindowView v = Show(world, new RowLedger(), false);
            Status(v, "Not set up", "No playback device is picked.",
                "Pick the playback devices your stream captures, usually your headphones. Discord stays muted on them from then on.", null, null, null);
            Equal("Nothing is muted yet.", Show("first-run").Status.Headline, "with nothing muted anywhere, the first run reads as before");
        }

        // A watcher's control window on a thread of this process, answering as told. It shows no tray icon.
        private sealed class StandIn : IDisposable
        {
            public volatile WatcherMode Mode = WatcherMode.Muting;
            public volatile bool RefusePause;
            private volatile bool stop;
            private readonly Thread thread;

            public StandIn(Instance instance)
            {
                ManualResetEvent ready = new ManualResetEvent(false);
                thread = new Thread(delegate()
                {
                    ControlWindow control = new ControlWindow(instance, delegate(WatcherRequest request)
                    {
                        if (request == WatcherRequest.Pause && !RefusePause) Mode = WatcherMode.Paused;
                        if (request == WatcherRequest.Resume) Mode = WatcherMode.Muting;
                        return Mode;
                    }, delegate { });
                    ready.Set();
                    while (!stop)
                    {
                        control.Pump();
                        Thread.Sleep(5);
                    }
                    control.Destroy();
                });
                thread.IsBackground = true;
                thread.Start();
                ready.WaitOne();
            }

            public void Dispose()
            {
                stop = true;
                thread.Join();
            }
        }

        // Silence played by this process on the default playback device, so a copy whose app is this process
        // has a real audio session to read. Nothing here mutes or unmutes it.
        private sealed class Silence : IDisposable
        {
            public static readonly string App = System.Diagnostics.Process.GetCurrentProcess().ProcessName;

            // Where the session plays, or null when none showed up.
            public readonly string Device;
            private readonly IntPtr wave, samples, header;

            [StructLayout(LayoutKind.Sequential)]
            private struct WAVEFORMATEX
            {
                public ushort wFormatTag, nChannels;
                public uint nSamplesPerSec, nAvgBytesPerSec;
                public ushort nBlockAlign, wBitsPerSample, cbSize;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct WAVEHDR
            {
                public IntPtr lpData;
                public uint dwBufferLength, dwBytesRecorded;
                public IntPtr dwUser;
                public uint dwFlags, dwLoops;
                public IntPtr lpNext, reserved;
            }

            [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr device, uint deviceId, ref WAVEFORMATEX format, IntPtr callback, IntPtr instance, uint flags);
            [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr device, IntPtr header, int size);
            [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr device, IntPtr header, int size);
            [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr device, IntPtr header, int size);
            [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr device);
            [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr device);

            public Silence()
            {
                WAVEFORMATEX format = new WAVEFORMATEX();
                format.wFormatTag = 1;
                format.nChannels = 2;
                format.nSamplesPerSec = 48000;
                format.wBitsPerSample = 16;
                format.nBlockAlign = 4;
                format.nAvgBytesPerSec = 48000 * 4;
                // 0xFFFFFFFF = WAVE_MAPPER, the default playback device
                if (waveOutOpen(out wave, 0xFFFFFFFF, ref format, IntPtr.Zero, IntPtr.Zero, 0) != 0) return;

                int length = (int)format.nAvgBytesPerSec;
                samples = Marshal.AllocHGlobal(length);
                for (int i = 0; i < length; i += 4) Marshal.WriteInt32(samples, i, 0);
                WAVEHDR loop = new WAVEHDR();
                loop.lpData = samples;
                loop.dwBufferLength = (uint)length;
                loop.dwFlags = 4 | 8; // WHDR_BEGINLOOP | WHDR_ENDLOOP
                loop.dwLoops = 0xFFFFFFFF;
                header = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WAVEHDR)));
                Marshal.StructureToPtr(loop, header, false);
                if (waveOutPrepareHeader(wave, header, Marshal.SizeOf(typeof(WAVEHDR))) != 0 || waveOutWrite(wave, header, Marshal.SizeOf(typeof(WAVEHDR))) != 0) return;

                Settings mine = new Settings();
                mine.Devices.Add("*");
                mine.Apps.Add(App);
                for (int waited = 0; waited < 3000 && Device == null; waited += 50)
                {
                    foreach (SessionInfo s in Audio.Scan(mine, Audio.ActionReport))
                    {
                        if (s.TargetApp && s.ProcessId == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) Device = s.Device;
                    }
                    if (Device == null) Thread.Sleep(50);
                }
            }

            public void Dispose()
            {
                if (wave == IntPtr.Zero) return;
                waveOutReset(wave);
                if (header != IntPtr.Zero) waveOutUnprepareHeader(wave, header, Marshal.SizeOf(typeof(WAVEHDR)));
                waveOutClose(wave);
                if (header != IntPtr.Zero) Marshal.FreeHGlobal(header);
                if (samples != IntPtr.Zero) Marshal.FreeHGlobal(samples);
            }
        }

        // A named mutex that the current user may not open, as one an elevated watcher created is to a window
        // that is not elevated. This process holds the only handle, which the deny does not apply to.
        private sealed class DeniedMutex : IDisposable
        {
            private readonly Mutex mutex;

            public DeniedMutex(string name)
            {
                MutexSecurity security = new MutexSecurity();
                security.AddAccessRule(new MutexAccessRule(WindowsIdentity.GetCurrent().User, MutexRights.FullControl, AccessControlType.Deny));
                bool created;
                mutex = new Mutex(false, name, out created, security);
                if (!created) throw new InvalidOperationException(name + " exists already, so it cannot be made one this user may not open.");
            }

            public void Dispose()
            {
                mutex.Dispose();
            }
        }

        // Holds a named mutex on a thread of its own, as a watcher this process cannot end holds its own.
        private sealed class MutexHolder : IDisposable
        {
            private readonly ManualResetEvent release = new ManualResetEvent(false);
            private readonly Thread thread;
            private bool released;

            public MutexHolder(string name)
            {
                ManualResetEvent held = new ManualResetEvent(false);
                thread = new Thread(delegate()
                {
                    using (Mutex mutex = new Mutex(true, name))
                    {
                        held.Set();
                        release.WaitOne();
                        mutex.ReleaseMutex();
                    }
                });
                thread.IsBackground = true;
                thread.Start();
                held.WaitOne();
            }

            public void Dispose()
            {
                if (released) return;
                released = true;
                release.Set();
                thread.Join();
            }
        }
    }
}
