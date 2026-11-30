using System;
using System.Collections.Generic;

namespace DiscordStreamMute
{
    // The boundary between the window and the rest of the program. The window
    // reads Snapshots and sends Commands through IWorld and knows nothing else.

    // A device's clean name, lower-cased, so a row keeps its key when the
    // device disconnects and comes back. A saved wildcard pattern is its own key.
    internal struct DeviceKey : IEquatable<DeviceKey>
    {
        public readonly string Value;

        private DeviceKey(string value)
        {
            Value = value;
        }

        public static DeviceKey FromName(string cleanFriendlyName)
        {
            return new DeviceKey(Audio.CleanName(cleanFriendlyName ?? "").ToLowerInvariant());
        }

        public static DeviceKey FromPattern(string savedPattern)
        {
            return FromName(savedPattern);
        }

        public bool Equals(DeviceKey other)
        {
            return string.Equals(Value, other.Value, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is DeviceKey && Equals((DeviceKey)obj);
        }

        public override int GetHashCode()
        {
            return Value == null ? 0 : Value.GetHashCode();
        }

        public override string ToString()
        {
            return Value ?? "";
        }
    }

    // Over the target apps' sessions on a device: Muted when every one is
    // muted, NotMuted when none is, PartlyMuted when some are.
    internal enum DiscordAudio { Unknown, None, Muted, NotMuted, PartlyMuted }

    internal sealed class DeviceSnapshot
    {
        public DeviceKey Key;

        // "Headphones" and "Arctis Nova Pro Wireless", from SplitName.
        public string Name;
        public string Adapter;

        // What DevicePicker.SetPicked takes: the clean full name, or the saved pattern.
        public string PickName;
        public bool Picked;
        public bool Connected;

        // Over the target apps' sessions on this device.
        public DiscordAudio Audio;

        // From DeviceInfo.VoiceChat.
        public bool VoiceOutput;

        // The saved entries that cover it, from DeviceInfo.CoveredBy. A device
        // that disappears stays picked while one of these is still saved.
        public List<string> CoveredBy = new List<string>();

        // Splits a clean friendly name at its last " (": "Headphones (Arctis
        // Nova Pro Wireless)" gives "Headphones" and "Arctis Nova Pro Wireless".
        // A saved pattern drops its wildcards first.
        public static void SplitName(string fullName, out string name, out string adapter)
        {
            string text = (fullName ?? "").Replace("*", "").Replace("?", "").Trim();
            int open = text.LastIndexOf(" (", StringComparison.Ordinal);
            if (open > 0 && text.EndsWith(")", StringComparison.Ordinal))
            {
                name = text.Substring(0, open).Trim();
                adapter = text.Substring(open + 2, text.Length - open - 3).Trim();
                return;
            }
            name = text;
            adapter = "";
        }
    }

    internal enum CommandProblemKind
    {
        // The command threw. Message says why.
        Failed,

        // An unpick left the device picked: Patterns in settings.txt still cover it.
        StillCovered,

        // An unpick, or an app's removal, met a busy watcher, which may mute once more.
        WatcherBusy,

        // An unpick, or an app's removal, was saved, and the unmute after it
        // could not run. AudioDown when Windows audio did not answer, else
        // Message says what stopped it.
        NotUnmuted,

        // Try again found the watcher not responding and could not end it,
        // as with one started as administrator.
        NotEnded
    }

    // Why the last command did not do what was asked. The presenter writes the
    // sentence, so every string the window shows lives in one place.
    internal sealed class CommandProblem
    {
        public CommandProblemKind Kind;

        // The device the command was about, as its full clean name. Null for an app or setting.
        public string Device;

        // The app the command was about. Null for a device or setting.
        public string App;
        public List<string> Patterns = new List<string>();
        public string Message;
        public bool AudioDown;
    }

    // Everything the window knows at one instant. Immutable once built.
    internal sealed class Snapshot
    {
        public WatcherStatus Watcher;

        // Null when the scan worked.
        public string AudioProblem;

        // Null when settings.txt was readable.
        public string SettingsProblem;

        // Null unless a command did not do what was asked, and no read or
        // command since has shown that this is over (see LiveWorld.Holds).
        public CommandProblem CommandProblem;

        // Windows' order, then saved patterns that match nothing.
        public List<DeviceSnapshot> Devices = new List<DeviceSnapshot>();

        // Every device entry in settings.txt as written, names and patterns.
        public List<string> SavedDevices = new List<string>();
        public List<string> Apps = new List<string>();
        public bool StartsWithWindows;

        // "1.2.0"
        public string Version;

        // Commands the world had finished when this was read. WorldPump stamps
        // it. A row's pending tick clears only on a snapshot that counts its
        // command, so a stale snapshot never unticks it.
        public int CommandsDone;
    }

    internal enum CommandKind
    {
        Pick, Unpick, AddApp, RemoveApp, Pause, Resume,

        // Not running: start --watch.
        StartWatcher,

        // Not responding: kill the hung watcher by its exe path, then start it.
        RestartWatcher,

        ScanNow, StartWithWindows, OpenLog
    }

    internal sealed class Command
    {
        public CommandKind Kind;

        // The device's PickName, or an app name.
        public string Text;
        public bool On;

        public static Command Of(CommandKind kind)
        {
            Command c = new Command();
            c.Kind = kind;
            return c;
        }

        public static Command Pick(string pickName)
        {
            Command c = Of(CommandKind.Pick);
            c.Text = pickName;
            return c;
        }

        public static Command Unpick(string pickName)
        {
            Command c = Of(CommandKind.Unpick);
            c.Text = pickName;
            return c;
        }

        public static Command App(string name, bool add)
        {
            Command c = Of(add ? CommandKind.AddApp : CommandKind.RemoveApp);
            c.Text = name;
            return c;
        }

        public static Command StartWithWindows(bool on)
        {
            Command c = Of(CommandKind.StartWithWindows);
            c.On = on;
            return c;
        }

        public override string ToString()
        {
            return Kind + (Text == null ? "" : " " + Text) + (Kind == CommandKind.StartWithWindows ? " " + On : "");
        }
    }

    internal interface IWorld
    {
        // Blocks a few ms. Never throws: problems are fields of the snapshot.
        Snapshot Read();

        // Blocks a few ms. A failure lands in the next snapshot's CommandProblem.
        void Do(Command command);
    }
}
