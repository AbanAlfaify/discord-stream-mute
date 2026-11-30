// The entry point of DsmCoreTests.exe, which tests\core\prove.ps1 builds from
// src\core and this file. It reaches the parts of the core that the product
// exe only reaches on a real install or by hand: setup against scratch
// folders, the control messages, the tray's callback, a forced failing pass.
// Built as a windowed program, so it never opens a console window. What it
// prints reaches a pipe or a file: run it as "DsmCoreTests.exe ... | Out-Host".
//
// Copied beside a DiscordStreamMute.exe, it acts on that copy, because a
// copy is its folder.
//
//   watch                      The real watcher loop. Logs every pass, and fails
//                              each pass while a file named fail-passes exists.
//   --watch                    A stand-in watcher that answers and never touches
//                              audio. Lets a setup test run on Discord's own
//                              devices without muting anything.
//   --watch legacy             A stand-in for a 1.1 watcher: holds the watcher
//                              mutex and has no control window.
//   send <request> [times]     Query, Pause, Resume, ScanNow or Quit.
//   recover <problem>          Recovery.TryAgain: WatcherStopped, WatcherHung, Audio, Settings.
//                              Prints the watcher's status after it, and "not ended, " first
//                              when a hung one could not be ended.
//   tray menu|click [x y]      What the notification area sends for a right click or a click.
//   key <virtual key>...       Key presses for the open tray menu.
//   setting-change <times>     WM_SETTINGCHANGE, as Windows sends it to every top-level window.
//   hold-pass <ms>             Holds the copy's PassLock, as a stuck watcher would.
//   deny-pass <ms>             Creates the copy's PassLock so that no other process of this user may open
//                              it, as an elevated watcher's is to a command that is not elevated. Prints
//                              "denied" once it is in place.
//   stale-pass <ms>            A pass that began on the old settings: takes the copy's PassLock,
//                              reads settings.txt, prints "holding", waits, then mutes on what it
//                              read and lets go.
//   mute-states <app> <ms>     Reads the app's mute state on every device every 150 ms for that
//                              long, and prints how often it turned not muted, when it last read
//                              not muted, and every reading: M muted, n not muted, - no session.
//   exists <Watcher|Pass|Settings>   Whether the copy's named mutex of that kind exists now.
//   cli <arguments>            The command line as the product exe runs it, on the copy. Windows audio
//                              fails while a file named fail-audio exists.
//   suspend <pid> | unsuspend <pid>
//   app add|remove <name>      AppPicker.SetPicked.
//   install <root> <exe> [--device X] [--app Y]    Setup.Install into the sandbox <root>.
//   uninstall <root>
//   shortcut <root> <arguments> <description>      A login entry as an older version left it. Write ' for ".
//   login <root> on|off|flag-off                   LoginEntry.Set, or the flag Task Manager writes.
//   state <root>               What the sandbox holds now.
//   cleanup <root>             Removes the sandbox's registry key.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace DiscordStreamMute
{
    internal static class CoreTestProgram
    {
        [MTAThread]
        private static int Main(string[] args)
        {
            try { return Run(args); }
            catch (Exception ex)
            {
                Console.WriteLine("Error: " + ex.Message);
                return 1;
            }
        }

        private static int Run(string[] args)
        {
            // The copy this exe sits beside, under the product exe's name.
            Instance copy = Instance.Of(Instance.Self.Dir);
            switch (args.Length == 0 ? "" : args[0])
            {
                case "watch":
                    Watcher.PassHook = delegate(string reason)
                    {
                        Log.Write("Pass [" + reason + "]");
                        if (File.Exists(Path.Combine(copy.Dir, "fail-passes"))) throw new InvalidOperationException("forced by the test");
                    };
                    Watcher.Run();
                    return 0;
                case "--watch":
                    StandIn(args.Length > 1 && args[1] == "legacy");
                    return 0;
                case "send":
                    WatcherRequest request = (WatcherRequest)Enum.Parse(typeof(WatcherRequest), args[1], true);
                    int times = args.Length > 2 ? int.Parse(args[2]) : 1;
                    WatcherStatus status = WatcherStatus.NotRunning;
                    for (int i = 0; i < times; i++) status = WatcherLink.Send(copy, request);
                    Console.WriteLine(status);
                    return 0;
                case "recover":
                    bool tried = Recovery.TryAgain(copy, (RecoveryProblem)Enum.Parse(typeof(RecoveryProblem), args[1], true));
                    Console.WriteLine((tried ? "" : "not ended, ") + WatcherLink.Send(copy, WatcherRequest.Query));
                    return 0;
                case "tray":
                    return PostTray(copy, args);
                case "key":
                    for (int i = 1; i < args.Length; i++)
                    {
                        // 0x100 = WM_KEYDOWN
                        Win32.PostMessage(Win32.FindWindow(copy.ControlClass, null), 0x100, new IntPtr(Convert.ToInt32(args[i], 16)), IntPtr.Zero);
                        Thread.Sleep(150);
                    }
                    return 0;
                case "setting-change":
                    for (int i = int.Parse(args[1]); i > 0; i--)
                    {
                        IntPtr unused;
                        // 2 = SMTO_ABORTIFHUNG
                        Win32.SendMessageTimeout(Win32.FindWindow(copy.ControlClass, null), Win32.WM_SETTINGCHANGE, IntPtr.Zero, IntPtr.Zero, 2, 1000, out unused);
                    }
                    return 0;
                case "hold-pass":
                    Console.WriteLine(copy.PassLock.Enter(0) ? "holding" : "busy");
                    Thread.Sleep(int.Parse(args[1]));
                    return 0;
                case "deny-pass":
                    MutexSecurity security = new MutexSecurity();
                    security.AddAccessRule(new MutexAccessRule(WindowsIdentity.GetCurrent().User, MutexRights.FullControl, AccessControlType.Deny));
                    bool created;
                    using (new Mutex(false, "Local\\" + App.Name + ".Pass" + copy.Scope, out created, security))
                    {
                        if (!created) return 1;
                        Console.WriteLine("denied");
                        Thread.Sleep(int.Parse(args[1]));
                    }
                    return 0;
                case "stale-pass":
                    if (!copy.PassLock.Enter(0)) return 1;
                    try
                    {
                        Settings read;
                        string problem;
                        if (!SettingsFile.TryRead(copy.SettingsPath, out read, out problem)) throw new InvalidOperationException(problem);
                        Console.WriteLine("holding");
                        Thread.Sleep(int.Parse(args[1]));
                        Audio.Scan(read, Audio.ActionMute);
                    }
                    finally { copy.PassLock.Exit(); }
                    return 0;
                case "mute-states":
                    return MuteStates(args[1], int.Parse(args[2]));
                case "exists":
                    Mutex existing;
                    try
                    {
                        bool exists = Mutex.TryOpenExisting("Local\\" + App.Name + "." + args[1] + copy.Scope, out existing);
                        if (exists) existing.Dispose();
                        Console.WriteLine(exists);
                    }
                    catch (UnauthorizedAccessException) { Console.WriteLine("True (denied)"); }
                    return 0;
                case "cli":
                    Audio.WalkHook = delegate
                    {
                        if (File.Exists(Path.Combine(copy.Dir, "fail-audio"))) throw new COMException("The audio service did not answer (forced by the test).", unchecked((int)0x8889000A));
                    };
                    string[] rest = new string[args.Length - 1];
                    Array.Copy(args, 1, rest, 0, rest.Length);
                    return Cli.Run(Arguments.Parse(rest));
                case "suspend":
                case "unsuspend":
                    return Suspend(int.Parse(args[1]), args[0] == "suspend");
                case "app":
                    PickResult picked = AppPicker.SetPicked(copy, args[2], args[1] == "add", null);
                    Console.WriteLine(picked.Outcome + (picked.WatcherBusy ? " (watcher busy)" : "") + (picked.UnmuteFailure != null ? " (not unmuted: " + picked.UnmuteFailure.Message + ")" : ""));
                    foreach (SessionInfo s in picked.Unmuted) Console.WriteLine("unmuted " + s.App + " on " + s.Device);
                    return 0;
                case "install":
                    return Install(args);
                case "uninstall":
                    StringBuilder output = new StringBuilder();
                    Setup.Uninstall(Sandbox(args[1]), output);
                    Console.Write(output);
                    return 0;
                case "shortcut":
                    Instance old = Sandbox(args[1]);
                    // ' stands for ", which does not survive a PowerShell command line.
                    Shortcut.Create(old.StartupLink, old.ExePath, args[2].Replace('\'', '"'), old.Dir, args[3]);
                    return 0;
                case "login":
                    return Login(Sandbox(args[1]), args[2]);
                case "state":
                    State(Sandbox(args[1]));
                    return 0;
                case "cleanup":
                    Registry.CurrentUser.DeleteSubKeyTree(SandboxKey(args[1]), false);
                    return 0;
                default:
                    Console.WriteLine("Unknown command. The top of tests\\core\\CoreTestProgram.cs lists them.");
                    return 2;
            }
        }

        // An install root with its own Startup folder, Start menu folder and
        // startup flag, so no test writes into the real ones.
        private static Instance Sandbox(string root)
        {
            root = Path.GetFullPath(root);
            return new Instance(
                Path.Combine(root, "Installed", App.Name + ".exe"),
                Path.Combine(root, "Startup"),
                Path.Combine(root, "Programs"),
                SandboxKey(root) + "\\StartupFolder");
        }

        // Named after the root's last two folders, so two runs never share one.
        private static string SandboxKey(string root)
        {
            root = Path.GetFullPath(root);
            return "Software\\DiscordStreamMute.Tests\\" + Path.GetFileName(Path.GetDirectoryName(root)) + "." + Path.GetFileName(root);
        }

        private static int Install(string[] args)
        {
            List<string> devices = new List<string>();
            List<string> apps = new List<string>();
            for (int i = 3; i + 1 < args.Length; i++)
            {
                if (args[i] == "--device") devices.Add(Audio.CleanName(args[++i]));
                else if (args[i] == "--app") apps.Add(args[++i]);
            }
            InstallResult result = Setup.Install(Sandbox(args[1]), args[2], devices, apps);
            StringBuilder output = new StringBuilder();
            Setup.Describe(output, result);
            Console.Write(output);
            return 0;
        }

        private static int Login(Instance target, string what)
        {
            if (what == "flag-off")
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(target.StartupApprovedKey))
                {
                    key.SetValue(Path.GetFileName(target.StartupLink), new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                }
            }
            else LoginEntry.Set(target, what == "on");
            Console.WriteLine("Start with Windows: " + (LoginEntry.IsOn(target) ? "on" : "off"));
            return 0;
        }

        private static void State(Instance target)
        {
            Console.WriteLine("Scope:        " + target.Scope);
            Console.WriteLine("Watcher:      " + WatcherLink.Send(target, WatcherRequest.Query) + ", pid " + WatcherLink.ProcessId(target));
            Console.WriteLine("Other copies: " + Processes.Of(target.ExePath).Count);
            foreach (string folder in new string[] { target.Dir, Path.GetDirectoryName(target.StartupLink), Path.GetDirectoryName(target.StartMenuLink) })
            {
                if (!Directory.Exists(folder))
                {
                    Console.WriteLine(folder + "   (no such folder)");
                    continue;
                }
                foreach (string file in Directory.GetFiles(folder))
                {
                    string arguments = null, description = null;
                    string detail = file.EndsWith(".lnk") && Shortcut.Read(file, out arguments, out description)
                        ? "   arguments \"" + arguments + "\", description \"" + description + "\""
                        : "   " + new FileInfo(file).Length + " bytes";
                    Console.WriteLine(file + detail);
                }
            }
            Console.WriteLine("Start with Windows: " + (LoginEntry.IsOn(target) ? "on" : "off"));
            if (File.Exists(target.SettingsPath))
            {
                foreach (string line in File.ReadAllLines(target.SettingsPath))
                {
                    if (line.Length > 0 && line[0] != '#') Console.WriteLine("settings.txt: " + line);
                }
            }
        }

        private static void StandIn(bool legacy)
        {
            bool owned;
            Mutex mutex = new Mutex(true, Instance.Self.WatcherMutex, out owned);
            if (!owned) return;
            if (legacy)
            {
                Thread.Sleep(Timeout.Infinite);
                return;
            }
            bool quit = false;
            ControlWindow control = new ControlWindow(Instance.Self, delegate(WatcherRequest request)
            {
                if (request == WatcherRequest.Quit) quit = true;
                return WatcherMode.Muting;
            }, delegate { });
            while (!quit)
            {
                control.Pump();
                Thread.Sleep(20);
            }
            control.Destroy();
            GC.KeepAlive(mutex);
        }

        private static int PostTray(Instance copy, string[] args)
        {
            IntPtr window = Win32.FindWindow(copy.ControlClass, null);
            if (window == IntPtr.Zero)
            {
                Console.WriteLine("no control window");
                return 1;
            }
            int x = args.Length > 3 ? int.Parse(args[2]) : 200;
            int y = args.Length > 3 ? int.Parse(args[3]) : 200;
            // The low word of lParam says what happened: 0x7B = WM_CONTEXTMENU, 0x400 = NIN_SELECT.
            int what = args[1] == "menu" ? 0x7B : 0x400;
            Win32.PostMessage(window, Tray.CallbackMessage, new IntPtr((y << 16) | (x & 0xFFFF)), new IntPtr((1 << 16) | what));
            return 0;
        }

        private static int MuteStates(string app, int ms)
        {
            Settings any = new Settings();
            any.Devices.Add("*");
            any.Apps.Add(app);
            StringBuilder readings = new StringBuilder();
            int count = 0, notMuted = 0, turns = 0, lastNotMuted = -1;
            char previous = ' ';
            Stopwatch clock = Stopwatch.StartNew();
            for (long at = 0; at < ms; at = clock.ElapsedMilliseconds)
            {
                bool? muted = null;
                foreach (SessionInfo s in Audio.Scan(any, Audio.ActionReport))
                {
                    if (s.TargetApp) muted = (muted ?? true) && s.Muted;
                }
                char state = muted == null ? '-' : muted.Value ? 'M' : 'n';
                if (state == 'n')
                {
                    notMuted++;
                    lastNotMuted = (int)at;
                    if (previous != 'n') turns++;
                }
                previous = state;
                readings.Append(state);
                count++;
                int wait = (int)(at + 150 - clock.ElapsedMilliseconds);
                if (wait > 0) Thread.Sleep(wait);
            }
            Console.WriteLine(turns + " turns to not muted, " + notMuted + " of " + count + " readings not muted, the last at " + lastNotMuted + " ms: " + readings);
            return 0;
        }

        private static int Suspend(int pid, bool suspend)
        {
            // 0x0800 = PROCESS_SUSPEND_RESUME
            IntPtr process = Win32.OpenProcess(0x0800, false, (uint)pid);
            if (process == IntPtr.Zero) return 1;
            try { return suspend ? NtSuspendProcess(process) : NtResumeProcess(process); }
            finally { Win32.CloseHandle(process); }
        }

        [DllImport("ntdll.dll")]
        private static extern int NtSuspendProcess(IntPtr process);

        [DllImport("ntdll.dll")]
        private static extern int NtResumeProcess(IntPtr process);
    }
}
