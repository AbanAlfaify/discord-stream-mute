using System;
using System.Collections.Generic;

namespace DiscordStreamMute.Tests
{
    // The review's ledger and status cases: patterns that cover unplugged
    // devices, the fold that opened itself, gaps in reading, and the copy.
    internal static partial class PresenterTests
    {
        private static DeviceSnapshot Find(FixtureWorld world, string pickName)
        {
            return world.Model.Devices.Find(delegate(DeviceSnapshot d) { return d.PickName == pickName; });
        }

        // settings.txt holds "Headphones (*)", which covers both Headphones.
        // DevicePicker.List gives the unplugged Arctis no row: the pattern
        // still covers the connected XLR.
        private static void SharedPatternUnplugged()
        {
            FixtureWorld world = FixtureWorld.Create("on");
            world.Model.SavedDevices.Clear();
            world.Model.SavedDevices.Add("Headphones (*)");
            world.Model.SavedDevices.Add(FixtureWorld.WaveXlr);
            foreach (string name in new[] { FixtureWorld.Arctis, FixtureWorld.HeadphonesXlr })
            {
                Find(world, name).CoveredBy.Clear();
                Find(world, name).CoveredBy.Add("Headphones (*)");
            }
            RowLedger ledger = new RowLedger();
            Show(world, ledger, false);
            world.Model.Devices.Remove(Find(world, FixtureWorld.Arctis));
            WindowView v = Show(world, ledger, false);
            RowView arctis = Row(v, "Headphones (Arctis");
            True(arctis.Checked, "the Arctis stays ticked: the pattern will mute it again");
            Equal("Not connected", arctis.StateText, "and reads Not connected");
            Status(v, "On", "Discord stays muted on 2 playback devices.",
                "Headphones (Arctis Nova Pro Wireless) is not connected. It will be muted again when it comes back.", null, "Pause muting", null);

            world.Model.SavedDevices.Remove("Headphones (*)");
            Find(world, FixtureWorld.HeadphonesXlr).CoveredBy.Clear();
            Find(world, FixtureWorld.HeadphonesXlr).Picked = false;
            False(Row(Show(world, ledger, false), "Headphones (Arctis").Checked, "once the pattern is gone it is unticked");
        }

        // settings.txt holds "Headphones (*Arctis*)", which covers only the
        // Arctis. Unplugged, DevicePicker.List lists the entry itself.
        private static void WildcardUnplugged()
        {
            const string pattern = "Headphones (*Arctis*)";
            FixtureWorld world = FixtureWorld.Create("on");
            world.Model.SavedDevices.Remove(FixtureWorld.Arctis);
            world.Model.SavedDevices.Add(pattern);
            Find(world, FixtureWorld.Arctis).CoveredBy.Clear();
            Find(world, FixtureWorld.Arctis).CoveredBy.Add(pattern);
            RowLedger ledger = new RowLedger();
            List<string> before = Keys(Show(world, ledger, false));

            world.Model.Devices.Remove(Find(world, FixtureWorld.Arctis));
            DeviceSnapshot entry = new DeviceSnapshot();
            entry.Key = DeviceKey.FromPattern(pattern);
            entry.PickName = pattern;
            DeviceSnapshot.SplitName(pattern, out entry.Name, out entry.Adapter);
            entry.Picked = true;
            entry.Audio = DiscordAudio.None;
            entry.CoveredBy.Add(pattern);
            world.Model.Devices.Add(entry);
            WindowView v = Show(world, ledger, false);
            Equal(string.Join(",", before.ToArray()), string.Join(",", Keys(v).ToArray()), "no new row for the saved pattern");
            RowView arctis = Row(v, "Headphones (Arctis Nova Pro Wireless)");
            True(arctis.Checked, "the Arctis row stays ticked");
            Equal("Not connected", arctis.StateText, "and reads Not connected");
            Equal("Headphones (Arctis Nova Pro Wireless) is not connected. It will be muted again when it comes back.", v.Status.Sub, "the status names the device");

            world.Model.Devices.Remove(entry);
            world.Model.SavedDevices.Remove(pattern);
            False(Row(Show(world, ledger, false), "Headphones (Arctis Nova Pro Wireless)").Checked, "unpicked once the pattern is removed");
        }

