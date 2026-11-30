using System;
using System.Collections.Generic;

namespace DiscordStreamMute.Tests
{
    // An IWorld over a model in memory: the twelve real devices from the brief,
    // one fixture per state in the C artboards. Do changes the model the way the
    // real world would, so clicks in a test window behave.
    internal sealed class FixtureWorld : IWorld
    {
        public const string Virtual = "Elgato Virtual Audio";
        public const string Arctis = "Headphones (Arctis Nova Pro Wireless)";
        public const string HeadphonesXlr = "Headphones (Elgato Wave:XLR)";
        public const string WaveXlr = "Elgato Wave:XLR (Elgato Virtual Audio)";
        public const string VoiceChat = "Voice chat (Elgato Virtual Audio)";
        public const string StreamApps = "StreamApps (Elgato Virtual Audio)";

        public static readonly string[] Names =
        {
            "Browser (Elgato Virtual Audio)", "Editing (Elgato Virtual Audio)", "Music (Elgato Virtual Audio)",
            "Game (Elgato Virtual Audio)", StreamApps, VoiceChat, Arctis, HeadphonesXlr,
            "Video (Elgato Virtual Audio)", "System (Elgato Virtual Audio)", "BenQ EX2780Q (NVIDIA High Definition Audio)", WaveXlr
        };

        // Where Discord has a session on Aban's PC.
        private static readonly string[] DiscordPlays = { StreamApps, VoiceChat, Arctis, HeadphonesXlr, WaveXlr };

        public static readonly string[] Fixtures =
        {
            "first-run", "on", "not-connected", "none-connected", "voice-chat", "paused",
            "not-running", "not-responding", "not-ended", "audio-failing", "audio-failing-at-open", "settings-unreadable", "settings-missing",
            "still-covered", "several-apps"
        };

        public readonly Snapshot Model = new Snapshot();
        public readonly List<Command> Done = new List<Command>();

        // A pattern in settings.txt, and the devices it covers: unpicking one of them is refused.
        public string CoveringPattern;
        public readonly List<string> Covered = new List<string>();

        public const string AudioFailure = "Scan failed: the audio service did not answer (0x8889000A).";

        // The read from which the audio service stops answering, or 0 for never.
        public int AudioFailsAtRead;
        private int reads;

        public Snapshot Read()
        {
            lock (Model)
            {
                if (++reads == AudioFailsAtRead)
                {
                    Model.AudioProblem = AudioFailure;
                    foreach (DeviceSnapshot d in Model.Devices)
                    {
                        if (d.Connected) d.Audio = DiscordAudio.Unknown;
                    }
                }
                return Copy(Model);
            }
        }

        public void Do(Command command)
        {
            lock (Model)
            {
                Done.Add(command);
                Model.CommandProblem = null;
                switch (command.Kind)
                {
                    case CommandKind.Pick: SetPicked(command.Text, true); break;
                    case CommandKind.Unpick: SetPicked(command.Text, false); break;
                    case CommandKind.AddApp: if (!Model.Apps.Contains(command.Text)) Model.Apps.Add(command.Text); break;
                    case CommandKind.RemoveApp: Model.Apps.Remove(command.Text); break;
                    case CommandKind.Pause: SetWatcher(WatcherStatus.Paused); break;
                    case CommandKind.Resume:
                    case CommandKind.StartWatcher:
                    case CommandKind.RestartWatcher: SetWatcher(WatcherStatus.Muting); break;
                    case CommandKind.StartWithWindows: Model.StartsWithWindows = command.On; break;
                }
            }
        }

        private void SetPicked(string pickName, bool picked)
        {
            DeviceSnapshot device = Model.Devices.Find(delegate(DeviceSnapshot d) { return d.PickName == pickName; });
            if (device == null) return;
            if (!picked && Covered.Contains(pickName))
            {
                Model.CommandProblem = new CommandProblem();
                Model.CommandProblem.Kind = CommandProblemKind.StillCovered;
                Model.CommandProblem.Device = device.PickName;
                Model.CommandProblem.Patterns.Add(CoveringPattern);
                return;
            }
            device.Picked = picked;
            device.CoveredBy.Remove(pickName);
            Model.SavedDevices.Remove(pickName);
            if (picked)
            {
                device.CoveredBy.Add(pickName);
                Model.SavedDevices.Add(pickName);
            }
            Remute(device);
        }

        private void SetWatcher(WatcherStatus status)
        {
            Model.Watcher = status;
            foreach (DeviceSnapshot device in Model.Devices) Remute(device);
        }

        private void Remute(DeviceSnapshot device)
        {
            if (!device.Connected || device.Audio == DiscordAudio.None || device.Audio == DiscordAudio.Unknown) return;
            bool muting = Model.Watcher == WatcherStatus.Muting || Model.Watcher == WatcherStatus.Failing;
            device.Audio = device.Picked && muting ? DiscordAudio.Muted : DiscordAudio.NotMuted;
        }

