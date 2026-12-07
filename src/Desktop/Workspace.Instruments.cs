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
        private readonly TableLayoutPanel railInstruments = new TableLayoutPanel {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, RowCount = 0, Margin = new Padding(0, 2, 0, 2), Padding = Padding.Empty, BackColor = Theme.AppBg
        };
        private string activeInstrumentId;
        private Simulation scopeResult, meterResult;
        private int resultSequence, scopeSequence, meterSequence;
        private bool instrumentRunning;


        private void AddInstruments()
        {
            view.ProjectDisplayed += RefreshInstruments;
            tabs.SelectedIndexChanged += delegate { RefreshInstrumentMarkers(); };
        }

        private void ConfigureInstrumentWindow(Form window, string instrumentId)
        {
            window.MinimumSize = new Size(520, 380);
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

        /// <summary>Opens (or focuses) the independent panel of one placed instrument.</summary>
        private void OpenInstrumentPanel(string id)
        {
            view.CancelPlacement();
            var project = view.DisplayedProject ?? Snapshot();
            var instrument = FindInstrument(project, id);
            if (instrument == null) { ShowMessage("仪器已从工程移除。", true); return; }
            var window = EnsureInstrumentWindow(project, instrument);
            PlaceInstrumentWindow(window.Form);
            // Show(owner) throws if the form is already visible; repeated clicks from the
            // rail, canvas or toolbar must simply focus the existing panel.
            if (!window.Form.Visible) window.Form.Show(this);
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
            var area = Screen.FromControl(this).WorkingArea;
            if (instrument.IsScope)
            {
                window.Scope = new ScopePanel(instrument, PersistInstrumentSettings,
                    () => RunInstrumentFromUi(instrument.Id), () => OpenSimulationSettings(1), () => ReturnToInstrument(instrument.Id));
                window.Form = CreateToolWindow(InstrumentTitle(project, instrument),
                    Math.Max(520, Math.Min(1040, area.Width - 80)), Math.Max(360, Math.Min(600, area.Height - 80)), window.Scope);
            }
            else
            {
                window.Meter = new MeterPanel(instrument, PersistInstrumentSettings,
                    () => RunInstrumentFromUi(instrument.Id),
                    () => OpenSimulationSettings(instrument.AcMode ? 1 : 0), () => ReturnToInstrument(instrument.Id));
                window.Form = CreateToolWindow(InstrumentTitle(project, instrument),
                    Math.Max(520, Math.Min(760, area.Width - 80)), Math.Max(380, Math.Min(470, area.Height - 80)), window.Meter);
            }
            ConfigureInstrumentWindow(window.Form, instrument.Id);
            window.Form.MinimumSize = instrument.IsScope ? new Size(560, 520) : new Size(520, 380);
            instrumentWindows.Add(instrument.Id, window);
            return window;
        }

        private void ReturnToInstrument(string id)
        {
            InstrumentWindow instrument;
            if (instrumentWindows.TryGetValue(id, out instrument)) instrument.Form.Hide();
            Activate();
            tabs.SelectedIndex = 0;
            view.SelectItem(id);
            view.CenterOn(id);
            view.Focus();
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
            // Display settings do not change the netlist: mark the project dirty, but do not
            // bump the circuit revision, otherwise moving a cursor would discard a solve that
            // is still running and blank the trace.
            dirty = true;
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
            // Readings may come from a solved snapshot, but panels must stay bound to the
            // live project, otherwise setting changes would be written to a discarded copy.
            var live = view.DisplayedProject ?? snapshot;
            SyncInstrumentWindows(live);
            foreach (var window in instrumentWindows.Values.ToArray())
            {
                var instrument = FindInstrument(snapshot, window.Instrument.Id);
                if (instrument == null) { CloseInstrumentPanel(window.Instrument.Id); continue; }
                if (window.Scope != null) RefreshScopePanel(window, snapshot);
                else RefreshMeterPanel(window, snapshot);
            }
            RefreshRailInstruments(live);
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
            else targetA = "未接线 · 连接 A+ 与 A−";
            if (SchematicConnections.TryGetScopeChannel(snapshot, id, 1, out positive, out reference))
            {
                targetB = "V(" + positive + ") − V(" + reference + ")";
                if (scopeResult != null) b = SimulationProbes.Difference(scopeResult, positive, reference);
            }
            else targetB = "未接线 · 连接 B+ 与 B−";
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
            var stats = signal != null && ac && result.Analysis == "tran"
                ? SignalMetrics.AnalyzeLastPeriods(result.Time, signal) : null;
            var reading = signal == null ? "—" : stats == null
                ? InstrumentFormat.Reading(SimulationProbes.ReadValue(result, signal), signal.Unit)
                : InstrumentFormat.Compact(stats.Rms, signal.Unit) + " RMS";
            canvasReadings[instrument.Id] = new[] { reading, "—" };
            var status = result == null
                ? (ac ? "待重算 · 按 F5 采集交流有效值" : "待重算 · 按 F5 读取直流值")
                : "运行 #" + (ac ? scopeSequence : meterSequence) + " · " + InstrumentSource(result) +
                  (wired ? "" : target.Contains("两端同网") ? " · 两端同网" : " · 无可用读数");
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
        /// <summary>Unified instrument area on the right rail: every placed instrument is a
        /// button that locates it on the canvas and opens its independent panel.</summary>
        private void RefreshRailInstruments(Project project)
        {
            railInstruments.SuspendLayout();
            try
            {
                railInstruments.Controls.Clear();
                railInstruments.RowStyles.Clear();
                railInstruments.ColumnStyles.Clear();
                railInstruments.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                railInstruments.RowCount = 0;
                var instruments = project == null ? new List<SchematicInstrument>() :
                    project.Oscilloscopes ?? new List<SchematicInstrument>();
                AddRailCaption("已放置 (" + instruments.Count + ")");
                if (instruments.Count == 0)
                {
                    var empty = new Label { Text = "尚未放置仪器", ForeColor = Theme.Faint, Font = Theme.Small,
                        AutoSize = false, Height = 22, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft,
                        Margin = new Padding(6, 2, 0, 4) };
                    railInstruments.Controls.Add(empty, 0, railInstruments.RowCount);
                    railInstruments.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    railInstruments.RowCount++;
                    return;
                }
                var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var instrument in instruments)
                {
                    int number;
                    numbers.TryGetValue(instrument.EffectiveKind, out number);
                    numbers[instrument.EffectiveKind] = ++number;
                    var id = instrument.Id;
                    var button = new UiButton { Text = SchematicInstrument.Label(instrument.EffectiveKind) + number +
                        "\n" + Wiring(project, instrument),
                        Kind = ButtonKind.Normal, AlignLeft = true, AutoSize = false, Dock = DockStyle.Fill,
                        Height = 44, Font = Theme.Small, Padding = new Padding(5, 0, 5, 0), Margin = new Padding(0, 0, 0, 4) };
                    button.AccessibleName = "打开" + button.Text.Replace('\n', ' ') + "面板";
                    tips.SetToolTip(button, button.Text.Replace('\n', ' ') + " · " + SchematicInstrument.Model(instrument.EffectiveKind) + " · 点击定位并打开面板");
                    // Rebuilding the rail inside its own Click would dispose the clicked
                    // button; defer until the event has finished.
                    button.Click += delegate { BeginInvoke((Action)(() => LocateInstrument(id))); };
                    railInstruments.Controls.Add(button, 0, railInstruments.RowCount);
                    railInstruments.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    railInstruments.RowCount++;
                }
            }
            finally { railInstruments.ResumeLayout(); }
        }

        private void AddRailCaption(string text)
        {
            var caption = new Label { Text = text, ForeColor = Theme.Faint, Font = Theme.Small, AutoSize = false,
                Height = 20, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(6, 0, 0, 2) };
            railInstruments.Controls.Add(caption, 0, railInstruments.RowCount);
            railInstruments.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            railInstruments.RowCount++;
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
            var project = view.DisplayedProject;
            var instrument = project == null ? null : FindInstrument(project, id);
            OpenInstrumentPanel(id);
            view.SelectItem(id);
            view.CenterOn(id);
            ShowMessage((instrument == null ? "仪器" : InstrumentTitle(project, instrument)) + " · 已定位并打开面板");
        }
    }
}
