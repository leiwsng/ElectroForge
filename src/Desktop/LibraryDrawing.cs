using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal static class LibraryDrawing
    {
        internal static void Paint(Graphics graphics, Pen outline, ImportedSymbol symbol)
        {
            if (graphics == null || outline == null || symbol == null || symbol.Strokes == null) return;
            foreach (var stroke in symbol.Strokes)
            {
                var xy = stroke == null ? null : stroke.XY;
                if (xy == null || xy.Length < 2) continue;
                var points = Enumerable.Range(0, xy.Length / 2)
                    .Select(index => new PointF((float)xy[2 * index], (float)xy[2 * index + 1])).ToArray();
                if (stroke.Shape == "text")
                {
                    if (points.Length < 2 || points[1].Y <= 0 || string.IsNullOrEmpty(stroke.Text)) continue;
                    using (var font = new Font(FontFamily.GenericSansSerif, points[1].Y, GraphicsUnit.Pixel))
                    using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        graphics.DrawString(stroke.Text, font, outline.Brush, points[0], format);
                    continue;
                }
                using (var path = new GraphicsPath())
                using (var pen = (Pen)outline.Clone())
                {
                    if (stroke.Width > 0) pen.Width = (float)stroke.Width;
                    switch (stroke.Shape)
                    {
                        case "rectangle":
                            path.AddRectangle(RectangleF.FromLTRB(Math.Min(points[0].X, points[1].X), Math.Min(points[0].Y, points[1].Y),
                                Math.Max(points[0].X, points[1].X), Math.Max(points[0].Y, points[1].Y)));
                            break;
                        case "circle":
                            var radius = points[1].X;
                            path.AddEllipse(points[0].X - radius, points[0].Y - radius, radius * 2, radius * 2);
                            break;
                        case "bezier": path.AddBeziers(points); break;
                        case "arc": AddArc(path, points); break;
                        default: path.AddLines(points); break;
                    }
                    if (stroke.Fill == "outline") graphics.FillPath(pen.Brush, path);
                    else if (stroke.Fill == "background")
                        using (var bg = new SolidBrush(Theme.Canvas)) graphics.FillPath(bg, path);
                    graphics.DrawPath(pen, path);
                }
            }
        }

        private static void AddArc(GraphicsPath path, PointF[] points)
        {
            var a = points[0]; var b = points[1]; var c = points[2];
            var d = 2 * (a.X * (b.Y - c.Y) + b.X * (c.Y - a.Y) + c.X * (a.Y - b.Y));
            if (Math.Abs(d) < 0.0001) { path.AddLines(points); return; }
            var aa = a.X * a.X + a.Y * a.Y;
            var bb = b.X * b.X + b.Y * b.Y;
            var cc = c.X * c.X + c.Y * c.Y;
            var x = (aa * (b.Y - c.Y) + bb * (c.Y - a.Y) + cc * (a.Y - b.Y)) / d;
            var y = (aa * (c.X - b.X) + bb * (a.X - c.X) + cc * (b.X - a.X)) / d;
            var r = (float)Math.Sqrt((a.X - x) * (a.X - x) + (a.Y - y) * (a.Y - y));
            Func<PointF, double> angle = point => Math.Atan2(point.Y - y, point.X - x) * 180 / Math.PI;
            var start = angle(a);
            var sweep = (angle(c) - start + 360) % 360;
            if ((angle(b) - start + 360) % 360 > sweep) sweep -= 360;
            if (r <= 0 || sweep == 0) { path.AddLines(points); return; }
            path.AddArc(x - r, y - r, r * 2, r * 2, (float)start, (float)sweep);
        }
    }
}
