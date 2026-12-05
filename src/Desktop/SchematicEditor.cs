using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed class LayoutItem
    {
        public string Id, Name, Kind, Value;
        public PointF Center;
        public string[] Nets;
        public bool Device, Mirrored;
        public float Height { get { return Device ? (float)Math.Max(44, Math.Ceiling(Nets.Length / 2.0) * 18 + 12) : 40; } }

        public RectangleF Body
        {
            get { return new RectangleF(Center.X - 43, Center.Y - Height / 2, 86, Height); }
        }

        public int Side(int index)
        {
            var left = index < (Nets.Length + 1) / 2;
            return left != Mirrored ? -1 : 1;
        }

        public PointF Pin(int index)
        {
            var count = (Nets.Length + 1) / 2;
            return new PointF(Center.X + Side(index) * 48, Device ? Body.Top + 14 + (index % count) * 18 : Center.Y);
        }

        public static List<LayoutItem> For(Project project)
        {
            if (project == null) return new List<LayoutItem>();
            var parts = project.Parts.Select((part, index) => new LayoutItem {
                Id = part.Id, Name = part.Designator, Kind = part.Kind,
                Value = part.Value.ToString("G5", CultureInfo.InvariantCulture) + " " + Circuit.Unit(part.Kind),
                Mirrored = IsMirrored(part),
                Center = Position(part.X, part.Y, index), Nets = new[] { part.Positive, part.Negative }
            }).ToList();
            foreach (var device in project.Devices ?? new List<DeviceInstance>())
                parts.Add(new LayoutItem { Id = device.Id, Name = device.Name, Value = device.Definition.Name,
                    Center = Position(device.X, device.Y, parts.Count), Nets = device.Nets.ToArray(), Device = true });
            return parts;
        }

        public static bool IsMirrored(Part part)
        {
            return part.Mirrored ?? (Circuit.Prefix(part.Kind) == "V" && Circuit.Net(part.Negative) == "0");
        }

        private static PointF Position(double? x, double? y, int index)
        {
            return new PointF((float)(x ?? (104 + index % 3 * 176 + index / 3 % 2 * 32)), (float)(y ?? (104 + index / 3 * 128)));
        }
    }

    internal sealed class SchematicEditor : Panel
    {
        private readonly Drawing drawing = new Drawing();

        public SchematicEditor()
        {
            Dock = DockStyle.Fill;
            AutoScroll = true;
            BackColor = Color.White;
            Controls.Add(drawing);
            drawing.Wire += (a, b) => { if (Wire != null) Wire(a, b); };
            drawing.Disconnect += (id, terminal) => { if (Disconnect != null) Disconnect(id, terminal); };
            drawing.Mirror += id => { if (Mirror != null) Mirror(id); };
            drawing.Probe += net => { if (Probe != null) Probe(net); };
            drawing.MovePart += (id, x, y) => { if (MovePart != null) MovePart(id, x, y); };
            drawing.Edit += id => { if (Edit != null) Edit(id); };
            Resize += delegate { Fit(); };
        }

        public event Action<string, string> Wire;
        public event Action<string, int> Disconnect;
        public event Action<string> Mirror, Probe;
        public event Action<string, float, float> MovePart;
        public event Action<string> Edit;
        public Project Project { set { drawing.ShowProject(value); Fit(); } }

        public void Zoom(float amount)
        {
            drawing.ZoomFactor = Math.Max(0.4f, Math.Min(2.5f, drawing.ZoomFactor + amount));
            Fit();
            drawing.Invalidate();
        }

        public void ResetZoom() { Zoom(1 - drawing.ZoomFactor); }

        private void Fit()
        {
            drawing.Size = new Size(Math.Max((int)Math.Ceiling(drawing.DesiredWidth * drawing.ZoomFactor), ClientSize.Width - 10),
                Math.Max((int)Math.Ceiling(drawing.DesiredHeight * drawing.ZoomFactor), ClientSize.Height - 10));
        }

        private sealed class Drawing : Control
        {
            private List<LayoutItem> parts = new List<LayoutItem>();
            private LayoutItem moving;
            private PointF mouse, delta, moveStart;
            private Tuple<LayoutItem, int> pin;
            public float ZoomFactor = 1;
            public event Action<string, string> Wire;
            public event Action<string, int> Disconnect;
            public event Action<string> Mirror, Probe;
            public event Action<string, float, float> MovePart;
            public event Action<string> Edit;

            public int DesiredWidth { get { return parts.Count == 0 ? 526 : (int)Math.Max(526, parts.Max(item => item.Center.X) + 125); } }
            public int DesiredHeight { get { return parts.Count == 0 ? 315 : (int)Math.Max(315, parts.Max(item => item.Body.Bottom) + 70); } }

            public Drawing()
            {
                DoubleBuffered = true;
                BackColor = Color.White;
                AccessibleName = "可拖动的电路原理图";
                TabStop = true;
            }

            public void ShowProject(Project project)
            {
                parts = LayoutItem.For(project);
                moving = null;
                pin = null;
                Invalidate();
            }

            private Tuple<LayoutItem, int> HitPin(Point p)
            {
                foreach (var item in parts.AsEnumerable().Reverse())
                    for (var i = 0; i < item.Nets.Length; i++)
                    {
                        var point = item.Pin(i);
                        if (Math.Abs(point.X - p.X) <= 10 && Math.Abs(point.Y - p.Y) <= 9) return Tuple.Create(item, i);
                    }
                return null;
            }

            private Point DocumentPoint(Point p) { return new Point((int)(p.X / ZoomFactor), (int)(p.Y / ZoomFactor)); }
            private static float Snap(float value, int minimum) { return Math.Max(minimum, Math.Min(12000, (float)Math.Round(value / 8) * 8)); }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button == MouseButtons.Right)
                {
                    pin = null;
                    Invalidate();
                    var terminal = HitPin(DocumentPoint(e.Location));
                    var component = parts.LastOrDefault(item => item.Body.Contains(DocumentPoint(e.Location)));
                    if (terminal == null && (component == null || component.Device)) return;
                    var menu = new ContextMenuStrip();
                    if (terminal != null) menu.Items.Add("断开此端子", null, delegate
                    {
                        if (Disconnect != null) Disconnect(terminal.Item1.Id, terminal.Item2);
                    });
                    else menu.Items.Add("左右翻转符号", null, delegate { if (Mirror != null) Mirror(component.Id); });
                    menu.Closed += delegate { menu.Dispose(); };
                    menu.Show(this, e.Location);
                    return;
                }
                if (e.Button != MouseButtons.Left) return;
                Focus();
                var location = DocumentPoint(e.Location);
                var target = HitPin(location);
                if (target != null)
                {
                    if ((ModifierKeys & Keys.Control) != 0)
                    {
                        pin = null;
                        if (Probe != null) Probe(target.Item1.Nets[target.Item2]);
                        return;
                    }
                    if (pin != null && !pin.Equals(target)) Connect(target);
                    else { pin = target; mouse = location; Capture = true; Invalidate(); }
                    return;
                }
                pin = null;
                var body = parts.LastOrDefault(item => item.Body.Contains(location));
                if (body == null) { Invalidate(); return; }
                if (e.Clicks == 2) { if (Edit != null) Edit(body.Id); return; }
                moving = body;
                moveStart = body.Center;
                delta = new PointF(body.Center.X - location.X, body.Center.Y - location.Y);
                Capture = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                mouse = DocumentPoint(e.Location);
                Cursor = moving == null && HitPin(DocumentPoint(e.Location)) != null ? Cursors.Cross : Cursors.Default;
                if (moving != null)
                    moving.Center = new PointF(Snap(mouse.X + delta.X, 64), Snap(mouse.Y + delta.Y, 64));
                if (moving != null || pin != null) Invalidate();
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (e.Button != MouseButtons.Left) return;
                Capture = false;
                if (moving != null)
                {
                    var part = moving;
                    moving = null;
                    if (MovePart != null && part.Center != moveStart) MovePart(part.Id, part.Center.X, part.Center.Y);
                    return;
                }
                var target = HitPin(DocumentPoint(e.Location));
                if (pin != null && target != null && !pin.Equals(target)) Connect(target);
            }

            private void Connect(Tuple<LayoutItem, int> target)
            {
                var first = pin.Item1.Nets[pin.Item2];
                pin = null;
                Capture = false;
                if (Wire != null) Wire(first, target.Item1.Nets[target.Item2]);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(ZoomFactor, ZoomFactor);
                using (var dot = new SolidBrush(Color.FromArgb(215, 226, 242)))
                using (var ink = new SolidBrush(Workspace.Ink))
                using (var muted = new SolidBrush(Workspace.Muted))
                using (var accent = new SolidBrush(Workspace.Accent))
                using (var lead = new Pen(Workspace.Accent, 1.6f))
                using (var outline = new Pen(Workspace.Ink, 1.6f))
                using (var font = new Font("Microsoft YaHei UI", 9f))
                using (var nameFont = new Font("Segoe UI", 9.5f, FontStyle.Bold))
                {
                    for (var y = 48; y <= e.ClipRectangle.Bottom / ZoomFactor; y += 16)
                        if (y >= e.ClipRectangle.Top / ZoomFactor)
                            for (var x = 16; x <= e.ClipRectangle.Right / ZoomFactor; x += 16)
                                if (x >= e.ClipRectangle.Left / ZoomFactor) g.FillEllipse(dot, x, y, 2, 2);

                    g.FillRectangle(Brushes.AliceBlue, 0, 0, Width / ZoomFactor, 37);
                    g.DrawString(parts.Count == 0 ? "双击左侧元件开始搭建电路" :
                        "拖动接线   ·   双击编辑   ·   Ctrl+点击端子查看信号", font, muted, 15, 11);
                    var groups = parts.SelectMany(item => Enumerable.Range(0, item.Nets.Length)
                        .Select(index => Tuple.Create(item, index))).GroupBy(terminal => Circuit.Net(terminal.Item1.Nets[terminal.Item2]))
                        .ToDictionary(group => group.Key, group => group.ToArray());
                    var lane = 0;
                    foreach (var group in groups.Where(group => group.Key != "0" && group.Value.Length > 1))
                    {
                        var pins = group.Value.OrderBy(terminal => terminal.Item1.Pin(terminal.Item2).X)
                            .ThenBy(terminal => terminal.Item1.Pin(terminal.Item2).Y).ToArray();
                        for (var i = 1; i < pins.Length; i++) DrawConnection(g, lead, pins[i - 1], pins[i], lane);
                        lane = (lane + 1) % 4;
                    }
                    foreach (var item in parts)
                    {
                        var box = item.Body;
                        g.FillRectangle(Brushes.White, box);
                        if (item.Device) g.DrawRectangle(outline, box.X, box.Y, box.Width, box.Height);
                        else
                        {
                            for (var i = 0; i < item.Nets.Length; i++)
                                g.DrawLine(outline, item.Pin(i), new PointF(item.Center.X + item.Side(i) * 21, item.Center.Y));
                            var state = g.Save();
                            g.TranslateTransform(item.Center.X, item.Center.Y);
                            if (item.Mirrored) g.ScaleTransform(-1, 1);
                            ConnectionDiagram.Symbol(g, outline, item.Kind, 0, 0);
                            g.Restore(state);
                        }
                        g.DrawString(item.Name, nameFont, ink, item.Center.X - g.MeasureString(item.Name, nameFont).Width / 2, box.Top - 19);
                        g.DrawString(item.Value, font, muted, item.Center.X - g.MeasureString(item.Value, font).Width / 2, box.Bottom + 1);
                        for (var i = 0; i < item.Nets.Length; i++)
                        {
                            var terminal = item.Pin(i);
                            var net = Circuit.Net(item.Nets[i]);
                            if (net == "0") { DrawGround(g, outline, terminal); continue; }
                            var count = groups[net].Length;
                            if (count == 1)
                            {
                                g.FillEllipse(Brushes.White, terminal.X - 3, terminal.Y - 3, 6, 6);
                                g.DrawEllipse(lead, terminal.X - 3, terminal.Y - 3, 6, 6);
                            }
                            else g.FillEllipse(accent, terminal.X - 2.75f, terminal.Y - 2.75f, 5.5f, 5.5f);
                            var label = count == 1 && net.StartsWith("n_", StringComparison.Ordinal) ? "未接" : net;
                            g.DrawString(label, font, muted, terminal.X - g.MeasureString(label, font).Width / 2, terminal.Y + 7);
                        }
                    }
                    if (pin != null)
                    {
                        var point = pin.Item1.Pin(pin.Item2);
                        lead.DashStyle = DashStyle.Dash;
                        DrawWire(g, lead, point, mouse);
                        g.DrawEllipse(outline, point.X - 7, point.Y - 7, 14, 14);
                    }
                }
            }

            private static void DrawGround(Graphics g, Pen pen, PointF terminal)
            {
                var x = terminal.X;
                var y = terminal.Y;
                g.DrawLine(pen, x, y, x, y + 10);
                g.DrawLine(pen, x - 7, y + 10, x + 7, y + 10);
                g.DrawLine(pen, x - 5, y + 14, x + 5, y + 14);
                g.DrawLine(pen, x - 2, y + 18, x + 2, y + 18);
            }

            private void DrawConnection(Graphics g, Pen pen, Tuple<LayoutItem, int> start, Tuple<LayoutItem, int> end, int lane)
            {
                var first = start.Item1.Pin(start.Item2);
                var last = end.Item1.Pin(end.Item2);
                var firstExit = new PointF(Math.Max(2, first.X + start.Item1.Side(start.Item2) * 13), first.Y);
                var lastExit = new PointF(Math.Max(2, last.X + end.Item1.Side(end.Item2) * 13), last.Y);
                var left = Math.Min(firstExit.X, lastExit.X);
                var right = Math.Max(firstExit.X, lastExit.X);
                var nearby = parts.Where(item => item.Body.Right >= left && item.Body.Left <= right).ToArray();
                var top = Math.Min(first.Y, last.Y);
                var bottom = Math.Max(first.Y, last.Y);
                var blocked = nearby.Any(item => item.Body.Bottom >= top && item.Body.Top <= bottom);
                if (start.Item1.Side(start.Item2) > 0 && end.Item1.Side(end.Item2) < 0 && firstExit.X <= lastExit.X && !blocked)
                {
                    DrawWire(g, pen, first, last);
                    return;
                }
                var routeY = nearby.Select(item => item.Body.Bottom).Concat(new[] { start.Item1.Body.Bottom, end.Item1.Body.Bottom }).Max() + 30 + lane * 7;
                firstExit.X = BypassPins(start.Item1, start.Item1.Side(start.Item2), firstExit, routeY, lane);
                lastExit.X = BypassPins(end.Item1, end.Item1.Side(end.Item2), lastExit, routeY, lane);
                g.DrawLines(pen, new[] { first, firstExit, new PointF(firstExit.X, routeY), new PointF(lastExit.X, routeY), lastExit, last });
            }

            private float BypassPins(LayoutItem origin, int side, PointF exit, float routeY, int lane)
            {
                var x = exit.X + side * lane * 5;
                var obstacles = parts.Where(item => item != origin && item.Body.Bottom >= exit.Y &&
                    item.Body.Top <= routeY).OrderBy(item => side * item.Center.X);
                foreach (var item in obstacles)
                    if (Math.Abs(item.Center.X - x) < 58)
                        x = item.Center.X + side * (58 + lane * 5);
                return Math.Max(2, x);
            }

            private static void DrawWire(Graphics g, Pen pen, PointF first, PointF second)
            {
                var mid = (first.X + second.X) / 2 + (Math.Abs(first.X - second.X) < 3 ? 12 : 0);
                g.DrawLines(pen, new[] { first, new PointF(mid, first.Y), new PointF(mid, second.Y), second });
            }
        }
    }
}
