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
            BackColor = Color.White;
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
            BackColor = Color.White;
            AccessibleName = "电路连接图";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var caption = new Font("Microsoft YaHei UI", 9f))
            using (var title = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold))
            using (var ink = new SolidBrush(Workspace.Ink))
            using (var muted = new SolidBrush(Workspace.Muted))
            using (var node = new SolidBrush(Workspace.Accent))
            using (var rail = new Pen(Color.FromArgb(145, 188, 181), 1.1f))
            using (var wire = new Pen(Workspace.Ink, 1.8f))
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
                    g.FillRectangle(Brushes.White, mid - 22, y - 14, 44, 28);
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

        internal static void Symbol(Graphics g, Pen pen, string kind, float x, float y)
        {
            if (kind == Circuit.PhotoSwitch || kind == Circuit.ThermalSwitch)
            {
                g.DrawLine(pen, x - 22, y, x - 9, y);
                g.DrawLine(pen, x + 9, y, x + 22, y);
                g.DrawEllipse(pen, x - 10, y - 2, 4, 4);
                g.DrawEllipse(pen, x + 6, y - 2, 4, 4);
                g.DrawLine(pen, x - 7, y - 2, x + 6, y - 13);
            }
            else if (kind == Circuit.Resistor)
            {
                g.DrawRectangle(pen, x - 20, y - 7, 40, 14);
                g.DrawLine(pen, x - 22, y, x - 20, y);
                g.DrawLine(pen, x + 20, y, x + 22, y);
            }
            else if (kind == Circuit.Capacitor)
            {
                g.DrawLine(pen, x - 5, y - 13, x - 5, y + 13);
                g.DrawLine(pen, x + 5, y - 13, x + 5, y + 13);
                g.DrawLine(pen, x - 22, y, x - 5, y);
                g.DrawLine(pen, x + 5, y, x + 22, y);
            }
            else if (kind == Circuit.Inductor)
            {
                for (int i = 0; i < 4; i++) g.DrawArc(pen, x - 22 + 11 * i, y - 7, 11, 14, 180, 180);
            }
            else if (kind == Circuit.Led)
            {
                g.DrawLines(pen, new[] { new PointF(x - 9, y - 9), new PointF(x + 7, y), new PointF(x - 9, y + 9), new PointF(x - 9, y - 9) });
                g.DrawLine(pen, x + 7, y - 9, x + 7, y + 9);
                g.DrawLine(pen, x - 22, y, x - 9, y);
                g.DrawLine(pen, x + 7, y, x + 22, y);
                g.DrawLines(pen, new[] { new PointF(x - 2, y - 12), new PointF(x + 4, y - 18), new PointF(x + 1, y - 18) });
                g.DrawLines(pen, new[] { new PointF(x + 6, y - 11), new PointF(x + 12, y - 17), new PointF(x + 9, y - 17) });
            }
            else
            {
                g.DrawEllipse(pen, x - 13, y - 13, 26, 26);
                g.DrawLine(pen, x - 22, y, x - 13, y);
                g.DrawLine(pen, x + 13, y, x + 22, y);
                if (kind == Circuit.Pulse)
                    g.DrawLines(pen, new[] { new PointF(x - 7, y + 4), new PointF(x - 4, y + 4), new PointF(x - 4, y - 4),
                        new PointF(x + 4, y - 4), new PointF(x + 4, y + 4), new PointF(x + 7, y + 4) });
                else
                {
                    g.DrawLine(pen, x - 9, y, x - 3, y);
                    g.DrawLine(pen, x - 6, y - 3, x - 6, y + 3);
                    g.DrawLine(pen, x + 3, y, x + 9, y);
                }
            }
        }
    }

    internal sealed class Results : UserControl
    {
        private readonly Label status = new Label { Text = "运行仿真后将在这里显示结果。", AutoSize = true, Margin = new Padding(1, 6, 10, 0) };
        private readonly ComboBox signals = Workspace.Picker();
        private readonly ComboBox comparison = Workspace.Picker();
        private readonly DataGridView table = Workspace.MakeGrid();
        private readonly Waveform chart = new Waveform();
        private readonly Button csv;
        private readonly Button notes;
        private Simulation result;

        internal Results()
        {
            Dock = DockStyle.Fill;
            BackColor = Color.White;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(12, 9, 12, 8) };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);
            var toolbar = Workspace.Toolbar();
            csv = Workspace.Button("导出 CSV", delegate { Export(); });
            notes = Workspace.Button("模型与求解说明", delegate
            {
                if (result == null) return;
                var lines = new[] { "求解器 · " + result.Solver }.Concat(result.ModelNotes ?? new List<string>())
                    .Concat(result.Warnings ?? new List<string>());
                MessageBox.Show(this, string.Join(Environment.NewLine, lines), "模型与求解说明");
            });
            signals.AccessibleName = "主曲线";
            comparison.AccessibleName = "对照曲线（同单位）";
            comparison.Width = 150;
            toolbar.Controls.AddRange(new Control[] { status, signals, comparison, csv, notes });
            root.Controls.Add(toolbar, 0, 0);

            table.ReadOnly = true;
            table.AccessibleName = "直流仿真结果";
            table.Columns.Add("signal", "信号");
            table.Columns.Add("value", "仿真数值");
            table.Columns.Add("unit", "单位");
            var fill = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
            fill.Controls.Add(chart);
            fill.Controls.Add(table);
            root.Controls.Add(fill, 0, 1);
            signals.SelectedIndexChanged += delegate
            {
                if (result == null || signals.SelectedIndex < 0) return;
                var trace = result.Signals[signals.SelectedIndex];
                comparison.Items.Clear();
                comparison.Items.Add("添加同单位曲线");
                comparison.Items.AddRange(result.Signals.Where(other => other != trace && other.Unit == trace.Unit)
                    .Select(other => (object)other.Name).ToArray());
                comparison.SelectedIndex = 0;
            };
            comparison.SelectedIndexChanged += delegate
            {
                if (result == null || signals.SelectedIndex < 0 || comparison.SelectedIndex < 0) return;
                var extra = comparison.SelectedIndex == 0 ? null : result.Signals.Find(item => item.Name == (string)comparison.SelectedItem);
                if (result.Analysis == "dc") chart.SetAxis("源电压 (V)");
                else chart.SetTimeAxis();
                chart.SetSignal(result.Analysis == "dc" ? result.SweepVolts : result.Time, result.Signals[signals.SelectedIndex], extra);
            };
            ShowResult(null);
        }

        internal void ShowResult(Simulation value)
        {
            result = value;
            table.Rows.Clear();
            signals.Items.Clear();
            var plotted = value != null && (value.Analysis == "tran" || value.Analysis == "dc");
            comparison.Visible = signals.Visible = chart.Visible = plotted;
            table.Visible = value != null && !plotted;
            csv.Visible = notes.Visible = value != null;
            status.Text = value == null ? "按 F5 查看仿真结果" : value.Analysis == "tran" ? "瞬态波形" :
                value.Analysis == "dc" ? "直流扫描" : "直流工作点";
            status.AccessibleDescription = value == null || value.Warnings == null ? "" : string.Join("；", value.Warnings);
            if (value == null) return;
            if (plotted)
            {
                signals.Items.AddRange(value.Signals.Select(signal => signal.Name + " (" + signal.Unit + ")").ToArray());
                if (signals.Items.Count > 0)
                {
                    var output = value.Signals.FindIndex(s => string.Equals(s.Name, "v(out)", StringComparison.OrdinalIgnoreCase));
                    signals.SelectedIndex = Math.Max(0, output);
                }
            }
            else foreach (var item in value.Signals) table.Rows.Add(item.Name, item.Values[0].ToString("G8", CultureInfo.InvariantCulture), item.Unit);
        }

        private void Export()
        {
            if (result == null) return;
            using (var dialog = new SaveFileDialog { Filter = "CSV 文件 (*.csv)|*.csv", DefaultExt = "csv", FileName = "electroforge.csv" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    using (var output = new StreamWriter(dialog.FileName, false, new UTF8Encoding(true)))
                    {
                        if (result.Analysis == "op")
                        {
                            output.WriteLine("signal,value,unit");
                            foreach (var signal in result.Signals)
                                output.WriteLine(signal.Name + "," + Circuit.Number(signal.Values[0]) + "," + signal.Unit);
                        }
                        else
                        {
                            var axis = result.Analysis == "dc" ? result.SweepVolts : result.Time;
                            output.WriteLine((result.Analysis == "dc" ? "sweep_V," : "time_s,") + string.Join(",", result.Signals.Select(s => s.Name + "_" + s.Unit)));
                            for (var n = 0; n < axis.Count; n++)
                                output.WriteLine(Circuit.Number(axis[n]) + "," + string.Join(",", result.Signals.Select(s => Circuit.Number(s.Values[n]))));
                        }
                    }
                }
                catch (Exception error) { MessageBox.Show(this, error.Message, "CSV 导出失败"); }
            }
        }

        internal bool Probe(string net)
        {
            if (result == null) return false;
            var signalName = "v(" + Circuit.Net(net) + ")";
            var index = result.Signals.FindIndex(item => string.Equals(item.Name, signalName, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return false;
            if (result.Analysis == "op") table.CurrentCell = table.Rows[index].Cells[0];
            else signals.SelectedIndex = index;
            return true;
        }
    }

    internal sealed class Waveform : Control
    {
        private List<double> time;
        private Signal signal, comparison;
        private float? cursor;
        private string xLabel = "时间 (ms)";
        private double scale = 1000;
        internal Waveform() { Dock = DockStyle.Fill; DoubleBuffered = true; BackColor = Color.White; AccessibleName = "仿真波形图"; }
        internal void SetSignal(List<double> times, Signal value, Signal extra = null)
        {
            time = times;
            signal = value;
            comparison = extra;
            cursor = null;
            Invalidate();
        }
        internal void SetTimeAxis() { xLabel = "时间 (ms)"; scale = 1000; Invalidate(); }
        internal void SetAxis(string label) { xLabel = label; scale = 1; Invalidate(); }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); cursor = e.X; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); cursor = null; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (signal == null || time == null || time.Count < 2 || Width < 130 || Height < 100) return;
            var area = new RectangleF(74, 26, Width - 103, Height - 73);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            double min = signal.Values.Min(), max = signal.Values.Max(), first = time[0], last = time[time.Count - 1];
            if (comparison != null) { min = Math.Min(min, comparison.Values.Min()); max = Math.Max(max, comparison.Values.Max()); }
            if (max == min) { max += 1; min -= 1; }
            if (last <= first) return;

            using (var grid = new Pen(Color.FromArgb(216, 228, 242)))
            using (var trace = new Pen(Workspace.Accent, 2.4f))
            using (var secondary = new Pen(Color.FromArgb(151, 73, 171), 2f))
            using (var label = new SolidBrush(Workspace.Muted))
            using (var font = new Font("Segoe UI", 9f))
            {
                g.FillRectangle(Brushes.WhiteSmoke, area);
                for (var i = 0; i <= 4; i++)
                {
                    var y = area.Top + area.Height * i / 4;
                    var x = area.Left + area.Width * i / 4;
                    g.DrawLine(grid, area.Left, y, area.Right, y);
                    g.DrawLine(grid, x, area.Top, x, area.Bottom);
                    g.DrawString((max - (max - min) * i / 4).ToString("G4") + " " + signal.Unit, font, label, 1, y - 7);
                    g.DrawString(((first + (last - first) / 4 * i) * scale).ToString("G4"), font, label, x - 10, area.Bottom + 4);
                }
                g.DrawString(xLabel, font, label, area.Left + area.Width / 2 - 23, area.Bottom + 26);
                Action<Signal, Pen> draw = (item, pen) =>
                {
                    var points = new List<PointF>();
                    var stride = Math.Max(1, time.Count / Math.Max(500, (int)area.Width * 3));
                    for (var i = 0; i < time.Count - 1; i += stride)
                        points.Add(Map(time[i], item.Values[i], first, last, min, max, area));
                    points.Add(Map(last, item.Values[item.Values.Count - 1], first, last, min, max, area));
                    g.DrawLines(pen, points.ToArray());
                };
                draw(signal, trace);
                if (comparison != null) draw(comparison, secondary);
                if (cursor.HasValue && cursor >= area.Left && cursor <= area.Right)
                {
                    var axisValue = first + (last - first) * (cursor.Value - area.Left) / area.Width;
                    var index = time.BinarySearch(axisValue);
                    if (index < 0) index = Math.Min(time.Count - 1, ~index);
                    var position = Map(time[index], signal.Values[index], first, last, min, max, area);
                    g.DrawLine(Pens.SlateGray, position.X, area.Top, position.X, area.Bottom);
                    g.FillEllipse(trace.Brush, position.X - 4, position.Y - 4, 8, 8);
                    var text = (time[index] * scale).ToString("G5") + " · " + signal.Name + " " + signal.Values[index].ToString("G5") + " " + signal.Unit;
                    if (comparison != null) text += " · " + comparison.Name + " " + comparison.Values[index].ToString("G5") + " " + comparison.Unit;
                    g.DrawString(text, font, label, area.Left, 4);
                }
                else
                {
                    g.DrawString(signal.Name + (comparison == null ? "" : "   /   " + comparison.Name), font, label, area.Left, 4);
                }
            }
        }

        private static PointF Map(double t, double v, double first, double last, double min, double max, RectangleF r)
        {
            return new PointF(r.Left + (float)((t - first) / (last - first)) * r.Width, r.Bottom - (float)((v - min) / (max - min)) * r.Height);
        }
    }
}
