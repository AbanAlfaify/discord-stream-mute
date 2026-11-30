using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DiscordStreamMute
{
    // The notification-area icon, which exists only while muting is paused or
    // not working. Raw Win32, so the watcher never loads a drawing library.
    internal sealed class Tray
    {
        public const uint CallbackMessage = Win32.WM_APP + 2;

        private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
        private const int MenuPrimary = 1, MenuLog = 2, MenuOpen = 3, MenuQuit = 4;

        private readonly Instance instance;
        private readonly IntPtr owner;

        // What the notification area holds. Muting stands for no icon.
        private WatcherMode shown = WatcherMode.Muting;
        private IntPtr icon;
        private WatcherMode iconMode;
        private bool iconLight;
        private bool stale;
        private bool refused;
        private int forgotten;
        private bool darkMenusAsked;
        private int lastOpenTick;

        public Tray(Instance instance, IntPtr owner)
        {
            this.instance = instance;
            this.owner = owner;
        }

        public bool Visible
        {
            get { return shown != WatcherMode.Muting; }
        }

        // Windows did not take the icon. The loop keeps calling Show until it does.
        public bool Refused
        {
            get { return refused; }
        }

        // Muting: no icon. Paused or Failing: the icon and tooltip for that
        // mode. Does nothing when the notification area already shows it, so
        // the loop calls this on every turn.
        public void Show(WatcherMode mode)
        {
            if (mode == shown && !stale && !refused) return;
            if (mode == WatcherMode.Muting)
            {
                Remove();
                return;
            }

            int forgottenBefore = forgotten;
            string label = mode == WatcherMode.Paused ? "paused" : "not working";
            Win32.NOTIFYICONDATA data = NewData();
            // 1 = NIF_MESSAGE, 2 = NIF_ICON, 4 = NIF_TIP, 0x80 = NIF_SHOWTIP
            data.uFlags = 1 | 2 | 4 | 0x80;
            data.uCallbackMessage = CallbackMessage;
            // Loaded again only for another mode or taskbar colour. While
            // paused no pass runs and nothing collects what a load leaves, so
            // loading on every call let it pile up (measured: 6 MB of private
            // memory after 1200 setting-change messages).
            bool light = LightTaskbar();
            bool sameIcon = icon != IntPtr.Zero && iconMode == mode && iconLight == light;
            data.hIcon = sameIcon ? icon : LoadIcon(mode, light);
            data.szTip = App.Title + " is " + label;

            bool ok = shown != WatcherMode.Muting && Win32.Shell_NotifyIcon(NIM_MODIFY, ref data);
            if (!ok)
            {
                // Clears a leftover of the same id, which would refuse the add.
                Win32.Shell_NotifyIcon(NIM_DELETE, ref data);
                ok = Win32.Shell_NotifyIcon(NIM_ADD, ref data);
                if (ok)
                {
                    // 4 = NOTIFYICON_VERSION_4: clicks and keys arrive as NIN_SELECT and WM_CONTEXTMENU.
                    data.uVersion = 4;
                    Win32.Shell_NotifyIcon(NIM_SETVERSION, ref data);
                }
            }

            if (!sameIcon)
            {
                if (icon != IntPtr.Zero) Win32.DestroyIcon(icon);
                icon = data.hIcon;
                iconMode = mode;
                iconLight = light;
            }
            stale = false;

            // Explorer restarted inside the call above, so the icon may be gone again.
            if (ok && forgotten != forgottenBefore) ok = false;
            if (ok)
            {
                if (shown != mode || refused) Log.Write("Tray icon shown (" + label + ").");
                shown = mode;
                refused = false;
            }
            else
            {
                if (!refused) Log.Write("Tray icon not shown (" + label + "): the notification area did not take it. Trying again until it does.");
                shown = WatcherMode.Muting;
                refused = true;
            }
        }

        // Explorer restarted and lost every icon. The next Show adds this one again.
        public void Forget()
        {
            forgotten++;
            if (shown == WatcherMode.Muting) return;
            shown = WatcherMode.Muting;
            refused = true;
        }

        // A setting changed. If it was the taskbar's colour, the next Show
        // picks the icon again.
        public void Refresh()
        {
            if (shown != WatcherMode.Muting && LightTaskbar() != iconLight) stale = true;
        }

        private void Remove()
        {
            bool had = shown != WatcherMode.Muting;
            if (had || refused)
            {
                Win32.NOTIFYICONDATA data = NewData();
                Win32.Shell_NotifyIcon(NIM_DELETE, ref data);
            }
            if (icon != IntPtr.Zero) Win32.DestroyIcon(icon);
            icon = IntPtr.Zero;
            shown = WatcherMode.Muting;
            stale = false;
            refused = false;
            if (had) Log.Write("Tray icon removed.");
        }

        // Windows' own popup menu, which blocks until it closes. Returns what
        // the watcher should do, or null. Opening the window and the log
        // happen here.
        public WatcherRequest? ShowMenu(WatcherMode mode, int x, int y)
        {
            if (!darkMenusAsked)
            {
                darkMenusAsked = true;
                try
                {
                    Win32.SetPreferredAppMode(1);
                    Win32.FlushMenuThemes();
                }
                // Older Windows: the menu stays light.
                catch (EntryPointNotFoundException) { }
                catch (DllNotFoundException) { }
            }

            bool paused = mode == WatcherMode.Paused;
            IntPtr menu = Win32.CreatePopupMenu();
            int chosen;
            try
            {
                // 1 = MF_GRAYED, 0x800 = MF_SEPARATOR
                Win32.AppendMenu(menu, 1, IntPtr.Zero, paused ? "Paused. Not muting Discord until you resume or sign in again." : "Not working. Windows audio is not responding.");
                Win32.AppendMenu(menu, 0x800, IntPtr.Zero, null);
                Win32.AppendMenu(menu, 0, new IntPtr(MenuPrimary), paused ? "Resume muting" : "Try again");
                if (!paused) Win32.AppendMenu(menu, 0, new IntPtr(MenuLog), "Open log");
                Win32.AppendMenu(menu, 0, new IntPtr(MenuOpen), "Open " + App.Title);
                Win32.AppendMenu(menu, 0x800, IntPtr.Zero, null);
                Win32.AppendMenu(menu, 0, new IntPtr(MenuQuit), "Quit");
                Win32.SetMenuDefaultItem(menu, MenuPrimary, 0);

                // Without this the menu does not close on a click elsewhere.
                Win32.SetForegroundWindow(owner);
                // 0x100 = TPM_RETURNCMD, 0x80 = TPM_NONOTIFY, 2 = TPM_RIGHTBUTTON
                chosen = Win32.TrackPopupMenuEx(menu, 0x100 | 0x80 | 2, x, y, owner, IntPtr.Zero);
                Win32.PostMessage(owner, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally { Win32.DestroyMenu(menu); }

            switch (chosen)
            {
                case MenuPrimary: return paused ? WatcherRequest.Resume : WatcherRequest.ScanNow;
                case MenuQuit: return WatcherRequest.Quit;
                case MenuLog: Start(instance.LogPath, ""); break;
                case MenuOpen: OpenWindow(); break;
            }
            return null;
        }

        public void OpenWindow()
        {
            // Enter on the icon arrives twice.
            int now = Environment.TickCount;
            if (lastOpenTick != 0 && unchecked(now - lastOpenTick) < 500) return;
            lastOpenTick = now == 0 ? 1 : now;
            Start(instance.ExePath, "--window");
        }

        private void Start(string file, string arguments)
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo(file, arguments);
                info.WorkingDirectory = instance.Dir;
                info.UseShellExecute = true;
                using (Process.Start(info)) { }
            }
            catch (Exception ex) { Log.Write("Cannot open " + file + ": " + ex.Message); }
        }

        private Win32.NOTIFYICONDATA NewData()
        {
            Win32.NOTIFYICONDATA data = new Win32.NOTIFYICONDATA();
            data.cbSize = Marshal.SizeOf(typeof(Win32.NOTIFYICONDATA));
            data.hWnd = owner;
            data.uID = 1;
            return data;
        }

        // The icons are .ico files embedded in the exe. The one whose size is
        // closest to the notification area's is handed to Windows as it is.
        private static IntPtr LoadIcon(WatcherMode mode, bool light)
        {
            string name = "tray-" + (mode == WatcherMode.Paused ? "paused" : "attention") + (light ? "-light" : "") + ".ico";
            try
            {
                byte[] file;
                using (Stream stream = typeof(Tray).Assembly.GetManifestResourceStream(name))
                {
                    file = new byte[stream.Length];
                    stream.Read(file, 0, file.Length);
                }

                // 49 = SM_CXSMICON
                int wanted = Win32.GetSystemMetrics(49);
                int count = BitConverter.ToUInt16(file, 4);
                int best = -1, bestSize = 0;
                for (int i = 0; i < count; i++)
                {
                    int size = file[6 + 16 * i];
                    if (size == 0) size = 256;
                    bool better = best < 0
                        || (bestSize < wanted ? size > bestSize : size >= wanted && size < bestSize);
                    if (!better) continue;
                    best = i;
                    bestSize = size;
                }
                int length = BitConverter.ToInt32(file, 6 + 16 * best + 8);
                int offset = BitConverter.ToInt32(file, 6 + 16 * best + 12);

                IntPtr bits = Marshal.AllocHGlobal(length);
                try
                {
                    Marshal.Copy(file, offset, bits, length);
                    // 0x00030000 = the icon format version Windows asks for
                    IntPtr loaded = Win32.CreateIconFromResourceEx(bits, (uint)length, true, 0x00030000, wanted, wanted, 0);
                    if (loaded != IntPtr.Zero) return loaded;
                }
                finally { Marshal.FreeHGlobal(bits); }
            }
            catch (Exception ex) { Log.Write("Cannot load " + name + " (" + ex.Message + "). Using a Windows icon."); }
            // 32515 = IDI_WARNING. A shared icon: DestroyIcon leaves it alone.
            return Win32.LoadIcon(IntPtr.Zero, new IntPtr(32515));
        }

        private static bool LightTaskbar()
        {
            try
            {
                object value = Registry.GetValue("HKEY_CURRENT_USER\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize", "SystemUsesLightTheme", 0);
                return value is int && (int)value != 0;
            }
            catch { return false; }
        }
    }
}
