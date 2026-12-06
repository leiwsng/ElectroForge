using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        private async void RunOperatingSweep(bool temperature)
        {
            if (running || instrumentRunning) return;
            var title = temperature ? "温度扫描" : "元件参数扫描";
            try
            {
                var baseline = Snapshot();
                Circuit.Validate(baseline, true);
                Part target = null;
                if (!temperature)
                {
                    var index = Choose("选择扫描元件", baseline.Parts.Select(part =>
                        part.Designator + " · " + Circuit.Label(part.Kind)).ToArray());
                    if (index < 0) return;
                    target = baseline.Parts[index];
                }
                var unit = temperature ? "°C" : Circuit.Unit(target.Kind);
                var initial = target == null ? 20 : target.Value;
                var step = target == null ? 5 : Math.Max(Math.Abs(initial) / 10, 1e-12);
                var values = Ask(title, "每个采样点独立计算直流工作点。最多 201 个采样点。", new[] {
                    Tuple.Create("起点 (" + unit + ")", Circuit.Number(initial)),
                    Tuple.Create("终点 (" + unit + ")", Circuit.Number(initial + step * 4)),
                    Tuple.Create("步长 (" + unit + ")", Circuit.Number(step))
                });
                if (values == null) return;
                var limits = values.Select(value => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
                var solver = ActiveSolver();
                var sourceRevision = revision;
                ShowMessage("正在运行" + title + "…");
                SweepResult result;
                running = true;
                try
                {
                    result = await Task.Run(() => temperature
                        ? SimulationSweeps.Temperature(solver, baseline, "op", limits[0], limits[1], limits[2])
                        : SimulationSweeps.Parameter(solver, baseline, "op", target.Id, limits[0], limits[1], limits[2]));
                }
                finally
                {
                    running = false;
                    if (sourceRevision != revision) ScheduleSimulation();
                }
                if (IsDisposed || sourceRevision != revision) return;
                var failed = result.Points.Count(point => point.Error != null);
                ShowMessage(title + "完成 · " + result.Points.Count + " 个采样点 · " + failed + " 个失败", failed > 0);
                ShowOperatingSweep(result, title, unit);
            }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }

        private void ShowOperatingSweep(SweepResult result, string title, string unit)
        {
            using (var dialog = Window(title + (result.Target == null ? "" : " · " + result.Target), 770, 520))
            {
                var signals = result.Points.Where(point => point.Simulation != null)
                    .SelectMany(point => point.Simulation.Signals)
                    .GroupBy(signal => signal.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(group => group.First()).ToList();
                var grid = MakeGrid();
                grid.ReadOnly = true;
                grid.Dock = DockStyle.Fill;
                grid.Columns.Add("condition", "扫描值 (" + unit + ")");
                grid.Columns.Add("value", "仿真数值");
                grid.Columns.Add("error", "求解状态");
                grid.Columns[2].FillWeight = 200;
                var selector = Picker(signals.Select(signal => signal.Name + " (" + signal.Unit + ")").ToArray());
                selector.Width = 230;
                Func<SweepPoint, string> valueText = point =>
                {
                    if (point.Simulation == null || selector.SelectedIndex < 0) return "";
                    var name = signals[selector.SelectedIndex].Name;
                    var signal = point.Simulation.Signals.Find(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));
                    return signal == null ? "" : Circuit.Number(signal.Values[0]);
                };
                Action update = () =>
                {
                    grid.Rows.Clear();
                    foreach (var point in result.Points)
                        grid.Rows.Add(Circuit.Number(point.Value), valueText(point), point.Error ?? "完成");
                };
                selector.SelectedIndexChanged += delegate { update(); };
                var bar = Toolbar();
                bar.Dock = DockStyle.Top;
                bar.Controls.AddRange(new Control[] { BarLabel("结果信号"), selector, Button("导出 CSV", "export", delegate
                {
                    using (var save = new SaveFileDialog { Filter = "CSV 文件 (*.csv)|*.csv", FileName = "electroforge-sweep.csv" })
                    {
                        if (save.ShowDialog(dialog) != DialogResult.OK) return;
                        try
                        {
                            using (var writer = new StreamWriter(save.FileName, false, new System.Text.UTF8Encoding(true)))
                            {
                                writer.WriteLine("condition,signal,value,unit,error");
                                var signal = selector.SelectedIndex < 0 ? null : signals[selector.SelectedIndex];
                                foreach (var point in result.Points)
                                    writer.WriteLine(string.Join(",", Circuit.Number(point.Value), signal == null ? "" : signal.Name,
                                        valueText(point), signal == null ? "" : signal.Unit,
                                        "\"" + (point.Error ?? "").Replace("\"", "\"\"") + "\""));
                            }
                        }
                        catch (Exception error) { MessageBox.Show(dialog, error.Message, "CSV 导出失败"); }
                    }
                }) });
                dialog.Controls.Add(grid);
                dialog.Controls.Add(bar);
                var output = signals.FindIndex(signal => signal.Name == "v(out)" || signal.Name == "v(fan)");
                if (output >= 0) selector.SelectedIndex = output;
                update();
                dialog.ShowDialog(this);
            }
        }
    }
}
