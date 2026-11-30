using System;
using System.Collections.Generic;

namespace DiscordStreamMute.Tests
{
    // The two tables of the design, the fold and the ledger, checked against
    // the copy of the C artboards. Expected strings are written out, never
    // computed by the code under test.
    internal static partial class PresenterTests
    {
        private static int failures;
        private static int checks;
        private static string current;

        public static int Run()
        {
            Test("first run is Not set up", FirstRun);
            Test("on", On);
            Test("a picked device not connected", NotConnected);
            Test("on with none connected", NoneConnected);
            Test("one picked device, not connected", OneNotConnected);
            Test("Voice chat picked", VoiceChat);
            Test("paused", Paused);
            Test("paused with one or no devices", PausedCounts);
            Test("paused while a device that is not picked is still muted", PausedWhileUnpickedStillMuted);
            Test("paused while a picked device is still muted", PausedWhilePickedStillMuted);
            Test("a device where one of Discord's two sessions is muted, picked or not, muting or paused", PartlyMutedDevice);
            Test("not running", NotRunning);
            Test("not responding", NotResponding);
            Test("audio failing", AudioFailing);
            Test("settings unreadable", SettingsUnreadable);
            Test("a command problem: StillCovered", StillCovered);
            Test("a command problem: watcher busy on a device and on an app, and a failed command", OtherCommandProblems);
            Test("several apps", SeveralApps);
            Test("the fold and its groups", Fold);
            Test("the fold opens when nothing is on top", FoldOpensWhenTopEmpty);
            Test("rows keep their place across ticks", RowsNeverMove);
            Test("a picked device that disconnects keeps its row", DisconnectKeepsRow);
            Test("an unplugged, unpicked device stays as Not connected", VanishedRowStays);
            Test("a device plugged in later is placed once", LatePlacement);
            Test("pending ticks clear only on a newer snapshot", PendingTicks);
            Test("the Start with Windows switch follows the click", PendingStartup);
            Test("not applied after six seconds", NotApplied);
            Test("app names", AppNames);
            Test("device names", Names);
            Test("a device under a shared pattern stays picked when unplugged", SharedPatternUnplugged);
            Test("a device under its own wildcard keeps its row when unplugged", WildcardUnplugged);
            Test("a wildcard's own row becomes the device it picks once that is plugged in", WildcardPluggedInLater);
            Test("a headset saved by its name and a wildcard, or by two wildcards, is one row once plugged in", WildcardsPluggedInLater);
            Test("a headset saved by its name and a wildcard, or by two wildcards, is one row once unplugged after the window opened", WildcardsUnpluggedAfterOpening);
            Test("a wildcard saved while two headsets it covers are unplugged ticks both, in either order", WildcardSavedWhileAway);
            Test("the fold that opened itself stays open when a row joins the top", FoldStaysOpen);
            Test("a gap in reading restarts the not-applied clock", NotAppliedAfterGap);
            Test("an audio problem while paused keeps Resume muting", AudioProblemWhilePaused);
            Test("the Paused status says Paused once", SpokenOnce);
            Test("a click on a row in the closed fold is pending too", PendingInClosedFold);
            Test("closing runs a command clicked during a Read", PumpCloseRunsQueued);
            Test("closing waits for a running command and the ones behind it", PumpCloseWaitsForRunningCommand);
            Test("a double click on a status button runs once", PumpDropsDoubleClick);
            Test("nothing picked while Discord is still muted somewhere", NothingPickedWhileMuted);
            Test("LiveWorld: a tick while Windows audio fails", WorldPickWhileAudioFails);
            Test("LiveWorld: an app removal while Windows audio fails after the save", WorldRemoveAppWhileAudioFails);
            Test("LiveWorld: an unpick while Windows audio fails after the save", WorldUnpickWhileAudioFails);
            Test("LiveWorld: an unpick or removal whose unmute may not open the pass lock", WorldUnmuteThatCannotOpenThePassLock);
            Test("LiveWorld: a failed tick is not shown once settings.txt is fixed", WorldFailedPickOutlivesItsCause);
            Test("LiveWorld: a read that cannot use audio or settings.txt neither keeps nor ends a failed tick's notice", WorldFailedPickSurvivesABadRead);
            Test("LiveWorld: an unpick or removal that may still be muted is not shown once it is picked again", WorldNotUnmutedEndsWhenPickedAgain);
            Test("LiveWorld: an unpick that may still be muted is not shown once the row reads Not muted", WorldNotUnmutedEndsWhenNotMuted);
            Test("LiveWorld: an unpick that met a busy watcher is not shown once it is picked again", WorldWatcherBusyEndsWhenPickedAgain);
            Test("LiveWorld: a refused pause is not shown once the watcher is paused", WorldFailedPauseOutlivesItsCause);
            Test("LiveWorld: a refused pause is still shown after a read that could not use audio or settings.txt", WorldFailedPauseSurvivesABadRead);
            Test("LiveWorld: a tick that fails while settings.txt is missing starts no file", WorldFailedPickStartsNoFile);
            Test("LiveWorld: a saved wildcard when audio fails on the first read", WorldWildcardWhileAudioFailsAtOpen);
            Test("LiveWorld: Try again on a watcher it cannot end", WorldWatcherThatCannotBeEnded);
            Test("LiveWorld: settings.txt deleted while the window is open", WorldDeletedSettings);
            Test("LiveWorld: every change while settings.txt is missing starts from what the window shows", WorldChangesWhileSettingsMissing);

            Console.WriteLine();
            Console.WriteLine(failures == 0 ? "All " + checks + " checks passed." : failures + " of " + checks + " checks failed.");
            return failures == 0 ? 0 : 1;
        }

