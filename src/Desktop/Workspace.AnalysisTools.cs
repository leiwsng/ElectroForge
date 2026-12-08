using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        private async void OpenLogicCapture()
        {
            if (running || instrumentRunning) return;
            try
            {
                var draft = Snapshot();
                var nets = Devices.Expand(draft).SelectMany(part => new[] { part.Positive, part.Negative }).Distinct().Where(net => net != "0").ToArray();
                var fields = Ask("逻辑分析仪", "根据瞬态节点电压判定高低电平。支持最多 8 路。", new[] {
                    Tuple.Create("节点（逗号分隔）", string.Join(",", nets.Take(2))),
                    Tuple.Create("高电平阈值 (V)", "2.5")
                });
                if (fields == null) return;
                var solver = ActiveSolver();
                var threshold = double.Parse(fields[1], CultureInfo.InvariantCulture);
                var capture = await RunAnalysisTool("正在采集逻辑通道…", () =>
                    LogicCapture.FromTransient(solver.Run(draft, "tran"), fields[0].Split(','), threshold));
                if (capture == null) return;
                using (var dialog = Window("逻辑分析仪 · 阈值 " + Circuit.Number(threshold) + " V", 900, 450))
                {
                    var view = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
                    view.Paint += delegate(object sender, PaintEventArgs args) { DrawLogic(args.Graphics, view.ClientSize, capture); };
                    dialog.Controls.Add(view);
                    dialog.ShowDialog(this);
                }
            }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }

        private async void OpenMonteCarlo()
        {
            if (running || instrumentRunning) return;
            try
            {
                var draft = Snapshot();
                var fields = Ask("蒙特卡洛容差分析", "对所有电阻独立均匀抽样，逐次求解直流工作点。", new[] {
                    Tuple.Create("观测节点", "out"), Tuple.Create("试验次数", "30"),
                    Tuple.Create("种子", "1234"), Tuple.Create("容差 (%)", "5")
                });
                if (fields == null) return;
                var solver = ActiveSolver();
                var trials = int.Parse(fields[1], CultureInfo.InvariantCulture);
                var seed = int.Parse(fields[2], CultureInfo.InvariantCulture);
                var percent = double.Parse(fields[3], CultureInfo.InvariantCulture);
                var report = await RunAnalysisTool("正在运行蒙特卡洛分析…", () => MonteCarlo.Run(solver, draft, fields[0], trials, seed, percent));
                if (report == null) return;
                using (var dialog = Window("蒙特卡洛 · " + report.Signal, 850, 470))
                {
                    var grid = MakeGrid();
                    grid.Dock = DockStyle.Fill;
                    grid.ReadOnly = true;
                    grid.Columns.Add("sample", "试验");
                    grid.Columns.Add("result", "电压 (V)");
                    grid.Columns.Add("error", "状态");
                    for (var index = 0; index < report.Samples.Count; index++)
                    {
                        var sample = report.Samples[index];
                        grid.Rows.Add(index + 1, PowerNumber(sample.Volts), sample.Error ?? "完成");
                    }
                    var summary = BarLabel("最小 " + PowerNumber(report.Minimum) + " V · 平均 " + PowerNumber(report.Mean) +
                        " V · 最大 " + PowerNumber(report.Maximum) + " V · 种子 " + seed);
                    summary.Dock = DockStyle.Top;
                    dialog.Controls.Add(grid);
                    dialog.Controls.Add(summary);
                    dialog.ShowDialog(this);
                }
            }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }

        private async Task<T> RunAnalysisTool<T>(string message, Func<T> solve) where T : class
        {
            running = true;
            var sourceRevision = revision;
            ShowMessage(message);
            try
            {
                var result = await Task.Run(solve);
                if (sourceRevision != revision) return null;
                ShowMessage("分析完成");
                return result;
            }
            finally
            {
                running = false;
                if (sourceRevision != revision) ScheduleSimulation();
            }
        }

        private static void DrawLogic(Graphics g, Size size, LogicCapture capture)
        {
            if (size.Width < 180 || size.Height < 140) return;
            var left = 100;
            var width = size.Width - left - 35;
            var last = capture.Time.Last();
            var first = capture.Time.First();
            if (last <= first) return;
            var interval = (size.Height - 55f) / capture.Channels.Count;
            using (var pen = new Pen(Theme.TraceA, 2))
            using (var ink = new SolidBrush(Theme.Ink))
            {
                for (var channel = 0; channel < capture.Channels.Count; channel++)
                {
                    var row = capture.Channels[channel];
                    var top = 20 + channel * interval;
                    Func<int, float> y = state => top + (state == 1 ? 3 : interval / 2);
                    g.DrawString(row.Node, Theme.Small, ink, 10, top);
                    var previous = row.States[0];
                    var from = (float)left;
                    for (var index = 1; index < row.States.Count; index++)
                    {
                        var current = row.States[index];
                        if (current == previous) continue;
                        var x = left + (float)((capture.Time[index] - first) / (last - first) * width);
                        g.DrawLine(pen, from, y(previous), x, y(previous));
                        g.DrawLine(pen, x, y(previous), x, y(current));
                        from = x;
                        previous = current;
                    }
                    g.DrawLine(pen, from, y(previous), left + width, y(previous));
                }
                g.DrawString((first * 1000).ToString("G4") + " ms", Theme.Small, ink, left, size.Height - 28);
                g.DrawString((last * 1000).ToString("G4") + " ms", Theme.Small, ink, size.Width - 93, size.Height - 28);
            }
        }
    }
}
