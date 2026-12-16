using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ElectroForge.Desktop
{
    /// <summary>
    /// Full-window animated startup overlay hosted directly inside Workspace.
    /// Keeps a single native top-level HWND so Windows foreground focus and Z-order
    /// can never drop behind other applications when startup finishes.
    /// </summary>
    internal sealed class StartupOverlay : Control
    {
        private readonly System.Windows.Forms.Timer animTimer = new System.Windows.Forms.Timer { Interval = 16 };
        private double targetProgress = 0.10;
        private double displayProgress = 0.04;
        private double phase;
        private string statusText = "正在启动 ElectroForge 工作台…";

        internal StartupOverlay()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Fill;
            BackColor = Theme.Canvas;
            animTimer.Tick += delegate
            {
                phase += 0.15;
                displayProgress += (targetProgress - displayProgress) * 0.22;
                if (Math.Abs(targetProgress - displayProgress) < 0.002) displayProgress = targetProgress;
                Invalidate();
            };
        }

        internal void Start()
        {
            Visible = true;
            BringToFront();
            animTimer.Start();
            Invalidate();
            Update();
        }

        internal void SetProgress(double progress, string text)
        {
            targetProgress = Math.Max(targetProgress, Math.Min(1.0, progress));
            if (!string.IsNullOrWhiteSpace(text)) statusText = text;
            Invalidate();
        }

        internal void StopAndHide()
        {
            animTimer.Stop();
            Visible = false;
            if (Parent != null) Parent.Controls.Remove(this);
            Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) animTimer.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (var bg = new SolidBrush(Theme.AppBg))
                g.FillRectangle(bg, ClientRectangle);

            var cardW = Math.Min(Math.Max(340, ClientSize.Width - 64), 480);
            var cardH = 256;
            var card = new Rectangle((ClientSize.Width - cardW) / 2, (ClientSize.Height - cardH) / 2, cardW, cardH);

            using (var cardBg = new LinearGradientBrush(card,
                Theme.Blend(Theme.SurfaceAlt, Theme.Canvas, 0.35f), Theme.Canvas, LinearGradientMode.Vertical))
            using (var path = Theme.Rounded(card, 14))
                g.FillPath(cardBg, path);

            // Subtle oscilloscope grid clipped inside card
            var clipState = g.Save();
            using (var clipPath = Theme.Rounded(card, 14))
            {
                g.SetClip(clipPath);
                using (var gridPen = new Pen(Color.FromArgb(Theme.IsLight ? 24 : 24, Theme.BorderStrong), 1f))
                {
                    for (var gx = card.X + 24; gx < card.Right; gx += 28) g.DrawLine(gridPen, gx, card.Y, gx, card.Bottom);
                    for (var gy = card.Y + 24; gy < card.Bottom; gy += 28) g.DrawLine(gridPen, card.X, gy, card.Right, gy);
                }
            }
            g.Restore(clipState);

            // Live animated oscilloscope waveform
            var waveY = card.Y + 152f;
            var amp = 16f;
            var pts = new PointF[72];
            for (var i = 0; i < pts.Length; i++)
            {
                var t = (float)i / (pts.Length - 1);
                var x = card.X + 26f + t * (card.Width - 52f);
                var env = (float)Math.Sin(t * Math.PI);
                var y = waveY - (float)(Math.Sin(t * 14.0 - phase) * 0.72 + Math.Sin(t * 28.0 - phase * 1.4) * 0.28) * amp * env;
                pts[i] = new PointF(x, y);
            }
            if (!Theme.IsLight)
            {
                using (var glow = new Pen(Color.FromArgb(46, Theme.Accent), 5.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(glow, pts);
            }
            using (var trace = new Pen(Theme.Accent, 2.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(trace, pts);

            // Brand header
            var badge = new Rectangle(card.X + 26, card.Y + 26, 42, 42);
            Theme.FillRounded(g, badge, 11, Theme.AccentSoft);
            Theme.StrokeRounded(g, badge, 11, Theme.AccentBorder);
            Theme.DrawIcon(g, "bolt", new RectangleF(badge.X + 10, badge.Y + 10, 22, 22), Theme.Accent);

            Theme.Label(g, "ElectroForge", Theme.Title, new Rectangle(badge.Right + 14, card.Y + 24, card.Width - 108, 28), Theme.Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            Theme.Label(g, "2D SPICE 电路工作台 · 3D MuJoCo 机电联合仿真沙盒", Theme.Small, new Rectangle(badge.Right + 14, card.Y + 50, card.Width - 108, 20), Theme.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            // Status text & progress bar
            var pctText = ((int)Math.Round(displayProgress * 100.0)) + "%";
            Theme.Label(g, statusText, Theme.Small, new Rectangle(card.X + 26, card.Y + 194, card.Width - 104, 20), Theme.InkSoft,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            Theme.Label(g, pctText, Theme.MonoSmall, new Rectangle(card.Right - 74, card.Y + 194, 48, 20), Theme.Accent,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            var track = new Rectangle(card.X + 26, card.Y + 220, card.Width - 52, 6);
            Theme.FillRounded(g, track, 3, Theme.SurfaceHover);
            var fillW = Math.Max(10, (int)Math.Round(track.Width * displayProgress));
            var fill = new Rectangle(track.X, track.Y, Math.Min(track.Width, fillW), track.Height);
            Theme.FillRounded(g, fill, 3, Theme.Accent);

            Theme.StrokeRounded(g, card, 14, Theme.BorderStrong);
        }
    }
}