        private static void Test(string name, Action body)
        {
            current = name;
            int before = failures;
            try { body(); }
            catch (Exception ex) { Fail("threw " + ex); }
            Console.WriteLine((failures == before ? "pass  " : "FAIL  ") + name);
        }

        private static void Fail(string message)
        {
            failures++;
            Console.WriteLine("      " + current + ": " + message);
        }

        private static void Equal<T>(T expected, T actual, string what)
        {
            checks++;
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) Fail(what + ": expected \"" + expected + "\", got \"" + actual + "\"");
        }

        private static void True(bool condition, string what)
        {
            checks++;
            if (!condition) Fail(what);
        }

        private static WindowView Show(FixtureWorld world, RowLedger ledger, bool expanded)
        {
            Snapshot s = world.Read();
            if (expanded) ledger.SetFold(true);
            ledger.Observe(s, DateTime.UtcNow);
            return Presenter.Present(s, ledger);
        }

        private static WindowView Show(string fixture)
        {
            return Show(FixtureWorld.Create(fixture), new RowLedger(), false);
        }

        private static void Status(WindowView v, string eyebrow, string headline, string sub, string primary, string secondary, string quiet)
        {
            Equal(eyebrow, v.Status.Eyebrow, "eyebrow");
            Equal(headline, v.Status.Headline, "headline");
            Equal(sub, v.Status.Sub, "sub");
            Equal(primary, v.Status.Primary == null ? null : v.Status.Primary.Label, "primary button");
            Equal(secondary, v.Status.Secondary == null ? null : v.Status.Secondary.Label, "secondary button");
            Equal(quiet, v.Status.Quiet == null ? null : v.Status.Quiet.Label, "quiet button");
        }

        // "Name|Caption|checked|State text" for each top row, in order.
        private static void TopRows(WindowView v, params string[] rows)
        {
            List<string> actual = new List<string>();
            foreach (RowView r in v.Top) actual.Add(r.Name + "|" + r.Caption + "|" + (r.Checked ? "x" : "-") + "|" + r.StateText);
            Equal(string.Join("; ", rows), string.Join("; ", actual.ToArray()), "top rows");
        }

        private static RowView Row(WindowView v, string spokenStart)
        {
            foreach (RowView r in v.AllRows)
            {
                if (r.SpokenName.StartsWith(spokenStart, StringComparison.Ordinal)) return r;
            }
            throw new InvalidOperationException("no row " + spokenStart);
        }

        private static void FirstRun()
        {
            WindowView v = Show("first-run");
            Equal(StatusKind.NotSetUp, v.Status.Kind, "kind");
            Status(v, "Not set up", "Nothing is muted yet.",
                "Pick the playback devices your stream captures, usually your headphones. Discord stays muted on them from then on.", null, null, null);
            TopRows(v,
                "StreamApps|Elgato Virtual Audio|-|Not muted",
                "Voice chat|Discord voice chat plays here|-|Not muted",
                "Headphones|Arctis Nova Pro Wireless|-|Not muted",
                "Headphones|Elgato Wave:XLR|-|Not muted",
                "Elgato Wave:XLR|Elgato Virtual Audio|-|Not muted");
            True(v.Top[1].CaptionWarns, "the unpicked Voice chat caption warns");
            Equal(null, v.Top[1].Warning, "no inline warning while Voice chat is not picked");
            Equal("Show all playback devices", v.FoldLabel, "fold label");
            Equal("7 more", v.FoldCount, "fold count");
        }

        private static void On()
        {
            WindowView v = Show("on");
            Equal(StatusKind.On, v.Status.Kind, "kind");
            Status(v, "On", "Discord stays muted on 3 playback devices.", "Nothing needs your attention.", null, "Pause muting", null);
            Equal(CommandKind.Pause, v.Status.Secondary.Command.Kind, "Pause muting pauses");
            TopRows(v,
                "StreamApps|Elgato Virtual Audio|-|Not muted",
                "Voice chat|Discord voice chat plays here|-|Not muted",
                "Headphones|Arctis Nova Pro Wireless|x|Muted",
                "Headphones|Elgato Wave:XLR|x|Muted",
                "Elgato Wave:XLR|Elgato Virtual Audio|x|Muted");
            Equal(RowState.Muted, v.Top[2].State, "picked and muted row state");
            Equal(new List<string> { "Discord" }, v.Apps, "apps", true);
            True(v.StartsWithWindows, "starts with Windows");
            Equal("Version 1.2.0", v.Version, "footer");
        }

        private static void Equal(List<string> expected, List<string> actual, string what, bool list)
        {
            Equal(string.Join(", ", expected.ToArray()), string.Join(", ", actual.ToArray()), what);
        }

