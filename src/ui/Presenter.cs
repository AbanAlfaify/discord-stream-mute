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

        // What a screen reader says for the whole panel. "Paused. Paused." is said once.
        public string Spoken
        {
            get { return (Headline.StartsWith(Eyebrow + ".", StringComparison.Ordinal) ? "" : Eyebrow + ". ") + Headline + " " + Sub; }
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

        // Null, or the Voice chat warning. The voice hint is in SpokenName.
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

        // Reads further apart than this are a gap (minimized, or a slow
        // command), and unmuted moments on either side of it do not add up.
        public static readonly TimeSpan ReadGap = TimeSpan.FromMilliseconds(3 * WorldPump.ReadEveryMs);

        private struct Tick
        {
            public bool On;
            public int Command;
        }

        private readonly List<DeviceKey> order = new List<DeviceKey>();
        private readonly HashSet<DeviceKey> top = new HashSet<DeviceKey>();
        private readonly Dictionary<DeviceKey, DeviceSnapshot> last = new Dictionary<DeviceKey, DeviceSnapshot>();
        private readonly HashSet<DeviceKey> present = new HashSet<DeviceKey>();

        // A saved pattern's not-connected row, keyed by the pattern, shown as
        // the remembered device it matched instead of a row of its own.
        private readonly Dictionary<DeviceKey, DeviceKey> aliases = new Dictionary<DeviceKey, DeviceKey>();
        private readonly HashSet<DeviceKey> seenConnected = new HashSet<DeviceKey>();
        private HashSet<string> saved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<DeviceKey, Tick> pending = new Dictionary<DeviceKey, Tick>();
        private readonly Dictionary<DeviceKey, DateTime> notMutedSince = new Dictionary<DeviceKey, DateTime>();
        private readonly HashSet<DeviceKey> notApplied = new HashSet<DeviceKey>();
        private DateTime? lastRead;
        private Tick? startup;
        private bool foldOpen;

        // The first snapshot decides each key's place: on top when picked or
        // Discord has audio there, else in the fold. A key seen later is
        // placed by the same rule, once. A key that disappears keeps its row.
        public void Observe(Snapshot snapshot, DateTime nowUtc)
        {
            present.Clear();
            saved = new HashSet<string>(snapshot.SavedDevices, StringComparer.OrdinalIgnoreCase);
            foreach (DeviceSnapshot reported in snapshot.Devices)
            {
                DeviceSnapshot device = reported;
                DeviceKey remembered, pattern;
                // A saved entry of a device whose row this snapshot shows already.
                if (!last.ContainsKey(device.Key) && aliases.TryGetValue(device.Key, out remembered) && present.Contains(remembered)) continue;
                if (!last.ContainsKey(device.Key) && Remembered(device, out remembered))
                {
                    // Its device's row is in this snapshot already, through its own name.
                    if (present.Contains(remembered)) continue;
                    device = AsRemembered(device, remembered);
                }
                else if (!last.ContainsKey(device.Key) && TakesOver(device, out pattern))
                {
                    // The device gets the wildcard's place, and the wildcard's
                    // row, should it come back, is this device's.
                    order[order.IndexOf(pattern)] = device.Key;
                    if (top.Remove(pattern)) top.Add(device.Key);
                    last.Remove(pattern);
                    aliases[pattern] = device.Key;
                    Tick tick;
                    if (pending.TryGetValue(pattern, out tick))
                    {
                        pending.Remove(pattern);
                        pending[device.Key] = tick;
                    }
                }
                else if (!last.ContainsKey(device.Key))
                {
                    order.Add(device.Key);
                    if (device.Picked || (device.Audio != DiscordAudio.None && device.Audio != DiscordAudio.Unknown)) top.Add(device.Key);
                }
                last[device.Key] = device;
                present.Add(device.Key);
                if (device.Connected)
                {
                    seenConnected.Add(device.Key);
                    Absorb(device.Key);
                }
            }
            // Nothing on top means the fold is all there is: open it, and keep
            // it open when a row joins the top, so no row vanishes by itself.
            if (top.Count == 0 && order.Count > 0) foldOpen = true;

            List<DeviceKey> done = new List<DeviceKey>();
            foreach (KeyValuePair<DeviceKey, Tick> tick in pending)
            {
                if (tick.Value.Command <= snapshot.CommandsDone) done.Add(tick.Key);
            }
            foreach (DeviceKey key in done) pending.Remove(key);
            if (startup.HasValue && startup.Value.Command <= snapshot.CommandsDone) startup = null;

            if (lastRead.HasValue && nowUtc - lastRead.Value > ReadGap) notMutedSince.Clear();
            lastRead = nowUtc;
            notApplied.Clear();
            foreach (DeviceKey key in present)
            {
                DeviceSnapshot device = last[key];
                bool suspect = snapshot.Watcher == WatcherStatus.Muting && device.Picked && device.Connected
                    && (device.Audio == DiscordAudio.NotMuted || device.Audio == DiscordAudio.PartlyMuted) && !pending.ContainsKey(key);
                if (!suspect)
                {
                    notMutedSince.Remove(key);
                    continue;
                }
                DateTime since;
                if (!notMutedSince.TryGetValue(key, out since))
                {
                    notMutedSince[key] = nowUtc;
                }
                else if (nowUtc - since > NotAppliedAfter)
                {
                    notApplied.Add(key);
                }
            }
            foreach (DeviceKey key in new List<DeviceKey>(notMutedSince.Keys))
            {
                if (!present.Contains(key)) notMutedSince.Remove(key);
            }
        }

        // DevicePicker.List gives a saved wildcard that covers no connected
        // device a not-connected row of its own. When that wildcard matches a
        // device the window has shown connected, and that device is gone, it
        // is that device's row. The device may be in this snapshot already,
        // not connected, through a saved entry of its own name.
        private bool Remembered(DeviceSnapshot device, out DeviceKey remembered)
        {
            if (aliases.TryGetValue(device.Key, out remembered)) return !present.Contains(remembered);
            if (device.Connected) return false;
            foreach (DeviceKey key in order)
            {
                if (!seenConnected.Contains(key) || (present.Contains(key) && last[key].Connected)) continue;
                if (Audio.Matches(device.PickName ?? "", last[key].PickName ?? ""))
                {
                    remembered = key;
                    aliases[device.Key] = key;
                    return true;
                }
            }
            return false;
        }

        // The other way round: the window opened while the device was
        // unplugged, so the saved wildcard that covers it has a row of its
        // own, and now the device is connected.
        private bool TakesOver(DeviceSnapshot device, out DeviceKey pattern)
        {
            pattern = new DeviceKey();
            if (!device.Connected) return false;
            foreach (DeviceKey key in order)
            {
                string saved = last[key].PickName ?? "";
                if (present.Contains(key) || last[key].Connected || (saved.IndexOf('*') < 0 && saved.IndexOf('?') < 0)) continue;
                if (!Audio.Matches(saved, device.PickName ?? "")) continue;
                pattern = key;
                return true;
            }
            return false;
        }

        // A connected device that every other not-connected wildcard row it
        // matches stands for, as when settings.txt also names the device, or
        // a second wildcard covers it: those rows go, and come back as its row.
        private void Absorb(DeviceKey key)
        {
            string name = last[key].PickName ?? "";
            foreach (DeviceKey other in new List<DeviceKey>(order))
            {
                if (other.Equals(key) || present.Contains(other)) continue;
                DeviceSnapshot row = last[other];
                string saved = row.PickName ?? "";
                if (row.Connected || (saved.IndexOf('*') < 0 && saved.IndexOf('?') < 0) || !Audio.Matches(saved, name)) continue;
                order.Remove(other);
                top.Remove(other);
                last.Remove(other);
                pending.Remove(other);
                aliases[other] = key;
            }
        }

        private DeviceSnapshot AsRemembered(DeviceSnapshot entry, DeviceKey key)
        {
            DeviceSnapshot known = last[key];
            DeviceSnapshot device = new DeviceSnapshot();
            device.Key = key;
            device.Name = known.Name;
            device.Adapter = known.Adapter;
            device.PickName = known.PickName;
            device.VoiceOutput = known.VoiceOutput;
            device.Picked = entry.Picked;
            device.Connected = entry.Connected;
            device.Audio = entry.Audio;
            device.CoveredBy = entry.CoveredBy;
            return device;
        }

        // The window sent command number `number`. A tick or untick is
        // expected on every row with that pick name, shown or folded away.
        public void Sent(Command command, int number)
        {
            Tick tick = new Tick();
            tick.On = command.Kind == CommandKind.Pick || (command.Kind == CommandKind.StartWithWindows && command.On);
            tick.Command = number;
            if (command.Kind == CommandKind.StartWithWindows) startup = tick;
            if (command.Kind != CommandKind.Pick && command.Kind != CommandKind.Unpick) return;
            foreach (KeyValuePair<DeviceKey, DeviceSnapshot> row in last)
            {
                if (row.Value.PickName == command.Text) pending[row.Key] = tick;
            }
        }

        public bool FoldOpen
        {
            get { return foldOpen; }
        }

        public void SetFold(bool open)
        {
            foldOpen = open;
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

        // A device that is gone is picked while a saved entry covers its name,
        // as the watcher matches it when the device comes back, also an entry
        // saved while it was gone. A saved pattern's own row is picked while
        // that pattern is saved.
        public bool IsPicked(DeviceKey key)
        {
            DeviceSnapshot device = Last(key);
            if (present.Contains(key)) return device.Picked;
            string name = device.PickName ?? "";
            if (name.IndexOf('*') < 0 && name.IndexOf('?') < 0) return Audio.MatchesAny(saved, name);
            foreach (string entry in device.CoveredBy)
            {
                if (saved.Contains(entry)) return true;
            }
            return false;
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

        public static WindowView Present(Snapshot snapshot, RowLedger ledger)
        {
            List<Row> rows = new List<Row>();
            foreach (DeviceKey key in ledger.Order)
            {
                Row row = new Row();
                row.Device = ledger.Last(key);
                bool? wanted = ledger.Wanted(key);
                row.Checked = wanted.HasValue ? wanted.Value : ledger.IsPicked(key);
                row.Connected = ledger.IsPresent(key) && row.Device.Connected;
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
            view.Expanded = ledger.FoldOpen;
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
            // Discord can stay muted where nothing picks it any more, as with a
            // mute Windows kept from before the watcher started. Paused, it can
            // also read muted on a picked device: for a moment as a session
            // opens muted, and until the next pause, a resume or the end of
            // that session when a mute set during the pause, by hand, by
            // --once or by another copy's watcher, stands. A device counts
            // here when any one of Discord's sessions there is muted.
            List<Row> muted = rows.FindAll(delegate(Row r) { return r.Connected && (r.Device.Audio == DiscordAudio.Muted || r.Device.Audio == DiscordAudio.PartlyMuted); });
            List<Row> mutedUnpicked = muted.FindAll(delegate(Row r) { return !r.Checked; });
            int n = picked.Count;
            int c = connected.Count;
            bool paused = s.Watcher == WatcherStatus.Paused;
            bool notEnded = s.CommandProblem != null && s.CommandProblem.Kind == CommandProblemKind.NotEnded;

            ActionView openLog = new ActionView("Open log", Command.Of(CommandKind.OpenLog));
            ActionView pause = new ActionView("Pause muting", Command.Of(CommandKind.Pause));
            ActionView resume = new ActionView("Resume muting", Command.Of(CommandKind.Resume));
            ActionView scan = new ActionView("Try again", Command.Of(CommandKind.ScanNow));

            if (s.Watcher == WatcherStatus.NotRunning)
                return View(StatusKind.NotWorking, "Not working", "Discord Stream Mute is not running.", "Discord is not being muted right now.",
                    new ActionView("Start muting", Command.Of(CommandKind.StartWatcher)), null, openLog);
            // When Try again could not end it, another click would not either.
            if (s.Watcher == WatcherStatus.NotResponding && notEnded)
                return View(StatusKind.NotWorking, "Not working", "Discord Stream Mute is not responding.",
                    "It could not be ended. It may have been started as administrator: run --stop from an administrator terminal, or sign out and in again.", null, null, openLog);
            if (s.Watcher == WatcherStatus.NotResponding)
                return View(StatusKind.NotWorking, "Not working", "Discord Stream Mute is not responding.", "Discord may not be muted right now. Try again restarts it.",
                    new ActionView("Try again", Command.Of(CommandKind.RestartWatcher)), null, openLog);
            if (paused && s.AudioProblem != null)
                return View(StatusKind.NotWorking, "Not working", "The Windows audio service is not responding.",
                    "Muting is paused. When you resume, it starts again as soon as the service is back.", resume, null, openLog);
            if (s.Watcher == WatcherStatus.Failing || s.AudioProblem != null)
                return View(StatusKind.NotWorking, "Not working", "The Windows audio service is not responding.",
                    "Discord may not be muted right now. Muting starts again as soon as the service is back.", scan, null, openLog);
            if (notApplied != null)
                return View(StatusKind.NotWorking, "Not working", "Discord is not muted on " + notApplied.Label + ".", "Windows did not keep the mute.", scan, null, openLog);
            if (s.SettingsProblem != null)
                return View(StatusKind.NotWorking, "Not working", "The settings file cannot be used.", s.SettingsProblem, null, null, openLog);
            if (s.CommandProblem != null && !notEnded)
                return CommandProblemView(s.CommandProblem, rows, paused ? resume : null, paused ? null : pause, openLog);
            if (paused)
                return View(StatusKind.Paused, "Paused", muted.Count == 0 ? "Paused. Discord is not muted anywhere." : "Paused. Discord is still muted on " + Where(muted) + ".",
                    n == 0 ? "Pick playback devices below, then resume."
                    : n == 1 ? "Your playback device will be muted again when you resume, or the next time you sign in."
                    : "Your " + n + " playback devices will be muted again when you resume, or the next time you sign in.",
                    resume, null, null);
            if (n == 0)
                return View(StatusKind.NotSetUp, "Not set up", mutedUnpicked.Count > 0 ? "No playback device is picked." : "Nothing is muted yet.",
                    "Pick the playback devices your stream captures, usually your headphones. Discord stays muted on them from then on.", null, null, null);
            if (voice.Count > 0)
            {
                string name = voice[0].Device.Name;
                int others = connected.FindAll(delegate(Row r) { return !r.Device.VoiceOutput; }).Count;
                return View(StatusKind.CheckThis, "Check this", name + " is picked. You will not hear your call.",
                    others > 0 ? "Discord also stays muted on " + others + " other " + Devices(others) + "."
                    : mutedUnpicked.Count > 0 ? "Discord is also still muted on " + Where(mutedUnpicked) + "."
                    : "Discord is not muted anywhere else.",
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

        private static StatusView CommandProblemView(CommandProblem problem, List<Row> rows, ActionView primary, ActionView secondary, ActionView openLog)
        {
            string name = DeviceLabel(problem.Device, rows);
            if (problem.Kind == CommandProblemKind.StillCovered)
            {
                int count = problem.Patterns.Count;
                string patterns = count == 0 ? "a pattern" : count == 1 ? "the pattern " + problem.Patterns[0] : "the patterns " + List(problem.Patterns);
                return View(StatusKind.CheckThis, "Check this", name + " is still picked.",
                    "It is covered by " + patterns + " in settings.txt. Remove " + (count > 1 ? "those lines" : "that line") + " to unpick it.", primary, secondary, null);
            }
            if (problem.Kind == CommandProblemKind.WatcherBusy && problem.App != null)
                return View(StatusKind.CheckThis, "Check this", problem.App + " is removed.",
                    "Discord Stream Mute was busy and may have muted " + problem.App + " once more. If you cannot hear it, unmute it in the volume mixer.",
                    primary, secondary, null);
            if (problem.Kind == CommandProblemKind.WatcherBusy)
                return View(StatusKind.CheckThis, "Check this", name + " is unpicked.",
                    "Discord Stream Mute was busy and may have muted Discord there once more. If you cannot hear it, unmute Discord in the volume mixer.",
                    primary, secondary, null);
            string reason = (problem.Message ?? "").TrimEnd('.');
            if (problem.Kind == CommandProblemKind.NotUnmuted && problem.App != null)
                return View(StatusKind.CheckThis, "Check this", problem.App + " is removed.", problem.AudioDown
                    ? "Windows audio did not answer, so " + problem.App + " may still be muted. If you cannot hear it once audio is back, unmute it in the volume mixer."
                    : "The unmute did not run (" + reason + "), so " + problem.App + " may still be muted. If you cannot hear it, unmute it in the volume mixer.",
                    primary, secondary, null);
            if (problem.Kind == CommandProblemKind.NotUnmuted)
                return View(StatusKind.CheckThis, "Check this", name + " is unpicked.", problem.AudioDown
                    ? "Windows audio did not answer, so Discord may still be muted there. If you cannot hear it once audio is back, unmute Discord in the volume mixer."
                    : "The unmute did not run (" + reason + "), so Discord may still be muted there. If you cannot hear it, unmute Discord in the volume mixer.",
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

        // "Headphones", or "Headphones (Arctis Nova Pro Wireless)" when another row is also called Headphones.
        private static string DeviceLabel(string fullName, List<Row> rows)
        {
            string name, adapter;
            DeviceSnapshot.SplitName(fullName, out name, out adapter);
            int same = rows.FindAll(delegate(Row r) { return string.Equals(r.Device.Name, name, StringComparison.OrdinalIgnoreCase); }).Count;
            return same > 1 && adapter.Length > 0 ? name + " (" + adapter + ")" : name;
        }

        // "A", "A and B", "A, B and C".
        private static string List(List<string> items)
        {
            if (items.Count < 2) return string.Join("", items.ToArray());
            return string.Join(", ", items.GetRange(0, items.Count - 1).ToArray()) + " and " + items[items.Count - 1];
        }

        // "Headphones (Arctis Nova Pro Wireless)", or "2 playback devices".
        private static string Where(List<Row> rows)
        {
            return rows.Count == 1 ? rows[0].Label : rows.Count + " " + Devices(rows.Count);
        }

        private static string Devices(int count)
        {
            return count == 1 ? "playback device" : "playback devices";
        }

        // The row state table. A ticked row reads Muted only when every one of
        // Discord's sessions there is muted, and one that is not ticked when
        // any one is, as the status counts it.
        private static RowView RowFor(Row row, bool paused, bool audioFailed, bool severalApps)
        {
            DeviceSnapshot d = row.Device;
            RowState state;
            if (!row.Connected) state = RowState.NotConnected;
            else if (audioFailed || d.Audio == DiscordAudio.Unknown) state = row.Checked ? RowState.Unknown : RowState.None;
            else if (d.Audio == DiscordAudio.Muted || (d.Audio == DiscordAudio.PartlyMuted && !row.Checked)) state = RowState.Muted;
            else if (row.Checked && paused) state = RowState.Paused;
            else if (d.Audio == DiscordAudio.NotMuted || d.Audio == DiscordAudio.PartlyMuted) state = RowState.NotMuted;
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
            view.SpokenName = row.Label + (view.CaptionWarns ? ", " + VoiceHint : "") + (view.StateText.Length > 0 ? ", " + view.StateText : "");
            view.SpokenHelp = view.Warning;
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
