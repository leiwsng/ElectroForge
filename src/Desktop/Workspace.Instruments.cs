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
        private sealed class InstrumentWindow
        {
            internal SchematicInstrument Instrument;
            internal Form Form;
            internal ScopePanel Scope;
            internal MeterPanel Meter;
            internal Control Body { get { return (Control)Scope ?? Meter; } }
        }

        private readonly Dictionary<string, InstrumentWindow> instrumentWindows =
            new Dictionary<string, InstrumentWindow>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string[]> canvasReadings =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        private readonly TreeNode instrumentsNode = new TreeNode("虚拟仪器");
        private string activeInstrumentId;
        private Simulation scopeResult, meterResult;
        private int resultSequence, scopeSequence, meterSequence;
        private bool instrumentRunning;

        internal event Action InstrumentChanged;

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
            if (InstrumentChanged != null) InstrumentChanged();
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
            if (instrument.IsScope)
            {
                window.Scope = new ScopePanel(instrument, PersistInstrumentSettings,
                    () => RunInstrumentFromUi(instrument.Id), () => OpenSimulationSettings(1));
                window.Form = CreateToolWindow(InstrumentTitle(project, instrument), 1040, 600, window.Scope);
            }
            else
            {
                window.Meter = new MeterPanel(instrument, PersistInstrumentSettings,
                    () => RunInstrumentFromUi(instrument.Id),
                    () => OpenSimulationSettings(instrument.AcMode ? 1 : 0));
                window.Form = CreateToolWindow(InstrumentTitle(project, instrument), 760, 470, window.Meter);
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
                window.Instrument = instrument;
                if (window.Scope != null) window.Scope.Instrument = instrument;
                if (window.Meter != null) window.Meter.Instrument = instrument;
                window.Form.Text = InstrumentTitle(project, instrument) + " · " + project.Name;
            }
        }

        private void PersistInstrumentSettings(SchematicInstrument instrument)
        {
            // Settings live on the same instance the project holds, so only dirty state and
            // panel readouts need refreshing; solved results stay valid.
            dirty = true;
            revision++;
            Text = "ElectroForge · " + name.Text.Trim() + " *";
            RefreshChrome();
            RefreshInstrumentMarkers();
        }

        private void InvalidateInstruments(bool resetPanels = false)
        {
            scopeResult = meterResult = null;
            if (resetPanels) CloseAllInstrumentPanels();
            if (view.DisplayedProject != null) RefreshInstruments(view.DisplayedProject);
        }

        private void ShowSimulation(Simulation result, Project snapshot)
        {
            results.ShowResult(result);
            RememberInstrumentResult(result, snapshot);
        }

        private void RememberInstrumentResult(Simulation result, Project snapshot)
        {
            if (result.Analysis == "tran") { scopeResult = result; scopeSequence = ++resultSequence; }
            if (result.Analysis == "op") { meterResult = result; meterSequence = ++resultSequence; }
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
                targetA = "V(" + positive + ") − V(" + reference + ")";
                if (scopeResult != null) a = SimulationProbes.Difference(scopeResult, positive, reference);
            }
            else targetA = "A 未接线 · 连接 A+ 与 A−";
            if (SchematicConnections.TryGetScopeChannel(snapshot, id, 1, out positive, out reference))
            {
                targetB = "V(" + positive + ") − V(" + reference + ")";
                if (scopeResult != null) b = SimulationProbes.Difference(scopeResult, positive, reference);
            }
            else targetB = "B 未接线 · 连接 B+ 与 B−";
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
                        var text = ports[pin] + (pin % 2 == 0 && reading != "—" ? " · " + reading : "");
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
            var analysis = instrument.IsScope || instrument.AcMode ? "tran" : "op";
            var runRevision = revision;
            instrumentRunning = true;
            InstrumentWindow window;
            if (instrumentWindows.TryGetValue(id, out window))
            {
                if (window.Scope != null) window.Scope.SetBusy(true);
                else window.Meter.SetBusy(true);
            }
            try
            {
                var snapshot = Snapshot();
                runRevision = revision;
                if (analysis == "tran") scopeResult = null; else meterResult = null;
                RefreshInstruments(snapshot);
                Circuit.Validate(snapshot, true);
                var solver = ActiveSolver();
                ShowMessage(InstrumentTitle(project, instrument) + " · 正在求解…");
                var result = await Task.Run(() => solver.Run(snapshot, analysis));
                if (revision != runRevision) return;
                if (result.Analysis != analysis) throw new InvalidOperationException("求解器返回的分析与仪器请求不一致。");
                if (result.Analysis == "tran") { scopeResult = result; scopeSequence = ++resultSequence; }
                else { meterResult = result; meterSequence = ++resultSequence; }
                RefreshInstruments(snapshot);
                ShowMessage(InstrumentTitle(project, instrument) + " · " + InstrumentSource(result) + " · " +
                    result.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms");
            }
            catch (Exception error) { if (revision == runRevision) ShowMessage(error.Message, true); }
            finally
            {
                instrumentRunning = false;
                foreach (var item in instrumentWindows.Values)
                {
                    if (item.Scope != null) item.Scope.SetBusy(false);
                    if (item.Meter != null) item.Meter.SetBusy(false);
                }
                if (revision != runRevision) ScheduleSimulation();
            }
        }

        private static string InstrumentSource(Simulation result)
        {
            return result.Solver + " · " + (result.Analysis == "tran" ? "瞬态" : "工作点");
        }

        /// <summary>The unified instrument area: placeable instruments plus everything already
        /// placed in the current project, with locate/open built into each row.</summary>
        private void RefreshInstrumentTree(Project project)
        {
            explorer.BeginUpdate();
            try
            {
                var expanded = instrumentsNode.Nodes.Cast<TreeNode>().Where(node => node.IsExpanded).Select(node => node.Text).ToArray();
                instrumentsNode.Nodes.Clear();
                var place = new TreeNode("放置到原理图");
                AddInstrumentPlaceNode(place, SchematicInstrument.Scope, SchematicEditor.ScopeItem, "放置示波器");
                AddInstrumentPlaceNode(place, SchematicInstrument.Voltmeter, SchematicEditor.VoltmeterItem, "放置电压表");
                AddInstrumentPlaceNode(place, SchematicInstrument.Ammeter, SchematicEditor.AmmeterItem, "放置电流表");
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
                if (expanded.Contains("放置到原理图")) place.Expand();
                placed.Expand();
                instrumentsNode.Expand();
            }
            finally { explorer.EndUpdate(); }
        }

        private void AddInstrumentPlaceNode(TreeNode parent, string kind, string item, string label)
        {
            var node = parent.Nodes.Add(label);
            node.Tag = item;
            node.ToolTipText = SchematicInstrument.Model(kind) + " · 拨入画布或双击后点击落位";
        }

        private static string Wiring(Project project, SchematicInstrument instrument)
        {
            string positive, reference;
            if (instrument.IsScope)
            {
                var channels = new List<string>();
                for (var channel = 0; channel < 2; channel++)
                    if (SchematicConnections.TryGetScopeChannel(project, instrument.Id, channel, out positive, out reference))
                        channels.Add(channel == 0 ? "A" : "B");
                return channels.Count == 0 ? "未接线" : string.Join("+", channels) + " 已接";
            }
            string[] nets;
            if (!SchematicConnections.TryGetInstrumentNets(project, instrument.Id, out nets)) return "未接线";
            return nets[0] == nets[1] ? "两端同网" : "已接";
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
