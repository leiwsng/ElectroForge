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
            Radius = 6;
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
                ink = Color.White;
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
            Theme.FillRounded(g, box, Radius, fill);
            if (line != fill) Theme.StrokeRounded(g, box, Radius, line);
            if (on && Focused && Kind == ButtonKind.Primary)
            {
                var focus = Rectangle.Inflate(box, -3, -3);
                if (focus.Width > 0 && focus.Height > 0) Theme.StrokeRounded(g, focus, Math.Max(0, Radius - 2), Color.White);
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
            if (AlignLeft && Text.IndexOf('\n') >= 0)
            {
                Theme.Label(g, Text, Font, new Rectangle(Padding.Left, 0,
                    Math.Max(0, Width - Padding.Horizontal), Height), ink,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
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
            Theme.FillRounded(g, box, 5, on ? Theme.Surface : Theme.SurfaceAlt);
            Theme.StrokeRounded(g, box, 5, !on ? Theme.Border : Focused ? Theme.Accent : hover ? Theme.BorderStrong : Theme.Border);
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

        private Color line = Theme.Border;

        internal UiTextBox()
        {
            BorderStyle = BorderStyle.FixedSingle;
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
            Font = Theme.Body;
        }

        public Color LineColor { get { return line; } set { line = value; PaintLine(); } }
        public string CueText { get; set; }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!string.IsNullOrEmpty(CueText)) SendMessage(Handle, EM_SETCUEBANNER, new IntPtr(1), CueText);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); line = Theme.Accent; PaintLine(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); line = Theme.Border; PaintLine(); }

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
                using (var pen = new Pen(line)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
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

        private Color line = Theme.Border;

        internal UiNumeric()
        {
            BorderStyle = BorderStyle.FixedSingle;
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
            Font = Theme.Body;
            TextAlign = HorizontalAlignment.Right;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); line = Theme.Accent; PaintLine(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); line = Theme.Border; PaintLine(); }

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
                using (var pen = new Pen(line)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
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
            DrawMode = TabDrawMode.OwnerDrawFixed;
            SizeMode = TabSizeMode.Fixed;
            ItemSize = new Size(96, 34);
            Font = Theme.Body;
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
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

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= TabCount) return;
            var g = e.Graphics;
            var rect = e.Bounds;
            var selected = e.Index == SelectedIndex;
            var hot = e.Index == hover && !selected;
            using (var fill = new SolidBrush(selected ? Theme.Surface : hot ? Theme.AccentSoft : Theme.SurfaceAlt))
                g.FillRectangle(fill, rect);
            Theme.Label(g, TabPages[e.Index].Text, selected ? Theme.BodyBold : Theme.Body, rect,
                selected ? Theme.Ink : hot ? Theme.Accent : Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            if (selected)
                using (var fill = new SolidBrush(Theme.Accent))
                    g.FillRectangle(fill, rect.Left + 14, rect.Bottom - 3, rect.Width - 28, 2);
        }
    }

    /// <summary>Owner-drawn tree with vector icons, full-row hover and custom chevrons.</summary>
    internal sealed class UiTree : TreeView
    {
        private const int SetExtendedStyle = 0x112C;
        private const int NativeDoubleBuffer = 0x0004;
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr mask, IntPtr style);
        private TreeNode hover;

        /// <summary>Diagnostic escape hatch: ELECTROFORGE_NATIVE_TREE=1 falls back to the
        /// native tree drawing. If a visual artifact disappears in this mode it belongs to
        /// our owner-draw; if it persists it is an external overlay (IME, drag image, DWM).</summary>
        private static readonly bool NativeTree = Environment.GetEnvironmentVariable("ELECTROFORGE_NATIVE_TREE") == "1";

        internal UiTree()
        {
            DrawMode = NativeTree ? TreeViewDrawMode.Normal : TreeViewDrawMode.OwnerDrawAll;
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

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            // WM_VSCROLL / WM_HSCROLL: owner-drawn glyphs must be repainted in full.
            if (message.Msg == 0x0115 || message.Msg == 0x0114) Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SendMessage(Handle, SetExtendedStyle, new IntPtr(NativeDoubleBuffer), new IntPtr(NativeDoubleBuffer));
            ApplyDpi();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            ApplyDpi();
        }

        /// <summary>TreeView does not scale ItemHeight with DPI, so rows would overlap the
        /// scaled font on 125–200% displays. Scale the row and indent explicitly.</summary>
        private void ApplyDpi()
        {
            if (!IsHandleCreated) return;
            using (var graphics = CreateGraphics())
            {
                var scale = graphics.DpiX / 96f;
                ItemHeight = Math.Max(28, (int)Math.Round(28 * scale));
                Indent = Math.Max(14, (int)Math.Round(14 * scale));
            }
            Invalidate();
        }

        protected override void OnDrawNode(DrawTreeNodeEventArgs e)
        {
            var node = e.Node;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            e.DrawDefault = false;
            // Repaint the whole invalidated strip. Using node.Bounds alone leaves the old
            // glyphs behind when a row is scrolled or its text changed.
            // Clamp to one row: native bounds can be taller than ItemHeight on scaled
            // displays, which would centre the text across two rows and overlap them.
            var bounds = e.Bounds.Height > 0 ? e.Bounds : node.Bounds;
            var rowHeight = Math.Min(Math.Max(1, bounds.Height), ItemHeight);
            var row = new Rectangle(0, bounds.Top, Width, rowHeight);
            var selected = node.IsSelected;
            var hot = node == hover && !selected;
            var group = node.Nodes.Count > 0;
            using (var back = new SolidBrush(selected ? Theme.AccentSoft : hot ? Theme.SurfaceHover : Theme.Surface))
                g.FillRectangle(back, row);
            if (selected)
                using (var bar = new SolidBrush(Theme.Accent)) g.FillRectangle(bar, 0, row.Top + 7, 3, row.Height - 14);
            var middle = row.Top + row.Height / 2f;
            var glyph = 6 + node.Level * Indent;
            if (group)
                Theme.DrawIcon(g, node.IsExpanded ? "chevron-down" : "chevron-right", new RectangleF(glyph, middle - 7, 14, 14), Theme.Muted);
            var icon = new RectangleF(glyph + 18, middle - 9, 18, 18);
            var symbol = node.Tag as ElectroForge.Core.KiCadLibrarySymbol;
            var instrumentNode = node.Tag as ElectroForge.Core.SchematicInstrument;
            var color = selected ? Theme.Accent : group ? Theme.InkSoft :
                symbol != null && !symbol.HasSimulationModel ? Theme.Faint : Theme.Muted;
            if (symbol == null && instrumentNode != null) Theme.DrawIcon(g, instrumentNode.IsScope ? "scope" : "op", icon, color);
            else if (symbol == null) Theme.DrawNodeIcon(g, node.Tag as string, group, icon, color);
            else
            {
                var drawing = symbol.Drawing ?? symbol.Preview;
                if (drawing != null)
                {
                    var saved = g.Save();
                    try
                    {
                        g.TranslateTransform(icon.X + icon.Width / 2, middle);
                        g.ScaleTransform(0.17f, 0.17f);
                        using (var pen = new Pen(color, 5)) LibraryDrawing.Paint(g, pen, drawing);
                    }
                    finally { g.Restore(saved); }
                }
                else Theme.DrawIcon(g, "dot", icon, color);
            }
            var textLeft = (int)icon.Right + 8;
            Theme.Label(g, node.Text, group ? Theme.BodyBold : Theme.Body,
                new Rectangle(textLeft, row.Top, Math.Max(10, Width - textLeft - 6), row.Height),
                selected ? Theme.Accent : group ? Theme.Ink :
                    symbol != null && !symbol.HasSimulationModel ? Theme.Faint : Theme.InkSoft,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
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
                    var glyph = 6 + node.Level * Indent;
                    if (node.Nodes.Count > 0 && e.X >= glyph - 4 && e.X <= glyph + 18) { node.Toggle(); return; }
                    if (e.X < node.Bounds.Left) { SelectedNode = node; return; }
                }
            }
            base.OnMouseDown(e);
        }

        private TreeNode NodeAt(Point point)
        {
            foreach (TreeNode root in Nodes)
            {
                var found = NodeAt(root, point);
                if (found != null) return found;
            }
            return null;
        }

        private static TreeNode NodeAt(TreeNode node, Point point)
        {
            if (!node.IsVisible) return null;
            if (point.Y >= node.Bounds.Top && point.Y < node.Bounds.Bottom) return node;
            foreach (TreeNode child in node.Nodes)
            {
                var found = NodeAt(child, point);
                if (found != null) return found;
            }
            return null;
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

    /// <summary>Application title bar with the product mark and the current project state.</summary>
    internal sealed class HeaderBar : Control
    {
        internal HeaderBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Fill;
            Height = 46;
        }

        public string ProjectName { get; set; }
        public bool Dirty { get; set; }
        public bool SolverReady { get; set; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var chrome = new LinearGradientBrush(ClientRectangle, Theme.ChromeTop, Theme.ChromeBottom, LinearGradientMode.Vertical))
                g.FillRectangle(chrome, ClientRectangle);
            using (var rule = new LinearGradientBrush(new Rectangle(0, Height - 2, Width, 2), Theme.Teal, Theme.Accent, LinearGradientMode.Horizontal))
                g.FillRectangle(rule, 0, Height - 2, Width, 2);

            var mark = new Rectangle(16, 9, 26, 26);
            using (var path = Theme.Rounded(mark, 7))
            using (var fill = new LinearGradientBrush(mark, Color.FromArgb(56, 189, 248), Theme.Accent, LinearGradientMode.ForwardDiagonal))
                g.FillPath(fill, path);
            Theme.DrawIcon(g, "bolt", new RectangleF(mark.X + 5, mark.Y + 5, 16, 16), Color.White);
            var wordmark = Theme.Measure("ElectroForge", Theme.Title).Width;
            Theme.Label(g, "ElectroForge", Theme.Title, new Rectangle(52, 0, wordmark + 6, Height - 2), Theme.ChromeText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            Theme.Label(g, "电路工作台", Theme.Small, new Rectangle(52 + wordmark + 12, 1, 120, Height - 2), Theme.ChromeMuted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            var name = string.IsNullOrWhiteSpace(ProjectName) ? "未命名工程" : ProjectName;
            var nameWidth = Theme.Measure(name, Theme.Body).Width;
            var pill = new Rectangle(Width - nameWidth - 62, 10, nameWidth + 46, 24);
            Theme.FillRounded(g, pill, 12, Theme.ChromeLine);
            using (var dot = new SolidBrush(Dirty ? Theme.Warning : Theme.Success))
                g.FillEllipse(dot, pill.X + 11, pill.Y + 9, 6, 6);
            Theme.Label(g, name, Theme.Body, new Rectangle(pill.X + 24, pill.Y, pill.Width - 30, pill.Height), Theme.ChromeText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>Bottom status strip with message state, solver readiness and shortcut hints.</summary>
    internal sealed class StatusStrip : Control
    {
        internal StatusStrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Fill;
            Height = 34;
        }

        public string Message { get; set; }
        public bool Error { get; set; }
        public bool SolverReady { get; set; }
        public string Hint { get; set; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Theme.SurfaceAlt)) g.FillRectangle(back, ClientRectangle);
            using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, 0, 0, Width, 0);
            var middle = Height / 2 + 1;
            using (var dot = new SolidBrush(Error ? Theme.Danger : Theme.Accent)) g.FillEllipse(dot, 16, middle - 3, 6, 6);
            var chipText = SolverReady ? "ngspice 已就绪" : "未找到求解器";
            var chipWidth = Theme.Measure(chipText, Theme.Small).Width + 30;
            var chip = new Rectangle(Width - chipWidth - 14, middle - 11, chipWidth, 22);
            var message = Message ?? string.Empty;
            var hintWidth = string.IsNullOrEmpty(Hint) ? 0 : Theme.Measure(Hint, Theme.Small).Width;
            var showHint = hintWidth > 0 && chip.Left - hintWidth - 48 >= Math.Max(280, Theme.Measure(message, Theme.Body).Width);
            var messageRight = chip.Left - (showHint ? hintWidth + 24 : 12);
            Theme.Label(g, message, Theme.Body, new Rectangle(32, 1, Math.Max(0, messageRight - 32), Height - 1),
                Error ? Theme.Danger : Theme.InkSoft,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            Theme.Chip(g, chipText, Theme.Small, chip, SolverReady ? Theme.SuccessSoft : Theme.DangerSoft,
                SolverReady ? Theme.SuccessSoft : Theme.DangerSoft, SolverReady ? Theme.Success : Theme.Danger);
            using (var dot = new SolidBrush(SolverReady ? Theme.Success : Theme.Danger)) g.FillEllipse(dot, chip.X + 9, chip.Y + 8, 6, 6);
            if (showHint)
                Theme.Label(g, Hint, Theme.Small, new Rectangle(chip.Left - hintWidth - 12, 1, hintWidth, Height - 1), Theme.Faint,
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
}