        private static void NotConnected()
        {
            WindowView v = Show("not-connected");
            Status(v, "On", "Discord stays muted on 2 playback devices.",
                "Headphones (Arctis Nova Pro Wireless) is not connected. It will be muted again when it comes back.", null, "Pause muting", null);
            RowView arctis = Row(v, "Headphones (Arctis");
            True(arctis.Checked, "the not connected device stays ticked");
            Equal("Not connected", arctis.StateText, "its state");
            Equal(RowState.NotConnected, arctis.State, "its row state");
        }

        private static void NoneConnected()
        {
            WindowView v = Show("none-connected");
            Equal(StatusKind.On, v.Status.Kind, "kind");
            Status(v, "On", "None of your playback devices are connected.", "They will be muted again when they come back.", null, "Pause muting", null);
            Equal(3, v.Top.Count, "the three picked rows are on top");
            foreach (RowView r in v.Top) Equal("Not connected", r.StateText, r.Name + " state");
        }

        private static void OneNotConnected()
        {
            FixtureWorld world = FixtureWorld.Create("not-connected");
            world.Model.Devices.ForEach(delegate(DeviceSnapshot d) { if (d.PickName != FixtureWorld.Arctis) d.Picked = false; });
            WindowView v = Show(world, new RowLedger(), false);
            Status(v, "On", "Your playback device is not connected.", "It will be muted again when it comes back.", null, "Pause muting", null);
        }

        private static void VoiceChat()
        {
            WindowView v = Show("voice-chat");
            Equal(StatusKind.CheckThis, v.Status.Kind, "kind");
            Status(v, "Check this", "Voice chat is picked. You will not hear your call.",
                "Discord also stays muted on 3 other playback devices.", "Unpick Voice chat", "Pause muting", null);
            Equal(CommandKind.Unpick, v.Status.Primary.Command.Kind, "the primary button unpicks");
            Equal(FixtureWorld.VoiceChat, v.Status.Primary.Command.Text, "it unpicks Voice chat by its pick name");
            RowView voice = Row(v, "Voice chat");
            True(voice.Checked, "Voice chat is ticked");
            Equal("Elgato Virtual Audio", voice.Caption, "a picked Voice chat shows its adapter");
            False(voice.CaptionWarns, "the caption no longer warns");
            Equal("Voice chat plays here. While it is picked, you will not hear anyone in your Discord call.", voice.Warning, "inline warning");
            Equal(voice.Warning, voice.SpokenHelp, "the warning is the accessible description");

            Equal("Discord is not muted anywhere else.", Show(VoiceChatAlone(), new RowLedger(), false).Status.Sub, "voice chat alone");
        }

        // Voice chat is the only picked device, and the others were unpicked, so Discord is not muted on them.
        private static FixtureWorld VoiceChatAlone()
        {
            FixtureWorld alone = FixtureWorld.Create("voice-chat");
            alone.Model.Devices.ForEach(delegate(DeviceSnapshot d)
            {
                if (d.VoiceOutput) return;
                d.Picked = false;
                if (d.Audio == DiscordAudio.Muted) d.Audio = DiscordAudio.NotMuted;
            });
            return alone;
        }

        private static void False(bool condition, string what)
        {
            True(!condition, what);
        }

        private static void Paused()
        {
            WindowView v = Show("paused");
            Equal(StatusKind.Paused, v.Status.Kind, "kind");
            Status(v, "Paused", "Paused. Discord is not muted anywhere.",
                "Your 3 playback devices will be muted again when you resume, or the next time you sign in.", "Resume muting", null, null);
            TopRows(v,
                "StreamApps|Elgato Virtual Audio|-|Not muted",
                "Voice chat|Discord voice chat plays here|-|Not muted",
                "Headphones|Arctis Nova Pro Wireless|x|Paused",
                "Headphones|Elgato Wave:XLR|x|Paused",
                "Elgato Wave:XLR|Elgato Virtual Audio|x|Paused");
        }

        // Pausing unmutes only what is picked. A device that was dropped from settings.txt can still read Muted.
        private static void PausedWhileUnpickedStillMuted()
        {
            FixtureWorld world = FixtureWorld.Create("paused");
            world.Model.Devices.Find(delegate(DeviceSnapshot d) { return d.PickName == FixtureWorld.StreamApps; }).Audio = DiscordAudio.Muted;
            WindowView v = Show(world, new RowLedger(), false);
            Status(v, "Paused", "Paused. Discord is still muted on StreamApps (Elgato Virtual Audio).",
                "Your 3 playback devices will be muted again when you resume, or the next time you sign in.", "Resume muting", null, null);
            Equal("Muted", Row(v, "StreamApps").StateText, "the row says the same");

            FixtureWorld alone = VoiceChatAlone();
            alone.Model.Devices.Find(delegate(DeviceSnapshot d) { return d.PickName == FixtureWorld.StreamApps; }).Audio = DiscordAudio.Muted;
            Equal("Discord is also still muted on StreamApps (Elgato Virtual Audio).", Show(alone, new RowLedger(), false).Status.Sub, "Voice chat alone while another device is still muted");
        }

