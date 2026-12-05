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

        private static void Symbol(Graphics g, Pen pen, string kind, float x, float y)
        {
            if (kind == Circuit.Resistor)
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
            else
            {
                g.DrawEllipse(pen, x - 13, y - 13, 26, 26);
                g.DrawLine(pen, x - 22, y, x - 13, y);
                g.DrawLine(pen, x + 13, y, x + 22, y);
                if (kind == Circuit.Pulse)
                    g.DrawLines(pen, new[] { new PointF(x - 7, y + 4), new PointF(x - 2, y + 4), new PointF(x - 2, y - 4), new PointF(x + 7, y - 4) });
                else
                {
                    g.DrawLine(pen, x - 6, y, x + 6, y);
                    g.DrawLine(pen, x, y - 6, x, y + 6);
                }
            }
        }
    }

    internal sealed class Results : UserControl
    {
        private readonly Label status = new Label { Text = "运行仿真后将在这里显示结果。", AutoSize = true, Margin = new Padding(1, 6, 10, 0) };
        private readonly ComboBox signals = Workspace.Picker();
        private readonly DataGridView table = Workspace.MakeGrid();
        private readonly Waveform chart = new Waveform();
        private readonly Button csv;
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
            toolbar.Controls.AddRange(new Control[] { status, signals, csv });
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
                chart.SetSignal(result.Time, result.Signals[signals.SelectedIndex]);
            };
            ShowResult(null);
        }

        internal void ShowResult(Simulation value)
        {
            result = value;
            table.Rows.Clear();
            signals.Items.Clear();
            var transient = value != null && value.Analysis == "tran";
            signals.Visible = chart.Visible = transient;
            table.Visible = value != null && !transient;
            csv.Visible = value != null;
            status.Text = value == null ? "运行仿真后将在这里显示结果。" : (transient ? "瞬态波形" : "直流工作点");
            status.AccessibleDescription = value == null ? "" : string.Join("；", value.Warnings);
            if (value == null) return;
            if (transient)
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
                            output.WriteLine("time_s," + string.Join(",", result.Signals.Select(s => s.Name + "_" + s.Unit)));
                            for (var n = 0; n < result.Time.Count; n++)
                                output.WriteLine(Circuit.Number(result.Time[n]) + "," + string.Join(",", result.Signals.Select(s => Circuit.Number(s.Values[n]))));
                        }
                    }
                }
                catch (Exception error) { MessageBox.Show(this, error.Message, "CSV 导出失败"); }
            }
        }
    }

    internal sealed class Waveform : Control
    {
        private List<double> time;
        private Signal signal;
        internal Waveform() { Dock = DockStyle.Fill; DoubleBuffered = true; BackColor = Color.White; AccessibleName = "仿真波形图"; }
        internal void SetSignal(List<double> times, Signal value) { time = times; signal = value; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (signal == null || time == null || time.Count < 2 || Width < 130 || Height < 100) return;
            var area = new RectangleF(74, 21, Width - 103, Height - 78);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            double min = signal.Values.Min(), max = signal.Values.Max(), last = time[time.Count - 1];
            if (max == min) { max += 1; min -= 1; }
            if (last <= 0) return;

            using (var grid = new Pen(Color.FromArgb(220, 231, 231)))
            using (var trace = new Pen(Workspace.Accent, 2.4f))
            using (var label = new SolidBrush(Workspace.Muted))
            using (var font = new Font("Segoe UI", 9f))
            {
                for (var i = 0; i <= 4; i++)
                {
                    var y = area.Top + area.Height * i / 4;
                    var x = area.Left + area.Width * i / 4;
                    g.DrawLine(grid, area.Left, y, area.Right, y);
                    g.DrawLine(grid, x, area.Top, x, area.Bottom);
                    g.DrawString((max - (max - min) * i / 4).ToString("G4") + " " + signal.Unit, font, label, 1, y - 7);
                    g.DrawString((last * 250 * i).ToString("G4"), font, label, x - 10, area.Bottom + 7);
                }
                g.DrawString("时间 (ms)", font, label, area.Left + area.Width / 2 - 23, area.Bottom + 32);
                var points = new List<PointF>();
                var stride = Math.Max(1, time.Count / Math.Max(500, (int)area.Width * 3));
                for (var i = 0; i < time.Count; i += stride) points.Add(Map(time[i], signal.Values[i], last, min, max, area));
                points.Add(Map(last, signal.Values[signal.Values.Count - 1], last, min, max, area));
                g.DrawLines(trace, points.ToArray());
            }
        }

        private static PointF Map(double t, double v, double last, double min, double max, RectangleF r)
        {
            return new PointF(r.Left + (float)(t / last) * r.Width, r.Bottom - (float)((v - min) / (max - min)) * r.Height);
        }
    }
}
