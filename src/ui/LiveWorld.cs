using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace DiscordStreamMute
{
    // The window's world for real: one copy's settings.txt, its watcher, its
    // login entry, and what Windows reports about audio right now. WorldPump
    // calls both methods from its one thread, so the fields need no lock.
    internal sealed class LiveWorld : IWorld
    {
        private readonly Instance instance;
        private readonly string version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

        // What a command did not do, the command, and the facts it is about
        // as the first read after it found them (see Holds).
        private CommandProblem problem;
        private Command problemCommand;
        private string problemFacts;
        private bool factsTaken;

        // The last settings and rows that could be read. They are shown while
        // settings.txt or Windows audio cannot be, so the rows keep their
        // ticks, the way the watcher keeps muting on its last good settings.
        private Settings settings = SettingsFile.Defaults();
        private List<DeviceSnapshot> devices;

        public LiveWorld(Instance instance)
        {
            this.instance = instance;
        }

        public Snapshot Read()
        {
            Snapshot s = new Snapshot();
            s.Version = version;
            s.Watcher = WatcherLink.Send(instance, WatcherRequest.Query);
            // A login entry Windows will not let us read shows as off.
            try { s.StartsWithWindows = LoginEntry.IsOn(instance); }
            catch (Exception) { }

            s.SettingsProblem = ReadSettings();
            s.Apps = new List<string>(settings.Apps);
            s.SavedDevices = new List<string>(settings.Devices);
            try
            {
                // Rows are what Windows says, not what the watcher believes:
                // if the watcher is wrong, the window shows it.
                devices = Rows(DevicePicker.List(settings), Audio.Scan(settings, Audio.ActionReport));
            }
            catch (Exception ex)
            {
                s.AudioProblem = ex.Message;
                devices = RowsWithoutAudio();
            }
            s.Devices = devices;
            if (problem != null && !Holds(s)) problem = null;
            s.CommandProblem = problem;
            return s;
        }

        // The one rule for each kind of notice: whether this read still shows
        // what it says. A notice also ends with the next command, except one
        // about the watcher (see GivesWayTo).
        private bool Holds(Snapshot s)
        {
            switch (problem.Kind)
            {
                case CommandProblemKind.StillCovered:
                    // It tells the user to take the pattern out of settings.txt.
                    return problem.Patterns.Exists(delegate(string pattern)
                    {
                        return s.SavedDevices.Exists(delegate(string saved) { return string.Equals(saved, pattern, StringComparison.OrdinalIgnoreCase); });
                    });
                case CommandProblemKind.WatcherBusy:
                    // It says a pass on the old settings may still mute what
                    // was unpicked or removed. Picked or listed again, it is
                    // over. Not muted there proves nothing: the unmute ran,
                    // and that pass may mute after it.
                    return !PickedAgain(s);
                case CommandProblemKind.NotUnmuted:
                    // It says that what was unpicked or removed may still be
                    // muted. Picked or listed again, or not muted there now,
                    // it is over.
                    return !PickedAgain(s) && !(problem.Device != null && s.Devices.Exists(delegate(DeviceSnapshot row)
                    {
                        return string.Equals(row.PickName, problem.Device, StringComparison.OrdinalIgnoreCase) && row.Audio == DiscordAudio.NotMuted;
                    }));
                case CommandProblemKind.NotEnded:
                    // It is about the watcher: it holds while the watcher's
                    // status is the one the first read found.
                    return Unchanged(Facts(problemCommand, s));
                default:
                    // Failed: the command changed nothing, and why. Once what
                    // the command was about has changed, it is over. A tick or
                    // an app change is about settings.txt and Windows audio, so
                    // only a read that could use both judges it, and once what
                    // the first read could not use can be used, it is over. The
                    // others are about what every read shows.
                    bool aboutTheFile = problemCommand.Kind == CommandKind.Pick || problemCommand.Kind == CommandKind.Unpick
                        || problemCommand.Kind == CommandKind.AddApp || problemCommand.Kind == CommandKind.RemoveApp;
                    bool unusable = s.SettingsProblem != null || s.AudioProblem != null;
                    return Unchanged(aboutTheFile && unusable ? null : Facts(problemCommand, s));
            }
        }

        // Whether the next command's outcome takes the notice's place. One
        // about the watcher gives way only to the next try to start it:
        // until then the watcher's status decides (see Holds).
        private bool GivesWayTo(Command next)
        {
            return problem == null || problem.Kind != CommandProblemKind.NotEnded
                || next.Kind == CommandKind.RestartWatcher || next.Kind == CommandKind.StartWatcher;
        }

        // True while the facts are those the first read after the command
        // found. Null facts are a read that cannot judge: it keeps the notice,
        // and as the first read it makes the next read that can judge end it.
        private bool Unchanged(string facts)
        {
            if (!factsTaken)
            {
                problemFacts = facts;
                factsTaken = true;
                return true;
            }
            return facts == null || facts == problemFacts;
        }

        // What a command was to change, as a read shows it.
        private static string Facts(Command command, Snapshot s)
        {
            switch (command.Kind)
            {
                case CommandKind.Pick:
                case CommandKind.Unpick:
                    return "picked " + Audio.MatchesAny(s.SavedDevices, command.Text);
                case CommandKind.AddApp:
                case CommandKind.RemoveApp:
                    return "listed " + Listed(s.Apps, command.Text);
                case CommandKind.StartWithWindows:
                    return "starts with Windows " + s.StartsWithWindows;
                case CommandKind.OpenLog:
                    // Nothing a read shows: the notice stays until the next command.
                    return "";
                default:
                    // Pause, Resume and each kind of Try again.
                    return "watcher " + s.Watcher;
            }
        }

        // The device or app of an unpick or removal is saved again.
        private bool PickedAgain(Snapshot s)
        {
            return problem.App != null ? Listed(s.Apps, problem.App) : Audio.MatchesAny(s.SavedDevices, problem.Device);
        }

        private static bool Listed(List<string> apps, string app)
        {
            return apps.Exists(delegate(string listed) { return string.Equals(listed, app, StringComparison.OrdinalIgnoreCase); });
        }

        // Null when settings now holds the file's contents. Never writes: a
        // file that is missing, empty or cannot be read keeps the last
        // settings, as the watcher does, and the problem says why. A missing
        // file is started again from them by the next change (see Run).
        private string ReadSettings()
        {
            try
            {
                Settings read;
                string why;
                if (SettingsFile.TryRead(instance.SettingsPath, out read, out why))
                {
                    settings = read;
                    return null;
                }
                return why + ". " + (File.Exists(instance.SettingsPath) ? SettingsFile.FixHint : SettingsFile.MissingHint);
            }
            catch (Exception ex) { return ex.Message; }
        }

        private static List<DeviceSnapshot> Rows(List<DeviceInfo> infos, List<SessionInfo> sessions)
        {
            List<DeviceSnapshot> rows = new List<DeviceSnapshot>();
            foreach (DeviceInfo info in infos)
            {
                DeviceSnapshot row = Row(info.Name);
                row.Picked = info.Picked;
                row.CoveredBy = new List<string>(info.CoveredBy);
                row.Connected = info.Connected;
                row.VoiceOutput = info.VoiceChat;
                row.Audio = AudioOn(info.Id, sessions);

                // Windows can list two devices under one clean name. A pick
                // covers both, so they share a row, and one unmuted session
                // on either makes it "Not muted".
                DeviceSnapshot same = rows.Find(delegate(DeviceSnapshot other) { return other.Key.Equals(row.Key); });
                if (same == null) rows.Add(row);
                else if (row.Audio == DiscordAudio.NotMuted || same.Audio == DiscordAudio.None) same.Audio = row.Audio;
            }
            return rows;
        }

        private static DeviceSnapshot Row(string nameOrPattern)
        {
            DeviceSnapshot row = new DeviceSnapshot();
            row.Key = DeviceKey.FromName(nameOrPattern);
            row.PickName = nameOrPattern;
            DeviceSnapshot.SplitName(nameOrPattern, out row.Name, out row.Adapter);
            return row;
        }

        // Over every session of the apps to mute on the device, as the watcher
        // counts them: one that is not muted is enough.
        private static DiscordAudio AudioOn(string deviceId, List<SessionInfo> sessions)
        {
            DiscordAudio audio = DiscordAudio.None;
            foreach (SessionInfo session in sessions)
            {
                if (session.DeviceId != deviceId || !session.TargetApp) continue;
                if (!session.Muted) return DiscordAudio.NotMuted;
                audio = DiscordAudio.Muted;
            }
            return audio;
        }

        // Windows audio did not answer. The rows it last gave stay, or the
        // saved devices when it never answered, with the picks as settings.txt
        // has them now and the audio unknown.
        private List<DeviceSnapshot> RowsWithoutAudio()
        {
            List<DeviceSnapshot> rows = new List<DeviceSnapshot>();
            if (devices != null)
            {
                foreach (DeviceSnapshot last in devices) rows.Add(RowWithoutAudio(last.PickName, last.Connected, last.VoiceOutput));
            }
            else
            {
                // Whether these are connected is not known. Connected makes
                // the row read "Unknown" and not "Not connected". A pattern
                // gets no row: its key is not the key of a device it covers,
                // so once audio answers it would stay beside that device's
                // row as one that is not connected.
                foreach (string saved in settings.Devices)
                {
                    if (saved.IndexOf('*') >= 0 || saved.IndexOf('?') >= 0) continue;
                    rows.Add(RowWithoutAudio(saved, true, DevicePicker.IsVoiceChat(saved)));
                }
            }
            return rows;
        }

        // A new row each time: a snapshot the window already has is never changed.
        private DeviceSnapshot RowWithoutAudio(string pickName, bool connected, bool voiceOutput)
        {
            DeviceSnapshot row = Row(pickName);
            row.Connected = connected;
            row.VoiceOutput = voiceOutput;
            row.CoveredBy = settings.Devices.FindAll(delegate(string saved) { return Audio.Matches(saved, pickName); });
            row.Picked = row.CoveredBy.Count > 0;
            row.Audio = DiscordAudio.Unknown;
            return row;
        }

        public void Do(Command command)
        {
            CommandProblem found;
            try { found = Run(command); }
            catch (Exception ex)
            {
                found = new CommandProblem();
                found.Kind = CommandProblemKind.Failed;
                found.Message = ex.Message;
            }
            if (!GivesWayTo(command)) return;
            problem = found;
            problemCommand = command;
            problemFacts = null;
            factsTaken = false;
            if (problem == null) return;
            if (command.Kind == CommandKind.Pick || command.Kind == CommandKind.Unpick) problem.Device = command.Text;
            if (command.Kind == CommandKind.AddApp || command.Kind == CommandKind.RemoveApp) problem.App = command.Text;
        }

        // A watcher that is not there to pause, resume or scan is not a
        // problem of the command: the next snapshot's status says so.
        private CommandProblem Run(Command command)
        {
            switch (command.Kind)
            {
                case CommandKind.Pick:
                case CommandKind.Unpick:
                case CommandKind.AddApp:
                case CommandKind.RemoveApp:
                case CommandKind.StartWatcher:
                case CommandKind.RestartWatcher:
                    // While settings.txt is missing, a change, and a watcher
                    // that would start one with nothing picked, start it from
                    // what the window shows, so no other row changes.
                    SettingsFile.CreateIfMissing(instance, settings);
                    break;
            }
            switch (command.Kind)
            {
                case CommandKind.Pick: return ProblemOf(DevicePicker.SetPicked(instance, command.Text, true));
                case CommandKind.Unpick: return ProblemOf(DevicePicker.SetPicked(instance, command.Text, false));
                case CommandKind.AddApp: return ProblemOf(AppPicker.SetPicked(instance, command.Text, true));
                case CommandKind.RemoveApp: return ProblemOf(AppPicker.SetPicked(instance, command.Text, false));
                case CommandKind.Pause:
                    WatcherStatus after = WatcherLink.Send(instance, WatcherRequest.Pause);
                    if (after == WatcherStatus.Muting || after == WatcherStatus.Failing)
                    {
                        throw new InvalidOperationException("Windows did not unmute everything, so muting was not paused. The log says what stayed muted.");
                    }
                    break;
                case CommandKind.Resume: WatcherLink.Send(instance, WatcherRequest.Resume); break;
                case CommandKind.ScanNow: Recovery.TryAgain(instance, RecoveryProblem.Audio); break;
                case CommandKind.StartWatcher: Recovery.TryAgain(instance, RecoveryProblem.WatcherStopped); break;
                case CommandKind.RestartWatcher:
                    if (Recovery.TryAgain(instance, RecoveryProblem.WatcherHung)) break;
                    CommandProblem notEnded = new CommandProblem();
                    notEnded.Kind = CommandProblemKind.NotEnded;
                    return notEnded;
                case CommandKind.StartWithWindows: LoginEntry.Set(instance, command.On); break;
                case CommandKind.OpenLog: OpenLog(); break;
            }
            return null;
        }

        // Null when the pick did what was asked. Picking what is picked
        // already, or unpicking what is not, is done too.
        private static CommandProblem ProblemOf(PickResult result)
        {
            CommandProblem found = new CommandProblem();
            if (result.Outcome == PickOutcome.StillCovered)
            {
                found.Kind = CommandProblemKind.StillCovered;
                found.Patterns = new List<string>(result.CoveredBy);
            }
            else if (result.UnmuteFailure != null)
            {
                found.Kind = CommandProblemKind.NotUnmuted;
                found.Message = result.UnmuteFailure.Message;
                found.AudioDown = Audio.DidNotAnswer(result.UnmuteFailure);
            }
            else if (result.WatcherBusy) found.Kind = CommandProblemKind.WatcherBusy;
            else return null;
            return found;
        }

        private void OpenLog()
        {
            // Nothing has been logged before the first watcher starts.
            if (!File.Exists(instance.LogPath)) File.WriteAllText(instance.LogPath, "");
            ProcessStartInfo info = new ProcessStartInfo(instance.LogPath);
            info.UseShellExecute = true;
            using (Process.Start(info)) { }
        }
    }
}