        // Paused, the watcher unmutes Discord on the picked devices. A picked row that still reads Muted, for the
        // moment before the watcher gets to a session that opened muted, or when Windows refuses, says Muted.
        private static void PausedWhilePickedStillMuted()
        {
            FixtureWorld world = FixtureWorld.Create("paused");
            Find(world, FixtureWorld.Arctis).Audio = DiscordAudio.Muted;
            WindowView v = Show(world, new RowLedger(), false);
            Status(v, "Paused", "Paused. Discord is still muted on Headphones (Arctis Nova Pro Wireless).",
                "Your 3 playback devices will be muted again when you resume, or the next time you sign in.", "Resume muting", null, null);
            Equal("Muted", Row(v, "Headphones (Arctis").StateText, "the picked row that reads Muted says Muted, not Paused");
            Equal("Paused", Row(v, "Headphones (Elgato").StateText, "a picked row that is not muted says Paused");

            Find(world, FixtureWorld.StreamApps).Audio = DiscordAudio.Muted;
            Equal("Paused. Discord is still muted on 2 playback devices.", Show(world, new RowLedger(), false).Status.Headline, "picked and unpicked rows that read Muted are counted together");
        }

        // Two of Discord's sessions on one device, one muted and one not, as when Windows muted one of two that
        // opened together again, or a mute set on one of them stands. The row comes from LiveWorld.Rows over those
        // sessions. Discord is still muted there, and it is muted there only once both are.
        private static void PartlyMutedDevice()
        {
            const string xlr = "Headphones (Elgato Wave:XLR)";
            foreach (bool picked in new[] { false, true })
            {
                foreach (WatcherStatus watcher in new[] { WatcherStatus.Muting, WatcherStatus.Paused })
                {
                    DeviceInfo info = new DeviceInfo();
                    info.Id = "xlr";
                    info.Name = xlr;
                    info.Connected = true;
                    if (picked) info.CoveredBy.Add(xlr);
                    List<SessionInfo> sessions = new List<SessionInfo>();
                    foreach (bool muted in new[] { true, false })
                    {
                        SessionInfo session = new SessionInfo();
                        session.DeviceId = info.Id;
                        session.TargetApp = true;
                        session.Muted = muted;
                        sessions.Add(session);
                    }
                    Snapshot s = new Snapshot();
                    s.Watcher = watcher;
                    s.Devices = LiveWorld.Rows(new List<DeviceInfo> { info }, sessions);
                    if (picked) s.SavedDevices.Add(xlr);
                    s.Apps.Add("Discord");
                    RowLedger ledger = new RowLedger();
                    DateTime t = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
                    ledger.Observe(s, t);
                    WindowView v = Presenter.Present(s, ledger);
                    string what = (picked ? "picked" : "not picked") + " and " + (watcher == WatcherStatus.Paused ? "paused" : "muting");
                    string row = Row(v, xlr).StateText;
                    if (watcher == WatcherStatus.Paused)
                    {
                        Equal("Paused. Discord is still muted on Headphones (Elgato Wave:XLR).", v.Status.Headline, what);
                        Equal(picked ? "Paused" : "Muted", row, what + ", the row");
                    }
                    else if (!picked)
                    {
                        Equal("No playback device is picked.", v.Status.Headline, what);
                        Equal("Muted", row, what + ", the row");
                    }
                    else
                    {
                        Equal("Not muted", row, what + ", the row");
                        for (int i = 1; i <= 7; i++) ledger.Observe(s, t.AddSeconds(i));
                        Equal("Discord is not muted on Headphones (Elgato Wave:XLR).", Presenter.Present(s, ledger).Status.Headline, what + ", after 7 s");
                    }
                }
            }
        }

        private static void PausedCounts()
        {
            FixtureWorld one = FixtureWorld.Create("paused");
            one.Model.Devices.ForEach(delegate(DeviceSnapshot d) { d.Picked = d.PickName == FixtureWorld.Arctis; });
            Equal("Your playback device will be muted again when you resume, or the next time you sign in.", Show(one, new RowLedger(), false).Status.Sub, "one device");
            FixtureWorld none = FixtureWorld.Create("paused");
            none.Model.Devices.ForEach(delegate(DeviceSnapshot d) { d.Picked = false; });
            WindowView v = Show(none, new RowLedger(), false);
            Equal("Paused", v.Status.Eyebrow, "paused wins over not set up");
            Equal("Pick playback devices below, then resume.", v.Status.Sub, "no devices");
        }

        private static void NotRunning()
        {
            WindowView v = Show("not-running");
            Equal(StatusKind.NotWorking, v.Status.Kind, "kind");
            Status(v, "Not working", "Discord Stream Mute is not running.", "Discord is not being muted right now.", "Start muting", null, "Open log");
            Equal(CommandKind.StartWatcher, v.Status.Primary.Command.Kind, "Start muting starts the watcher");
            Equal(CommandKind.OpenLog, v.Status.Quiet.Command.Kind, "Open log opens the log");
        }

        private static void NotResponding()
        {
            WindowView v = Show("not-responding");
            Status(v, "Not working", "Discord Stream Mute is not responding.", "Discord may not be muted right now. Try again restarts it.", "Try again", null, "Open log");
            Equal(CommandKind.RestartWatcher, v.Status.Primary.Command.Kind, "a hung watcher is restarted, not started");

            FixtureWorld stuck = FixtureWorld.Create("not-responding");
            stuck.Model.CommandProblem = new CommandProblem();
            stuck.Model.CommandProblem.Kind = CommandProblemKind.NotEnded;
            Status(Show(stuck, new RowLedger(), false), "Not working", "Discord Stream Mute is not responding.",
                "It could not be ended. It may have been started as administrator: run --stop from an administrator terminal, or sign out and in again.",
                null, null, "Open log");
        }

