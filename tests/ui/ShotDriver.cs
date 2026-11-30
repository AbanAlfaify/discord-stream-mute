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
                            if (fixture == "audio-failing")
                            {
                                child.WaitApplied();
                                Thread.Sleep(300);
                            }
                            child.Save(Path.Combine(folder, name + ".png"));
                            CheckCorners(child, theme, name);
                            if (fixture == "on")
                            {
                                Acc fold = child.Find(AccRole.PushButton, "Show all playback devices");
                                fold.DoDefault();
                                child.WaitApplied();
                                child.Save(Path.Combine(folder, "fold-open-" + theme + "-" + scale + ".png"));
                                CheckScrollColumn(child, scale, name);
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
                // No dark token is white: a white pixel there is a child window that never painted.
                if (theme == "dark")
                {
                    for (int y = 0; y < client.Height; y += 8)
                    {
                        for (int x = 0; x < client.Width; x += 8)
                        {
                            Color c = shot.GetPixel(origin.X + x, origin.Y + y);
                            if (c.R == 255 && c.G == 255 && c.B == 255)
                            {
                                Fail(name + ": client pixel (" + x + ", " + y + ") is white, an unpainted child window");
                                y = client.Height;
                                break;
                            }
                        }
                    }
                }
                Color caption = shot.GetPixel(shot.Width / 2, child.CaptionProbeY());
                if (caption.R != ground.R || caption.G != ground.G || caption.B != ground.B)
                    Fail(name + ": the caption is " + Hex(caption) + ", not tinted to Ground " + Hex(ground));
            }
        }

        // With the fold open the list overflows: the thumb has a column of its own, beside every row.
        private static void CheckScrollColumn(Child child, string scale, string name)
        {
            Rectangle list = child.Find(AccRole.Grouping, "Where should Discord stay muted?").Location;
            int column = (DeviceList.ScrollColumn * int.Parse(scale) + 50) / 100;
            foreach (Acc row in child.Rows())
            {
                if (row.Location.Right > list.Right - column) Fail(name + ": row \"" + row.Name + "\" reaches into the scroll column");
            }
        }

        private static string Hex(Color c)
        {
            return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
        }

        // Every row's MSAA location is the same before and after a row is
        // toggled through its default action, and the row's checked state flips.
        // Not a posted click: WinForms raises Click only when the control is
        // the window under the click point, and these windows are off-screen.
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
            target.DoDefault();
            int waited = 0;
            while (target.Checked == wasChecked && waited < 3000)
            {
                Thread.Sleep(50);
                waited += 50;
            }
            if (target.Checked == wasChecked) Fail(name + ": toggling \"" + target.Name + "\" did not flip its tick in 3 s");
            child.WaitApplied();
            foreach (Acc row in child.Rows())
            {
                string key = row.Name.Split(',')[0];
                Rectangle was;
                if (!before.TryGetValue(key, out was)) Fail(name + ": row \"" + key + "\" appeared after the click");
                else if (was != row.Location) Fail(name + ": row \"" + key + "\" moved from " + was + " to " + row.Location);
            }
        }

        // Tab order, Space on a row, the fold, and the names Narrator reads.
        // Nothing here takes focus: focus would activate the window and bring
        // it in front of whoever is using the PC.
        public static int Msaa(string fixture)
        {
            string tabFile = Path.Combine(Path.GetTempPath(), "DsmTests.tab." + Guid.NewGuid().ToString("N") + ".txt");
            using (Child child = Child.Start(fixture, "dark", "100", " --tab-order \"" + tabFile + "\""))
            {
                Acc status = child.Find(AccRole.StaticText, null);
                Console.WriteLine("Status: " + status.Describe());

                Console.WriteLine();
                Console.WriteLine("Rows:");
                foreach (Acc r in child.Rows()) Console.WriteLine("  " + r.Describe());
                Acc fold = child.Find(AccRole.PushButton, "Show all playback devices");
                Console.WriteLine("Fold: " + fold.Describe());

                Console.WriteLine();
                Console.WriteLine("Tab order, read inside the window as SelectNextControl walks it:");
                string[] order = File.ReadAllLines(tabFile);
                File.Delete(tabFile);
                for (int i = 0; i < order.Length; i++) Console.WriteLine("  " + (i + 1) + ". " + order[i]);
                string[] expected = { "PushButton \"Pause muting\"", "CheckButton \"StreamApps (Elgato Virtual Audio), Not muted\"",
                    "PushButton \"Add app\"", "CheckButton \"Start with Windows\"", "PushButton \"Open log\"" };
                if (string.Join("|", order) != string.Join("|", expected))
                    Fail("tab order is not status buttons, the list as one stop, Add app, Start with Windows, Open log");

                Console.WriteLine();
                Console.WriteLine("Space posted to a row that does not have focus:");
                Acc row = child.Rows()[2];
                Console.WriteLine("  before: " + row.Describe());
                bool was = row.Checked;
                child.KeyTo(row, 0x20);
                child.WaitApplied();
                Thread.Sleep(200);
                Console.WriteLine("  after:  " + row.Describe());
                if (row.Checked == was) Fail("Space did not toggle the row");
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

                Console.WriteLine();
                Console.WriteLine("What a screen reader is told:");
                foreach (Acc a in child.All())
                {
                    bool control = a.Role == AccRole.PushButton || a.Role == AccRole.CheckButton || a.Role == AccRole.Text;
                    if (!control && (a.State & 0x100000) != 0 && Win.IsWindowVisible(a.Hwnd)) Fail("a part that only reads reports focusable: " + a.Describe());
                }
                Acc open2 = child.Find(AccRole.PushButton, "Show fewer");
                Console.WriteLine("  fold: " + open2.Name);
                if (!open2.Name.EndsWith(", expanded", StringComparison.Ordinal)) Fail("the open fold's name does not say expanded");
                Acc apps = child.Find(AccRole.Grouping, "Apps to mute");
                Console.WriteLine("  apps: " + apps.Name);
                if (apps.Name != "Apps to mute, Discord") Fail("the apps group does not name the apps");

                Acc voice = child.Rows().Find(delegate(Acc r) { return r.Name.StartsWith("Voice chat", StringComparison.Ordinal); });
                Console.WriteLine("  before picking: " + voice.Describe());
                if (!voice.Name.Contains("Discord voice chat plays here")) Fail("the unpicked Voice chat row's name does not carry its hint");
                voice.DoDefault();
                child.WaitApplied();
                Thread.Sleep(200);
                Console.WriteLine("  after picking:  " + voice.Describe() + " help \"" + voice.Help + "\"");
                if (!voice.Help.StartsWith("Voice chat plays here.", StringComparison.Ordinal)) Fail("the picked Voice chat row's help is not the warning");
                List<string> statusOrder = Win.ChildNames(status.Hwnd);
                Console.WriteLine("  status buttons in reading order: " + string.Join(", ", statusOrder.ToArray()));
                if (statusOrder.Count < 2 || statusOrder[0] != "Unpick Voice chat" || statusOrder[1] != "Pause muting")
                    Fail("the status buttons are not read in screen order");
                List<string> listOrder = Win.ChildNames(Win.GetParent(voice.Hwnd));
                int at = listOrder.FindIndex(delegate(string n) { return n.StartsWith("Voice chat", StringComparison.Ordinal); });
                Console.WriteLine("  read after the Voice chat row: " + (at >= 0 && at + 1 < listOrder.Count ? listOrder[at + 1] : "(nothing)"));
                if (at < 0 || at + 1 >= listOrder.Count || !listOrder[at + 1].StartsWith("Voice chat plays here.", StringComparison.Ordinal))
                    Fail("the Voice chat warning is not read right after its row");
            }
            Console.WriteLine();
            Console.WriteLine(failures == 0 ? "MSAA: every check held." : "MSAA: " + failures + " check(s) failed.");
            return failures == 0 ? 0 : 1;
        }
    }

    internal static class AccRole
    {
        public const int StaticText = 41, Text = 42, PushButton = 43, CheckButton = 44, Alert = 8, Grouping = 20;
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

        public string Help
        {
            get
            {
                try { return acc.get_accHelp(0) ?? ""; }
                catch (COMException) { return ""; }
            }
        }

        // Moves keyboard focus here through the control's own MSAA object. Only
        // on the focus driver's private desktop: on a real one it activates the window.
        public void TakeFocus()
        {
            acc.accSelect(1, 0);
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
            return Start(fixture, theme, scale, "");
        }

        public static Child Start(string fixture, string theme, string scale, string extra)
        {
            string ready = @"Local\DsmTests.Applied." + Guid.NewGuid().ToString("N");
            EventWaitHandle applied = new EventWaitHandle(false, EventResetMode.AutoReset, ready);
            ProcessStartInfo info = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,
                "window " + fixture + " --theme " + theme + " --scale " + scale + " --ready " + ready + extra);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            Process process = Process.Start(info);
            try
            {
                if (!applied.WaitOne(15000)) throw new TimeoutException("The " + fixture + " window never applied a snapshot.");
                IntPtr hwnd = IntPtr.Zero;
                for (int i = 0; i < 100 && hwnd == IntPtr.Zero; i++)
                {
                    Thread.Sleep(50);
                    hwnd = Win.TopWindowOf(process.Id);
                }
                if (hwnd == IntPtr.Zero) throw new TimeoutException("The " + fixture + " window never showed.");
                Child child = new Child(process, applied, hwnd);
                child.WaitStable();
                return child;
            }
            catch
            {
                if (!process.HasExited) process.Kill();
                process.WaitForExit(3000);
                applied.Dispose();
                throw;
            }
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

        // A window just shown can be captured before its children's first
        // paint reaches the screen. Two equal captures 100 ms apart are settled.
        public void WaitStable()
        {
            byte[] before = Pixels();
            for (int i = 0; i < 30; i++)
            {
                Thread.Sleep(100);
                byte[] now = Pixels();
                if (now.Length == before.Length && Same(now, before)) return;
                before = now;
            }
        }

        private byte[] Pixels()
        {
            using (Bitmap shot = Capture())
            {
                BitmapData data = shot.LockBits(new Rectangle(Point.Empty, shot.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                byte[] bytes = new byte[data.Stride * data.Height];
                Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                shot.UnlockBits(data);
                return bytes;
            }
        }

        private static bool Same(byte[] a, byte[] b)
        {
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        public void Save(string path)
        {
            WaitStable();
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

        // Posts a key press to one control's window, without giving it focus.
        public void KeyTo(Acc control, int vk)
        {
            uint scan = Win.MapVirtualKey((uint)vk, 0);
            Win.PostMessage(control.Hwnd, 0x0100, (IntPtr)vk, (IntPtr)(1 | (scan << 16)));
            Win.PostMessage(control.Hwnd, 0x0101, (IntPtr)vk, (IntPtr)(1 | (scan << 16) | (3u << 30)));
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

        public delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hwnd, ref POINT p);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr hwnd, EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint code, uint mapType);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
        [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object acc);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr hwnd);

        // The visible child windows' MSAA names, in the order screen readers walk them.
        public static List<string> ChildNames(IntPtr parent)
        {
            List<string> names = new List<string>();
            EnumChildWindows(parent, delegate(IntPtr child, IntPtr unused)
            {
                if (GetParent(child) != parent || !IsWindowVisible(child)) return true;
                Acc acc = AccFromWindow(child);
                if (acc != null) names.Add(acc.Name);
                return true;
            }, IntPtr.Zero);
            return names;
        }

        // The visible top-level window of a process. Process.MainWindowHandle
        // skips it: without a taskbar button the form is an owned window.
        public static IntPtr TopWindowOf(int processId)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid != processId || !IsWindowVisible(hwnd)) return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        public static Acc AccFromWindow(IntPtr hwnd)
        {
            Guid iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
            object acc;
            if (AccessibleObjectFromWindow(hwnd, 0xFFFFFFFC, ref iid, out acc) != 0 || acc == null) return null;
            return new Acc(hwnd, (IAccessible)acc);
        }
    }
}
