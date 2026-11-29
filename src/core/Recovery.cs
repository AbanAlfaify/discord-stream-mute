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
        public static WatcherStatus TryAgain(RecoveryProblem problem)
        {
            return TryAgain(Instance.Self, problem);
        }

        // Returns the watcher's status after the attempt.
        public static WatcherStatus TryAgain(Instance instance, RecoveryProblem problem)
        {
            switch (problem)
            {
                case RecoveryProblem.WatcherHung:
                    // Starting a second watcher beside a hung one does
                    // nothing: the hung one still holds the mutex.
                    Setup.StopWatcher(instance);
                    Setup.StartWatcher(instance);
                    break;
                case RecoveryProblem.WatcherStopped:
                    Setup.StartWatcher(instance);
                    break;
                default:
                    // A pass at once. It begins by reading settings.txt again.
                    return WatcherLink.Send(instance, WatcherRequest.ScanNow);
            }
            return WatcherLink.Send(instance, WatcherRequest.Query);
        }
    }
}