        // The window opens while a headset that a saved wildcard picks is
        // unplugged, so the wildcard has a row of its own. Then the headset
        // is plugged in, and later unplugged again.
        private static void WildcardPluggedInLater()
        {
            const string pattern = "Headphones (*Arctis*)";
            FixtureWorld world = FixtureWorld.Create("on");
            world.Model.SavedDevices.Remove(FixtureWorld.Arctis);
            world.Model.SavedDevices.Add(pattern);
            DeviceSnapshot arctis = Find(world, FixtureWorld.Arctis);
            arctis.CoveredBy.Clear();
            arctis.CoveredBy.Add(pattern);
            world.Model.Devices.Remove(arctis);
            DeviceSnapshot entry = new DeviceSnapshot();
            entry.Key = DeviceKey.FromPattern(pattern);
            entry.PickName = pattern;
            DeviceSnapshot.SplitName(pattern, out entry.Name, out entry.Adapter);
            entry.Picked = true;
            entry.Audio = DiscordAudio.None;
            entry.CoveredBy.Add(pattern);
            world.Model.Devices.Add(entry);
            RowLedger ledger = new RowLedger();
            int rows = Keys(Show(world, ledger, false)).Count;

            world.Model.Devices.Remove(entry);
            world.Model.Devices.Add(arctis);
            WindowView v = Show(world, ledger, false);
            Equal(rows, Keys(v).Count, "the headset takes the wildcard's row, and no ticked Not connected row is left beside it");
            RowView row = Row(v, "Headphones (Arctis Nova Pro Wireless)");
            True(row.Checked && row.StateText == "Muted", "the headset's row is ticked and Muted: " + row.SpokenName);
            Equal("Nothing needs your attention.", v.Status.Sub, "the status counts no device as away");

            world.Model.Devices.Remove(arctis);
            world.Model.Devices.Add(entry);
            v = Show(world, ledger, false);
            Equal(rows, Keys(v).Count, "unplugged again, it is still one row");
            Equal("Not connected", Row(v, "Headphones (Arctis Nova Pro Wireless)").StateText, "and that row reads Not connected");
        }

        // As WildcardPluggedInLater, with the headset picked twice: by its own name and by a wildcard, or by two
        // wildcards. Plugged in, it is one ticked row, and no ticked Not connected row is left beside it. Unplugged
        // again, it is still one row.
        private static void WildcardsPluggedInLater()
        {
            string[][] cases = { new[] { FixtureWorld.Arctis, "Headphones (*Arctis*)" }, new[] { "Headphones (*Arctis*)", "*Arctis*" } };
            foreach (string[] saved in cases)
            {
                string what = string.Join(" and ", saved);
                FixtureWorld world = FixtureWorld.Create("on");
                world.Model.SavedDevices.Remove(FixtureWorld.Arctis);
                world.Model.SavedDevices.AddRange(saved);
                DeviceSnapshot arctis = Find(world, FixtureWorld.Arctis);
                arctis.CoveredBy.Clear();
                arctis.CoveredBy.AddRange(saved);
                world.Model.Devices.Remove(arctis);
                List<DeviceSnapshot> entries = new List<DeviceSnapshot>();
                foreach (string entry in saved) entries.Add(SavedEntry(entry, saved));
                world.Model.Devices.AddRange(entries);
                RowLedger ledger = new RowLedger();
                Show(world, ledger, false);

                foreach (DeviceSnapshot entry in entries) world.Model.Devices.Remove(entry);
                world.Model.Devices.Add(arctis);
                WindowView v = Show(world, ledger, false);
                Equal("", string.Join(", ", TickedAway(v).ToArray()), "with " + what + " saved, no ticked Not connected row is left beside the plugged-in headset");
                Equal("Nothing needs your attention.", v.Status.Sub, "with " + what + " saved, the status counts no device as away");
                int rows = Keys(v).Count;

                world.Model.Devices.Remove(arctis);
                world.Model.Devices.AddRange(entries);
                v = Show(world, ledger, false);
                Equal(rows, Keys(v).Count, "with " + what + " saved, unplugged again it is still one row");
                Equal("Headphones (Arctis Nova Pro Wireless) is not connected. It will be muted again when it comes back.", v.Status.Sub, "with " + what + " saved, the status names the headset once");
            }
        }

