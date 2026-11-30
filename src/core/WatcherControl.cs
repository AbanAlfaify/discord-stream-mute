using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace DiscordStreamMute
{
    // What the watcher is doing. It owns this value: one thread reads and
    // writes it, and everything else asks through WatcherLink.
    internal enum WatcherMode { Muting = 1, Failing = 2, Paused = 3 }

    internal enum WatcherStatus { NotRunning = 0, Muting = 1, Failing = 2, Paused = 3, NotResponding = 4 }

    internal enum WatcherRequest { Query = 0, Pause = 1, Resume = 2, ScanNow = 3, Quit = 4 }

    // How any process talks to a copy's watcher: one window message to its
    // control window, answered with the mode after the request.
    internal static class WatcherLink
    {
        internal const uint Message = Win32.WM_APP + 1;

        // In the upper bytes of every reply, so an answer from anything that
        // is not a watcher is not taken for a mode.
        internal const int ReplyMarker = 0x44534D00;

        private const int TimeoutMs = 1000;

        public static WatcherStatus Send(WatcherRequest request)
        {
            return Send(Instance.Self, request);
        }

        // Never throws: a missing or hung watcher is an answer. Pause, Resume
        // and ScanNow are done by the time this returns. Quit is answered
        // just before the watcher ends.
        public static WatcherStatus Send(Instance instance, WatcherRequest request)
        {
            try
            {
                IntPtr window = ControlWindowOf(instance);
                if (window == IntPtr.Zero) return IsRunning(instance) ? WatcherStatus.NotResponding : WatcherStatus.NotRunning;

                IntPtr reply;
                // 2 = SMTO_ABORTIFHUNG
                IntPtr sent = Win32.SendMessageTimeout(window, Message, new IntPtr((int)request), IntPtr.Zero, 2, TimeoutMs, out reply);
                if (sent == IntPtr.Zero)
                {
                    // 1400 = ERROR_INVALID_WINDOW_HANDLE: it ended between the two calls.
                    if (Marshal.GetLastWin32Error() == 1400 && !IsRunning(instance)) return WatcherStatus.NotRunning;
                    return WatcherStatus.NotResponding;
                }
                int value = unchecked((int)reply.ToInt64());
                int mode = value & 0xFF;
                if ((value & ~0xFF) != ReplyMarker || mode < (int)WatcherMode.Muting || mode > (int)WatcherMode.Paused) return WatcherStatus.NotResponding;
                return (WatcherStatus)mode;
            }
            catch { return WatcherStatus.NotResponding; }
        }

        // The process id of the copy's watcher, or 0 when it has no control window.
        public static int ProcessId(Instance instance)
        {
            IntPtr window = Win32.FindWindow(instance.ControlClass, null);
            uint pid = 0;
            if (window != IntPtr.Zero) Win32.GetWindowThreadProcessId(window, out pid);
            return (int)pid;
        }

        // A watcher takes its mutex first and opens its control window a few
        // milliseconds later, so one that holds the mutex is given a moment.
        private static IntPtr ControlWindowOf(Instance instance)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                IntPtr window = Win32.FindWindow(instance.ControlClass, null);
                if (window != IntPtr.Zero || !IsRunning(instance)) return window;
                Thread.Sleep(30);
            }
            return IntPtr.Zero;
        }

        // The watcher mutex exists only while a watcher holds it. A version
        // 1.1 watcher holds the installed copy's and has no control window.
        internal static bool IsRunning(Instance instance)
        {
            try
            {
                using (Mutex.OpenExisting(instance.WatcherMutex)) return true;
            }
            catch (WaitHandleCannotBeOpenedException) { return false; }
            catch (UnauthorizedAccessException) { return true; }
        }
    }

    // The watcher's end of WatcherLink and the owner of its tray icon: a
    // window that is never shown. It is a top-level window, not a
    // message-only one, because only those are told when Explorer restarts
    // and the icon has to be added again.
    //
    // Created and pumped by the watcher's loop thread only. Windows also
    // calls into it while that thread is inside Shell_NotifyIcon or the tray
    // menu, so the handler runs there too.
    internal sealed class ControlWindow
    {
        public delegate WatcherMode Handler(WatcherRequest request);

        public readonly Tray Tray;

        private static readonly IntPtr MenuTimer = new IntPtr(1);

        // Kept in a field: Windows holds only a raw pointer to it.
        private readonly Win32.WindowProc proc;
        private readonly Handler handle;
        private readonly Action idle;
        private readonly uint taskbarCreated;
        private readonly IntPtr window;

        // 0 while no menu is open.
        private WatcherMode menuMode = 0;

        // handle runs a request and returns the mode after it. idle is called
        // a few times a second while the tray menu is open, because the loop
        // that would run the passes is not turning then.
        public ControlWindow(Instance instance, Handler handle, Action idle)
        {
            this.handle = handle;
            this.idle = idle;
            proc = WndProc;
            taskbarCreated = Win32.RegisterWindowMessage("TaskbarCreated");

            IntPtr module = Win32.GetModuleHandle(null);
            Win32.WNDCLASSEX windowClass = new Win32.WNDCLASSEX();
            windowClass.cbSize = Marshal.SizeOf(typeof(Win32.WNDCLASSEX));
            windowClass.lpfnWndProc = proc;
            windowClass.hInstance = module;
            windowClass.lpszClassName = instance.ControlClass;
            if (Win32.RegisterClassEx(ref windowClass) == 0) throw new System.ComponentModel.Win32Exception();

            // 0x80 = WS_EX_TOOLWINDOW, 0x80000000 = WS_POPUP. Never shown. Its
            // title is not the real window's, so nothing that looks for
            // that one by title finds this.
            window = Win32.CreateWindowEx(0x80, instance.ControlClass, App.Title + " watcher", 0x80000000, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
            if (window == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            Tray = new Tray(instance, window);
        }

        // Dispatches every queued message. Called by the loop after each wait.
        public void Pump()
        {
            Win32.MSG message;
            // 1 = PM_REMOVE
            while (Win32.PeekMessage(out message, IntPtr.Zero, 0, 0, 1)) Win32.DispatchMessage(ref message);
        }

        public void Destroy()
        {
            Win32.DestroyWindow(window);
        }

        private IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (message == WatcherLink.Message)
                {
                    WatcherRequest request = (WatcherRequest)wParam.ToInt32();
                    WatcherMode mode = handle(request);
                    CloseStaleMenu(mode, request == WatcherRequest.Quit);
                    return new IntPtr(WatcherLink.ReplyMarker | (int)mode);
                }
                if (message == Tray.CallbackMessage)
                {
                    OnTray(wParam, lParam);
                    return IntPtr.Zero;
                }
                if (message == taskbarCreated)
                {
                    Tray.Forget();
                    return IntPtr.Zero;
                }
                if (message == Win32.WM_TIMER && wParam == MenuTimer)
                {
                    idle();
                    CloseStaleMenu(handle(WatcherRequest.Query), false);
                    return IntPtr.Zero;
                }
                if (message == Win32.WM_SETTINGCHANGE)
                {
                    // The taskbar may have changed between light and dark.
                    Tray.Refresh();
                }
                if (message == Win32.WM_CLOSE)
                {
                    CloseStaleMenu(handle(WatcherRequest.Quit), true);
                    return IntPtr.Zero;
                }
            }
            catch (Exception ex)
            {
                // An exception must not travel back into Windows.
                Log.Write("Control window: " + ex.Message);
            }
            return Win32.DefWindowProc(hwnd, message, wParam, lParam);
        }

        private void OnTray(IntPtr wParam, IntPtr lParam)
        {
            uint what = (uint)(lParam.ToInt64() & 0xFFFF);
            // 0x400 = NIN_SELECT (click), 0x401 = NIN_KEYSELECT (Enter or Space)
            if (what == 0x400 || what == 0x401)
            {
                Tray.OpenWindow();
                return;
            }
            if (what != Win32.WM_CONTEXTMENU || menuMode != 0) return;

            WatcherMode mode = handle(WatcherRequest.Query);
            if (mode == WatcherMode.Muting) return;
            int x = unchecked((short)(wParam.ToInt64() & 0xFFFF));
            int y = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
            WatcherRequest? chosen;
            menuMode = mode;
            Win32.SetTimer(window, MenuTimer, 250, IntPtr.Zero);
            try { chosen = Tray.ShowMenu(mode, x, y); }
            finally
            {
                Win32.KillTimer(window, MenuTimer);
                menuMode = 0;
            }
            if (chosen.HasValue) handle(chosen.Value);
        }

        // A menu that says "Paused" must not stay up once muting is back. And
        // the loop that would see a request to quit does not turn while a
        // menu is open, so the menu goes then too.
        private void CloseStaleMenu(WatcherMode mode, bool quitting)
        {
            if (menuMode != 0 && (quitting || mode != menuMode)) Win32.EndMenu();
        }
    }
}
