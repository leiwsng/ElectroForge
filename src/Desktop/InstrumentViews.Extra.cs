using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    /// <summary>Panel for a placed Function Generator (sine / square / triangle).</summary>
    internal sealed class FunctionGeneratorPanel : UserControl
    {
        private static readonly string[] WaveCodes = { SchematicInstrument.WaveSine, SchematicInstrument.WaveSquare, SchematicInstrument.WaveTriangle };
        private static readonly string[] WaveNames = { "正弦波 (SIN)", "方波 (PULSE)", "三角波 (TRI)" };
        private SchematicInstrument instrument;
        private readonly Action<SchematicInstrument> changed;
        private readonly UiPicker waveform;
        private readonly UiNumeric amplitude, frequency, offset, duty;
        private readonly Panel preview = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Canvas };
        private readonly Label target = ScopePanel.Readout(Theme.InkSoft, "信号发生器连接");
        private readonly Label source = ScopePanel.Readout(Theme.Muted, "信号发生器状态");
        private readonly UiButton run;

        internal SchematicInstrument Instrument { get { return instrument; } set { instrument = value; } }

        internal FunctionGeneratorPanel(SchematicInstrument instrument, Action<SchematicInstrument> changed, Action run, Action configure)
        {
            this.instrument = instrument;
            this.changed = changed;
            Dock = DockStyle.Fill;
            BackColor = Theme.Surface;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(14, 10, 14, 8) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            waveform = Workspace.Picker(WaveNames);
            waveform.Width = 148;
            waveform.SelectedIndex = Math.Max(0, Array.IndexOf(WaveCodes, instrument.EffectiveWaveform));
            this.run = Workspace.Button("运行瞬态", "play", delegate { run(); }, true);
            var settings = Workspace.Button("瞬态设置…", "settings", delegate { configure(); });
            layout.Controls.Add(ScopePanel.Row(Workspace.BarLabel("波形"), waveform, this.run, settings), 0, 0);

            amplitude = NumBox("峰值幅值 (Vpk)", 0.001M, 1000M, 3, 0.5M, (decimal)instrument.EffectiveAmplitude);
            frequency = NumBox("频率 (Hz)", 0.01M, 10000000M, 2, 100M, (decimal)instrument.EffectiveFrequencyHz);
            offset = NumBox("直流偏置 (V)", -1000M, 1000M, 3, 0.5M, (decimal)instrument.OffsetVolts);
            duty = NumBox("占空比 / 对称度 (%)", 5M, 95M, 1, 5M, (decimal)instrument.EffectiveDutyPercent);
            layout.Controls.Add(ScopePanel.Row(
                Workspace.BarLabel("幅值 (Vpk)"), amplitude,
                Workspace.BarLabel("频率 (Hz)"), frequency,
                Workspace.BarLabel("偏置 (V)"), offset,
                Workspace.BarLabel("占空比 (%)"), duty), 0, 1);

            target.Dock = DockStyle.Fill;
            layout.Controls.Add(target, 0, 2);

            layout.Controls.Add(new Label
            {
                Text = "接线：OUT+ 接信号输入端，OUT− 接参考端（悬空时自动对地 GND）。修改参数后点击「运行瞬态」即时注入真实 ngspice 网表。",
                ForeColor = Theme.Muted, Font = Theme.Small, AutoSize = true, Margin = new Padding(4, 2, 4, 6)
            }, 0, 3);

            preview.Paint += PaintPreview;
            layout.Controls.Add(preview, 0, 4);
            source.Dock = DockStyle.Fill;
            layout.Controls.Add(source, 0, 5);

            waveform.SelectedIndexChanged += delegate { ApplyInputs(); };
            amplitude.ValueChanged += delegate { ApplyInputs(); };
            frequency.ValueChanged += delegate { ApplyInputs(); };
            offset.ValueChanged += delegate { ApplyInputs(); };
            duty.ValueChanged += delegate { ApplyInputs(); };
            UpdateDutyEnabled();
        }

        private static UiNumeric NumBox(string name, decimal min, decimal max, int decimals, decimal inc, decimal value)
        {
            return new UiNumeric
            {
                AccessibleName = name, Width = 96, Minimum = min, Maximum = max,
                DecimalPlaces = decimals, Increment = inc, Value = Math.Max(min, Math.Min(max, value))
            };
        }

        private void UpdateDutyEnabled()
        {
            duty.Enabled = waveform.SelectedIndex != 0;
        }

        private void ApplyInputs()
        {
            instrument.Waveform = WaveCodes[Math.Max(0, waveform.SelectedIndex)];
            instrument.Amplitude = (double)amplitude.Value;
            instrument.FrequencyHz = (double)frequency.Value;
            instrument.OffsetVolts = (double)offset.Value;
            instrument.DutyPercent = (double)duty.Value;
            UpdateDutyEnabled();
            preview.Invalidate();
            if (changed != null) changed(instrument);
        }

        internal void SetBusy(bool busy) { run.Enabled = !busy; }

        internal void ShowStatus(string connection, string status)
        {
            target.Text = connection;
            source.Text = status;
            preview.Invalidate();
        }

        private void PaintPreview(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Canvas);
            var box = new Rectangle(12, 12, Math.Max(40, preview.Width - 24), Math.Max(40, preview.Height - 24));
            Theme.StrokeRounded(g, box, 6, Theme.Border);
            var midY = box.Top + box.Height / 2f;
            using (var grid = new Pen(Theme.ChartGrid) { DashStyle = DashStyle.Dash })
                g.DrawLine(grid, box.Left + 8, midY, box.Right - 8, midY);
            var wave = instrument.EffectiveWaveform;
            var d = instrument.EffectiveDutyPercent / 100.0;
            var points = new List<PointF>();
            var samples = 180;
            var ampPx = box.Height * 0.34f;
            for (var i = 0; i <= samples; i++)
            {
                var t = (double)i / samples * 2.0; // 2 cycles
                var phase = t - Math.Floor(t);
                double yNorm;
                if (wave == SchematicInstrument.WaveSine) yNorm = Math.Sin(2 * Math.PI * phase);
                else if (wave == SchematicInstrument.WaveSquare) yNorm = phase < d ? 1.0 : -1.0;
                else yNorm = phase < d ? -1.0 + 2.0 * (phase / Math.Max(0.01, d)) : 1.0 - 2.0 * ((phase - d) / Math.Max(0.01, 1.0 - d));
                var x = box.Left + 12 + (float)i / samples * (box.Width - 24);
                var y = midY - (float)(yNorm * ampPx);
                points.Add(new PointF(x, y));
            }
            using (var pen = new Pen(Theme.TraceA, 2.2f))
                g.DrawLines(pen, points.ToArray());
            var summary = WaveNames[Math.Max(0, Array.IndexOf(WaveCodes, wave))] + " · " +
                InstrumentFormat.Compact(instrument.EffectiveAmplitude, "Vpk") + " · " +
                InstrumentFormat.Compact(instrument.EffectiveFrequencyHz, "Hz") +
                (Math.Abs(instrument.OffsetVolts) > 1e-9 ? " · 偏置 " + InstrumentFormat.Compact(instrument.OffsetVolts, "V") : "");
            Theme.Label(g, summary, Theme.SmallBold, new Rectangle(box.Left + 12, box.Top + 6, box.Width - 24, 20),
                Theme.InkSoft, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>Unified Digital Multimeter panel (DC V, AC V, DC I, AC I, Resistance Ω).</summary>
    internal sealed class MultimeterPanel : UserControl
    {
        private static readonly string[] ModeCodes = {
            SchematicInstrument.ModeDcV, SchematicInstrument.ModeAcV,
            SchematicInstrument.ModeDcI, SchematicInstrument.ModeAcI, SchematicInstrument.ModeOhm
        };
        private static readonly string[] ModeLabels = { "直流电压 (DC V)", "交流电压 (AC Vrms)", "直流电流 (DC I)", "交流电流 (AC Irms)", "电阻 (Ω)" };
        private SchematicInstrument instrument;
        private readonly Action<SchematicInstrument> changed;
        private readonly Action rerun;
        private readonly UiPicker mode;
        private readonly Label target = ScopePanel.Readout(Theme.InkSoft, "万用表测量目标");
        private readonly Label value = new Label { AutoSize = true, Font = new Font("Consolas", 26f, FontStyle.Bold), ForeColor = Theme.Teal, Margin = new Padding(6, 12, 6, 8) };
        private readonly Label secondary = ScopePanel.Readout(Theme.Muted, "万用表附加信息");
        private readonly Label source = ScopePanel.Readout(Theme.Muted, "万用表求解状态");
        private readonly UiButton run;

        internal SchematicInstrument Instrument { get { return instrument; } set { instrument = value; } }

        internal MultimeterPanel(SchematicInstrument instrument, Action<SchematicInstrument> changed, Action run, Action configure)
        {
            this.instrument = instrument;
            this.changed = changed;
            this.rerun = run;
            Dock = DockStyle.Fill;
            BackColor = Theme.Surface;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(14, 10, 14, 8) };
            for (var i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            mode = Workspace.Picker(ModeLabels);
            mode.Width = 172;
            mode.SelectedIndex = Math.Max(0, Array.IndexOf(ModeCodes, instrument.EffectiveMeterMode));
            this.run = Workspace.Button("测量", "play", delegate { run(); }, true);
            var settings = Workspace.Button("仿真设置…", "settings", delegate { configure(); });
            layout.Controls.Add(ScopePanel.Row(Workspace.BarLabel("档位"), mode, this.run, settings), 0, 0);

            target.Dock = DockStyle.Fill;
            layout.Controls.Add(target, 0, 1);
            value.Text = "—";
            layout.Controls.Add(value, 0, 2);
            layout.Controls.Add(secondary, 0, 3);
            layout.Controls.Add(new Label
            {
                Text = "接线规范：\n• 电压档 (DC/AC V)：并联到待测两点，内阻 10 MΩ。\n" +
                       "• 电流档 (DC/AC I)：串联接入支路，采样电阻 100 mΩ，正方向 + → −。\n" +
                       "• 电阻档 (Ω)：注入 1 mA 恒流并自动扣除 10 MΩ 保护并联电阻，测无源网络阻值。",
                ForeColor = Theme.Muted, Font = Theme.Small, AutoSize = true, Margin = new Padding(6, 10, 6, 4)
            }, 0, 4);
            source.Dock = DockStyle.Fill;
            layout.Controls.Add(source, 0, 5);

            mode.SelectedIndexChanged += delegate
            {
                instrument.MeterMode = ModeCodes[Math.Max(0, mode.SelectedIndex)];
                if (changed != null) changed(instrument);
                if (rerun != null) rerun();
            };
        }

        internal void SetBusy(bool busy) { run.Enabled = !busy; }

        internal void ShowResult(bool hasValue, double reading, string unit, string destination, string status, string note, WaveformStatistics stats)
        {
            target.Text = destination + (string.IsNullOrEmpty(note) ? "" : " · " + note);
            if (!hasValue)
            {
                value.Text = "—";
                secondary.Text = "暂无读数";
            }
            else if (double.IsPositiveInfinity(reading))
            {
                value.Text = "OL (开路)";
                secondary.Text = "超过 10 MΩ 量程";
            }
            else
            {
                value.Text = unit == "Ω" ? InstrumentFormat.Compact(reading, "Ω") : InstrumentFormat.Reading(reading, unit);
                if (stats != null)
                {
                    var f = Circuit.Finite(stats.FrequencyHz) ? InstrumentFormat.Compact(stats.FrequencyHz, "Hz") : "周期不足";
                    secondary.Text = "峰峰值 " + InstrumentFormat.Compact(stats.PeakToPeak, unit) +
                        " · 平均值 " + InstrumentFormat.Compact(stats.Mean, unit) + " · 频率 " + f;
                }
                else secondary.Text = "直流稳态值（真实 ngspice 求解）";
            }
            source.Text = status;
        }
    }

    /// <summary>Panel for a placed 4-terminal Bode Plotter (Magnitude dB + Phase ° vs log frequency).</summary>
    internal sealed class BodePanel : UserControl
    {
        private SchematicInstrument instrument;
        private readonly Waveform magChart = new Waveform { AccessibleName = "波特图幅频响应" };
        private readonly Waveform phaseChart = new Waveform { AccessibleName = "波特图相频响应" };
        private readonly Label target = ScopePanel.Readout(Theme.InkSoft, "波特图仪连接");
        private readonly Label metrics = ScopePanel.Readout(Theme.TraceA, "波特图关键指标");
        private readonly Label source = ScopePanel.Readout(Theme.Muted, "波特图求解状态");
        private readonly UiButton run, csv;
        private Simulation lastSimulation;
        private BodeReading lastBode;

        internal SchematicInstrument Instrument { get { return instrument; } set { instrument = value; } }

        internal BodePanel(SchematicInstrument instrument, Action run, Action configure)
        {
            this.instrument = instrument;
            Dock = DockStyle.Fill;
            BackColor = Theme.Surface;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(12, 8, 12, 6) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            this.run = Workspace.Button("运行交流扫频", "play", delegate { run(); }, true);
            var settings = Workspace.Button("扫频设置…", "settings", delegate { configure(); });
            csv = Workspace.Button("导出 CSV", "export", delegate { Export(); });
            csv.Enabled = false;
            layout.Controls.Add(ScopePanel.Row(this.run, settings, csv, Workspace.BarLabel("四端交流传递函数 H(f) = Vout / Vin")), 0, 0);
            target.Dock = DockStyle.Fill;
            layout.Controls.Add(target, 0, 1);
            metrics.Dock = DockStyle.Fill;
            layout.Controls.Add(metrics, 0, 2);
            magChart.SetAxis("频率 (Hz)", true);
            phaseChart.SetAxis("频率 (Hz)", true);
            layout.Controls.Add(magChart, 0, 3);
            layout.Controls.Add(phaseChart, 0, 4);
            source.Dock = DockStyle.Fill;
            layout.Controls.Add(source, 0, 5);
        }

        internal void SetBusy(bool busy) { run.Enabled = !busy; }

        internal void ShowResult(Simulation result, BodeReading reading, string destination, string status)
        {
            lastSimulation = result;
            lastBode = reading;
            target.Text = destination;
            source.Text = status;
            csv.Enabled = result != null && reading != null;
            if (reading == null)
            {
                metrics.Text = "峰值增益 — · 低频增益 — · −3 dB 截止频率 —";
                magChart.SetSignal(null, null, null);
                phaseChart.SetSignal(null, null, null);
                return;
            }
            var fc = Circuit.Finite(reading.CutoffFrequencyHz) ? InstrumentFormat.Compact(reading.CutoffFrequencyHz, "Hz") : "未在当前频段内";
            metrics.Text = "峰值增益 " + reading.PeakGainDb.ToString("F2", CultureInfo.InvariantCulture) + " dB · 低频增益 " +
                reading.LowFrequencyGainDb.ToString("F2", CultureInfo.InvariantCulture) + " dB · −3 dB 截止频率 " + fc;
            magChart.SetSignal(reading.FrequencyHz, reading.MagnitudeDb, null);
            phaseChart.SetSignal(reading.FrequencyHz, reading.PhaseDegrees, null);
        }

        private void Export()
        {
            if (lastSimulation == null || lastBode == null) return;
            Results.ExportCsv(this, lastSimulation, new List<Signal> { lastBode.MagnitudeDb, lastBode.PhaseDegrees }, "electroforge-bode.csv");
        }
    }

    /// <summary>Panel for a placed 4-terminal Wattmeter (P, S, Q, PF, V, I).</summary>
    internal sealed class WattmeterPanel : UserControl
    {
        private SchematicInstrument instrument;
        private readonly Action<SchematicInstrument> changed;
        private readonly Action rerun;
        private readonly UiPicker mode;
        private readonly Label target = ScopePanel.Readout(Theme.InkSoft, "功率表连接");
        private readonly Label powerValue = new Label { AutoSize = true, Font = new Font("Consolas", 26f, FontStyle.Bold), ForeColor = Theme.TraceA, Margin = new Padding(6, 12, 6, 8) };
        private readonly Label details = ScopePanel.Readout(Theme.InkSoft, "功率分项读数");
        private readonly Label source = ScopePanel.Readout(Theme.Muted, "功率表状态");
        private readonly UiButton run;

        internal SchematicInstrument Instrument { get { return instrument; } set { instrument = value; } }

        internal WattmeterPanel(SchematicInstrument instrument, Action<SchematicInstrument> changed, Action run, Action configure)
        {
            this.instrument = instrument;
            this.changed = changed;
            this.rerun = run;
            Dock = DockStyle.Fill;
            BackColor = Theme.Surface;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(14, 10, 14, 8) };
            for (var i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            mode = Workspace.Picker("直流功率 (op)", "交流功率 (tran)");
            mode.Width = 148;
            mode.SelectedIndex = instrument.AcMode ? 1 : 0;
            this.run = Workspace.Button("测量功率", "play", delegate { run(); }, true);
            var settings = Workspace.Button("仿真设置…", "settings", delegate { configure(); });
            layout.Controls.Add(ScopePanel.Row(mode, this.run, settings), 0, 0);

            target.Dock = DockStyle.Fill;
            layout.Controls.Add(target, 0, 1);
            powerValue.Text = "—";
            layout.Controls.Add(powerValue, 0, 2);
            details.Font = Theme.Body;
            layout.Controls.Add(details, 0, 3);
            layout.Controls.Add(new Label
            {
                Text = "接线：V+/V− 并联在待测负载两端（V− 悬空默认对地 GND）；I+/I− 串入待测负载支路（电流从 I+ 流入、I− 流出为正吸收功率）。",
                ForeColor = Theme.Muted, Font = Theme.Small, AutoSize = true, Margin = new Padding(6, 10, 6, 4)
            }, 0, 4);
            source.Dock = DockStyle.Fill;
            layout.Controls.Add(source, 0, 5);

            mode.SelectedIndexChanged += delegate
            {
                instrument.AcMode = mode.SelectedIndex == 1;
                if (changed != null) changed(instrument);
                if (rerun != null) rerun();
            };
        }

        internal void SetBusy(bool busy) { run.Enabled = !busy; }

        internal void ShowResult(WattmeterReading reading, string destination, string status, string note)
        {
            target.Text = destination + (string.IsNullOrEmpty(note) ? "" : " · " + note);
            if (reading == null)
            {
                powerValue.Text = "—";
                details.Text = "V = — · I = — · S = — · Q = — · PF = —";
            }
            else
            {
                powerValue.Text = "P = " + InstrumentFormat.Compact(reading.ActivePowerWatts, "W");
                if (reading.IsAc)
                {
                    details.Text = "Vrms = " + InstrumentFormat.Compact(reading.Voltage, "V") +
                        "  ·  Irms = " + InstrumentFormat.Compact(reading.Current, "A") +
                        "\n视在功率 S = " + InstrumentFormat.Compact(reading.ApparentPowerVA, "VA") +
                        "  ·  无功功率 Q = " + InstrumentFormat.Compact(reading.ReactivePowerVar, "var") +
                        "  ·  功率因数 PF = " + reading.PowerFactor.ToString("F4", CultureInfo.InvariantCulture);
                }
                else
                {
                    details.Text = "V = " + InstrumentFormat.Compact(reading.Voltage, "V") +
                        "  ·  I = " + InstrumentFormat.Compact(reading.Current, "A") +
                        "  ·  P = V × I";
                }
            }
            source.Text = status;
        }
    }

    /// <summary>Panel for a placed 4-channel Logic Analyzer with live digital timing waveforms.</summary>
    internal sealed class LogicAnalyzerPanel : UserControl
    {
        private SchematicInstrument instrument;
        private readonly Action<SchematicInstrument> changed;
        private readonly UiNumeric threshold;
        private readonly LogicTimingCanvas canvas = new LogicTimingCanvas { Dock = DockStyle.Fill };
        private readonly Label target = ScopePanel.Readout(Theme.InkSoft, "逻辑分析仪连接");
        private readonly Label source = ScopePanel.Readout(Theme.Muted, "逻辑分析仪状态");
        private readonly UiButton run;

        internal SchematicInstrument Instrument { get { return instrument; } set { instrument = value; } }

        internal LogicAnalyzerPanel(SchematicInstrument instrument, Action<SchematicInstrument> changed, Action run, Action configure)
        {
            this.instrument = instrument;
            this.changed = changed;
            Dock = DockStyle.Fill;
            BackColor = Theme.Surface;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12, 8, 12, 6) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            this.run = Workspace.Button("采集时序", "play", delegate { run(); }, true);
            var settings = Workspace.Button("瞬态设置…", "settings", delegate { configure(); });
            threshold = new UiNumeric
            {
                Width = 86, Minimum = 0.05M, Maximum = 100M, DecimalPlaces = 2, Increment = 0.1M,
                Value = Math.Max(0.05M, Math.Min(100M, (decimal)instrument.EffectiveThresholdVolts)),
                AccessibleName = "逻辑高电平阈值 (V)"
            };
            layout.Controls.Add(ScopePanel.Row(this.run, settings, Workspace.BarLabel("阈值 Vth (V)"), threshold), 0, 0);
            target.Dock = DockStyle.Fill;
            layout.Controls.Add(target, 0, 1);
            layout.Controls.Add(canvas, 0, 2);
            source.Dock = DockStyle.Fill;
            layout.Controls.Add(source, 0, 3);

            threshold.ValueChanged += delegate
            {
                instrument.ThresholdVolts = (double)threshold.Value;
                if (changed != null) changed(instrument);
            };
        }

        internal void SetBusy(bool busy) { run.Enabled = !busy; }

        internal void ShowResult(LogicCapture capture, string destination, string status)
        {
            target.Text = destination;
            source.Text = status;
            canvas.Data = capture;
        }

        private sealed class LogicTimingCanvas : Control
        {
            private LogicCapture capture;
            private int? hoverX;

            internal LogicTimingCanvas()
            {
                DoubleBuffered = true;
                BackColor = Theme.Canvas;
            }

            internal LogicCapture Data { get { return capture; } set { capture = value; Invalidate(); } }

            protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); hoverX = e.X; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hoverX = null; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Canvas);
                var box = new Rectangle(12, 10, Math.Max(40, Width - 24), Math.Max(40, Height - 20));
                Theme.StrokeRounded(g, box, 6, Theme.Border);
                if (capture == null || capture.Channels == null || capture.Channels.Count == 0 || capture.Time == null || capture.Time.Count < 2)
                {
                    Theme.Label(g, "连接 D0–D3 后点击「采集时序」查看多通道数字波形", Theme.Body, box,
                        Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    return;
                }
                var labelWidth = 108;
                var plot = new Rectangle(box.Left + labelWidth, box.Top + 14, Math.Max(40, box.Width - labelWidth - 18), Math.Max(30, box.Height - 40));
                var t0 = capture.Time[0];
                var t1 = capture.Time[capture.Time.Count - 1];
                var span = Math.Max(1e-12, t1 - t0);
                var rowH = (float)plot.Height / capture.Channels.Count;
                var palette = new[] { Theme.TraceA, Theme.Teal, Theme.TraceB, Theme.Warning };
                using (var gridPen = new Pen(Theme.ChartGrid) { DashStyle = DashStyle.Dot })
                {
                    for (var tick = 0; tick <= 5; tick++)
                    {
                        var x = plot.Left + plot.Width * tick / 5f;
                        g.DrawLine(gridPen, x, plot.Top, x, plot.Bottom);
                        var ms = (t0 + span * tick / 5.0) * 1000.0;
                        Theme.Label(g, ms.ToString("G4", CultureInfo.InvariantCulture) + " ms", Theme.Small,
                            new Rectangle((int)x - 36, plot.Bottom + 4, 72, 18), Theme.Muted,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    }
                }
                for (var ch = 0; ch < capture.Channels.Count; ch++)
                {
                    var channel = capture.Channels[ch];
                    var top = plot.Top + ch * rowH;
                    var highY = top + rowH * 0.22f;
                    var lowY = top + rowH * 0.78f;
                    var color = palette[ch % palette.Length];
                    var edges = 0;
                    var highCount = 0;
                    var points = new List<PointF>(capture.Time.Count * 2);
                    for (var i = 0; i < capture.Time.Count; i++)
                    {
                        var state = channel.States[i];
                        if (state != 0) highCount++;
                        var x = plot.Left + (float)((capture.Time[i] - t0) / span) * plot.Width;
                        var y = state != 0 ? highY : lowY;
                        if (i > 0 && channel.States[i - 1] != state)
                        {
                            edges++;
                            points.Add(new PointF(x, channel.States[i - 1] != 0 ? highY : lowY));
                        }
                        points.Add(new PointF(x, y));
                    }
                    using (var pen = new Pen(color, 2f))
                        if (points.Count >= 2) g.DrawLines(pen, points.ToArray());
                    var duty = 100.0 * highCount / Math.Max(1, capture.Time.Count);
                    Theme.Label(g, channel.Node, Theme.SmallBold, new Rectangle(box.Left + 8, (int)top + 4, labelWidth - 14, 18),
                        color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                    Theme.Label(g, duty.ToString("F0", CultureInfo.InvariantCulture) + "% H · " + edges + " 边沿", Theme.Small,
                        new Rectangle(box.Left + 8, (int)top + 22, labelWidth - 14, 18), Theme.Muted,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                }
                if (hoverX.HasValue && hoverX.Value >= plot.Left && hoverX.Value <= plot.Right)
                {
                    var x = hoverX.Value;
                    var t = t0 + (double)(x - plot.Left) / plot.Width * span;
                    using (var cursorPen = new Pen(Theme.Accent, 1f) { DashStyle = DashStyle.Dash })
                        g.DrawLine(cursorPen, x, plot.Top, x, plot.Bottom);
                    Theme.Label(g, "t = " + (t * 1000).ToString("G5", CultureInfo.InvariantCulture) + " ms", Theme.SmallBold,
                        new Rectangle(plot.Left, box.Top + 1, plot.Width, 14), Theme.Accent,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                }
            }
        }
    }
}