        // The other direction: the window opens with the headset plugged in, picked by its own name and a wildcard,
        // or by two wildcards, and then it is unplugged. Each saved entry then gets a not-connected row of its own,
        // the name's under the headset's own key. It stays one row, unplugged and plugged in again.
        private static void WildcardsUnpluggedAfterOpening()
        {
            string[][] cases = { new[] { FixtureWorld.Arctis, "Headphones (*Arctis*)" }, new[] { "Headphones (*Arctis*)", "*Arctis*" } };
            foreach (string[] saved in cases)
            {
                string what = string.Join(" and ", saved);
                FixtureWorld world = FixtureWorld.Create("on");
                world.Model.SavedDevices.Remove(FixtureWorld.Arctis);
                world.Model.SavedDevices.AddRange(saved);
                DeviceSnapshot arctis = Find(world, FixtureWorld.Arctis);
                arctis.CoveredBy.Clear();
                arctis.CoveredBy.AddRange(saved);
                RowLedger ledger = new RowLedger();
                int rows = Keys(Show(world, ledger, false)).Count;

                world.Model.Devices.Remove(arctis);
                List<DeviceSnapshot> entries = new List<DeviceSnapshot>();
                foreach (string entry in saved) entries.Add(SavedEntry(entry, saved));
                world.Model.Devices.AddRange(entries);
                for (int read = 1; read <= 2; read++)
                {
                    WindowView v = Show(world, ledger, false);
                    Equal(rows, Keys(v).Count, "with " + what + " saved, unplugged it is still one row, read " + read);
                    Equal("Headphones (Arctis Nova Pro Wireless), Not connected", string.Join(" | ", TickedAway(v).ToArray()), "with " + what + " saved, the headset is the one ticked Not connected row, read " + read);
                    Equal("Headphones (Arctis Nova Pro Wireless) is not connected. It will be muted again when it comes back.", v.Status.Sub, "with " + what + " saved, the status names the headset once, read " + read);
                }

                foreach (DeviceSnapshot entry in entries) world.Model.Devices.Remove(entry);
                world.Model.Devices.Add(arctis);
                WindowView back = Show(world, ledger, false);
                Equal(rows, Keys(back).Count, "with " + what + " saved, plugged in again it is still one row");
                Equal("Nothing needs your attention.", back.Status.Sub, "with " + what + " saved, plugged in again the status counts no device as away");
            }
        }

