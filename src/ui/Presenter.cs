using System;
using System.Collections.Generic;

namespace DiscordStreamMute
{
    internal enum StatusKind { On, CheckThis, Paused, NotSetUp, NotWorking }

    internal sealed class ActionView
    {
        public string Label;
        public Command Command;

        public ActionView(string label, Command command)
        {
            Label = label;
            Command = command;
        }
    }

    internal sealed class StatusView
    {
        public StatusKind Kind;
        public string Eyebrow;
        public string Headline;
        public string Sub;
        public ActionView Primary;
        public ActionView Secondary;
        public ActionView Quiet;

        // What a screen reader says for the whole panel.
        public string Spoken
        {
            get { return Eyebrow + ". " + Headline + " " + Sub; }
        }
    }

    internal enum RowState { None, Muted, NotMuted, Paused, NotConnected, NoAudio, Unknown }

    internal sealed class RowView
    {
        public DeviceKey Key;
        public string PickName;
        public string Name;

        // The adapter, "Discord voice chat plays here", or "" inside a named group.
        public string Caption;

        // Orange caption: the voice output, not picked.
        public bool CaptionWarns;
        public bool Checked;
        public RowState State;
        public string StateText;

        // Null, or the Voice chat warning under the row.
        public string Warning;

        // "Headphones (Arctis Nova Pro Wireless), Muted"
        public string SpokenName;

        // The accessible description: the warning, or the voice hint.
        public string SpokenHelp;

        public bool Same(RowView other)
        {
            return other != null && Key.Equals(other.Key) && PickName == other.PickName && Name == other.Name
                && Caption == other.Caption && CaptionWarns == other.CaptionWarns && Checked == other.Checked
                && State == other.State && StateText == other.StateText && Warning == other.Warning
                && SpokenName == other.SpokenName && SpokenHelp == other.SpokenHelp;
        }
    }

    internal sealed class GroupView
    {
        public string Title;
        public string Count;
        public List<RowView> Rows = new List<RowView>();
    }

    internal sealed class WindowView
    {
        public StatusView Status;

        // Where Discord has audio, plus the picked ones, as the window first saw them.
        public List<RowView> Top = new List<RowView>();

        // "Show all playback devices" or "Show fewer". Null when nothing is folded.
        public string FoldLabel;

        // "7 more" or "".
        public string FoldCount;
        public bool Expanded;

        // Adapters with two or more devices get their own group, then "Other playback devices".
        public List<GroupView> Rest = new List<GroupView>();

        // The first one has no remove button.
        public List<string> Apps = new List<string>();
        public bool StartsWithWindows;

        // "Version 1.2.0"
        public string Version;

        public IEnumerable<RowView> AllRows
        {
            get
            {
                foreach (RowView row in Top) yield return row;
                foreach (GroupView group in Rest)
                {
                    foreach (RowView row in group.Rows) yield return row;
                }
            }
        }
    }

    // Window-session memory that makes "rows never move" structural, and holds
    // the ticks the window has asked for but the world has not confirmed yet.
    internal sealed class RowLedger
    {
        // A picked, connected device that Windows keeps reporting unmuted for
        // longer than this, while the watcher says it is muting, is not applied.
        public static readonly TimeSpan NotAppliedAfter = TimeSpan.FromSeconds(6);

        private struct Tick
        {
            public bool On;
            public int Command;
        }

        private readonly List<DeviceKey> order = new List<DeviceKey>();
        private readonly HashSet<DeviceKey> top = new HashSet<DeviceKey>();
        private readonly Dictionary<DeviceKey, DeviceSnapshot> last = new Dictionary<DeviceKey, DeviceSnapshot>();
        private readonly HashSet<DeviceKey> present = new HashSet<DeviceKey>();
        private readonly Dictionary<DeviceKey, Tick> pending = new Dictionary<DeviceKey, Tick>();
        private readonly Dictionary<DeviceKey, DateTime> notMutedSince = new Dictionary<DeviceKey, DateTime>();
        private readonly HashSet<DeviceKey> notApplied = new HashSet<DeviceKey>();
        private Tick? startup;

