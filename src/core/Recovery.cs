namespace DiscordStreamMute
{
    // What "Not working" can mean, as the window and the tray tell it apart.
    internal enum RecoveryProblem
    {
        // No watcher is running.
        WatcherStopped,

        // A watcher is running and does not answer.
        WatcherHung,

        // The watcher answers, and its passes fail.
        Audio,

        // settings.txt cannot be read.
        Settings
    }

    // "Try again" has one meaning per problem.
    internal static class Recovery
    {
        // False when the attempt could not be made: a hung watcher that this
        // process cannot end, such as one started as administrator when this
        // process was not, keeps running.
        public static bool TryAgain(Instance instance, RecoveryProblem problem)
        {
            switch (problem)
            {
                case RecoveryProblem.WatcherHung:
                    // Starting a second watcher beside a hung one does
                    // nothing: the hung one still holds the mutex.
                    if (Setup.StopWatcher(instance) == StopResult.StillRunning)
                    {
                        Log.Write(instance, "Could not end the watcher that does not answer. It may have been started as administrator: run --stop from an administrator terminal, or sign out and in again.");
                        return false;
                    }
                    Setup.StartWatcher(instance);
                    return true;
                case RecoveryProblem.WatcherStopped:
                    Setup.StartWatcher(instance);
                    return true;
                default:
                    // A pass at once. It begins by reading settings.txt again.
                    WatcherLink.Send(instance, WatcherRequest.ScanNow);
                    return true;
            }
        }
    }
}
