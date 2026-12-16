using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    /// <summary>
    /// Compact, interactive 5-step workflow progress bar that adapts to 2D Circuit and 3D Forge3D stages.
    /// Reflects real-time ERC, simulation, 3D wiring/sync, MuJoCo physics, and save status; clicking any step triggers that action.
    /// </summary>
    internal sealed class WorkflowGuideBar : Control
    {
        private WorkflowSummary summary = new WorkflowSummary();
        private readonly List<Rectangle> stepRects = new List<Rectangle>();
        private int hoverIndex = -1;
        private readonly ToolTip tip = Theme.Tip();

        internal event Action<string> StepClicked;

        internal WorkflowGuideBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Top;
            Height = 36;
            BackColor = Theme.SurfaceAlt;
            AccessibleName = "工程工作流引导条";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tip.Dispose();
            base.Dispose(disposing);
        }

        internal void UpdateSummary(WorkflowSummary next)
        {
            summary = next ?? new WorkflowSummary();
            Invalidate();
        }

        private int HitStep(Point p)
        {
            for (var i = 0; i < stepRects.Count; i++)
                if (stepRects[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var idx = HitStep(e.Location);
            if (idx != hoverIndex)
            {
                hoverIndex = idx;
                Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
                var text = idx >= 0 && idx < summary.Steps.Count ? summary.Steps[idx].Tooltip : summary.NextActionHint;
                tip.SetToolTip(this, text);
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverIndex != -1)
            {
                hoverIndex = -1;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            var idx = HitStep(e.Location);
            if (idx >= 0 && idx < summary.Steps.Count && StepClicked != null)
                StepClicked(summary.Steps[idx].Id);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, Width), Math.Max(2, Height)),
                Theme.Blend(Theme.SurfaceAlt, Color.White, Theme.IsLight ? 0.16f : 0.02f), Theme.SurfaceAlt, LinearGradientMode.Vertical))
                g.FillRectangle(bg, ClientRectangle);
            using (var border = new Pen(Theme.Border))
                g.DrawLine(border, 0, Height - 1, Width, Height - 1);

            stepRects.Clear();
            var steps = summary != null && summary.Steps != null ? summary.Steps : new List<WorkflowStep>();
            if (steps.Count == 0) return;

            var compact = Width < 1080;
            var x = 10;
            var pillY = 4;
            var pillH = Height - 9;

            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                var titleText = step.Title ?? "";
                var detailText = compact ? "" : (step.Detail ?? "");
                var titleW = Theme.Measure(titleText, Theme.SmallBold).Width;
                var detailW = detailText.Length > 0 ? Theme.Measure(" · " + detailText, Theme.Small).Width : 0;
                var pillW = 28 + titleW + detailW + 10;
                if (x + pillW > Width - 12 && i > 0) break;

                var rect = new Rectangle(x, pillY, pillW, pillH);
                stepRects.Add(rect);

                Color accent;
                Color fill;
                Color borderCol;
                Color textCol;
                switch (step.Status)
                {
                    case WorkflowStepStatus.Done:
                        accent = Theme.Success;
                        fill = i == hoverIndex ? Theme.SurfaceHover : Theme.Surface;
                        borderCol = i == hoverIndex ? Theme.Success : Theme.Border;
                        textCol = Theme.Ink;
                        break;
                    case WorkflowStepStatus.Active:
                        accent = Theme.Accent;
                        fill = i == hoverIndex ? Theme.AccentSoftHover : Theme.AccentSoft;
                        borderCol = Theme.AccentBorder;
                        textCol = Theme.Accent;
                        break;
                    case WorkflowStepStatus.Warning:
                        accent = Theme.Warning;
                        fill = i == hoverIndex ? Theme.SurfaceHover : Theme.Surface;
                        borderCol = Theme.Warning;
                        textCol = Theme.Ink;
                        break;
                    case WorkflowStepStatus.Error:
                        accent = Theme.Danger;
                        fill = i == hoverIndex ? Theme.SurfaceHover : Theme.Surface;
                        borderCol = Theme.Danger;
                        textCol = Theme.Danger;
                        break;
                    default:
                        accent = Theme.Faint;
                        fill = i == hoverIndex ? Theme.SurfaceHover : Theme.Surface;
                        borderCol = Theme.Border;
                        textCol = Theme.Muted;
                        break;
                }

                if (step.Status == WorkflowStepStatus.Active)
                {
                    if (!Theme.IsLight)
                    {
                        var aura = Rectangle.Inflate(rect, 1, 1);
                        Theme.StrokeRounded(g, aura, 8, Color.FromArgb(60, Theme.Accent));
                    }
                    Theme.FillRoundedGradient(g, rect, 7, Theme.Blend(fill, Color.White, 0.08f), fill);
                    Theme.DrawTopBevel(g, rect, 7, 36);
                }
                else
                {
                    Theme.FillRounded(g, rect, 7, fill);
                }
                Theme.StrokeRounded(g, rect, 7, borderCol);

                // Step number badge circle
                var badge = new Rectangle(rect.X + 5, rect.Y + (rect.Height - 18) / 2, 18, 18);
                using (var bBrush = new SolidBrush(accent)) g.FillEllipse(bBrush, badge);
                var badgeChar = step.Status == WorkflowStepStatus.Done ? "✓" : step.Number.ToString();
                Theme.Label(g, badgeChar, Theme.SmallBold, badge,
                    step.Status == WorkflowStepStatus.Pending ? Theme.Surface : Theme.AccentOnPrimary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

                var textRect = new Rectangle(badge.Right + 5, rect.Y, titleW + 2, rect.Height);
                Theme.Label(g, titleText, Theme.SmallBold, textRect, textCol,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

                if (detailW > 0)
                {
                    var detailRect = new Rectangle(textRect.Right, rect.Y, detailW + 2, rect.Height);
                    Theme.Label(g, " · " + detailText, Theme.Small, detailRect,
                        step.Status == WorkflowStepStatus.Error ? Theme.Danger : Theme.Muted,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                }

                x = rect.Right + 4;
                if (i < steps.Count - 1 && x + 12 < Width - 12)
                {
                    using (var arrowPen = new Pen(Theme.Faint, 1.4f))
                    {
                        var midY = pillY + pillH / 2f;
                        var ax = x + 3f;
                        g.DrawLines(arrowPen, new[]
                        {
                            new PointF(ax, midY - 3.5f),
                            new PointF(ax + 3.5f, midY),
                            new PointF(ax, midY + 3.5f)
                        });
                    }
                    x += 12;
                }
            }

            // Right-aligned next-step hint when space permits
            var hint = summary.NextActionHint;
            var remaining = Width - x - 14;
            if (!string.IsNullOrEmpty(hint) && remaining > 180)
            {
                Theme.Label(g, hint, Theme.Small, new Rectangle(x + 6, 0, remaining, Height - 1), Theme.Muted,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            }
        }
    }
}
