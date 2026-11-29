using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Accessibility;

namespace DiscordStreamMute.Tests
{
    // Runs the test exe's window mode in a child process and looks at it from
    // outside, the way a person or Narrator would: PrintWindow for pixels,
    // MSAA through oleacc for names, roles, states and locations, and posted
    // input for clicks and keys.
    internal static class ShotDriver
    {
        private static int failures;

        public static int Shots(string folder, string only)
        {
            Directory.CreateDirectory(folder);
            foreach (string scale in new[] { "100", "150" })
            {
                foreach (string theme in new[] { "dark", "light" })
                {
                    foreach (string fixture in FixtureWorld.Fixtures)
                    {
                        if (only != null && only != fixture) continue;
                        using (Child child = Child.Start(fixture, theme, scale))
                        {
                            string name = fixture + "-" + theme + "-" + scale;
                            child.Save(Path.Combine(folder, name + ".png"));
                            CheckCorners(child, theme, name);
                            if (fixture == "on")
                            {
                                Acc fold = child.Find(AccRole.PushButton, "Show all playback devices");
                                fold.DoDefault();
                                child.WaitApplied();
                                child.Save(Path.Combine(folder, "fold-open-" + theme + "-" + scale + ".png"));
                                Acc add = child.Find(AccRole.PushButton, "Add app");
                                add.DoDefault();
                                Thread.Sleep(300);
                                child.Save(Path.Combine(folder, "adding-app-" + theme + "-" + scale + ".png"));
                            }
                            CheckRowsStay(child, name);
                        }
                    }
                }
            }
            Console.WriteLine(failures == 0 ? "Shots: every invariant held. PNGs in " + folder : "Shots: " + failures + " invariant(s) failed.");
            return failures == 0 ? 0 : 1;
        }

        private static void Fail(string message)
        {
            failures++;
            Console.WriteLine("FAIL  " + message);
        }

        // The client area's corners are the Ground token, so the window and its caption agree.
        private static void CheckCorners(Child child, string theme, string name)
        {
            Color ground = Theme.Named(theme).Ground;
            using (Bitmap shot = child.Capture())
            {
                Point origin = child.ClientOriginInShot();
                Size client = child.ClientSize();
                Point[] corners = { new Point(1, 1), new Point(client.Width - 2, 1), new Point(1, client.Height - 2), new Point(client.Width - 2, client.Height - 2) };
                foreach (Point p in corners)
                {
                    Color c = shot.GetPixel(origin.X + p.X, origin.Y + p.Y);
                    if (c.R != ground.R || c.G != ground.G || c.B != ground.B)
                        Fail(name + ": client pixel " + p + " is " + Hex(c) + ", not the Ground token " + Hex(ground));
                }
                Color caption = shot.GetPixel(shot.Width / 2, child.CaptionProbeY());
                if (caption.R != ground.R || caption.G != ground.G || caption.B != ground.B)
                    Fail(name + ": the caption is " + Hex(caption) + ", not tinted to Ground " + Hex(ground));
            }
        }

        private static string Hex(Color c)
        {
            return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
        }

        // Every row's MSAA location is the same before and after a posted
        // click, and the clicked row's checked state flips.
        private static void CheckRowsStay(Child child, string name)
        {
            List<Acc> rows = child.Rows();
            if (rows.Count == 0)
            {
                Fail(name + ": no device rows through MSAA");
                return;
            }
            Dictionary<string, Rectangle> before = new Dictionary<string, Rectangle>();
            foreach (Acc row in rows) before[row.Name.Split(',')[0]] = row.Location;
            Acc target = rows.Find(delegate(Acc r) { return !r.Name.StartsWith("Voice chat", StringComparison.Ordinal); });
            bool wasChecked = target.Checked;
            child.Click(target);
            child.WaitApplied();
            Thread.Sleep(200);
            if (target.Checked == wasChecked) Fail(name + ": a posted click on \"" + target.Name + "\" did not flip its tick");
            foreach (Acc row in child.Rows())
            {
                string key = row.Name.Split(',')[0];
                Rectangle was;
                if (!before.TryGetValue(key, out was)) Fail(name + ": row \"" + key + "\" appeared after the click");
                else if (was != row.Location) Fail(name + ": row \"" + key + "\" moved from " + was + " to " + row.Location);
            }
        }