        // The first snapshot decides each key's place: on top when picked or
        // Discord has audio there, else in the fold. A key seen later is
        // placed by the same rule, once. A key that disappears keeps its row.
        public void Observe(Snapshot snapshot, DateTime nowUtc)
        {
            present.Clear();
            foreach (DeviceSnapshot device in snapshot.Devices)
            {
                if (!last.ContainsKey(device.Key))
                {
                    order.Add(device.Key);
                    if (device.Picked || device.Audio == DiscordAudio.Muted || device.Audio == DiscordAudio.NotMuted) top.Add(device.Key);
                }
                last[device.Key] = device;
                present.Add(device.Key);
            }

            List<DeviceKey> done = new List<DeviceKey>();
            foreach (KeyValuePair<DeviceKey, Tick> tick in pending)
            {
                if (tick.Value.Command <= snapshot.CommandsDone) done.Add(tick.Key);
            }
            foreach (DeviceKey key in done) pending.Remove(key);
            if (startup.HasValue && startup.Value.Command <= snapshot.CommandsDone) startup = null;

            notApplied.Clear();
            foreach (DeviceSnapshot device in snapshot.Devices)
            {
                bool suspect = snapshot.Watcher == WatcherStatus.Muting && device.Picked && device.Connected
                    && device.Audio == DiscordAudio.NotMuted && !pending.ContainsKey(device.Key);
                if (!suspect)
                {
                    notMutedSince.Remove(device.Key);
                    continue;
                }
                DateTime since;
                if (!notMutedSince.TryGetValue(device.Key, out since))
                {
                    notMutedSince[device.Key] = nowUtc;
                }
                else if (nowUtc - since > NotAppliedAfter)
                {
                    notApplied.Add(device.Key);
                }
            }
            foreach (DeviceKey key in new List<DeviceKey>(notMutedSince.Keys))
            {
                if (!present.Contains(key)) notMutedSince.Remove(key);
            }
        }

        // The window sent command number `command` to tick or untick this row.
        public void Expect(DeviceKey key, bool picked, int command)
        {
            Tick tick = new Tick();
            tick.On = picked;
            tick.Command = command;
            pending[key] = tick;
        }

        public void ExpectStartup(bool on, int command)
        {
            Tick tick = new Tick();
            tick.On = on;
            tick.Command = command;
            startup = tick;
        }

        public IList<DeviceKey> Order
        {
            get { return order.AsReadOnly(); }
        }

        public bool IsTop(DeviceKey key)
        {
            return top.Contains(key);
        }

        // The latest snapshot of the device, or null for a key never seen.
        public DeviceSnapshot Last(DeviceKey key)
        {
            DeviceSnapshot device;
            return last.TryGetValue(key, out device) ? device : null;
        }

        // False for a row that is kept only because the window saw it earlier.
        public bool IsPresent(DeviceKey key)
        {
            return present.Contains(key);
        }

        public bool? Wanted(DeviceKey key)
        {
            Tick tick;
            return pending.TryGetValue(key, out tick) ? tick.On : (bool?)null;
        }

        public bool? WantedStartup
        {
            get { return startup.HasValue ? startup.Value.On : (bool?)null; }
        }

        public bool IsNotApplied(DeviceKey key)
        {
            return notApplied.Contains(key);
        }
    }

    // One pure function from what the window knows to what it shows. Every
    // string in the window is written here.
    internal static class Presenter
    {
        public const string OtherGroup = "Other playback devices";
        public const string VoiceHint = "Discord voice chat plays here";
        public const string VoiceWarning = "Voice chat plays here. While it is picked, you will not hear anyone in your Discord call.";

        // A device row as the presenter sees it, before it becomes a RowView.
        private sealed class Row
        {
            public DeviceSnapshot Device;
            public bool Checked;
            public bool Connected;

            public string Label
            {
                get { return FullName(Device); }
            }
        }

