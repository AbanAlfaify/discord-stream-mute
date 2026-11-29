using System;
using System.IO;
using System.Reflection;

namespace DiscordStreamMute
{
    internal static partial class Program
    {
        private const string AppName = "DiscordStreamMute";
        private const string Title = "Discord Stream Mute";
        internal const string Description = "Keeps Discord muted on the playback devices you pick";

        private static readonly string SelfPath = Assembly.GetExecutingAssembly().Location;
        private static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
        private static readonly string InstalledExe = Path.Combine(InstallDir, AppName + ".exe");
        private static readonly string InstalledSource = Path.Combine(InstallDir, AppName + ".cs");
        private static readonly string InstalledLog = Path.Combine(InstallDir, AppName + ".log");
        private static readonly string InstalledSettings = Path.Combine(InstallDir, SettingsFile.FileName);
        private static readonly string StartupLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Title + ".lnk");
        private static readonly string LogPath = Path.Combine(Path.GetDirectoryName(SelfPath), AppName + ".log");
    }
}