        private static void AudioFailing()
        {
            FixtureWorld open = FixtureWorld.Create("audio-failing");
            RowLedger ledger = new RowLedger();
            Equal("On", Show(open, ledger, false).Status.Eyebrow, "the window opens while muting works");
            WindowView failed = Show(open, ledger, false);
            Status(failed, "Not working", "The Windows audio service is not responding.",
                "Discord may not be muted right now. Muting starts again as soon as the service is back.", "Try again", null, "Open log");
            TopRows(failed,
                "StreamApps|Elgato Virtual Audio|-|",
                "Voice chat|Discord voice chat plays here|-|",
                "Headphones|Arctis Nova Pro Wireless|x|Unknown",
                "Headphones|Elgato Wave:XLR|x|Unknown",
                "Elgato Wave:XLR|Elgato Virtual Audio|x|Unknown");

            WindowView v = Show("audio-failing-at-open");
            Status(v, "Not working", "The Windows audio service is not responding.",
                "Discord may not be muted right now. Muting starts again as soon as the service is back.", "Try again", null, "Open log");
            Equal(CommandKind.ScanNow, v.Status.Primary.Command.Kind, "Try again rescans");
            TopRows(v,
                "Headphones|Arctis Nova Pro Wireless|x|Unknown",
                "Headphones|Elgato Wave:XLR|x|Unknown",
                "Elgato Wave:XLR|Elgato Virtual Audio|x|Unknown");

            FixtureWorld failing = FixtureWorld.Create("on");
            failing.Model.Watcher = WatcherStatus.Failing;
            Equal("The Windows audio service is not responding.", Show(failing, new RowLedger(), false).Status.Headline, "a failing watcher");
        }

        private static void SettingsUnreadable()
        {
            WindowView v = Show("settings-unreadable");
            Status(v, "Not working", "The settings file cannot be used.",
                "settings.txt is empty. Fix it, or delete it and pick a device to start a new one.", null, null, "Open log");
            Status(Show("settings-missing"), "Not working", "The settings file cannot be used.",
                "settings.txt does not exist. Put it back, or tick or untick a device or change the apps here, and a new one starts with what this window shows.", null, null, "Open log");
            Status(Show("not-ended"), "Not working", "Discord Stream Mute is not responding.",
                "It could not be ended. It may have been started as administrator: run --stop from an administrator terminal, or sign out and in again.", null, null, "Open log");
        }

        private static void StillCovered()
        {
            FixtureWorld world = FixtureWorld.Create("on");
            world.CoveringPattern = "Headphones (*)";
            world.Covered.Add(FixtureWorld.Arctis);
            RowLedger ledger = new RowLedger();
            Show(world, ledger, false);
            world.Do(Command.Unpick(FixtureWorld.Arctis));
            WindowView v = Show(world, ledger, false);
            Equal(StatusKind.CheckThis, v.Status.Kind, "kind");
            Status(v, "Check this", "Headphones (Arctis Nova Pro Wireless) is still picked.",
                "It is covered by the pattern Headphones (*) in settings.txt. Remove that line to unpick it.", null, "Pause muting", null);

            FixtureWorld many = FixtureWorld.Create("still-covered");
            many.Model.CommandProblem.Patterns.Add("*Arctis*");
            many.Model.CommandProblem.Patterns.Add("*Wireless)");
            Equal("It is covered by the patterns Headphones (*), *Arctis* and *Wireless) in settings.txt. Remove those lines to unpick it.",
                Show(many, new RowLedger(), false).Status.Sub, "several patterns");
            FixtureWorld game = FixtureWorld.Create("still-covered");
            game.Model.CommandProblem.Device = "Game (Elgato Virtual Audio)";
            Equal("Game is still picked.", Show(game, new RowLedger(), false).Status.Headline, "a name no other row has stays short");
            True(Row(v, "Headphones (Arctis").Checked, "the row stays ticked");

            FixtureWorld paused = FixtureWorld.Create("still-covered");
            paused.Model.Watcher = WatcherStatus.Paused;
            Equal("Resume muting", Show(paused, new RowLedger(), false).Status.Primary.Label, "a paused watcher keeps Resume muting");
        }