        public static WindowView Present(Snapshot snapshot, RowLedger ledger, bool expanded)
        {
            List<Row> rows = new List<Row>();
            foreach (DeviceKey key in ledger.Order)
            {
                Row row = new Row();
                row.Device = ledger.Last(key);
                bool here = ledger.IsPresent(key);
                bool? wanted = ledger.Wanted(key);
                row.Checked = wanted.HasValue ? wanted.Value : here && row.Device.Picked;
                row.Connected = here && row.Device.Connected;
                rows.Add(row);
            }

            WindowView view = new WindowView();
            view.Status = Status(snapshot, ledger, rows);
            bool paused = snapshot.Watcher == WatcherStatus.Paused;
            bool audioFailed = snapshot.AudioProblem != null;
            bool severalApps = snapshot.Apps.Count > 1;

            List<RowView> rest = new List<RowView>();
            Dictionary<DeviceKey, string> adapters = new Dictionary<DeviceKey, string>();
            foreach (Row row in rows)
            {
                RowView rowView = RowFor(row, paused, audioFailed, severalApps);
                if (ledger.IsTop(row.Device.Key)) view.Top.Add(rowView);
                else
                {
                    rest.Add(rowView);
                    adapters[row.Device.Key] = row.Device.Adapter ?? "";
                }
            }

            view.Rest = Groups(rest, adapters);
            view.Expanded = expanded || (view.Top.Count == 0 && rest.Count > 0);
            if (view.Top.Count > 0 && rest.Count > 0)
            {
                view.FoldLabel = view.Expanded ? "Show fewer" : "Show all playback devices";
                view.FoldCount = view.Expanded ? "" : rest.Count + " more";
            }
            if (!view.Expanded) view.Rest = new List<GroupView>();

            view.Apps = new List<string>(snapshot.Apps);
            bool? startup = ledger.WantedStartup;
            view.StartsWithWindows = startup.HasValue ? startup.Value : snapshot.StartsWithWindows;
            view.Version = "Version " + (snapshot.Version ?? "");
            return view;
        }

        // Null when the draft can be added, or the reason it cannot. `name` is
        // the draft without spaces or ".exe"; empty means there is nothing to add.
        public static string CheckApp(string draft, IList<string> apps, out string name)
        {
            name = (draft ?? "").Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4).Trim();
            foreach (string app in apps)
            {
                if (string.Equals(app, name, StringComparison.OrdinalIgnoreCase)) return app + " is already muted.";
            }
            return null;
        }

        public static string FullName(DeviceSnapshot device)
        {
            return string.IsNullOrEmpty(device.Adapter) ? device.Name : device.Name + " (" + device.Adapter + ")";
        }

