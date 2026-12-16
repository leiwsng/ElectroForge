using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    // All geometry is stored in metres. Screen Y is the inverse of MuJoCo Y.
    internal sealed class ArenaMap : Control
    {
        private readonly BlockAssembly machine;
        private readonly BlockEnvironment field;
        private double cx = .36, cy = .04, span = 1.1;
        private Point anchor;
        private double startX, startY;
        private bool moving, panning;
        internal TerrainObstacle Selected;
        internal PointF[] Current, Previous;
        internal TrajectoryPredictionReport CurrentPrediction;
        internal Action SelectionChanged, Moved;
        internal bool Snap = true;
        private double ScaleFactor { get { return Math.Max(1, ClientSize.Width) / span; } }

        internal ArenaMap(BlockAssembly draft)
        {
            machine = draft;
            field = draft.Environment;
            Dock = DockStyle.Fill;
            DoubleBuffered = ResizeRedraw = true;
            BackColor = Theme.SurfaceSunken;
            ImeMode = ImeMode.Disable;
            AccessibleName = "场地俯视图，拖动障碍，滚轮缩放，右键平移";
            TabStop = true;
        }

        private PointF ScreenPoint(double x, double y)
        {
            return new PointF((float)(Width * .5 + (x - cx) * ScaleFactor),
                (float)(Height * .5 - (y - cy) * ScaleFactor));
        }

        internal void Fit()
        {
            double x0 = -.1, x1 = .8, y0 = -.17, y1 = .25;
            Action<double, double, double, double> include = (x, y, w, h) =>
            {
                x0 = Math.Min(x0, x - w); x1 = Math.Max(x1, x + w);
                y0 = Math.Min(y0, y - h); y1 = Math.Max(y1, y + h);
            };
            foreach (var o in field.Obstacles)
            {
                var a = o.YawDegrees * Math.PI / 180;
                var c = Math.Abs(Math.Cos(a)) / 2;
                var s = Math.Abs(Math.Sin(a)) / 2;
                include(o.X, o.Y, c * o.LengthX + s * o.WidthY, s * o.LengthX + c * o.WidthY);
            }
            foreach (var b in machine.Instances)
            {
                var sz = BlockAssembly.EffectiveSize(b);
                var g = machine.GridMeters;
                include((b.X + sz[0] * .5) * g, (b.Y + sz[1] * .5) * g, sz[0] * g * .5, sz[1] * g * .5);
            }
            foreach (var path in new[] { Current, Previous })
                if (path != null) foreach (var p in path) include(p.X, p.Y, 0, 0);
            cx = (x0 + x1) / 2; cy = (y0 + y1) / 2;
            span = 1.16 * Math.Max(x1 - x0, (y1 - y0) * Width / Math.Max(1, Height));
            Invalidate();
        }

        internal void Locate(TerrainObstacle o)
        {
            if (o != null && !ClientRectangle.Contains(Point.Round(ScreenPoint(o.X, o.Y))))
            { cx = o.X; cy = o.Y; }
            Invalidate();
        }

        private bool Hit(TerrainObstacle o, Point p)
        {
            var center = ScreenPoint(o.X, o.Y);
            var dx = p.X - center.X; var dy = center.Y - p.Y;
            var a = o.YawDegrees * Math.PI / 180;
            return Math.Abs(dx * Math.Cos(a) + dy * Math.Sin(a)) <= Math.Max(4, o.LengthX * ScaleFactor / 2)
                && Math.Abs(dy * Math.Cos(a) - dx * Math.Sin(a)) <= Math.Max(4, o.WidthY * ScaleFactor / 2);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            anchor = e.Location;
            if (e.Button == MouseButtons.Left)
            {
                Selected = field.Obstacles.LastOrDefault(o => Hit(o, e.Location));
                SelectionChanged();
                if (Selected == null) return;
                moving = true;
                startX = Selected.X; startY = Selected.Y;
            }
            else
            {
                panning = true;
                startX = cx; startY = cy;
            }
            Capture = true;
        }

        private double Bound(double v)
        {
            return Math.Max(-50, Math.Min(50, Math.Round(v, Snap ? 2 : 3)));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var dx = (e.X - anchor.X) / ScaleFactor;
            var dy = (anchor.Y - e.Y) / ScaleFactor;
            if (moving && Selected != null)
            {
                var x = e.X == anchor.X ? startX : Bound(startX + dx);
                var y = e.Y == anchor.Y ? startY : Bound(startY + dy);
                if (x == Selected.X && y == Selected.Y) return;
                Selected.X = x; Selected.Y = y;
                Moved();
            }
            if (panning) { cx = startX - dx; cy = startY - dy; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e) { Capture = false; }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) moving = panning = false;
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (moving || panning) return;
            var before = 1 / ScaleFactor;
            span = Math.Max(.075, Math.Min(300, span * (e.Delta > 0 ? .8 : 1.25)));
            cx += (e.X - Width * .5) * (before - 1 / ScaleFactor);
            cy -= (e.Y - Height * .5) * (before - 1 / ScaleFactor);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var scale = ScaleFactor;
            var spacing = Math.Pow(10, Math.Ceiling(Math.Log10(22 / scale)));
            if (spacing * scale > 110) spacing /= 5;
            var origin = ScreenPoint(0, 0);
            using (var grid = new Pen(Theme.Border))
            using (var axis = new Pen(Theme.BorderStrong, 2))
            {
                var pitch = (float)(spacing * scale);
                for (var x = origin.X % pitch; x < Width; x += pitch) g.DrawLine(grid, x, 0, x, Height);
                for (var y = origin.Y % pitch; y < Height; y += pitch) g.DrawLine(grid, 0, y, Width, y);
                g.DrawLine(axis, 0, origin.Y, Width, origin.Y);
                g.DrawLine(axis, origin.X, 0, origin.X, Height);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var fill = new SolidBrush(Color.FromArgb(115, Theme.Accent)))
            using (var edge = new Pen(Theme.Accent))
            foreach (var b in machine.Instances)
            {
                var sz = BlockAssembly.EffectiveSize(b);
                var u = machine.GridMeters;
                var pos = ScreenPoint(b.X * u, (b.Y + sz[1]) * u);
                var w = (float)(sz[0] * u * scale); var h = (float)(sz[1] * u * scale);
                g.FillRectangle(fill, pos.X, pos.Y, w, h);
                g.DrawRectangle(edge, pos.X, pos.Y, w, h);
            }
            for (int i = 0; i < field.Obstacles.Count; i++)
            {
                var o = field.Obstacles[i];
                var p = ScreenPoint(o.X, o.Y);
                var state = g.Save();
                g.TranslateTransform(p.X, p.Y);
                g.RotateTransform((float)-o.YawDegrees);
                var w = Math.Max(2, (float)(o.LengthX * scale)); var h = Math.Max(2, (float)(o.WidthY * scale));
                var color = o.Kind == "ramp" ? Color.FromArgb(23, 165, 135) :
                    o.Kind == "step" ? Color.FromArgb(140, 115, 221) : Color.FromArgb(224, 144, 47);
                using (var fill = new SolidBrush(Color.FromArgb(150, color)))
                using (var edge = new Pen(o == Selected ? Theme.Ink : color, o == Selected ? 3 : 1))
                {
                    g.FillRectangle(fill, -w/2, -h/2, w, h);
                    g.DrawRectangle(edge, -w/2, -h/2, w, h);
                    if (o.Kind == "step") g.DrawLine(edge, 0, -h/2, 0, h/2);
                    if (o.Kind == "ramp" && w > 8 && h > 8)
                        g.DrawLines(edge, new[] { new PointF(-w/4, -h/3), new PointF(w/4, 0), new PointF(-w/4, h/3) });
                }
                g.Restore(state);
                TextRenderer.DrawText(g, (i + 1).ToString(), Theme.SmallBold,
                    new Rectangle((int)p.X-14,(int)p.Y-10,28,20), Theme.Ink, Theme.Surface,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            DrawPath(g, Previous, Theme.InkSoft, DashStyle.Dash);
            DrawEnvelopeAndPath(g);
            TextRenderer.DrawText(g, " 俯视   +X →   +Y ↑    每格 " + (spacing * 1000).ToString("G4") + " mm ",
                Theme.SmallBold, new Point(10, 10), Theme.Ink, Theme.Surface);
        }

        private void DrawEnvelopeAndPath(Graphics g)
        {
            var pred = CurrentPrediction;
            if (pred != null && pred.Samples != null && pred.Samples.Count >= 2)
            {
                // Draw swept oriented robot collision envelope every few frames
                var step = Math.Max(1, pred.Samples.Count / 28);
                using (var envFill = new SolidBrush(Color.FromArgb(26, Theme.Accent)))
                using (var envEdge = new Pen(Color.FromArgb(72, Theme.Accent), 1))
                using (var colFill = new SolidBrush(Color.FromArgb(48, 224, 68, 60)))
                using (var colEdge = new Pen(Color.FromArgb(160, 224, 68, 60), 1.5f))
                {
                    for (var i = 0; i < pred.Samples.Count; i += step)
                    {
                        var smp = pred.Samples[i];
                        if (smp.FootprintCornersXY == null || smp.FootprintCornersXY.Length < 4) continue;
                        var poly = smp.FootprintCornersXY.Select(c => ScreenPoint(c[0], c[1])).ToArray();
                        var hit = pred.CollisionDetected && i >= pred.FirstCollisionIndex;
                        g.FillPolygon(hit ? colFill : envFill, poly);
                        g.DrawPolygon(hit ? colEdge : envEdge, poly);
                    }
                }

                if (pred.CollisionDetected && pred.FirstCollisionIndex >= 0 && pred.FirstCollisionIndex < Current.Length)
                {
                    var safeCount = Math.Max(2, pred.FirstCollisionIndex + 1);
                    if (safeCount <= Current.Length)
                        DrawPath(g, Current.Take(safeCount).ToArray(), Theme.Accent, DashStyle.Solid);
                    if (pred.FirstCollisionIndex + 1 < Current.Length)
                        DrawPath(g, Current.Skip(pred.FirstCollisionIndex).ToArray(), Color.FromArgb(224, 92, 42), DashStyle.Dot);

                    var hitPt = ScreenPoint(pred.FirstCollisionX, pred.FirstCollisionY);
                    using (var warnPen = new Pen(Color.FromArgb(230, 56, 56), 2.5f))
                    {
                        g.DrawEllipse(warnPen, hitPt.X - 8, hitPt.Y - 8, 16, 16);
                        g.DrawLine(warnPen, hitPt.X - 6, hitPt.Y - 6, hitPt.X + 6, hitPt.Y + 6);
                        g.DrawLine(warnPen, hitPt.X + 6, hitPt.Y - 6, hitPt.X - 6, hitPt.Y + 6);
                    }
                    return;
                }
            }
            DrawPath(g, Current, Theme.Accent, DashStyle.Solid);
        }

        private void DrawPath(Graphics g, PointF[] path, Color color, DashStyle style)
        {
            if (path == null || path.Length < 2) return;
            var points = path.Select(p => ScreenPoint(p.X, p.Y)).ToArray();
            using (var pen = new Pen(color, 3) { DashStyle = style })
            using (var brush = new SolidBrush(color))
            {
                g.DrawLines(pen, points);
                var end = points[points.Length-1];
                g.FillEllipse(brush, end.X-5, end.Y-5, 10, 10);
            }
        }
    }
}