        // Tab order, Space on a row, the fold, and the names Narrator reads.
        public static int Msaa(string fixture)
        {
            using (Child child = Child.Start(fixture, "dark", "100"))
            {
                Acc status = child.Find(AccRole.StaticText, null);
                Console.WriteLine("Status: " + status.Describe());

                Console.WriteLine();
                Console.WriteLine("Rows:");
                foreach (Acc r in child.Rows()) Console.WriteLine("  " + r.Describe());
                Acc fold = child.Find(AccRole.PushButton, "Show all playback devices");
                Console.WriteLine("Fold: " + fold.Describe());

                Console.WriteLine();
                Console.WriteLine("Tab order from the first status button:");
                Acc first = child.FirstStatusButton();
                first.TakeFocus();
                Thread.Sleep(200);
                List<string> order = new List<string>();
                for (int i = 0; i < 9; i++)
                {
                    Acc focused = child.Focused();
                    string line = focused == null ? "(nothing)" : focused.Describe();
                    Console.WriteLine("  " + (i + 1) + ". " + line);
                    order.Add(line);
                    child.Key(0x09);
                    Thread.Sleep(150);
                }

                Console.WriteLine();
                Console.WriteLine("Into the list, Down twice, then Space:");
                first.TakeFocus();
                Thread.Sleep(100);
                child.Key(0x09);
                Thread.Sleep(150);
                child.Key(0x28);
                Thread.Sleep(100);
                child.Key(0x28);
                Thread.Sleep(150);
                Acc row = child.Focused();
                Console.WriteLine("  focused: " + row.Describe());
                bool was = row.Checked;
                child.Key(0x20);
                child.WaitApplied();
                Thread.Sleep(200);
                Console.WriteLine("  after Space: " + row.Describe());
                if (row.Checked == was) Fail("Space did not toggle the focused row");
                Console.WriteLine("  status now: " + status.Name);

                Console.WriteLine();
                Console.WriteLine("The fold, by its default action:");
                int rowsBefore = child.Rows().Count;
                fold.DoDefault();
                child.WaitApplied();
                Thread.Sleep(200);
                Acc open = child.Find(AccRole.PushButton, "Show fewer");
                Console.WriteLine("  " + open.Describe());
                int rowsAfter = child.Rows().Count;
                Console.WriteLine("  rows: " + rowsBefore + " before, " + rowsAfter + " after");
                if (rowsAfter <= rowsBefore) Fail("the fold did not add rows");
                if ((open.State & 0x200) == 0) Fail("the open fold does not report expanded");
                foreach (Acc header in child.All())
                {
                    if (header.Role == AccRole.StaticText && header.Name != status.Name) Console.WriteLine("  header: " + header.Describe());
                }

                Console.WriteLine();
                Console.WriteLine("Unpick by default action on the first ticked row:");
                Acc ticked = child.Rows().Find(delegate(Acc r) { return r.Checked; });
                if (ticked != null)
                {
                    Console.WriteLine("  before: " + ticked.Describe());
                    ticked.DoDefault();
                    child.WaitApplied();
                    Thread.Sleep(200);
                    Console.WriteLine("  after:  " + ticked.Describe());
                    if (ticked.Checked) Fail("the default action did not untick the row");
                }
            }
            Console.WriteLine();
            Console.WriteLine(failures == 0 ? "MSAA: every check held." : "MSAA: " + failures + " check(s) failed.");
            return failures == 0 ? 0 : 1;
        }
    }

    internal static class AccRole
    {
        public const int StaticText = 41, PushButton = 43, CheckButton = 44, Alert = 8, Grouping = 20;
    }

    // One MSAA object: a control's OBJID_CLIENT.
    internal sealed class Acc
    {
        public readonly IntPtr Hwnd;
        private readonly IAccessible acc;

        public Acc(IntPtr hwnd, IAccessible acc)
        {
            Hwnd = hwnd;
            this.acc = acc;
        }

        public string Name
        {
            get { return acc.get_accName(0) ?? ""; }
        }

        public int Role
        {
            get { object r = acc.get_accRole(0); return r is int ? (int)r : -1; }
        }

        public int State
        {
            get { object s = acc.get_accState(0); return s is int ? (int)s : 0; }
        }

        public bool Checked
        {
            get { return (State & 0x10) != 0; }
        }

        public Rectangle Location
        {
            get
            {
                int x, y, w, h;
                acc.accLocation(out x, out y, out w, out h, 0);
                return new Rectangle(x, y, w, h);
            }
        }

        public void DoDefault()
        {
            acc.accDoDefaultAction(0);
        }

