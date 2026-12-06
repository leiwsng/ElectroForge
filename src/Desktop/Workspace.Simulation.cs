using System;
using System.Collections.Generic;
using System.Drawing;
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
        private async void OpenSimulationSettings(int? preset = null, TabPage instrumentPage = null)
        {
            if (running || instrumentRunning) return;
            Project draft;
            List<Part> sources;
            List<Part> acSources;
            try
            {
                draft = Snapshot(false);
                var parts = Devices.Expand(draft);
                sources = parts.Where(part => Circuit.IsDcVoltage(part.Kind)).ToList();
                acSources = parts.Where(part => Circuit.Prefix(part.Kind) == "V").ToList();
            }
            catch (Exception error) { ShowMessage(error.Message, true); return; }

            using (var dialog = Window("仿真设置", 510, 407))
            {
                dialog.Padding = new Padding(16);
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.MaximizeBox = false;
                var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
                rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
                rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
                rows.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
                rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
                dialog.Controls.Add(rows);

                var mode = Picker(AnalysisNames);
                mode.Width = 180;
                mode.TabIndex = 0;
                mode.AccessibleName = "分析类型";
                var selector = Toolbar();
                selector.Controls.AddRange(new Control[] { BarLabel("分析类型"), mode });
                rows.Controls.Add(selector, 0, 0);
                var hint = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted };
                rows.Controls.Add(hint, 0, 1);

                var timing = SimulationFields();
                var stopTime = new UiTextBox { AccessibleName = "仿真时长（毫秒）", Text = duration.Value.ToString(CultureInfo.InvariantCulture) };
                var timeStep = new UiTextBox { AccessibleName = "采样步长（毫秒）", Text = interval.Value.ToString(CultureInfo.InvariantCulture) };
                AddSimulationField(timing, "时长 (ms)", stopTime);
                AddSimulationField(timing, "步长 (ms)", timeStep);
                var sweepFields = SimulationFields();
                var source = Picker(sources.Select(part => part.Designator).ToArray());
                source.AccessibleName = "扫描电压源";
                var start = new UiTextBox { AccessibleName = "扫描起点" };
                var stop = new UiTextBox { AccessibleName = "扫描终点" };
                var step = new UiTextBox { AccessibleName = "扫描步长" };
                AddSimulationField(sweepFields, "电压源", source);
                AddSimulationField(sweepFields, "起始电压 (V)", start);
                AddSimulationField(sweepFields, "终止电压 (V)", stop);
                AddSimulationField(sweepFields, "电压步长 (V)", step);
                var acFields = SimulationFields();
                var savedAc = draft.AcSweep ?? AcSweep.Default();
                var acSource = Picker(acSources.Select(part => part.Designator).ToArray());
                acSource.AccessibleName = "交流激励源";
                var inputIndex = acSources.FindIndex(part => string.Equals(part.Designator, savedAc.Source, StringComparison.OrdinalIgnoreCase));
                if (inputIndex >= 0) acSource.SelectedIndex = inputIndex;
                var spacingCodes = new[] { "lin", "dec", "oct" };
                var spacing = Picker("线性", "十倍频程", "倍频程");
                spacing.SelectedIndex = Array.IndexOf(spacingCodes, savedAc.Spacing);
                var points = new UiTextBox { Text = savedAc.Points.ToString(CultureInfo.InvariantCulture) };
                var firstHz = new UiTextBox { Text = Circuit.Number(savedAc.StartHz) };
                var lastHz = new UiTextBox { Text = Circuit.Number(savedAc.StopHz) };
                var pointsLabel = AddSimulationField(acFields, "采样点数", points);
                AddSimulationField(acFields, "激励源 (1 V)", acSource);
                AddSimulationField(acFields, "频率间隔", spacing);
                AddSimulationField(acFields, "起始频率 (Hz)", firstHz);
                AddSimulationField(acFields, "终止频率 (Hz)", lastHz);
                Action describePoints = () => pointsLabel.Text = spacing.SelectedIndex == 0 ? "采样点数" : "每频程采样点数";
                spacing.SelectedIndexChanged += delegate { describePoints(); };
                describePoints();
                var parameters = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
                parameters.Controls.Add(timing);
                parameters.Controls.Add(sweepFields);
                parameters.Controls.Add(acFields);
                rows.Controls.Add(parameters, 0, 2);

                var feedback = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Danger };
                rows.Controls.Add(feedback, 0, 3);
                var buttons = Toolbar();
                var apply = Button("应用", delegate { dialog.DialogResult = DialogResult.OK; });
                var run = Button("检查并运行", "play", delegate { dialog.DialogResult = DialogResult.Yes; }, true);
                var cancel = Button("取消", delegate { dialog.DialogResult = DialogResult.Cancel; });
                buttons.Controls.AddRange(new Control[] { run, apply, cancel });
                rows.Controls.Add(buttons, 0, 4);
                dialog.AcceptButton = run;
                dialog.CancelButton = cancel;

                Action fillSweep = delegate
                {
                    if (source.SelectedIndex < 0) return;
                    var selected = sources[source.SelectedIndex];
                    var sweep = draft.Sweep;
                    if (sweep == null || !string.Equals(sweep.Source, selected.Designator, StringComparison.OrdinalIgnoreCase))
                        sweep = DcSweep.Default(selected);
                    start.Text = Circuit.Number(sweep.Start);
                    stop.Text = Circuit.Number(sweep.Stop);
                    step.Text = Circuit.Number(sweep.Step);
                };
                source.SelectedIndexChanged += delegate { fillSweep(); };
                var savedSource = draft.Sweep == null ? -1 : sources.FindIndex(part =>
                    string.Equals(part.Designator, draft.Sweep.Source, StringComparison.OrdinalIgnoreCase));
                if (savedSource >= 0) source.SelectedIndex = savedSource;
                fillSweep();

                Action refresh = delegate
                {
                    timing.Visible = mode.SelectedIndex == 1;
                    sweepFields.Visible = mode.SelectedIndex == 2;
                    acFields.Visible = mode.SelectedIndex == 3;
                    var missingSource = (mode.SelectedIndex == 2 && sources.Count == 0) ||
                        (mode.SelectedIndex == 3 && acSources.Count == 0);
                    hint.Text = mode.SelectedIndex == 0 ? "计算稳定状态下的节点电压与支路电流。" :
                        mode.SelectedIndex == 1 ? "查看电路随时间变化的响应。步长越小，计算量越大。" :
                        mode.SelectedIndex == 2 ? "改变指定直流电压源的电压，观察电路输出如何变化。" :
                        "在直流偏置附近施加 1 V 小信号，计算幅值和相位随频率的变化。";
                    feedback.Text = missingSource ? "请先在工程中放置分析所需的独立电压源。" : "";
                    run.Enabled = apply.Enabled = !missingSource;
                };
                mode.SelectedIndexChanged += delegate { refresh(); };
                mode.SelectedIndex = preset ?? analysis.SelectedIndex;
                mode.Enabled = instrumentPage == null;
                refresh();
                if (mode.SelectedIndex == 1)
                    dialog.Shown += delegate { stopTime.Focus(); stopTime.SelectAll(); };

                dialog.FormClosing += delegate(object sender, FormClosingEventArgs args)
                {
                    if (dialog.DialogResult != DialogResult.OK && dialog.DialogResult != DialogResult.Yes) return;
                    try
                    {
                        var candidate = ProjectStore.Copy(draft);
                        if (mode.SelectedIndex == 2)
                        {
                            if (source.SelectedIndex < 0) throw new InvalidDataException("请选择扫描电压源。");
                            var sweep = new DcSweep { Source = sources[source.SelectedIndex].Designator,
                                Start = ReadNumber(start, "起始电压"), Stop = ReadNumber(stop, "终止电压"),
                                Step = ReadNumber(step, "电压步长") };
                            sweep.Validate();
                            candidate.Sweep = sweep;
                        }
                        if (mode.SelectedIndex == 1)
                        {
                            candidate.Stop = ReadMilliseconds(stopTime, "时长");
                            candidate.Step = ReadMilliseconds(timeStep, "采样步长");
                        }
                        if (mode.SelectedIndex == 3)
                        {
                            int pointCount;
                            if (acSource.SelectedIndex < 0 || spacing.SelectedIndex < 0)
                                throw new InvalidDataException("请选择交流激励源与频率间隔。");
                            if (!int.TryParse(points.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out pointCount))
                                throw new InvalidDataException("采样点数必须是整数。");
                            candidate.AcSweep = new AcSweep { Source = acSources[acSource.SelectedIndex].Designator,
                                Spacing = spacingCodes[spacing.SelectedIndex], Points = pointCount,
                                StartHz = ReadNumber(firstHz, "起始频率"), StopHz = ReadNumber(lastHz, "终止频率") };
                        }
                        Circuit.Validate(candidate, dialog.DialogResult == DialogResult.Yes);
                        draft = candidate;
                    }
                    catch (InvalidDataException error)
                    {
                        feedback.Text = error.Message;
                        args.Cancel = true;
                    }
                };

                var pendingSimulation = rerun.Enabled;
                rerun.Stop();
                DialogResult answer;
                try { answer = dialog.ShowDialog(this); }
                finally { if (pendingSimulation) ScheduleSimulation(); }
                if (answer != DialogResult.OK && answer != DialogResult.Yes) return;
                loading = true;
                try
                {
                    analysis.SelectedIndex = mode.SelectedIndex;
                    if (mode.SelectedIndex == 1)
                    {
                        duration.Value = (decimal)(draft.Stop * 1000);
                        interval.Value = (decimal)(draft.Step * 1000);
                    }
                    project.Sweep = draft.Sweep;
                    project.AcSweep = draft.AcSweep;
                }
                finally { loading = false; }
                Changed();
                if (answer == DialogResult.Yes && instrumentPage != null) await RunInstrument(instrumentPage);
                else if (answer == DialogResult.Yes) await Run(true);
                else ShowMessage("已应用" + AnalysisNames[mode.SelectedIndex] + "设置" +
                    (mode.SelectedIndex == 1 ? " · 时长 " + Circuit.Number((double)duration.Value) + " ms · 步长 " +
                        Circuit.Number((double)interval.Value) + " ms" : "") + " · F5 运行");
            }
        }

        private static double ReadNumber(TextBox field, string label)
        {
            double value;
            if (!double.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !Circuit.Finite(value))
                throw new InvalidDataException(label + "必须是有限数字，可用小数或科学计数法。");
            return value;
        }

        private static double ReadMilliseconds(TextBox field, string label)
        {
            decimal value;
            if (!decimal.TryParse(field.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                throw new InvalidDataException(label + "必须是有限数字，可用小数或科学计数法。");
            return (double)(value / 1000m);
        }

        private async Task Probe(Func<Simulation, Signal> measurement)
        {
            if (running) return;
            if (!results.HasResult) await Run(true);
            if (!results.HasResult) return;
            var readout = results.ShowProbe(measurement);
            details.SelectedIndex = 1;
            ShowMessage(readout ?? "当前求解结果没有这项测量。检查元件连接、分析类型或求解器提供的信号。", readout == null);
        }

        private static TableLayoutPanel SimulationFields()
        {
            var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return fields;
        }

        private static Label AddSimulationField(TableLayoutPanel fields, string label, Control input)
        {
            var row = fields.RowCount++;
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            input.Dock = DockStyle.Fill;
            var caption = BarLabel(label);
            fields.Controls.Add(caption, 0, row);
            fields.Controls.Add(input, 1, row);
            return caption;
        }
    }
}