        // The window opens with the Arctis picked by its name and the XLR not picked, both connected. Both are
        // unplugged, and then "Headphones (*)" is saved, which covers both: the watcher mutes each one when it comes
        // back. Both rows read ticked and Not connected, in either order of the two in Windows' list.
        private static void WildcardSavedWhileAway()
        {
            const string wildcard = "Headphones (*)";
            foreach (bool arctisFirst in new[] { true, false })
            {
                string order = arctisFirst ? "Arctis listed first" : "XLR listed first";
                FixtureWorld world = FixtureWorld.Create("on");
                world.Model.SavedDevices.Clear();
                world.Model.SavedDevices.Add(FixtureWorld.Arctis);
                world.Model.Devices.ForEach(delegate(DeviceSnapshot d)
                {
                    if (d.PickName == FixtureWorld.Arctis) return;
                    d.Picked = false;
                    d.CoveredBy.Clear();
                    if (d.Audio == DiscordAudio.Muted) d.Audio = DiscordAudio.NotMuted;
                });
                DeviceSnapshot arctis = Find(world, FixtureWorld.Arctis);
                DeviceSnapshot xlr = Find(world, FixtureWorld.HeadphonesXlr);
                if (!arctisFirst)
                {
                    int at = world.Model.Devices.IndexOf(arctis);
                    world.Model.Devices.Remove(xlr);
                    world.Model.Devices.Insert(at, xlr);
                }
                RowLedger ledger = new RowLedger();
                Show(world, ledger, false);

                world.Model.Devices.Remove(arctis);
                world.Model.Devices.Remove(xlr);
                world.Model.Devices.Add(SavedEntry(FixtureWorld.Arctis, new[] { FixtureWorld.Arctis }));
                Show(world, ledger, false);

                string[] saved = { FixtureWorld.Arctis, wildcard };
                world.Model.SavedDevices.Add(wildcard);
                world.Model.Devices.RemoveAll(delegate(DeviceSnapshot d) { return !d.Connected; });
                world.Model.Devices.Add(SavedEntry(FixtureWorld.Arctis, saved));
                world.Model.Devices.Add(SavedEntry(wildcard, saved));
                for (int read = 1; read <= 2; read++)
                {
                    WindowView v = Show(world, ledger, false);
                    List<string> away = TickedAway(v);
                    away.Sort(StringComparer.Ordinal);
                    Equal("Headphones (Arctis Nova Pro Wireless), Not connected | Headphones (Elgato Wave:XLR), Not connected", string.Join(" | ", away.ToArray()), order + ", both ticked Not connected, read " + read);
                    Equal("None of your playback devices are connected.", v.Status.Headline, order + ", read " + read);
                    Equal("They will be muted again when they come back.", v.Status.Sub, order + ", read " + read);
                }
                world.Model.Watcher = WatcherStatus.Paused;
                Equal("Your 2 playback devices will be muted again when you resume, or the next time you sign in.", Show(world, ledger, false).Status.Sub, order + ", paused");
                world.Model.Watcher = WatcherStatus.Muting;

                world.Model.Devices.RemoveAll(delegate(DeviceSnapshot d) { return !d.Connected; });
                arctis.CoveredBy.Clear();
                arctis.CoveredBy.AddRange(saved);
                world.Model.Devices.Add(arctis);
                WindowView back = Show(world, ledger, false);
                Equal("Headphones (Elgato Wave:XLR), Not connected", string.Join(" | ", TickedAway(back).ToArray()), order + ", the Arctis back: the XLR is the one ticked Not connected row");
                Equal("Headphones (Elgato Wave:XLR) is not connected. It will be muted again when it comes back.", back.Status.Sub, order + ", the Arctis back");

                xlr.Picked = true;
                xlr.CoveredBy.Clear();
                xlr.CoveredBy.Add(wildcard);
                xlr.Audio = DiscordAudio.Muted;
                world.Model.Devices.Add(xlr);
                back = Show(world, ledger, false);
                True(Row(back, "Headphones (Elgato Wave:XLR)").Checked && Row(back, "Headphones (Elgato Wave:XLR)").StateText == "Muted", order + ", the XLR back too: ticked and Muted");
                Equal("Nothing needs your attention.", back.Status.Sub, order + ", both back");
            }
        }

        // A not-connected row as DevicePicker.List gives a saved entry: covered by every saved entry that covers it.
        private static DeviceSnapshot SavedEntry(string text, string[] saved)
        {
            bool wildcard = text.IndexOf('*') >= 0 || text.IndexOf('?') >= 0;
            DeviceSnapshot entry = new DeviceSnapshot();
            entry.Key = DeviceKey.FromPattern(text);
            entry.PickName = text;
            DeviceSnapshot.SplitName(text, out entry.Name, out entry.Adapter);
            entry.Picked = true;
            entry.Audio = DiscordAudio.None;
            foreach (string other in saved)
            {
                if (wildcard ? other == text : Audio.Matches(other, text)) entry.CoveredBy.Add(other);
            }
            return entry;
        }