        public static FixtureWorld Create(string fixture)
        {
            FixtureWorld world = new FixtureWorld();
            Snapshot s = world.Model;
            s.Watcher = WatcherStatus.Muting;
            s.Apps.Add("Discord");
            s.StartsWithWindows = true;
            s.Version = "1.2.0";
            List<string> picked = new List<string> { Arctis, HeadphonesXlr, WaveXlr };
            List<string> away = new List<string>();
            List<string> gone = new List<string>();

            switch (fixture)
            {
                case "first-run": picked.Clear(); break;
                case "on": break;
                case "not-connected": away.Add(Arctis); break;
                case "none-connected":
                    away.AddRange(picked);
                    foreach (string name in Names)
                    {
                        if (name.EndsWith("(" + Virtual + ")")) gone.Add(name);
                    }
                    break;
                case "voice-chat": picked.Insert(0, VoiceChat); break;
                case "paused": s.Watcher = WatcherStatus.Paused; break;
                case "not-running": s.Watcher = WatcherStatus.NotRunning; break;
                case "not-responding": s.Watcher = WatcherStatus.NotResponding; break;
                // Try again could not end it, as with a watcher started as administrator.
                case "not-ended":
                    s.Watcher = WatcherStatus.NotResponding;
                    s.CommandProblem = new CommandProblem();
                    s.CommandProblem.Kind = CommandProblemKind.NotEnded;
                    break;
                // C-States' Not working: the window was already open when the service stopped.
                case "audio-failing": world.AudioFailsAtRead = 2; break;
                case "audio-failing-at-open": s.AudioProblem = AudioFailure; break;
                case "settings-unreadable": s.SettingsProblem = "settings.txt is empty. Fix it, or delete it and pick a device to start a new one."; break;
                case "settings-missing": s.SettingsProblem = "settings.txt does not exist. Put it back, or tick or untick a device or change the apps here, and a new one starts with what this window shows."; break;
                case "still-covered":
                    world.CoveringPattern = "Headphones (*)";
                    world.Covered.Add(Arctis);
                    world.Covered.Add(HeadphonesXlr);
                    s.CommandProblem = new CommandProblem();
                    s.CommandProblem.Kind = CommandProblemKind.StillCovered;
                    s.CommandProblem.Device = Arctis;
                    s.CommandProblem.Patterns.Add("Headphones (*)");
                    break;
                case "several-apps":
                    s.Apps.Add("obs64");
                    s.Apps.Add("Spotify");
                    picked.Add("Browser (Elgato Virtual Audio)");
                    break;
                default: throw new ArgumentException("No fixture named " + fixture + ". Fixtures: " + string.Join(", ", Fixtures));
            }

            s.SavedDevices.AddRange(picked);
            if (world.CoveringPattern != null) s.SavedDevices.Add(world.CoveringPattern);
            foreach (string name in Names)
            {
                if (gone.Contains(name) || away.Contains(name)) continue;
                s.Devices.Add(Device(name, picked.Contains(name), true, s));
            }
            foreach (DeviceSnapshot d in s.Devices)
            {
                if (world.Covered.Contains(d.PickName)) d.CoveredBy.Add(world.CoveringPattern);
            }
            // DevicePicker.List puts saved devices that are not connected after the connected ones.
            foreach (string name in away)
            {
                s.Devices.Add(Device(name, true, false, s));
            }
            return world;
        }

        private static DeviceSnapshot Device(string fullName, bool picked, bool connected, Snapshot s)
        {
            DeviceSnapshot d = new DeviceSnapshot();
            d.Key = DeviceKey.FromName(fullName);
            d.PickName = fullName;
            DeviceSnapshot.SplitName(fullName, out d.Name, out d.Adapter);
            d.Picked = picked;
            if (picked) d.CoveredBy.Add(fullName);
            d.Connected = connected;
            d.VoiceOutput = fullName == VoiceChat;
            bool plays = Array.IndexOf(DiscordPlays, fullName) >= 0;
            if (!connected) d.Audio = DiscordAudio.None;
            else if (s.AudioProblem != null) d.Audio = DiscordAudio.Unknown;
            else if (!plays) d.Audio = DiscordAudio.None;
            else
            {
                bool muting = s.Watcher == WatcherStatus.Muting || s.Watcher == WatcherStatus.NotRunning || s.Watcher == WatcherStatus.NotResponding;
                d.Audio = picked && muting ? DiscordAudio.Muted : DiscordAudio.NotMuted;
            }
            return d;
        }

        public static Snapshot Copy(Snapshot s)
        {
            Snapshot c = new Snapshot();
            c.Watcher = s.Watcher;
            c.AudioProblem = s.AudioProblem;
            c.SettingsProblem = s.SettingsProblem;
            if (s.CommandProblem != null)
            {
                c.CommandProblem = new CommandProblem();
                c.CommandProblem.Kind = s.CommandProblem.Kind;
                c.CommandProblem.Device = s.CommandProblem.Device;
                c.CommandProblem.Patterns = new List<string>(s.CommandProblem.Patterns);
                c.CommandProblem.Message = s.CommandProblem.Message;
                c.CommandProblem.App = s.CommandProblem.App;
                c.CommandProblem.AudioDown = s.CommandProblem.AudioDown;
            }
            foreach (DeviceSnapshot d in s.Devices)
            {
                DeviceSnapshot e = new DeviceSnapshot();
                e.Key = d.Key;
                e.Name = d.Name;
                e.Adapter = d.Adapter;
                e.PickName = d.PickName;
                e.Picked = d.Picked;
                e.Connected = d.Connected;
                e.Audio = d.Audio;
                e.VoiceOutput = d.VoiceOutput;
                e.CoveredBy = new List<string>(d.CoveredBy);
                c.Devices.Add(e);
            }
            c.SavedDevices = new List<string>(s.SavedDevices);
            c.Apps = new List<string>(s.Apps);
            c.StartsWithWindows = s.StartsWithWindows;
            c.Version = s.Version;
            c.CommandsDone = s.CommandsDone;
            return c;
        }
    }
}
