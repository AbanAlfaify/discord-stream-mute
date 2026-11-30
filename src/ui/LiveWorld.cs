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

        // Stays until the next command.
        private CommandProblem problem;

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
            if (StillCoveredIsOver()) problem = null;
            s.CommandProblem = problem;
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
            return s;
        }

        // "Still picked" tells the user to take the pattern out of
        // settings.txt. Once they have, the notice has done its work.
        private bool StillCoveredIsOver()
        {
            if (problem == null || problem.Kind != CommandProblemKind.StillCovered) return false;
            return !problem.Patterns.Exists(delegate(string pattern)
            {
                return settings.Devices.Exists(delegate(string saved) { return string.Equals(saved, pattern, StringComparison.OrdinalIgnoreCase); });
            });
        }

        // Null when settings now holds the file's contents.
        private string ReadSettings()
        {
            try
            {
                if (!File.Exists(instance.SettingsPath))
                {
                    settings = SettingsFile.Load(instance);
                    return null;
                }
                Settings read;
                string why;
                if (!SettingsFile.TryRead(instance.SettingsPath, out read, out why)) return why + ". " + SettingsFile.FixHint;
                settings = read;
                return null;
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
                // the row read "Unknown" and not "Not connected".
                foreach (string saved in settings.Devices) rows.Add(RowWithoutAudio(saved, true, DevicePicker.IsVoiceChat(saved)));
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
            try { problem = Run(command); }
            catch (Exception ex)
            {
                problem = new CommandProblem();
                problem.Kind = CommandProblemKind.Failed;
                problem.Message = ex.Message;
            }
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
                case CommandKind.RestartWatcher: Recovery.TryAgain(instance, RecoveryProblem.WatcherHung); break;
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
            else if (result.UnmuteProblem != null)
            {
                found.Kind = CommandProblemKind.NotUnmuted;
                found.Message = result.UnmuteProblem;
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
