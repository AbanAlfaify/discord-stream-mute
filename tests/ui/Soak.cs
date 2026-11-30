using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace DiscordStreamMute.Tests
{
    // The real MainWindow in this process, off every screen and never
    // activated: thousands of snapshots, theme and DPI changes, Add app after
    // a theme change, and open/close cycles. Fails when GDI or USER objects,
    // private bytes or threads keep growing, or when anything throws.
    internal static class Soak
    {
        [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr process, uint flags);

        private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
        private static int failures;
        private static readonly List<string> thrown = new List<string>();

        private struct Count
        {
            public uint Gdi, User;
            public long PrivateKb;
            public int Threads;
        }

        public static int Run(int scale)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e) { thrown.Add(e.Exception.GetType().Name + ": " + e.Exception.Message); };

            OneWindow(scale);
            AddAppAfterRetheme();
            Cycles(40 * scale);

            foreach (string e in thrown) Fail("threw on the UI thread: " + e);
            Console.WriteLine(failures == 0 ? "Soak: no growth, nothing thrown." : "Soak: " + failures + " check(s) failed.");
            return failures == 0 ? 0 : 1;
        }

        private static void Fail(string message)
        {
            failures++;
            Console.WriteLine("FAIL  " + message);
        }

        private static Count Sample(string label)
        {
            Pump(100);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Pump(50);
            Process p = Process.GetCurrentProcess();
            Count c = new Count();
            c.Gdi = GetGuiResources(p.Handle, 0);
            c.User = GetGuiResources(p.Handle, 1);
            c.PrivateKb = p.PrivateMemorySize64 / 1024;
            c.Threads = p.Threads.Count;
            Console.WriteLine(string.Format("{0,-40} gdi {1,4}  user {2,4}  private {3,7} KB  threads {4,3}", label, c.Gdi, c.User, c.PrivateKb, c.Threads));
            return c;
        }

        private static void NoGrowth(string what, Count from, Count to, int gdi, int user, int privateKb, int threads)
        {
            if (to.Gdi > from.Gdi + gdi) Fail(what + ": GDI objects grew from " + from.Gdi + " to " + to.Gdi);
            if (to.User > from.User + user) Fail(what + ": USER objects grew from " + from.User + " to " + to.User);
            if (to.PrivateKb > from.PrivateKb + privateKb) Fail(what + ": private bytes grew " + (to.PrivateKb - from.PrivateKb) + " KB");
            if (to.Threads > from.Threads + threads) Fail(what + ": threads grew from " + from.Threads + " to " + to.Threads);
        }

        private static void Pump(int ms)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < ms)
            {
                Application.DoEvents();
                Thread.Sleep(2);
            }
        }

        private static object Get(object o, string field)
        {
            for (Type t = o.GetType(); t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(field, Any | BindingFlags.DeclaredOnly);
                if (f != null) return f.GetValue(o);
            }
            throw new MissingFieldException(o.GetType().Name, field);
        }

        private static void Set(object o, string field, object value)
        {
            for (Type t = o.GetType(); t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(field, Any | BindingFlags.DeclaredOnly);
                if (f != null)
                {
                    f.SetValue(o, value);
                    return;
                }
            }
            throw new MissingFieldException(o.GetType().Name, field);
        }

        private static object Call(object o, string method, params object[] args)
        {
            foreach (MethodInfo m in o.GetType().GetMethods(Any))
            {
                if (m.Name == method && m.GetParameters().Length == args.Length) return m.Invoke(o, args);
            }
            throw new MissingMethodException(o.GetType().Name, method);
        }

        private static MainWindow Open(FixtureWorld world, Theme theme)
        {
            MainWindow w = new MainWindow(world, new WindowOptions(theme, 96, true));
            bool applied = false;
            w.Applied += delegate { applied = true; };
            w.Show();
            Stopwatch clock = Stopwatch.StartNew();
            while (!(applied && w.Visible) && clock.ElapsedMilliseconds < 5000) Pump(5);
            if (!applied) throw new TimeoutException("the window never applied a snapshot");
            if (SystemInformation.VirtualScreen.IntersectsWith(w.Bounds)) throw new InvalidOperationException("a soak window is on a screen: " + w.Bounds);
            return w;
        }

        // Opens Add app the way its button does, without the Focus call:
        // focus would activate the window.
        private static void SetAdding(MainWindow w, bool adding)
        {
            AppsLine apps = (AppsLine)Get(w, "apps");
            Set(apps, "adding", adding);
            Call(apps, "Rebuild", new object[] { null });
        }

        // One model change per step, through what creates, destroys and
        // repaints child windows: status buttons, rows, notes, headers, apps.
        private static void Mutate(FixtureWorld world, int i)
        {
            Snapshot m = world.Model;
            lock (m)
            {
                WatcherStatus[] statuses = { WatcherStatus.Muting, WatcherStatus.Paused, WatcherStatus.NotRunning, WatcherStatus.NotResponding, WatcherStatus.Failing };
                switch (i % 8)
                {
                    case 0: m.Watcher = statuses[(i / 8) % statuses.Length]; break;
                    case 1:
                        DeviceSnapshot d = m.Devices[(i / 8) % m.Devices.Count];
                        d.Picked = !d.Picked;
                        d.Audio = d.Picked ? DiscordAudio.Muted : DiscordAudio.NotMuted;
                        break;
                    case 2: m.AudioProblem = m.AudioProblem == null ? "Scan failed (0x8889000A)." : null; break;
                    case 3: m.SettingsProblem = m.SettingsProblem == null ? "Line 3 is not a setting." : null; break;
                    case 4:
                        if (m.Apps.Count > 1) m.Apps.RemoveRange(1, m.Apps.Count - 1);
                        else
                        {
                            m.Apps.Add("obs64");
                            m.Apps.Add("Spotify");
                        }
                        break;
                    case 5:
                        DeviceSnapshot v = m.Devices.Find(delegate(DeviceSnapshot x) { return x.PickName == FixtureWorld.VoiceChat; });
                        v.Picked = !v.Picked;
                        break;
                    case 6:
                        if (m.CommandProblem == null)
                        {
                            m.CommandProblem = new CommandProblem();
                            m.CommandProblem.Kind = CommandProblemKind.StillCovered;
                            m.CommandProblem.Device = FixtureWorld.Arctis;
                            m.CommandProblem.Patterns.Add("Headphones (*)");
                        }
                        else m.CommandProblem = null;
                        break;
                    case 7:
                        DeviceSnapshot a = m.Devices.Find(delegate(DeviceSnapshot x) { return x.PickName == FixtureWorld.Arctis; });
                        a.Connected = !a.Connected;
                        break;
                }
            }
        }

        private static void Step(MainWindow w, FixtureWorld world, RowLedger ledger, int i)
        {
            Mutate(world, i);
            if (i % 13 == 0) ledger.SetFold(!ledger.FoldOpen);
            if (i % 17 == 0) SetAdding(w, !(bool)Get(Get(w, "apps"), "adding"));
            Call(w, "OnSnapshot", world.Read());
            w.Refresh();
            if (i % 50 == 0) Application.DoEvents();
        }

        private static void OneWindow(int scale)
        {
            Console.WriteLine("One window: snapshots, themes, DPI changes");
            FixtureWorld world = FixtureWorld.Create("on");
            MainWindow w = Open(world, Theme.Dark);
            RowLedger ledger = (RowLedger)Get(w, "ledger");
            for (int i = 0; i < 816; i++) Step(w, world, ledger, i);
            Count warm = Sample("  warmed up, 816 snapshots");
            int n = 3000 * scale;
            for (int i = 0; i < n; i++) Step(w, world, ledger, i);
            Count snapshots = Sample("  " + n + " more snapshots");
            NoGrowth("snapshots", warm, snapshots, 4, 8, 4096, 1);

            Theme[] themes = { Theme.Light, Theme.Dark, Theme.FromSystemColors() };
            for (int i = 0; i < 600 * scale; i++)
            {
                w.ApplyTheme(themes[i % 3]);
                w.Refresh();
                if (i % 50 == 0) Application.DoEvents();
            }
            w.ApplyTheme(Theme.Dark);
            Count retheme = Sample("  " + 600 * scale + " theme changes");
            NoGrowth("theme changes", snapshots, retheme, 4, 4, 4096, 1);

            int[] dpis = { 144, 120, 192, 96 };
            for (int i = 0; i < 400 * scale; i++)
            {
                w.Rescale(dpis[i % dpis.Length]);
                Call(w, "OnSnapshot", world.Read());
                w.Refresh();
                if (i % 50 == 0) Application.DoEvents();
            }
            Count rescale = Sample("  " + 400 * scale + " DPI changes");
            NoGrowth("DPI changes", retheme, rescale, 4, 4, 4096, 1);

            Font held = ((InputBox)Get(Get(w, "apps"), "input")).Box.Font;
            if (!ReferenceEquals(held, Get(w, "boxFont"))) Fail("after theme and DPI changes the field's font is not the one the window owns");
            CloseAndCheck(w);
            Sample("  closed");
        }

        // A theme change, then Add app opened for the first time, which
        // creates the field's handle with whatever font it holds.
        private static void AddAppAfterRetheme()
        {
            Console.WriteLine("Add app after a theme change");
            foreach (Theme next in new[] { Theme.Light, Theme.FromSystemColors() })
            {
                MainWindow w = Open(FixtureWorld.Create("on"), Theme.Dark);
                w.ApplyTheme(next);
                int before = thrown.Count;
                SetAdding(w, true);
                Pump(100);
                if (thrown.Count > before) Fail("opening Add app after switching to " + next.Name + " threw");
                DraftBox box = ((InputBox)Get(Get(w, "apps"), "input")).Box;
                try
                {
                    IntPtr font = box.Font.ToHfont();
                    if (font != IntPtr.Zero) Native.DeleteObject(font);
                }
                catch (ArgumentException) { Fail("after switching to " + next.Name + " the field holds a disposed font"); }
                CloseAndCheck(w);
            }
        }

        private static void Cycles(int n)
        {
            Console.WriteLine("Open and close");
            Count first = new Count();
            for (int i = 0; i < n; i++)
            {
                FixtureWorld world = FixtureWorld.Create(i % 2 == 0 ? "on" : "several-apps");
                MainWindow w = Open(world, i % 2 == 0 ? Theme.Dark : Theme.Light);
                ((RowLedger)Get(w, "ledger")).SetFold(true);
                Call(w, "Present");
                SetAdding(w, true);
                w.Refresh();
                CloseAndCheck(w);
                Pump(20);
                if (i == 4) first = Sample("  after 5 open/close cycles");
            }
            Count last = Sample("  after " + n + " open/close cycles");
            NoGrowth("open/close cycles", first, last, 2, 2, 4096, 0);
        }

        // Close runs OnFormClosed and Dispose: the pump's thread must end and the window go.
        private static void CloseAndCheck(MainWindow w)
        {
            Thread pump = (Thread)Get(Get(w, "pump"), "thread");
            w.Close();
            Pump(20);
            if (!w.IsDisposed) Fail("Close left the window undisposed");
            if (pump.IsAlive) Fail("Close left the pump's thread running");
        }
    }
}