        public void TakeFocus()
        {
            acc.accSelect(1, 0);
        }

        public string Describe()
        {
            StringBuilder s = new StringBuilder();
            s.Append(RoleName(Role)).Append(" \"").Append(Name).Append("\"");
            string description = null, action = null;
            try { description = acc.get_accDescription(0); } catch (COMException) { }
            try { action = acc.get_accDefaultAction(0); } catch (COMException) { }
            List<string> states = new List<string>();
            int st = State;
            if ((st & 0x10) != 0) states.Add("checked");
            if ((st & 0x4) != 0) states.Add("focused");
            if ((st & 0x200) != 0) states.Add("expanded");
            if ((st & 0x400) != 0) states.Add("collapsed");
            if ((st & 0x100000) != 0) states.Add("focusable");
            if (states.Count > 0) s.Append(" [").Append(string.Join(", ", states.ToArray())).Append("]");
            if (!string.IsNullOrEmpty(description)) s.Append(" description \"").Append(description).Append("\"");
            if (!string.IsNullOrEmpty(action)) s.Append(" action \"").Append(action).Append("\"");
            return s.ToString();
        }

        private static string RoleName(int role)
        {
            switch (role)
            {
                case AccRole.StaticText: return "static text";
                case AccRole.PushButton: return "push button";
                case AccRole.CheckButton: return "check button";
                case AccRole.Alert: return "alert";
                case AccRole.Grouping: return "grouping";
                case 46: return "text";
                case 10: return "client";
                case 3: return "scroll bar";
                default: return "role " + role;
            }
        }
    }

    // A test window in its own process.
    internal sealed class Child : IDisposable
    {
        private readonly Process process;
        private readonly EventWaitHandle applied;
        public readonly IntPtr Hwnd;

        private Child(Process process, EventWaitHandle applied, IntPtr hwnd)
        {
            this.process = process;
            this.applied = applied;
            Hwnd = hwnd;
        }

        public static Child Start(string fixture, string theme, string scale)
        {
            string ready = @"Local\DsmTests.Applied." + Guid.NewGuid().ToString("N");
            EventWaitHandle applied = new EventWaitHandle(false, EventResetMode.AutoReset, ready);
            ProcessStartInfo info = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,
                "window " + fixture + " --theme " + theme + " --scale " + scale + " --ready " + ready);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            Process process = Process.Start(info);
            if (!applied.WaitOne(15000)) throw new TimeoutException("The " + fixture + " window never applied a snapshot.");
            IntPtr hwnd = IntPtr.Zero;
            for (int i = 0; i < 100 && hwnd == IntPtr.Zero; i++)
            {
                Thread.Sleep(50);
                process.Refresh();
                if (process.MainWindowHandle != IntPtr.Zero && Win.IsWindowVisible(process.MainWindowHandle)) hwnd = process.MainWindowHandle;
            }
            if (hwnd == IntPtr.Zero) throw new TimeoutException("The " + fixture + " window never showed.");
            // WinForms raises Click only when the control is the window under
            // the click point, so no other window may cover this one.
            Win.SetWindowPos(hwnd, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
            Thread.Sleep(500);
            return new Child(process, applied, hwnd);
        }

        public void WaitApplied()
        {
            applied.WaitOne(3000);
        }

        public Bitmap Capture()
        {
            Win.RECT window;
            Win.GetWindowRect(Hwnd, out window);
            Bitmap full = new Bitmap(window.Right - window.Left, window.Bottom - window.Top, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(full))
            {
                IntPtr dc = g.GetHdc();
                Win.PrintWindow(Hwnd, dc, 2);
                g.ReleaseHdc(dc);
            }
            Rectangle frame = FrameInWindow();
            Bitmap shot = full.Clone(frame, PixelFormat.Format32bppArgb);
            full.Dispose();
            return shot;
        }

        // The visible frame, inside the window rectangle that includes the invisible borders.
        private Rectangle FrameInWindow()
        {
            Win.RECT window, frame;
            Win.GetWindowRect(Hwnd, out window);
            if (Win.DwmGetWindowAttribute(Hwnd, 9, out frame, 16) != 0) frame = window;
            return new Rectangle(frame.Left - window.Left, frame.Top - window.Top, frame.Right - frame.Left, frame.Bottom - frame.Top);
        }

        public void Save(string path)
        {
            using (Bitmap shot = Capture()) shot.Save(path, ImageFormat.Png);
            Console.WriteLine("Saved " + path);
        }