        private static void OtherCommandProblems()
        {
            FixtureWorld busy = FixtureWorld.Create("on");
            busy.Model.CommandProblem = new CommandProblem();
            busy.Model.CommandProblem.Kind = CommandProblemKind.WatcherBusy;
            busy.Model.CommandProblem.Device = FixtureWorld.HeadphonesXlr;
            Status(Show(busy, new RowLedger(), false), "Check this", "Headphones (Elgato Wave:XLR) is unpicked.",
                "Discord Stream Mute was busy and may have muted Discord there once more. If you cannot hear it, unmute Discord in the volume mixer.",
                null, "Pause muting", null);

            FixtureWorld busyApp = FixtureWorld.Create("several-apps");
            busyApp.Model.Apps.Remove("obs64");
            busyApp.Model.CommandProblem = new CommandProblem();
            busyApp.Model.CommandProblem.Kind = CommandProblemKind.WatcherBusy;
            busyApp.Model.CommandProblem.App = "obs64";
            Status(Show(busyApp, new RowLedger(), false), "Check this", "obs64 is removed.",
                "Discord Stream Mute was busy and may have muted obs64 once more. If you cannot hear it, unmute it in the volume mixer.",
                null, "Pause muting", null);

            FixtureWorld notUnmuted = FixtureWorld.Create("on");
            notUnmuted.Model.CommandProblem = new CommandProblem();
            notUnmuted.Model.CommandProblem.Kind = CommandProblemKind.NotUnmuted;
            notUnmuted.Model.CommandProblem.AudioDown = true;
            notUnmuted.Model.CommandProblem.Device = FixtureWorld.WaveXlr;
            Status(Show(notUnmuted, new RowLedger(), false), "Check this", "Elgato Wave:XLR is unpicked.",
                "Windows audio did not answer, so Discord may still be muted there. If you cannot hear it once audio is back, unmute Discord in the volume mixer.",
                null, "Pause muting", null);

            FixtureWorld notUnmutedApp = FixtureWorld.Create("several-apps");
            notUnmutedApp.Model.Apps.Remove("obs64");
            notUnmutedApp.Model.CommandProblem = new CommandProblem();
            notUnmutedApp.Model.CommandProblem.Kind = CommandProblemKind.NotUnmuted;
            notUnmutedApp.Model.CommandProblem.AudioDown = true;
            notUnmutedApp.Model.CommandProblem.App = "obs64";
            Status(Show(notUnmutedApp, new RowLedger(), false), "Check this", "obs64 is removed.",
                "Windows audio did not answer, so obs64 may still be muted. If you cannot hear it once audio is back, unmute it in the volume mixer.",
                null, "Pause muting", null);

            // Something other than Windows audio stopped the unmute: the notice gives that reason.
            notUnmutedApp.Model.CommandProblem.AudioDown = false;
            notUnmutedApp.Model.CommandProblem.Message = "Access to the path 'DiscordStreamMute.Pass' is denied.";
            Status(Show(notUnmutedApp, new RowLedger(), false), "Check this", "obs64 is removed.",
                "The unmute did not run (Access to the path 'DiscordStreamMute.Pass' is denied), so obs64 may still be muted. If you cannot hear it, unmute it in the volume mixer.",
                null, "Pause muting", null);
            notUnmuted.Model.CommandProblem.AudioDown = false;
            notUnmuted.Model.CommandProblem.Message = "Access to the path 'DiscordStreamMute.Pass' is denied.";
            Status(Show(notUnmuted, new RowLedger(), false), "Check this", "Elgato Wave:XLR is unpicked.",
                "The unmute did not run (Access to the path 'DiscordStreamMute.Pass' is denied), so Discord may still be muted there. If you cannot hear it, unmute Discord in the volume mixer.",
                null, "Pause muting", null);

            FixtureWorld failed = FixtureWorld.Create("on");
            failed.Model.CommandProblem = new CommandProblem();
            failed.Model.CommandProblem.Message = "Another Discord Stream Mute command is still changing settings.txt. Try again.";
            WindowView v = Show(failed, new RowLedger(), false);
            Status(v, "Check this", "That change did not go through.",
                "Another Discord Stream Mute command is still changing settings.txt. Try again.", null, "Pause muting", "Open log");
            True(v.Status.Headline != "The settings file cannot be used.", "a command problem has its own sentence");
        }

        private static void SeveralApps()
        {
            WindowView v = Show("several-apps");
            Equal("Discord, obs64, Spotify", string.Join(", ", v.Apps.ToArray()), "apps in order");
            Equal("Discord stays muted on 4 playback devices.", v.Status.Headline, "headline");
            RowView browser = Row(v, "Browser (");
            Equal("No audio to mute", browser.StateText, "a picked device with no audio, several apps");
            Equal(RowState.NoAudio, browser.State, "its row state");

            FixtureWorld one = FixtureWorld.Create("several-apps");
            one.Model.Apps.RemoveRange(1, 2);
            Equal("No Discord audio", Row(Show(one, new RowLedger(), false), "Browser (").StateText, "the same row with Discord only");
        }

        private static void Fold()
        {
            FixtureWorld world = FixtureWorld.Create("on");
            RowLedger ledger = new RowLedger();
            WindowView closed = Show(world, ledger, false);
            Equal(0, closed.Rest.Count, "nothing below the fold while it is closed");
            WindowView open = Show(world, ledger, true);
            True(open.Expanded, "expanded");
            Equal("Show fewer", open.FoldLabel, "fold label when open");
            Equal("", open.FoldCount, "no count when open");
            Equal(2, open.Rest.Count, "two groups");
            Equal("Elgato Virtual Audio", open.Rest[0].Title, "first group");
            Equal("6", open.Rest[0].Count, "first group count");
            Equal("Browser, Editing, Music, Game, Video, System", Names(open.Rest[0]), "first group rows, in Windows' order");
            Equal("", open.Rest[0].Rows[0].Caption, "no caption inside a named group");
            Equal("Other playback devices", open.Rest[1].Title, "second group");
            Equal("1", open.Rest[1].Count, "second group count");
            Equal("NVIDIA High Definition Audio", open.Rest[1].Rows[0].Caption, "caption in Other playback devices");
            Equal("BenQ EX2780Q (NVIDIA High Definition Audio)", open.Rest[1].Rows[0].SpokenName, "a row with no state is read by its name only");
        }