        private static List<string> TickedAway(WindowView v)
        {
            List<string> away = new List<string>();
            foreach (RowView row in v.AllRows)
            {
                if (row.Checked && row.State == RowState.NotConnected) away.Add(row.SpokenName);
            }
            return away;
        }

        // Discord is closed when the window opens, so every row is in the
        // open fold. Then a headset where Discord plays is plugged in.
        private static void FoldStaysOpen()
        {
            FixtureWorld world = FixtureWorld.Create("first-run");
            world.Model.Devices.ForEach(delegate(DeviceSnapshot d) { d.Audio = DiscordAudio.None; });
            RowLedger ledger = new RowLedger();
            True(Show(world, ledger, false).Expanded, "the fold opens itself");
            DeviceSnapshot usb = new DeviceSnapshot();
            usb.Key = DeviceKey.FromName("Headset (USB Audio)");
            usb.PickName = "Headset (USB Audio)";
            DeviceSnapshot.SplitName(usb.PickName, out usb.Name, out usb.Adapter);
            usb.Connected = true;
            usb.Audio = DiscordAudio.NotMuted;
            world.Model.Devices.Add(usb);
            WindowView v = Show(world, ledger, false);
            Equal(1, v.Top.Count, "the headset goes on top");
            True(v.Expanded, "the fold stays open");
            Equal(13, new List<RowView>(v.AllRows).Count, "no row disappears");
            Equal("Show fewer", v.FoldLabel, "and it can now be closed");
        }

        // The window stops reading while minimized or while a command runs.
        private static void NotAppliedAfterGap()
        {
            FixtureWorld world = FixtureWorld.Create("on");
            Find(world, FixtureWorld.Arctis).Audio = DiscordAudio.NotMuted;
            RowLedger ledger = new RowLedger();
            DateTime t = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
            Snapshot s = world.Read();
            ledger.Observe(s, t);
            ledger.Observe(s, t.AddSeconds(120));
            Equal("On", Presenter.Present(s, ledger).Status.Eyebrow, "two moments two minutes apart are not six seconds unmuted");
            for (int i = 121; i <= 127; i++) ledger.Observe(s, t.AddSeconds(i));
            Equal("Not working", Presenter.Present(s, ledger).Status.Eyebrow, "seven seconds of reads after the gap are");
        }

        private static void AudioProblemWhilePaused()
        {
            FixtureWorld world = FixtureWorld.Create("paused");
            world.Model.AudioProblem = "Scan failed: the audio service did not answer (0x8889000A).";
            Status(Show(world, new RowLedger(), false), "Not working", "The Windows audio service is not responding.",
                "Muting is paused. When you resume, it starts again as soon as the service is back.", "Resume muting", null, "Open log");
        }

        // "Unpick Voice chat" from the status while Voice chat sits in the closed fold.
        private static void PendingInClosedFold()
        {
            FixtureWorld world = FixtureWorld.Create("on");
            RowLedger ledger = new RowLedger();
            Snapshot first = world.Read();
            ledger.Observe(first, DateTime.UtcNow);
            ledger.Sent(Command.Pick("Music (Elgato Virtual Audio)"), 1);
            Equal("Discord stays muted on 4 playback devices.", Presenter.Present(first, ledger).Status.Headline, "the folded row's click counts at once");
            ledger.SetFold(true);
            True(Row(Presenter.Present(first, ledger), "Music (").Checked, "and the row is ticked when the fold opens");
        }

        private static void SpokenOnce()
        {
            Equal("Paused. Discord is not muted anywhere. Your 3 playback devices will be muted again when you resume, or the next time you sign in.",
                Show("paused").Status.Spoken, "paused");
            Equal("On. Discord stays muted on 3 playback devices. Nothing needs your attention.", Show("on").Status.Spoken, "on");
        }
    }
}