        // The status table. The first rule that holds wins. n counts the
        // picked rows, c the picked rows that are connected.
        private static StatusView Status(Snapshot s, RowLedger ledger, List<Row> rows)
        {
            List<Row> picked = rows.FindAll(delegate(Row r) { return r.Checked; });
            List<Row> connected = picked.FindAll(delegate(Row r) { return r.Connected; });
            List<Row> voice = picked.FindAll(delegate(Row r) { return r.Device.VoiceOutput; });
            Row notApplied = rows.Find(delegate(Row r) { return ledger.IsNotApplied(r.Device.Key) && r.Checked; });
            int n = picked.Count;
            int c = connected.Count;
            bool paused = s.Watcher == WatcherStatus.Paused;

            ActionView openLog = new ActionView("Open log", Command.Of(CommandKind.OpenLog));
            ActionView pause = new ActionView("Pause muting", Command.Of(CommandKind.Pause));
            ActionView resume = new ActionView("Resume muting", Command.Of(CommandKind.Resume));
            ActionView scan = new ActionView("Try again", Command.Of(CommandKind.ScanNow));

            if (s.Watcher == WatcherStatus.NotRunning)
                return View(StatusKind.NotWorking, "Not working", "Discord Stream Mute is not running.", "Discord is not being muted right now.",
                    new ActionView("Start muting", Command.Of(CommandKind.StartWatcher)), null, openLog);
            if (s.Watcher == WatcherStatus.NotResponding)
                return View(StatusKind.NotWorking, "Not working", "Discord Stream Mute is not responding.", "Discord may not be muted right now. Try again restarts it.",
                    new ActionView("Try again", Command.Of(CommandKind.RestartWatcher)), null, openLog);
            if (s.Watcher == WatcherStatus.Failing || s.AudioProblem != null)
                return View(StatusKind.NotWorking, "Not working", "The Windows audio service is not responding.",
                    "Discord may not be muted right now. Muting starts again as soon as the service is back.", scan, null, openLog);
            if (notApplied != null)
                return View(StatusKind.NotWorking, "Not working", "Discord is not muted on " + notApplied.Label + ".", "Windows did not keep the mute.", scan, null, openLog);
            if (s.SettingsProblem != null)
                return View(StatusKind.NotWorking, "Not working", "The settings file cannot be used.", s.SettingsProblem, null, null, openLog);
            if (s.CommandProblem != null)
                return CommandProblemView(s.CommandProblem, paused ? resume : null, paused ? null : pause, openLog);
            if (paused)
                return View(StatusKind.Paused, "Paused", "Paused. Discord is not muted anywhere.",
                    n == 0 ? "Pick playback devices below, then resume."
                    : n == 1 ? "Your playback device will be muted again when you resume, or the next time you sign in."
                    : "Your " + n + " playback devices will be muted again when you resume, or the next time you sign in.",
                    resume, null, null);
            if (n == 0)
                return View(StatusKind.NotSetUp, "Not set up", "Nothing is muted yet.",
                    "Pick the playback devices your stream captures, usually your headphones. Discord stays muted on them from then on.", null, null, null);
            if (voice.Count > 0)
            {
                string name = voice[0].Device.Name;
                int others = connected.FindAll(delegate(Row r) { return !r.Device.VoiceOutput; }).Count;
                return View(StatusKind.CheckThis, "Check this", name + " is picked. You will not hear your call.",
                    others == 0 ? "Discord is not muted anywhere else." : "Discord also stays muted on " + others + " other " + Devices(others) + ".",
                    new ActionView("Unpick " + name, Command.Unpick(voice[0].Device.PickName)), pause, null);
            }
            if (c == 0)
                return View(StatusKind.On, "On", n == 1 ? "Your playback device is not connected." : "None of your playback devices are connected.",
                    n == 1 ? "It will be muted again when it comes back." : "They will be muted again when they come back.", null, pause, null);
            List<Row> away = picked.FindAll(delegate(Row r) { return !r.Connected; });
            return View(StatusKind.On, "On", "Discord stays muted on " + c + " " + Devices(c) + ".",
                away.Count == 0 ? "Nothing needs your attention."
                : away.Count == 1 ? away[0].Label + " is not connected. It will be muted again when it comes back."
                : away.Count + " of your playback devices are not connected. They will be muted again when they come back.",
                null, pause, null);
        }

        private static StatusView CommandProblemView(CommandProblem problem, ActionView primary, ActionView secondary, ActionView openLog)
        {
            string device = problem.Device ?? "";
            string name, adapter;
            DeviceSnapshot.SplitName(device, out name, out adapter);
            if (problem.Kind == CommandProblemKind.StillCovered)
            {
                string patterns = problem.Patterns.Count == 1 ? "the pattern " + problem.Patterns[0]
                    : "the patterns " + string.Join(" and ", problem.Patterns.ToArray());
                return View(StatusKind.CheckThis, "Check this", name + " is still picked.",
                    "It is covered by " + patterns + " in settings.txt. Remove that line to unpick it.", primary, secondary, null);
            }
            if (problem.Kind == CommandProblemKind.WatcherBusy)
                return View(StatusKind.CheckThis, "Check this", name + " is unpicked.",
                    "Discord Stream Mute was busy and may have muted Discord there once more. If you cannot hear it, unmute Discord in the volume mixer.",
                    primary, secondary, null);
            return View(StatusKind.CheckThis, "Check this", "That change did not go through.", problem.Message ?? "", primary, secondary, openLog);
        }

