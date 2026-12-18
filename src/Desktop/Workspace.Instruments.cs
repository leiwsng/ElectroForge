using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        private sealed class InstrumentWindow
        {
            internal SchematicInstrument Instrument;
            internal Form Form;
            internal ScopePanel Scope;
            internal MeterPanel Meter;
            internal FunctionGeneratorPanel FuncGen;
            internal MultimeterPanel Multimeter;
            internal BodePanel Bode;
            internal WattmeterPanel Wattmeter;
            internal LogicAnalyzerPanel Logic;
            internal Control Body
            {
                get { return (Control)Scope ?? (Control)Meter ?? (Control)FuncGen ?? (Control)Multimeter ?? (Control)Bode ?? (Control)Wattmeter ?? Logic; }
            }

            internal void SetBusy(bool busy)
            {
                if (Scope != null) Scope.SetBusy(busy);
                if (Meter != null) Meter.SetBusy(busy);
                if (FuncGen != null) FuncGen.SetBusy(busy);
                if (Multimeter != null) Multimeter.SetBusy(busy);
                if (Bode != null) Bode.SetBusy(busy);
                if (Wattmeter != null) Wattmeter.SetBusy(busy);
                if (Logic != null) Logic.SetBusy(busy);
            }

            internal void Rebind(SchematicInstrument next)
            {
                Instrument = next;
                if (Scope != null) Scope.Instrument = next;
                if (Meter != null) Meter.Instrument = next;
                if (FuncGen != null) FuncGen.Instrument = next;
                if (Multimeter != null) Multimeter.Instrument = next;
                if (Bode != null) Bode.Instrument = next;
                if (Wattmeter != null) Wattmeter.Instrument = next;
                if (Logic != null) Logic.Instrument = next;
            }
        }

        private readonly Dictionary<string, InstrumentWindow> instrumentWindows =
            new Dictionary<string, InstrumentWindow>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string[]> canvasReadings =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        private readonly TreeNode instrumentsNode = new TreeNode("虚拟仪器");
        private Simulation scopeResult, meterResult, acResult;
        private int resultSequence, scopeSequence, meterSequence, acSequence;
        private int scopeRevision, meterRevision, acRevision;
        private int instrumentRefreshCount;
        private bool instrumentRunning;

        private void AddInstruments()
        {
            view.ProjectDisplayed += RefreshInstruments;
            tabs.SelectedIndexChanged += delegate { RefreshInstrumentMarkers(); };
        }

        private void ConfigureInstrumentWindow(Form window, string instrumentId)
        {
            window.MinimumSize = new Size(560, 420);
            window.KeyPreview = true;
            var follow = new UiCheck { Text = "实时联动", Switch = true,
                AutoSize = true, Margin = new Padding(4, 6, 18, 2), Checked = live.Checked };
            EventHandler sync = delegate { follow.Checked = live.Checked; };
            live.CheckedChanged += sync;
            follow.CheckedChanged += delegate { live.Checked = follow.Checked; };
            window.Disposed += delegate { live.CheckedChanged -= sync; };
            var switcher = Button("切换仪器 ▾", (sender, args) => ShowInstrumentList((Control)sender, instrumentId, false));
            var compare = Button("并排对比 ▾", (sender, args) => ShowInstrumentList((Control)sender, instrumentId, true));
            var tools = ScopePanel.Row(follow, switcher, compare);
            tools.Dock = DockStyle.Bottom;
            tools.Padding = new Padding(12, 4, 8, 5);
            window.Controls.Add(tools);
            window.KeyDown += async (sender, args) =>
            {
                if (args.KeyCode != Keys.F5) return;
                args.SuppressKeyPress = true;
                await RunInstrument(instrumentId);
            };
        }

        private SchematicInstrument FindInstrument(Project project, string id)
        {
            return (project.Oscilloscopes ?? new List<SchematicInstrument>())
                .FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        private int InstrumentNumber(Project project, SchematicInstrument instrument)
        {
            var number = 0;
            foreach (var item in project.Oscilloscopes ?? new List<SchematicInstrument>())
            {
                if (item.EffectiveKind != instrument.EffectiveKind) continue;
                number++;
                if (string.Equals(item.Id, instrument.Id, StringComparison.OrdinalIgnoreCase)) return number;
            }
            return 0;
        }

        private string InstrumentTitle(Project project, SchematicInstrument instrument)
        {
            var number = InstrumentNumber(project, instrument);
            return SchematicInstrument.Label(instrument.EffectiveKind) + (number > 0 ? " " + number : "");
        }

        private static string InstrumentAnalysisMode(SchematicInstrument instrument)
        {
            switch (instrument.EffectiveKind)
            {
                case SchematicInstrument.Scope:
                case SchematicInstrument.FunctionGenerator:
                case SchematicInstrument.LogicAnalyzer: return "tran";
                case SchematicInstrument.BodePlotter: return "ac";
                case SchematicInstrument.Multimeter:
                    var m = instrument.EffectiveMeterMode;
                    return m == SchematicInstrument.ModeAcV || m == SchematicInstrument.ModeAcI ? "tran" : "op";
                default: return instrument.AcMode ? "tran" : "op";
            }
        }

        private void ShowInstrumentList(Control anchor, string current, bool compare)
        {
            var snapshot = view.DisplayedProject;
            if (snapshot == null || snapshot.Oscilloscopes == null) return;
            var menu = Theme.Menu();
            foreach (var item in snapshot.Oscilloscopes.Where(item => item.Id != current))
            {
                var other = item.Id;
                menu.Items.Add(InstrumentTitle(snapshot, item) + "  ·  " + Wiring(snapshot, item), null,
                    delegate { OpenInstrumentPanel(other, compare ? current : null); });
            }
            if (menu.Items.Count == 0) menu.Items.Add("请先在原理图放置另一台仪器").Enabled = false;
            menu.Closed += delegate { menu.Dispose(); };
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        private static void TileInstruments(Form first, Form second)
        {
            var area = Screen.FromControl(first).WorkingArea;
            var horizontal = area.Width >= first.MinimumSize.Width + second.MinimumSize.Width;
            int width = horizontal ? area.Width / 2 : area.Width;
            int height = horizontal ? area.Height : area.Height / 2;
            var pair = new[] { first, second };
            for (int i = 0; i < pair.Length; i++)
            {
                var form = pair[i];
                form.WindowState = FormWindowState.Normal;
                form.StartPosition = FormStartPosition.Manual;
                int w = Math.Min(width, form.Width), h = Math.Min(height, form.Height);
                int left = horizontal ? area.Left + width - (i == 0 ? w : 0) : area.Left + (width - w) / 2;
                int top = horizontal ? area.Top + (height - h) / 2 : area.Top + height - (i == 0 ? h : 0);
                form.Bounds = new Rectangle(left, top, w, h);
            }
        }

        /// <summary>Opens (or focuses) the independent panel of one placed instrument.</summary>
        private void OpenInstrumentPanel(string id, string compareWith = null)
        {
            var project = view.DisplayedProject ?? Snapshot();
            var instrument = FindInstrument(project, id);
            if (instrument == null) { ShowMessage("仪器已从工程移除。", true); return; }
            var window = EnsureInstrumentWindow(project, instrument);
            foreach (var other in instrumentWindows.Values)
                if (other != window && other.Instrument.Id != compareWith && other.Form.Visible)
                    other.Form.Hide();
            InstrumentWindow first;
            if (compareWith != null && instrumentWindows.TryGetValue(compareWith, out first))
                TileInstruments(first.Form, window.Form);
            else
                PlaceInstrumentWindow(window.Form);
            if (window.Form.WindowState == FormWindowState.Minimized) window.Form.WindowState = FormWindowState.Normal;
            if (!window.Form.Visible) window.Form.Show(this);
            window.Form.Activate();
            tabs.SelectedIndex = 0;
            view.SelectItem(id);
            RefreshInstruments(project);
        }

        private InstrumentWindow EnsureInstrumentWindow(Project project, SchematicInstrument instrument)
        {
            InstrumentWindow window;
            if (instrumentWindows.TryGetValue(instrument.Id, out window)) return window;
            window = new InstrumentWindow { Instrument = instrument };
            var title = InstrumentTitle(project, instrument);
            switch (instrument.EffectiveKind)
            {
                case SchematicInstrument.Scope:
                    window.Scope = new ScopePanel(instrument, PersistInstrumentSettings,
                        () => RunInstrumentFromUi(instrument.Id), () => OpenSimulationSettings(1));
                    window.Scope.ReadoutChanged += delegate
                    {
                        string[] readings;
                        if (!canvasReadings.TryGetValue(instrument.Id, out readings)) return;
                        readings[0] = window.Scope.CanvasReadingA == "无信号" ? "—" : window.Scope.CanvasReadingA;
                        readings[2] = window.Scope.CanvasReadingB == "无信号" ? "—" : window.Scope.CanvasReadingB;
                        RefreshInstrumentMarkers();
                    };
                    window.Form = CreateToolWindow(title, 1040, 650, window.Scope);
                    break;
                case SchematicInstrument.FunctionGenerator:
                    window.FuncGen = new FunctionGeneratorPanel(instrument, PersistElectricalInstrumentSettings,
                        () => RunInstrumentFromUi(instrument.Id), () => OpenSimulationSettings(1));
                    window.Form = CreateToolWindow(title, 780, 480, window.FuncGen);
                    break;
                case SchematicInstrument.Multimeter:
                    window.Multimeter = new MultimeterPanel(instrument, PersistElectricalInstrumentSettings,
                        () => RunInstrumentFromUi(instrument.Id),
                        () => OpenSimulationSettings(InstrumentAnalysisMode(instrument) == "tran" ? 1 : 0));
                    window.Form = CreateToolWindow(title, 680, 430, window.Multimeter);
                    break;
                case SchematicInstrument.BodePlotter:
                    window.Bode = new BodePanel(instrument,
                        () => RunInstrumentFromUi(instrument.Id), () => OpenSimulationSettings(3));
                    window.Form = CreateToolWindow(title, 960, 640, window.Bode);
                    break;
                case SchematicInstrument.Wattmeter:
                    window.Wattmeter = new WattmeterPanel(instrument, PersistInstrumentSettings,
                        () => RunInstrumentFromUi(instrument.Id), () => OpenSimulationSettings(instrument.AcMode ? 1 : 0));
                    window.Form = CreateToolWindow(title, 720, 430, window.Wattmeter);
                    break;
                case SchematicInstrument.LogicAnalyzer:
                    window.Logic = new LogicAnalyzerPanel(instrument, PersistLogicSettings,
                        () => RunInstrumentFromUi(instrument.Id), () => OpenSimulationSettings(1));
                    window.Form = CreateToolWindow(title, 960, 560, window.Logic);
                    break;
                default:
                    window.Meter = new MeterPanel(instrument, PersistInstrumentSettings,
                        () => RunInstrumentFromUi(instrument.Id),
                        () => OpenSimulationSettings(instrument.AcMode ? 1 : 0));
                    window.Form = CreateToolWindow(title, 760, 470, window.Meter);
                    break;
            }
            ConfigureInstrumentWindow(window.Form, instrument.Id);
            instrumentWindows.Add(instrument.Id, window);
            return window;
        }

        private void PlaceInstrumentWindow(Form window)
        {
            if (window.StartPosition == FormStartPosition.Manual) return;
            var area = Screen.FromControl(this).WorkingArea;
            window.StartPosition = FormStartPosition.Manual;
            window.Width = Math.Min(window.Width, area.Width);
            window.Height = Math.Min(window.Height, area.Height);
            window.Location = new Point(Math.Max(area.Left, Math.Min(Right, area.Right) - window.Width),
                Math.Max(area.Top, Math.Min(Bottom, area.Bottom) - window.Height));
        }

        private void CloseInstrumentPanel(string id)
        {
            InstrumentWindow window;
            if (!instrumentWindows.TryGetValue(id, out window)) return;
            instrumentWindows.Remove(id);
            canvasReadings.Remove(id);
            window.Form.Hide();
            window.Form.Dispose();
        }

        private void CloseAllInstrumentPanels()
        {
            foreach (var id in instrumentWindows.Keys.ToArray()) CloseInstrumentPanel(id);
        }

        private void SyncInstrumentWindows(Project project)
        {
            var existing = new HashSet<string>((project.Oscilloscopes ?? new List<SchematicInstrument>())
                .Select(item => item.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var id in instrumentWindows.Keys.Where(id => !existing.Contains(id)).ToArray()) CloseInstrumentPanel(id);
            foreach (var window in instrumentWindows.Values)
            {
                var instrument = FindInstrument(project, window.Instrument.Id);
                if (instrument == null) continue;
                window.Rebind(instrument);
                window.Form.Text = InstrumentWindowTitle(project, instrument);
            }
        }

        private string InstrumentWindowTitle(Project snapshot, SchematicInstrument instrument)
        {
            return InstrumentTitle(snapshot, instrument) + " · " + snapshot.Name +
                (running || instrumentRunning ? " · 求解中…" : simPaused ? " · 已暂停" : live.Checked ? " · 实时联动" : " · 手动测量");
        }

        private void PersistInstrumentSettings(SchematicInstrument instrument)
        {
            var liveModel = project == null ? null : FindInstrument(project, instrument.Id);
            if (liveModel != null && !ReferenceEquals(liveModel, instrument)) liveModel.CopySettingsFrom(instrument);
            dirty = true;
            revision++;
            Text = "ElectroForge · " + name.Text.Trim() + " *";
            RefreshChrome();
            RefreshInstrumentMarkers();
        }

        private void PersistElectricalInstrumentSettings(SchematicInstrument instrument)
        {
            // Changing Function Generator parameters or DMM mode alters the SPICE netlist.
            var liveModel = project == null ? null : FindInstrument(project, instrument.Id);
            if (liveModel != null && !ReferenceEquals(liveModel, instrument)) liveModel.CopySettingsFrom(instrument);
            dirty = true;
            revision++;
            Text = "ElectroForge · " + name.Text.Trim() + " *";
            results.ShowResult(null);
            InvalidateInstruments();
            if (view.DisplayedProject != null) view.Project = view.DisplayedProject;
            RefreshChrome();
            ScheduleSimulation();
        }

        private void PersistLogicSettings(SchematicInstrument instrument)
        {
            var liveModel = project == null ? null : FindInstrument(project, instrument.Id);
            if (liveModel != null && !ReferenceEquals(liveModel, instrument)) liveModel.CopySettingsFrom(instrument);
            dirty = true;
            revision++;
            Text = "ElectroForge · " + name.Text.Trim() + " *";
            if (view.DisplayedProject != null) RefreshInstruments(view.DisplayedProject);
            RefreshChrome();
        }

        private void InvalidateInstruments(bool resetPanels = false)
        {
            view.SetLiveSimulation(null, null);
            var hadResults = scopeResult != null || meterResult != null || acResult != null;
            scopeResult = meterResult = acResult = null;
            scopeRevision = meterRevision = acRevision = 0;
            if (resetPanels) CloseAllInstrumentPanels();
            if ((hadResults || resetPanels) && view.DisplayedProject != null) RefreshInstruments(view.DisplayedProject);
        }

        private void ShowSimulation(Simulation result, Project snapshot)
        {
            results.ShowResult(result, snapshot);
            view.SetLiveSimulation(result, snapshot);
            RememberInstrumentResult(result, snapshot);
        }

        private void StoreInstrumentResult(Simulation result, int sourceRevision)
        {
            if (result == null) return;
            if (result.Analysis == "tran") { scopeResult = result; scopeSequence = ++resultSequence; scopeRevision = sourceRevision; }
            if (result.Analysis == "op") { meterResult = result; meterSequence = ++resultSequence; meterRevision = sourceRevision; }
            if (result.Analysis == "ac") { acResult = result; acSequence = ++resultSequence; acRevision = sourceRevision; }
        }

        private string ApplySimulationBatch(Simulation primary, Tuple<string, Simulation, Exception>[] extraResults,
            Project snapshot, int expectedRevision)
        {
            results.ShowResult(primary, snapshot);
            view.SetLiveSimulation(primary, snapshot);
            StoreInstrumentResult(primary, expectedRevision);
            var errors = new List<string>();
            if (extraResults != null)
            {
                foreach (var entry in extraResults)
                {
                    if (entry.Item3 != null)
                    {
                        if (entry.Item1 == "tran") { scopeResult = null; scopeRevision = 0; }
                        else if (entry.Item1 == "ac") { acResult = null; acRevision = 0; }
                        else { meterResult = null; meterRevision = 0; }
                        errors.Add(entry.Item1 + " · " + entry.Item3.Message);
                    }
                    else if (entry.Item2 != null)
                    {
                        StoreInstrumentResult(entry.Item2, expectedRevision);
                    }
                }
            }
            RefreshInstruments(snapshot);
            return string.Join(" / ", errors);
        }

        private void RememberInstrumentResult(Simulation result, Project snapshot)
        {
            StoreInstrumentResult(result, revision);
            RefreshInstruments(snapshot);
        }

        private void RefreshInstruments(Project snapshot)
        {
            instrumentRefreshCount++;
            if (snapshot == null)
            {
                RefreshInstrumentMarkers();
                return;
            }
            SyncInstrumentWindows(snapshot);
            canvasReadings.Clear();
            foreach (var item in snapshot.Oscilloscopes ?? new List<SchematicInstrument>())
            {
                InstrumentWindow window;
                instrumentWindows.TryGetValue(item.Id, out window);
                switch (item.EffectiveKind)
                {
                    case SchematicInstrument.Scope: RefreshScopePanel(window, snapshot, item); break;
                    case SchematicInstrument.Multimeter: RefreshMultimeterPanel(window, snapshot, item); break;
                    case SchematicInstrument.Wattmeter: RefreshWattmeterPanel(window, snapshot, item); break;
                    case SchematicInstrument.Ammeter:
                    case SchematicInstrument.Voltmeter: RefreshMeterPanel(window, snapshot, item); break;
                    case SchematicInstrument.BodePlotter: if (window != null) RefreshBodePanel(window, snapshot); break;
                    case SchematicInstrument.LogicAnalyzer: if (window != null) RefreshLogicPanel(window, snapshot); break;
                    case SchematicInstrument.FunctionGenerator: if (window != null) RefreshFuncGenPanel(window, snapshot); break;
                }
            }
            RefreshInstrumentTree(snapshot);
            RefreshInstrumentMarkers();
        }

        private void RefreshScopePanel(InstrumentWindow window, Project snapshot, SchematicInstrument instrument)
        {
            var id = instrument.Id;
            string positive, reference, message;
            Signal a = null, b = null;
            string targetA, targetB;
            if (SchematicConnections.TryGetScopeChannel(snapshot, id, 0, out positive, out reference))
            {
                targetA = reference == "0" ? "V(" + positive + ") − GND" : "V(" + positive + ") − V(" + reference + ")";
                if (scopeResult != null) a = SimulationProbes.Difference(scopeResult, positive, reference);
            }
            else targetA = "A 未接线 · 接 A+（默认对地）或同时接 A− 差分";
            if (SchematicConnections.TryGetScopeChannel(snapshot, id, 1, out positive, out reference))
            {
                targetB = reference == "0" ? "V(" + positive + ") − GND" : "V(" + positive + ") − V(" + reference + ")";
                if (scopeResult != null) b = SimulationProbes.Difference(scopeResult, positive, reference);
            }
            else targetB = "B 未接线 · 接 B+（默认对地）或同时接 B− 差分";
            var readings = new string[4];
            readings[0] = a == null ? "—" : ReadingNow(scopeResult, a, instrument.CursorSeconds);
            readings[1] = "—";
            readings[2] = b == null ? "—" : ReadingNow(scopeResult, b, instrument.Cursor2Seconds);
            readings[3] = "—";
            canvasReadings[id] = readings;
            if (window == null) return;
            if (scopeResult == null)
            {
                window.Scope.ShowIdle("尚未运行瞬态 · 按 F5 或点击运行瞬态", targetA, targetB);
                return;
            }
            message = "运行 #" + scopeSequence + " · " + InstrumentSource(scopeResult) +
                " · 波形为各自通道的差分电压";
            window.Scope.ShowResult(scopeResult, a, b, targetA, targetB, message, snapshot);
        }

        private void RefreshFuncGenPanel(InstrumentWindow window, Project snapshot)
        {
            var instrument = window.Instrument;
            string pos, neg;
            var wired = SchematicConnections.TryGetTerminalPair(snapshot, instrument.Id, 0, 1, true, out pos, out neg) && pos != neg;
            var connection = wired
                ? "输出：" + pos + (neg == "0" ? " 相对 GND" : " − " + neg) + " · SPICE 源 " + InstrumentModels.GeneratorDesignator(snapshot, instrument)
                : "OUT+ 未接到电路 · 接 OUT+（OUT− 悬空默认接地 GND）";
            var status = scopeResult == null
                ? "修改波形参数后点击「运行瞬态」或按 F5 生效"
                : "运行 #" + scopeSequence + " · " + InstrumentSource(scopeResult) + " · 激励已注入网表";
            window.FuncGen.ShowStatus(connection, status);
        }

        private void RefreshMultimeterPanel(InstrumentWindow window, Project snapshot, SchematicInstrument instrument)
        {
            var mode = instrument.EffectiveMeterMode;
            var ac = mode == SchematicInstrument.ModeAcV || mode == SchematicInstrument.ModeAcI;
            var result = ac ? scopeResult : meterResult;
            double reading;
            string unit, target, note;
            WaveformStatistics stats;
            var ok = InstrumentModels.TryReadMultimeter(snapshot, result, instrument, out reading, out unit, out target, out note, out stats);
            var formatted = !ok ? "—" : double.IsPositiveInfinity(reading) ? "OL" :
                unit == "Ω" ? InstrumentFormat.Compact(reading, "Ω") : InstrumentFormat.Reading(reading, unit);
            canvasReadings[instrument.Id] = new[] { formatted + (ok && ac ? " RMS" : ""), "—" };
            var status = result == null
                ? (ac ? "尚未运行瞬态 · 点击「测量」或按 F5 采集交流有效值" : "尚未运行工作点 · 点击「测量」或按 F5 读取直流值")
                : "运行 #" + (ac ? scopeSequence : meterSequence) + " · " + InstrumentSource(result);
            if (window != null) window.Multimeter.ShowResult(ok, reading, unit, target, status, note, stats);
        }

        private void RefreshBodePanel(InstrumentWindow window, Project snapshot)
        {
            var instrument = window.Instrument;
            BodeReading reading;
            string target, note;
            var ok = InstrumentModels.TryReadBode(snapshot, acResult, instrument, out reading, out target, out note);
            var status = acResult == null
                ? "尚未运行交流扫频 · 点击「运行交流扫频」或按 F5"
                : "运行 #" + acSequence + " · " + InstrumentSource(acResult) + (ok ? "" : " · 请检查 IN+/OUT+ 接线");
            window.Bode.ShowResult(acResult, reading, target + (note == null ? "" : " · " + note), status, snapshot);
        }

        private void RefreshWattmeterPanel(InstrumentWindow window, Project snapshot, SchematicInstrument instrument)
        {
            var result = instrument.AcMode ? scopeResult : meterResult;
            WattmeterReading reading;
            string target, note;
            var ok = InstrumentModels.TryReadWattmeter(snapshot, result, instrument, out reading, out target, out note);
            var pText = ok && reading != null ? InstrumentFormat.Compact(reading.ActivePowerWatts, "W") : "—";
            canvasReadings[instrument.Id] = new[] { pText, "—", "—", "—" };
            var status = result == null
                ? (instrument.AcMode ? "尚未运行瞬态 · 点击「测量功率」采集交流功率" : "尚未运行工作点 · 点击「测量功率」读取直流功率")
                : "运行 #" + (instrument.AcMode ? scopeSequence : meterSequence) + " · " + InstrumentSource(result);
            if (window != null) window.Wattmeter.ShowResult(reading, target, status, note);
        }

        private void RefreshLogicPanel(InstrumentWindow window, Project snapshot)
        {
            var instrument = window.Instrument;
            LogicCapture capture;
            string target, note;
            var ok = InstrumentModels.TryReadLogic(snapshot, scopeResult, instrument, out capture, out target, out note);
            var status = scopeResult == null
                ? "尚未运行瞬态 · 点击「采集时序」或按 F5"
                : "运行 #" + scopeSequence + " · " + InstrumentSource(scopeResult) + (ok ? " · " + note : " · 请连接 D0–D3");
            window.Logic.ShowResult(capture, target, status);
        }

        private string ReadingNow(Simulation result, Signal signal, double? cursor)
        {
            if (result == null || signal == null) return "—";
            var seconds = cursor ?? 0;
            try
            {
                if (result.Analysis == "tran" && (seconds < result.Time[0] || seconds > result.Time[result.Time.Count - 1]))
                    return "超出时间范围";
                return InstrumentFormat.Reading(SimulationProbes.ReadValue(result, signal, seconds), signal.Unit);
            }
            catch (InvalidDataException) { return "—"; }
        }

        private void RefreshMeterPanel(InstrumentWindow window, Project snapshot, SchematicInstrument instrument)
        {
            var ac = instrument.AcMode;
            var result = ac ? scopeResult : meterResult;
            Signal signal;
            string target, note;
            var wired = InstrumentModels.TryRead(snapshot, result, instrument, out signal, out target, out note);
            var stats = signal != null && ac ? SignalMetrics.AnalyzeLastPeriods(result.Time, signal) : null;
            var reading = signal == null ? "—" : ac ? InstrumentFormat.Compact(stats.Rms, signal.Unit) + " RMS" :
                InstrumentFormat.Reading(SimulationProbes.ReadValue(result, signal), signal.Unit);
            canvasReadings[instrument.Id] = new[] { reading, "—" };
            if (window == null) return;
            var status = result == null
                ? (ac ? "尚未运行瞬态 · 按 F5 采集交流有效值" : "尚未运行工作点 · 按 F5 读取直流值")
                : "运行 #" + (ac ? scopeSequence : meterSequence) + " · " + InstrumentSource(result) +
                  (wired ? "" : " · 接线不完整");
            window.Meter.ShowResult(result, signal, target, status, note, stats);
        }

        private void RefreshInstrumentMarkers()
        {
            view.SetInstrumentReadings(canvasReadings);
        }

        private async void RunInstrumentFromUi(string id) { await RunInstrument(id); }

        private async Task RunInstrument(string id)
        {
            if (running || instrumentRunning) { ShowMessage("正在求解，请稍候。"); return; }
            var project = view.DisplayedProject;
            var instrument = project == null ? null : FindInstrument(project, id);
            if (instrument == null) return;
            var analysis = InstrumentAnalysisMode(instrument);
            var runRevision = revision;
            instrumentRunning = true;
            var cts = new CancellationTokenSource();
            activeRunCancellation = cts;
            UpdateTransportButtons();
            InstrumentWindow window;
            if (instrumentWindows.TryGetValue(id, out window)) window.SetBusy(true);
            try
            {
                var snapshot = Snapshot();
                runRevision = revision;
                if (analysis == "tran") scopeResult = null;
                else if (analysis == "ac") acResult = null;
                else meterResult = null;
                RefreshInstruments(snapshot);
                Circuit.Validate(snapshot, true);
                var solver = ActiveSolver();
                ShowMessage(InstrumentTitle(project, instrument) + " · 正在求解…");
                var token = cts.Token;
                var result = await Task.Run(() => ExecuteSolver(solver, snapshot, analysis, token));
                if (token.IsCancellationRequested || revision != runRevision) return;
                if (result.Analysis != analysis) throw new InvalidOperationException("求解器返回的分析与仪器请求不一致。");
                StoreInstrumentResult(result, runRevision);
                RefreshInstruments(snapshot);
                ShowMessage(InstrumentTitle(project, instrument) + " · " + InstrumentSource(result) + " · " +
                    result.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms");
            }
            catch (OperationCanceledException)
            {
                if (revision == runRevision) ShowMessage("已停止仿真");
            }
            catch (Exception error) { if (revision == runRevision) ShowMessage(error.Message, true); }
            finally
            {
                if (ReferenceEquals(activeRunCancellation, cts)) activeRunCancellation = null;
                cts.Dispose();
                instrumentRunning = false;
                UpdateTransportButtons();
                foreach (var item in instrumentWindows.Values) item.SetBusy(false);
                if (revision != runRevision && !simPaused) ScheduleSimulation();
            }
        }

        private static string InstrumentSource(Simulation result)
        {
            var mode = result.Analysis == "tran" ? "瞬态" : result.Analysis == "ac" ? "交流扫频" : "工作点";
            return result.Solver + " · " + mode;
        }

        /// <summary>The unified instrument area: placeable instruments plus everything already
        /// placed in the current project, with locate/open built into each row.</summary>
        private void RefreshInstrumentTree(Project project)
        {
            explorer.BeginUpdate();
            try
            {
                var firstBuild = instrumentsNode.Nodes.Count == 0;
                var open = firstBuild || instrumentsNode.IsExpanded;
                var expanded = instrumentsNode.Nodes.Cast<TreeNode>().Where(node => node.IsExpanded)
                    .Select(node => node.Name).ToArray();
                instrumentsNode.Nodes.Clear();
                var instruments = project == null ? new List<SchematicInstrument>() : project.Oscilloscopes ?? new List<SchematicInstrument>();
                var placed = instrumentsNode.Nodes.Add("placed", "已放置 (" + instruments.Count + ")");
                var meters = instrumentsNode.Nodes.Add("meters", "表计与功率");
                var charts = instrumentsNode.Nodes.Add("charts", "波形与时序");
                var sources = instrumentsNode.Nodes.Add("sources", "信号源");
                AddInstrumentPlaceNode(meters, SchematicInstrument.Multimeter, SchematicEditor.MultimeterItem, "数字万用表");
                AddInstrumentPlaceNode(meters, SchematicInstrument.Voltmeter, SchematicEditor.VoltmeterItem, "电压表");
                AddInstrumentPlaceNode(meters, SchematicInstrument.Ammeter, SchematicEditor.AmmeterItem, "电流表");
                AddInstrumentPlaceNode(meters, SchematicInstrument.Wattmeter, SchematicEditor.WattmeterItem, "功率表");
                AddInstrumentPlaceNode(charts, SchematicInstrument.Scope, SchematicEditor.ScopeItem, "示波器");
                AddInstrumentPlaceNode(charts, SchematicInstrument.BodePlotter, SchematicEditor.BodePlotterItem, "波特图仪");
                AddInstrumentPlaceNode(charts, SchematicInstrument.LogicAnalyzer, SchematicEditor.LogicAnalyzerItem, "逻辑分析仪");
                AddInstrumentPlaceNode(sources, SchematicInstrument.FunctionGenerator, SchematicEditor.FunctionGeneratorItem, "函数信号发生器");
                var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var instrument in instruments)
                {
                    int number;
                    numbers.TryGetValue(instrument.EffectiveKind, out number);
                    numbers[instrument.EffectiveKind] = ++number;
                    var node = placed.Nodes.Add(SchematicInstrument.Label(instrument.EffectiveKind) + " " + number + " · " + Wiring(project, instrument));
                    node.Tag = instrument;
                    node.ToolTipText = "双击定位并在独立面板中打开";
                }
                if (instruments.Count == 0) placed.Nodes.Add("尚未放置");
                foreach (TreeNode group in instrumentsNode.Nodes)
                    if (expanded.Contains(group.Name) || (firstBuild && group == placed)) group.Expand();
                if (open) instrumentsNode.Expand();
                else instrumentsNode.Collapse(true);
            }
            finally { explorer.EndUpdate(); }
        }

        private void AddInstrumentPlaceNode(TreeNode parent, string kind, string item, string label)
        {
            var node = parent.Nodes.Add(label);
            node.Tag = item;
            node.ToolTipText = SchematicInstrument.Model(kind) + " · 拖入画布或双击后点击落位";
        }

        private static string Wiring(Project project, SchematicInstrument instrument)
        {
            string positive, reference;
            var kind = instrument.EffectiveKind;
            if (kind == SchematicInstrument.Scope)
            {
                var channels = new List<string>();
                for (var channel = 0; channel < 2; channel++)
                    if (SchematicConnections.TryGetScopeChannel(project, instrument.Id, channel, out positive, out reference))
                        channels.Add(channel == 0 ? "A" : "B");
                return channels.Count == 0 ? "未接线" : string.Join("+", channels) + " 已接";
            }
            if (kind == SchematicInstrument.FunctionGenerator)
                return SchematicConnections.TryGetTerminalPair(project, instrument.Id, 0, 1, true, out positive, out reference) && positive != reference
                    ? "已接" : "未接线";
            if (kind == SchematicInstrument.BodePlotter)
            {
                var hasIn = SchematicConnections.TryGetTerminalPair(project, instrument.Id, 0, 1, true, out positive, out reference);
                var hasOut = SchematicConnections.TryGetTerminalPair(project, instrument.Id, 2, 3, true, out positive, out reference);
                return hasIn && hasOut ? "IN+OUT 已接" : hasIn ? "仅 IN 已接" : hasOut ? "仅 OUT 已接" : "未接线";
            }
            if (kind == SchematicInstrument.Wattmeter)
            {
                var hasV = SchematicConnections.TryGetTerminalPair(project, instrument.Id, 0, 1, true, out positive, out reference);
                var hasI = SchematicConnections.TryGetTerminalPair(project, instrument.Id, 2, 3, false, out positive, out reference);
                return hasV && hasI ? "V+I 已接" : hasV ? "缺电流端" : hasI ? "缺电压端" : "未接线";
            }
            if (kind == SchematicInstrument.LogicAnalyzer)
            {
                var nets = SchematicConnections.Resolve(project);
                var circuit = SchematicConnections.CircuitNets(project);
                var count = Enumerable.Range(0, 4).Count(pin => circuit.Contains(nets[new SchematicTerminal(instrument.Id, pin)]));
                return count == 0 ? "未接线" : count + " 通道已接";
            }
            string[] allNets;
            if (!SchematicConnections.TryGetInstrumentNets(project, instrument.Id, out allNets)) return "未接线";
            return allNets[0] == allNets[1] ? "两端同网" : "已接";
        }

        private void LocateInstrument(string id)
        {
            OpenInstrumentPanel(id);
            view.SelectItem(id);
            view.FitAll();
            ShowMessage("已定位仪器 · 选择「并排对比」可同时观察两台仪器");
        }
    }
}
