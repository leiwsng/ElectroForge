using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    /// <summary>
    /// Polar phasor diagram renderer (有效值相量图 U∠φ, I∠φ) for steady-state AC circuits.
    /// Supports on-screen display and 2x HiDPI PNG export for course lab reports.
    /// </summary>
    internal sealed class PhasorCanvas : Control
    {
        private static readonly Color[] DarkPalette = {
            Color.FromArgb(245, 158, 11),
            Color.FromArgb(45, 212, 191),
            Color.FromArgb(56, 189, 248),
            Color.FromArgb(248, 113, 113),
            Color.FromArgb(192, 132, 252),
            Color.FromArgb(52, 211, 153)
        };

        private static readonly Color[] LightPalette = {
            Color.FromArgb(217, 78, 20),
            Color.FromArgb(15, 118, 110),
            Color.FromArgb(37, 99, 235),
            Color.FromArgb(220, 38, 38),
            Color.FromArgb(124, 58, 237),
            Color.FromArgb(5, 150, 105)
        };

        private AcPowerReport report;

        internal PhasorCanvas()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.Canvas;
            AccessibleName = "交流有效值相量图";
        }

        internal void SetReport(AcPowerReport value)
        {
            report = value;
            Invalidate();
        }

        internal void ExportPng(string path, int width = 1200, int height = 900)
        {
            using (var bitmap = new Bitmap(width, height))
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                DrawScene(g, new Rectangle(0, 0, width, height), 1.6f, true);
                bitmap.Save(path, ImageFormat.Png);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            DrawScene(e.Graphics, ClientRectangle, 1.0f, Theme.IsLight);
        }

        private void DrawScene(Graphics g, Rectangle bounds, float scale, bool printLight)
        {
            g.Clear(printLight ? Color.FromArgb(252, 251, 247) : Theme.Canvas);
            var activePalette = printLight ? LightPalette : DarkPalette;
            using (var titleFont = new Font("Microsoft YaHei UI", 9.5f * scale, FontStyle.Bold))
            using (var labelFont = new Font("Consolas", 8.4f * scale, FontStyle.Regular))
            using (var smallFont = new Font("Microsoft YaHei UI", 7.8f * scale, FontStyle.Regular))
            using (var ink = new SolidBrush(printLight ? Color.FromArgb(24, 24, 27) : Theme.Ink))
            using (var muted = new SolidBrush(printLight ? Color.FromArgb(100, 100, 105) : Theme.Muted))
            {
                var header = report == null || !report.FrequencyHz.HasValue
                    ? "交流有效值相量图（实线：电压 U∠φ，虚线：电流 I∠φ）"
                    : "交流有效值相量图 · f = " + report.FrequencyHz.Value.ToString("G5", CultureInfo.InvariantCulture) +
                      " Hz（实线：电压，虚线：电流）";
                g.DrawString(header, titleFont, ink, 12 * scale, 10 * scale);

                var top = (int)(36 * scale);
                var footer = (int)(26 * scale);
                var radius = Math.Max(20f, Math.Min(bounds.Width - 110 * scale, bounds.Height - top - footer - 50 * scale) * 0.45f);
                var cx = bounds.Left + bounds.Width * 0.5f;
                var cy = top + (bounds.Height - top - footer) * 0.5f;

                // Polar grid
                using (var gridPen = new Pen(printLight ? Color.FromArgb(224, 220, 210) : Theme.ChartGrid, 1f * scale))
                using (var axisPen = new Pen(printLight ? Color.FromArgb(164, 158, 146) : Theme.BorderStrong, 1.1f * scale))
                {
                    for (var ring = 1; ring <= 3; ring++)
                    {
                        var r = radius * ring / 3f;
                        g.DrawEllipse(gridPen, cx - r, cy - r, r * 2, r * 2);
                    }
                    for (var angle = 0; angle < 360; angle += 30)
                    {
                        var rad = angle * Math.PI / 180.0;
                        var x2 = cx + (float)(radius * Math.Cos(rad));
                        var y2 = cy - (float)(radius * Math.Sin(rad));
                        g.DrawLine(angle % 90 == 0 ? axisPen : gridPen, cx, cy, x2, y2);
                    }
                    g.DrawString("0°", smallFont, muted, cx + radius + 5 * scale, cy - 7 * scale);
                    g.DrawString("+90°", smallFont, muted, cx - 14 * scale, cy - radius - 18 * scale);
                    g.DrawString("±180°", smallFont, muted, cx - radius - 38 * scale, cy - 7 * scale);
                    g.DrawString("−90°", smallFont, muted, cx - 14 * scale, cy + radius + 4 * scale);
                }

                if (report == null || report.Branches == null || report.Branches.Count == 0)
                {
                    g.DrawString("暂无可绘制的交流相量数据", labelFont, muted, cx - 70 * scale, cy - 8 * scale);
                    return;
                }

                var voltageVectors = report.Branches.Where(b => b.VoltageRms.HasValue && b.VoltagePhaseDegrees.HasValue && b.VoltageRms.Value > 1e-9).ToList();
                var currentVectors = report.Branches.Where(b => b.CurrentRms.HasValue && b.CurrentPhaseDegrees.HasValue && b.CurrentRms.Value > 1e-12).ToList();
                var maxU = voltageVectors.Count > 0 ? voltageVectors.Max(b => b.VoltageRms.Value) : 1.0;
                var maxI = currentVectors.Count > 0 ? currentVectors.Max(b => b.CurrentRms.Value) : 1.0;

                var colorByPart = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < report.Branches.Count; i++)
                    colorByPart[report.Branches[i].Part] = activePalette[i % activePalette.Length];

                foreach (var branch in voltageVectors)
                {
                    var color = colorByPart[branch.Part];
                    var len = (float)(radius * 0.92 * (branch.VoltageRms.Value / maxU));
                    var text = "U(" + branch.Part + ") " + FormatUnit(branch.VoltageRms.Value, "V") +
                        "∠" + branch.VoltagePhaseDegrees.Value.ToString("0.0", CultureInfo.InvariantCulture) + "°";
                    DrawArrow(g, cx, cy, len, branch.VoltagePhaseDegrees.Value, color, false, scale, labelFont, text);
                }

                foreach (var branch in currentVectors)
                {
                    var color = colorByPart[branch.Part];
                    var len = (float)(radius * 0.72 * (branch.CurrentRms.Value / maxI));
                    var text = "I(" + branch.Part + ") " + FormatUnit(branch.CurrentRms.Value, "A") +
                        "∠" + branch.CurrentPhaseDegrees.Value.ToString("0.0", CultureInfo.InvariantCulture) + "°";
                    DrawArrow(g, cx, cy, len, branch.CurrentPhaseDegrees.Value, color, true, scale, labelFont, text);
                }

                g.DrawString("注：电压与电流分别按各自最大幅值归一化绘制；角度按逆时针为正（超前）。",
                    smallFont, muted, 12 * scale, bounds.Bottom - footer + 4 * scale);
            }
        }

        private static void DrawArrow(Graphics g, float cx, float cy, float length, double degrees, Color color,
            bool dashed, float scale, Font font, string label)
        {
            if (length < 4 * scale) return;
            var rad = degrees * Math.PI / 180.0;
            var dx = (float)Math.Cos(rad);
            var dy = -(float)Math.Sin(rad);
            var ex = cx + dx * length;
            var ey = cy + dy * length;
            using (var pen = new Pen(color, (dashed ? 1.8f : 2.2f) * scale))
            using (var brush = new SolidBrush(color))
            {
                if (dashed) pen.DashStyle = DashStyle.Dash;
                g.DrawLine(pen, cx, cy, ex, ey);
                var head = 8f * scale;
                var wing = 4.2f * scale;
                var px = -dy;
                var py = dx;
                var arrow = new[]
                {
                    new PointF(ex, ey),
                    new PointF(ex - dx * head + px * wing, ey - dy * head + py * wing),
                    new PointF(ex - dx * head - px * wing, ey - dy * head - py * wing)
                };
                g.FillPolygon(brush, arrow);
                var tx = ex + dx * (6f * scale) + (dx < -0.2f ? -115f * scale : 2f * scale);
                var ty = ey + dy * (6f * scale) - (dashed ? -2f * scale : 12f * scale);
                g.DrawString(label, font, brush, tx, ty);
            }
        }

        private static string FormatUnit(double value, string unit)
        {
            var abs = Math.Abs(value);
            if (abs >= 1e3) return (value / 1e3).ToString("G4", CultureInfo.InvariantCulture) + "k" + unit;
            if (abs > 0 && abs < 1e-3) return (value * 1e6).ToString("G4", CultureInfo.InvariantCulture) + "µ" + unit;
            if (abs > 0 && abs < 1) return (value * 1e3).ToString("G4", CultureInfo.InvariantCulture) + "m" + unit;
            return value.ToString("G4", CultureInfo.InvariantCulture) + unit;
        }
    }
}