        private static StatusView View(StatusKind kind, string eyebrow, string headline, string sub, ActionView primary, ActionView secondary, ActionView quiet)
        {
            StatusView view = new StatusView();
            view.Kind = kind;
            view.Eyebrow = eyebrow;
            view.Headline = headline;
            view.Sub = sub;
            view.Primary = primary;
            view.Secondary = secondary;
            view.Quiet = quiet;
            return view;
        }

        private static string Devices(int count)
        {
            return count == 1 ? "playback device" : "playback devices";
        }

        // The row state table.
        private static RowView RowFor(Row row, bool paused, bool audioFailed, bool severalApps)
        {
            DeviceSnapshot d = row.Device;
            RowState state;
            if (!row.Connected) state = RowState.NotConnected;
            else if (audioFailed || d.Audio == DiscordAudio.Unknown) state = row.Checked ? RowState.Unknown : RowState.None;
            else if (row.Checked && paused) state = RowState.Paused;
            else if (d.Audio == DiscordAudio.Muted) state = RowState.Muted;
            else if (d.Audio == DiscordAudio.NotMuted) state = RowState.NotMuted;
            else state = row.Checked ? RowState.NoAudio : RowState.None;

            RowView view = new RowView();
            view.Key = d.Key;
            view.PickName = d.PickName;
            view.Name = d.Name;
            view.Checked = row.Checked;
            view.State = state;
            view.StateText = StateText(state, severalApps);
            view.CaptionWarns = d.VoiceOutput && !row.Checked;
            view.Caption = view.CaptionWarns ? VoiceHint : d.Adapter ?? "";
            view.Warning = d.VoiceOutput && row.Checked ? VoiceWarning : null;
            view.SpokenName = row.Label + (view.StateText.Length > 0 ? ", " + view.StateText : "");
            view.SpokenHelp = view.Warning ?? (view.CaptionWarns ? VoiceHint : null);
            return view;
        }

        private static string StateText(RowState state, bool severalApps)
        {
            switch (state)
            {
                case RowState.Muted: return "Muted";
                case RowState.NotMuted: return "Not muted";
                case RowState.Paused: return "Paused";
                case RowState.NotConnected: return "Not connected";
                case RowState.NoAudio: return severalApps ? "No audio to mute" : "No Discord audio";
                case RowState.Unknown: return "Unknown";
                default: return "";
            }
        }

        // Rows in the fold, grouped: an adapter shared by two or more rows is
        // a group of its own, in the order the window met it, and the rest
        // share "Other playback devices" at the end.
        private static List<GroupView> Groups(List<RowView> rest, Dictionary<DeviceKey, string> adapters)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (RowView row in rest)
            {
                string adapter = adapters[row.Key];
                int count;
                counts.TryGetValue(adapter, out count);
                counts[adapter] = count + 1;
            }

            List<GroupView> groups = new List<GroupView>();
            Dictionary<string, GroupView> named = new Dictionary<string, GroupView>(StringComparer.OrdinalIgnoreCase);
            GroupView other = new GroupView();
            other.Title = OtherGroup;
            foreach (RowView row in rest)
            {
                string adapter = adapters[row.Key];
                if (adapter.Length == 0 || counts[adapter] < 2)
                {
                    other.Rows.Add(row);
                    continue;
                }
                GroupView group;
                if (!named.TryGetValue(adapter, out group))
                {
                    group = new GroupView();
                    group.Title = adapter;
                    named[adapter] = group;
                    groups.Add(group);
                }
                if (!row.CaptionWarns) row.Caption = "";
                group.Rows.Add(row);
            }
            if (other.Rows.Count > 0) groups.Add(other);
            foreach (GroupView group in groups) group.Count = group.Rows.Count.ToString();
            return groups;
        }
    }
}
