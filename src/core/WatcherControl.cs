using System;

namespace DiscordStreamMute
{
    // Compile-only contract between the watcher, the window and the command line.
    // The core unit gives these a body.
    internal enum WatcherMode { Muting = 1, Failing = 2, Paused = 3 }

    internal enum WatcherStatus { NotRunning = 0, Muting = 1, Failing = 2, Paused = 3, NotResponding = 4 }

    internal enum WatcherRequest { Query = 0, Pause = 1, Resume = 2, ScanNow = 3, Quit = 4 }

    internal static class WatcherLink
    {
        // Never throws once built: a missing or hung watcher is an answer.
        public static WatcherStatus Send(WatcherRequest request)
        {
            throw new NotImplementedException();
        }
    }
}
