using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;

namespace DiscordStreamMute.Tests
{
    // The test exe's entry point (build.ps1 -Test compiles it with
    // /main:DiscordStreamMute.Tests.TestProgram), so the shipped exe has no test modes.
    //
    //   unit                               the presenter tests
    //   window <fixture> [--theme dark|light|contrast] [--scale 100|150] [--ready <event>] [--tab-order <file>]
    //                                      the real MainWindow over a fixture, off-screen and never activated
    //   shots <out folder> [fixture]       every fixture (or one) as PNGs, captured from outside, plus the invariants
    //   msaa <fixture>                     drive one window through MSAA and print what it reads
    //   focus                              keyboard focus checks, on a private desktop that is never shown
    //   soak [n]                           one window through n x 3000 snapshots, themes, DPI changes and closes, in this process
    //   icon <path>                        write assets/app.ico
    internal static class TestProgram
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0] : "";
            try
            {
                if (mode == "unit") return PresenterTests.Run();
                if (mode == "window" && args.Length > 1) return Window(args);
                if (mode == "shots" && args.Length > 1) return ShotDriver.Shots(args[1], args.Length > 2 ? args[2] : null);
                if (mode == "msaa" && args.Length > 1) return ShotDriver.Msaa(args[1]);
                if (mode == "focus") return FocusDriver.Launch();
                if (mode == "focus-drive" && args.Length > 1) return FocusDriver.Drive(args[1]);
                if (mode == "soak") return Soak.Run(args.Length > 1 ? int.Parse(args[1]) : 1);
                if (mode == "icon" && args.Length > 1) return IconMaker.Write(args[1]);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Error: " + ex);
                return 1;
            }
            Console.WriteLine("DiscordStreamMute.Tests.exe unit | window <fixture> [--theme t] [--scale s] [--ready e] [--tab-order f] | shots <folder> [fixture] | msaa <fixture> | focus | soak [n] | icon <path>");
            Console.WriteLine("Fixtures: " + string.Join(", ", FixtureWorld.Fixtures));
            return 2;
        }

        private static int Window(string[] args)
        {
            Theme theme = null;
            int dpi = 0;
            string ready = null, tabOrder = null;
            for (int i = 2; i + 1 < args.Length; i += 2)
            {
                if (args[i] == "--theme") theme = Theme.Named(args[i + 1]);
                else if (args[i] == "--scale") dpi = 96 * int.Parse(args[i + 1]) / 100;
                else if (args[i] == "--ready") ready = args[i + 1];
                else if (args[i] == "--tab-order") tabOrder = args[i + 1];
            }
            WindowOptions options = new WindowOptions(theme, dpi, true);
            FixtureWorld world = FixtureWorld.Create(args[1]);
            using (MainWindow window = new MainWindow(world, options))
            {
                if (ready != null)
                {
                    EventWaitHandle signal = EventWaitHandle.OpenExisting(ready);
                    // Paints every child before saying so: a capture right after must not catch one unpainted.
                    window.Applied += delegate
                    {
                        RedrawWindow(window.Handle, IntPtr.Zero, IntPtr.Zero, 0x0100 | 0x0080);   // RDW_UPDATENOW | RDW_ALLCHILDREN
                        signal.Set();
                    };
                }
                if (tabOrder != null)
                {
                    string path = tabOrder;
                    window.Applied += delegate { System.IO.File.WriteAllLines(path, TabOrder(window).ToArray()); };
                }
                Application.Run(window);
            }
            return 0;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);

        // The controls Tab visits, in order, as Form.SelectNextControl walks
        // them: every descendant in GetNextControl order that can be selected
        // and is a tab stop. Read in the window's own process, so nothing has
        // to take focus, which would bring the window to the front.
        private static List<string> TabOrder(Form window)
        {
            List<string> order = new List<string>();
            Control c = window.GetNextControl(window, true);
            while (c != null)
            {
                if (c.CanSelect && c.TabStop && Shown(c, window))
                {
                    AccessibleObject acc = c.AccessibilityObject;
                    order.Add(acc.Role + " \"" + acc.Name + "\"");
                }
                c = window.GetNextControl(c, true);
            }
            return order;
        }

        private static bool Shown(Control c, Form window)
        {
            for (; c != null && c != window; c = c.Parent)
            {
                if (!c.Visible) return false;
            }
            return true;
        }
    }
}
