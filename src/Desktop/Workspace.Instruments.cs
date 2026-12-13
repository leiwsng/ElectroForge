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
        private string activeInstrumentId;
        private Simulation scopeResult, meterResult, acResult;
        private int resultSequence, scopeSequence, meterSequence, acSequence;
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
            window.Activated += delegate { SetActiveInstrument(instrumentId); };
            window.VisibleChanged += delegate
            {
                if (!window.Visible && activeInstrumentId == instrumentId) SetActiveInstrument(null);
            };
            window.KeyDown += async (sender, args) =>
            {
                if (args.KeyCode != Keys.F5) return;
                args.SuppressKeyPress = true;
                await RunInstrument(instrumentId);
            };
        }

        private void SetActiveInstrument(string id)
        {
            if (activeInstrumentId == id) return;
            activeInstrumentId = id;
            RefreshInstrumentMarkers();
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

        /// <summary>Opens (or focuses) the independent panel of one placed instrument.</summary>
        private void OpenInstrumentPanel(string id)
        {
            var project = view.DisplayedProject ?? Snapshot();
            var instrument = FindInstrument(project, id);
            if (instrument == null) { ShowMessage("仪器已从工程移除。", true); return; }
            var window = EnsureInstrumentWindow(project, instrument);
            PlaceInstrumentWindow(window.Form);
            window.Form.Show(this);
            window.Form.Activate();
            tabs.SelectedIndex = 0;
            view.SelectItem(id);
            SetActiveInstrument(id);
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
                    window.Form = CreateToolWindow(title, 1040, 620, window.Scope);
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
            if (activeInstrumentId == id) activeInstrumentId = null;
        }

        private void CloseAllInstrumentPanels()
        {
            foreach (var id in instrumentWindows.Keys.ToArray()) CloseInstrumentPanel(id);
            activeInstrumentId = null;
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
                window.Form.Text = InstrumentTitle(project, instrument) + " · " + project.Name;
            }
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
            if (resetPanels) CloseAllInstrumentPanels();
            if ((hadResults || resetPanels) && view.DisplayedProject != null) RefreshInstruments(view.DisplayedProject);
        }

        private void ShowSimulation(Simulation result, Project snapshot)
        {
            results.ShowResult(result);
            view.SetLiveSimulation(result, snapshot);
            RememberInstrumentResult(result, snapshot);
        }

        private void RememberInstrumentResult(Simulation result, Project snapshot)
        {
            if (result.Analysis == "tran") { scopeResult = result; scopeSequence = ++resultSequence; }
            if (result.Analysis == "op") { meterResult = result; meterSequence = ++resultSequence; }
            if (result.Analysis == "ac") { acResult = result; acSequence = ++resultSequence; }
            RefreshInstruments(snapshot);
        }

        private void RefreshInstruments(Project snapshot)
        {
            if (snapshot == null)
            {
                RefreshInstrumentMarkers();
                return;
            }
            SyncInstrumentWindows(snapshot);
            foreach (var window in instrumentWindows.Values.ToArray())
            {
                var instrument = FindInstrument(snapshot, window.Instrument.Id);
                if (instrument == null) { CloseInstrumentPanel(window.Instrument.Id); continue; }
                if (window.Scope != null) RefreshScopePanel(window, snapshot);
                else if (window.FuncGen != null) RefreshFuncGenPanel(window, snapshot);
                else if (window.Multimeter != null) RefreshMultimeterPanel(window, snapshot);
                else if (window.Bode != null) RefreshBodePanel(window, snapshot);
                else if (window.Wattmeter != null) RefreshWattmeterPanel(window, snapshot);
                else if (window.Logic != null) RefreshLogicPanel(window, snapshot);
                else RefreshMeterPanel(window, snapshot);
            }
            RefreshInstrumentTree(snapshot);
            RefreshInstrumentMarkers();
        }

        private void RefreshScopePanel(InstrumentWindow window, Project snapshot)
        {
            var id = window.Instrument.Id;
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
            readings[0] = a == null ? "—" : ReadingNow(scopeResult, a, window.Instrument);
            readings[1] = "—";
            readings[2] = b == null ? "—" : ReadingNow(scopeResult, b, window.Instrument);
            readings[3] = "—";
            canvasReadings[id] = readings;
            if (scopeResult == null)
            {
                window.Scope.ShowIdle("尚未运行瞬态 · 按 F5 或点击运行瞬态", targetA, targetB);
                return;
            }
            message = "运行 #" + scopeSequence + " · " + InstrumentSource(scopeResult) +
                " · 波形为各自通道的差分电压";
            window.Scope.ShowResult(scopeResult, a, b, targetA, targetB, message);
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

        private void RefreshMultimeterPanel(InstrumentWindow window, Project snapshot)
        {
            var instrument = window.Instrument;
            var mode = instrument.EffectiveMeterMode;
            var ac = mode == SchematicInstrument.ModeAcV || mode == SchematicInstrument.ModeAcI;
            var result = ac ? scopeResult : meterResult;
            double reading;
            string unit, target, note;
            WaveformStatistics stats;
            var ok = InstrumentModels.TryReadMultimeter(snapshot, result, instrument, out reading, out unit, out target, out note, out stats);
            var formatted = !ok ? "—" : double.IsPositiveInfinity(reading) ? "OL" :
                unit == "Ω" ? InstrumentFormat.Compact(reading, "Ω") : InstrumentFormat.Reading(reading, unit);
            canvasReadings[instrument.Id] = new[] { formatted, "—" };
            var status = result == null
                ? (ac ? "尚未运行瞬态 · 点击「测量」或按 F5 采集交流有效值" : "尚未运行工作点 · 点击「测量」或按 F5 读取直流值")
                : "运行 #" + (ac ? scopeSequence : meterSequence) + " · " + InstrumentSource(result);
            window.Multimeter.ShowResult(ok, reading, unit, target, status, note, stats);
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
            window.Bode.ShowResult(acResult, reading, target + (note == null ? "" : " · " + note), status);
        }

        private void RefreshWattmeterPanel(InstrumentWindow window, Project snapshot)
        {
            var instrument = window.Instrument;
            var result = instrument.AcMode ? scopeResult : meterResult;
            WattmeterReading reading;
            string target, note;
            var ok = InstrumentModels.TryReadWattmeter(snapshot, result, instrument, out reading, out target, out note);
            var pText = ok && reading != null ? InstrumentFormat.Compact(reading.ActivePowerWatts, "W") : "—";
            canvasReadings[instrument.Id] = new[] { pText, "—", "—", "—" };
            var status = result == null
                ? (instrument.AcMode ? "尚未运行瞬态 · 点击「测量功率」采集交流功率" : "尚未运行工作点 · 点击「测量功率」读取直流功率")
                : "运行 #" + (instrument.AcMode ? scopeSequence : meterSequence) + " · " + InstrumentSource(result);
            window.Wattmeter.ShowResult(reading, target, status, note);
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

        private string ReadingNow(Simulation result, Signal signal, SchematicInstrument instrument)
        {
            if (result == null || signal == null) return "—";
            var seconds = instrument.CursorSeconds ?? 0;
            try
            {
                if (result.Analysis == "tran" && (seconds < result.Time[0] || seconds > result.Time[result.Time.Count - 1]))
                    return "超出时间范围";
                return InstrumentFormat.Reading(SimulationProbes.ReadValue(result, signal, seconds), signal.Unit);
            }
            catch (InvalidDataException) { return "—"; }
        }

        private void RefreshMeterPanel(InstrumentWindow window, Project snapshot)
        {
            var instrument = window.Instrument;
            var ac = instrument.AcMode;
            var result = ac ? scopeResult : meterResult;
            Signal signal;
            string target, note;
            var wired = InstrumentModels.TryRead(snapshot, result, instrument, out signal, out target, out note);
            var readings = new string[2];
            readings[0] = signal == null ? "—" : InstrumentFormat.Reading(SimulationProbes.ReadValue(result, signal), signal.Unit);
            readings[1] = "—";
            canvasReadings[instrument.Id] = readings;
            var status = result == null
                ? (ac ? "尚未运行瞬态 · 按 F5 采集交流有效值" : "尚未运行工作点 · 按 F5 读取直流值")
                : "运行 #" + (ac ? scopeSequence : meterSequence) + " · " + InstrumentSource(result) +
                  (wired ? "" : " · 接线不完整");
            WaveformStatistics stats = null;
            if (signal != null && ac && result.Analysis == "tran")
                stats = SignalMetrics.AnalyzeLastPeriods(result.Time, signal);
            window.Meter.ShowResult(result, signal, target, status, note, stats);
        }

        private void RefreshInstrumentMarkers()
        {
            var markers = new List<Tuple<InstrumentTerminal, string>>();
            var project = view.DisplayedProject;
            if (project != null && activeInstrumentId != null)
            {
                var instrument = FindInstrument(project, activeInstrumentId);
                InstrumentWindow window;
                var visible = instrumentWindows.TryGetValue(activeInstrumentId, out window) && window.Form.Visible;
                if (instrument != null && visible)
                {
                    string[] readings;
                    if (!canvasReadings.TryGetValue(activeInstrumentId, out readings)) readings = new string[0];
                    var ports = SchematicInstrument.Ports(instrument.EffectiveKind);
                    for (var pin = 0; pin < ports.Length; pin++)
                    {
                        var reading = pin < readings.Length ? readings[pin] : "—";
                        if (string.IsNullOrEmpty(reading) || reading == "—") continue;
                        var text = ports[pin] + " · " + reading;
                        markers.Add(Tuple.Create(new InstrumentTerminal(instrument.Id, pin), text));
                    }
                }
            }
            view.SetInstrumentMarkers(markers.ToArray());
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
                if (result.Analysis == "tran") { scopeResult = result; scopeSequence = ++resultSequence; }
                else if (result.Analysis == "ac") { acResult = result; acSequence = ++resultSequence; }
                else { meterResult = result; meterSequence = ++resultSequence; }
                RefreshInstruments(snapshot);
                ShowMessage(InstrumentTitle(project, instrument) + " · " + InstrumentSource(result) + " · " +
                    result.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms");
            }
            catch (OperationCanceledException) { ShowMessage("已停止仿真"); }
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
                var expanded = instrumentsNode.Nodes.Cast<TreeNode>().Where(node => node.IsExpanded).Select(node => node.Text).ToArray();
                instrumentsNode.Nodes.Clear();
                var place = new TreeNode("放置到原理图");
                AddInstrumentPlaceNode(place, SchematicInstrument.Scope, SchematicEditor.ScopeItem, "放置示波器");
                AddInstrumentPlaceNode(place, SchematicInstrument.FunctionGenerator, SchematicEditor.FunctionGeneratorItem, "放置函数信号发生器");
                AddInstrumentPlaceNode(place, SchematicInstrument.Multimeter, SchematicEditor.MultimeterItem, "放置数字万用表");
                AddInstrumentPlaceNode(place, SchematicInstrument.Voltmeter, SchematicEditor.VoltmeterItem, "放置电压表");
                AddInstrumentPlaceNode(place, SchematicInstrument.Ammeter, SchematicEditor.AmmeterItem, "放置电流表");
                AddInstrumentPlaceNode(place, SchematicInstrument.BodePlotter, SchematicEditor.BodePlotterItem, "放置波特图仪");
                AddInstrumentPlaceNode(place, SchematicInstrument.Wattmeter, SchematicEditor.WattmeterItem, "放置功率表");
                AddInstrumentPlaceNode(place, SchematicInstrument.LogicAnalyzer, SchematicEditor.LogicAnalyzerItem, "放置逻辑分析仪");
                instrumentsNode.Nodes.Add(place);
                var placed = new TreeNode("已放置仪器 (0)");
                var instruments = project == null ? new List<SchematicInstrument>() : project.Oscilloscopes ?? new List<SchematicInstrument>();
                placed.Text = "已放置仪器 (" + instruments.Count + ")";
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
                if (instruments.Count == 0) placed.Nodes.Add("尚未放置 · 从上方选择仪器").Tag = null;
                instrumentsNode.Nodes.Add(placed);
                if (firstBuild || expanded.Contains("放置到原理图")) place.Expand();
                placed.Expand();
                instrumentsNode.Expand();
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
            ShowMessage("已定位 " + id.Substring(0, Math.Min(8, id.Length)) + "… · 面板已打开");
        }
    }
}
