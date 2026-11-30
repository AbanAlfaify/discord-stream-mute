using System;
using System.Collections.Generic;
using System.Threading;

namespace DiscordStreamMute
{
    internal enum PickOutcome
    {
        // The name or pattern was saved.
        Picked,

        // A saved entry already covers it. Nothing changed.
        AlreadyPicked,

        // Its saved entries were removed.
        Unpicked,

        // It is still picked: a saved pattern that also covers another
        // connected device was left in place. For a device that is not
        // connected nothing was removed at all, so its row stays in the list.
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

        // Sessions that were muted on what was just unpicked and are unmuted now.
        public List<SessionInfo> Unmuted = new List<SessionInfo>();

        // After an unpick: sessions of the apps there that Windows did not
        // unmute, so they are still muted.
        public List<SessionInfo> StillMuted = new List<SessionInfo>();

        // After an unpick: each connected device that a removed entry
        // covered, and what the unmute after the save did there.
        public List<CoveredDevice> Covered = new List<CoveredDevice>();

        // settings.txt did not exist, and the call started it.
        public bool StartedFile;

        // After an unpick, or an app's removal, that waited for the watcher:
        // it was stuck in a pass that began on the old settings, so it may
        // mute there once more. It reads the new settings on its next pass.
        // On an unpicked device it kept muted, that pass unmutes the apps
        // again. A removed app is no longer one it unmutes, so nothing does.
        public bool WatcherBusy;

        // After an unpick, or an app's removal: what stopped the unmute that
        // follows the save, such as Windows audio not answering (see
        // Audio.DidNotAnswer). Null when it ran. The change itself is saved,
        // and what was muted may still be.
        public Exception UnmuteFailure;
    }

    internal enum CoveredState
    {
        // Another saved entry still picks it, so nothing was unmuted there.
        StillPicked,

        // It was picked again before the unmute, so nothing was unmuted there.
        PickedAgain,

        // The unmute looked there. PickResult.Unmuted and StillMuted hold
        // what it found.
        Looked,

        // It lost its pick, and the unmute did not run (see UnmuteFailure).
        NotLooked
    }

    internal sealed class CoveredDevice
    {
        public DeviceInfo Device;
        public CoveredState State;
    }

