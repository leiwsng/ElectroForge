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
        private readonly UiBusyOverlay busyOverlay = new UiBusyOverlay { Visible = false };
        private readonly UiPicker timebase, rangeA, rangeB, cursorChoice;
        private readonly UiNumeric cursorA, cursorB, timeOffset;
        private readonly Label connectionA = Readout(Theme.TraceA, "A 通道连接");
        private readonly Label connectionB = Readout(Theme.TraceB, "B 通道连接");
        private readonly Label delta = Readout(Theme.InkSoft, "双游标差值");
        private readonly Label statsA = Readout(Theme.TraceA, "A 通道统计");
        private readonly Label statsB = Readout(Theme.TraceB, "B 通道统计");
        private readonly Label windowHint = Readout(Theme.Warning, "当前窗口变化提示");
        private readonly Label source = Readout(Theme.Muted, "示波器求解状态");
        private readonly UiButton run, settings, csv, png, panLeft, panRight, fullRange, jumpChange;
        private readonly FlowLayoutPanel hintBanner;
        private Simulation simulation;
        private Signal traceA, traceB;
        private double? detectedChangeSeconds;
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
        internal string WindowHintText { get { return hintBanner != null && hintBanner.Visible ? windowHint.Text : ""; } }
        internal double ScopeStartSeconds { get { return chart.ScopeStart(); } }
        internal double ScopeEndSeconds { get { return chart.ScopeEnd(); } }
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

        internal void SetTimeOffsetSeconds(double seconds)
        {
            var milliseconds = Math.Max(0m, (decimal)seconds * 1000m);
            timeOffset.Value = Math.Max(timeOffset.Minimum, Math.Min(timeOffset.Maximum, milliseconds));
        }

        internal void ResetToFullRange()
        {
            quiet = true;
            try
            {
                timebase.SelectedIndex = 0;
                timeOffset.Value = 0;
                instrument.TimebaseMsPerDiv = 0;
                instrument.TimeOffsetSeconds = 0;
            }
            finally { quiet = false; }
            Persist();
        }

        internal bool JumpToFirstChange()
        {
            if (!detectedChangeSeconds.HasValue || simulation == null || simulation.Time == null || simulation.Time.Count < 2)
                return false;
            var division = MillisecondsPerDivision[Math.Max(0, timebase.SelectedIndex)];
            if (division <= 0) return false;
            var span = division * 4 / 1000.0;
            var targetStart = Math.Max(simulation.Time[0], detectedChangeSeconds.Value - span * 0.25);
            SetTimeOffsetSeconds(targetStart - simulation.Time[0]);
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
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 9, Padding = new Padding(12, 8, 12, 6) };
            for (var row = 0; row < 5; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            timebase = Workspace.Picker(new[] { "全程" }.Concat(MillisecondsPerDivision.Skip(1)
                .Select(value => value.ToString("G4", CultureInfo.InvariantCulture) + " ms/格")).ToArray());
            timebase.AccessibleName = "示波器时基";
            timebase.Width = 118;
            timebase.SelectedIndex = InstrumentFormat.Nearest(MillisecondsPerDivision, instrument.TimebaseMsPerDiv);
            timeOffset = new UiNumeric
            {
                Width = 92,
                Minimum = 0,
                Maximum = 1000000,
                DecimalPlaces = 3,
                Increment = 0.5M,
                Value = Math.Max(0, Math.Min(1000000, (decimal)Math.Max(0, instrument.TimeOffsetSeconds) * 1000)),
                AccessibleName = "时间起点（毫秒）"
            };
            panLeft = Workspace.Button("◀", delegate { PanWindow(-1); });
            panLeft.AccessibleName = "向左平移时间窗口";
            panRight = Workspace.Button("▶", delegate { PanWindow(1); });
            panRight.AccessibleName = "向右平移时间窗口";
            fullRange = Workspace.Button("回到全程", delegate { ResetToFullRange(); });
            this.run = Workspace.Button("运行瞬态", "play", delegate { run(); }, true);
            settings = Workspace.Button("瞬态设置…", "settings", delegate { configure(); });
            csv = Workspace.Button("导出 CSV", "export", delegate { Export(); });
            png = Workspace.Button("导出波形 PNG", "export", delegate { ExportImage(); });
            var toolbar = Row(this.run, settings, csv, png, Workspace.BarLabel("时基"), timebase,
                Workspace.BarLabel("起点(ms)"), panLeft, timeOffset, panRight, fullRange);
            layout.Controls.Add(toolbar, 0, 0);

            rangeA = RangePicker("A", instrument.RangeA);
            rangeB = RangePicker("B", instrument.RangeB);
            layout.Controls.Add(Channel(connectionA, rangeA), 0, 1);
            layout.Controls.Add(Channel(connectionB, rangeB), 0, 2);

            cursorChoice = Workspace.Picker("游标 A", "游标 B");
            cursorChoice.Width = 122;
            cursorChoice.AccessibleName = "当前游标";
            cursorA = CursorBox("游标 A（毫秒）", instrument.CursorSeconds);
            cursorB = CursorBox("游标 B（毫秒）", instrument.Cursor2Seconds);
            layout.Controls.Add(Row(Workspace.BarLabel("双游标"), cursorChoice,
                Workspace.BarLabel("A"), cursorA, Workspace.BarLabel("B"), cursorB, delta), 0, 3);

            jumpChange = Workspace.Button("跳到变化", delegate { JumpToFirstChange(); });
            var jumpFull = Workspace.Button("回到全程", delegate { ResetToFullRange(); });
            hintBanner = Row(windowHint, jumpChange, jumpFull);
            hintBanner.Visible = false;
            hintBanner.BackColor = Theme.SurfaceAlt;
            hintBanner.Padding = new Padding(6, 2, 6, 2);
            layout.Controls.Add(hintBanner, 0, 4);

            var chartHost = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Theme.Surface };
            chartHost.Controls.Add(chart);
            chartHost.Controls.Add(busyOverlay);
            busyOverlay.BringToFront();
            layout.Controls.Add(chartHost, 0, 5);
            var measurements = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, AutoSize = true, Margin = Padding.Empty };
            measurements.Controls.Add(statsA, 0, 0);
            measurements.Controls.Add(statsB, 0, 1);
            measurements.Visible = false;
            var statistics = new UiCheck { Text = "通道统计", AutoSize = true, Switch = true };
            statistics.CheckedChanged += delegate { measurements.Visible = statistics.Checked; };
            toolbar.Controls.Add(statistics);
            layout.Controls.Add(measurements, 0, 6);
            source.Dock = DockStyle.Fill;
            layout.Controls.Add(source, 0, 7);
            timebase.SelectedIndexChanged += delegate
            {
                if (quiet) return;
                instrument.TimebaseMsPerDiv = MillisecondsPerDivision[Math.Max(0, timebase.SelectedIndex)];
                if (instrument.TimebaseMsPerDiv <= 0)
                {
                    quiet = true;
                    try { timeOffset.Value = 0; }
                    finally { quiet = false; }
                    instrument.TimeOffsetSeconds = 0;
                }
                Persist();
            };
            timeOffset.ValueChanged += delegate
            {
                if (quiet) return;
                instrument.TimeOffsetSeconds = (double)(timeOffset.Value / 1000m);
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

        internal void SetBusy(bool busy)
        {
            run.Enabled = settings.Enabled = !busy;
            if (busy) busyOverlay.Start("正在运行瞬态仿真…", "ngspice 正在计算示波器通道波形");
            else busyOverlay.Stop();
        }

        private Project sourceProject;
        internal void ShowResult(Simulation result, Signal a, Signal b, string aTarget, string bTarget, string message, Project project = null)
        {
            sourceProject = project;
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

        private void PanWindow(int divisions)
        {
            var division = MillisecondsPerDivision[Math.Max(0, timebase.SelectedIndex)];
            if (division <= 0) return;
            var next = timeOffset.Value + (decimal)(division * divisions);
            timeOffset.Value = Math.Max(timeOffset.Minimum, Math.Min(timeOffset.Maximum, next));
        }

        private void RefreshChart()
        {
            var a = Ranges[Math.Max(0, rangeA.SelectedIndex)];
            var b = Ranges[Math.Max(0, rangeB.SelectedIndex)];
            var division = MillisecondsPerDivision[Math.Max(0, timebase.SelectedIndex)];
            var span = division == 0 ? (double?)null : division * 4 / 1000.0;
            var fixedTimebase = span.HasValue;
            double maxOffsetSeconds = 0;
            if (fixedTimebase && simulation != null && simulation.Time != null && simulation.Time.Count >= 2)
                maxOffsetSeconds = Math.Max(0, simulation.Time[simulation.Time.Count - 1] - simulation.Time[0] - span.Value);
            quiet = true;
            try
            {
                var maxOffsetMs = fixedTimebase ? (decimal)(maxOffsetSeconds * 1000.0) : 0m;
                if (timeOffset.Maximum != Math.Max(0m, maxOffsetMs))
                    timeOffset.Maximum = Math.Max(0m, maxOffsetMs);
                var clampedMs = Math.Max(0m, Math.Min(timeOffset.Maximum, (decimal)Math.Max(0, instrument.TimeOffsetSeconds) * 1000m));
                if (timeOffset.Value != clampedMs) timeOffset.Value = clampedMs;
                instrument.TimeOffsetSeconds = fixedTimebase ? (double)(clampedMs / 1000m) : 0;
                timeOffset.Increment = fixedTimebase ? Math.Max(0.01m, (decimal)division * 0.5m) : 0.5m;
                timeOffset.Enabled = fixedTimebase && maxOffsetSeconds > 0;
                panLeft.Enabled = fixedTimebase && timeOffset.Value > timeOffset.Minimum;
                panRight.Enabled = fixedTimebase && timeOffset.Value < timeOffset.Maximum;
                fullRange.Enabled = fixedTimebase;
            }
            finally { quiet = false; }
            chart.SetScope(simulation == null ? null : simulation.Time, traceA, traceB,
                a == 0 ? (double?)null : a, b == 0 ? (double?)null : b,
                span, instrument.TimeOffsetSeconds);
            UpdateWindowHint(fixedTimebase);
            RefreshReadout();
        }

        private void UpdateWindowHint(bool fixedTimebase)
        {
            detectedChangeSeconds = null;
            if (!fixedTimebase || simulation == null || simulation.Time == null || simulation.Time.Count < 2 ||
                (traceA == null && traceB == null))
            {
                hintBanner.Visible = false;
                return;
            }
            var start = chart.ScopeStart();
            var end = chart.ScopeEnd();
            var windowFlat = true;
            var fullHasVariation = false;
            double? earliestChange = null;
            foreach (var trace in new[] { traceA, traceB })
            {
                if (trace == null || trace.Values == null || trace.Values.Count != simulation.Time.Count) continue;
                var full = SignalMetrics.Analyze(simulation.Time, trace);
                var window = SignalMetrics.Analyze(simulation.Time, trace, start, end);
                if (!Circuit.Finite(full.PeakToPeak) || !Circuit.Finite(window.PeakToPeak)) continue;
                var flatThreshold = Math.Max(1e-6, full.PeakToPeak * 1e-3);
                if (full.PeakToPeak > flatThreshold * 5) fullHasVariation = true;
                if (window.PeakToPeak > flatThreshold) windowFlat = false;
                if (full.PeakToPeak > flatThreshold * 5)
                {
                    var baseline = trace.Values[0];
                    for (var i = 1; i < trace.Values.Count; i++)
                    {
                        if (Math.Abs(trace.Values[i] - baseline) > flatThreshold)
                        {
                            if (!earliestChange.HasValue || simulation.Time[i] < earliestChange.Value)
                                earliestChange = simulation.Time[i];
                            break;
                        }
                    }
                }
            }
            if (windowFlat && fullHasVariation)
            {
                detectedChangeSeconds = earliestChange;
                var rangeText = (start * 1000).ToString("G4", CultureInfo.InvariantCulture) + "–" +
                    (end * 1000).ToString("G4", CultureInfo.InvariantCulture) + " ms";
                var changeText = earliestChange.HasValue
                    ? "，全时程变化始于约 " + (earliestChange.Value * 1000).ToString("G4", CultureInfo.InvariantCulture) + " ms"
                    : "";
                windowHint.Text = "当前窗口无变化（" + rangeText + " 内基本平直" + changeText + "）";
                jumpChange.Visible = earliestChange.HasValue;
                hintBanner.Visible = true;
            }
            else
            {
                hintBanner.Visible = false;
            }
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
                connectionA.Text = traceA == null ? labelA : "A  " + CanvasReadingA + "  @ " +
                    (secondsA * 1000).ToString("G5", CultureInfo.InvariantCulture) + " ms    " + labelA.Substring(4);
                connectionB.Text = traceB == null ? labelB : "B  " + CanvasReadingB + "  @ " +
                    (secondsB * 1000).ToString("G5", CultureInfo.InvariantCulture) + " ms    " + labelB.Substring(4);
                var phaseDiff = simulation == null || traceA == null || traceB == null
                    ? double.NaN
                    : SignalMetrics.PhaseDifferenceDegrees(simulation.Time, traceA, traceB, chart.ScopeStart(), chart.ScopeEnd());
                var phaseText = Circuit.Finite(phaseDiff)
                    ? " · 相位差(B−A) " + phaseDiff.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "°" +
                      (Math.Abs(phaseDiff) < 0.5 ? "（同相）" : phaseDiff > 0 ? "（B超前）" : "（B滞后）")
                    : "";
                if (readingA.HasValue && readingB.HasValue)
                    delta.Text = "Δt " + ((secondsB - secondsA) * 1000).ToString("G5", CultureInfo.InvariantCulture) +
                        " ms · ΔV " + (readingB.Value - readingA.Value).ToString("G5", CultureInfo.InvariantCulture) + " V" + phaseText;
                else
                    delta.Text = "双游标：在波形上单击设置选中的游标" + phaseText;
                statsA.Text = Statistics(traceA);
                statsB.Text = Statistics(traceB);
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

        private string Statistics(Signal signal)
        {
            var prefix = signal == null ? "—" : signal == traceA ? "A" : "B";
            if (simulation == null) return prefix + "  统计待重算";
            if (signal == null) return prefix + "  未接线";
            var stats = SignalMetrics.Analyze(simulation.Time, signal, chart.ScopeStart(), chart.ScopeEnd());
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
            if (simulation == null || (traceA == null && traceB == null)) return;
            using (var dialog = new SaveFileDialog { Filter = "CSV 文件 (*.csv)|*.csv", DefaultExt = "csv", FileName = "electroforge-scope.csv" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { ExportTo(dialog.FileName); }
                catch (Exception error) { MessageBox.Show(this, error.Message, "CSV 导出失败"); }
            }
        }

        internal string ExportTo(string csvPath)
        {
            var result = simulation;
            var signals = new List<Signal>();
            if (traceA != null) signals.Add(new Signal { Name = labelA, Unit = traceA.Unit, Values = traceA.Values });
            if (traceB != null) signals.Add(new Signal { Name = labelB, Unit = traceB.Unit, Values = traceB.Values });
            if (result == null || signals.Count == 0)
                throw new InvalidOperationException("没有可导出的示波器波形。");
            var division = MillisecondsPerDivision[Math.Max(0, timebase.SelectedIndex)];
            var extraNotes = new List<string>();
            if (division > 0 && result.Analysis == "tran" && result.Time != null && result.Time.Count >= 2)
            {
                var start = chart.ScopeStart();
                var end = chart.ScopeEnd();
                List<Signal> sliced;
                result = MeasurementExport.SliceTransient(result, signals, start, end, out sliced);
                signals = sliced;
                extraNotes.Add("示波器显示窗口: " + (start * 1000).ToString("G5", CultureInfo.InvariantCulture) + " ms ～ " +
                    (end * 1000).ToString("G5", CultureInfo.InvariantCulture) + " ms（固定时基 " +
                    division.ToString("G4", CultureInfo.InvariantCulture) + " ms/格）");
            }
            return MeasurementExport.WriteCsvWithNotes(csvPath, result, signals,
                new MeasurementExportMetadata
                {
                    Project = sourceProject,
                    SourceLabel = "虚拟示波器",
                    ReferenceSummary = labelA + "；" + labelB,
                    ExtraNotes = extraNotes
                });
        }

        private void ExportImage()
        {
            if (simulation == null || (traceA == null && traceB == null)) return;
            using (var save = new SaveFileDialog { Filter = "PNG 图片 (*.png)|*.png", FileName = "electroforge-scope.png" })
                if (save.ShowDialog(this) == DialogResult.OK)
                    ExportImageTo(save.FileName);
        }

        internal void ExportImageTo(string pngPath)
        {
            if (simulation == null || (traceA == null && traceB == null)) return;
            chart.ExportPng(pngPath);
        }

        internal static Label Readout(Color color, string name)
        {
            return new Label { AutoSize = true, ForeColor = color, Font = Theme.Small, AccessibleName = name,
                Margin = new Padding(6, 8, 9, 2), TextAlign = ContentAlignment.MiddleLeft };
        }

        internal static void MeterLayout(Control host, Control toolbar, Label target, Label digits,
            Label secondary, Label source, string wiring)
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Padding = new Padding(16, 12, 16, 12), AutoScroll = true };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var row = 0; row < 5; row++)
                layout.RowStyles.Add(row == 2 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            var help = Workspace.Button("接线说明", delegate {
                MessageBox.Show(host, wiring, "接线说明", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
            toolbar.Controls.Add(help);
            layout.Controls.Add(toolbar, 0, 0);
            target.Font = Theme.BodyBold;
            layout.Controls.Add(target, 0, 1);
            digits.AutoSize = false;
            digits.MinimumSize = new Size(0, 72);
            digits.Dock = DockStyle.Fill;
            digits.TextAlign = ContentAlignment.MiddleCenter;
            digits.BackColor = Theme.SurfaceAlt;
            digits.Margin = new Padding(0, 10, 0, 4);
            layout.Controls.Add(digits, 0, 2);
            secondary.ForeColor = Theme.InkSoft;
            layout.Controls.Add(secondary, 0, 3);
            layout.Controls.Add(source, 0, 4);
            host.Controls.Add(layout);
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
            connection.Font = Theme.BodyBold;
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
            mode = Workspace.Picker("直流工作点", "交流有效值");
            mode.Width = 164;
            mode.AccessibleName = "表计测量模式";
            mode.SelectedIndex = instrument.AcMode ? 1 : 0;
            this.run = Workspace.Button("测量", "play", delegate { run(); }, true);
            var settings = Workspace.Button("仿真设置…", "settings", delegate { configure(); });
            var digits = new Font("Consolas", 28f, FontStyle.Bold);
            value.Font = digits;
            value.Disposed += delegate { digits.Dispose(); };
            value.ForeColor = Theme.Teal;
            value.Text = "—";
            ScopePanel.MeterLayout(this, ScopePanel.Row(mode, this.run, settings), target, value, secondary, source,
                instrument.EffectiveKind == SchematicInstrument.Voltmeter
                    ? "电压表并联在被测两点之间，内阻 10 MΩ。显示 V+ 相对 V− 的电压。"
                    : "断开支路后串入电流表，采样电阻 100 mΩ。由 I+ 流向 I− 为正。");
            mode.SelectedIndexChanged += delegate
            {
                instrument.AcMode = mode.SelectedIndex == 1;
                if (changed != null) changed(instrument);
                if (rerun != null) rerun();
            };
        }

        internal void SetBusy(bool busy) { run.Enabled = !busy; }

        internal void ShowResult(Simulation result, Signal signal, string destination, string message, string note, WaveformStatistics stats)
        {
            target.Text = signal == null && note != null ? destination + " · " + note : destination;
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
                secondary.Text = instrument.EffectiveKind == SchematicInstrument.Voltmeter ? "直流电压 · V+ − V−" : "直流电流 · I+ → I−";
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
