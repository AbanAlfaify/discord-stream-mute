using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace DiscordStreamMute.Tests
{
    // WorldPump against a world whose Read and Do take as long as the core's
    // can: a Read that waits out a hung watcher, an unpick that waits for a pass.
    internal static partial class PresenterTests
    {
        private sealed class SlowWorld : IWorld
        {
            private readonly FixtureWorld inner = FixtureWorld.Create("on");
            public int ReadMs, DoMs;
            public readonly List<string> Calls = new List<string>();
            public int Finished;

            public Snapshot Read()
            {
                lock (Calls) Calls.Add("Read");
                Thread.Sleep(ReadMs);
                return inner.Read();
            }

            public void Do(Command command)
            {
                lock (Calls) Calls.Add("Do " + command);
                Thread.Sleep(DoMs);
                inner.Do(command);
                Interlocked.Increment(ref Finished);
            }

            public string Log
            {
                get { lock (Calls) return string.Join(", ", Calls.ToArray()); }
            }
        }

        // A control whose handle exists but never shows, so snapshots arrive by BeginInvoke.
        private static Control HiddenTarget()
        {
            Control target = new Control();
            target.Visible = false;
            IntPtr unused = target.Handle;
            return target;
        }

        private static void Until(Func<bool> condition, int ms)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (!condition() && clock.ElapsedMilliseconds < ms)
            {
                Application.DoEvents();
                Thread.Sleep(5);
            }
        }

        private static void PumpCloseRunsQueued()
        {
            SlowWorld world = new SlowWorld();
            world.ReadMs = 300;
            using (Control target = HiddenTarget())
            {
                WorldPump pump = new WorldPump(world, target, delegate(Snapshot s) { });
                Thread.Sleep(100);
                pump.Send(Command.Unpick(FixtureWorld.Arctis));
                pump.Dispose();
                Equal("Read, Do Unpick " + FixtureWorld.Arctis, world.Log, "a click during a Read, then close: the command still runs, and nothing is read after it");
            }
        }

        private static void PumpCloseWaitsForRunningCommand()
        {
            SlowWorld world = new SlowWorld();
            world.DoMs = 2600;
            using (Control target = HiddenTarget())
            {
                WorldPump pump = new WorldPump(world, target, delegate(Snapshot s) { });
                Thread.Sleep(50);
                pump.Send(Command.Unpick(FixtureWorld.Arctis));
                pump.Send(Command.Pick(FixtureWorld.WaveXlr));
                Until(delegate { return world.Log.Contains("Do "); }, 2000);
                pump.Dispose();
                Equal(2, world.Finished, "close waits for the running unpick and the pick queued behind it");
            }
        }

        private static void PumpDropsDoubleClick()
        {
            SlowWorld world = new SlowWorld();
            world.ReadMs = 200;
            List<Snapshot> seen = new List<Snapshot>();
            using (Control target = HiddenTarget())
            {
                WorldPump pump = new WorldPump(world, target, delegate(Snapshot s) { seen.Add(s); });
                Thread.Sleep(50);
                pump.Send(Command.Of(CommandKind.RestartWatcher));
                int second = pump.Send(Command.Of(CommandKind.RestartWatcher));
                Until(delegate { return seen.Count >= 2; }, 3000);
                pump.Dispose();
                Equal("Read, Do RestartWatcher, Read", world.Log, "a double click runs Try again once");
                True(seen.Count >= 2 && seen[1].CommandsDone >= second, "and the snapshot after it counts both clicks as done");
            }
        }
    }
}
