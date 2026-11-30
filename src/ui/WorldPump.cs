using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Windows.Forms;

namespace DiscordStreamMute
{
    // One background MTA thread between the window and its world. It runs
    // queued commands in order, then reads, and posts the snapshot to the UI
    // thread; while the window is visible it also reads once a second. The UI
    // thread never blocks on the world.
    internal sealed class WorldPump : IDisposable
    {
        public const int ReadEveryMs = 1000;

        private readonly IWorld world;
        private readonly Control ui;
        private readonly Action<Snapshot> onSnapshot;

        // A null item only wakes the thread for a read.
        private readonly BlockingCollection<Command> queue = new BlockingCollection<Command>();
        private readonly Thread thread;
        private volatile bool visible = true;
        private volatile bool stopped;
        private int sent;
        private int done;

        public WorldPump(IWorld world, Control uiThread, Action<Snapshot> onSnapshot)
        {
            this.world = world;
            ui = uiThread;
            this.onSnapshot = onSnapshot;
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Name = "WorldPump";
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        // Returns the command's number. A snapshot whose CommandsDone is at
        // least this number was read after the command ran.
        public int Send(Command command)
        {
            int number = Interlocked.Increment(ref sent);
            queue.Add(command);
            return number;
        }

        public void SetVisible(bool value)
        {
            bool wake = value && !visible;
            visible = value;
            if (wake) queue.Add(null);
        }

        private void Loop()
        {
            bool first = true;
            while (!stopped)
            {
                Command command = null;
                bool got = !first && queue.TryTake(out command, visible ? ReadEveryMs : Timeout.Infinite);
                first = false;
                if (stopped) break;
                if (got)
                {
                    Run(command);
                    while (queue.TryTake(out command)) Run(command);
                }
                Snapshot snapshot = world.Read();
                snapshot.CommandsDone = done;
                Post(snapshot);
            }
        }

        private void Run(Command command)
        {
            if (command == null) return;
            world.Do(command);
            done++;
        }

        private void Post(Snapshot snapshot)
        {
            try
            {
                if (ui.IsHandleCreated && !ui.IsDisposed) ui.BeginInvoke(onSnapshot, snapshot);
            }
            // The window closed between the check and the call; ObjectDisposedException is one of these.
            catch (InvalidOperationException) { }
        }

        public void Dispose()
        {
            stopped = true;
            queue.Add(null);
            thread.Join(2000);
        }
    }
}
