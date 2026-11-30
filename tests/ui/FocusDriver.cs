using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace DiscordStreamMute.Tests
{
    // Keyboard focus needs an active window, which on the real desktop would
    // be in front of whoever is using the PC. So this runs on a desktop of
    // its own that is never switched to: nothing shows on any screen. The
    // test exe starts itself there in a job object, so no process outlives
    // the run, and test windows take focus and get posted keys only there.
    internal static class FocusDriver
    {
        public static int Launch()
        {
            string log = Path.Combine(Path.GetTempPath(), "DsmTests.focus." + Guid.NewGuid().ToString("N") + ".txt");
            string desktop = "DsmTests" + Guid.NewGuid().ToString("N").Substring(0, 12);
            IntPtr desk = Desk.CreateDesktopW(desktop, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
            if (desk == IntPtr.Zero) throw new InvalidOperationException("CreateDesktop failed: " + Marshal.GetLastWin32Error());
            IntPtr job = Desk.CreateJobObjectW(IntPtr.Zero, null);
            try
            {
                Desk.JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits = new Desk.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                limits.BasicLimitInformation.LimitFlags = 0x2000;   // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                Desk.SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(Desk.JOBOBJECT_EXTENDED_LIMIT_INFORMATION)));

                Desk.STARTUPINFO si = new Desk.STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(Desk.STARTUPINFO));
                si.lpDesktop = desktop;
                Desk.PROCESS_INFORMATION pi;
                StringBuilder command = new StringBuilder("\"" + Process.GetCurrentProcess().MainModule.FileName + "\" focus-drive \"" + log + "\"");
                // CREATE_SUSPENDED | CREATE_NO_WINDOW: into the job before it can start a window process.
                if (!Desk.CreateProcessW(null, command, IntPtr.Zero, IntPtr.Zero, false, 0x00000004 | 0x08000000, IntPtr.Zero, null, ref si, out pi))
                    throw new InvalidOperationException("CreateProcess failed: " + Marshal.GetLastWin32Error());
                Desk.AssignProcessToJobObject(job, pi.hProcess);
                Desk.ResumeThread(pi.hThread);
                bool finished = Desk.WaitForSingleObject(pi.hProcess, 5 * 60 * 1000) == 0;
                uint code = 1;
                if (finished) Desk.GetExitCodeProcess(pi.hProcess, out code);
                Desk.CloseHandle(pi.hThread);
                Desk.CloseHandle(pi.hProcess);
                if (File.Exists(log)) Console.Write(File.ReadAllText(log));
                if (!finished) Console.WriteLine("FAIL  the focus driver did not finish in 5 minutes");
                return finished ? (int)code : 1;
            }
            finally
            {
                Desk.CloseHandle(job);
                Desk.CloseDesktop(desk);
                try { File.Delete(log); }
                catch (IOException) { }
            }
        }

        private static StreamWriter output;
        private static int failures;

        private static void Say(string line)
        {
            output.WriteLine(line);
            output.Flush();
        }

        private static void Fail(string message)
        {
            failures++;
            Say("FAIL  " + message);
        }

        // Runs on the private desktop.
        public static int Drive(string logPath)
        {
            using (output = new StreamWriter(logPath, false, new UTF8Encoding(false)))
            {
                Scenario("Pause, then Resume, from the keyboard (on)", "on", PauseResume);
                Scenario("Start muting from the keyboard (not-running)", "not-running", StartMuting);
                Scenario("Unpick Voice chat from the keyboard (voice-chat)", "voice-chat", UnpickVoiceChat);
                Scenario("Add app, Escape, a duplicate, then add (on)", "on", AddApp);
                Scenario("Remove apps from the keyboard (several-apps)", "several-apps", RemoveApps);
                Scenario("Arrows in the list with focus cues hidden (on)", "on", Arrows);
                Scenario("A row's state changes without a tick change (on)", "on", NameChange);
                Say(failures == 0 ? "Focus: every check held." : "Focus: " + failures + " check(s) failed.");
            }
            return failures == 0 ? 0 : 1;
        }

        private static void Scenario(string title, string fixture, Action<Session> body)
        {
            Say(title);
            try
            {
                using (Session s = new Session(fixture)) body(s);
            }
            catch (Exception ex) { Fail(title + " threw " + ex.GetType().Name + ": " + ex.Message); }
        }

        private static void Expect(Session s, string what, string nameStart)
        {
            string now = s.FocusName();
            Say("  " + what + " -> " + now);
            if (!now.StartsWith(nameStart, StringComparison.Ordinal)) Fail(what + ": focus is on \"" + now + "\", not \"" + nameStart + "\"");
        }

        private static void PauseResume(Session s)
        {
            s.TabTo("Pause muting");
            s.Key(0x20);
            s.Settle();
            Expect(s, "Space on Pause muting", "Resume muting");
            s.Key(0x20);
            s.Settle();
            Expect(s, "Space on Resume muting", "Pause muting");
        }

        private static void StartMuting(Session s)
        {
            s.TabTo("Start muting");
            s.Key(0x20);
            s.Settle();
            Expect(s, "Space on Start muting", "Pause muting");
        }

        private static void UnpickVoiceChat(Session s)
        {
            s.TabTo("Unpick Voice chat");
            s.Key(0x20);
            s.Settle();
            Expect(s, "Space on Unpick Voice chat", "Pause muting");
        }

        private static void AddApp(Session s)
        {
            s.TabTo("Add app");
            s.Events.Clear();
            s.Key(0x20);
            s.Settle();
            Expect(s, "Space on Add app", "Apps to mute");
            s.NoDetour("opening the field", "Apps to mute");
            Acc field = s.Focused();
            if (field == null || field.Role != AccRole.Text) Fail("Add app did not put focus in the field");
            if (field.Help != "Process name, like Spotify") Fail("the field's help is \"" + field.Help + "\", not its placeholder");
            Acc parent = Win.AccFromWindow(Win.GetParent(field.Hwnd));
            if (parent == null || parent.Role != AccRole.Grouping) Fail("the field sits in a wrapper that screen readers list as a nameless pane");

            s.Events.Clear();
            s.Key(0x1B);
            s.Settle();
            Expect(s, "Escape", "Add app");
            s.NoDetour("cancelling", "Add app");

            s.Key(0x20);
            s.Settle();
            s.Type("discord");
            s.Events.Clear();
            s.Key(0x0D);
            s.Settle();
            Expect(s, "Enter on a duplicate", "Apps to mute");
            field = s.Focused();
            if (field == null || field.Role != AccRole.Text) Fail("a refused Enter moved focus out of the field");
            Say("  field help now: " + field.Help);
            if (field.Help != "Discord is already muted.") Fail("the refused Enter is not in the field's help");

            s.Type("x");
            s.Settle();
            if (s.Focused().Help != "Process name, like Spotify") Fail("typing does not clear the error from the field's help");
            s.Key(0x08);
            s.Key(0x08);
            s.Key(0x08);
            s.Key(0x08);
            s.Key(0x08);
            s.Key(0x08);
            s.Key(0x08);
            s.Key(0x08);
            s.Type("Spotify");
            s.Events.Clear();
            s.Key(0x0D);
            s.Settle();
            Expect(s, "Enter on Spotify", "Add app");
            s.NoDetour("adding", "Add app");
        }

        private static void RemoveApps(Session s)
        {
            s.TabTo("Remove obs64");
            s.Events.Clear();
            s.Key(0x20);
            s.Settle();
            Expect(s, "Space on Remove obs64", "Remove Spotify");
            s.NoDetour("removing obs64", "Remove Spotify");
            s.Key(0x20);
            s.Settle();
            Expect(s, "Space on Remove Spotify", "Add app");
        }

        private static void Arrows(Session s)
        {
            s.TabTo("StreamApps");
            // What a mouse click does to the window's focus cues.
            Win.PostMessage(s.Top, 0x0127, (IntPtr)0x00010001, IntPtr.Zero);   // WM_CHANGEUISTATE, UIS_SET, UISF_HIDEFOCUS
            s.Settle();
            s.Key(0x28);
            Expect(s, "Down with cues hidden", "Voice chat");
            int ui = (int)Desk.SendMessage(s.Focused().Hwnd, 0x0129, IntPtr.Zero, IntPtr.Zero);   // WM_QUERYUISTATE
            Say("  focus cues hidden on the row now: " + ((ui & 1) != 0));
            if ((ui & 1) != 0) Fail("Down moved focus with the focus ring hidden");
            s.Key(0x24);
            Expect(s, "Home", "StreamApps");
            s.Key(0x25);
            Expect(s, "Left on the first row", "StreamApps");
            s.Key(0x27);
            Expect(s, "Right", "Voice chat");
            s.Key(0x23);
            Expect(s, "End", "Show all playback devices");
            s.Key(0x27);
            Expect(s, "Right on the last item", "Show all playback devices");
        }

        // A tick on StreamApps shows "Not muted" at once; the next snapshot
        // says "Muted" with the tick unchanged.
        private static void NameChange(Session s)
        {
            Acc row = s.Child.Rows().Find(delegate(Acc r) { return r.Name.StartsWith("StreamApps", StringComparison.Ordinal); });
            s.Events.Clear();
            row.DoDefault();
            s.Settle();
            s.Settle();
            int changes = s.Events.FindAll(delegate(string e) { return e.StartsWith("NAMECHANGE " + row.Hwnd.ToInt64(), StringComparison.Ordinal); }).Count;
            Say("  " + row.Name + ": " + changes + " name change event(s)");
            if (!row.Name.EndsWith(", Muted", StringComparison.Ordinal)) Fail("the row did not end up Muted");
            if (changes < 2) Fail("the row's state text changed to Muted with no name change event");
        }

        private sealed class Session : IDisposable
        {
            public readonly Child Child;
            public readonly IntPtr Top;
            public readonly List<string> Events = new List<string>();
            private readonly uint thread;
            private readonly IntPtr hook;
            private readonly Desk.WinEventProc proc;

            public Session(string fixture)
            {
                Child = Child.Start(fixture, "dark", "100");
                Top = Child.Hwnd;
                uint pid;
                thread = Win.GetWindowThreadProcessId(Top, out pid);
                proc = OnEvent;
                hook = Desk.SetWinEventHook(0x8005, 0x800C, IntPtr.Zero, proc, pid, 0, 0);
                Win.AccFromWindow(Top).TakeFocus();
                Settle();
            }

            private void OnEvent(IntPtr h, uint ev, IntPtr hwnd, int idObject, int idChild, uint t, uint time)
            {
                if (idObject != -4 || idChild != 0) return;
                if (ev == 0x8005)
                {
                    Acc acc = Win.AccFromWindow(hwnd);
                    Events.Add("FOCUS " + (acc == null ? "?" : acc.Name));
                }
                else if (ev == 0x800C) Events.Add("NAMECHANGE " + hwnd.ToInt64());
            }

            // Lets the window take posted input, run commands and apply the next snapshot.
            public void Settle()
            {
                Stopwatch clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 700)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
            }

            public Acc Focused()
            {
                Desk.GUITHREADINFO info = new Desk.GUITHREADINFO();
                info.cbSize = Marshal.SizeOf(typeof(Desk.GUITHREADINFO));
                Desk.GetGUIThreadInfo(thread, ref info);
                return info.hwndFocus == IntPtr.Zero ? null : Win.AccFromWindow(info.hwndFocus);
            }

            public string FocusName()
            {
                Acc acc = Focused();
                return acc == null ? "(nothing)" : acc.Name;
            }

            public void Key(int vk)
            {
                Acc target = Focused();
                IntPtr hwnd = target == null ? Top : target.Hwnd;
                uint scan = Win.MapVirtualKey((uint)vk, 0);
                Win.PostMessage(hwnd, 0x0100, (IntPtr)vk, (IntPtr)(1 | (scan << 16)));
                Win.PostMessage(hwnd, 0x0101, (IntPtr)vk, (IntPtr)(1 | (scan << 16) | (3u << 30)));
                Stopwatch clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 150)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
            }

            public void Type(string text)
            {
                foreach (char c in text) Win.PostMessage(Focused().Hwnd, 0x0102, (IntPtr)c, (IntPtr)1);
                Settle();
            }

            public void TabTo(string nameStart)
            {
                for (int i = 0; i < 12 && !FocusName().StartsWith(nameStart, StringComparison.Ordinal); i++) Key(0x09);
                if (!FocusName().StartsWith(nameStart, StringComparison.Ordinal)) throw new InvalidOperationException("Tab never reached " + nameStart);
            }

            // Focus went straight to `name`, not through the group or the top of the window first.
            public void NoDetour(string what, string name)
            {
                List<string> focus = Events.FindAll(delegate(string e) { return e.StartsWith("FOCUS ", StringComparison.Ordinal); });
                Say("  focus events while " + what + ": " + string.Join(" | ", focus.ToArray()));
                foreach (string e in focus)
                {
                    if (e != "FOCUS " + name) Fail(what + " sent focus through \"" + e.Substring(6) + "\" first");
                }
            }

            public void Dispose()
            {
                Desk.UnhookWinEvent(hook);
                Child.Dispose();
            }
        }
    }

    internal static class Desk
    {
        public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct STARTUPINFO
        {
            public int cb;
            public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO
        {
            public int cbSize, flags;
            public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
            public Win.RECT rcCaret;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr attributes);
        [DllImport("user32.dll")] public static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool CreateProcessW(string app, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes, bool inherit,
            uint flags, IntPtr environment, string directory, ref STARTUPINFO startup, out PROCESS_INFORMATION info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);
        [DllImport("kernel32.dll")] public static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int size);
        [DllImport("kernel32.dll")] public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] public static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr handle, uint ms);
        [DllImport("kernel32.dll")] public static extern bool GetExitCodeProcess(IntPtr process, out uint code);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
        [DllImport("user32.dll")] public static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
    }
}
