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

        // It is still picked: a pattern in settings.txt that also covers other
        // connected devices was left in place.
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

        // Sessions that were muted on a device just unpicked and are unmuted now.
        public List<SessionInfo> Unmuted = new List<SessionInfo>();

        // After an unpick: the watcher was stuck in a pass that began on the
        // old settings, so it may still mute the device once more. Nothing
        // unmutes it again after that.
        public bool WatcherBusy;
    }

    // Everything a device picker UI calls. All of it does COM and file work,
    // so call it off the UI thread: a few milliseconds as a rule, and up to
    // UnpickWaitMs for an unpick that meets a stuck watcher.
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
            foreach (string entry in settings.Devices)
            {
                string saved = entry;
                if (rows.Exists(delegate(DeviceInfo present) { return present.CoveredBy.Contains(saved); })) continue;
                DeviceInfo row = new DeviceInfo();
                row.Name = saved;
                row.VoiceChat = IsVoiceChat(saved);
                row.CoveredBy.Add(saved);
                rows.Add(row);
            }
            return rows;
        }

        // Picks or unpicks a device in settings.txt, which the running watcher
        // follows. Give it the Name of a row. Text with * or ? in it is a
        // pattern, which the command line allows: it is saved as it is, and
        // unpicking it removes only the saved entry with that exact text.
        public static PickResult SetPicked(string nameOrPattern, bool picked)
        {
            SettingsLock.Enter();
            try
            {
                string path = SettingsFile.DefaultPath;
                Settings settings = SettingsFile.Load(path);
                string text = Audio.CleanName(nameOrPattern);
                return picked ? Pick(path, settings, text) : Unpick(path, settings, text);
            }
            finally { SettingsLock.Exit(); }
        }

        private static PickResult Pick(string path, Settings settings, string text)
        {
            PickResult result = new PickResult();
            result.CoveredBy = settings.Devices.FindAll(delegate(string entry) { return Covers(entry, text); });
            result.Outcome = PickOutcome.AlreadyPicked;
            if (result.CoveredBy.Count == 0)
            {
                settings.Devices.Add(text);
                SettingsFile.Save(path, settings);
                result.Outcome = PickOutcome.Picked;
                result.Entries.Add(text);
                result.CoveredBy.Add(text);
            }
            result.Devices = List(settings).FindAll(delegate(DeviceInfo row) { return Audio.Matches(text, row.Name); });
            return result;
        }

        // Unpicking also unmutes the apps on the device once. The file is
        // saved first, then the apps are unmuted, with the watcher held between
        // passes: no pass can mute again from the old settings. A pass that
        // is still running after UnpickWaitMs is not waited for any longer,
        // and the result says so.
        private static PickResult Unpick(string path, Settings settings, string text)
        {
            PickResult result = new PickResult();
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
            if (result.Entries.Count == 0)
            {
                result.Outcome = result.CoveredBy.Count > 0 ? PickOutcome.StillCovered : PickOutcome.NotPicked;
                return result;
            }
            result.Outcome = result.CoveredBy.Count > 0 ? PickOutcome.StillCovered : PickOutcome.Unpicked;
            settings.Devices.RemoveAll(delegate(string entry) { return result.Entries.Contains(entry); });

            List<string> unpickedIds = new List<string>();
            foreach (DeviceInfo device in before)
            {
                if (device.Connected && device.Picked && !Audio.MatchesAny(settings.Devices, device.Name)) unpickedIds.Add(device.Id);
            }

            bool locked = PassLock.Enter(UnpickWaitMs);
            result.WatcherBusy = !locked;
            try
            {
                SettingsFile.Save(path, settings);
                if (unpickedIds.Count > 0)
                {
                    foreach (SessionInfo s in Audio.UnmuteOn(unpickedIds, settings.Apps))
                    {
                        if (s.Changed) result.Unmuted.Add(s);
                    }
                }
            }
            finally
            {
                if (locked) PassLock.Exit();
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
    }

    // settings.txt has several writers, each in its own process: picks, an
    // install, and whichever one creates the file. Each holds this from
    // reading the file to saving it, so none of them overwrites another's
    // change.
    //
    // It is a second lock, not PassLock, because the two fail differently. A
    // watcher that cannot get PassLock runs its pass anyway, since it must
    // never stop muting. A writer that cannot get this one gives up, since it
    // must never save over a change it has not read. Sharing one lock would
    // also make every pick wait for a slow pass.
    //
    // Order: this lock first, PassLock inside it. A watcher pass holds only
    // PassLock and only reads settings.txt, so no path takes them the other
    // way round.
    internal static class SettingsLock
    {
        // Longer than an unpick can hold it while it waits for the watcher.
        private const int WaitMs = DevicePicker.UnpickWaitMs + 15000;

        private static readonly Mutex mutex = new Mutex(false, "Local\\DiscordStreamMute.Settings");

        public static void Enter()
        {
            try
            {
                if (!mutex.WaitOne(WaitMs)) throw new TimeoutException("Another Discord Stream Mute command is still changing " + SettingsFile.FileName + ". Try again.");
            }
            // The last holder died. Its save is a single rename, so the file
            // is whole either way.
            catch (AbandonedMutexException) { }
        }

        public static void Exit()
        {
            mutex.ReleaseMutex();
        }
    }

    // The watcher holds this for the length of one pass, and an unpick holds it
    // while it saves and unmutes. A pass that started on the old settings has
    // finished by the time the unmute runs.
    internal static class PassLock
    {
        private static readonly Mutex mutex = new Mutex(false, "Local\\DiscordStreamMute.Pass");

        public static bool Enter(int timeoutMs)
        {
            try { return mutex.WaitOne(timeoutMs); }
            catch (AbandonedMutexException) { return true; }
        }

        public static void Exit()
        {
            mutex.ReleaseMutex();
        }
    }
}
