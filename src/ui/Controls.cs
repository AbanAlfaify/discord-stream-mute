using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace DiscordStreamMute
{
    internal enum ButtonKind { Primary, Secondary, Quiet, Remove }

    // Every button in the window. Its bounds are FocusInset larger than the
    // painted face on each side, so the 2 px focus ring at 2 px offset has room.
    internal sealed class ActionButton : Button
    {
        public ButtonKind Kind;
        public TextRole Role = TextRole.BodyStrong;
        public int Pad = 16;
        public int FaceHeight = Metrics.ButtonHeight;

        // A quiet button in text-2 instead of the accent, like Cancel.
        public bool Muted;
        public ActionView View;

        private readonly Skin skin;
        private bool hover;

        public ActionButton(Skin skin, ButtonKind kind)
        {
            this.skin = skin;
            Kind = kind;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UseMnemonic = false;
            if (kind == ButtonKind.Quiet)
            {
                Role = TextRole.Body;
                Pad = 8;
            }
        }

        public void SetView(ActionView view)
        {
            View = view;
            string label = view == null ? "" : view.Label;
            if (Text != label)
            {
                Text = label;
                Invalidate();
            }
        }

        public Size Preferred
        {
            get
            {
                Metrics m = skin.M;
                int face = Kind == ButtonKind.Remove ? m.Px(24) : skin.Ink.Width(Text, Role) + 2 * m.Px(Pad);
                return new Size(face + 2 * m.Px(Metrics.FocusInset), m.Px(FaceHeight) + 2 * m.Px(Metrics.FocusInset));
            }
        }

        public Rectangle Face
        {
            get
            {
                int inset = skin.M.Px(Metrics.FocusInset);
                return Rectangle.Inflate(ClientRectangle, -inset, -inset);
            }
        }

        // Places the painted face, not the control bounds.
        public void PlaceFace(int x, int y)
        {
            int inset = skin.M.Px(Metrics.FocusInset);
            Bounds = new Rectangle(new Point(x - inset, y - inset), Preferred);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme t = skin.Theme;
            Metrics m = skin.M;
            g.Clear(t.Ground);
            Rectangle face = Face;
            float radius = m.Pxf(4);
            Color text = t.Link;
            if (Kind == ButtonKind.Primary)
            {
                Glyphs.FillRounded(g, hover ? t.AccentHover : t.Accent, face, radius);
                text = t.OnAccent;
            }
            else if (Kind == ButtonKind.Secondary)
            {
                Glyphs.FillRounded(g, hover ? t.RaisedHover : t.Raised, face, radius);
                if (t.HighContrast) Glyphs.StrokeRounded(g, t.Line, face, radius, m.Px(1));
                text = t.Text;
            }
            else if (Kind == ButtonKind.Remove)
            {
                if (hover) Glyphs.FillRounded(g, t.Hover, face, radius);
                int size = m.Px(Glyphs.Size(Glyph.Remove));
                Glyphs.Draw(g, Glyph.Remove, new RectangleF(face.X + (face.Width - size) / 2, face.Y + (face.Height - size) / 2, size, size), t.Text3, t.Text3);
            }
            else if (Muted) text = t.Text2;

            if (Kind != ButtonKind.Remove)
            {
                int width = skin.Ink.Width(Text, Role);
                int lineHeight = skin.Ink.LineHeight(Role);
                int x = face.X + (face.Width - width) / 2;
                int top = face.Y + (face.Height - lineHeight) / 2;
                skin.Ink.Draw(g, Text, Role, text, new Rectangle(x, top, width + 2, lineHeight), false);
                if (Kind == ButtonKind.Quiet && hover)
                {
                    int y = top + skin.Ink.Baseline(Role) + m.Px(2);
                    using (SolidBrush brush = new SolidBrush(text)) g.FillRectangle(brush, x, y, width, Math.Max(1, m.Px(1)));
                }
            }
            if (Focused && ShowFocusCues) FocusRing.Draw(g, skin, face);
        }
    }

    // For the parts that are read but never focused: the status text, group
    // headers, the warning note, the list and the apps group. Without it oleacc
    // reports every enabled window as focusable, and UIA passes that on.
    internal sealed class ReadOnlyAccessible : Control.ControlAccessibleObject
    {
        public ReadOnlyAccessible(Control owner) : base(owner)
        {
        }

        public override AccessibleStates State
        {
            get { return base.State & ~AccessibleStates.Focusable; }
        }
    }

    internal static class FocusRing
    {
        // 2 px in the Focus token, 2 px outside `face`.
        public static void Draw(Graphics g, Skin skin, Rectangle face)
        {
            Metrics m = skin.M;
            int offset = m.Px(2), width = m.Px(2);
            Rectangle ring = Rectangle.Inflate(face, offset + width, offset + width);
            Glyphs.StrokeRounded(g, skin.Theme.Focus, ring, m.Pxf(4) + offset + width, width);
        }

        // The same ring drawn just inside `bounds`, for a control as wide as its list.
        public static void DrawInside(Graphics g, Skin skin, Rectangle bounds)
        {
            Metrics m = skin.M;
            Glyphs.StrokeRounded(g, skin.Theme.Focus, bounds, m.Pxf(4), m.Px(2));
        }
    }

    // One playback device. A real CheckBox, so role, checked state, Space and
    // the default action come from WinForms. AutoCheck is off: a click asks
    // the world, and the tick follows the view.
    internal sealed class DeviceRow : CheckBox
    {
        public RowView View;
        public event Action<DeviceRow, Keys> Navigate;

        private readonly Skin skin;
        private bool hover;

        public DeviceRow(Skin skin)
        {
            this.skin = skin;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoCheck = false;
            UseMnemonic = false;
        }

        public void SetView(RowView view)
        {
            if (view.Same(View)) return;
            View = view;
            bool renamed = AccessibleName != view.SpokenName;
            AccessibleName = view.SpokenName;
            AccessibleDescription = view.SpokenHelp;
            bool rechecked = Checked != view.Checked;
            Checked = view.Checked;
            // A Checked change raises its own name change; the state text can change without one.
            if (renamed && !rechecked && IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
            Invalidate();
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new RowAccessible(this);
        }

        // UIA passes Help on as HelpText; accDescription reaches only LegacyIAccessible.
        private sealed class RowAccessible : CheckBoxAccessibleObject
        {
            private readonly DeviceRow row;

            public RowAccessible(DeviceRow row) : base(row)
            {
                this.row = row;
            }

            public override string Help
            {
                get { return row.View == null ? null : row.View.SpokenHelp; }
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (DeviceList.IsNavigation(keyData) && Navigate != null)
            {
                Navigate(this, keyData);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme t = skin.Theme;
            Metrics m = skin.M;
            Ink ink = skin.Ink;
            g.Clear(t.Ground);
            if (View == null) return;
            if (hover) Glyphs.FillRounded(g, t.Hover, ClientRectangle, m.Pxf(4));

            Rectangle box = new Rectangle(m.Px(8), (Height - m.Px(20)) / 2, m.Px(20), m.Px(20));
            if (View.Checked)
            {
                Glyphs.FillRounded(g, hover ? t.AccentHover : t.Accent, box, m.Pxf(4));
                int check = m.Px(12);
                Glyphs.Draw(g, Glyph.Check, new RectangleF(box.X + (box.Width - check) / 2, box.Y + (box.Height - check) / 2, check, check), t.OnAccent, t.OnAccent);
            }
            else
            {
                if (hover) Glyphs.FillRounded(g, t.Hover, box, m.Pxf(4));
                Glyphs.StrokeRounded(g, hover ? t.Text3 : t.Control, box, m.Pxf(4), m.Px(1));
            }
            if (Focused && ShowFocusCues) FocusRing.Draw(g, skin, box);

            int right = Width - m.Px(8);
            int stateWidth = 0;
            if (View.StateText.Length > 0)
            {
                TextRole role = TextRole.Caption;
                int textWidth = ink.Width(View.StateText, role);
                Glyph? glyph = StateGlyph(View.State);
                int glyphSize = glyph.HasValue ? m.Px(Glyphs.Size(glyph.Value)) : 0;
                int gap = glyph.HasValue ? m.Px(8) : 0;
                stateWidth = glyphSize + gap + textWidth;
                int x = right - stateWidth;
                Color color = StateColor(View.State, t);
                if (glyph.HasValue)
                {
                    Glyphs.Draw(g, glyph.Value, new RectangleF(x, (Height - glyphSize) / 2, glyphSize, glyphSize), color, color);
                }
                int lineHeight = ink.LineHeight(role);
                ink.Draw(g, View.StateText, role, color, new Rectangle(x + glyphSize + gap, (Height - lineHeight) / 2, textWidth + 2, lineHeight), false);
            }

            int nameX = m.Px(44);
            int available = right - (stateWidth > 0 ? stateWidth + m.Px(16) : 0) - nameX;
            int baseline = (Height - ink.LineHeight(TextRole.Body)) / 2 + ink.Baseline(TextRole.Body);
            int nameWidth = Math.Min(ink.Width(View.Name, TextRole.Body), available);
            ink.DrawOnBaseline(g, View.Name, TextRole.Body, t.Text, nameX, baseline, nameWidth + 1);
            int captionX = nameX + nameWidth + m.Px(8);
            if (View.Caption.Length > 0 && captionX < nameX + available)
            {
                ink.DrawOnBaseline(g, View.Caption, TextRole.Caption, View.CaptionWarns ? t.Warning : t.Text3, captionX, baseline, nameX + available - captionX);
            }
        }

        public static Glyph? StateGlyph(RowState state)
        {
            if (state == RowState.Muted) return Glyph.Dot;
            if (state == RowState.Paused) return Glyph.Bars;
            if (state == RowState.NotConnected) return Glyph.NotConnected;
            return null;
        }

        public static Color StateColor(RowState state, Theme t)
        {
            if (state == RowState.Muted) return t.Link;
            if (state == RowState.NotMuted || state == RowState.Paused) return t.Text2;
            return t.Text3;
        }
    }

    // The inline Voice chat warning under a picked Voice chat row.
    internal sealed class WarningNote : Control
    {
        private readonly Skin skin;

        public WarningNote(Skin skin)
        {
            this.skin = skin;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.Alert;
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new ReadOnlyAccessible(this);
        }

        public void SetText(string text)
        {
            if (Text == text) return;
            Text = text;
            AccessibleName = text;
            Invalidate();
        }

        public int HeightFor(int width)
        {
            Metrics m = skin.M;
            return skin.Ink.Measure(Text, TextRole.Caption, TextWidth(width)).Height + m.Px(8);
        }

        private int TextWidth(int width)
        {
            return width - skin.M.Px(68) - skin.M.Px(8);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Metrics m = skin.M;
            g.Clear(skin.Theme.Ground);
            int size = m.Px(16);
            Glyphs.Draw(g, Glyph.Warning, new RectangleF(m.Px(44), 0, size, size), skin.Theme.Warning, skin.Theme.Warning);
            skin.Ink.Draw(g, Text, TextRole.Caption, skin.Theme.Warning, new Rectangle(m.Px(68), 0, TextWidth(Width), Height), false);
        }
    }

    // "Show all playback devices  7 more". Reports expanded or collapsed.
    internal sealed class FoldButton : Button
    {
        public bool Expanded;
        public string Count = "";
        public event Action<FoldButton, Keys> Navigate;

        private readonly Skin skin;
        private bool hover;

        public FoldButton(Skin skin)
        {
            this.skin = skin;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UseMnemonic = false;
        }

        public void SetView(string label, string count, bool expanded)
        {
            if (Text == label && Count == count && Expanded == expanded) return;
            bool changed = Expanded != expanded;
            Text = label;
            Count = count;
            Expanded = expanded;
            // UIA gives a push button no ExpandCollapse pattern, so the state is in the name too.
            AccessibleName = (count.Length > 0 ? label + ", " + count : label) + (expanded ? ", expanded" : ", collapsed");
            if (changed && IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
            Invalidate();
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new FoldAccessible(this);
        }

        private sealed class FoldAccessible : ControlAccessibleObject
        {
            private readonly FoldButton fold;

            public FoldAccessible(FoldButton fold) : base(fold)
            {
                this.fold = fold;
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.PushButton; }
            }

            public override AccessibleStates State
            {
                get { return base.State | (fold.Expanded ? AccessibleStates.Expanded : AccessibleStates.Collapsed); }
            }

            public override string DefaultAction
            {
                get { return fold.Expanded ? "Collapse" : "Expand"; }
            }

            public override void DoDefaultAction()
            {
                fold.PerformClick();
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (DeviceList.IsNavigation(keyData) && Navigate != null)
            {
                Navigate(this, keyData);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme t = skin.Theme;
            Metrics m = skin.M;
            Ink ink = skin.Ink;
            g.Clear(t.Ground);
            if (hover) Glyphs.FillRounded(g, t.Hover, ClientRectangle, m.Pxf(4));
            int size = m.Px(12);
            int x = m.Px(8);
            Glyphs.Draw(g, Expanded ? Glyph.ChevronUp : Glyph.ChevronDown, new RectangleF(x, (Height - size) / 2, size, size), t.Text2, t.Text2);
            x += size + m.Px(8);
            int labelWidth = ink.Width(Text, TextRole.Body);
            ink.Draw(g, Text, TextRole.Body, t.Text2, new Rectangle(x, (Height - ink.LineHeight(TextRole.Body)) / 2, labelWidth + 2, ink.LineHeight(TextRole.Body)), false);
            if (Count.Length > 0)
            {
                x += labelWidth + m.Px(8);
                ink.Draw(g, Count, TextRole.Caption, t.Text3, new Rectangle(x, (Height - ink.LineHeight(TextRole.Caption)) / 2, Width, ink.LineHeight(TextRole.Caption)), false);
            }
            if (Focused && ShowFocusCues) FocusRing.DrawInside(g, skin, ClientRectangle);
        }
    }

    // "Elgato Virtual Audio  6" above a group in the fold.
    internal sealed class GroupHeader : Control
    {
        public string Count = "";
        private readonly Skin skin;

        public GroupHeader(Skin skin)
        {
            this.skin = skin;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.StaticText;
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new ReadOnlyAccessible(this);
        }

        public void SetView(GroupView view)
        {
            if (Text == view.Title && Count == view.Count) return;
            Text = view.Title;
            Count = view.Count;
            AccessibleName = view.Title + ", " + view.Count;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Metrics m = skin.M;
            Ink ink = skin.Ink;
            g.Clear(skin.Theme.Ground);
            int baseline = m.Px(12) + ink.Baseline(TextRole.CaptionStrong);
            int width = ink.Width(Text, TextRole.CaptionStrong);
            ink.DrawOnBaseline(g, Text, TextRole.CaptionStrong, skin.Theme.Text2, m.Px(8), baseline, width + 1);
            ink.DrawOnBaseline(g, Count, TextRole.Caption, skin.Theme.Text3, m.Px(8) + width + m.Px(8), baseline, Width);
        }
    }

    // A fixed viewport over the device rows, the fold button and the group
    // headers. Rows are real child windows, keyed by device, so a tick
    // repaints one row and never moves another. The list is one tab stop:
    // arrows, Home and End move between rows and the fold button. The right
    // ScrollColumn is the list's own: a 4 px thumb in the Control token is
    // painted there while the list overflows, beside the rows, never on them.
    internal sealed class DeviceList : Control
    {
        public event Action<RowView> RowToggled;
        public event Action FoldToggled;

        public const int ScrollColumn = 8;

        private readonly Skin skin;
        private readonly Control content;
        private readonly FoldButton fold;
        private readonly Dictionary<DeviceKey, DeviceRow> rows = new Dictionary<DeviceKey, DeviceRow>();
        private readonly Dictionary<DeviceKey, WarningNote> notes = new Dictionary<DeviceKey, WarningNote>();
        private readonly Dictionary<string, GroupHeader> headers = new Dictionary<string, GroupHeader>();

        // In visual order, with the gap above each item in dips.
        private readonly List<KeyValuePair<Control, int>> items = new List<KeyValuePair<Control, int>>();
        private Control current;
        private int scroll;
        private int contentHeight;
        private bool trailingSpace;
        private int dragFrom = -1, dragScroll;

        public DeviceList(Skin skin)
        {
            this.skin = skin;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.Grouping;
            AccessibleName = "Where should Discord stay muted?";

            content = new ListContent(skin);
            Controls.Add(content);

            fold = new FoldButton(skin);
            fold.Click += delegate { if (FoldToggled != null) FoldToggled(); };
            fold.Navigate += delegate(FoldButton f, Keys k) { Step(f, k); };
            fold.GotFocus += delegate { Current(fold); };
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new ReadOnlyAccessible(this);
        }

        public static bool IsNavigation(Keys key)
        {
            return key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right || key == Keys.Home || key == Keys.End;
        }

        private sealed class ListContent : Control
        {
            private readonly Skin skin;

            public ListContent(Skin skin)
            {
                this.skin = skin;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
                AccessibleName = "Playback devices";
            }

            protected override AccessibleObject CreateAccessibilityInstance()
            {
                return new ReadOnlyAccessible(this);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(skin.Theme.Ground);
            }
        }

        public IEnumerable<DeviceRow> Rows
        {
            get { return rows.Values; }
        }

        public void Show(WindowView view)
        {
            items.Clear();
            HashSet<DeviceKey> seen = new HashSet<DeviceKey>();
            foreach (RowView row in view.Top) AddRow(row, seen, 0);
            if (view.FoldLabel != null)
            {
                fold.SetView(view.FoldLabel, view.FoldCount, view.Expanded);
                Attach(fold);
                items.Add(new KeyValuePair<Control, int>(fold, 8));
            }
            else Detach(fold);

            HashSet<string> titles = new HashSet<string>();
            foreach (GroupView group in view.Rest)
            {
                GroupHeader header;
                if (!headers.TryGetValue(group.Title, out header))
                {
                    header = new GroupHeader(skin);
                    headers[group.Title] = header;
                }
                header.SetView(group);
                Attach(header);
                items.Add(new KeyValuePair<Control, int>(header, 0));
                titles.Add(group.Title);
                foreach (RowView row in group.Rows) AddRow(row, seen, 0);
            }
            trailingSpace = view.Rest.Count > 0;

            foreach (DeviceKey key in new List<DeviceKey>(rows.Keys))
            {
                if (!seen.Contains(key))
                {
                    DeviceRow row = rows[key];
                    rows.Remove(key);
                    if (current == row) current = null;
                    row.Dispose();
                }
            }
            foreach (DeviceKey key in new List<DeviceKey>(notes.Keys))
            {
                if (!seen.Contains(key) || rows[key].View.Warning == null)
                {
                    notes[key].Dispose();
                    notes.Remove(key);
                }
            }
            foreach (string title in new List<string>(headers.Keys))
            {
                if (!titles.Contains(title))
                {
                    headers[title].Dispose();
                    headers.Remove(title);
                }
            }
            if (current == fold && fold.Parent == null) current = null;
            Arrange();
        }

        private void AddRow(RowView view, HashSet<DeviceKey> seen, int gap)
        {
            DeviceRow row;
            if (!rows.TryGetValue(view.Key, out row))
            {
                row = new DeviceRow(skin);
                row.Click += delegate(object sender, EventArgs e)
                {
                    DeviceRow r = (DeviceRow)sender;
                    if (RowToggled != null) RowToggled(r.View);
                };
                row.Navigate += delegate(DeviceRow r, Keys k) { Step(r, k); };
                row.GotFocus += delegate(object sender, EventArgs e) { Current((Control)sender); };
                rows[view.Key] = row;
            }
            row.SetView(view);
            Attach(row);
            items.Add(new KeyValuePair<Control, int>(row, gap));
            seen.Add(view.Key);
            if (view.Warning != null)
            {
                WarningNote note;
                if (!notes.TryGetValue(view.Key, out note))
                {
                    note = new WarningNote(skin);
                    notes[view.Key] = note;
                }
                note.SetText(view.Warning);
                Attach(note);
                items.Add(new KeyValuePair<Control, int>(note, 0));
            }
        }

        private void Attach(Control control)
        {
            if (control.Parent != content) content.Controls.Add(control);
        }

        private void Detach(Control control)
        {
            if (control.Parent == content) content.Controls.Remove(control);
        }

        // Lays out every item from the top. Called on Show, resize and DPI change.
        public void Arrange()
        {
            Metrics m = skin.M;
            int y = 0;
            int width = Math.Max(0, Width - m.Px(ScrollColumn));
            int index = 0;
            foreach (KeyValuePair<Control, int> item in items)
            {
                Control c = item.Key;
                y += m.Px(item.Value);
                int height;
                if (c is DeviceRow) height = m.Px(Metrics.RowHeight);
                else if (c is WarningNote) height = ((WarningNote)c).HeightFor(width);
                else height = m.Px(32);
                c.Bounds = new Rectangle(0, y, width, height);
                // Screen readers read children in this order, so it follows the screen.
                content.Controls.SetChildIndex(c, index);
                c.TabIndex = index++;
                y += height;
            }
            if (trailingSpace) y += m.Px(8);
            contentHeight = y;
            UpdateTabStops();
            content.Bounds = new Rectangle(0, -scroll, width, Math.Max(contentHeight, Height));
            ScrollTo(scroll);
        }

        private List<Control> Focusables()
        {
            List<Control> list = new List<Control>();
            foreach (KeyValuePair<Control, int> item in items)
            {
                if (item.Key is DeviceRow || item.Key is FoldButton) list.Add(item.Key);
            }
            return list;
        }

        // Exactly one item is a tab stop: the one that last had focus, else the first.
        private void UpdateTabStops()
        {
            List<Control> list = Focusables();
            if (current == null || !list.Contains(current)) current = list.Count > 0 ? list[0] : null;
            foreach (Control c in list) c.TabStop = c == current;
        }

        private void Current(Control control)
        {
            current = control;
            UpdateTabStops();
            EnsureVisible(control);
        }

        // Left and Right move like Up and Down, and nothing wraps.
        private void Step(Control from, Keys key)
        {
            List<Control> list = Focusables();
            int i = list.IndexOf(from);
            if (i < 0 || list.Count == 0) return;
            if (key == Keys.Up || key == Keys.Left) i = Math.Max(0, i - 1);
            else if (key == Keys.Down || key == Keys.Right) i = Math.Min(list.Count - 1, i + 1);
            else if (key == Keys.Home) i = 0;
            else if (key == Keys.End) i = list.Count - 1;
            // WinForms shows focus cues for Tab only; an arrow is a keyboard move too.
            Form form = FindForm();
            if (form != null) Native.SendMessage(form.Handle, 0x0127, (IntPtr)0x00010002, IntPtr.Zero);   // WM_CHANGEUISTATE, UIS_CLEAR, UISF_HIDEFOCUS
            list[i].Focus();
        }

        private void EnsureVisible(Control control)
        {
            if (control.Top - scroll < 0) ScrollTo(control.Top);
            else if (control.Bottom - scroll > Height) ScrollTo(control.Bottom - Height);
        }

        private void ScrollTo(int value)
        {
            int max = Math.Max(0, contentHeight - Height);
            value = Math.Max(0, Math.Min(max, value));
            scroll = value;
            if (content.Top != -scroll) content.Top = -scroll;
            Invalidate(new Rectangle(Width - skin.M.Px(ScrollColumn), 0, skin.M.Px(ScrollColumn), Height));
        }

        private Rectangle Thumb
        {
            get
            {
                if (contentHeight <= Height || contentHeight == 0) return Rectangle.Empty;
                Metrics m = skin.M;
                int height = Math.Max(m.Px(24), Height * Height / contentHeight);
                int top = (Height - height) * scroll / Math.Max(1, contentHeight - Height);
                return new Rectangle(Width - m.Px(ScrollColumn) + m.Px(2), top, m.Px(4), height);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Rectangle thumb = Thumb;
            if (!thumb.IsEmpty && e.X >= thumb.Left - skin.M.Px(2) && e.Y >= thumb.Top && e.Y < thumb.Bottom)
            {
                dragFrom = e.Y;
                dragScroll = scroll;
                Capture = true;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragFrom >= 0)
            {
                int track = Math.Max(1, Height - Thumb.Height);
                ScrollTo(dragScroll + (e.Y - dragFrom) * (contentHeight - Height) / track);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            dragFrom = -1;
            Capture = false;
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int lines = Math.Max(1, SystemInformation.MouseWheelScrollLines);
            ScrollTo(scroll - e.Delta * skin.M.Px(Metrics.RowHeight) * lines / (3 * 120));
            HandledMouseEventArgs handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Arrange();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(skin.Theme.Ground);
            Rectangle thumb = Thumb;
            if (!thumb.IsEmpty) Glyphs.FillRounded(e.Graphics, skin.Theme.Control, thumb, thumb.Width / 2f);
        }
    }

    // A TextBox whose placeholder is painted in the Placeholder token, and
    // which takes Enter and Escape itself.
    internal sealed class DraftBox : TextBox
    {
        public string Placeholder = "";
        public event Action Commit;
        public event Action Abandon;
        public Skin Skin;

        // Why Enter did not add the draft, until the text changes.
        public string Error;

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new DraftAccessible(this);
        }

        // The placeholder and the error are painted; Help is how UIA reads them (HelpText).
        private sealed class DraftAccessible : ControlAccessibleObject
        {
            private readonly DraftBox box;

            public DraftAccessible(DraftBox box) : base(box)
            {
                this.box = box;
            }

            public override string Help
            {
                get { return box.Error ?? box.Placeholder; }
            }
        }

        public void Announce(string text)
        {
            if (!IsHandleCreated) return;
            AccessibilityNotifyClients(AccessibleEvents.DescriptionChange, -1);
            try
            {
                AccessibilityObject.RaiseAutomationNotification(System.Windows.Forms.Automation.AutomationNotificationKind.ActionAborted,
                    System.Windows.Forms.Automation.AutomationNotificationProcessing.ImportantMostRecent, text);
            }
            catch (Exception) { }
        }

        protected override bool IsInputKey(Keys keyData)
        {
            return keyData == Keys.Enter || keyData == Keys.Escape || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && Commit != null)
            {
                e.SuppressKeyPress = true;
                Commit();
                return;
            }
            if (e.KeyCode == Keys.Escape && Abandon != null)
            {
                e.SuppressKeyPress = true;
                Abandon();
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            Invalidate();
            base.OnTextChanged(e);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x000F && TextLength == 0 && Skin != null)
            {
                using (Graphics g = CreateGraphics())
                {
                    Ink ink = Skin.Ink;
                    int top = (Height - ink.LineHeight(TextRole.Body)) / 2;
                    ink.Draw(g, Placeholder, TextRole.Body, Skin.Theme.Placeholder, new Rectangle(1, top, Width, ink.LineHeight(TextRole.Body)), true);
                }
            }
        }
    }

    // The field around a DraftBox: 32 high, the Field token, a 1 px Control
    // border that turns into the focus ring or a warning.
    internal sealed class InputBox : Control
    {
        public readonly DraftBox Box = new DraftBox();
        public bool Warns;
        private readonly Skin skin;

        public InputBox(Skin skin)
        {
            this.skin = skin;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Box.BorderStyle = BorderStyle.None;
            Box.Skin = skin;
            Box.Placeholder = "Process name, like Spotify";
            Box.AccessibleName = "Apps to mute";
            Box.GotFocus += delegate { Invalidate(); };
            Box.LostFocus += delegate { Invalidate(); };
            Controls.Add(Box);
        }

        public void Restyle()
        {
            Box.BackColor = skin.Theme.Field;
            Box.ForeColor = skin.Theme.Text;
            Invalidate();
        }

        // False when the box kept its font because the new one equals it.
        public bool SetFont(Font font)
        {
            Box.Font = font;
            Arrange();
            return ReferenceEquals(Box.Font, font);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Arrange();
        }

        private void Arrange()
        {
            Metrics m = skin.M;
            int pad = m.Px(8);
            int height = Box.PreferredHeight;
            Box.Bounds = new Rectangle(pad, (Height - height) / 2, Math.Max(1, Width - 2 * pad), height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme t = skin.Theme;
            Metrics m = skin.M;
            g.Clear(t.Ground);
            Glyphs.FillRounded(g, t.Field, ClientRectangle, m.Pxf(4));
            if (!Box.Focused)
            {
                Glyphs.StrokeRounded(g, Warns ? t.Warning : t.Control, ClientRectangle, m.Pxf(4), m.Px(1));
                return;
            }
            Glyphs.StrokeRounded(g, t.Focus, ClientRectangle, m.Pxf(4), m.Px(2));
            // The field keeps focus after a refused Enter, so the warning goes just inside the ring.
            if (Warns) Glyphs.StrokeRounded(g, t.Warning, Rectangle.Inflate(ClientRectangle, -m.Px(2), -m.Px(2)), m.Pxf(2), m.Px(1));
        }
    }

    // "Apps to mute": the names, a remove button for each but the first,
    // "Add app", and the inline TextBox that replaces them while adding.
    internal sealed class AppsLine : Control
    {
        public event Action<string> AppAdded;
        public event Action<string> AppRemoved;
        public event Action HeightChanged;

        private readonly Skin skin;
        private readonly ActionButton add, confirm, cancel;
        private readonly InputBox input;
        private readonly List<ActionButton> removes = new List<ActionButton>();
        private List<string> apps = new List<string>();
        private readonly List<KeyValuePair<string, Point>> names = new List<KeyValuePair<string, Point>>();
        private bool adding;
        private string error;

        public AppsLine(Skin skin)
        {
            this.skin = skin;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.Grouping;
            AccessibleName = "Apps to mute";

            add = Quiet("Add app", false, 24);
            add.Click += delegate { Open(); };
            confirm = new ActionButton(skin, ButtonKind.Primary);
            confirm.Pad = 12;
            confirm.Text = "Add";
            confirm.Click += delegate { Commit(); };
            cancel = Quiet("Cancel", true, 32);
            cancel.Click += delegate { Close(); };
            input = new InputBox(skin);
            input.Box.Commit += Commit;
            input.Box.Abandon += Close;
            input.Box.TextChanged += delegate
            {
                if (error == null) return;
                SetError(null);
                Changed();
            };
            Controls.Add(add);
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new ReadOnlyAccessible(this);
        }

        private void SetError(string text)
        {
            error = text;
            input.Box.Error = text;
            input.Box.AccessibleDescription = text;
            input.Warns = text != null;
            input.Invalidate();
        }

        private ActionButton Quiet(string text, bool muted, int faceHeight)
        {
            ActionButton b = new ActionButton(skin, ButtonKind.Quiet);
            b.Pad = 4;
            b.FaceHeight = faceHeight;
            b.Muted = muted;
            b.Text = text;
            return b;
        }

        public int DesiredHeight
        {
            get { return skin.M.Px(40) + (error != null ? skin.M.Px(20) : 0); }
        }

        public void Show(List<string> view)
        {
            if (string.Join("\n", view.ToArray()) == string.Join("\n", apps.ToArray())) return;
            apps = new List<string>(view);
            // The names are painted, so the group's name carries them for screen readers.
            AccessibleName = "Apps to mute, " + string.Join(", ", apps.ToArray());
            int focused = removes.FindIndex(delegate(ActionButton b) { return b.Focused; });
            List<ActionButton> old = new List<ActionButton>(removes);
            removes.Clear();
            for (int i = 1; i < apps.Count; i++)
            {
                string app = apps[i];
                ActionButton remove = new ActionButton(skin, ButtonKind.Remove);
                remove.AccessibleName = "Remove " + app;
                remove.Click += delegate { if (AppRemoved != null) AppRemoved(app); };
                removes.Add(remove);
            }
            // A removed app's button had focus: the one now in its place, or Add app, takes it.
            Rebuild(focused < 0 ? null : focused < removes.Count ? removes[focused] : (Control)add);
            foreach (ActionButton b in old) b.Dispose();
        }

        private void Open()
        {
            adding = true;
            input.Box.Text = "";
            Rebuild(input.Box);
        }

        private void Close()
        {
            adding = false;
            SetError(null);
            Rebuild(add);
            Changed();
        }

        private void Commit()
        {
            string name;
            string problem = Presenter.CheckApp(input.Box.Text, apps, out name);
            if (problem != null)
            {
                SetError(problem);
                input.Box.Announce(problem);
                Changed();
                Invalidate();
                return;
            }
            if (name.Length > 0 && AppAdded != null) AppAdded(name);
            Close();
        }

        private void Changed()
        {
            if (HeightChanged != null) HeightChanged();
        }

        // Puts the children that belong to the current mode in tab and
        // reading order. `focus` takes focus before the old children leave:
        // removing the focused control first would drop focus on the group
        // or send it through the top of the window.
        private void Rebuild(Control focus)
        {
            SuspendLayout();
            List<Control> wanted = new List<Control>();
            if (adding)
            {
                wanted.Add(input);
                wanted.Add(confirm);
                wanted.Add(cancel);
            }
            else
            {
                wanted.AddRange(removes.ToArray());
                wanted.Add(add);
            }
            for (int i = 0; i < wanted.Count; i++)
            {
                if (wanted[i].Parent != this) Controls.Add(wanted[i]);
                Controls.SetChildIndex(wanted[i], i);
                wanted[i].TabIndex = i;
            }
            Arrange();
            if (focus != null) focus.Focus();
            foreach (Control c in new List<Control>(OfType(Controls)))
            {
                if (!wanted.Contains(c)) Controls.Remove(c);
            }
            ResumeLayout();
        }

        private static IEnumerable<Control> OfType(ControlCollection controls)
        {
            foreach (Control c in controls) yield return c;
        }

        public void Restyle()
        {
            input.Restyle();
            Invalidate(true);
        }

        public bool SetFont(Font font)
        {
            bool taken = input.SetFont(font);
            Arrange();
            return taken;
        }

        // Right-aligned to the face edge at Width - inset. Names are painted,
        // buttons are placed by their faces.
        public void Arrange()
        {
            Metrics m = skin.M;
            Ink ink = skin.Ink;
            int inset = m.Px(Metrics.FocusInset);
            int row = m.Px(40);
            int right = Width - inset;
            names.Clear();
            if (adding)
            {
                int x = right - cancel.Preferred.Width + 2 * inset;
                cancel.PlaceFace(x, (row - m.Px(32)) / 2);
                x -= m.Px(8) + confirm.Preferred.Width - 2 * inset;
                confirm.PlaceFace(x, (row - m.Px(32)) / 2);
                x -= m.Px(8) + m.Px(184);
                input.Bounds = new Rectangle(x, (row - m.Px(32)) / 2, m.Px(184), m.Px(32));
            }
            else
            {
                int x = right - (add.Preferred.Width - 2 * inset);
                add.PlaceFace(x, (row - m.Px(24)) / 2);
                x -= m.Px(16);
                for (int i = apps.Count - 1; i >= 0; i--)
                {
                    if (i > 0)
                    {
                        ActionButton remove = removes[i - 1];
                        x -= m.Px(24);
                        remove.PlaceFace(x, (row - m.Px(24)) / 2);
                        x -= m.Px(4);
                    }
                    string label = apps[i] + (i < apps.Count - 1 ? "," : "");
                    x -= ink.Width(label, TextRole.Body);
                    names.Insert(0, new KeyValuePair<string, Point>(label, new Point(x, (row - ink.LineHeight(TextRole.Body)) / 2)));
                    x -= m.Px(8);
                }
            }
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Arrange();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme t = skin.Theme;
            Metrics m = skin.M;
            Ink ink = skin.Ink;
            g.Clear(t.Ground);
            int inset = m.Px(Metrics.FocusInset);
            int row = m.Px(40);
            int line = ink.LineHeight(TextRole.Body);
            ink.Draw(g, "Apps to mute", TextRole.Body, t.Text2, new Rectangle(inset, (row - line) / 2, Width, line), false);
            foreach (KeyValuePair<string, Point> name in names)
            {
                ink.Draw(g, name.Key, TextRole.Body, t.Text, new Rectangle(name.Value, new Size(ink.Width(name.Key, TextRole.Body) + 2, line)), false);
            }
            if (error != null)
            {
                int width = ink.Width(error, TextRole.Caption);
                ink.Draw(g, error, TextRole.Caption, t.Warning, new Rectangle(input.Left, row, width + 2, ink.LineHeight(TextRole.Caption)), false);
            }
        }
    }

    // Start with Windows. A CheckBox, so it reads as checked or not.
    internal sealed class ToggleSwitch : CheckBox
    {
        private readonly Skin skin;
        private bool hover;

        public ToggleSwitch(Skin skin)
        {
            this.skin = skin;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoCheck = false;
            AccessibleName = "Start with Windows";
        }

        public Size Preferred
        {
            get
            {
                Metrics m = skin.M;
                int inset = m.Px(Metrics.FocusInset);
                return new Size(m.Px(40) + 2 * inset, m.Px(20) + 2 * inset);
            }
        }

        protected override void OnCheckedChanged(EventArgs e)
        {
            Invalidate();
            base.OnCheckedChanged(e);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme t = skin.Theme;
            Metrics m = skin.M;
            g.Clear(t.Ground);
            int inset = m.Px(Metrics.FocusInset);
            Rectangle face = new Rectangle(inset, inset, m.Px(40), m.Px(20));
            float radius = face.Height / 2f;
            if (Checked) Glyphs.FillRounded(g, hover ? t.AccentHover : t.Accent, face, radius);
            else if (hover) Glyphs.FillRounded(g, t.Hover, face, radius);
            Glyphs.StrokeRounded(g, Checked ? (hover ? t.AccentHover : t.Accent) : t.Control, face, radius, m.Px(1));
            int knob = m.Px(12);
            int knobX = face.X + (Checked ? m.Px(23) : m.Px(3));
            Glyphs.FillRounded(g, Checked ? t.OnAccent : t.Text2, new RectangleF(knobX, face.Y + m.Px(3), knob, knob), knob / 2f);
            if (Focused && ShowFocusCues)
            {
                int offset = m.Px(2), width = m.Px(2);
                Glyphs.StrokeRounded(g, t.Focus, Rectangle.Inflate(face, offset + width, offset + width), radius + offset + width, width);
            }
        }
    }

    // The eyebrow, the 28 px sentence, the supporting line and up to three
    // buttons. A screen reader reads it as one static text, and hears it
    // again without moving focus when the status changes.
    internal sealed class StatusPanel : Control
    {
        public readonly ActionButton Primary, Secondary, Quiet;
        public event Action<ActionView> Clicked;

        private readonly Skin skin;
        private StatusView view;

        public StatusPanel(Skin skin)
        {
            this.skin = skin;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.StaticText;
            Primary = Button(ButtonKind.Primary, 0);
            Secondary = Button(ButtonKind.Secondary, 1);
            Quiet = Button(ButtonKind.Quiet, 2);
        }

        private ActionButton Button(ButtonKind kind, int index)
        {
            ActionButton b = new ActionButton(skin, kind);
            b.TabIndex = index;
            b.Click += delegate(object sender, EventArgs e)
            {
                ActionButton clicked = (ActionButton)sender;
                if (clicked.View != null && Clicked != null) Clicked(clicked.View);
            };
            return b;
        }

        public StatusView View
        {
            get { return view; }
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new ReadOnlyAccessible(this);
        }

        public void Show(StatusView next)
        {
            bool spokenChanged = view == null || view.Spoken != next.Spoken;
            bool announce = view != null && spokenChanged;
            view = next;
            Primary.SetView(next.Primary);
            Secondary.SetView(next.Secondary);
            Quiet.SetView(next.Quiet);
            ActionButton[] buttons = { Primary, Secondary, Quiet };
            bool[] shown = { next.Primary != null, next.Secondary != null, next.Quiet != null };
            ActionButton focused = null, first = null;
            for (int i = 0; i < buttons.Length; i++)
            {
                if (buttons[i].Focused) focused = buttons[i];
                if (!shown[i]) continue;
                if (first == null) first = buttons[i];
                if (buttons[i].Parent != this) Controls.Add(buttons[i]);
            }
            int index = 0;
            for (int i = 0; i < buttons.Length; i++)
            {
                if (shown[i]) Controls.SetChildIndex(buttons[i], index++);
            }
            // Pause muting turns into Resume muting: focus follows to the
            // button now shown, before the pressed one leaves. Removing it
            // first would leave focus on this static text.
            if (focused != null && !shown[Array.IndexOf(buttons, focused)])
            {
                if (first != null) first.Focus();
                else FindForm().SelectNextControl(this, true, true, true, true);
            }
            for (int i = 0; i < buttons.Length; i++)
            {
                if (!shown[i] && buttons[i].Parent == this) Controls.Remove(buttons[i]);
            }
            if (spokenChanged)
            {
                AccessibleName = next.Spoken;
                Invalidate();
            }
            if (announce && IsHandleCreated) Announce(next.Spoken);
        }

        private void Announce(string text)
        {
            AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
            try
            {
                AccessibilityObject.RaiseAutomationNotification(System.Windows.Forms.Automation.AutomationNotificationKind.Other,
                    System.Windows.Forms.Automation.AutomationNotificationProcessing.MostRecent, text);
            }
            catch (Exception) { }
        }

        private int TextWidth
        {
            get { return Width - 2 * skin.M.Px(Metrics.FocusInset); }
        }

        // Places the buttons and returns where the last text or button face ends.
        public int Arrange()
        {
            Metrics m = skin.M;
            Ink ink = skin.Ink;
            int inset = m.Px(Metrics.FocusInset);
            if (view == null) return 0;
            int y = m.Px(16) + m.Px(8);
            y += ink.Measure(view.Headline, TextRole.Headline, TextWidth).Height + m.Px(8);
            y += ink.Measure(view.Sub, TextRole.Body, TextWidth).Height;
            bool buttons = view.Primary != null || view.Secondary != null || view.Quiet != null;
            if (!buttons) return y;
            y += m.Px(24);
            int x = inset;
            foreach (ActionButton b in new[] { Primary, Secondary, Quiet })
            {
                if (b.Parent != this) continue;
                // A quiet button that leads the row lines its label up with the text above.
                if (x == inset && b.Kind == ButtonKind.Quiet) x -= m.Px(b.Pad);
                b.PlaceFace(x, y);
                x += b.Preferred.Width - 2 * inset + m.Px(8);
            }
            return y + m.Px(32);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme t = skin.Theme;
            Metrics m = skin.M;
            Ink ink = skin.Ink;
            g.Clear(t.Ground);
            if (view == null) return;
            int inset = m.Px(Metrics.FocusInset);
            Color eyebrow = EyebrowColor(view.Kind, t);
            int size = m.Px(16);
            Glyphs.Draw(g, EyebrowGlyph(view.Kind), new RectangleF(inset, 0, size, size), eyebrow, t.OnAccent);
            ink.Draw(g, view.Eyebrow, TextRole.CaptionStrong, eyebrow, new Rectangle(inset + size + m.Px(8), 0, TextWidth, m.Px(16)), false);
            int y = m.Px(24);
            ink.Draw(g, view.Headline, TextRole.Headline, t.Text, new Rectangle(inset, y, TextWidth, 0), false);
            y += ink.Measure(view.Headline, TextRole.Headline, TextWidth).Height + m.Px(8);
            ink.Draw(g, view.Sub, TextRole.Body, t.Text2, new Rectangle(inset, y, TextWidth, 0), false);
        }

        public static Glyph EyebrowGlyph(StatusKind kind)
        {
            switch (kind)
            {
                case StatusKind.On: return Glyph.On;
                case StatusKind.Paused: return Glyph.Paused;
                case StatusKind.NotSetUp: return Glyph.NotSetUp;
                default: return Glyph.Warning;
            }
        }

        public static Color EyebrowColor(StatusKind kind, Theme t)
        {
            switch (kind)
            {
                case StatusKind.On: return t.Accent;
                case StatusKind.Paused: return t.Text2;
                case StatusKind.NotSetUp: return t.Text3;
                default: return t.Warning;
            }
        }
    }
}