    // Everything a device picker UI calls. All of it does COM and file work,
    // so call it off the UI thread. A call takes a few milliseconds as a
    // rule. It waits up to SettingsLock.WaitMs while another command holds
    // settings.txt, which is milliseconds too except during an uninstall, and
    // an unpick or an app's removal that has a connected device to unmute on
    // waits up to UnpickWaitMs more for a watcher that is stuck in a pass.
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
            int connected = rows.Count;
            foreach (string entry in settings.Devices)
            {
                string saved = entry;
                if (rows.FindIndex(0, connected, delegate(DeviceInfo present) { return present.CoveredBy.Contains(saved); }) >= 0) continue;
                DeviceInfo row = new DeviceInfo();
                row.Name = saved;
                row.VoiceChat = IsVoiceChat(saved);
                row.CoveredBy = settings.Devices.FindAll(delegate(string other) { return Covers(other, saved); });
                rows.Add(row);
            }
            return rows;
        }

        // Picks or unpicks a device in settings.txt, which the running watcher
        // follows. Give it the Name of a row. Text with * or ? in it is a
        // pattern, which the command line allows: it is saved as it is, and
        // unpicking it removes only the saved entry with that exact text.
        // A missing settings.txt starts from whenMissing (see
        // SettingsFile.Update), or with that null, the call throws.
        public static PickResult SetPicked(Instance instance, string nameOrPattern, bool picked, Settings whenMissing)
        {
            string text = Audio.CleanName(nameOrPattern);
            return picked ? Pick(instance, text, whenMissing) : Unpick(instance, text, whenMissing);
        }

        // The rows are listed before the save, as an unpick lists them: when
        // Windows audio does not answer, the pick is not saved and the call
        // fails. A pick that was saved never fails.
        private static PickResult Pick(Instance instance, string text, Settings whenMissing)
        {
            PickResult result = new PickResult();
            SettingsFile.Update(instance, delegate(Settings settings)
            {
                result.CoveredBy = settings.Devices.FindAll(delegate(string entry) { return Covers(entry, text); });
                result.Outcome = result.CoveredBy.Count > 0 ? PickOutcome.AlreadyPicked : PickOutcome.Picked;
                if (result.Outcome == PickOutcome.Picked)
                {
                    settings.Devices.Add(text);
                    result.Entries.Add(text);
                    result.CoveredBy.Add(text);
                }
                result.Devices = List(settings).FindAll(delegate(DeviceInfo row) { return Audio.Matches(text, row.Name); });
            }, whenMissing, out result.StartedFile);
            return result;
        }

        // Unpicking also unmutes the apps on the device once. The file is
        // saved first and its lock let go. Only then, and only when a
        // connected device lost its pick, the watcher is held between passes
        // for the unmute: a pass that began on the old settings has finished
        // by then, and every later one reads the new file. A pass that is
        // still running after UnpickWaitMs is not waited for any longer, and
        // the result says so. Nothing after the save throws: the unpick went
        // through, and an unmute that could not run is in UnmuteFailure.
        private static PickResult Unpick(Instance instance, string text, Settings whenMissing)
        {
            PickResult result = new PickResult();
            Settings saved = SettingsFile.Update(instance, delegate(Settings settings)
            {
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
                // A device that is not connected is listed only through its
                // own saved entry. Removing that while a pattern still covers
                // the device would drop its row and leave it picked.
                bool connected = before.Exists(delegate(DeviceInfo row) { return row.Connected && string.Equals(row.Name, text, StringComparison.OrdinalIgnoreCase); });
                if (result.CoveredBy.Count > 0 && !connected) result.Entries.Clear();

                if (result.CoveredBy.Count > 0) result.Outcome = PickOutcome.StillCovered;
                else result.Outcome = result.Entries.Count > 0 ? PickOutcome.Unpicked : PickOutcome.NotPicked;
                settings.Devices.RemoveAll(delegate(string entry) { return result.Entries.Contains(entry); });

                foreach (DeviceInfo device in before)
                {
                    if (!device.Connected || !device.CoveredBy.Exists(delegate(string entry) { return result.Entries.Contains(entry); })) continue;
                    CoveredDevice covered = new CoveredDevice();
                    covered.Device = device;
                    covered.State = Audio.MatchesAny(settings.Devices, device.Name) ? CoveredState.StillPicked : CoveredState.NotLooked;
                    result.Covered.Add(covered);
                }
            }, whenMissing, out result.StartedFile);
            List<CoveredDevice> lostPick = result.Covered.FindAll(delegate(CoveredDevice covered) { return covered.State == CoveredState.NotLooked; });
            if (lostPick.Count == 0) return result;

            bool locked = false;
            try
            {
                // Throws when this process may not open the lock, as with an
                // elevated watcher's.
                locked = instance.PassLock.Enter(UnpickWaitMs);
                result.WatcherBusy = !locked;

                // Read again: another command may have picked a device back
                // since the save, and that one must stay muted.
                Settings now;
                string problem;
                if (!SettingsFile.TryRead(instance.SettingsPath, out now, out problem)) now = saved;
                List<string> ids = new List<string>();
                foreach (CoveredDevice covered in lostPick)
                {
                    if (Audio.MatchesAny(now.Devices, covered.Device.Name)) covered.State = CoveredState.PickedAgain;
                    else ids.Add(covered.Device.Id);
                }
                if (ids.Count == 0) return result;
                // The apps of both: an app removed since the save may have
                // been muted there by the pass this waited for.
                foreach (SessionInfo s in Audio.UnmuteOn(ids, Union(saved.Apps, now.Apps)))
                {
                    if (s.Changed) result.Unmuted.Add(s);
                    else if (s.TargetApp && s.Muted) result.StillMuted.Add(s);
                }
                foreach (CoveredDevice covered in lostPick)
                {
                    if (covered.State == CoveredState.NotLooked) covered.State = CoveredState.Looked;
                }
            }
            catch (Exception ex) { result.UnmuteFailure = ex; }
            finally
            {
                if (locked) instance.PassLock.Exit();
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

        // Every entry of either list once, in their order.
        internal static List<string> Union(List<string> first, List<string> second)
        {
            List<string> both = new List<string>(first);
            foreach (string entry in second)
            {
                if (!both.Exists(delegate(string had) { return string.Equals(had, entry, StringComparison.OrdinalIgnoreCase); })) both.Add(entry);
            }
            return both;
        }
    }

    // The apps to mute, as the window's "Apps to mute" line edits them.
    internal static class AppPicker
    {
        // Adds or removes an app entry: a process name, with or without
        // ".exe", or a pattern. Removing one unmutes, once and on the picked
        // devices, the apps that no remaining entry picks. As with an
        // unpick, nothing after the save throws. The result uses Picked,
        // AlreadyPicked, Unpicked and NotPicked. whenMissing is as for
        // DevicePicker.SetPicked.
        public static PickResult SetPicked(Instance instance, string name, bool picked, Settings whenMissing)
        {
            string app = (name ?? "").Trim();
            if (app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) app = app.Substring(0, app.Length - 4).Trim();
            if (app.Length == 0) throw new InvalidOperationException("An app needs a name: its process name, such as Discord.");

            PickResult result = new PickResult();
            Settings saved = SettingsFile.Update(instance, delegate(Settings settings)
            {
                int at = settings.Apps.FindIndex(delegate(string existing) { return string.Equals(existing, app, StringComparison.OrdinalIgnoreCase); });
                if (picked)
                {
                    result.Outcome = at >= 0 ? PickOutcome.AlreadyPicked : PickOutcome.Picked;
                    if (at < 0) settings.Apps.Add(app);
                }
                else
                {
                    result.Outcome = at >= 0 ? PickOutcome.Unpicked : PickOutcome.NotPicked;
                    if (at >= 0) settings.Apps.RemoveAt(at);
                }
                if (result.Outcome == PickOutcome.Picked || result.Outcome == PickOutcome.Unpicked) result.Entries.Add(app);
            }, whenMissing, out result.StartedFile);
            if (result.Outcome != PickOutcome.Unpicked) return result;
            try { Unmute(instance, saved, app, result); }
            catch (Exception ex) { result.UnmuteFailure = ex; }
            return result;
        }

        // After the save, with SettingsLock let go. A pass that began on the
        // old settings may still mute the app, also on a session that opens
        // only now, so the removal waits for that pass whenever a picked
        // device is connected, as an unpick does. Every later pass reads the
        // new file. Then it unmutes what no remaining entry picks.
        private static void Unmute(Instance instance, Settings saved, string app, PickResult result)
        {
            if (!DevicePicker.List(saved).Exists(delegate(DeviceInfo device) { return device.Connected && device.Picked; })) return;
            bool locked = instance.PassLock.Enter(DevicePicker.UnpickWaitMs);
            result.WatcherBusy = !locked;
            try
            {
                // Read again: another command may have added an entry since
                // the save, and what it picks must stay muted. The devices of
                // both: one unpicked since the save may have had the app muted
                // by the pass this waited for.
                Settings now;
                string problem;
                if (!SettingsFile.TryRead(instance.SettingsPath, out now, out problem)) now = saved;
                Settings only = new Settings();
                only.Devices = DevicePicker.Union(saved.Devices, now.Devices);
                only.Apps = MutedAndDropped(only.Devices, now.Apps, app);
                if (only.Apps.Count == 0) return;
                foreach (SessionInfo s in Audio.Scan(only, Audio.ActionUnmute))
                {
                    if (s.Changed) result.Unmuted.Add(s);
                }
            }
            finally
            {
                if (locked) instance.PassLock.Exit();
            }
        }

        // The process names with a muted session on one of these devices that
        // the removed entry picked and no remaining entry picks. Decided per
        // process and not per entry: with "Discord" and "Discord*" both
        // saved, removing the pattern leaves Discord picked.
        private static List<string> MutedAndDropped(List<string> devices, List<string> remainingApps, string removed)
        {
            Settings was = new Settings();
            was.Devices = devices;
            was.Apps.Add(removed);
            List<string> names = new List<string>();
            foreach (SessionInfo s in Audio.Scan(was, Audio.ActionReport))
            {
                if (s.TargetDevice && s.TargetApp && s.Muted && !Audio.MatchesAny(remainingApps, s.App) && !names.Contains(s.App)) names.Add(s.App);
            }
            return names;
        }
    }

    // settings.txt has several writers, each in its own process: picks in the
    // window and on the command line, an install, and whichever one creates
    // the file. Each holds this from reading the file to saving it (see
    // SettingsFile.Update), so none of them overwrites another's change.
    //
    // It is a second lock, not PassLock, because the two fail differently. A
    // watcher that cannot get PassLock runs its pass anyway, since it must
    // never stop muting. A writer that cannot get this one gives up, since it
    // must never save over a change it has not read.
    //
    // The two are never held together: a writer lets go of this one before it
    // waits for PassLock, so a watcher stuck in a pass delays one unmute and
    // never another command's save.
    //
    // Opened for each use and closed after it. A process that kept it open,
    // such as a watcher started as administrator, would keep every process
    // that is not elevated from opening it, and so from saving a pick.
    internal sealed class SettingsLock
    {
        // Every holder is done in milliseconds but an uninstall, which stops
        // the watcher and unmutes while it holds this.
        public const int WaitMs = 15000;

        private readonly string name;
        private Mutex mutex;

        public SettingsLock(string name)
        {
            this.name = name;
        }

        public void Enter()
        {
            Mutex opened = new Mutex(false, name);
            try
            {
                if (!opened.WaitOne(WaitMs)) throw new TimeoutException("Another Discord Stream Mute command is still changing " + SettingsFile.FileName + ". Try again.");
            }
            // The last holder died. Its save is a single rename, so the file
            // is whole either way.
            catch (AbandonedMutexException) { }
            catch
            {
                opened.Dispose();
                throw;
            }
            mutex = opened;
        }

        public void Exit()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
            mutex = null;
        }
    }

    // The watcher holds this for the length of one pass and for a pause, and
    // an unpick holds it while it unmutes. A pass that started on the old
    // settings has finished by the time the unmute runs.
    internal sealed class PassLock
    {
        private readonly string name;
        private Mutex mutex;

        public PassLock(string name)
        {
            this.name = name;
        }

        public bool Enter(int timeoutMs)
        {
            if (mutex == null) mutex = new Mutex(false, name);
            try { return mutex.WaitOne(timeoutMs); }
            catch (AbandonedMutexException) { return true; }
        }

        public void Exit()
        {
            mutex.ReleaseMutex();
        }
    }
}