        public Point ClientOriginInShot()
        {
            Win.RECT frame;
            Win.DwmGetWindowAttribute(Hwnd, 9, out frame, 16);
            Win.POINT p = new Win.POINT();
            Win.ClientToScreen(Hwnd, ref p);
            return new Point(p.X - frame.Left, p.Y - frame.Top);
        }

        public Size ClientSize()
        {
            Win.RECT r;
            Win.GetClientRect(Hwnd, out r);
            return new Size(r.Right, r.Bottom);
        }

        // A caption pixel right of the title text and left of the caption buttons.
        public int CaptionProbeY()
        {
            return Math.Max(2, ClientOriginInShot().Y / 4);
        }

        public List<Acc> All()
        {
            List<Acc> list = new List<Acc>();
            Win.EnumChildWindows(Hwnd, delegate(IntPtr child, IntPtr unused)
            {
                Acc acc = Win.AccFromWindow(child);
                if (acc != null) list.Add(acc);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        // Device rows in screen order, top to bottom.
        public List<Acc> Rows()
        {
            List<Acc> rows = All().FindAll(delegate(Acc a) { return a.Role == AccRole.CheckButton && a.Name != "Start with Windows" && Win.IsWindowVisible(a.Hwnd); });
            rows.Sort(delegate(Acc a, Acc b) { return a.Location.Y.CompareTo(b.Location.Y); });
            return rows;
        }

        public Acc Find(int role, string nameStart)
        {
            foreach (Acc a in All())
            {
                if (a.Role == role && (nameStart == null || a.Name.StartsWith(nameStart, StringComparison.Ordinal)) && Win.IsWindowVisible(a.Hwnd)) return a;
            }
            throw new InvalidOperationException("No " + role + " named " + nameStart);
        }

        public Acc FirstStatusButton()
        {
            Acc best = null;
            foreach (Acc a in All())
            {
                if (a.Role != AccRole.PushButton || !Win.IsWindowVisible(a.Hwnd)) continue;
                if (best == null || a.Location.Y < best.Location.Y || (a.Location.Y == best.Location.Y && a.Location.X < best.Location.X)) best = a;
            }
            return best;
        }

        public Acc Focused()
        {
            Win.GUITHREADINFO info = new Win.GUITHREADINFO();
            info.cbSize = Marshal.SizeOf(info);
            uint pid;
            uint thread = Win.GetWindowThreadProcessId(Hwnd, out pid);
            if (!Win.GetGUIThreadInfo(thread, ref info) || info.hwndFocus == IntPtr.Zero) return null;
            return Win.AccFromWindow(info.hwndFocus);
        }

        public void Key(int vk)
        {
            Acc focused = Focused();
            IntPtr target = focused == null ? Hwnd : focused.Hwnd;
            uint scan = Win.MapVirtualKey((uint)vk, 0);
            Win.PostMessage(target, 0x0100, (IntPtr)vk, (IntPtr)(1 | (scan << 16)));
            Win.PostMessage(target, 0x0101, (IntPtr)vk, (IntPtr)(1 | (scan << 16) | (3u << 30)));
        }

        public void Click(Acc control)
        {
            Rectangle r = control.Location;
            Win.POINT p = new Win.POINT();
            p.X = r.X + r.Width / 2;
            p.Y = r.Y + r.Height / 2;
            Win.ScreenToClient(control.Hwnd, ref p);
            IntPtr at = (IntPtr)((p.Y << 16) | (p.X & 0xFFFF));
            Win.PostMessage(control.Hwnd, 0x0201, (IntPtr)1, at);
            Win.PostMessage(control.Hwnd, 0x0202, IntPtr.Zero, at);
        }

        public void Dispose()
        {
            try
            {
                if (!process.HasExited) process.Kill();
                process.WaitForExit(3000);
            }
            catch (InvalidOperationException) { }
            applied.Dispose();
        }
    }

    internal static class Win
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO
        {
            public int cbSize;
            public uint flags;
            public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
            public RECT rcCaret;
        }

        public delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hwnd, ref POINT p);
        [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr hwnd, ref POINT p);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr hwnd, EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint code, uint mapType);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] public static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
        [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object acc);

        public static Acc AccFromWindow(IntPtr hwnd)
        {
            Guid iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
            object acc;
            if (AccessibleObjectFromWindow(hwnd, 0xFFFFFFFC, ref iid, out acc) != 0 || acc == null) return null;
            return new Acc(hwnd, (IAccessible)acc);
        }
    }
}