        private static string Names(GroupView group)
        {
            List<string> names = new List<string>();
            foreach (RowView r in group.Rows) names.Add(r.Name);
            return string.Join(", ", names.ToArray());
        }

        private static void FoldOpensWhenTopEmpty()
        {
            FixtureWorld world = FixtureWorld.Create("first-run");
            world.Model.Devices.ForEach(delegate(DeviceSnapshot d) { d.Audio = DiscordAudio.None; });
            WindowView v = Show(world, new RowLedger(), false);
            Equal(0, v.Top.Count, "nothing on top with Discord closed");
            True(v.Expanded, "the fold is open");
            Equal(null, v.FoldLabel, "and has no button to close it");
            Equal(12, new List<RowView>(v.AllRows).Count, "every device is listed");
        }

        private static List<string> Keys(WindowView v)
        {
            List<string> keys = new List<string>();
            foreach (RowView r in v.AllRows) keys.Add(r.Key.Value);
            return keys;
        }

        private static void RowsNeverMove()
        {
            FixtureWorld world = FixtureWorld.Create("on");
            RowLedger ledger = new RowLedger();
            List<string> before = Keys(Show(world, ledger, true));

            world.Do(Command.Pick("Music (Elgato Virtual Audio)"));
            world.Do(Command.Unpick(FixtureWorld.Arctis));
            world.Do(Command.Unpick(FixtureWorld.WaveXlr));
            WindowView after = Show(world, ledger, true);
            Equal(string.Join(",", before.ToArray()), string.Join(",", Keys(after).ToArray()), "every row keeps its index");
            True(Row(after, "Music (").Checked, "Music is ticked in the fold, where it was");
            False(Row(after, "Headphones (Arctis").Checked, "the Arctis is unticked on top, where it was");
            Equal(5, after.Top.Count, "the top keeps five rows");
        }

        private static void DisconnectKeepsRow()
        {
            FixtureWorld world = FixtureWorld.Create("on");
            RowLedger ledger = new RowLedger();
            WindowView before = Show(world, ledger, false);
            int index = before.Top.FindIndex(delegate(RowView r) { return r.PickName == FixtureWorld.Arctis; });

            DeviceSnapshot arctis = world.Model.Devices.Find(delegate(DeviceSnapshot d) { return d.PickName == FixtureWorld.Arctis; });
            world.Model.Devices.Remove(arctis);
            arctis.Connected = false;
            arctis.Audio = DiscordAudio.None;
            world.Model.Devices.Add(arctis);
            WindowView after = Show(world, ledger, false);
            Equal(index, after.Top.FindIndex(delegate(RowView r) { return r.PickName == FixtureWorld.Arctis; }), "same index after it disconnects");
            Equal("Not connected", after.Top[index].StateText, "reads Not connected");
            True(after.Top[index].Checked, "and stays ticked");
            Equal("Discord stays muted on 2 playback devices.", after.Status.Headline, "the status counts connected devices");
        }

        private static void VanishedRowStays()
        {
            FixtureWorld world = FixtureWorld.Create("on");
            RowLedger ledger = new RowLedger();
            List<string> before = Keys(Show(world, ledger, true));
            world.Model.Devices.RemoveAll(delegate(DeviceSnapshot d) { return d.Name == "BenQ EX2780Q"; });
            WindowView after = Show(world, ledger, true);
            Equal(string.Join(",", before.ToArray()), string.Join(",", Keys(after).ToArray()), "the row is still there");
            RowView benq = Row(after, "BenQ");
            False(benq.Checked, "unticked");
            Equal("Not connected", benq.StateText, "Not connected");
        }

        private static void LatePlacement()
        {
            FixtureWorld world = FixtureWorld.Create("on");
            RowLedger ledger = new RowLedger();
            Show(world, ledger, true);
            DeviceSnapshot usb = new DeviceSnapshot();
            usb.Key = DeviceKey.FromName("Speakers (USB Audio)");
            usb.PickName = "Speakers (USB Audio)";
            DeviceSnapshot.SplitName(usb.PickName, out usb.Name, out usb.Adapter);
            usb.Connected = true;
            usb.Audio = DiscordAudio.NotMuted;
            world.Model.Devices.Insert(0, usb);
            WindowView v = Show(world, ledger, true);
            Equal("Speakers", v.Top[v.Top.Count - 1].Name, "a new device where Discord plays goes to the end of the top");
            usb.Audio = DiscordAudio.None;
            v = Show(world, ledger, true);
            Equal("Speakers", v.Top[v.Top.Count - 1].Name, "and stays there when Discord stops");
        }

