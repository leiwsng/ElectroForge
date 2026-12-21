using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed class Viewport : Panel
    {
        private readonly ConnectionDiagram diagram = new ConnectionDiagram();
        internal Viewport()
        {
            Dock = DockStyle.Fill;
            AutoScroll = true;
            BackColor = Theme.Surface;
            Controls.Add(diagram);
            Resize += delegate { FitDiagram(); };
        }

        internal Project Project
        {
            set { diagram.Project = value; FitDiagram(); diagram.Invalidate(); }
        }

        private void FitDiagram()
        {
            diagram.Size = new Size(Math.Max(ClientSize.Width - 22, diagram.DesiredWidth),
                Math.Max(ClientSize.Height - 22, diagram.DesiredHeight));
        }
    }

    internal sealed class ConnectionDiagram : Control
    {
        internal Project Project;
        private List<string> Nets()
        {
            return Project.Parts.SelectMany(part => new[] { part.Positive, part.Negative })
                .Select(Circuit.Net).Distinct().OrderBy(net => net == "0" ? 2 : 0)
                .ThenBy(net => net == "vin" ? 0 : 1).ThenBy(net => net).ToList();
        }

        internal int DesiredWidth { get { return Project == null ? 440 : Math.Max(440, 95 * Nets().Count + 48); } }
        internal int DesiredHeight { get { return Project == null ? 260 : Math.Max(260, 138 + 58 * Project.Parts.Count); } }

        internal ConnectionDiagram()
        {
            DoubleBuffered = true;
            BackColor = Theme.Surface;
            AccessibleName = "电路连接图";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var caption = new Font("Microsoft YaHei UI", 9f))
            using (var title = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold))
            using (var ink = new SolidBrush(Theme.Ink))
            using (var muted = new SolidBrush(Theme.Muted))
            using (var node = new SolidBrush(Theme.Wire))
            using (var rail = new Pen(Theme.WireSoft, 1.1f))
            using (var wire = new Pen(Theme.Symbol, 1.8f))
            {
                g.DrawString("网络与元件", title, ink, 22, 19);
                if (Project == null || Project.Parts.Count == 0)
                {
                    g.DrawString("添加一个元件开始搭建电路。", caption, muted, 24, 60);
                    return;
                }

                var nets = Nets();
                var pitch = (Width - 116f) / Math.Max(1, nets.Count - 1);
                var x = nets.Select((net, i) => new { net, x = 58f + i * pitch }).ToDictionary(item => item.net, item => item.x);
                var railEnd = 101 + 58 * Project.Parts.Count;
                foreach (var net in nets)
                {
                    g.DrawLine(rail, x[net], 76, x[net], railEnd);
                    var label = net == "0" ? "地 (0)" : net;
                    g.DrawString(label, caption, node, x[net] - g.MeasureString(label, caption).Width / 2, 54);
                }

                for (var i = 0; i < Project.Parts.Count; i++)
                {
                    var part = Project.Parts[i];
                    float a = x[Circuit.Net(part.Positive)], b = x[Circuit.Net(part.Negative)];
                    float y = 110 + 58 * i, mid = (a + b) / 2;
                    g.DrawLine(wire, a, y, b, y);
                    g.FillEllipse(node, a - 4, y - 4, 8, 8);
                    g.FillEllipse(node, b - 4, y - 4, 8, 8);
                    using (var bg = new SolidBrush(Theme.Surface)) g.FillRectangle(bg, mid - 22, y - 14, 44, 28);
                    Symbol(g, wire, part.Kind, mid, y);
                    var text = part.Designator + "  " + part.Value.ToString("G5", CultureInfo.InvariantCulture) + " " + Circuit.Unit(part.Kind);
                    g.DrawString(text, caption, ink, mid - g.MeasureString(text, caption).Width / 2, y + 15);
                    if (Circuit.Prefix(part.Kind) == "V")
                    {
                        g.DrawString("+", caption, muted, a + (a < b ? 7 : -17), y - 19);
                        g.DrawString("−", caption, muted, b + (b < a ? 7 : -17), y - 19);
                    }
                }
                g.DrawString("圆点表示端子连接，纵线表示同一电气网络。", caption, muted, 23, railEnd + 13);
            }
        }

        internal static void Symbol(Graphics g, Pen pen, string kind, float x, float y, bool closed = false)
        {
            if (kind == Circuit.Battery)
            {
                g.DrawLine(pen, x - 22, y, x - 5, y);
                g.DrawLine(pen, x - 5, y - 14, x - 5, y + 14);
                g.DrawLine(pen, x + 5, y - 8, x + 5, y + 8);
                g.DrawLine(pen, x + 5, y, x + 22, y);
            }
            else if (kind == Circuit.CurrentSource)
            {
                g.DrawEllipse(pen, x - 13, y - 13, 26, 26);
                g.DrawLine(pen, x - 22, y, x - 13, y);
                g.DrawLine(pen, x + 13, y, x + 22, y);
                g.DrawLine(pen, x - 7, y, x + 7, y);
                g.DrawLines(pen, new[] { new PointF(x + 2, y - 4), new PointF(x + 7, y), new PointF(x + 2, y + 4) });
            }
            else if (kind == Circuit.PhotoSwitch || kind == Circuit.ThermalSwitch || kind == Circuit.ManualSwitch)
            {
                g.DrawLine(pen, x - 22, y, x - 9, y);
                g.DrawLine(pen, x + 9, y, x + 22, y);
                g.DrawEllipse(pen, x - 10, y - 2, 4, 4);
                g.DrawEllipse(pen, x + 6, y - 2, 4, 4);
                g.DrawLine(pen, x - 6, y, x + 6, closed ? y : y - 13);
                if (kind == Circuit.ThermalSwitch)
                    g.DrawLines(pen, new[] { new PointF(x - 5, y + 12), new PointF(x - 1, y + 12),
                        new PointF(x + 3, y + 6), new PointF(x + 7, y + 6) });
                if (kind == Circuit.PhotoSwitch)
                {
                    Arrow(g, pen, x - 8, y - 19, x - 4, y - 11);
                    Arrow(g, pen, x - 1, y - 21, x + 3, y - 13);
                }
            }
            else if (kind == Circuit.Resistor || kind == Circuit.NtcThermistor || kind == Circuit.PlatinumRtd)
            {
                g.DrawRectangle(pen, x - 18, y - 6.5f, 36, 13);
                g.DrawLine(pen, x - 22, y, x - 18, y);
                g.DrawLine(pen, x + 18, y, x + 22, y);
                if (kind != Circuit.Resistor)
                    g.DrawLines(pen, new[] { new PointF(x - 14, y + 12), new PointF(x - 7, y + 12),
                        new PointF(x + 9, y - 12) });
            }
            else if (Circuit.IsCapacitor(kind))
            {
                g.DrawLine(pen, x - 4, y - 13, x - 4, y + 13);
                g.DrawLine(pen, x + 4, y - 13, x + 4, y + 13);
                g.DrawLine(pen, x - 22, y, x - 4, y);
                g.DrawLine(pen, x + 4, y, x + 22, y);
                if (kind == Circuit.PolarizedCapacitor)
                {
                    g.DrawLine(pen, x - 16, y - 10, x - 10, y - 10);
                    g.DrawLine(pen, x - 13, y - 13, x - 13, y - 7);
                }
            }
            else if (kind == Circuit.Inductor)
            {
                g.DrawLine(pen, x - 22, y, x - 18, y);
                g.DrawLine(pen, x + 18, y, x + 22, y);
                for (int i = 0; i < 4; i++) g.DrawArc(pen, x - 18 + 9 * i, y - 5.5f, 9, 11, 180, 180);
            }
            else if (kind == Circuit.LogicInverter)
            {
                g.DrawLine(pen, x - 22, y, x - 13, y);
                g.DrawLines(pen, new[] { new PointF(x - 13, y - 11), new PointF(x + 8, y),
                    new PointF(x - 13, y + 11), new PointF(x - 13, y - 11) });
                g.DrawEllipse(pen, x + 8, y - 3, 6, 6);
                g.DrawLine(pen, x + 14, y, x + 22, y);
            }
            else if (Circuit.IsDiode(kind))
            {
                g.DrawLines(pen, new[] { new PointF(x - 9, y - 9), new PointF(x + 7, y), new PointF(x - 9, y + 9), new PointF(x - 9, y - 9) });
                g.DrawLine(pen, x + 7, y - 9, x + 7, y + 9);
                g.DrawLine(pen, x - 22, y, x - 9, y);
                g.DrawLine(pen, x + 7, y, x + 22, y);
                if (kind == Circuit.Led)
                {
                    Arrow(g, pen, x - 4, y - 12, x + 2, y - 19);
                    Arrow(g, pen, x + 4, y - 12, x + 10, y - 19);
                }
                else if (kind == Circuit.ZenerDiode)
                {
                    g.DrawLine(pen, x + 7, y - 9, x + 3, y - 12);
                    g.DrawLine(pen, x + 7, y + 9, x + 11, y + 12);
                }
                else if (kind == Circuit.SchottkyDiode)
                {
                    g.DrawLines(pen, new[] { new PointF(x + 4, y - 6), new PointF(x + 4, y - 9), new PointF(x + 7, y - 9) });
                    g.DrawLines(pen, new[] { new PointF(x + 10, y + 6), new PointF(x + 10, y + 9), new PointF(x + 7, y + 9) });
                }
            }
            else
            {
                g.DrawEllipse(pen, x - 14, y - 14, 28, 28);
                g.DrawLine(pen, x - 22, y, x - 14, y);
                g.DrawLine(pen, x + 14, y, x + 22, y);
                if (kind == Circuit.Pulse)
                    g.DrawLines(pen, new[] { new PointF(x - 8, y + 4), new PointF(x - 4, y + 4), new PointF(x - 4, y - 4),
                        new PointF(x + 4, y - 4), new PointF(x + 4, y + 4), new PointF(x + 8, y + 4) });
                else if (kind == Circuit.Voltage)
                {
                    g.DrawLine(pen, x - 9, y, x - 3, y);
                    g.DrawLine(pen, x - 6, y - 3, x - 6, y + 3);
                    g.DrawLine(pen, x + 3, y, x + 9, y);
                }
                else if (kind == Circuit.Sine)
                    g.DrawBezier(pen, x - 8, y, x - 3.5f, y - 10, x + 3.5f, y + 10, x + 8, y);
                else if (MotorModel.IsMotor(kind))
                    g.DrawLines(pen, new[] { new PointF(x - 6, y + 5), new PointF(x - 6, y - 5), new PointF(x, y + 1),
                        new PointF(x + 6, y - 5), new PointF(x + 6, y + 5) });
                else
                {
                    g.DrawLine(pen, x - 9, y, x - 3, y);
                    g.DrawLine(pen, x - 6, y - 3, x - 6, y + 3);
                    g.DrawLine(pen, x + 3, y, x + 9, y);
                }
            }
        }

        private static void Arrow(Graphics g, Pen pen, float x1, float y1, float x2, float y2)
        {
            using (var arrow = (Pen)pen.Clone())
            using (var head = new AdjustableArrowCap(3, 4))
            {
                arrow.CustomEndCap = head;
                g.DrawLine(arrow, x1, y1, x2, y2);
            }
        }
    }

    internal sealed class Results : UserControl
    {
        private readonly Label status = new Label { Text = "仿真结果", AutoSize = true, Margin = new Padding(2, 8, 12, 0),
            Font = Theme.BodyBold, ForeColor = Theme.Ink };
        private readonly UiPicker signals = Workspace.Picker();
        private readonly UiPicker comparison = Workspace.Picker();
        private readonly DataGridView table = Workspace.MakeGrid();
        private readonly Waveform chart = new Waveform();
        private readonly Waveform phaseChart = new Waveform { AccessibleName = "交流相位图" };
        private readonly TableLayoutPanel graphs = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        private readonly UiChip solver = new UiChip { Icon = "bolt", Fill = Theme.AccentSoft, Line = Theme.AccentSoft, Ink = Theme.Accent };
        private readonly UiChip warnings = new UiChip { Icon = "warning", Fill = Theme.DangerSoft, Line = Theme.DangerSoft,
            Ink = Theme.Danger, Cursor = Cursors.Hand, Margin = new Padding(0, 3, 0, 0) };
        private readonly Panel empty = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
        private readonly UiBusyOverlay busyOverlay = new UiBusyOverlay { Visible = false };
        private readonly UiButton csv;
        private readonly UiButton png;
        private readonly UiButton notes;
        private Project project;
        private Simulation result;
        private List<Signal> displayedSignals = new List<Signal>();
        private int selectedProbe = -1;
        private bool renderPending;
        private bool renderQueued;
        private Dictionary<string, Tuple<string, string>> netAliases = new Dictionary<string, Tuple<string, string>>(StringComparer.OrdinalIgnoreCase);
        internal event Action<string> NetworkLocateRequested;

        internal Results()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Surface;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(14, 10, 14, 10) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);
            var toolbar = Workspace.Toolbar();
            toolbar.WrapContents = true;
            toolbar.AutoSize = true;
            toolbar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            toolbar.Padding = new Padding(0, 0, 0, 6);
            csv = Workspace.Button("导出 CSV", "export", delegate { Export(); });
            png = Workspace.Button("导出波形 PNG", "export", delegate { ExportImage(); });
            notes = Workspace.Button("模型与求解说明", "info", delegate { ShowNotes(); });
            signals.AccessibleName = "主曲线";
            comparison.AccessibleName = "对照曲线（同单位）";
            comparison.Width = 158;
            solver.Margin = new Padding(0, 3, 6, 0);
            warnings.Click += delegate { ShowNotes(); };
            toolbar.Controls.AddRange(new Control[] { status, signals, comparison, csv, png, notes, solver, warnings });
            root.Controls.Add(toolbar, 0, 0);

            table.ReadOnly = true;
            table.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            table.AccessibleName = "直流仿真结果";
            table.Columns.Add("signal", "信号");
            table.Columns.Add("value", "仿真数值");
            table.Columns.Add("unit", "单位");
            table.Columns.Add("reading", "工程读数");
            table.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs args)
            {
                if (args.RowIndex < 0 || args.RowIndex >= table.Rows.Count) return;
                var rawName = table.Rows[args.RowIndex].Tag as string;
                if (string.IsNullOrEmpty(rawName) || NetworkLocateRequested == null) return;
                if (rawName.StartsWith("v(", StringComparison.OrdinalIgnoreCase) && rawName.EndsWith(")"))
                {
                    var net = rawName.Substring(2, rawName.Length - 3).Trim();
                    if (!string.IsNullOrEmpty(net)) NetworkLocateRequested(net);
                }
            };
            var fill = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            graphs.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            graphs.RowStyles.Add(new RowStyle(SizeType.Percent, 0));
            graphs.Controls.Add(chart, 0, 0);
            graphs.Controls.Add(phaseChart, 0, 1);
            fill.Controls.Add(graphs);
            fill.Controls.Add(table);
            fill.Controls.Add(empty);
            fill.Controls.Add(busyOverlay);
            busyOverlay.BringToFront();
            empty.Paint += delegate(object sender, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var cardW = Math.Min(360, Math.Max(220, empty.Width - 48));
                var cardH = 152;
                var cardX = Math.Max(12, (empty.Width - cardW) / 2);
                var cardY = Math.Max(16, (empty.Height - cardH) / 2);
                var card = new Rectangle(cardX, cardY, cardW, cardH);
                Theme.FillRoundedGradient(g, card, 12, Theme.Blend(Theme.SurfaceAlt, Color.White, Theme.IsLight ? 0.35f : 0.04f), Theme.SurfaceAlt);
                Theme.StrokeRounded(g, card, 12, Theme.Border);
                Theme.DrawTopBevel(g, card, 12, Theme.IsLight ? 70 : 24);
                var badge = new Rectangle(card.X + (card.Width - 48) / 2, card.Y + 22, 48, 48);
                Theme.FillRounded(g, badge, 14, Theme.AccentSoft);
                Theme.StrokeRounded(g, badge, 14, Theme.AccentBorder);
                Theme.DrawIcon(g, "scope", new RectangleF(badge.X + 10, badge.Y + 10, 28, 28), Theme.Accent);
                Theme.Label(g, "还没有仿真结果", Theme.BodyBold, new Rectangle(card.X + 16, badge.Bottom + 12, card.Width - 32, 22), Theme.Ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine);
                Theme.Label(g, "按 F5 运行仿真，或打开「实时」在停止编辑后自动重算", Theme.Small,
                    new Rectangle(card.X + 16, badge.Bottom + 36, card.Width - 32, 20), Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine);
            };
            root.Controls.Add(fill, 0, 1);
            signals.SelectedIndexChanged += delegate
            {
                if (result == null || signals.SelectedIndex < 0 || signals.SelectedIndex >= displayedSignals.Count) return;
                var trace = displayedSignals[signals.SelectedIndex];
                comparison.Items.Clear();
                comparison.Items.Add("添加同单位曲线");
                comparison.Items.AddRange(displayedSignals.Where(other => other != trace && other.Unit == trace.Unit)
                    .Select(other => (object)other.Name).ToArray());
                comparison.SelectedIndex = 0;
            };
            comparison.SelectedIndexChanged += delegate
            {
                if (result == null || signals.SelectedIndex < 0 || signals.SelectedIndex >= displayedSignals.Count ||
                    comparison.SelectedIndex < 0) return;
                var extra = comparison.SelectedIndex == 0 ? null : displayedSignals.Find(item => item.Name == (string)comparison.SelectedItem);
                var chosen = displayedSignals[signals.SelectedIndex];
                if (result.Analysis == "ac")
                {
                    chart.Compact = phaseChart.Compact = true;
                    chart.SetAxis("频率 (Hz)", result.AcSpacing != "lin");
                    phaseChart.SetAxis("频率 (Hz)", result.AcSpacing != "lin");
                    chart.SetSignal(result.FrequencyHz, AcTrace(chosen, false), AcTrace(extra, false));
                    phaseChart.SetSignal(result.FrequencyHz, AcTrace(chosen, true), AcTrace(extra, true));
                }
                else
                {
                    chart.Compact = false;
                    if (result.Analysis == "dc") chart.SetAxis("源电压 (V)");
                    else chart.SetTimeAxis();
                    chart.SetSignal(result.Analysis == "dc" ? result.SweepVolts : result.Time, chosen, extra);
                }
            };
            ShowResult(null);
        }

        internal void MarkFrozen()
        {
            if (result == null) return;
            frozen = true;
            RequestRender();
        }

        private bool frozen;
        private bool busy;
        internal bool IsBusy { get { return busy; } }

        internal void SetBusy(bool value, string message = null)
        {
            busy = value;
            if (value)
            {
                busyOverlay.Start(string.IsNullOrWhiteSpace(message) ? "正在求解电路…" : message, "正在调用求解器并生成波形数据");
                busyOverlay.BringToFront();
            }
            else
            {
                busyOverlay.Stop();
            }
            if (IsHandleCreated && !Disposing && !IsDisposed)
            {
                png.Enabled = csv.Enabled = !frozen && !busy && result != null;
                if (busy)
                {
                    status.ForeColor = Theme.Accent;
                    status.Text = string.IsNullOrWhiteSpace(message) ? "正在求解…" : message;
                }
                else
                {
                    RequestRender();
                }
            }
        }

        internal void ShowResult(Simulation value, Project sourceProject = null)
        {
            frozen = false;
            project = value == null ? null : sourceProject;
            result = value;
            displayedSignals = value == null ? new List<Signal>() : value.Signals.ToList();
            selectedProbe = -1;
            RequestRender();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            QueueRender();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RequestRender();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            renderQueued = false;
            base.OnHandleDestroyed(e);
        }

        private void RequestRender()
        {
            renderPending = true;
            QueueRender();
        }

        private void QueueRender()
        {
            if (!renderPending || renderQueued || !Visible || !IsHandleCreated || Disposing || IsDisposed) return;
            // TabControl can raise VisibleChanged while propagating visibility to its children.
            // Finish that native transition before changing child handles or the grid selection.
            renderQueued = true;
            BeginInvoke((MethodInvoker)delegate
            {
                renderQueued = false;
                if (renderPending && Visible && IsHandleCreated && !Disposing && !IsDisposed) RenderResult();
            });
        }

        private void RenderResult()
        {
            renderPending = false;
            var value = result;
            table.Rows.Clear();
            signals.Items.Clear();
            comparison.Items.Clear();
            var ac = value != null && value.Analysis == "ac";
            var plotted = value != null && (value.Analysis == "tran" || value.Analysis == "dc" || ac);
            var hasWarnings = value != null && value.Warnings != null && value.Warnings.Count > 0;
            if (value != null) solver.Text = "求解器 · " + value.Solver + " · " + value.ElapsedMilliseconds + " ms";
            if (hasWarnings) warnings.Text = value.Warnings.Count + " 条求解提示";
            comparison.Visible = plotted;
            signals.Visible = plotted;
            graphs.Visible = plotted;
            phaseChart.Visible = ac;
            graphs.RowStyles[0].Height = ac ? 50 : 100;
            graphs.RowStyles[1].Height = ac ? 50 : 0;
            table.Visible = value != null && !plotted;
            empty.Visible = value == null;
            png.Visible = plotted;
            png.Enabled = csv.Enabled = !frozen && !busy;
            csv.Visible = notes.Visible = value != null;
            solver.Visible = value != null;
            warnings.Visible = hasWarnings;
            status.Text = busy ? "正在求解…" : value == null ? "仿真结果" : value.Analysis == "tran" ? "瞬态波形" :
                value.Analysis == "dc" ? "直流扫描" : ac ? "交流扫频 · 波特图" : "直流工作点";
            status.ForeColor = busy ? Theme.Accent : frozen ? Theme.Danger : Theme.Ink;
            if (!busy && frozen) status.Text = "已冻结 · 电路已改动，请重新求解";
            status.AccessibleDescription = value == null || value.Warnings == null ? "" : string.Join("；", value.Warnings);
            if (value == null) return;
            netAliases = Circuit.BuildReadableNetAliases(project);
            if (plotted)
            {
                signals.Items.AddRange(displayedSignals.Select(signal => FormatSignalLabel(signal.Name) + " (" + signal.Unit + ")").ToArray());
                if (signals.Items.Count > 0)
                {
                    var output = value.Analysis == "tran" ? displayedSignals.FindIndex(s => s.Unit == "m") : -1;
                    if (output < 0 && value.Analysis == "tran") output = displayedSignals.FindIndex(s => s.Unit == "rpm");
                    if (output < 0) output = displayedSignals.FindIndex(s => string.Equals(s.Name, "v(out)", StringComparison.OrdinalIgnoreCase));
                    signals.SelectedIndex = selectedProbe >= 0 ? selectedProbe : Math.Max(0, output);
                }
            }
            else
            {
                foreach (var item in displayedSignals) AddSignalRow(item);
                var preferred = selectedProbe >= 0 ? selectedProbe : displayedSignals.FindIndex(s =>
                    string.Equals(s.Name, "v(out)", StringComparison.OrdinalIgnoreCase));
                if (preferred >= 0) table.CurrentCell = table.Rows[preferred].Cells[0];
            }
        }

        private static Signal AcTrace(Signal signal, bool phase)
        {
            if (signal == null || signal.Real == null || signal.Imaginary == null) return null;
            return new Signal { Name = signal.Name, Unit = phase ? "°" : "dB" + signal.Unit,
                Values = phase ? signal.Real.Zip(signal.Imaginary, (real, imaginary) => Math.Atan2(imaginary, real) * 180 / Math.PI).ToList()
                    : signal.Values.Select(value => 20 * Math.Log10(Math.Max(value, 1e-30))).ToList() };
        }

        private string FormatSignalLabel(string rawName)
        {
            if (string.IsNullOrEmpty(rawName)) return rawName;
            if (rawName.StartsWith("v(", StringComparison.OrdinalIgnoreCase) && rawName.EndsWith(")"))
            {
                var net = rawName.Substring(2, rawName.Length - 3).Trim();
                Tuple<string, string> alias;
                if (netAliases != null && netAliases.TryGetValue(net, out alias))
                    return "v(" + alias.Item1 + ") [" + alias.Item2 + "]";
            }
            return rawName;
        }

        private void AddSignalRow(Signal item)
        {
            double value = item.Values[0], magnitude = Math.Abs(value);
            var scale = magnitude >= 1e3 ? 1e3 : magnitude >= 1 || magnitude == 0 ? 1 :
                magnitude >= 1e-3 ? 1e-3 : magnitude >= 1e-6 ? 1e-6 : magnitude >= 1e-9 ? 1e-9 : 1;
            if (item.Unit != "A" && item.Unit != "V" && item.Unit != "W") scale = 1;
            var prefix = scale == 1e3 ? "k" : scale == 1e-3 ? "m" : scale == 1e-6 ? "µ" : scale == 1e-9 ? "n" : "";
            var rowIdx = table.Rows.Add(FormatSignalLabel(item.Name), value.ToString("G8", CultureInfo.InvariantCulture), item.Unit,
                (value / scale).ToString("G6", CultureInfo.InvariantCulture) + " " + prefix + item.Unit);
            var row = table.Rows[rowIdx];
            row.Tag = item.Name;
            if (FormatSignalLabel(item.Name) != item.Name)
                row.Cells[0].ToolTipText = "原始网络名：" + item.Name + "（双击在原理图中高亮定位）";
        }

        private void ShowNotes()
        {
            if (result == null) return;
            var lines = new[] { "求解器 · " + result.Solver }.Concat(result.ModelNotes ?? new List<string>())
                .Concat(result.Warnings ?? new List<string>());
            MessageBox.Show(this, string.Join(Environment.NewLine, lines), "模型与求解说明");
        }

        internal bool CanExportSignals { get { return !frozen && result != null && displayedSignals.Count > 0; } }

        internal void Export()
        {
            if (CanExportSignals)
                ExportCsv(this, result, displayedSignals.ToList(), "electroforge.csv",
                    new MeasurementExportMetadata { Project = project, SourceLabel = "主仿真结果窗口" });
        }

        internal bool CanExportWaveform { get { return CanExportSignals && result.Analysis != "op"; } }

        internal void ExportImage()
        {
            if (!CanExportWaveform) return;
            var defaultName = result != null && result.Analysis == "ac" ? "electroforge-bode.png" : "electroforge-waveform.png";
            using (var save = new SaveFileDialog { Filter = "PNG 图片 (*.png)|*.png", FileName = defaultName })
                if (save.ShowDialog(this) == DialogResult.OK)
                    ExportImageTo(save.FileName);
        }

        internal void ExportImageTo(string path, int width = 1400, int height = 760)
        {
            if (!CanExportWaveform) return;
            if (renderPending) RenderResult();
            if (result != null && result.Analysis == "ac" && phaseChart.HasTrace)
            {
                var panelHeight = Math.Max(420, height > 760 ? height / 2 : 480);
                var magUnit = chart.PrimaryUnit;
                var phaseUnit = phaseChart.PrimaryUnit;
                var magBadge = string.IsNullOrEmpty(magUnit) ? "幅值响应" : "幅值响应 (" + magUnit + ")";
                var phaseBadge = string.IsNullOrEmpty(phaseUnit) ? "相位响应" : "相位响应 (" + phaseUnit + ")";
                Waveform.ExportStackedPng(chart, phaseChart, path, width, panelHeight, panelHeight, magBadge, phaseBadge);
            }
            else
            {
                chart.ExportPng(path, width, height);
            }
        }

        internal static void ExportCsv(IWin32Window owner, Simulation result, List<Signal> signals, string name,
            MeasurementExportMetadata metadata = null)
        {
            using (var dialog = new SaveFileDialog { Filter = "CSV 文件 (*.csv)|*.csv", DefaultExt = "csv", FileName = name })
            {
                if (dialog.ShowDialog(owner) != DialogResult.OK) return;
                try
                {
                    MeasurementExport.WriteCsvWithNotes(dialog.FileName, result, signals, metadata);
                }
                catch (Exception error) { MessageBox.Show(owner, error.Message, "CSV 导出失败"); }
            }
        }

        internal bool HasResult { get { return result != null; } }

        internal string ShowProbe(Func<Simulation, Signal> measure)
        {
            if (result == null || frozen) return null;
            var signal = measure(result);
            if (signal == null || signal.Values.Count == 0) return null;
            var index = displayedSignals.FindIndex(item => string.Equals(item.Name, signal.Name, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                index = displayedSignals.Count;
                displayedSignals.Add(signal);
            }
            selectedProbe = index;
            RequestRender();
            if (result.Analysis == "op")
                return signal.Name + " = " + signal.Values[0].ToString("G6", CultureInfo.InvariantCulture) + " " + signal.Unit;
            return "已选中曲线 " + signal.Name + " (" + signal.Unit + ")";
        }
    }

    internal sealed class Waveform : Control
    {
        private List<double> time;
        private Signal signal, comparison;
        private float? cursor;
        private double? pinnedTime, pinnedTime2;
        private double? primaryScale, secondaryScale;
        private double? scopeSpanSeconds;
        private double scopeOffsetSeconds;
        private bool scopeMode;
        private bool logAxis;
        internal bool Compact { get; set; }
        private string xLabel = "时间 (ms)";
        private double scale = 1000;
        internal event Action<double> CursorSelected;
        internal Waveform() { Dock = DockStyle.Fill; DoubleBuffered = true; BackColor = Theme.Surface; AccessibleName = "仿真波形图"; }
        internal void SetSignal(List<double> times, Signal value, Signal extra = null)
        {
            time = times;
            signal = value;
            comparison = extra;
            cursor = null;
            Invalidate();
        }
        internal void SetScope(List<double> times, Signal a, Signal b, double? aScale, double? bScale, double? spanSeconds, double offsetSeconds = 0)
        {
            scopeMode = true;
            SetTimeAxis();
            primaryScale = aScale;
            secondaryScale = bScale;
            scopeSpanSeconds = spanSeconds;
            scopeOffsetSeconds = Math.Max(0, offsetSeconds);
            pinnedTime = null;
            SetSignal(times, a, b);
        }
        internal void SetScopeCursors(double? first, double? second)
        {
            pinnedTime = first;
            pinnedTime2 = second;
            Invalidate();
        }
        internal void SetTimeAxis() { xLabel = "时间 (ms)"; scale = 1000; logAxis = false; Invalidate(); }
        internal void SetAxis(string label, bool logarithmic = false) { xLabel = label; scale = 1; logAxis = logarithmic; Invalidate(); }

        internal double ScopeStart()
        {
            if (time == null || time.Count == 0) return 0;
            if (!scopeSpanSeconds.HasValue) return time[0];
            var totalStart = time[0];
            var totalEnd = time[time.Count - 1];
            var maxStart = Math.Max(totalStart, totalEnd - scopeSpanSeconds.Value);
            return Math.Max(totalStart, Math.Min(maxStart, totalStart + scopeOffsetSeconds));
        }

        internal double ScopeEnd()
        {
            if (time == null || time.Count == 0) return 0;
            return scopeSpanSeconds.HasValue ? ScopeStart() + scopeSpanSeconds.Value : time[time.Count - 1];
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); cursor = e.X; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); cursor = null; Invalidate(); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (!scopeMode || e.Button != MouseButtons.Left || CursorSelected == null || time == null || time.Count < 2) return;
            using (var graphics = CreateGraphics())
            {
                var area = ScopePlotArea(MeasureScopeAxis(graphics));
                if (area.Contains(e.Location))
                {
                    var start = ScopeStart();
                    CursorSelected(start + (ScopeEnd() - start) * (e.X - area.Left) / area.Width);
                }
            }
        }

        private static Size MeasureScopeAxis(Graphics graphics)
        {
            return TextRenderer.MeasureText(graphics, "-1.234E-300 V", Theme.Small,
                new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        private Size exportSize;
        private int RenderWidth { get { return exportSize.Width > 0 ? exportSize.Width : Width; } }
        private int RenderHeight { get { return exportSize.Height > 0 ? exportSize.Height : Height; } }
        internal bool HasTrace { get { return (signal != null || comparison != null) && time != null && time.Count >= 2; } }
        internal string PrimaryUnit { get { var p = signal ?? comparison; return p != null ? p.Unit : null; } }

        internal Bitmap RenderBitmap(int width = 1400, int height = 760, string cornerBadge = null)
        {
            var previousSize = exportSize;
            var previousCompact = Compact;
            exportSize = new Size(width, height);
            Compact = false;
            var bitmap = new Bitmap(width, height);
            try
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Theme.Canvas);
                    OnPaint(new PaintEventArgs(g, new Rectangle(0, 0, width, height)));
                    if (!string.IsNullOrWhiteSpace(cornerBadge))
                    {
                        var textSize = Theme.Measure(cornerBadge, Theme.Small);
                        var badgeRect = new Rectangle(width - textSize.Width - 36, 8, textSize.Width + 12, 20);
                        Theme.Label(g, cornerBadge, Theme.Small, badgeRect, Theme.Muted,
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                    }
                }
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
            finally
            {
                exportSize = previousSize;
                Compact = previousCompact;
            }
        }

        internal void ExportPng(string path, int width = 1400, int height = 760)
        {
            using (var bitmap = RenderBitmap(width, height))
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }

        internal static void ExportStackedPng(Waveform top, Waveform bottom, string path,
            int width = 1400, int topHeight = 480, int bottomHeight = 480,
            string topBadge = null, string bottomBadge = null)
        {
            const int dividerHeight = 2;
            using (var topBmp = top.RenderBitmap(width, topHeight, topBadge))
            using (var bottomBmp = bottom.RenderBitmap(width, bottomHeight, bottomBadge))
            using (var combined = new Bitmap(width, topHeight + bottomHeight + dividerHeight))
            using (var g = Graphics.FromImage(combined))
            using (var divider = new Pen(Theme.Border, 1f))
            {
                g.Clear(Theme.Canvas);
                g.DrawImageUnscaled(topBmp, 0, 0);
                g.DrawLine(divider, 24, topHeight, width - 24, topHeight);
                g.DrawImageUnscaled(bottomBmp, 0, topHeight + dividerHeight);
                combined.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        private RectangleF ScopePlotArea(Size label)
        {
            var side = label.Width + 8;
            var top = (label.Height + 1) / 2;
            return new RectangleF(side, top, RenderWidth - 2 * side, RenderHeight - top - 2 * label.Height - 6);
        }

        internal static IEnumerable<int> Envelope(IList<double> values, int end, int stride)
        {
            return Envelope(values, 0, end, stride);
        }

        internal static IEnumerable<int> Envelope(IList<double> values, int begin, int end, int stride)
        {
            for (int start = begin; start < end; start += stride)
            {
                int low = start, high = start;
                for (int j = start + 1; j < Math.Min(end, start + stride); j++)
                {
                    if (values[j] < values[low]) low = j;
                    if (values[j] > values[high]) high = j;
                }
                if (start == begin && low != begin && high != begin) yield return begin;
                yield return Math.Min(low, high);
                if (low != high) yield return Math.Max(low, high);
            }
        }

        private RectangleF PlotArea(float minLeft = 76f)
        {
            var left = exportSize.Width > 0 ? Math.Max(124f, minLeft) : Math.Max(76f, Math.Min(minLeft, RenderWidth * 0.35f));
            var padX = left + 32f;
            return Compact ? new RectangleF(left, 24, RenderWidth - padX, RenderHeight - 61) :
                new RectangleF(left, 38, RenderWidth - padX, RenderHeight - 88);
        }

        private static string FormatAxisTick(double value, string unit)
        {
            var abs = Math.Abs(value);
            if (abs > 0 && abs < 1e-2 && (unit == "V" || unit == "A" || unit == "W"))
                return (value * 1e3).ToString("G4", CultureInfo.InvariantCulture) + " m" + unit;
            return value.ToString("G4", CultureInfo.InvariantCulture) + " " + unit;
        }

        private static float MeasureAxisWidth(Graphics g, Font font, double min, double max, string unit)
        {
            float maxW = 0f;
            for (var i = 0; i <= 4; i++)
            {
                var label = FormatAxisTick(max - (max - min) * i / 4, unit);
                var w = Theme.Measure(label, font).Width;
                if (w > maxW) maxW = w;
            }
            return maxW + 18f;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var primary = signal ?? comparison;
            if (primary == null || time == null || time.Count < 2 || RenderWidth < 160 || (!scopeMode && RenderHeight < (Compact ? 74 : 110))) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            double min, max, bMin, bMax;
            SignalBounds(primary, scopeMode ? signal == null ? secondaryScale : primaryScale : null, scopeMode, out min, out max);
            bMin = min;
            bMax = max;
            if (scopeMode)
            {
                if (comparison != null) SignalBounds(comparison, secondaryScale, true, out bMin, out bMax);
                if (signal != null && comparison != null && !primaryScale.HasValue && !secondaryScale.HasValue)
                {
                    // A common voltage scale preserves the relative levels of the two traces.
                    min = bMin = Math.Min(min, bMin);
                    max = bMax = Math.Max(max, bMax);
                }
                if (!primaryScale.HasValue) PadScopeBounds(ref min, ref max);
                if (!secondaryScale.HasValue) PadScopeBounds(ref bMin, ref bMax);
            }
            else if (comparison != null)
            {
                min = bMin = Math.Min(min, comparison.Values.Min());
                max = bMax = Math.Max(max, comparison.Values.Max());
            }
            var scopeAxis = scopeMode ? MeasureScopeAxis(g) : Size.Empty;
            var measuredLeft = MeasureAxisWidth(g, Theme.Small, min, max, primary.Unit);
            var area = scopeMode ? ScopePlotArea(scopeAxis) : PlotArea(measuredLeft);
            if (area.Width < 1 || area.Height < 1) return;
            var verticalLabelHeight = scopeMode ? scopeAxis.Height : 18;
            var timeTickWidth = scopeMode ? scopeAxis.Width : 92;
            var timeTickHeight = scopeMode ? scopeAxis.Height : 16;
            var first = AxisCoordinate(scopeMode ? ScopeStart() : time[0]);
            var last = AxisCoordinate(scopeMode ? ScopeEnd() : time[time.Count - 1]);
            if (last <= first) return;
            var firstPoint = 0;
            var lastPoint = time.Count - 1;
            if (scopeMode && scopeSpanSeconds.HasValue)
            {
                var startIdx = time.BinarySearch(ScopeStart());
                firstPoint = Math.Max(0, (startIdx >= 0 ? startIdx : ~startIdx) - 1);
                var endIdx = time.BinarySearch(ScopeEnd());
                lastPoint = Math.Min(lastPoint, endIdx >= 0 ? endIdx : ~endIdx);
                if (lastPoint < firstPoint) lastPoint = firstPoint;
            }

            var box = Rectangle.Round(area);
            Theme.FillRoundedGradient(g, box, 8,
                Theme.Blend(Theme.SurfaceAlt, Color.Black, Theme.IsLight ? 0.01f : 0.18f),
                Theme.SurfaceAlt);
            using (var grid = new Pen(Theme.ChartGrid) { DashStyle = DashStyle.Dot })
            using (var trace = new Pen(Theme.TraceA, 2.2f))
            using (var secondary = new Pen(Theme.TraceB, 2f))
            {
                var font = Theme.Small;
                trace.LineJoin = secondary.LineJoin = LineJoin.Round;
                trace.StartCap = trace.EndCap = LineCap.Round;
                if (scopeMode) secondary.DashStyle = DashStyle.Dash;
                var denseTickHeight = scopeMode ? 4 * verticalLabelHeight : 68;
                var verticalTickStep = area.Height < 2 * verticalLabelHeight ? 4 : area.Height < denseTickHeight ? 2 : 1;
                for (var i = 0; i <= 4; i++)
                {
                    var y = area.Top + area.Height * i / 4;
                    var x = area.Left + area.Width * i / 4;
                    if (i > 0 && i < 4)
                    {
                        g.DrawLine(grid, area.Left, y, area.Right, y);
                        g.DrawLine(grid, x, area.Top, x, area.Bottom);
                    }
                    if (i % verticalTickStep == 0 && (!scopeMode || signal != null))
                        AxisMark(g, font, min, max, i, y, primary.Unit,
                            new Rectangle(0, (int)y - verticalLabelHeight / 2, (int)area.Left - 8, verticalLabelHeight),
                            scopeMode ? Theme.TraceA : Theme.Muted, TextFormatFlags.Right);
                    if (i % verticalTickStep == 0 && scopeMode && comparison != null)
                        AxisMark(g, font, bMin, bMax, i, y, comparison.Unit,
                            new Rectangle((int)area.Right + 8, (int)y - verticalLabelHeight / 2, scopeAxis.Width, verticalLabelHeight),
                            Theme.TraceB, TextFormatFlags.Left);
                    Theme.Label(g, (AxisValue(first + (last - first) / 4 * i) * scale).ToString("G4"), font,
                        new Rectangle((int)x - timeTickWidth / 2, (int)area.Bottom + (scopeMode ? 2 : 7), timeTickWidth, timeTickHeight), Theme.Muted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine);
                }
                Theme.StrokeRounded(g, box, 6, Theme.Border);
                Theme.Label(g, xLabel, font, new Rectangle((int)area.Left, (int)area.Bottom + (scopeMode ? timeTickHeight + 4 : Compact ? 19 : 26),
                    (int)area.Width, verticalLabelHeight), Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine);
                Action<Signal, Pen, double, double, bool> draw = (item, pen, low, high, fill) =>
                {
                    var points = new List<PointF>();
                    var spanCount = Math.Max(1, lastPoint - firstPoint + 1);
                    var stride = Math.Max(1, spanCount / Math.Max(500, (int)area.Width * 3));
                    // Keep both extrema in time order so an isolated spike survives display decimation.
                    foreach (var i in Envelope(item.Values, firstPoint, lastPoint, stride))
                        points.Add(Map(AxisCoordinate(time[i]), item.Values[i], first, last, low, high, area));
                    points.Add(Map(AxisCoordinate(time[lastPoint]), item.Values[lastPoint], first, last, low, high, area));
                    if (fill && points.Count > 2)
                    {
                        var polygon = new List<PointF>(points) {
                            new PointF(points[points.Count - 1].X, area.Bottom), new PointF(points[0].X, area.Bottom) };
                        using (var brush = new LinearGradientBrush(area, Color.FromArgb(42, Theme.TraceA),
                            Color.FromArgb(0, Theme.TraceA), LinearGradientMode.Vertical))
                            g.FillPolygon(brush, polygon.ToArray());
                    }
                    if (!Theme.IsLight && points.Count >= 2)
                    {
                        using (var glow = new Pen(Color.FromArgb(46, pen.Color), 5.6f)
                        {
                            LineJoin = LineJoin.Round,
                            StartCap = LineCap.Round,
                            EndCap = LineCap.Round
                        })
                            g.DrawLines(glow, points.ToArray());
                    }
                    g.DrawLines(pen, points.ToArray());
                };
                var clip = g.Save();
                g.SetClip(area, CombineMode.Intersect);
                if (signal != null) draw(signal, trace, min, max, !scopeMode);
                if (comparison != null) draw(comparison, secondary, bMin, bMax, false);
                g.Restore(clip);

                if (scopeMode)
                {
                    Action<double?, Color, string> guide = (seconds, color, label) =>
                    {
                        if (!seconds.HasValue || seconds.Value < first || seconds.Value > last) return;
                        var x = Map(seconds.Value, min, first, last, min, max, area).X;
                        using (var pen = new Pen(color) { DashStyle = DashStyle.Dash })
                            g.DrawLine(pen, x, area.Top + 3, x, area.Bottom - 3);
                        var text = label + " " + (seconds.Value * scale).ToString("G5") + " ms";
                        var width = Theme.Measure(text, font).Width + 8;
                        var left = Math.Max(area.Left, Math.Min(area.Right - width, x - width / 2));
                        var labelBox = new Rectangle((int)left, (int)area.Top + 3, width, verticalLabelHeight);
                        using (var back = new SolidBrush(Color.FromArgb(225, Theme.Surface)))
                            g.FillRectangle(back, labelBox);
                        Theme.Label(g, text, font, labelBox, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine);
                    };
                    if (pinnedTime == pinnedTime2)
                        guide(pinnedTime, Theme.Ink, "A/B");
                    else
                    {
                        guide(pinnedTime, Theme.TraceA, "A");
                        guide(pinnedTime2, Theme.TraceB, "B");
                    }
                    if (pinnedTime.HasValue && pinnedTime2.HasValue && pinnedTime != pinnedTime2)
                    {
                        var delta = Math.Abs(pinnedTime2.Value - pinnedTime.Value) * scale;
                        var text = "Δt " + delta.ToString("G5") + " ms · 1/Δt " + (delta > 0 ? (1000 / delta).ToString("G5") + " Hz" : "—");
                        Theme.Label(g, text, font, new Rectangle((int)area.Left + 4, (int)area.Bottom - verticalLabelHeight - 3, (int)area.Width - 8, verticalLabelHeight),
                            Theme.Muted, TextFormatFlags.Right | TextFormatFlags.SingleLine);
                    }
                    return;
                }

                var legendX = area.Left;
                Action<string, Color> legend = (name, color) =>
                {
                    if (string.IsNullOrEmpty(name)) return;
                    using (var dot = new SolidBrush(color)) g.FillEllipse(dot, legendX, 11, 8, 8);
                    var width = Theme.Measure(name, font).Width;
                    Theme.Label(g, name, font, new Rectangle((int)legendX + 13, 6, width + 4, 18), Theme.InkSoft,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                    legendX += width + 34;
                };
                legend(signal.Name, Theme.TraceA);
                if (comparison != null) legend(comparison.Name, Theme.TraceB);

                if (cursor.HasValue && cursor >= area.Left && cursor <= area.Right)
                {
                    var axisValue = AxisValue(first + (last - first) * (cursor.Value - area.Left) / area.Width);
                    var index = time.BinarySearch(axisValue);
                    if (index < 0)
                    {
                        index = Math.Min(time.Count - 1, ~index);
                        if (index > 0 && AxisCoordinate(axisValue) - AxisCoordinate(time[index - 1]) <
                            AxisCoordinate(time[index]) - AxisCoordinate(axisValue)) index--;
                    }
                    var position = Map(AxisCoordinate(time[index]), signal.Values[index], first, last, min, max, area);
                    using (var guide = new Pen(Theme.Muted) { DashStyle = DashStyle.Dash })
                        g.DrawLine(guide, position.X, area.Top + 3, position.X, area.Bottom - 3);
                    using (var halo = new SolidBrush(Theme.Canvas)) g.FillEllipse(halo, position.X - 6, position.Y - 6, 12, 12);
                    g.FillEllipse(trace.Brush, position.X - 4, position.Y - 4, 8, 8);
                    var open = xLabel.IndexOf('(');
                    var axisName = open > 0 ? xLabel.Substring(0, open).Trim() : xLabel;
                    var axisUnit = open > 0 && xLabel.EndsWith(")") ? xLabel.Substring(open + 1, xLabel.Length - open - 2) : "";
                    var rows = new List<Tuple<string, string, Color>> {
                        Tuple.Create(axisName, (time[index] * scale).ToString("G5") + (axisUnit.Length > 0 ? " " + axisUnit : ""), Theme.Muted),
                        Tuple.Create(signal.Name ?? "信号", signal.Values[index].ToString("G5") + " " + signal.Unit, Theme.TraceA)
                    };
                    if (comparison != null)
                    {
                        var second = Map(AxisCoordinate(time[index]), comparison.Values[index], first, last, min, max, area);
                        using (var halo = new SolidBrush(Theme.Canvas)) g.FillEllipse(halo, second.X - 6, second.Y - 6, 12, 12);
                        g.FillEllipse(secondary.Brush, second.X - 4, second.Y - 4, 8, 8);
                        rows.Add(Tuple.Create(comparison.Name ?? "对照", comparison.Values[index].ToString("G5") + " " + comparison.Unit, Theme.TraceB));
                    }
                    Readout(g, font, rows, position, area);
                }
            }
        }

        private double AxisCoordinate(double value) { return logAxis ? Math.Log10(value) : value; }
        private double AxisValue(double coordinate) { return logAxis ? Math.Pow(10, coordinate) : coordinate; }

        private static void PadScopeBounds(ref double low, ref double high)
        {
            var margin = (high - low) * 0.05;
            low -= margin;
            high += margin;
        }

        private static void SignalBounds(Signal item, double? voltsPerDivision, bool includeZero, out double min, out double max)
        {
            if (voltsPerDivision.HasValue)
            {
                max = voltsPerDivision.Value * 2;
                min = -max;
                return;
            }
            min = item.Values.Min();
            max = item.Values.Max();
            if (includeZero) { min = Math.Min(0, min); max = Math.Max(0, max); }
            if (min == max) { min -= 1; max += 1; }
        }

        private static void AxisMark(Graphics g, Font font, double min, double max, int index, float y, string unit,
            Rectangle bounds, Color color, TextFormatFlags align)
        {
            Theme.Label(g, FormatAxisTick(max - (max - min) * index / 4, unit), font, bounds, color,
                align | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        private static void Readout(Graphics g, Font font, List<Tuple<string, string, Color>> rows, PointF anchor, RectangleF area)
        {
            var width = 0f;
            foreach (var row in rows)
                width = Math.Max(width, Theme.Measure(row.Item1, font).Width + Theme.Measure(row.Item2, font).Width + 40);
            var height = rows.Count * 20 + 12;
            var x = anchor.X + 14;
            if (x + width > area.Right) x = anchor.X - 14 - width;
            x = Math.Max(area.Left + 4, x);
            var y = Math.Max(area.Top + 6, Math.Min(anchor.Y - height / 2f, area.Bottom - height - 6));
            var box = new Rectangle((int)x, (int)y, (int)width, (int)height);
            Theme.Shadow(g, box, 6, 4);
            Theme.FillRounded(g, box, 6, Theme.Surface);
            Theme.StrokeRounded(g, box, 6, Theme.Border);
            for (var i = 0; i < rows.Count; i++)
            {
                var top = box.Top + 6 + i * 20;
                using (var dot = new SolidBrush(rows[i].Item3)) g.FillEllipse(dot, box.Left + 10, top + 6, 8, 8);
                Theme.Label(g, rows[i].Item1, font, new Rectangle(box.Left + 24, top, box.Width / 2, 20), Theme.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                Theme.Label(g, rows[i].Item2, font, new Rectangle(box.Left + 24, top, box.Width - 34, 20), Theme.Ink,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }

        private static PointF Map(double t, double v, double first, double last, double min, double max, RectangleF r)
        {
            return new PointF(r.Left + (float)((t - first) / (last - first)) * r.Width, r.Bottom - (float)((v - min) / (max - min)) * r.Height);
        }
    }

    internal sealed class UiBusyOverlay : Control
    {
        private readonly Timer timer = new Timer { Interval = 33 };
        private DateTime startedUtc;
        private float phase;
        private string title = "正在求解…";
        private string subtitle = "请稍候";

        internal bool IsAnimating { get { return Visible && timer.Enabled; } }

        internal UiBusyOverlay()
        {
            Dock = DockStyle.Fill;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
            AccessibleName = "求解加载动画";
            timer.Tick += delegate
            {
                phase = (phase + 0.14f) % (float)(Math.PI * 2.0);
                Invalidate();
            };
        }

        internal void Start(string heading, string detail = null)
        {
            title = string.IsNullOrWhiteSpace(heading) ? "正在求解…" : heading;
            subtitle = string.IsNullOrWhiteSpace(detail) ? "请稍候" : detail;
            startedUtc = DateTime.UtcNow;
            BackColor = Theme.Surface;
            Visible = true;
            BringToFront();
            if (!timer.Enabled) timer.Start();
            Invalidate();
        }

        internal void Stop()
        {
            if (timer.Enabled) timer.Stop();
            Visible = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Stop();
                timer.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Surface);

            var cx = Width / 2f;
            var cy = Math.Max(68f, Height / 2f - 28f);
            if (!Theme.IsLight && Width > 120 && Height > 120)
            {
                using (var glowPath = new GraphicsPath())
                {
                    glowPath.AddEllipse(cx - 120f, cy - 90f, 240f, 210f);
                    using (var pgb = new PathGradientBrush(glowPath))
                    {
                        pgb.CenterPoint = new PointF(cx, cy + 8f);
                        pgb.CenterColor = Color.FromArgb(26, Theme.Accent);
                        pgb.SurroundColors = new[] { Color.FromArgb(0, Theme.Surface) };
                        g.FillEllipse(pgb, cx - 120f, cy - 90f, 240f, 210f);
                    }
                }
            }
            var radius = 24f;
            var ringRect = new RectangleF(cx - radius, cy - radius, radius * 2f, radius * 2f);

            using (var track = new Pen(Theme.Border, 3.2f))
            using (var arc = new Pen(Theme.Accent, 3.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var innerArc = new Pen(Theme.TraceB, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawEllipse(track, ringRect);
                var sweepDeg = 105f + 45f * (float)Math.Sin(phase * 1.5f);
                var startDeg = phase * 180f / (float)Math.PI * 2.1f;
                g.DrawArc(arc, ringRect, startDeg, sweepDeg);

                var inner = new RectangleF(cx - 13f, cy - 13f, 26f, 26f);
                g.DrawArc(innerArc, inner, -startDeg * 1.35f, 85f);
            }

            // Animated subtle sine pulse bar beneath the spinner
            var waveW = Math.Min(180f, Math.Max(80f, Width - 80f));
            var waveLeft = cx - waveW / 2f;
            var waveY = cy + 40f;
            var pts = new PointF[37];
            for (var i = 0; i < pts.Length; i++)
            {
                var u = i / (float)(pts.Length - 1);
                var env = (float)Math.Sin(u * Math.PI);
                var y = waveY + (float)Math.Sin(u * Math.PI * 4.0 - phase * 2.5) * 6.5f * env;
                pts[i] = new PointF(waveLeft + u * waveW, y);
            }
            using (var wavePen = new Pen(Color.FromArgb(165, Theme.TraceA), 1.8f))
                g.DrawLines(wavePen, pts);

            var elapsed = Math.Max(0.0, (DateTime.UtcNow - startedUtc).TotalSeconds);
            var elapsedText = subtitle + " · 已用 " + elapsed.ToString("0.0", CultureInfo.InvariantCulture) + " s";
            Theme.Label(g, title, Theme.BodyBold, new Rectangle(16, (int)(cy + 56), Math.Max(40, Width - 32), 24),
                Theme.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine);
            Theme.Label(g, elapsedText, Theme.Small, new Rectangle(16, (int)(cy + 82), Math.Max(40, Width - 32), 20),
                Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine);
        }
    }
}
