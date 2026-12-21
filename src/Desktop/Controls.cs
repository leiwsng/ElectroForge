using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ElectroForge.Desktop
{
    internal enum ButtonKind { Normal, Primary, Subtle, Tinted }

    /// <summary>Fully owner-drawn button with an optional vector icon and rounded corners.</summary>
    internal sealed class UiButton : Control, IButtonControl
    {
        private bool hover, pressed, isDefault;

        internal UiButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Cursor = Cursors.Hand;
            Radius = 7;
            Font = Theme.Body;
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
            Padding = new Padding(10, 0, 10, 0);
            MinimumSize = new Size(56, 32);
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
        }

        public string Icon { get; set; }
        public ButtonKind Kind { get; set; }
        public bool Vertical { get; set; }
        public bool AlignLeft { get; set; }
        public int Radius { get; set; }
        public DialogResult DialogResult { get; set; }

        public void NotifyDefault(bool value) { isDefault = value; Invalidate(); }

        public void PerformClick()
        {
            if (Enabled) OnClick(EventArgs.Empty);
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var text = Theme.Measure(Text, Font);
            var icon = string.IsNullOrEmpty(Icon) ? 0 : Math.Max(16, text.Height - 2);
            if (Vertical) return new Size(text.Width + Padding.Horizontal, text.Height + icon + 12);
            var width = text.Width + Padding.Horizontal + (icon == 0 ? 0 : icon + 6);
            var preferredWidth = AlignLeft && proposedSize.Width > 1 ? Math.Min(width, proposedSize.Width) : width;
            return new Size(Math.Max(MinimumSize.Width, preferredWidth), Math.Max(MinimumSize.Height, Math.Max(text.Height, icon) + 10));
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (DialogResult == DialogResult.None) return;
            var form = FindForm();
            if (form != null) form.DialogResult = DialogResult;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            pressed = true;
            Invalidate();
            Focus();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            pressed = false;
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture || !pressed) return;
            pressed = false;
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                pressed = true;
                Invalidate();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                var was = pressed;
                pressed = false;
                Invalidate();
                if (was) PerformClick();
                e.Handled = true;
            }
            base.OnKeyUp(e);
        }

        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            using (var brush = new SolidBrush(OwnerColor)) pevent.Graphics.FillRectangle(brush, ClientRectangle);
        }

        private Color OwnerColor { get { return Parent != null ? Parent.BackColor : Theme.AppBg; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            var on = Enabled;
            var owner = OwnerColor;
            Color fill, line, ink;
            if (!on)
            {
                fill = Kind == ButtonKind.Subtle ? owner : Theme.SurfaceAlt;
                line = Kind == ButtonKind.Subtle ? owner : Theme.Border;
                ink = Theme.Faint;
            }
            else if (Kind == ButtonKind.Primary)
            {
                fill = pressed ? Theme.AccentPressed : hover ? Theme.AccentHover : Theme.Accent;
                line = fill;
                ink = Theme.AccentOnPrimary;
            }
            else if (Kind == ButtonKind.Tinted)
            {
                fill = pressed || hover ? Theme.AccentSoftHover : Theme.AccentSoft;
                line = Theme.AccentBorder;
                ink = Theme.Accent;
            }
            else if (Kind == ButtonKind.Subtle)
            {
                fill = pressed ? Theme.SurfaceSunken : hover ? Theme.SurfaceHover : owner;
                line = hover ? Theme.BorderStrong : owner;
                ink = Theme.Ink;
            }
            else
            {
                fill = pressed ? Theme.SurfaceSunken : hover ? Theme.SurfaceHover : Theme.Surface;
                line = hover ? Theme.BorderStrong : Theme.Border;
                ink = Theme.Ink;
            }
            if (on && (Focused || isDefault) && Kind != ButtonKind.Primary) line = Theme.Accent;
            if (on && Kind == ButtonKind.Primary)
            {
                var top = Theme.Blend(fill, Color.White, pressed ? 0.02f : 0.14f);
                var bottom = Theme.Blend(fill, Color.Black, pressed ? 0.12f : 0.08f);
                Theme.FillRoundedGradient(g, box, Radius, top, bottom);
                Theme.DrawTopBevel(g, box, Radius, pressed ? 16 : 56);
                Theme.StrokeRounded(g, box, Radius, Theme.Blend(fill, Color.Black, 0.14f));
            }
            else if (on && (Kind == ButtonKind.Normal || Kind == ButtonKind.Tinted))
            {
                var top = Theme.Blend(fill, Color.White, Theme.IsLight ? (pressed ? 0.0f : 0.25f) : (pressed ? 0.0f : 0.07f));
                var bottom = Theme.Blend(fill, Color.Black, Theme.IsLight ? 0.03f : 0.06f);
                Theme.FillRoundedGradient(g, box, Radius, top, bottom);
                if (!pressed) Theme.DrawTopBevel(g, box, Radius, Theme.IsLight ? 60 : 22);
                if (line != fill) Theme.StrokeRounded(g, box, Radius, line);
            }
            else
            {
                Theme.FillRounded(g, box, Radius, fill);
                if (line != fill) Theme.StrokeRounded(g, box, Radius, line);
            }

            var glyph = Kind == ButtonKind.Tinted ? Theme.Accent : ink;
            var iconSize = Math.Max(16, (int)Math.Round(16 * g.DpiX / 96));
            if (Vertical)
            {
                var labelHeight = Theme.Measure(Text, Theme.Small).Height;
                var content = iconSize + labelHeight + 3;
                var top = Math.Max(2, (Height - content) / 2);
                if (!string.IsNullOrEmpty(Icon))
                    Theme.DrawIcon(g, Icon, new RectangleF((Width - iconSize) / 2f, top, iconSize, iconSize), glyph);
                Theme.Label(g, Text, Theme.Small, new Rectangle(0, top + iconSize + 3, Width, labelHeight), ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                return;
            }
            if (string.IsNullOrEmpty(Text))
            {
                Theme.DrawIcon(g, Icon, new RectangleF((Width - iconSize) / 2f, (Height - iconSize) / 2f, iconSize, iconSize), glyph);
                return;
            }
            var textWidth = Theme.Measure(Text, Font).Width;
            var iconWidth = string.IsNullOrEmpty(Icon) ? 0 : iconSize + 6;
            var x = AlignLeft ? Padding.Left : (Width - (iconWidth + textWidth)) / 2f;
            if (iconWidth > 0)
            {
                Theme.DrawIcon(g, Icon, new RectangleF(x, (Height - iconSize) / 2f, iconSize, iconSize), glyph);
                x += iconWidth;
            }
            var available = AlignLeft ? Math.Max(0, Width - Padding.Right - (int)x) : textWidth + 2;
            Theme.Label(g, Text, Font, new Rectangle((int)x, 0, available, Height), ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>Drop-down list with a flat, owner-drawn surface.</summary>
    internal sealed class UiPicker : ComboBox
    {
        private bool hover;

        internal UiPicker()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawFixed;
            ItemHeight = 26;
            IntegralHeight = false;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            Font = Theme.Body;
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            var on = Enabled;
            var baseFill = on ? (hover ? Theme.SurfaceHover : Theme.Surface) : Theme.SurfaceAlt;
            if (on)
            {
                Theme.FillRoundedGradient(g, box, 6,
                    Theme.Blend(baseFill, Color.White, Theme.IsLight ? 0.25f : 0.06f),
                    Theme.Blend(baseFill, Color.Black, Theme.IsLight ? 0.03f : 0.06f));
                Theme.DrawTopBevel(g, box, 6, Theme.IsLight ? 55 : 22);
            }
            else
            {
                Theme.FillRounded(g, box, 6, baseFill);
            }
            Theme.StrokeRounded(g, box, 6, !on ? Theme.Border : Focused ? Theme.Accent : hover ? Theme.BorderStrong : Theme.Border);
            var text = SelectedItem == null ? string.Empty : GetItemText(SelectedItem);
            Theme.Label(g, text, Font, new Rectangle(9, 0, Width - 30, Height), on ? Theme.Ink : Theme.Faint,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            Theme.DrawIcon(g, "chevron-down", new RectangleF(Width - 23, (Height - 14) / 2f, 14, 14), on ? Theme.Muted : Theme.Faint);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            var g = e.Graphics;
            var hot = (e.State & DrawItemState.Selected) != 0;
            using (var back = new SolidBrush(hot ? Theme.AccentSoft : Theme.Surface)) g.FillRectangle(back, e.Bounds);
            if (e.Index < 0) return;
            Theme.Label(g, GetItemText(Items[e.Index]), Font, new Rectangle(e.Bounds.Left + 9, e.Bounds.Top, e.Bounds.Width - 9, e.Bounds.Height),
                hot ? Theme.Accent : Theme.Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>Owner-drawn check box that can render as a switch.</summary>
    internal sealed class UiCheck : CheckBox
    {
        private bool hover;

        internal UiCheck()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            Font = Theme.Body;
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
        }

        public bool Switch { get; set; }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var text = Theme.Measure(Text, Font).Width;
            return Switch ? new Size(34 + 8 + text, 30) : new Size(18 + 8 + text, 28);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var owner = Parent != null ? Parent.BackColor : Theme.Surface;
            using (var back = new SolidBrush(owner)) g.FillRectangle(back, ClientRectangle);
            var on = Enabled;
            var ink = on ? Theme.Ink : Theme.Faint;
            var middle = Height / 2f;
            if (Switch)
            {
                var track = new Rectangle(0, (int)(middle - 9), 32, 18);
                var fill = !on ? Theme.SurfaceSunken : Checked ? Theme.Accent : hover ? Theme.BorderStrong : Theme.Border;
                Theme.FillRounded(g, track, 9, fill);
                var knob = Checked ? 15 : 13;
                var knobX = Checked ? track.Right - knob - 2 : track.Left + 2;
                using (var brush = new SolidBrush(Color.White)) g.FillEllipse(brush, knobX, middle - knob / 2f, knob, knob);
                Theme.Label(g, Text, Font, new Rectangle(40, 0, Math.Max(10, Width - 40), Height), ink,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                return;
            }
            var box = new Rectangle(0, (int)(middle - 8), 16, 16);
            if (Checked)
            {
                Theme.FillRounded(g, box, 4, on ? Theme.Accent : Theme.Faint);
                Theme.DrawIcon(g, "check", new RectangleF(box.X + 2, box.Y + 2, 12, 12), Color.White);
            }
            else
            {
                Theme.FillRounded(g, box, 4, Theme.Surface);
                Theme.StrokeRounded(g, box, 4, on ? (hover ? Theme.Accent : Theme.BorderStrong) : Theme.Border);
            }
            Theme.Label(g, Text, Font, new Rectangle(24, 0, Math.Max(10, Width - 24), Height), ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>Text box that paints its own hairline border.</summary>
    internal class UiTextBox : TextBox
    {
        private const int WM_PAINT = 0x000F;
        private const int WM_NCPAINT = 0x0085;
        private const int WM_NCACTIVATE = 0x0086;
        private const int EM_SETCUEBANNER = 0x1501;

        [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr window);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr parameter, string text);

        private bool focused;
        private Color? customLine;

        internal UiTextBox()
        {
            BorderStyle = BorderStyle.FixedSingle;
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
            Font = Theme.Body;
        }

        public Color LineColor
        {
            get { return customLine ?? (focused ? Theme.Accent : Theme.Border); }
            set { customLine = value; PaintLine(); }
        }
        public string CueText { get; set; }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!string.IsNullOrEmpty(CueText)) SendMessage(Handle, EM_SETCUEBANNER, new IntPtr(1), CueText);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); focused = true; PaintLine(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); focused = false; PaintLine(); }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == WM_PAINT || m.Msg == WM_NCPAINT || m.Msg == WM_NCACTIVATE) PaintLine();
        }

        private void PaintLine()
        {
            if (!IsHandleCreated || !Visible) return;
            var dc = GetWindowDC(Handle);
            if (dc == IntPtr.Zero) return;
            try
            {
                using (var g = Graphics.FromHdc(dc))
                using (var pen = new Pen(LineColor)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }
            finally { ReleaseDC(Handle, dc); }
        }
    }

    /// <summary>Numeric field with a matching hairline border and right-aligned digits.</summary>
    internal sealed class UiNumeric : NumericUpDown
    {
        private const int WM_PAINT = 0x000F;
        private const int WM_NCPAINT = 0x0085;
        private const int WM_NCACTIVATE = 0x0086;

        [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr window);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);

        private bool focused;

        internal UiNumeric()
        {
            BorderStyle = BorderStyle.FixedSingle;
            BackColor = Theme.SurfaceSunken;
            ForeColor = Theme.Ink;
            Font = Theme.Mono;
            TextAlign = HorizontalAlignment.Right;
            SyncInnerColors();
        }

        private void SyncInnerColors()
        {
            BackColor = Theme.SurfaceSunken;
            ForeColor = Theme.Ink;
            foreach (Control child in Controls)
            {
                child.BackColor = Theme.SurfaceSunken;
                child.ForeColor = Theme.Ink;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SyncInnerColors();
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); focused = true; PaintLine(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); focused = false; PaintLine(); }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == WM_PAINT || m.Msg == WM_NCPAINT || m.Msg == WM_NCACTIVATE) PaintLine();
        }

        private void PaintLine()
        {
            if (!IsHandleCreated || !Visible) return;
            var dc = GetWindowDC(Handle);
            if (dc == IntPtr.Zero) return;
            try
            {
                using (var g = Graphics.FromHdc(dc))
                using (var pen = new Pen(focused ? Theme.Accent : Theme.Border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }
            finally { ReleaseDC(Handle, dc); }
        }
    }

    /// <summary>Tab strip with a flat surface, an accent underline and hover feedback.</summary>
    internal sealed class UiTabs : TabControl
    {
        private int hover = -1;

        internal UiTabs()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DrawMode = TabDrawMode.OwnerDrawFixed;
            SizeMode = TabSizeMode.Fixed;
            ItemSize = new Size(104, 34);
            Padding = new Point(0, 0);
            Font = Theme.Body;
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
        }

        public override Rectangle DisplayRectangle
        {
            get
            {
                var header = TabCount > 0 ? Math.Max(ItemSize.Height + 2, GetTabRect(0).Bottom + 1) : 36;
                return new Rectangle(0, header, Width, Math.Max(0, Height - header));
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var index = IndexAt(e.Location);
            if (index != hover) { hover = index; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }

        private int IndexAt(Point point)
        {
            for (var i = 0; i < TabCount; i++) if (GetTabRect(i).Contains(point)) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var strip = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, Width), Math.Max(2, Height)),
                Theme.Blend(Theme.SurfaceAlt, Color.White, Theme.IsLight ? 0.18f : 0.03f), Theme.SurfaceAlt, LinearGradientMode.Vertical))
                g.FillRectangle(strip, ClientRectangle);
            var bottom = TabCount > 0 ? GetTabRect(0).Bottom : 34;
            using (var border = new Pen(Theme.Border)) g.DrawLine(border, 0, bottom, Width, bottom);
            for (var i = 0; i < TabCount; i++)
            {
                var rect = GetTabRect(i);
                var selected = i == SelectedIndex;
                var hot = i == hover && !selected;
                var pill = new Rectangle(rect.Left + 4, rect.Top + 4, Math.Max(16, rect.Width - 8), Math.Max(16, rect.Height - 7));
                if (selected)
                {
                    Theme.FillRoundedGradient(g, pill, 7,
                        Theme.Blend(Theme.SurfaceHover, Color.White, Theme.IsLight ? 0.25f : 0.06f),
                        Theme.Canvas);
                    Theme.StrokeRounded(g, pill, 7, Theme.BorderStrong);
                    Theme.DrawTopBevel(g, pill, 7, Theme.IsLight ? 60 : 28);
                }
                else if (hot)
                {
                    Theme.FillRounded(g, pill, 7, Theme.SurfaceHover);
                }
                Theme.Label(g, TabPages[i].Text, selected ? Theme.BodyBold : Theme.Body, pill,
                    selected ? Theme.Ink : hot ? Theme.Accent : Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                if (selected)
                {
                    var bar = new Rectangle(rect.Left + 18, bottom - 2, Math.Max(12, rect.Width - 36), 2);
                    using (var glow = new SolidBrush(Color.FromArgb(75, Theme.Accent)))
                        g.FillRectangle(glow, bar.Left - 4, bar.Top - 1, bar.Width + 8, 3);
                    using (var fill = new SolidBrush(Theme.Accent))
                        g.FillRectangle(fill, bar);
                }
            }
        }
    }

    /// <summary>Elevated rounded surface container with crisp 1px metallic border and subtle top bevel.</summary>
    internal sealed class UiSurfaceCard : Panel
    {
        internal UiSurfaceCard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Padding = new Padding(1, 1, 1, 1);
            BackColor = Theme.Surface;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.AppBg))
                g.FillRectangle(bg, ClientRectangle);
            var box = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            Theme.FillRounded(g, box, 8, Theme.Surface);
            Theme.StrokeRounded(g, box, 8, Theme.Border);
            Theme.DrawTopBevel(g, box, 8, Theme.IsLight ? 65 : 22);
        }
    }

    /// <summary>Owner-drawn tree with vector icons, full-row hover and custom chevrons.</summary>
    internal sealed class UiTree : TreeView
    {
        private const int SetExtendedStyle = 0x112C;
        private const int NativeDoubleBuffer = 0x0004;
        private const int TvsNoHScroll = 0x8000;
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr mask, IntPtr style);
        private TreeNode hover;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= TvsNoHScroll;
                return cp;
            }
        }

        internal UiTree()
        {
            DrawMode = TreeViewDrawMode.OwnerDrawAll;
            HideSelection = false;
            BorderStyle = BorderStyle.None;
            ShowLines = false;
            ShowRootLines = false;
            ShowPlusMinus = false;
            FullRowSelect = true;
            ItemHeight = 28;
            Indent = 14;
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
            Font = Theme.Body;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SendMessage(Handle, SetExtendedStyle, new IntPtr(NativeDoubleBuffer), new IntPtr(NativeDoubleBuffer));
            Theme.ApplyDarkScrollBar(this);
        }

        protected override void OnDrawNode(DrawTreeNodeEventArgs e)
        {
            var node = e.Node;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var drawWidth = Math.Max(1, ClientSize.Width);
            var row = new Rectangle(0, node.Bounds.Top, drawWidth, node.Bounds.Height);
            var selected = node.IsSelected;
            var hot = node == hover && !selected;
            var group = node.Nodes.Count > 0;
            using (var back = new SolidBrush(selected ? Theme.AccentSoft : hot ? Theme.SurfaceHover : Theme.Surface))
                g.FillRectangle(back, row);
            if (selected)
                using (var bar = new SolidBrush(Theme.Accent)) g.FillRectangle(bar, 0, row.Top + 7, 3, row.Height - 14);
            var middle = row.Top + row.Height / 2f;
            var glyph = 4 + node.Level * Indent;
            if (group)
                Theme.DrawIcon(g, node.IsExpanded ? "chevron-down" : "chevron-right", new RectangleF(glyph, middle - 7, 14, 14), Theme.Muted);
            var icon = new RectangleF(glyph + 16, middle - 9, 18, 18);
            var symbol = node.Tag as ElectroForge.Core.KiCadLibrarySymbol;
            var instrumentNode = node.Tag as ElectroForge.Core.SchematicInstrument;
            var color = selected ? Theme.Accent : group ? Theme.InkSoft :
                symbol != null && !symbol.HasSimulationModel ? Theme.Faint : Theme.Muted;
            if (symbol == null && instrumentNode != null)
            {
                var ik = instrumentNode.EffectiveKind;
                var iconKey = ik == ElectroForge.Core.SchematicInstrument.Scope ? "scope" :
                    ik == ElectroForge.Core.SchematicInstrument.BodePlotter ? "sweep" :
                    ik == ElectroForge.Core.SchematicInstrument.FunctionGenerator ? "live" :
                    ik == ElectroForge.Core.SchematicInstrument.Wattmeter ? "bolt" :
                    ik == ElectroForge.Core.SchematicInstrument.LogicAnalyzer ? "grid" : "op";
                Theme.DrawIcon(g, iconKey, icon, color);
            }
            else if (symbol == null) Theme.DrawNodeIcon(g, node.Tag as string, group, icon, color);
            else if (symbol.Drawing != null || symbol.Preview != null)
            {
                var drawing = symbol.Drawing ?? symbol.Preview;
                var saved = g.Save();
                try
                {
                    g.TranslateTransform(icon.X + icon.Width / 2, middle);
                    g.ScaleTransform(0.17f, 0.17f);
                    if (symbol.Drawing == null) g.TranslateTransform(-48f, -48f);
                    using (var pen = new Pen(color, 5)) LibraryDrawing.Paint(g, pen, drawing);
                }
                finally { g.Restore(saved); }
            }
            else Theme.DrawIcon(g, "chip", icon, color);
            var textLeft = (int)icon.Right + 6;
            Theme.Label(g, node.Text, group ? Theme.BodyBold : Theme.Body,
                new Rectangle(textLeft, row.Top, Math.Max(10, drawWidth - textLeft - 6), row.Height),
                selected ? Theme.Accent : group ? Theme.Ink :
                    symbol != null && !symbol.HasSimulationModel ? Theme.Faint : Theme.InkSoft,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            e.DrawDefault = false;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var node = NodeAt(e.Location);
            SetHover(node);
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { SetHover(null); base.OnMouseLeave(e); }

        private void SetHover(TreeNode node)
        {
            if (node == hover) return;
            var old = hover;
            hover = node;
            InvalidateRow(old);
            InvalidateRow(node);
        }

        private void InvalidateRow(TreeNode node)
        {
            if (node != null && node.IsVisible)
                Invalidate(new Rectangle(0, node.Bounds.Top, ClientSize.Width, node.Bounds.Height));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                var node = NodeAt(e.Location);
                if (node != null)
                {
                    var glyph = 4 + node.Level * Indent;
                    if (node.Nodes.Count > 0 && e.X >= glyph - 4 && e.X <= glyph + 16) { node.Toggle(); return; }
                    if (e.X < node.Bounds.Left) { SelectedNode = node; return; }
                }
            }
            base.OnMouseDown(e);
        }

        private TreeNode NodeAt(Point point)
        {
            return HitTest(point).Node;
        }
    }

    /// <summary>Small group label with a hairline rule.</summary>
    internal sealed class UiSection : Control
    {
        internal UiSection()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Theme.Section;
            ForeColor = Theme.Muted;
            Height = 26;
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            return new Size(Math.Max(60, Theme.Measure(Text, Font).Width + 24), Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : Theme.Surface)) g.FillRectangle(back, ClientRectangle);
            var width = Theme.Measure(Text, Font).Width;
            Theme.Label(g, Text, Font, new Rectangle(0, 0, width + 4, Height), Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, width + 12, Height / 2, Width - 2, Height / 2);
        }
    }

    /// <summary>Status pill used for provenance and warning badges.</summary>
    internal sealed class UiChip : Control
    {
        private bool hover;

        internal UiChip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Theme.Small;
            Fill = Theme.SurfaceAlt;
            Line = Theme.Border;
            Ink = Theme.InkSoft;
            Height = 24;
            AutoSize = true;
            Cursor = Cursors.Default;
        }

        public Color Fill { get; set; }
        public Color Line { get; set; }
        public Color Ink { get; set; }
        public string Icon { get; set; }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var width = Theme.Measure(Text, Font).Width + 20 + (string.IsNullOrEmpty(Icon) ? 0 : 18);
            return new Size(width, Height);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : Theme.Surface)) g.FillRectangle(back, ClientRectangle);
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            Theme.FillRounded(g, box, Height / 2, Fill);
            Theme.StrokeRounded(g, box, Height / 2, hover ? Theme.BorderStrong : Line);
            var left = 10;
            if (!string.IsNullOrEmpty(Icon))
            {
                Theme.DrawIcon(g, Icon, new RectangleF(left, (Height - 12) / 2f, 12, 12), Ink);
                left += 18;
            }
            Theme.Label(g, Text, Font, new Rectangle(left, 0, Width - left - 8, Height), Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>Icon and text pair used for panel headings and inline hints.</summary>
    internal sealed class IconLabel : Control
    {
        internal IconLabel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Theme.Small;
            ForeColor = Theme.Muted;
            Height = 26;
            AutoSize = true;
        }

        public string Icon { get; set; }

        public override Size GetPreferredSize(Size proposedSize)
        {
            return new Size(Theme.Measure(Text, Font).Width + (string.IsNullOrEmpty(Icon) ? 0 : 22) + 2, Height);
        }

        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Parent != null ? Parent.BackColor : Theme.Surface)) g.FillRectangle(back, ClientRectangle);
            var left = 0;
            if (!string.IsNullOrEmpty(Icon))
            {
                Theme.DrawIcon(g, Icon, new RectangleF(0, (Height - 16) / 2f, 16, 16), ForeColor);
                left = 22;
            }
            Theme.Label(g, Text, Font, new Rectangle(left, 0, Math.Max(10, Width - left), Height), ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>Unified single-row Forge Header with product mark, 2 core stage capsules (2D/3D), theme switcher, Ctrl+K command trigger and F5 solve button.</summary>
    internal sealed class HeaderBar : Control
    {
        private static readonly string[] StageTitlesFull = { "电路 2D", "积木 3D" };
        private static readonly string[] StageTitlesCompact = { "电路 2D", "积木 3D" };
        private static readonly string[] StageIcons = { "bolt", "cube" };

        private readonly Rectangle[] stageRects = new Rectangle[2];
        private Rectangle hubBtnRect;
        private Rectangle projectPillRect;
        internal Point ProjectMenuLocation { get { return new Point(projectPillRect.Left, projectPillRect.Bottom); } }
        private Rectangle themeBtnRect;
        private Rectangle commandBtnRect;
        private Rectangle runBtnRect;
        private int hoverStage = -1;
        private string hoverAction;
        private bool busy;
        private float busyPhase;
        private readonly Timer busyTimer = new Timer { Interval = 33 };

        internal HeaderBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Fill;
            Height = 56;
            ActiveStage = 0;
            busyTimer.Tick += delegate
            {
                busyPhase = (busyPhase + 0.055f) % 1.0f;
                Invalidate();
            };
        }

        public string ProjectName { get; set; }
        public bool Dirty { get; set; }
        public bool SolverReady { get; set; }
        public bool Busy
        {
            get { return busy; }
            set
            {
                if (busy == value) return;
                busy = value;
                if (busy)
                {
                    if (!busyTimer.Enabled) busyTimer.Start();
                }
                else
                {
                    if (busyTimer.Enabled) busyTimer.Stop();
                }
                Invalidate();
            }
        }
        public bool PhysicsRunning { get; set; }
        public int ActiveStage { get; set; }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                busyTimer.Stop();
                busyTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        public event Action<int> StageSelected;
        public event Action StartHubClicked;
        public event Action ProjectClicked;
        public event Action ThemeClicked;
        public event Action CommandPaletteClicked;
        public event Action RunClicked;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var nextStage = -1;
            for (var i = 0; i < stageRects.Length; i++)
                if (stageRects[i].Contains(e.Location)) { nextStage = i; break; }
            string nextAction = null;
            if (runBtnRect.Contains(e.Location)) nextAction = "run";
            else if (commandBtnRect.Contains(e.Location)) nextAction = "cmd";
            else if (themeBtnRect.Contains(e.Location)) nextAction = "theme";
            else if (projectPillRect.Contains(e.Location)) nextAction = "project";
            else if (hubBtnRect.Contains(e.Location)) nextAction = "hub";

            Cursor = (nextStage >= 0 || nextAction != null) ? Cursors.Hand : Cursors.Default;
            if (nextStage != hoverStage || nextAction != hoverAction)
            {
                hoverStage = nextStage;
                hoverAction = nextAction;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Cursor = Cursors.Default;
            if (hoverStage != -1 || hoverAction != null)
            {
                hoverStage = -1;
                hoverAction = null;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            for (var i = 0; i < stageRects.Length; i++)
            {
                if (stageRects[i].Contains(e.Location))
                {
                    if (StageSelected != null) StageSelected(i);
                    return;
                }
            }
            if (runBtnRect.Contains(e.Location)) { if (!Busy && RunClicked != null) RunClicked(); }
            else if (commandBtnRect.Contains(e.Location)) { if (CommandPaletteClicked != null) CommandPaletteClicked(); }
            else if (themeBtnRect.Contains(e.Location)) { if (ThemeClicked != null) ThemeClicked(); }
            else if (projectPillRect.Contains(e.Location)) { if (ProjectClicked != null) ProjectClicked(); }
            else if (hubBtnRect.Contains(e.Location)) { if (StartHubClicked != null) StartHubClicked(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var chrome = new LinearGradientBrush(ClientRectangle, Theme.ChromeTop, Theme.ChromeBottom, LinearGradientMode.Vertical))
                g.FillRectangle(chrome, ClientRectangle);
            using (var topGlint = new Pen(Color.FromArgb(Theme.IsLight ? 90 : 18, 255, 255, 255), 1f))
                g.DrawLine(topGlint, 0, 0, Width, 0);
            using (var rule = new LinearGradientBrush(new Rectangle(0, Height - 2, Math.Max(1, Width), 2), Theme.Accent, Theme.Teal, LinearGradientMode.Horizontal))
                g.FillRectangle(rule, 0, Height - 2, Width, 2);
            if (Busy && Width > 60)
            {
                var barW = Math.Max(110, Width / 4);
                var sweepX = (int)((Width + barW) * busyPhase) - barW;
                var sweepRect = new Rectangle(sweepX, Height - 3, barW, 3);
                using (var glow = new LinearGradientBrush(sweepRect, Color.FromArgb(0, Theme.Accent), Color.FromArgb(240, Color.White), LinearGradientMode.Horizontal))
                {
                    var blend = new ColorBlend
                    {
                        Positions = new[] { 0f, 0.5f, 1f },
                        Colors = new[] { Color.FromArgb(0, Theme.Accent), Color.FromArgb(235, Color.White), Color.FromArgb(0, Theme.Teal) }
                    };
                    glow.InterpolationColors = blend;
                    g.FillRectangle(glow, sweepRect);
                }
            }

            var compact = Width < 1180;
            var ultraCompact = Width < 960;
            var midY = (Height - 2) / 2;

            // 1. Left: ElectroForge Mark + Wordmark + Active Project Pill
            var mark = new Rectangle(12, midY - 14, 28, 28);
            using (var auraPath = Theme.Rounded(new Rectangle(mark.X - 2, mark.Y - 2, mark.Width + 4, mark.Height + 4), 10))
            using (var aura = new SolidBrush(Color.FromArgb(Theme.IsLight ? 28 : 42, Theme.Accent)))
                g.FillPath(aura, auraPath);
            using (var path = Theme.Rounded(mark, 8))
            using (var fill = new LinearGradientBrush(mark, Theme.Blend(Theme.AccentHover, Color.White, 0.14f), Theme.Accent, LinearGradientMode.ForwardDiagonal))
                g.FillPath(fill, path);
            Theme.DrawTopBevel(g, mark, 8, 64);
            Theme.DrawIcon(g, "bolt", new RectangleF(mark.X + 6, mark.Y + 6, 16, 16), Theme.AccentOnPrimary);

            var wordmarkWidth = Theme.Measure("ElectroForge", Theme.Title).Width;
            Theme.Label(g, "ElectroForge", Theme.Title, new Rectangle(46, 0, wordmarkWidth + 10, Height - 2), Theme.ChromeText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            var leftCursor = 48 + wordmarkWidth + 8;

            // Start Hub quick pill (always visible)
            var hubLabel = ultraCompact ? "启动" : "启动台";
            var hubW = Theme.Measure(hubLabel, Theme.Small).Width + 28;
            hubBtnRect = new Rectangle(leftCursor, midY - 13, hubW, 26);
            Theme.FillRounded(g, hubBtnRect, 7, hoverAction == "hub" ? Theme.SurfaceHover : Theme.SurfaceAlt);
            Theme.StrokeRounded(g, hubBtnRect, 7, hoverAction == "hub" ? Theme.AccentBorder : Theme.Border);
            Theme.DrawIcon(g, "compass", new RectangleF(hubBtnRect.X + 7, hubBtnRect.Y + 6, 13, 13), Theme.Accent);
            Theme.Label(g, hubLabel, Theme.Small, new Rectangle(hubBtnRect.X + 22, hubBtnRect.Y, hubBtnRect.Width - 25, hubBtnRect.Height),
                Theme.ChromeText, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            leftCursor = hubBtnRect.Right + 6;

            // Active Project Pill (compact on smaller windows, never hidden)
            var projText = compact
                ? (Dirty ? "工程 *" : "工程")
                : (string.IsNullOrWhiteSpace(ProjectName) ? "未命名工程" : ProjectName);
            if (!compact && projText.Length > 14) projText = projText.Substring(0, 13) + "…";
            var projDisplay = !compact && Dirty ? projText + " *" : projText;
            var pw = Math.Min(compact ? 84 : 176, Theme.Measure(projDisplay, Theme.Small).Width + 42);
            projectPillRect = new Rectangle(leftCursor, midY - 13, pw, 26);
            Theme.FillRounded(g, projectPillRect, 7, hoverAction == "project" ? Theme.SurfaceHover : Theme.ChromeLine);
            Theme.StrokeRounded(g, projectPillRect, 7, Theme.Border);
            using (var dot = new SolidBrush(Dirty ? Theme.Warning : Theme.Success))
                g.FillEllipse(dot, projectPillRect.X + 9, projectPillRect.Y + 10, 6, 6);
            Theme.Label(g, projDisplay, Theme.Small,
                new Rectangle(projectPillRect.X + 20, projectPillRect.Y, projectPillRect.Width - 34, projectPillRect.Height),
                Theme.ChromeText, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            Theme.DrawIcon(g, "chevron-down", new RectangleF(projectPillRect.Right - 16, projectPillRect.Y + 7, 12, 12), Theme.ChromeMuted);
            leftCursor = projectPillRect.Right + 8;

            // 2. Right: Stage-Aware Primary Action Pill (2D Solve F5 / 3D MuJoCo F5) + Command Palette Ctrl+K + Theme Switcher
            string runLabel;
            string runIcon;
            if (ActiveStage == 1)
            {
                runLabel = PhysicsRunning ? (ultraCompact ? "停止 Esc" : "停止物理 Esc") : (ultraCompact ? "物理 F5" : "运行物理 F5");
                runIcon = PhysicsRunning ? "stop" : "play";
            }
            else
            {
                runLabel = ultraCompact ? "运行 F5" : "运行仿真 F5";
                runIcon = "play";
            }
            if (Busy)
            {
                runLabel = ultraCompact ? "求解中…" : "正在求解…";
            }
            var runW = Theme.Measure(runLabel, Theme.SmallBold).Width + 34;
            runBtnRect = new Rectangle(Width - runW - 12, midY - 15, runW, 30);
            var runFill = Busy
                ? Theme.AccentSoft
                : (ActiveStage == 1 && PhysicsRunning)
                    ? (hoverAction == "run" ? Theme.Danger : Theme.Warning)
                    : (hoverAction == "run" ? Theme.AccentHover : Theme.Accent);
            if (Busy)
            {
                Theme.FillRounded(g, runBtnRect, 8, runFill);
                Theme.StrokeRounded(g, runBtnRect, 8, Theme.AccentBorder);
                var spinRect = new RectangleF(runBtnRect.X + 9, runBtnRect.Y + 8, 13, 13);
                using (var track = new Pen(Color.FromArgb(65, Theme.Accent), 2f))
                using (var arc = new Pen(Theme.Accent, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawEllipse(track, spinRect);
                    g.DrawArc(arc, spinRect, busyPhase * 360f, 120f);
                }
                Theme.Label(g, runLabel, Theme.SmallBold, new Rectangle(runBtnRect.X + 25, runBtnRect.Y, runBtnRect.Width - 29, runBtnRect.Height),
                    Theme.Accent, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
            else
            {
                Theme.FillRoundedGradient(g, runBtnRect, 8, Theme.Blend(runFill, Color.White, 0.14f), Theme.Blend(runFill, Color.Black, 0.08f));
                Theme.DrawTopBevel(g, runBtnRect, 8, 56);
                Theme.DrawIcon(g, runIcon, new RectangleF(runBtnRect.X + 9, runBtnRect.Y + 8, 14, 14), Theme.AccentOnPrimary);
                Theme.Label(g, runLabel, Theme.SmallBold, new Rectangle(runBtnRect.X + 24, runBtnRect.Y, runBtnRect.Width - 28, runBtnRect.Height),
                    Theme.AccentOnPrimary, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }

            var cmdLabel = ultraCompact ? "命令 Ctrl+K" : "命令箱 Ctrl+K";
            var cmdW = Theme.Measure(cmdLabel, Theme.Small).Width + 32;
            commandBtnRect = new Rectangle(runBtnRect.Left - cmdW - 7, midY - 15, cmdW, 30);
            Theme.FillRounded(g, commandBtnRect, 8, hoverAction == "cmd" ? Theme.SurfaceHover : Theme.SurfaceAlt);
            Theme.StrokeRounded(g, commandBtnRect, 8, hoverAction == "cmd" ? Theme.AccentBorder : Theme.Border);
            Theme.DrawIcon(g, "command", new RectangleF(commandBtnRect.X + 8, commandBtnRect.Y + 8, 14, 14), Theme.Accent);
            Theme.Label(g, cmdLabel, Theme.Small, new Rectangle(commandBtnRect.X + 24, commandBtnRect.Y, commandBtnRect.Width - 28, commandBtnRect.Height),
                Theme.ChromeText, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            var themeName = Theme.PaletteLabel(Theme.CurrentPalette);
            var themeLabel = ultraCompact ? "" : themeName;
            var themeW = ultraCompact ? 32 : Theme.Measure(themeLabel, Theme.Small).Width + 32;
            themeBtnRect = new Rectangle(commandBtnRect.Left - themeW - 7, midY - 15, themeW, 30);
            Theme.FillRounded(g, themeBtnRect, 8, hoverAction == "theme" ? Theme.SurfaceHover : Theme.SurfaceAlt);
            Theme.StrokeRounded(g, themeBtnRect, 8, hoverAction == "theme" ? Theme.BorderStrong : Theme.Border);
            Theme.DrawIcon(g, "palette", new RectangleF(themeBtnRect.X + (ultraCompact ? 9 : 8), themeBtnRect.Y + 8, 14, 14), Theme.Teal);
            if (!ultraCompact)
                Theme.Label(g, themeLabel, Theme.Small, new Rectangle(themeBtnRect.X + 24, themeBtnRect.Y, themeBtnRect.Width - 28, themeBtnRect.Height),
                    Theme.ChromeMuted, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            var rightLimit = themeBtnRect.Left - 10;

            // 3. Center: 2 Core Stage Capsule Switcher (2D Circuit <-> 3D Forge3D)
            var titles = compact ? StageTitlesCompact : StageTitlesFull;
            var count = titles.Length;
            var itemWidths = new int[count];
            var totalTrayWidth = 8;
            for (var i = 0; i < count; i++)
            {
                itemWidths[i] = Theme.Measure(titles[i], Theme.SmallBold).Width + 38;
                totalTrayWidth += itemWidths[i] + (i < count - 1 ? 4 : 0);
            }
            var availableCenter = Math.Max(140, rightLimit - leftCursor);
            if (totalTrayWidth > availableCenter)
            {
                var each = Math.Max(60, (availableCenter - 12) / count);
                totalTrayWidth = 8 + each * count + 4 * (count - 1);
                for (var i = 0; i < count; i++) itemWidths[i] = each;
            }
            var trayX = leftCursor + Math.Max(0, (availableCenter - totalTrayWidth) / 2);
            var idealCenterTrayX = (Width - totalTrayWidth) / 2;
            if (idealCenterTrayX >= leftCursor && idealCenterTrayX + totalTrayWidth <= rightLimit)
                trayX = idealCenterTrayX;

            var tray = new Rectangle(trayX, midY - 16, totalTrayWidth, 32);
            Theme.FillRounded(g, tray, 9, Theme.SurfaceSunken);
            Theme.StrokeRounded(g, tray, 9, Theme.Border);

            var cx = tray.X + 4;
            for (var i = 0; i < count; i++)
            {
                var pill = new Rectangle(cx, tray.Y + 3, itemWidths[i], 26);
                stageRects[i] = pill;
                var active = i == ActiveStage;
                var hot = i == hoverStage && !active;
                if (active)
                {
                    Theme.FillRoundedGradient(g, pill, 6, Theme.Blend(Theme.Accent, Color.White, 0.12f), Theme.Blend(Theme.Accent, Color.Black, 0.08f));
                    Theme.DrawTopBevel(g, pill, 6, 52);
                }
                else if (hot)
                    Theme.FillRounded(g, pill, 6, Theme.SurfaceHover);

                var fg = active ? Theme.AccentOnPrimary : hot ? Theme.ChromeText : Theme.ChromeMuted;
                Theme.DrawIcon(g, StageIcons[i], new RectangleF(pill.X + 9, pill.Y + 6, 14, 14), active ? Theme.AccentOnPrimary : (i == 1 ? Theme.Teal : fg));
                Theme.Label(g, titles[i], active ? Theme.SmallBold : Theme.Small,
                    new Rectangle(pill.X + 26, pill.Y, Math.Max(10, pill.Width - 30), pill.Height), fg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                cx += itemWidths[i] + 4;
            }
        }
    }

    /// <summary>Bottom instrument-grade status strip with message state, active theme badge and solver telemetry.</summary>
    internal sealed class StatusStrip : Control
    {
        internal StatusStrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Fill;
            Height = 32;
        }

        public string Message { get; set; }
        public bool Error { get; set; }
        public bool SolverReady { get; set; }
        public string Hint { get; set; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Theme.ChromeTop)) g.FillRectangle(back, ClientRectangle);
            using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, 0, 0, Width, 0);
            var middle = Height / 2;
            using (var dot = new SolidBrush(Error ? Theme.Danger : Theme.Accent)) g.FillEllipse(dot, 14, middle - 3, 6, 6);

            var chipText = SolverReady ? "ngspice 47 已就绪" : "未找到求解器";
            var chipWidth = Theme.Measure(chipText, Theme.MonoSmall).Width + 24;
            var chip = new Rectangle(Width - chipWidth - 12, middle - 10, chipWidth, 20);
            Theme.Chip(g, chipText, Theme.MonoSmall, chip, SolverReady ? Theme.SuccessSoft : Theme.DangerSoft,
                SolverReady ? Theme.SuccessSoft : Theme.DangerSoft, SolverReady ? Theme.Success : Theme.Danger);

            var themeTag = "主题: " + Theme.PaletteLabel(Theme.CurrentPalette);
            var themeTagW = Theme.Measure(themeTag, Theme.Small).Width + 18;
            var themeRect = new Rectangle(chip.Left - themeTagW - 8, middle - 10, themeTagW, 20);
            if (Width >= 900)
                Theme.Chip(g, themeTag, Theme.Small, themeRect, Theme.SurfaceAlt, Theme.Border, Theme.Muted);
            else
                themeRect = chip;

            var rightEdge = themeRect.Left - 12;
            Theme.Label(g, Message ?? string.Empty, Theme.Small, new Rectangle(28, 0, Math.Max(40, rightEdge - 36), Height),
                Error ? Theme.Danger : Theme.InkSoft, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            if (!string.IsNullOrEmpty(Hint) && Width >= 1180)
                Theme.Label(g, Hint, Theme.Small, new Rectangle(rightEdge - 340, 0, 332, Height), Theme.Faint,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    internal sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Surface; } }
        public override Color MenuItemSelected { get { return Theme.AccentSoft; } }
        public override Color MenuItemSelectedGradientBegin { get { return Theme.AccentSoft; } }
        public override Color MenuItemSelectedGradientEnd { get { return Theme.AccentSoft; } }
        public override Color MenuItemBorder { get { return Theme.AccentSoft; } }
        public override Color MenuBorder { get { return Theme.Border; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Surface; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Surface; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Surface; } }
        public override Color SeparatorDark { get { return Theme.Border; } }
        public override Color SeparatorLight { get { return Theme.Surface; } }
    }

    internal sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        internal MenuRenderer() : base(new MenuColors()) { }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? Theme.Faint : e.Item.Selected ? Theme.Accent : Theme.Ink;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawLine(pen, 10, e.Item.Height / 2, e.Item.Width - 10, e.Item.Height / 2);
        }
    }

    /// <summary>Suppresses intermediate Win32 repaints during multi-control stage transitions.</summary>
    internal sealed class RedrawScope : IDisposable
    {
        private const int WmSetRedraw = 0x000B;
        private const uint RdwErase = 0x0004;
        private const uint RdwFrame = 0x0400;
        private const uint RdwInvalidate = 0x0001;
        private const uint RdwAllChildren = 0x0080;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

        private readonly Control target;
        private readonly bool locked;

        internal RedrawScope(Control control)
        {
            target = control;
            if (target != null && !target.IsDisposed && target.IsHandleCreated && target.Visible)
            {
                SendMessage(target.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
                locked = true;
            }
        }

        public void Dispose()
        {
            if (!locked || target == null || target.IsDisposed || !target.IsHandleCreated) return;
            SendMessage(target.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
            RedrawWindow(target.Handle, IntPtr.Zero, IntPtr.Zero, RdwErase | RdwFrame | RdwInvalidate | RdwAllChildren);
        }
    }

    /// <summary>Clean themed transition page shown immediately during heavy 3D initialization or sync.</summary>
    internal sealed class UiStageLoader : Control
    {
        private string title = "正在切换工作区…";
        private string subtitle = "请稍候";
        private string icon = "cube";

        internal UiStageLoader()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Fill;
            Visible = false;
            BackColor = Theme.AppBg;
        }

        internal void ShowMessage(string heading, string detail, string iconName = "cube")
        {
            title = heading ?? "正在加载…";
            subtitle = detail ?? "";
            icon = iconName ?? "cube";
            BackColor = Theme.AppBg;
            Visible = true;
            BringToFront();
            Invalidate();
            Update();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Theme.AppBg))
                g.FillRectangle(bg, ClientRectangle);

            var cardW = Math.Min(Math.Max(260, ClientSize.Width - 48), 380);
            var cardH = 116;
            var card = new Rectangle((ClientSize.Width - cardW) / 2, (ClientSize.Height - cardH) / 2, cardW, cardH);
            Theme.FillRounded(g, card, 12, Theme.Surface);
            Theme.StrokeRounded(g, card, 12, Theme.BorderStrong);

            var badge = new Rectangle(card.X + 20, card.Y + 24, 38, 38);
            Theme.FillRounded(g, badge, 10, Theme.AccentSoft);
            Theme.StrokeRounded(g, badge, 10, Theme.AccentBorder);
            Theme.DrawIcon(g, icon, new RectangleF(badge.X + 9, badge.Y + 9, 20, 20), Theme.Accent);

            Theme.Label(g, title, Theme.BodyBold, new Rectangle(badge.Right + 14, card.Y + 22, card.Right - badge.Right - 30, 24),
                Theme.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            Theme.Label(g, subtitle, Theme.Small, new Rectangle(badge.Right + 14, card.Y + 46, card.Right - badge.Right - 30, 22),
                Theme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            var track = new Rectangle(card.X + 20, card.Bottom - 20, card.Width - 40, 4);
            Theme.FillRounded(g, track, 2, Theme.SurfaceHover);
            var barW = Math.Max(48, track.Width * 2 / 5);
            var bar = new Rectangle(track.X + (track.Width - barW) / 3, track.Y, barW, track.Height);
            Theme.FillRounded(g, bar, 2, Theme.Accent);
        }
    }

    /// <summary>Theme-aware vertical scroll container replacing WinForms' bright white native AutoScroll bars.</summary>
    internal sealed class UiScrollHost : Panel, IMessageFilter
    {
        private const int WmMouseWheel = 0x020A;
        private const int BarWidth = 10;

        private sealed class ThinBar : Control
        {
            internal int ViewportHeight;
            internal int ContentHeight;
            internal int ScrollOffset;
            internal event Action<int> ScrollRequested;
            private bool hovered;
            private bool dragging;
            private int dragStartY;
            private int dragStartOffset;

            internal ThinBar()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                Width = BarWidth;
                Dock = DockStyle.Right;
                Visible = false;
                Cursor = Cursors.Hand;
            }

            private Rectangle ThumbRect()
            {
                var h = Math.Max(1, ClientSize.Height - 4);
                var maxScroll = Math.Max(1, ContentHeight - ViewportHeight);
                var thumbH = Math.Max(26, (int)Math.Round(h * (double)ViewportHeight / Math.Max(1, ContentHeight)));
                thumbH = Math.Min(h, thumbH);
                var track = Math.Max(1, h - thumbH);
                var y = 2 + (int)Math.Round(track * (double)ScrollOffset / maxScroll);
                return new Rectangle(2, y, Math.Max(4, ClientSize.Width - 4), thumbH);
            }

            protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                var thumb = ThumbRect();
                if (thumb.Contains(e.Location))
                {
                    dragging = true;
                    dragStartY = e.Y;
                    dragStartOffset = ScrollOffset;
                    Capture = true;
                }
                else
                {
                    var maxScroll = Math.Max(1, ContentHeight - ViewportHeight);
                    var track = Math.Max(1, ClientSize.Height - 4 - thumb.Height);
                    var ratio = Math.Max(0.0, Math.Min(1.0, (e.Y - 2 - thumb.Height * 0.5) / track));
                    if (ScrollRequested != null) ScrollRequested((int)Math.Round(ratio * maxScroll));
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!dragging) return;
                var thumb = ThumbRect();
                var track = Math.Max(1, ClientSize.Height - 4 - thumb.Height);
                var maxScroll = Math.Max(1, ContentHeight - ViewportHeight);
                var next = dragStartOffset + (int)Math.Round((e.Y - dragStartY) * (double)maxScroll / track);
                if (ScrollRequested != null) ScrollRequested(next);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (dragging) { dragging = false; Capture = false; Invalidate(); }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var trackBg = Parent != null ? Parent.BackColor : Theme.SurfaceAlt;
                using (var bg = new SolidBrush(trackBg))
                    g.FillRectangle(bg, ClientRectangle);
                if (ContentHeight <= ViewportHeight) return;
                var thumb = ThumbRect();
                var color = dragging ? Theme.Accent :
                    hovered ? Theme.Blend(Theme.Muted, Theme.Ink, 0.25f) :
                    Theme.Blend(Theme.BorderStrong, Theme.Muted, 0.35f);
                Theme.FillRounded(g, thumb, 3, color);
            }
        }

        private readonly Panel viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = false };
        private readonly ThinBar bar = new ThinBar();
        private readonly Control content;
        private int scrollY;
        private bool filterRegistered;
        private bool updatingLayout;

        internal Control Content { get { return content; } }
        internal int ViewportWidth { get { return Math.Max(1, viewport.ClientSize.Width); } }
        internal int ScrollOffset { get { return scrollY; } set { SetScrollOffset(value); } }

        internal UiScrollHost(Control innerContent)
        {
            content = innerContent;
            AutoScroll = false;
            DoubleBuffered = true;
            viewport.BackColor = BackColor;
            content.Location = Point.Empty;
            content.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            viewport.Controls.Add(content);
            Controls.Add(viewport);
            Controls.Add(bar);

            bar.ScrollRequested += SetScrollOffset;
            viewport.SizeChanged += delegate { SyncScrollMetrics(); };
            content.SizeChanged += delegate { SyncScrollMetrics(); };
            content.Layout += delegate { SyncScrollMetrics(); };
            BackColorChanged += delegate { viewport.BackColor = BackColor; bar.Invalidate(); };
            Theme.Changed += OnThemeChanged;
        }

        private void OnThemeChanged()
        {
            viewport.BackColor = BackColor;
            bar.Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!filterRegistered)
            {
                Application.AddMessageFilter(this);
                filterRegistered = true;
            }
            SyncScrollMetrics();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (filterRegistered)
            {
                Application.RemoveMessageFilter(this);
                filterRegistered = false;
            }
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Theme.Changed -= OnThemeChanged;
                if (filterRegistered)
                {
                    Application.RemoveMessageFilter(this);
                    filterRegistered = false;
                }
            }
            base.Dispose(disposing);
        }

        internal void SyncScrollMetrics()
        {
            if (updatingLayout || IsDisposed || content == null) return;
            updatingLayout = true;
            try
            {
                var viewH = Math.Max(1, viewport.ClientSize.Height);
                var baseW = Math.Max(1, ClientSize.Width - Padding.Horizontal);
                var targetW = Math.Max(1, baseW - (bar.Visible ? BarWidth : 0));
                UpdateContentWidthAndHeight(targetW);
                var contentH = MeasureContentHeight();
                var needBar = contentH > viewH + 1;
                if (bar.Visible != needBar)
                {
                    bar.Visible = needBar;
                    targetW = Math.Max(1, baseW - (needBar ? BarWidth : 0));
                    UpdateContentWidthAndHeight(targetW);
                    contentH = MeasureContentHeight();
                }
                var maxScroll = Math.Max(0, contentH - viewH);
                if (scrollY > maxScroll) scrollY = maxScroll;
                if (scrollY < 0) scrollY = 0;
                content.Top = -scrollY;
                bar.ViewportHeight = viewH;
                bar.ContentHeight = contentH;
                bar.ScrollOffset = scrollY;
                bar.Invalidate();
            }
            finally { updatingLayout = false; }
        }

        private void UpdateContentWidthAndHeight(int targetW)
        {
            if (content is FlowLayoutPanel)
            {
                var pref = content.GetPreferredSize(new Size(targetW, 0));
                var h = Math.Max(viewport.ClientSize.Height, pref.Height);
                if (content.Width != targetW || content.Height != h)
                    content.Size = new Size(targetW, h);
            }
            else
            {
                var h = Math.Max(viewport.ClientSize.Height, MeasureDockStackHeight(targetW));
                if (content.Width != targetW || content.Height != h)
                    content.Size = new Size(targetW, h);
            }
        }

        private int MeasureDockStackHeight(int targetW)
        {
            if (content.Width != targetW) content.Width = targetW;
            var total = content.Padding.Vertical;
            foreach (Control child in content.Controls)
            {
                if (!child.Visible) continue;
                total += child.Height + child.Margin.Vertical;
            }
            return total;
        }

        private int MeasureContentHeight()
        {
            if (content is FlowLayoutPanel)
                return Math.Max(content.Height, content.GetPreferredSize(new Size(Math.Max(1, content.Width), 0)).Height);
            var maxBottom = 0;
            foreach (Control child in content.Controls)
            {
                if (!child.Visible) continue;
                var b = child.Bottom + child.Margin.Bottom;
                if (b > maxBottom) maxBottom = b;
            }
            return maxBottom + content.Padding.Bottom;
        }

        private void SetScrollOffset(int next)
        {
            var viewH = Math.Max(1, viewport.ClientSize.Height);
            var contentH = MeasureContentHeight();
            var maxScroll = Math.Max(0, contentH - viewH);
            var clamped = Math.Max(0, Math.Min(maxScroll, next));
            if (clamped == scrollY) return;
            scrollY = clamped;
            content.Top = -scrollY;
            bar.ScrollOffset = scrollY;
            bar.Invalidate();
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WmMouseWheel || !Visible || !Enabled || !bar.Visible) return false;
            var form = FindForm();
            if (form == null || Form.ActiveForm != form) return false;
            var cursor = Cursor.Position;
            var local = PointToClient(cursor);
            if (!ClientRectangle.Contains(local)) return false;

            // Let inner scrollable controls (TreeView / ListBox / ComboBox / multiline TextBox) scroll themselves
            var hit = ChildAtScreenPoint(content, cursor);
            for (var c = hit; c != null && c != content && c != this; c = c.Parent)
            {
                if (c is TreeView || c is ListBox || c is ComboBox) return false;
                var tb = c as TextBoxBase;
                if (tb != null && tb.Multiline) return false;
            }

            var delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            if (delta == 0) return false;
            SetScrollOffset(scrollY - (delta > 0 ? 48 : -48));
            return true;
        }

        private static Control ChildAtScreenPoint(Control root, Point screenPoint)
        {
            var cur = root;
            while (cur != null)
            {
                var next = cur.GetChildAtPoint(cur.PointToClient(screenPoint), GetChildAtPointSkip.Invisible);
                if (next == null) break;
                cur = next;
            }
            return cur;
        }
    }
}