        private static void PendingTicks()
        {
            FixtureWorld world = FixtureWorld.Create("on");
            RowLedger ledger = new RowLedger();
            Snapshot first = world.Read();
            first.CommandsDone = 0;
            ledger.Observe(first, DateTime.UtcNow);
            DeviceKey music = DeviceKey.FromName("Music (Elgato Virtual Audio)");
            ledger.SetFold(true);
            ledger.Sent(Command.Pick("Music (Elgato Virtual Audio)"), 1);

            Snapshot stale = world.Read();
            stale.CommandsDone = 0;
            ledger.Observe(stale, DateTime.UtcNow);
            WindowView v = Presenter.Present(stale, ledger);
            True(Row(v, "Music (").Checked, "a snapshot from before the click keeps the tick");
            Equal("Discord stays muted on 4 playback devices.", v.Status.Headline, "and the status counts it");

            Snapshot refused = world.Read();
            refused.CommandsDone = 1;
            ledger.Observe(refused, DateTime.UtcNow);
            False(Row(Presenter.Present(refused, ledger), "Music (").Checked, "the snapshot that counts the click decides");

            ledger.Sent(Command.Pick("Music (Elgato Virtual Audio)"), 2);
            world.Do(Command.Pick("Music (Elgato Virtual Audio)"));
            Snapshot done = world.Read();
            done.CommandsDone = 2;
            ledger.Observe(done, DateTime.UtcNow);
            True(Row(Presenter.Present(done, ledger), "Music (").Checked, "a confirmed pick stays ticked");
            Equal(null, ledger.Wanted(music), "and is no longer pending");
        }

        private static void PendingStartup()
        {
            FixtureWorld world = FixtureWorld.Create("on");
            RowLedger ledger = new RowLedger();
            ledger.Sent(Command.StartWithWindows(false), 1);
            Snapshot stale = world.Read();
            ledger.Observe(stale, DateTime.UtcNow);
            False(Presenter.Present(stale, ledger).StartsWithWindows, "the switch turns off at the click");
            Snapshot done = world.Read();
            done.CommandsDone = 1;
            ledger.Observe(done, DateTime.UtcNow);
            True(Presenter.Present(done, ledger).StartsWithWindows, "then follows the world");
        }

        private static void NotApplied()
        {
            FixtureWorld world = FixtureWorld.Create("on");
            world.Model.Devices.Find(delegate(DeviceSnapshot d) { return d.PickName == FixtureWorld.Arctis; }).Audio = DiscordAudio.NotMuted;
            RowLedger ledger = new RowLedger();
            DateTime t = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
            Snapshot s = world.Read();
            ledger.Observe(s, t);
            Equal("On", Presenter.Present(s, ledger).Status.Eyebrow, "unmuted for a moment is still On");
            for (int i = 1; i <= 5; i++) ledger.Observe(s, t.AddSeconds(i));
            Equal("On", Presenter.Present(s, ledger).Status.Eyebrow, "five seconds is still On");
            ledger.Observe(s, t.AddSeconds(6));
            ledger.Observe(s, t.AddSeconds(7));
            WindowView v = Presenter.Present(s, ledger);
            Status(v, "Not working", "Discord is not muted on Headphones (Arctis Nova Pro Wireless).", "Windows did not keep the mute.", "Try again", null, "Open log");

            world.Model.Watcher = WatcherStatus.Paused;
            Snapshot paused = world.Read();
            ledger.Observe(paused, t.AddSeconds(8));
            Equal("Paused", Presenter.Present(paused, ledger).Status.Eyebrow, "a pause is not a failure");
        }

        private static void AppNames()
        {
            List<string> apps = new List<string> { "Discord", "obs64" };
            string name;
            Equal("Discord is already muted.", Presenter.CheckApp("Discord.exe", apps, out name), "a duplicate with .exe");
            Equal("Discord", name, ".exe is dropped");
            Equal(null, Presenter.CheckApp("  Spotify ", apps, out name), "a new app");
            Equal("Spotify", name, "spaces are trimmed");
            Equal(null, Presenter.CheckApp("", apps, out name), "an empty draft is not an error");
            Equal("", name, "and adds nothing");
        }

        private static void Names()
        {
            string name, adapter;
            DeviceSnapshot.SplitName("Headphones (Arctis Nova Pro Wireless)", out name, out adapter);
            Equal("Headphones|Arctis Nova Pro Wireless", name + "|" + adapter, "a device name");
            DeviceSnapshot.SplitName("Headphones (*Arctis Nova Pro Wireless)", out name, out adapter);
            Equal("Headphones|Arctis Nova Pro Wireless", name + "|" + adapter, "a saved pattern");
            DeviceSnapshot.SplitName("Speakers", out name, out adapter);
            Equal("Speakers|", name + "|" + adapter, "no adapter");
            Equal(DeviceKey.FromName("Headphones (2- Elgato Wave:XLR)"), DeviceKey.FromName("headphones (Elgato Wave:XLR)"), "keys ignore the Windows counter and case");
            WindowView v = Show("on");
            Equal("Headphones (Arctis Nova Pro Wireless), Muted", Row(v, "Headphones (Arctis").SpokenName, "spoken name");
            Equal("Voice chat (Elgato Virtual Audio), Discord voice chat plays here, Not muted", Row(v, "Voice chat").SpokenName,
                "the unpicked Voice chat row says why it warns in its name, which UIA passes on");
        }
    }
}
