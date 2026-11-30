using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

// Without it .NET runs the exe as a 4.0 app with legacy accessibility, and
// RaiseAutomationNotification returns false, so Narrator never hears a new
// status (measured). It sets AppContext defaults for the whole process.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace DiscordStreamMute
{
    // What the test exe may force. The shipped exe passes none of it and follows Windows.
    internal sealed class WindowOptions
    {
        public readonly Theme Theme;
        public readonly int Dpi;

        // Off every screen, never activated, no taskbar button: test windows
        // must stay out of the way of whoever is using the PC.
        public readonly bool Background;

        public WindowOptions(Theme theme, int dpi, bool background)
        {
            Theme = theme;
            Dpi = dpi;
            Background = background;
        }
    }

    internal sealed class MainWindow : Form
    {
        // The client area at 96 dpi. With the native caption and border it
        // makes the 480 x 752 window of the artboard; SizeToDesign corrects
        // the remainder on PCs whose frame differs.
        public const int ClientWidth = 478, ClientHeight = 725;

        // Eyebrow 16, 8, two headline lines 72, 8, one supporting line 20, 24, a button 32.
        private const int StatusReserve = 180;

        private const int WM_DPICHANGED = 0x02E0, WM_SETTINGCHANGE = 0x001A, WM_SYSCOLORCHANGE = 0x0015, WM_THEMECHANGED = 0x031A;

        private readonly Skin skin = new Skin();
        private readonly WindowOptions options;
        private readonly RowLedger ledger = new RowLedger();
        private readonly StatusPanel status;
        private readonly DeviceList list;
        private readonly AppsLine apps;
        private readonly ToggleSwitch startup;
        private readonly ActionButton openLog;
        private readonly WorldPump pump;
        private readonly System.Windows.Forms.Timer revealAnyway = new System.Windows.Forms.Timer();
        private Snapshot last;
        private WindowView view;
        private bool revealWanted, revealed;
        private Font boxFont;
        private IntPtr captionIcon;
        private int titleTop, hintTop, toggleTop, footerTop, tallestStatus;

        // Raised after each snapshot is on screen. The test exe waits on it.
        internal event Action Applied;

        public MainWindow(IWorld world) : this(world, new WindowOptions(null, 0, false))
        {
        }

        internal MainWindow(IWorld world, WindowOptions options)
        {
            this.options = options;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Text = "Discord Stream Mute";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            if (options.Background)
            {
                StartPosition = FormStartPosition.Manual;
                Location = new Point(SystemInformation.VirtualScreen.Right + 100, SystemInformation.VirtualScreen.Top);
                ShowInTaskbar = false;
            }
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch (ArgumentException) { }

            int dpi = options.Dpi > 0 ? options.Dpi : Native.GetDpiForWindow(Handle);
            skin.Theme = options.Theme ?? Theme.Current();
            skin.M = new Metrics(dpi);
            skin.Ink = new Ink(dpi);

            status = new StatusPanel(skin);
            status.TabIndex = 0;
            status.Clicked += delegate(ActionView action) { Send(action.Command); };
            list = new DeviceList(skin);
            list.TabIndex = 1;
            list.RowToggled += delegate(RowView row) { Send(row.Checked ? Command.Unpick(row.PickName) : Command.Pick(row.PickName)); };
            list.FoldToggled += delegate
            {
                ledger.SetFold(!view.Expanded);
                Present();
            };
            apps = new AppsLine(skin);
            apps.TabIndex = 2;
            apps.AppAdded += delegate(string name) { Send(Command.App(name, true)); };
            apps.AppRemoved += delegate(string name) { Send(Command.App(name, false)); };
            apps.HeightChanged += Arrange;
            startup = new ToggleSwitch(skin);
            startup.TabIndex = 3;
            startup.Click += delegate { Send(Command.StartWithWindows(!startup.Checked)); };
            openLog = new ActionButton(skin, ButtonKind.Quiet);
            openLog.Role = TextRole.Caption;
            openLog.Pad = 4;
            openLog.FaceHeight = 24;
            openLog.Text = "Open log";
            openLog.TabIndex = 4;
            openLog.Click += delegate { Send(Command.Of(CommandKind.OpenLog)); };
            Controls.AddRange(new Control[] { status, list, apps, startup, openLog });

            Refont();
            Restyle();
            SizeToDesign();
            revealAnyway.Interval = 1000;
            revealAnyway.Tick += delegate { Reveal(); };
            pump = new WorldPump(world, this, OnSnapshot);
        }

        protected override bool ShowWithoutActivation
        {
            get { return options != null && options.Background; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                if (options != null && options.Background) p.ExStyle |= 0x08000000;   // WS_EX_NOACTIVATE
                return p;
            }
        }

        public static int Run(IWorld world, string windowMutexName, string showEventName)
        {
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            {
                int result = 1;
                Thread ui = new Thread(delegate() { result = Run(world, windowMutexName, showEventName); });
                ui.SetApartmentState(ApartmentState.STA);
                ui.Start();
                ui.Join();
                return result;
            }

            bool first;
            using (Mutex mutex = new Mutex(true, windowMutexName, out first))
            {
                if (!first)
                {
                    ShowFirstInstance(showEventName);
                    return 0;
                }
                using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, showEventName))
                using (MainWindow window = new MainWindow(world))
                {
                    RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(show, delegate
                    {
                        try { window.BeginInvoke(new Action(window.BringForward)); }
                        catch (InvalidOperationException) { }
                    }, null, Timeout.Infinite, false);
                    Application.Run(window);
                    wait.Unregister(null);
                }
                mutex.ReleaseMutex();
            }
            return 0;
        }

        // The first instance may still be creating its event, so this tries for a second.
        private static void ShowFirstInstance(string showEventName)
        {
            Native.AllowSetForegroundWindow(-1);
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    using (EventWaitHandle show = EventWaitHandle.OpenExisting(showEventName)) show.Set();
                    return;
                }
                catch (WaitHandleCannotBeOpenedException)
                {
                    Thread.Sleep(50);
                }
            }
        }

        private void BringForward()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Reveal();
            Activate();
            Native.SetForegroundWindow(Handle);
        }

        // The window stays hidden until its first snapshot, so it never shows
        // empty. If the world is slow, it shows anyway after a second.
        protected override void SetVisibleCore(bool value)
        {
            if (value && view == null && !revealed)
            {
                revealWanted = true;
                revealAnyway.Start();
                base.SetVisibleCore(false);
                return;
            }
            base.SetVisibleCore(value);
        }

        private void Reveal()
        {
            revealAnyway.Stop();
            revealed = true;
            if (!revealWanted) return;
            revealWanted = false;
            Visible = true;
        }

        private void OnSnapshot(Snapshot snapshot)
        {
            last = snapshot;
            ledger.Observe(snapshot, DateTime.UtcNow);
            Present();
        }

        private void Present()
        {
            if (last == null) return;
            Apply(Presenter.Present(last, ledger));
        }

        private void Apply(WindowView next)
        {
            view = next;
            status.Show(next.Status);
            list.Show(next);
            apps.Show(next.Apps);
            if (startup.Checked != next.StartsWithWindows) startup.Checked = next.StartsWithWindows;
            Arrange();
            Reveal();
            if (Applied != null) Applied();
        }

        private void Send(Command command)
        {
            ledger.Sent(command, pump.Send(command));
            Present();
        }

        // The only layout code. Every position comes from Metrics and measured text.
        private void Arrange()
        {
            Metrics m = skin.M;
            int w = ClientSize.Width, h = ClientSize.Height;
            int inset = m.Px(Metrics.FocusInset);
            int gutter = m.Px(Metrics.Gutter);

            // Rows must not move under the pointer, so the status area is at
            // least as tall as "On" with a two-line sentence and its button,
            // and never shrinks while the window is open. Ticking the first
            // device then turns "Not set up" into "On" without moving the list.
            status.Bounds = new Rectangle(gutter - inset, m.Px(24), w - 2 * gutter + 2 * inset, status.Height);
            int statusContent = Math.Max(status.Arrange(), Math.Max(m.Px(StatusReserve), tallestStatus));
            tallestStatus = statusContent;
            status.Height = statusContent + inset;
            int statusBottom = m.Px(24) + statusContent;

            titleTop = statusBottom + m.Px(32);
            hintTop = titleTop + m.Px(28) + m.Px(4);
            int listTop = hintTop + m.Px(20) + m.Px(16);

            footerTop = h - m.Px(40);
            toggleTop = footerTop - m.Px(8) - m.Px(40);
            int appsHeight = apps.DesiredHeight;
            int appsTop = toggleTop - appsHeight;
            int listBottom = appsTop - m.Px(24);

            // The list reaches 8 px into the right gutter for its scroll column, so rows keep their width.
            list.Bounds = new Rectangle(m.Px(24), listTop, w - m.Px(48) + m.Px(DeviceList.ScrollColumn), Math.Max(0, listBottom - listTop));
            apps.Bounds = new Rectangle(gutter - inset, appsTop, w - 2 * gutter + 2 * inset, appsHeight);
            Size toggle = startup.Preferred;
            startup.Bounds = new Rectangle(w - gutter - m.Px(40) - inset, toggleTop + (m.Px(40) - m.Px(20)) / 2 - inset, toggle.Width, toggle.Height);
            openLog.PlaceFace(w - gutter - (openLog.Preferred.Width - 2 * inset), footerTop + (m.Px(40) - m.Px(24)) / 2);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme t = skin.Theme;
            Metrics m = skin.M;
            Ink ink = skin.Ink;
            g.Clear(t.Ground);
            int gutter = m.Px(Metrics.Gutter);
            int width = ClientSize.Width - 2 * gutter;
            ink.Draw(g, "Where should Discord stay muted?", TextRole.Title, t.Text, new Rectangle(gutter, titleTop, width, ink.LineHeight(TextRole.Title)), true);
            ink.Draw(g, "Pick the playback devices your stream captures.", TextRole.Body, t.Text2, new Rectangle(gutter, hintTop, width, ink.LineHeight(TextRole.Body)), true);
            ink.Draw(g, "Start with Windows", TextRole.Body, t.Text2, new Rectangle(gutter, toggleTop + (m.Px(40) - ink.LineHeight(TextRole.Body)) / 2, width, ink.LineHeight(TextRole.Body)), true);
            string version = view == null ? "" : view.Version;
            ink.Draw(g, version, TextRole.Caption, t.Text3, new Rectangle(gutter, footerTop + (m.Px(40) - ink.LineHeight(TextRole.Caption)) / 2, width / 2, ink.LineHeight(TextRole.Caption)), true);
        }

        // Sets the client area from the design, then makes the whole window
        // 480 x 752 at the window's dpi when the dpi is the real one.
        private void SizeToDesign()
        {
            Metrics m = skin.M;
            ClientSize = new Size(m.Px(ClientWidth), m.Px(ClientHeight));
            if (options.Dpi > 0) return;
            Native.RECT frame;
            if (Native.DwmGetWindowAttribute(Handle, 9, out frame, 16) != 0) return;
            int dx = m.Px(Metrics.WindowWidth) - (frame.Right - frame.Left);
            int dy = m.Px(Metrics.WindowHeight) - (frame.Bottom - frame.Top);
            if (dx != 0 || dy != 0) ClientSize = new Size(ClientSize.Width + dx, ClientSize.Height + dy);
        }

        // Theme colors into the caption through DWM, the caption glyph, and the TextBox's colors.
        private void Restyle()
        {
            Theme t = skin.Theme;
            BackColor = t.Ground;
            int dark = t.IsDark && !t.HighContrast ? 1 : 0;
            int round = 2;
            int caption = ColorRef(t.Ground), text = ColorRef(t.Text2), border = ColorRef(t.Line);
            // High contrast hands the caption back to Windows, also after a live switch from dark.
            if (t.HighContrast) caption = text = border = unchecked((int)0xFFFFFFFF);
            Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
            Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
            Native.DwmSetWindowAttribute(Handle, 35, ref caption, 4);
            Native.DwmSetWindowAttribute(Handle, 36, ref text, 4);
            Native.DwmSetWindowAttribute(Handle, 34, ref border, 4);
            SetCaptionIcon();
            apps.Restyle();
            Invalidate(true);
        }

        private static int ColorRef(Color c)
        {
            return c.R | (c.G << 8) | (c.B << 16);
        }

        // C-System's bare app glyph in the theme's text and accent, at the
        // caption's icon size. The exe, taskbar and Start keep the tiled app.ico.
        private void SetCaptionIcon()
        {
            int size = Native.GetSystemMetricsForDpi(49, skin.M.Dpi);   // SM_CXSMICON
            if (size <= 0) size = skin.M.Px(16);
            IntPtr next;
            using (Bitmap b = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(Color.Transparent);
                    Glyphs.Draw(g, Glyph.App, new RectangleF(0, 0, size, size), skin.Theme.Text, skin.Theme.Accent);
                }
                next = b.GetHicon();
            }
            Native.SendMessage(Handle, 0x0080, IntPtr.Zero, next);   // WM_SETICON, ICON_SMALL
            if (captionIcon != IntPtr.Zero) Native.DestroyIcon(captionIcon);
            captionIcon = next;
        }

        // The TextBox's font depends only on the DPI. Control.Font keeps a
        // font equal to the one it holds, so the new one is kept only if taken.
        private void Refont()
        {
            Font next;
            try { next = Font.FromHfont(skin.Ink.Handle(TextRole.Body)); }
            catch (ArgumentException) { next = new Font("Segoe UI", skin.M.Px(14), GraphicsUnit.Pixel); }
            if (apps.SetFont(next))
            {
                if (boxFont != null) boxFont.Dispose();
                boxFont = next;
            }
            else next.Dispose();
        }

        internal void Rescale(int dpi)
        {
            Ink old = skin.Ink;
            skin.M = new Metrics(dpi);
            skin.Ink = new Ink(dpi);
            old.Dispose();
            tallestStatus = 0;
            Refont();
            Restyle();
            SizeToDesign();
            list.Arrange();
            apps.Arrange();
            Arrange();
        }

        private void Retheme()
        {
            if (options.Theme == null) ApplyTheme(Theme.Current());
        }

        internal void ApplyTheme(Theme next)
        {
            if (next.Name == skin.Theme.Name && !next.HighContrast) return;
            skin.Theme = next;
            Restyle();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DPICHANGED)
            {
                if (options.Dpi == 0)
                {
                    Native.RECT suggested = (Native.RECT)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
                    Native.SetWindowPos(Handle, IntPtr.Zero, suggested.Left, suggested.Top, suggested.Right - suggested.Left, suggested.Bottom - suggested.Top, 0x0014);
                    Rescale((int)((long)m.WParam & 0xFFFF));
                }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == WM_SETTINGCHANGE || m.Msg == WM_SYSCOLORCHANGE || m.Msg == WM_THEMECHANGED) Retheme();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            Track();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Track();
        }

        private void Track()
        {
            if (pump != null) pump.SetVisible(Visible && WindowState != FormWindowState.Minimized);
        }

        // Hidden first: the last commands may take seconds to finish.
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Hide();
            pump.Dispose();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (pump != null) pump.Dispose();
                revealAnyway.Dispose();
                if (boxFont != null) boxFont.Dispose();
                skin.Ink.Dispose();
            }
            if (captionIcon != IntPtr.Zero) Native.DestroyIcon(captionIcon);
            captionIcon = IntPtr.Zero;
            base.Dispose(disposing);
        }
    }
}
