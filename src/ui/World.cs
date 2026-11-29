// Nothing assigns these fields until the window and LiveWorld exist.
#pragma warning disable 649

using System;
using System.Collections.Generic;

namespace DiscordStreamMute
{
    // Compile-only contract between the window and the rest. Nothing calls it
    // yet: the UI unit builds the window against it and the core unit's
    // LiveWorld fills it.

    // A device's clean name, lower-cased, so a row keeps its key when the
    // device disconnects. A saved pattern gives the key of the device it matches.
    internal struct DeviceKey
    {
        public readonly string Value;

        private DeviceKey(string value)
        {
            Value = value;
        }

        public static DeviceKey FromName(string cleanFriendlyName)
        {
            throw new NotImplementedException();
        }

        public static DeviceKey FromPattern(string savedPattern)
        {
            throw new NotImplementedException();
        }
    }

    internal enum DiscordAudio { Unknown, None, Muted, NotMuted }

    internal sealed class DeviceSnapshot
    {
        public DeviceKey Key;
        public string Name;
        public string Adapter;
        public string PickName;
        public bool Picked;
        public bool Connected;
        public DiscordAudio Audio;

        // From DeviceInfo.VoiceChat.
        public bool VoiceOutput;
    }

    // Everything the window knows at one instant. Immutable once built.
    internal sealed class Snapshot
    {
        public WatcherStatus Watcher;
        public string AudioProblem;
        public string SettingsProblem;
        public string CommandProblem;
        public List<DeviceSnapshot> Devices;
        public List<string> Apps;
        public bool StartsWithWindows;
        public string Version;

        // Commands the world had finished when this was read. A row's pending
        // tick clears only on a snapshot that counts its command, so a stale
        // snapshot never unticks it.
        public int CommandsDone;
    }

    internal enum CommandKind { Pick, Unpick, AddApp, RemoveApp, Pause, Resume, StartWatcher, ScanNow, StartWithWindows, OpenLog }

    internal sealed class Command
    {
        public CommandKind Kind;

        // The device's PickName, or an app name.
        public string Text;
        public bool On;

        public static Command Pick(DeviceKey key)
        {
            throw new NotImplementedException();
        }

        public static Command Unpick(DeviceKey key)
        {
            throw new NotImplementedException();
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
