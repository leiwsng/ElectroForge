using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed class InstrumentTerminal
    {
        internal readonly string Id;
        internal readonly int Pin;

        internal InstrumentTerminal(string id, int pin) { Id = id; Pin = pin; }
    }

    internal static class InstrumentFormat
    {
        internal static string Reading(double reading, string unit)
        {
            if (!Circuit.Finite(reading)) return "—";
            var milli = unit == "A" && Math.Abs(reading) < 1;
            return (reading * (milli ? 1000 : 1)).ToString("G8", CultureInfo.InvariantCulture) + " " + (milli ? "mA" : unit);
        }

        internal static string Compact(double value, string unit)
        {
            if (!Circuit.Finite(value)) return "—";
            var scale = 1.0;
            var prefix = "";
            var abs = Math.Abs(value);
            if (abs >= 1e6) { scale = 1e-6; prefix = "M"; }
            else if (abs >= 1e3) { scale = 1e-3; prefix = "k"; }
            else if (abs > 0 && abs < 1e-3) { scale = 1e6; prefix = "µ"; }
            else if (abs > 0 && abs < 1) { scale = 1e3; prefix = "m"; }
            return (value * scale).ToString("G5", CultureInfo.InvariantCulture) + " " + prefix + unit;
        }

        internal static int Nearest(double[] values, double value)
        {
            var best = 0;
            for (var index = 1; index < values.Length; index++)
                if (Math.Abs(values[index] - value) < Math.Abs(values[best] - value)) best = index;
            return best;
        }
    }

    /// <summary>Panel of one placed oscilloscope. Every control writes back to the model so
    /// timebase, ranges and cursors survive save/reopen and stay independent per instrument.</summary>
    internal sealed class ScopePanel : UserControl
    {
        internal static readonly double[] Ranges = { 0, 0.01, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000 };
        internal static readonly double[] MillisecondsPerDivision = { 0, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 20, 50, 100 };
        private SchematicInstrument instrument;
        private readonly Action<SchematicInstrument> changed;
        private readonly Waveform chart = new Waveform { AccessibleName = "双通道示波器波形" };
        private readonly UiPicker timebase, rangeA, rangeB, cursorChoice;
        private readonly UiNumeric cursorA, cursorB;
        private readonly Label connectionA = Readout(Theme.TraceA, "A 通道连接");
        private readonly Label connectionB = Readout(Theme.TraceB, "B 通道连接");
        private readonly Label delta = Readout(Theme.InkSoft, "双游标差值");
        private readonly Label statsA = Readout(Theme.TraceA, "A 通道统计");
        private readonly Label statsB = Readout(Theme.TraceB, "B 通道统计");
        private readonly Label source = Readout(Theme.Muted, "示波器求解状态");
        private readonly Label note;
        private readonly UiButton run, settings, csv, png;
        private Simulation simulation;
        private Signal traceA, traceB;
        private string labelA = "A · 未接线", labelB = "B · 未接线";
        private bool quiet;

        internal event Action ReadoutChanged;
        internal string CanvasReadingA { get; private set; }
        internal string CanvasReadingB { get; private set; }
        internal string InstrumentId { get { return instrument.Id; } }
        internal string StatusText { get { return source.Text; } }
        internal string ConnectionTextA { get { return connectionA.Text; } }
        internal string StatsTextA { get { return statsA.Text; } }
        internal string StatsTextB { get { return statsB.Text; } }
        internal string TimebaseText { get { return timebase.Text; } }
        internal string RangeAText { get { return rangeA.Text; } }
        internal void SetCursorSeconds(bool second, double seconds)
        {
            var box = second ? cursorB : cursorA;
            var milliseconds = (decimal)seconds * 1000;
            box.Value = Math.Max(box.Minimum, Math.Min(box.Maximum, milliseconds));
        }

        internal bool SelectTimebase(double msPerDiv)
        {
            var index = InstrumentFormat.Nearest(MillisecondsPerDivision, msPerDiv);
            if (index < 0 || index >= timebase.Items.Count) return false;
            timebase.SelectedIndex = index;
            return true;
        }
        /// <summary>Rebound whenever the project list is deep-copied by an edit.</summary>
        internal SchematicInstrument Instrument { get { return instrument; } set { instrument = value; } }

        internal ScopePanel(SchematicInstrument initial, Action<SchematicInstrument> changed, Action run, Action configure)
        {
            // Event handlers must use the current model after the workspace rebinds this panel.
            instrument = initial;
            this.changed = changed;
            Dock = DockStyle.Fill;
            BackColor = Theme.Surface;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new Padding(12, 8, 12, 6) };
            for (var row = 0; row < 4; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            Controls.Add(layout);

            timebase = Workspace.Picker(new[] { "全程" }.Concat(MillisecondsPerDivision.Skip(1)
                .Select(value => value.ToString("G4", CultureInfo.InvariantCulture) + " ms/格")).ToArray());
            timebase.AccessibleName = "示波器时基";
            timebase.Width = 118;
            timebase.SelectedIndex = InstrumentFormat.Nearest(MillisecondsPerDivision, instrument.TimebaseMsPerDiv);
            this.run = Workspace.Button("运行瞬态", "play", delegate { run(); }, true);
            settings = Workspace.Button("瞬态设置…", "settings", delegate { configure(); });
            csv = Workspace.Button("导出 CSV", "export", delegate { Export(); });
            png = Workspace.Button("导出波形 PNG", "export", delegate { ExportImage(); });
            layout.Controls.Add(Row(this.run, settings, csv, png, Workspace.BarLabel("时基"), timebase), 0, 0);

            rangeA = RangePicker("A", instrument.RangeA);
            rangeB = RangePicker("B", instrument.RangeB);
            layout.Controls.Add(Channel(connectionA, rangeA), 0, 1);
            layout.Controls.Add(Channel(connectionB, rangeB), 0, 2);

            cursorChoice = Workspace.Picker("游标 A", "游标 B");
            cursorChoice.Width = 96;
            cursorChoice.AccessibleName = "当前游标";
            cursorA = CursorBox("游标 A（毫秒）", instrument.CursorSeconds);
            cursorB = CursorBox("游标 B（毫秒）", instrument.Cursor2Seconds);
            layout.Controls.Add(Row(Workspace.BarLabel("双游标"), cursorChoice,
                Workspace.BarLabel("A"), cursorA, Workspace.BarLabel("B"), cursorB, delta), 0, 3);

            layout.Controls.Add(chart, 0, 4);
            var measurements = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, AutoSize = true, Margin = Padding.Empty };
            measurements.Controls.Add(statsA, 0, 0);
            measurements.Controls.Add(statsB, 0, 1);
            layout.Controls.Add(measurements, 0, 5);
            source.Dock = DockStyle.Fill;
            layout.Controls.Add(source, 0, 6);
            note = Readout(Theme.Muted, "示波器定义说明");
            note.Text = "测量定义：V(A+) − V(A−)、V(B+) − V(B−)；有效值与频率在可见时间窗内按梯形积分与均值过零统计。";
            note.Dock = DockStyle.Fill;
            layout.Controls.Add(note, 0, 7);

            timebase.SelectedIndexChanged += delegate
            {
                instrument.TimebaseMsPerDiv = MillisecondsPerDivision[Math.Max(0, timebase.SelectedIndex)];
                Persist();
            };
            rangeA.SelectedIndexChanged += delegate
            {
                instrument.RangeA = Ranges[Math.Max(0, rangeA.SelectedIndex)];
                Persist();
            };
            rangeB.SelectedIndexChanged += delegate
            {
                instrument.RangeB = Ranges[Math.Max(0, rangeB.SelectedIndex)];
                Persist();
            };
            cursorA.ValueChanged += delegate { StoreCursors(); };
            cursorB.ValueChanged += delegate { StoreCursors(); };
            chart.CursorSelected += seconds =>
            {
                var milliseconds = Math.Round((decimal)(seconds * 1000), cursorA.DecimalPlaces);
                if (cursorChoice.SelectedIndex == 1) cursorB.Value = Math.Max(cursorB.Minimum, Math.Min(cursorB.Maximum, milliseconds));
                else cursorA.Value = Math.Max(cursorA.Minimum, Math.Min(cursorA.Maximum, milliseconds));
            };
            chart.MouseDoubleClick += delegate { chart.Focus(); };
        }

        private void Persist()
        {
            if (changed != null) changed(instrument);
            RefreshChart();
        }

        private void StoreCursors()
        {
            if (quiet) return;
            instrument.CursorSeconds = (double)(cursorA.Value / 1000m);
            instrument.Cursor2Seconds = (double)(cursorB.Value / 1000m);
            if (changed != null) changed(instrument);
            RefreshReadout();
        }

        private static UiNumeric CursorBox(string name, double? seconds)
        {
            return new UiNumeric { Width = 96, Minimum = 0, Maximum = 1000000, DecimalPlaces = 4, Increment = 0.1M,
                Value = Math.Max(0, Math.Min(1000000, (decimal)(seconds ?? 0) * 1000)), AccessibleName = name };
        }

        private static UiPicker RangePicker(string channel, double value)
        {
            var picker = Workspace.Picker(new[] { "自动量程" }.Concat(Ranges.Skip(1)
                .Select(item => item.ToString("G4", CultureInfo.InvariantCulture) + " V/格")).ToArray());
            picker.Width = 132;
            picker.SelectedIndex = InstrumentFormat.Nearest(Ranges, value);
            picker.AccessibleName = channel + " 通道量程";
            return picker;
        }

        internal void SetBusy(bool busy) { run.Enabled = settings.Enabled = !busy; }

        internal void ShowResult(Simulation result, Signal a, Signal b, string aTarget, string bTarget, string message)
        {
            simulation = result;
            traceA = a;
            traceB = b;
            labelA = "A · " + aTarget;
            labelB = "B · " + bTarget;
            connectionA.Text = labelA + (result != null && a == null ? " · 无信号" : "");
            connectionB.Text = labelB + (result != null && b == null ? " · 无信号" : "");
            source.Text = message;
            csv.Enabled = png.Enabled = result != null && (a != null || b != null);
            RefreshChart();
        }

        internal void ShowIdle(string message, string aTarget, string bTarget)
        {
            simulation = null;
            traceA = traceB = null;
            labelA = "A · " + aTarget;
            labelB = "B · " + bTarget;
            connectionA.Text = labelA;
            connectionB.Text = labelB;
            source.Text = message;
            csv.Enabled = png.Enabled = false;
            RefreshChart();
        }

        private void RefreshChart()
        {
            var a = Ranges[Math.Max(0, rangeA.SelectedIndex)];
            var b = Ranges[Math.Max(0, rangeB.SelectedIndex)];
            var division = MillisecondsPerDivision[Math.Max(0, timebase.SelectedIndex)];
            chart.SetScope(simulation == null ? null : simulation.Time, traceA, traceB,
                a == 0 ? (double?)null : a, b == 0 ? (double?)null : b,
                division == 0 ? (double?)null : division * 4 / 1000);
            RefreshReadout();
        }

        private double DisplayStart()
        {
            if (simulation == null || simulation.Time == null || simulation.Time.Count == 0) return 0;
            var span = instrument.TimebaseMsPerDiv * 4 / 1000;
            if (span <= 0) return simulation.Time[0];
            return Math.Max(simulation.Time[0], simulation.Time[simulation.Time.Count - 1] - span);
        }

        private void RefreshReadout()
        {
            quiet = true;
            try
            {
                if (simulation != null && simulation.Time != null && simulation.Time.Count > 0)
                {
                    var end = (decimal)(simulation.Time[simulation.Time.Count - 1] * 1000);
                    if (cursorA.Maximum != end) cursorA.Maximum = cursorB.Maximum = Math.Max(cursorA.Minimum, end);
                }
                var secondsA = (double)(cursorA.Value / 1000m);
                var secondsB = (double)(cursorB.Value / 1000m);
                var readingA = ReadingAt(traceA, secondsA);
                var readingB = ReadingAt(traceB, secondsB);
                CanvasReadingA = FormatAt(traceA, readingA);
                CanvasReadingB = FormatAt(traceB, readingB);
                var phaseDiff = simulation == null || traceA == null || traceB == null
                    ? double.NaN
                    : SignalMetrics.PhaseDifferenceDegrees(simulation.Time, traceA, traceB, DisplayStart(), null);
                var phaseText = Circuit.Finite(phaseDiff)
                    ? " · 相位差(B−A) " + phaseDiff.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "°" +
                      (Math.Abs(phaseDiff) < 0.5 ? "（同相）" : phaseDiff > 0 ? "（B超前）" : "（B滞后）")
                    : "";
                if (readingA.HasValue && readingB.HasValue)
                    delta.Text = "Δt " + ((secondsB - secondsA) * 1000).ToString("G5", CultureInfo.InvariantCulture) +
                        " ms · ΔV " + (readingB.Value - readingA.Value).ToString("G5", CultureInfo.InvariantCulture) + " V" + phaseText;
                else
                    delta.Text = "双游标：在波形上单击设置选中的游标" + phaseText;
                statsA.Text = Statistics(traceA, DisplayStart());
                statsB.Text = Statistics(traceB, DisplayStart());
                chart.SetScopeCursors(simulation == null ? (double?)null : secondsA,
                    simulation == null ? (double?)null : secondsB);
            }
            finally { quiet = false; }
            if (ReadoutChanged != null) ReadoutChanged();
        }

        private double? ReadingAt(Signal signal, double seconds)
        {
            if (simulation == null || signal == null || simulation.Time == null || simulation.Time.Count == 0) return null;
            if (seconds < simulation.Time[0] || seconds > simulation.Time[simulation.Time.Count - 1]) return null;
            try { return SimulationProbes.ReadValue(simulation, signal, seconds); }
            catch (InvalidDataException) { return null; }
        }

        private static string FormatAt(Signal signal, double? value)
        {
            if (signal == null) return "无信号";
            if (!value.HasValue) return "超出时间范围";
            return InstrumentFormat.Reading(value.Value, signal.Unit);
        }

        private string Statistics(Signal signal, double from)
        {
            var prefix = signal == null ? "—" : signal == traceA ? "A" : "B";
            if (simulation == null) return prefix + "  统计待重算";
            if (signal == null) return prefix + "  未接线";
            var stats = SignalMetrics.Analyze(simulation.Time, signal, from, null);
            var frequency = Circuit.Finite(stats.FrequencyHz) ? InstrumentFormat.Compact(stats.FrequencyHz, "Hz") : "周期不足";
            var peak = Math.Max(Math.Abs(stats.Maximum), Math.Abs(stats.Minimum));
            return prefix + "  峰值 " + InstrumentFormat.Compact(peak, "V") +
                " · 峰峰 " + InstrumentFormat.Compact(stats.PeakToPeak, "V") +
                " · 有效值 " + InstrumentFormat.Compact(stats.Rms, "V") +
                " · 平均 " + InstrumentFormat.Compact(stats.Mean, "V") +
                " · 频率 " + frequency;
        }

        private void Export()
        {
            var result = simulation;
            var signals = new List<Signal>();
            if (traceA != null) signals.Add(new Signal { Name = labelA, Unit = traceA.Unit, Values = traceA.Values });
            if (traceB != null) signals.Add(new Signal { Name = labelB, Unit = traceB.Unit, Values = traceB.Values });
            if (result != null && signals.Count > 0) Results.ExportCsv(this, result, signals, "electroforge-scope.csv");
        }

        private void ExportImage()
        {
            if (simulation == null || (traceA == null && traceB == null)) return;
            using (var save = new SaveFileDialog { Filter = "PNG 图片 (*.png)|*.png", FileName = "electroforge-scope.png" })
                if (save.ShowDialog(this) == DialogResult.OK)
                    chart.ExportPng(save.FileName);
        }

        internal static Label Readout(Color color, string name)
        {
            return new Label { AutoSize = true, ForeColor = color, Font = Theme.Small, AccessibleName = name,
                Margin = new Padding(6, 8, 9, 2), TextAlign = ContentAlignment.MiddleLeft };
        }

        internal static FlowLayoutPanel Row(params Control[] items)
        {
            var row = Workspace.Toolbar();
            row.AutoSize = true;
            row.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row.WrapContents = true;
            row.Controls.AddRange(items);
            return row;
        }

        private static Control Channel(Label connection, UiPicker range)
        {
            var strip = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
            strip.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            connection.AutoSize = false;
            connection.AutoEllipsis = true;
            connection.Dock = DockStyle.Fill;
            connection.Margin = new Padding(6, 5, 6, 1);
            range.Dock = DockStyle.Fill;
            strip.Controls.Add(connection, 0, 0);
            strip.Controls.Add(range, 1, 0);
            return strip;
        }
    }

    /// <summary>Panel of one placed voltmeter or ammeter. The mode decides whether the
    /// instrument reads a DC operating point or the RMS of a transient run.</summary>
    internal sealed class MeterPanel : UserControl
    {
        private SchematicInstrument instrument;
        private readonly Action<SchematicInstrument> changed;
        private readonly UiPicker mode;
        private readonly Label target = ScopeViewReadout(Theme.InkSoft, "表计测量目标");
        private readonly Label value = ScopeViewReadout(Theme.Ink, "表计读数");
        private readonly Label secondary = ScopeViewReadout(Theme.Muted, "表计交流统计");
        private readonly Label model = ScopeViewReadout(Theme.Muted, "表计模型");
        private readonly Label source = ScopeViewReadout(Theme.Muted, "表计求解状态");
        private readonly UiButton run;
        private readonly Action rerun;

        internal string InstrumentId { get { return instrument.Id; } }
        internal string ReadingText { get { return value.Text; } }
        internal string TargetText { get { return target.Text; } }
        internal string SourceText { get { return source.Text; } }
        internal string DetailText { get { return secondary.Text; } }
        internal SchematicInstrument Instrument { get { return instrument; } set { instrument = value; } }
        internal bool AcMode { get { return instrument.AcMode; } }

        internal MeterPanel(SchematicInstrument initial, Action<SchematicInstrument> changed, Action run, Action configure)
        {
            instrument = initial;
            this.changed = changed;
            rerun = run;
            Dock = DockStyle.Fill;
            BackColor = Theme.Surface;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(14, 10, 14, 8) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);
            mode = Workspace.Picker("直流工作点", "交流有效值");
            mode.Width = 132;
            mode.AccessibleName = "表计测量模式";
            mode.SelectedIndex = instrument.AcMode ? 1 : 0;
            this.run = Workspace.Button("测量", "play", delegate { run(); }, true);
            var settings = Workspace.Button(instrument.AcMode ? "瞬态设置…" : "工作点设置…", "settings", delegate { configure(); });
            layout.Controls.Add(ScopePanel.Row(mode, this.run, settings,
                Workspace.BarLabel("并联电压表以 V+ 为正端；串联电流表以 I+ → I− 为正方向")), 0, 0);
            target.Dock = DockStyle.Fill;
            layout.Controls.Add(target, 0, 1);
            value.Font = Theme.Title;
            value.Text = "—";
            layout.Controls.Add(value, 0, 2);
            layout.Controls.Add(secondary, 0, 3);
            layout.Controls.Add(model, 0, 4);
            layout.Controls.Add(new Label { Text = instrument.EffectiveKind == SchematicInstrument.Voltmeter
                ? "接线：电压表与被测支路并联。表计内阻 10 MΩ 会并联进电路，读数即两端电压。\n" +
                  "正方向：V+ 电位减 V− 电位；反接时读数为负。"
                : "接线：电流表串入被测支路，断开原导线后串接 I+ 与 I−。表计 100 mΩ 采样电阻串入电路。\n" +
                  "正方向：电流由 I+ 流入、I− 流出时读数为正。", ForeColor = Theme.Faint, Font = Theme.Small,
                AutoSize = true, MaximumSize = new Size(760, 0), Margin = new Padding(2, 8, 2, 2) }, 0, 5);
            source.Dock = DockStyle.Fill;
            layout.Controls.Add(source, 0, 6);
            mode.SelectedIndexChanged += delegate
            {
                instrument.AcMode = mode.SelectedIndex == 1;
                if (changed != null) changed(instrument);
                if (rerun != null) rerun();
            };
            model.Text = SchematicInstrument.Model(instrument.EffectiveKind) + " · 由真实 ngspice 网表求解";
        }

        internal void SetBusy(bool busy) { run.Enabled = !busy; }

        internal void ShowResult(Simulation result, Signal signal, string destination, string message, string note, WaveformStatistics stats)
        {
            target.Text = destination + (note == null ? "" : " · " + note);
            if (signal == null)
            {
                value.Text = "—";
                secondary.Text = result == null ? "运行后显示读数" : "该接线没有可用读数";
            }
            else if (stats != null && instrument.AcMode)
            {
                value.Text = InstrumentFormat.Compact(stats.Rms, signal.Unit) + " RMS";
                secondary.Text = "峰值 " + InstrumentFormat.Compact(stats.Maximum, signal.Unit) +
                    " · 峰峰 " + InstrumentFormat.Compact(stats.PeakToPeak, signal.Unit) +
                    " · 频率 " + (Circuit.Finite(stats.FrequencyHz) ? InstrumentFormat.Compact(stats.FrequencyHz, "Hz") : "周期不足") +
                    " · 平均 " + InstrumentFormat.Compact(stats.Mean, signal.Unit);
            }
            else
            {
                value.Text = InstrumentFormat.Reading(SimulationProbes.ReadValue(result, signal), signal.Unit);
                secondary.Text = "直流读数 · 符号为 V+ − V− 或 I+ → I−";
            }
            source.Text = message;
        }

        private static Label ScopeViewReadout(Color color, string name)
        {
            return new Label { AutoSize = true, ForeColor = color, Font = Theme.Small, AccessibleName = name,
                Margin = new Padding(4, 6, 9, 2), TextAlign = ContentAlignment.MiddleLeft };
        }
    }
}
