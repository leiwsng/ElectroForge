using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal enum ForgePalette
    {
        WarmForge = 0,
        PhosphorScope = 1,
        GbPaper = 2
    }

    /// <summary>Design tokens, live palette switching, and shared vector drawing helpers for the desktop shell.</summary>
    internal static class Theme
    {
        private sealed class PaletteSnapshot
        {
            public Color AppBg, Surface, SurfaceAlt, SurfaceHover, SurfaceSunken, Border, BorderStrong;
            public Color Ink, InkSoft, Muted, Faint;
            public Color Accent, AccentSoft, Teal, TealSoft, Canvas;
        }

        public static ForgePalette CurrentPalette { get; private set; }
        public static bool IsLight { get; private set; }
        public static event Action Changed;

        // Surfaces
        public static Color AppBg { get; private set; }
        public static Color Surface { get; private set; }
        public static Color SurfaceAlt { get; private set; }
        public static Color SurfaceHover { get; private set; }
        public static Color SurfaceSunken { get; private set; }
        public static Color Border { get; private set; }
        public static Color BorderStrong { get; private set; }

        // Text
        public static Color Ink { get; private set; }
        public static Color InkSoft { get; private set; }
        public static Color Muted { get; private set; }
        public static Color Faint { get; private set; }

        // Brand
        public static Color Accent { get; private set; }
        public static Color AccentHover { get; private set; }
        public static Color AccentPressed { get; private set; }
        public static Color AccentOnPrimary { get; private set; }
        public static Color AccentSoft { get; private set; }
        public static Color AccentSoftHover { get; private set; }
        public static Color AccentBorder { get; private set; }
        public static Color Teal { get; private set; }
        public static Color TealSoft { get; private set; }

        // Chrome
        public static Color ChromeTop { get; private set; }
        public static Color ChromeBottom { get; private set; }
        public static Color ChromeText { get; private set; }
        public static Color ChromeMuted { get; private set; }
        public static Color ChromeLine { get; private set; }

        // Semantic
        public static Color Success { get; private set; }
        public static Color SuccessSoft { get; private set; }
        public static Color Warning { get; private set; }
        public static Color WarningSoft { get; private set; }
        public static Color Danger { get; private set; }
        public static Color DangerSoft { get; private set; }

        // Canvas and signals
        public static Color Canvas { get; private set; }
        public static Color CanvasDot { get; private set; }
        public static Color Symbol { get; private set; }
        public static Color Wire { get; private set; }
        public static Color WireSoft { get; private set; }
        public static Color Ground { get; private set; }
        public static Color TraceA { get; private set; }
        public static Color TraceB { get; private set; }
        public static Color ChartGrid { get; private set; }

        // Type
        public static readonly Font Body = new Font("Microsoft YaHei UI", 9.5f);
        public static readonly Font BodyBold = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        public static readonly Font Small = new Font("Microsoft YaHei UI", 8.8f);
        public static readonly Font SmallBold = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold);
        public static readonly Font Section = new Font("Microsoft YaHei UI", 8.4f, FontStyle.Bold);
        public static readonly Font Title = new Font("Segoe UI", 14.5f, FontStyle.Bold);
        public static readonly Font Mono = new Font("Consolas", 9.5f);
        public static readonly Font MonoSmall = new Font("Consolas", 8.6f);
        public static readonly Font MonoBold = new Font("Consolas", 9.5f, FontStyle.Bold);

        static Theme()
        {
            LoadTokens(LoadSavedPalette());
        }

        private static string PaletteFilePath()
        {
            return System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ElectroForge", "theme.txt");
        }

        private static ForgePalette LoadSavedPalette()
        {
            try
            {
                var path = PaletteFilePath();
                if (System.IO.File.Exists(path))
                {
                    var raw = System.IO.File.ReadAllText(path).Trim();
                    ForgePalette parsed;
                    if (Enum.TryParse(raw, true, out parsed)) return parsed;
                }
            }
            catch { }
            return ForgePalette.WarmForge;
        }

        public static void SavePalette()
        {
            try
            {
                var path = PaletteFilePath();
                var dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
                System.IO.File.WriteAllText(path, CurrentPalette.ToString());
            }
            catch { }
        }

        public static string PaletteLabel(ForgePalette palette)
        {
            switch (palette)
            {
                case ForgePalette.PhosphorScope: return "荧光示波器";
                case ForgePalette.GbPaper: return "国标纸本";
                default: return "琥珀锻造台";
            }
        }

        private static PaletteSnapshot CaptureSnapshot()
        {
            return new PaletteSnapshot
            {
                AppBg = AppBg, Surface = Surface, SurfaceAlt = SurfaceAlt,
                SurfaceHover = SurfaceHover, SurfaceSunken = SurfaceSunken,
                Border = Border, BorderStrong = BorderStrong,
                Ink = Ink, InkSoft = InkSoft, Muted = Muted, Faint = Faint,
                Accent = Accent, AccentSoft = AccentSoft, Teal = Teal, TealSoft = TealSoft,
                Canvas = Canvas
            };
        }

        private static void LoadTokens(ForgePalette palette)
        {
            CurrentPalette = palette;
            if (palette == ForgePalette.PhosphorScope)
            {
                IsLight = false;
                AppBg = Color.FromArgb(7, 10, 16);
                Surface = Color.FromArgb(13, 19, 30);
                SurfaceAlt = Color.FromArgb(19, 28, 44);
                SurfaceHover = Color.FromArgb(27, 39, 60);
                SurfaceSunken = Color.FromArgb(9, 13, 21);
                Border = Color.FromArgb(32, 47, 70);
                BorderStrong = Color.FromArgb(52, 74, 108);

                Ink = Color.FromArgb(236, 245, 252);
                InkSoft = Color.FromArgb(194, 214, 232);
                Muted = Color.FromArgb(128, 154, 180);
                Faint = Color.FromArgb(82, 104, 128);

                Accent = Color.FromArgb(16, 185, 129);
                AccentHover = Color.FromArgb(52, 211, 153);
                AccentPressed = Color.FromArgb(5, 150, 105);
                AccentOnPrimary = Color.FromArgb(4, 22, 16);
                AccentSoft = Color.FromArgb(14, 44, 42);
                AccentSoftHover = Color.FromArgb(20, 60, 56);
                AccentBorder = Color.FromArgb(34, 150, 114);
                Teal = Color.FromArgb(56, 189, 248);
                TealSoft = Color.FromArgb(14, 42, 66);

                ChromeTop = Color.FromArgb(8, 12, 19);
                ChromeBottom = Color.FromArgb(13, 19, 30);
                ChromeText = Color.FromArgb(240, 247, 255);
                ChromeMuted = Color.FromArgb(132, 156, 182);
                ChromeLine = Color.FromArgb(26, 38, 58);

                Success = Color.FromArgb(52, 211, 153);
                SuccessSoft = Color.FromArgb(14, 46, 38);
                Warning = Color.FromArgb(251, 191, 36);
                WarningSoft = Color.FromArgb(56, 42, 16);
                Danger = Color.FromArgb(248, 113, 113);
                DangerSoft = Color.FromArgb(62, 24, 34);

                Canvas = Color.FromArgb(9, 14, 22);
                CanvasDot = Color.FromArgb(30, 48, 72);
                Symbol = Color.FromArgb(236, 246, 255);
                Wire = Color.FromArgb(45, 212, 191);
                WireSoft = Color.FromArgb(24, 88, 92);
                Ground = Color.FromArgb(132, 158, 182);
                TraceA = Color.FromArgb(52, 211, 153);
                TraceB = Color.FromArgb(56, 189, 248);
                ChartGrid = Color.FromArgb(26, 42, 64);
            }
            else if (palette == ForgePalette.GbPaper)
            {
                IsLight = true;
                AppBg = Color.FromArgb(236, 233, 225);
                Surface = Color.FromArgb(248, 246, 240);
                SurfaceAlt = Color.FromArgb(240, 237, 229);
                SurfaceHover = Color.FromArgb(229, 225, 214);
                SurfaceSunken = Color.FromArgb(231, 227, 218);
                Border = Color.FromArgb(206, 201, 189);
                BorderStrong = Color.FromArgb(172, 166, 152);

                Ink = Color.FromArgb(24, 24, 27);
                InkSoft = Color.FromArgb(52, 52, 58);
                Muted = Color.FromArgb(100, 97, 90);
                Faint = Color.FromArgb(140, 136, 127);

                Accent = Color.FromArgb(217, 78, 20);
                AccentHover = Color.FromArgb(234, 88, 12);
                AccentPressed = Color.FromArgb(180, 60, 14);
                AccentOnPrimary = Color.White;
                AccentSoft = Color.FromArgb(250, 228, 214);
                AccentSoftHover = Color.FromArgb(245, 214, 194);
                AccentBorder = Color.FromArgb(224, 122, 74);
                Teal = Color.FromArgb(15, 118, 110);
                TealSoft = Color.FromArgb(216, 239, 235);

                ChromeTop = Color.FromArgb(234, 230, 220);
                ChromeBottom = Color.FromArgb(242, 239, 231);
                ChromeText = Color.FromArgb(24, 24, 27);
                ChromeMuted = Color.FromArgb(102, 98, 90);
                ChromeLine = Color.FromArgb(214, 209, 198);

                Success = Color.FromArgb(5, 135, 92);
                SuccessSoft = Color.FromArgb(214, 242, 229);
                Warning = Color.FromArgb(180, 105, 8);
                WarningSoft = Color.FromArgb(250, 236, 202);
                Danger = Color.FromArgb(204, 38, 38);
                DangerSoft = Color.FromArgb(250, 222, 222);

                Canvas = Color.FromArgb(252, 251, 247);
                CanvasDot = Color.FromArgb(204, 199, 188);
                Symbol = Color.FromArgb(24, 24, 27);
                Wire = Color.FromArgb(15, 118, 110);
                WireSoft = Color.FromArgb(148, 196, 190);
                Ground = Color.FromArgb(88, 86, 80);
                TraceA = Color.FromArgb(217, 78, 20);
                TraceB = Color.FromArgb(14, 116, 144);
                ChartGrid = Color.FromArgb(224, 220, 210);
            }
            else
            {
                // WarmForge (Default signature theme: Deep Obsidian + Molten Amber + Electric Cyan)
                IsLight = false;
                AppBg = Color.FromArgb(10, 12, 18);
                Surface = Color.FromArgb(17, 20, 30);
                SurfaceAlt = Color.FromArgb(24, 29, 43);
                SurfaceHover = Color.FromArgb(33, 40, 58);
                SurfaceSunken = Color.FromArgb(12, 15, 22);
                Border = Color.FromArgb(39, 47, 68);
                BorderStrong = Color.FromArgb(62, 74, 104);

                Ink = Color.FromArgb(244, 246, 251);
                InkSoft = Color.FromArgb(204, 212, 228);
                Muted = Color.FromArgb(142, 152, 174);
                Faint = Color.FromArgb(94, 104, 126);

                Accent = Color.FromArgb(245, 158, 11);
                AccentHover = Color.FromArgb(251, 191, 36);
                AccentPressed = Color.FromArgb(217, 119, 6);
                AccentOnPrimary = Color.FromArgb(18, 14, 8);
                AccentSoft = Color.FromArgb(52, 36, 16);
                AccentSoftHover = Color.FromArgb(68, 48, 20);
                AccentBorder = Color.FromArgb(190, 124, 20);
                Teal = Color.FromArgb(56, 189, 248);
                TealSoft = Color.FromArgb(16, 44, 68);

                ChromeTop = Color.FromArgb(11, 14, 21);
                ChromeBottom = Color.FromArgb(16, 20, 30);
                ChromeText = Color.FromArgb(246, 248, 252);
                ChromeMuted = Color.FromArgb(142, 152, 174);
                ChromeLine = Color.FromArgb(32, 39, 56);

                Success = Color.FromArgb(52, 211, 153);
                SuccessSoft = Color.FromArgb(16, 48, 40);
                Warning = Color.FromArgb(251, 191, 36);
                WarningSoft = Color.FromArgb(56, 40, 16);
                Danger = Color.FromArgb(248, 113, 113);
                DangerSoft = Color.FromArgb(64, 24, 34);

                Canvas = Color.FromArgb(12, 15, 23);
                CanvasDot = Color.FromArgb(38, 48, 70);
                Symbol = Color.FromArgb(242, 245, 252);
                Wire = Color.FromArgb(56, 189, 248);
                WireSoft = Color.FromArgb(28, 76, 108);
                Ground = Color.FromArgb(148, 158, 178);
                TraceA = Color.FromArgb(245, 158, 11);
                TraceB = Color.FromArgb(56, 189, 248);
                ChartGrid = Color.FromArgb(30, 38, 56);
            }
        }

        public static void ApplyPalette(ForgePalette next, Control root = null)
        {
            var previous = CaptureSnapshot();
            LoadTokens(next);
            if (root != null)
            {
                RethemeControlTree(root, previous);
                var form = root as Form ?? root.FindForm();
                if (form != null)
                {
                    ApplyDarkTitleBar(form);
                    foreach (var owned in form.OwnedForms)
                    {
                        RethemeControlTree(owned, previous);
                        ApplyDarkTitleBar(owned);
                    }
                }
            }
            if (Changed != null) Changed();
            if (root != null) root.Invalidate(true);
        }

        public static ForgePalette CyclePalette(Control root = null)
        {
            var next = (ForgePalette)(((int)CurrentPalette + 1) % 3);
            ApplyPalette(next, root);
            return next;
        }

        private static void RethemeControlTree(Control control, PaletteSnapshot old)
        {
            if (control == null) return;
            control.BackColor = MapBackColor(control.BackColor, old);
            control.ForeColor = MapForeColor(control.ForeColor, old);

            var grid = control as DataGridView;
            if (grid != null) StyleGrid(grid);

            ApplyDarkScrollBar(control);
            foreach (Control child in control.Controls)
                RethemeControlTree(child, old);
        }

        private static Color MapBackColor(Color c, PaletteSnapshot old)
        {
            if (c == old.AppBg) return AppBg;
            if (c == old.Surface) return Surface;
            if (c == old.SurfaceAlt) return SurfaceAlt;
            if (c == old.SurfaceHover) return SurfaceHover;
            if (c == old.SurfaceSunken) return SurfaceSunken;
            if (c == old.Canvas) return Canvas;
            if (c == old.AccentSoft) return AccentSoft;
            if (c == old.TealSoft) return TealSoft;
            if (c == old.Border) return Border;
            return c;
        }

        private static Color MapForeColor(Color c, PaletteSnapshot old)
        {
            if (c == old.Ink) return Ink;
            if (c == old.InkSoft) return InkSoft;
            if (c == old.Muted) return Muted;
            if (c == old.Faint) return Faint;
            if (c == old.Accent) return Accent;
            if (c == old.Teal) return Teal;
            return c;
        }

        public static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            if (radius <= 0 || bounds.Width <= 0 || bounds.Height <= 0) { path.AddRectangle(bounds); return path; }
            var d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            if (d <= 0) { path.AddRectangle(bounds); return path; }
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Color Blend(Color a, Color b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * t),
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        public static void FillRounded(Graphics g, Rectangle bounds, int radius, Color fill)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            using (var path = Rounded(bounds, radius))
            using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
        }

        public static void FillRoundedGradient(Graphics g, Rectangle bounds, int radius, Color top, Color bottom)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            using (var path = Rounded(bounds, radius))
            using (var brush = new LinearGradientBrush(bounds, top, bottom, LinearGradientMode.Vertical))
                g.FillPath(brush, path);
        }

        public static void DrawTopBevel(Graphics g, Rectangle bounds, int radius, int alpha = 34)
        {
            if (bounds.Width <= radius * 2 + 2 || bounds.Height <= 4) return;
            var y = bounds.Top + 1;
            var inset = Math.Max(2, radius / 2);
            using (var pen = new Pen(Color.FromArgb(alpha, 255, 255, 255), 1f))
                g.DrawLine(pen, bounds.Left + inset, y, bounds.Right - inset, y);
        }

        public static void StrokeRounded(Graphics g, Rectangle bounds, int radius, Color stroke)
        {
            if (bounds.Width <= 1 || bounds.Height <= 1) return;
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
                using (var brush = new SolidBrush(Color.FromArgb(9 + (depth - i) * 5, 12, 12, 16))) g.FillPath(brush, path);
            }
        }

        public static Size Measure(string value, Font font)
        {
            return TextRenderer.MeasureText(value ?? string.Empty, font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        public static void Label(Graphics g, string value, Font font, Rectangle bounds, Color color, TextFormatFlags flags)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            TextRenderer.DrawText(g, value ?? string.Empty, font, bounds, color,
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
                tag == SchematicEditor.GroundItem ? "ground" :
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
                    case "home":
                        g.DrawLines(pen, new[] { at(2, 7.6f), at(8, 2.2f), at(14, 7.6f) });
                        g.DrawLines(pen, new[] { at(3.8f, 6.6f), at(3.8f, 13.8f), at(12.2f, 13.8f), at(12.2f, 6.6f) });
                        break;
                    case "command":
                        g.DrawRectangle(pen, at(2.2f, 3).X, at(2.2f, 3).Y, span(11.6f, 10).Width, span(11.6f, 10).Height);
                        g.DrawLines(pen, new[] { at(4.8f, 6.2f), at(7.2f, 8.2f), at(4.8f, 10.2f) });
                        g.DrawLine(pen, at(8.6f, 10.2f), at(11.4f, 10.2f));
                        break;
                    case "palette":
                        g.DrawEllipse(pen, at(2, 2).X, at(2, 2).Y, span(12, 12).Width, span(12, 12).Height);
                        g.FillEllipse(brush, at(5.2f, 5).X, at(5.2f, 5).Y, span(2, 2).Width, span(2, 2).Height);
                        g.FillEllipse(brush, at(8.8f, 5).X, at(8.8f, 5).Y, span(2, 2).Width, span(2, 2).Height);
                        g.FillEllipse(brush, at(4.6f, 8.6f).X, at(4.6f, 8.6f).Y, span(2, 2).Width, span(2, 2).Height);
                        break;
                    case "compass":
                        g.DrawEllipse(pen, at(2, 2).X, at(2, 2).Y, span(12, 12).Width, span(12, 12).Height);
                        g.DrawLine(pen, at(8, 8), at(11.6f, 4.4f));
                        g.DrawLine(pen, at(8, 8), at(4.8f, 10.8f));
                        g.FillEllipse(brush, at(7, 7).X, at(7, 7).Y, span(2, 2).Width, span(2, 2).Height);
                        break;
                    case "ground":
                        g.DrawLine(pen, at(8, 2.5f), at(8, 8.5f));
                        g.DrawLine(pen, at(3, 8.5f), at(13, 8.5f));
                        g.DrawLine(pen, at(4.8f, 11), at(11.2f, 11));
                        g.DrawLine(pen, at(6.6f, 13.5f), at(9.4f, 13.5f));
                        break;
                    case "rotate":
                        g.DrawArc(pen, at(2.6f, 2.6f).X, at(2.6f, 2.6f).Y, span(10.8f, 10.8f).Width, span(10.8f, 10.8f).Height, 35, 275);
                        g.DrawLines(pen, new[] { at(10.4f, 2.2f), at(13.4f, 4.8f), at(10.2f, 6.2f) });
                        break;
                    case "wire":
                        g.FillEllipse(brush, at(2.2f, 10.6f).X, at(2.2f, 10.6f).Y, span(3, 3).Width, span(3, 3).Height);
                        g.FillEllipse(brush, at(10.8f, 2.4f).X, at(10.8f, 2.4f).Y, span(3, 3).Width, span(3, 3).Height);
                        g.DrawLines(pen, new[] { at(3.7f, 12.1f), at(8, 12.1f), at(8, 3.9f), at(12.3f, 3.9f) });
                        break;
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
                    case "chevron-up":
                        g.DrawLines(pen, new[] { at(4.2f, 9.8f), at(8, 6), at(11.8f, 9.8f) });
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

        public static void StyleGrid(DataGridView grid)
        {
            if (grid == null) return;
            grid.BackgroundColor = Surface;
            grid.GridColor = Border;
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
        }

        public static DataGridView Grid()
        {
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
                RowHeadersVisible = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, MultiSelect = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.CellSelect, EnableHeadersVisualStyles = false,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
                ColumnHeadersHeight = 32, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ScrollBars = ScrollBars.Vertical
            };
            grid.RowTemplate.Height = 30;
            StyleGrid(grid);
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
            menu.Opening += delegate
            {
                menu.BackColor = Surface;
                menu.ForeColor = Ink;
            };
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

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> ScrollBarHooked =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Control, object>();

        private static void ApplyDarkScrollBarNow(Control control)
        {
            if (control == null || control.IsDisposed || !control.IsHandleCreated) return;
            try { SetWindowTheme(control.Handle, IsLight ? "Explorer" : "DarkMode_Explorer", null); }
            catch { }
        }

        public static void ApplyDarkScrollBar(Control control)
        {
            if (control == null) return;
            if (control.IsHandleCreated) ApplyDarkScrollBarNow(control);
            object marker;
            if (!ScrollBarHooked.TryGetValue(control, out marker))
            {
                ScrollBarHooked.Add(control, new object());
                control.HandleCreated += delegate { ApplyDarkScrollBarNow(control); };
            }
        }

        public static void ApplyDarkScrollBarTree(Control root)
        {
            if (root == null) return;
            ApplyDarkScrollBar(root);
            foreach (Control child in root.Controls)
                ApplyDarkScrollBarTree(child);
        }

        private static Icon cachedAppIcon;
        private static bool appIconLoaded;

        public static Icon AppIcon
        {
            get
            {
                if (!appIconLoaded)
                {
                    appIconLoaded = true;
                    try
                    {
                        var stream = typeof(Theme).Assembly.GetManifestResourceStream("ElectroForge.ico");
                        if (stream != null)
                        {
                            using (stream) cachedAppIcon = new Icon(stream);
                        }
                    }
                    catch { }
                    if (cachedAppIcon == null)
                    {
                        try { cachedAppIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
                        catch { }
                    }
                }
                return cachedAppIcon;
            }
        }

        private static int ToColorRef(Color c)
        {
            return (c.B << 16) | (c.G << 8) | c.R;
        }

        public static void ApplyDarkTitleBar(Form form)
        {
            if (form == null) return;
            if (AppIcon != null) form.Icon = AppIcon;
            Action apply = delegate
            {
                if (!form.IsHandleCreated || form.IsDisposed) return;
                try
                {
                    var enabled = IsLight ? 0 : 1;
                    if (DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int)) != 0)
                        DwmSetWindowAttribute(form.Handle, 19, ref enabled, sizeof(int));
                    var corner = 2; // DWMWCP_ROUND on Windows 11
                    DwmSetWindowAttribute(form.Handle, 33, ref corner, sizeof(int));
                    var caption = ToColorRef(ChromeTop);
                    var text = ToColorRef(ChromeText);
                    var border = ToColorRef(BorderStrong);
                    DwmSetWindowAttribute(form.Handle, 35, ref caption, sizeof(int));
                    DwmSetWindowAttribute(form.Handle, 36, ref text, sizeof(int));
                    DwmSetWindowAttribute(form.Handle, 34, ref border, sizeof(int));
                }
                catch { }
            };
            if (form.IsHandleCreated) apply();
            form.HandleCreated += delegate { apply(); };
            Changed += apply;
            form.Disposed += delegate { Changed -= apply; };
        }
    }
}
