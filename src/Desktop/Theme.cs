using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    /// <summary>Design tokens and shared drawing helpers for the desktop shell.</summary>
    internal static class Theme
    {
        // Surfaces (Modern Dark Lab Workbench)
        public static readonly Color AppBg = Color.FromArgb(15, 19, 28);
        public static readonly Color Surface = Color.FromArgb(22, 27, 38);
        public static readonly Color SurfaceAlt = Color.FromArgb(28, 34, 48);
        public static readonly Color SurfaceHover = Color.FromArgb(36, 44, 62);
        public static readonly Color SurfaceSunken = Color.FromArgb(18, 22, 32);
        public static readonly Color Border = Color.FromArgb(43, 52, 70);
        public static readonly Color BorderStrong = Color.FromArgb(62, 74, 98);

        // Text
        public static readonly Color Ink = Color.FromArgb(238, 242, 249);
        public static readonly Color InkSoft = Color.FromArgb(201, 211, 228);
        public static readonly Color Muted = Color.FromArgb(146, 160, 184);
        public static readonly Color Faint = Color.FromArgb(102, 116, 140);

        // Brand
        public static readonly Color Accent = Color.FromArgb(56, 139, 253);
        public static readonly Color AccentHover = Color.FromArgb(82, 158, 255);
        public static readonly Color AccentPressed = Color.FromArgb(38, 114, 224);
        public static readonly Color AccentSoft = Color.FromArgb(27, 46, 77);
        public static readonly Color AccentSoftHover = Color.FromArgb(34, 58, 96);
        public static readonly Color AccentBorder = Color.FromArgb(66, 128, 220);
        public static readonly Color Teal = Color.FromArgb(45, 212, 191);
        public static readonly Color TealSoft = Color.FromArgb(19, 54, 56);

        // Chrome
        public static readonly Color ChromeTop = Color.FromArgb(12, 16, 24);
        public static readonly Color ChromeBottom = Color.FromArgb(17, 22, 33);
        public static readonly Color ChromeText = Color.FromArgb(241, 245, 252);
        public static readonly Color ChromeMuted = Color.FromArgb(138, 154, 180);
        public static readonly Color ChromeLine = Color.FromArgb(34, 43, 61);

        // Semantic
        public static readonly Color Success = Color.FromArgb(52, 211, 153);
        public static readonly Color SuccessSoft = Color.FromArgb(18, 52, 42);
        public static readonly Color Warning = Color.FromArgb(251, 191, 36);
        public static readonly Color Danger = Color.FromArgb(248, 113, 113);
        public static readonly Color DangerSoft = Color.FromArgb(66, 26, 32);

        // Canvas and signals
        public static readonly Color Canvas = Color.FromArgb(16, 21, 31);
        public static readonly Color CanvasDot = Color.FromArgb(44, 56, 78);
        public static readonly Color Symbol = Color.FromArgb(226, 234, 246);
        public static readonly Color Wire = Color.FromArgb(45, 212, 191);
        public static readonly Color WireSoft = Color.FromArgb(36, 98, 96);
        public static readonly Color Ground = Color.FromArgb(148, 163, 184);
        public static readonly Color TraceA = Color.FromArgb(56, 189, 248);
        public static readonly Color TraceB = Color.FromArgb(192, 132, 252);
        public static readonly Color ChartGrid = Color.FromArgb(38, 48, 66);

        // Type
        public static readonly Font Body = new Font("Microsoft YaHei UI", 9.5f);
        public static readonly Font BodyBold = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        public static readonly Font Small = new Font("Microsoft YaHei UI", 8.8f);
        public static readonly Font SmallBold = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold);
        public static readonly Font Section = new Font("Microsoft YaHei UI", 8.4f, FontStyle.Bold);
        public static readonly Font Title = new Font("Segoe UI", 15.5f, FontStyle.Bold);
        public static readonly Font Mono = new Font("Consolas", 9.5f);

        public static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            if (radius <= 0) { path.AddRectangle(bounds); return path; }
            var d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRounded(Graphics g, Rectangle bounds, int radius, Color fill)
        {
            using (var path = Rounded(bounds, radius))
            using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
        }

        public static void StrokeRounded(Graphics g, Rectangle bounds, int radius, Color stroke)
        {
            var box = new RectangleF(bounds.X + 0.5f, bounds.Y + 0.5f, bounds.Width - 1f, bounds.Height - 1f);
            using (var path = Rounded(Rectangle.Round(box), radius))
            using (var pen = new Pen(stroke)) g.DrawPath(pen, path);
        }

        public static void Shadow(Graphics g, Rectangle bounds, int radius, int depth)
        {
            for (var i = depth; i > 0; i--)
            {
                var box = new Rectangle(bounds.X - i, bounds.Y - i + 2, bounds.Width + i * 2, bounds.Height + i * 2);
                using (var path = Rounded(box, radius + i))
                using (var brush = new SolidBrush(Color.FromArgb(9 + (depth - i) * 5, 15, 23, 42))) g.FillPath(brush, path);
            }
        }

        public static Size Measure(string value, Font font)
        {
            return TextRenderer.MeasureText(value, font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        public static void Label(Graphics g, string value, Font font, Rectangle bounds, Color color, TextFormatFlags flags)
        {
            TextRenderer.DrawText(g, value, font, bounds, color,
                flags | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        public static void Chip(Graphics g, string value, Font font, Rectangle bounds, Color fill, Color line, Color ink)
        {
            FillRounded(g, bounds, bounds.Height / 2, fill);
            if (line != fill) StrokeRounded(g, bounds, bounds.Height / 2, line);
            Label(g, value, font, bounds, ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        public static void DrawKindSymbol(Graphics g, string kind, RectangleF box, Color color)
        {
            var scale = Math.Min(box.Width / 46f, box.Height / 38f);
            var state = g.Save();
            g.TranslateTransform(box.Left + box.Width / 2f, box.Top + box.Height / 2f);
            g.ScaleTransform(scale, scale);
            using (var pen = new Pen(color, 1.5f / scale))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                ConnectionDiagram.Symbol(g, pen, kind, 0, 0);
            }
            g.Restore(state);
        }

        public static void DrawNodeIcon(Graphics g, string tag, bool group, RectangleF box, Color color)
        {
            if (!string.IsNullOrEmpty(tag) && Array.IndexOf(Circuit.Kinds, tag) >= 0)
            {
                DrawKindSymbol(g, tag, box, color);
                return;
            }
            var key = tag == "diagram" ? "grid" : tag == "preview" ? "cube" : tag == "components" ? "list" :
                tag == "schematic_oscilloscope" ? "scope" :
                tag == "schematic_funcgen" ? "live" :
                tag == "schematic_bode" ? "sweep" :
                tag == "schematic_wattmeter" ? "bolt" :
                tag == "schematic_logic" ? "grid" :
                tag == "schematic_voltmeter" || tag == "schematic_ammeter" || tag == "schematic_multimeter" ? "op" :
                group ? "folder" : "dot";
            DrawIcon(g, key, box, color);
        }

        /// <summary>Draws a 16-unit vector glyph scaled into the given box.</summary>
        public static void DrawIcon(Graphics g, string key, RectangleF box, Color color)
        {
            if (string.IsNullOrEmpty(key)) return;
            var size = Math.Min(box.Width, box.Height);
            var unit = size / 16f;
            var left = box.Left + (box.Width - size) / 2f;
            var top = box.Top + (box.Height - size) / 2f;
            Func<float, float, PointF> at = (x, y) => new PointF(left + x * unit, top + y * unit);
            Func<float, float, SizeF> span = (w, h) => new SizeF(w * unit, h * unit);
            using (var pen = new Pen(color, Math.Max(1.15f, 1.4f * unit)))
            using (var brush = new SolidBrush(color))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                switch (key)
                {
                    case "new":
                        g.DrawLines(pen, new[] { at(4, 1.8f), at(9.8f, 1.8f), at(12.6f, 4.6f), at(12.6f, 14.2f), at(4, 14.2f), at(4, 1.8f) });
                        g.DrawLines(pen, new[] { at(9.8f, 1.8f), at(9.8f, 4.6f), at(12.6f, 4.6f) });
                        g.DrawLine(pen, at(6.5f, 9), at(10.5f, 9));
                        g.DrawLine(pen, at(8.5f, 7), at(8.5f, 11));
                        break;
                    case "folder":
                    case "open":
                        g.DrawLines(pen, new[] { at(1.8f, 4.2f), at(6, 4.2f), at(7.5f, 5.9f), at(14.2f, 5.9f), at(14.2f, 12.8f), at(1.8f, 12.8f), at(1.8f, 4.2f) });
                        break;
                    case "save":
                        g.DrawRectangle(pen, at(2.2f, 2.2f).X, at(2.2f, 2.2f).Y, span(11.6f, 11.6f).Width, span(11.6f, 11.6f).Height);
                        g.DrawRectangle(pen, at(5, 2.2f).X, at(5, 2.2f).Y, span(6, 3.4f).Width, span(6, 3.4f).Height);
                        g.DrawRectangle(pen, at(4.6f, 9.4f).X, at(4.6f, 9.4f).Y, span(6.8f, 4.4f).Width, span(6.8f, 4.4f).Height);
                        break;
                    case "undo":
                    case "redo":
                        Func<float, float, PointF> arrow = (x, y) => at(key == "undo" ? x : 16 - x, y);
                        g.DrawLines(pen, new[] { arrow(5.7f, 2.8f), arrow(2.4f, 6.2f), arrow(5.7f, 9.5f) });
                        g.DrawBezier(pen, arrow(2.4f, 6.2f), arrow(10.2f, 5f), arrow(14, 6.6f), arrow(13.1f, 13.2f));
                        break;
                    case "play":
                        g.FillPolygon(brush, new[] { at(4.8f, 2.9f), at(13.2f, 8), at(4.8f, 13.1f) });
                        break;
                    case "pause":
                        g.FillRectangle(brush, at(4.2f, 3.2f).X, at(4.2f, 3.2f).Y, span(2.6f, 9.6f).Width, span(2.6f, 9.6f).Height);
                        g.FillRectangle(brush, at(9.2f, 3.2f).X, at(9.2f, 3.2f).Y, span(2.6f, 9.6f).Width, span(2.6f, 9.6f).Height);
                        break;
                    case "stop":
                        g.FillRectangle(brush, at(4.2f, 4.2f).X, at(4.2f, 4.2f).Y, span(7.6f, 7.6f).Width, span(7.6f, 7.6f).Height);
                        break;
                    case "tools":
                        g.DrawLine(pen, at(2, 4.5f), at(14, 4.5f));
                        g.DrawLine(pen, at(2, 8), at(14, 8));
                        g.DrawLine(pen, at(2, 11.5f), at(14, 11.5f));
                        g.FillEllipse(brush, at(4.6f, 3.1f).X, at(4.6f, 3.1f).Y, span(2.8f, 2.8f).Width, span(2.8f, 2.8f).Height);
                        g.FillEllipse(brush, at(9.2f, 6.6f).X, at(9.2f, 6.6f).Y, span(2.8f, 2.8f).Width, span(2.8f, 2.8f).Height);
                        g.FillEllipse(brush, at(3.8f, 10.1f).X, at(3.8f, 10.1f).Y, span(2.8f, 2.8f).Width, span(2.8f, 2.8f).Height);
                        break;
                    case "ai":
                        Star(g, brush, at(6.8f, 9.2f), 5.4f * unit, 1.7f * unit);
                        Star(g, brush, at(12.2f, 4.2f), 3f * unit, 0.95f * unit);
                        break;
                    case "live":
                        g.DrawLines(pen, new[] { at(1.8f, 8.4f), at(4.4f, 8.4f), at(6.2f, 4), at(9, 12.4f), at(10.8f, 8.4f), at(14.2f, 8.4f) });
                        break;
                    case "op":
                        g.DrawEllipse(pen, at(2.4f, 2.4f).X, at(2.4f, 2.4f).Y, span(11.2f, 11.2f).Width, span(11.2f, 11.2f).Height);
                        g.FillEllipse(brush, at(6.4f, 6.4f).X, at(6.4f, 6.4f).Y, span(3.2f, 3.2f).Width, span(3.2f, 3.2f).Height);
                        break;
                    case "scope":
                        g.DrawRectangle(pen, at(1.8f, 3).X, at(1.8f, 3).Y, span(12.4f, 10).Width, span(12.4f, 10).Height);
                        g.DrawLines(pen, new[] { at(3.6f, 8.2f), at(5.6f, 8.2f), at(7, 5.4f), at(9.2f, 11), at(10.6f, 8.2f), at(12.4f, 8.2f) });
                        break;
                    case "sweep":
                        g.DrawLines(pen, new[] { at(2, 13), at(2, 10.2f), at(6, 10.2f), at(6, 7.4f), at(10, 7.4f), at(10, 4.6f), at(14, 4.6f) });
                        break;
                    case "cube":
                        g.DrawLines(pen, new[] { at(8, 1.8f), at(13.6f, 4.9f), at(13.6f, 11.1f), at(8, 14.2f), at(2.4f, 11.1f), at(2.4f, 4.9f), at(8, 1.8f) });
                        g.DrawLines(pen, new[] { at(2.4f, 4.9f), at(8, 8), at(13.6f, 4.9f) });
                        g.DrawLine(pen, at(8, 8), at(8, 14.2f));
                        break;
                    case "diagnose":
                        g.DrawEllipse(pen, at(2.2f, 2.2f).X, at(2.2f, 2.2f).Y, span(9.2f, 9.2f).Width, span(9.2f, 9.2f).Height);
                        g.DrawLine(pen, at(10.4f, 10.4f), at(14, 14));
                        g.DrawLines(pen, new[] { at(4.2f, 6.8f), at(5.4f, 6.8f), at(6.3f, 5), at(7.5f, 8.6f), at(8.3f, 6.8f), at(9.2f, 6.8f) });
                        break;
                    case "search":
                        g.DrawEllipse(pen, at(2.2f, 2.2f).X, at(2.2f, 2.2f).Y, span(9.2f, 9.2f).Width, span(9.2f, 9.2f).Height);
                        g.DrawLine(pen, at(10.4f, 10.4f), at(14, 14));
                        break;
                    case "zoom-in":
                        g.DrawEllipse(pen, at(2.2f, 2.2f).X, at(2.2f, 2.2f).Y, span(9.2f, 9.2f).Width, span(9.2f, 9.2f).Height);
                        g.DrawLine(pen, at(10.4f, 10.4f), at(14, 14));
                        g.DrawLine(pen, at(4.8f, 6.8f), at(8.8f, 6.8f));
                        g.DrawLine(pen, at(6.8f, 4.8f), at(6.8f, 8.8f));
                        break;
                    case "zoom-out":
                        g.DrawEllipse(pen, at(2.2f, 2.2f).X, at(2.2f, 2.2f).Y, span(9.2f, 9.2f).Width, span(9.2f, 9.2f).Height);
                        g.DrawLine(pen, at(10.4f, 10.4f), at(14, 14));
                        g.DrawLine(pen, at(4.8f, 6.8f), at(8.8f, 6.8f));
                        break;
                    case "fit":
                        g.DrawLines(pen, new[] { at(2, 5.6f), at(2, 2), at(5.6f, 2) });
                        g.DrawLines(pen, new[] { at(10.4f, 2), at(14, 2), at(14, 5.6f) });
                        g.DrawLines(pen, new[] { at(14, 10.4f), at(14, 14), at(10.4f, 14) });
                        g.DrawLines(pen, new[] { at(5.6f, 14), at(2, 14), at(2, 10.4f) });
                        break;
                    case "import":
                        g.DrawLine(pen, at(8, 2), at(8, 10.2f));
                        g.DrawLines(pen, new[] { at(5, 7.4f), at(8, 10.2f), at(11, 7.4f) });
                        g.DrawLines(pen, new[] { at(2.2f, 11.4f), at(2.2f, 14), at(13.8f, 14), at(13.8f, 11.4f) });
                        break;
                    case "export":
                        g.DrawLine(pen, at(8, 10.2f), at(8, 2));
                        g.DrawLines(pen, new[] { at(5, 4.8f), at(8, 2), at(11, 4.8f) });
                        g.DrawLines(pen, new[] { at(2.2f, 11.4f), at(2.2f, 14), at(13.8f, 14), at(13.8f, 11.4f) });
                        break;
                    case "plus":
                        g.DrawLine(pen, at(8, 3.2f), at(8, 12.8f));
                        g.DrawLine(pen, at(3.2f, 8), at(12.8f, 8));
                        break;
                    case "trash":
                        g.DrawLine(pen, at(2.4f, 4.6f), at(13.6f, 4.6f));
                        g.DrawLines(pen, new[] { at(6, 4.6f), at(6, 2.4f), at(10, 2.4f), at(10, 4.6f) });
                        g.DrawLines(pen, new[] { at(3.6f, 4.6f), at(4.4f, 14), at(11.6f, 14), at(12.4f, 4.6f) });
                        break;
                    case "check":
                        g.DrawLines(pen, new[] { at(3.2f, 8.6f), at(6.6f, 12), at(12.8f, 4.6f) });
                        break;
                    case "chevron-down":
                        g.DrawLines(pen, new[] { at(4.2f, 6.2f), at(8, 10), at(11.8f, 6.2f) });
                        break;
                    case "chevron-right":
                        g.DrawLines(pen, new[] { at(6.2f, 4.2f), at(10, 8), at(6.2f, 11.8f) });
                        break;
                    case "list":
                        for (var row = 0; row < 3; row++)
                        {
                            var y = 4.2f + row * 3.8f;
                            g.FillEllipse(brush, at(2.2f, y - 0.9f).X, at(2.2f, y - 0.9f).Y, span(1.8f, 1.8f).Width, span(1.8f, 1.8f).Height);
                            g.DrawLine(pen, at(5.6f, y), at(14, y));
                        }
                        break;
                    case "grid":
                        g.DrawRectangle(pen, at(2.2f, 2.2f).X, at(2.2f, 2.2f).Y, span(11.6f, 11.6f).Width, span(11.6f, 11.6f).Height);
                        g.DrawLine(pen, at(8, 2.2f), at(8, 13.8f));
                        g.DrawLine(pen, at(2.2f, 8), at(13.8f, 8));
                        break;
                    case "table":
                        g.DrawRectangle(pen, at(2, 2.6f).X, at(2, 2.6f).Y, span(12, 10.8f).Width, span(12, 10.8f).Height);
                        g.DrawLine(pen, at(2, 6.2f), at(14, 6.2f));
                        g.DrawLine(pen, at(6.6f, 6.2f), at(6.6f, 13.4f));
                        break;
                    case "settings":
                        g.DrawEllipse(pen, at(5.4f, 5.4f).X, at(5.4f, 5.4f).Y, span(5.2f, 5.2f).Width, span(5.2f, 5.2f).Height);
                        for (var tooth = 0; tooth < 8; tooth++)
                        {
                            var angle = tooth * Math.PI / 4;
                            g.DrawLine(pen, at(8 + (float)Math.Cos(angle) * 4.4f, 8 + (float)Math.Sin(angle) * 4.4f),
                                at(8 + (float)Math.Cos(angle) * 6.4f, 8 + (float)Math.Sin(angle) * 6.4f));
                        }
                        break;
                    case "bolt":
                        g.FillPolygon(brush, new[] { at(9.4f, 1.6f), at(3.6f, 9), at(7.4f, 9), at(6.4f, 14.4f), at(12.4f, 6.8f), at(8.6f, 6.8f) });
                        break;
                    case "chip":
                        g.DrawRectangle(pen, at(4.2f, 4.2f).X, at(4.2f, 4.2f).Y, span(7.6f, 7.6f).Width, span(7.6f, 7.6f).Height);
                        foreach (var offset in new[] { 6.2f, 9.8f })
                        {
                            g.DrawLine(pen, at(offset, 2), at(offset, 4.2f));
                            g.DrawLine(pen, at(offset, 11.8f), at(offset, 14));
                            g.DrawLine(pen, at(2, offset), at(4.2f, offset));
                            g.DrawLine(pen, at(11.8f, offset), at(14, offset));
                        }
                        break;
                    case "dot":
                        g.FillEllipse(brush, at(5.4f, 5.4f).X, at(5.4f, 5.4f).Y, span(5.2f, 5.2f).Width, span(5.2f, 5.2f).Height);
                        break;
                    case "info":
                        g.DrawEllipse(pen, at(2, 2).X, at(2, 2).Y, span(12, 12).Width, span(12, 12).Height);
                        g.DrawLine(pen, at(8, 7.4f), at(8, 11));
                        g.FillEllipse(brush, at(7.2f, 4.6f).X, at(7.2f, 4.6f).Y, span(1.6f, 1.6f).Width, span(1.6f, 1.6f).Height);
                        break;
                    case "warning":
                        g.DrawLines(pen, new[] { at(8, 2), at(14, 13.6f), at(2, 13.6f), at(8, 2) });
                        g.DrawLine(pen, at(8, 6.4f), at(8, 10));
                        g.FillEllipse(brush, at(7.2f, 11.2f).X, at(7.2f, 11.2f).Y, span(1.6f, 1.6f).Width, span(1.6f, 1.6f).Height);
                        break;
                    case "error":
                        g.DrawEllipse(pen, at(2, 2).X, at(2, 2).Y, span(12, 12).Width, span(12, 12).Height);
                        g.DrawLine(pen, at(5.6f, 5.6f), at(10.4f, 10.4f));
                        g.DrawLine(pen, at(10.4f, 5.6f), at(5.6f, 10.4f));
                        break;
                    case "photo":
                        g.DrawEllipse(pen, at(5.4f, 5.4f).X, at(5.4f, 5.4f).Y, span(5.2f, 5.2f).Width, span(5.2f, 5.2f).Height);
                        for (var ray = 0; ray < 8; ray++)
                        {
                            var angle = ray * Math.PI / 4;
                            g.DrawLine(pen, at(8 + (float)Math.Cos(angle) * 4.6f, 8 + (float)Math.Sin(angle) * 4.6f),
                                at(8 + (float)Math.Cos(angle) * 6.6f, 8 + (float)Math.Sin(angle) * 6.6f));
                        }
                        break;
                    case "thermo":
                        g.DrawRectangle(pen, at(6.4f, 1.8f).X, at(6.4f, 1.8f).Y, span(3.2f, 9.4f).Width, span(3.2f, 9.4f).Height);
                        g.FillEllipse(brush, at(5.4f, 9.4f).X, at(5.4f, 9.4f).Y, span(5.2f, 5.2f).Width, span(5.2f, 5.2f).Height);
                        break;
                }
            }
        }

        private static void Star(Graphics g, Brush brush, PointF center, float outer, float inner)
        {
            var points = new PointF[8];
            for (var i = 0; i < 8; i++)
            {
                var angle = -Math.PI / 2 + i * Math.PI / 4;
                var radius = i % 2 == 0 ? outer : inner;
                points[i] = new PointF(center.X + (float)Math.Cos(angle) * radius, center.Y + (float)Math.Sin(angle) * radius);
            }
            g.FillPolygon(brush, points);
        }

        public static DataGridView Grid()
        {
            var grid = new DataGridView {
                Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackgroundColor = Surface, GridColor = Border,
                RowHeadersVisible = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, MultiSelect = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.CellSelect, EnableHeadersVisualStyles = false,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
                ColumnHeadersHeight = 32, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ScrollBars = ScrollBars.Vertical
            };
            grid.RowTemplate.Height = 30;
            grid.ColumnHeadersDefaultCellStyle.BackColor = SurfaceAlt;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
            grid.ColumnHeadersDefaultCellStyle.Font = SmallBold;
            grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(9, 0, 9, 0);
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = SurfaceAlt;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Muted;
            grid.DefaultCellStyle.BackColor = Surface;
            grid.DefaultCellStyle.ForeColor = Ink;
            grid.DefaultCellStyle.SelectionBackColor = AccentSoft;
            grid.DefaultCellStyle.SelectionForeColor = Ink;
            grid.DefaultCellStyle.Padding = new Padding(9, 0, 9, 0);
            grid.AlternatingRowsDefaultCellStyle.BackColor = SurfaceAlt;
            grid.CellPainting += delegate(object sender, DataGridViewCellPaintingEventArgs e)
            {
                if (e.RowIndex != -1 || e.ColumnIndex < 0) return;
                using (var pen = new Pen(Border))
                    e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Bottom - 1, e.CellBounds.Right, e.CellBounds.Bottom - 1);
            };
            ApplyDarkScrollBar(grid);
            return grid;
        }

        public static ContextMenuStrip Menu()
        {
            var menu = new ContextMenuStrip { Font = Body, ShowImageMargin = false, BackColor = Surface, ForeColor = Ink };
            menu.Renderer = new MenuRenderer();
            return menu;
        }

        public static ToolTip Tip()
        {
            return new ToolTip { BackColor = SurfaceAlt, ForeColor = Ink, InitialDelay = 350, ReshowDelay = 120 };
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        public static void ApplyDarkScrollBar(Control control)
        {
            if (control == null) return;
            Action apply = delegate
            {
                if (!control.IsHandleCreated) return;
                try { SetWindowTheme(control.Handle, "DarkMode_Explorer", null); }
                catch { }
            };
            if (control.IsHandleCreated) apply();
            control.HandleCreated += delegate { apply(); };
        }

        public static void ApplyDarkTitleBar(Form form)
        {
            if (form == null) return;
            Action apply = delegate
            {
                if (!form.IsHandleCreated) return;
                try
                {
                    var enabled = 1;
                    if (DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int)) != 0)
                        DwmSetWindowAttribute(form.Handle, 19, ref enabled, sizeof(int));
                }
                catch { }
            };
            if (form.IsHandleCreated) apply();
            form.HandleCreated += delegate { apply(); };
        }
    }
}
