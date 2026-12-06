using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal enum InstrumentInput { ScopeA, ScopeB, Meter }

    internal sealed class InstrumentTerminal
    {
        internal readonly string Id;
        internal readonly int Pin;

        internal InstrumentTerminal(string id, int pin) { Id = id; Pin = pin; }

        internal string Resolve(Project project)
        {
            string net;
            return SchematicConnections.Resolve(project).TryGetValue(new SchematicTerminal(Id, Pin), out net) ? net : null;
        }
    }

    internal sealed class VoltageLeads
    {
        internal InstrumentTerminal Positive, Reference;

        internal void Clear() { Positive = Reference = null; }

        internal Signal Read(Project project, Simulation simulation, out string target)
        {
            var positive = Positive == null ? null : Positive.Resolve(project);
            var reference = Reference == null ? "0" : Reference.Resolve(project);
            if (Positive == null) { target = "请接正端"; return null; }
            if (positive == null || reference == null) { target = "端子已移除，请重新绑定"; return null; }
            target = "V(" + positive + ") − V(" + reference + ")";
            if (simulation == null) return null;
            return reference == "0" ? SimulationProbes.Voltage(simulation, positive) :
                SimulationProbes.Difference(simulation, positive, reference);
        }
    }

    internal sealed class ScopeView : UserControl
    {
        private static readonly double[] Ranges = { 0, 0.01, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000 };
        private readonly Waveform chart = new Waveform { AccessibleName = "双通道示波器波形" };
        private readonly UiPicker rangeA = RangePicker("A");
        private readonly UiPicker rangeB = RangePicker("B");
        private readonly Label connectionA = Readout(Theme.TraceA, "A 通道连接");
        private readonly Label connectionB = Readout(Theme.TraceB, "B 通道连接");
        private readonly Label readingA = Readout(Theme.TraceA, "A 通道游标读数");
        private readonly Label readingB = Readout(Theme.TraceB, "B 通道游标读数");
        private readonly Label source = Readout(Theme.Muted, "示波器求解状态");
        private readonly UiNumeric cursor = new UiNumeric { Width = 110, Minimum = 0, Maximum = 1000000, Value = 1,
            DecimalPlaces = 6, Increment = 0.1M, AccessibleName = "时间游标（毫秒）" };
        private readonly UiButton run, settings, csv;
        private Simulation simulation;
        private Signal traceA, traceB;
        private string labelA, labelB;

        internal ScopeView(Action runScope, Action configure, Action clearA, Action clearB)
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Surface;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(10, 6, 10, 4) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            Controls.Add(layout);

            run = Workspace.Button("运行瞬态", "play", delegate { runScope(); }, true);
            settings = Workspace.Button("瞬态设置…", "settings", delegate { configure(); });
            csv = Workspace.Button("导出 CSV", "export", delegate { Export(); });
            layout.Controls.Add(Row(run, settings, csv, Workspace.BarLabel("时间游标 (ms)"), cursor, readingA, readingB), 0, 0);

            var channels = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
            channels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            channels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            channels.Controls.Add(Channel(connectionA, rangeA, clearA), 0, 0);
            channels.Controls.Add(Channel(connectionB, rangeB, clearB), 1, 0);
            layout.Controls.Add(channels, 0, 1);

            layout.Controls.Add(chart, 0, 2);
            source.Dock = DockStyle.Fill;
            source.Margin = new Padding(6, 0, 6, 0);
            layout.Controls.Add(source, 0, 3);

            rangeA.SelectedIndexChanged += delegate { RefreshChart(); };
            rangeB.SelectedIndexChanged += delegate { RefreshChart(); };
            cursor.ValueChanged += delegate { RefreshReadout(); };
            chart.CursorSelected += time => cursor.Value = Math.Round((decimal)(time * 1000), cursor.DecimalPlaces);
        }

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
            csv.Enabled = result != null && (a != null || b != null);
            RefreshChart();
        }

        internal void SetBusy(bool busy) { run.Enabled = settings.Enabled = !busy; }

        private void RefreshChart()
        {
            var a = Ranges[Math.Max(0, rangeA.SelectedIndex)];
            var b = Ranges[Math.Max(0, rangeB.SelectedIndex)];
            chart.SetScope(simulation == null ? null : simulation.Time, traceA, traceB,
                a == 0 ? (double?)null : a, b == 0 ? (double?)null : b, null);
            RefreshReadout();
        }

        private void RefreshReadout()
        {
            var seconds = (double)(cursor.Value / 1000m);
            var valid = simulation != null && simulation.Time.Count > 0 &&
                seconds >= simulation.Time[0] && seconds <= simulation.Time[simulation.Time.Count - 1];
            readingA.Text = CursorReading("A", traceA, valid, seconds);
            readingB.Text = CursorReading("B", traceB, valid, seconds);
            chart.SetScopeCursor(valid ? (double?)seconds : null);
        }

        private string CursorReading(string channel, Signal signal, bool inRange, double seconds)
        {
            if (signal == null) return channel + "  —";
            if (!inRange) return channel + "  超出时间范围";
            return channel + "  " + SimulationProbes.ReadValue(simulation, signal, seconds).ToString("G7", CultureInfo.InvariantCulture) + " V";
        }

        private void Export()
        {
            var result = simulation;
            var signals = new List<Signal>();
            if (traceA != null) signals.Add(new Signal { Name = labelA, Unit = traceA.Unit, Values = traceA.Values });
            if (traceB != null) signals.Add(new Signal { Name = labelB, Unit = traceB.Unit, Values = traceB.Values });
            if (result != null && signals.Count > 0) Results.ExportCsv(this, result, signals, "electroforge-scope.csv");
        }

        private static UiPicker RangePicker(string channel)
        {
            var picker = Workspace.Picker(new[] { "自动量程" }.Concat(Ranges.Skip(1)
                .Select(value => value.ToString("G4", CultureInfo.InvariantCulture) + " V/格")).ToArray());
            picker.Width = 97;
            picker.AccessibleName = channel + " 通道量程";
            return picker;
        }

        private static Control Channel(Label connection, UiPicker range, Action clear)
        {
            var strip = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
            strip.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var disconnect = Workspace.Button("断开", delegate { clear(); });
            disconnect.AccessibleName = "断开" + connection.AccessibleName;
            connection.AutoSize = false;
            connection.AutoEllipsis = true;
            connection.Dock = DockStyle.Fill;
            connection.Margin = new Padding(6, 1, 3, 1);
            strip.Controls.Add(connection, 0, 0);
            strip.Controls.Add(range, 1, 0);
            strip.Controls.Add(disconnect, 2, 0);
            return strip;
        }

        internal static Label Readout(Color color, string name)
        {
            return new Label { AutoSize = true, ForeColor = color, Font = Theme.Small, AccessibleName = name,
                Margin = new Padding(6, 6, 9, 2), TextAlign = ContentAlignment.MiddleLeft };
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
    }

    internal sealed class MeterView : UserControl
    {
        private readonly UiPicker mode = Workspace.Picker("直流电压 (V)", "直流电流 (A)");
        private readonly Label target = ScopeView.Readout(Theme.InkSoft, "万用表测量目标");
        private readonly Label value = ScopeView.Readout(Theme.Ink, "万用表读数");
        private readonly Label source = ScopeView.Readout(Theme.Muted, "万用表求解状态");
        private readonly UiButton run;

        internal event Action ModeChanged;
        internal bool CurrentMode { get { return mode.SelectedIndex == 1; } }

        internal MeterView(Action runMeter, Action clear)
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Surface;
            mode.Width = 164;
            mode.AccessibleName = "万用表模式";
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12, 8, 12, 6) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(layout);
            run = Workspace.Button("测量工作点", "play", delegate { runMeter(); }, true);
            layout.Controls.Add(ScopeView.Row(mode, run, Workspace.Button("断开探针", delegate { clear(); })), 0, 0);
            layout.Controls.Add(target, 0, 1);
            value.Font = Theme.Title;
            layout.Controls.Add(value, 0, 2);
            layout.Controls.Add(source, 0, 3);
            layout.Controls.Add(ScopeView.Readout(Theme.Muted, "万用表接线帮助"), 0, 4);
            layout.GetControlFromPosition(0, 4).Text = "右键端子接电压探针，或右键元件绑定支路电流。电流正向为元件正端流向负端。";
            mode.SelectedIndexChanged += delegate { if (ModeChanged != null) ModeChanged(); };
        }

        internal void SetMode(bool current) { mode.SelectedIndex = current ? 1 : 0; }
        internal void SetBusy(bool busy) { run.Enabled = !busy; }

        internal void ShowResult(Simulation result, Signal signal, string destination, string message)
        {
            target.Text = destination;
            var voltsOrAmps = signal == null ? 0 : SimulationProbes.ReadValue(result, signal);
            var milli = signal != null && signal.Unit == "A" && Math.Abs(voltsOrAmps) < 1;
            value.Text = signal == null ? "—" : (voltsOrAmps * (milli ? 1000 : 1)).ToString("G8", CultureInfo.InvariantCulture) +
                " " + (milli ? "mA" : signal.Unit);
            source.Text = message;
        }
    }
}
