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
    internal sealed partial class Workspace : Form
    {
        private static readonly string[] AnalysisNames = { "直流工作点", "瞬态", "直流扫描", "交流扫频" };
        private static readonly string[] AnalysisModes = { "op", "tran", "dc", "ac" };
        private readonly UiTextBox name = new UiTextBox { AccessibleName = "工程名称", Dock = DockStyle.Fill };
        private readonly DataGridView circuit = MakeGrid();
        private readonly UiPicker examples = Picker(Samples.Names);
        private readonly UiPicker kinds = Picker(Circuit.Kinds.Select(Circuit.Label).ToArray());
        private readonly UiPicker analysis = Picker(AnalysisNames);
        private readonly NumericUpDown duration = TimeBox("仿真时长（毫秒）", 5);
        private readonly NumericUpDown interval = TimeBox("采样步长（毫秒）", 0.01M);
        private readonly HeaderBar header = new HeaderBar();
        private readonly StatusStrip status = new StatusStrip { Hint = "F5 运行仿真 · 右键/中键/空格拖动画布 · 滚轮缩放 · Ctrl+S 保存" };
        private readonly SchematicEditor view = new SchematicEditor();
        private readonly Results results = new Results();
        private readonly UiTabs tabs = new UiTabs { Dock = DockStyle.Fill };
        private readonly FlowLayoutPanel actions = Toolbar();
        private string solverPath = SpiceSolver.Find();
        private readonly PluginRegistry plugins = new PluginRegistry();
        private readonly UiCheck live = new UiCheck { Text = "实时", Switch = true, AutoSize = true, Margin = new Padding(2, 1, 8, 0) };
        private readonly System.Windows.Forms.Timer rerun = new System.Windows.Forms.Timer { Interval = 350 };
        private UiButton runButton, runTransientButton, pauseButton, stopButton;
        private CancellationTokenSource activeRunCancellation;
        private bool simPaused;
        private bool pendingAfterPause;
        private readonly NumericUpDown light = new UiNumeric { AccessibleName = "光照", Maximum = 10000000, Width = 96, Height = 30, Margin = new Padding(0, 1, 6, 0), Value = 300 };
        private readonly NumericUpDown temp = new UiNumeric { AccessibleName = "温度", Minimum = -100, Maximum = 250, DecimalPlaces = 1, Width = 82, Height = 30, Margin = new Padding(0, 1, 6, 0), Value = 27 };
        private readonly TabPage modelTab = new TabPage("三维预览") { BackColor = Theme.Surface };
        private Preview3D modelView;
        private bool modelStale = true;
        private string solverExtension;
        private int revision;
        private int lastSolvedRevision;
        private int lastSolveMs;
        private int lastSignalCount;
        private Project project;
        private string path;
        private bool dirty;
        private bool loading;
        private bool running;
        private readonly ProjectAgentPanel agentPanel = new ProjectAgentPanel();
        private Project beforeAgent;
        private int agentAppliedRevision;
        private ToolStripItem undoAgent;

        private readonly bool deferredStartup;
        private StartupOverlay startupOverlay;
        private bool blenderChecked;

        private void EnsureBlenderPlugin()
        {
            if (blenderChecked) return;
            blenderChecked = true;
            if (BlenderPlugin.Find() != null) plugins.Register(new BlenderPlugin());
        }

        internal Workspace(bool deferredStartup = false)
        {
            this.deferredStartup = deferredStartup;
            Text = "ElectroForge";
            AccessibleName = "ElectroForge 中文电路工作台";
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            MinimumSize = new Size(860, 575);
            Size = new Size(1780, 1040);
            Load += delegate
            {
                var area = Screen.FromControl(this).WorkingArea;
                MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
                var targetW = Math.Min(1820, Math.Max(MinimumSize.Width, area.Width - 16));
                var targetH = Math.Min(1080, Math.Max(MinimumSize.Height, area.Height - 16));
                Size = new Size(Math.Min(targetW, area.Width), Math.Min(targetH, area.Height));
                Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
            };
            BackColor = Theme.AppBg;
            ForeColor = Theme.Ink;
            Font = Theme.Body;
            KeyPreview = true;
            KeyUp += delegate(object sender, KeyEventArgs args)
            {
                if (modelView != null) modelView.ReleaseDriveKey(args.KeyCode);
            };
            Deactivate += delegate
            {
                if (modelView != null) modelView.ReleaseAllDriveKeys();
            };
            Theme.ApplyDarkTitleBar(this);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.AppBg };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            Controls.Add(root);
            WireHeader();
            root.Controls.Add(Header(), 0, 0);

            actions.Padding = new Padding(10, 5, 10, 3);
            undoButton = Button("撤销", "undo", delegate { UndoSchematic(); });
            redoButton = Button("重做", "redo", delegate { RedoSchematic(); });
            undoButton.AccessibleDescription = "Ctrl+Z";
            redoButton.AccessibleDescription = "Ctrl+Y 或 Ctrl+Shift+Z";
            tips.SetToolTip(undoButton, "撤销 (Ctrl+Z)");
            tips.SetToolTip(redoButton, "重做 (Ctrl+Y / Ctrl+Shift+Z)");
            examples.Width = 148;
            analysis.Width = 112;
            runButton = Button("运行", "play", async delegate { await Run(true); }, true);
            runTransientButton = Button("瞬态", "scope", async delegate { await Run(true, "tran"); });
            pauseButton = Button("暂停", "pause", delegate { TogglePauseSimulation(); });
            stopButton = Button("停止", "stop", delegate { StopSimulation(); });
            var resultsButton = Button("仿真结果", "scope", delegate { ShowDetails(1); });
            var readoutsToggle = new UiCheck { Text = "就地读数", Switch = true, Checked = true, AutoSize = true, Margin = new Padding(2, 1, 8, 0) };
            readoutsToggle.CheckedChanged += delegate { view.ShowLiveReadouts = readoutsToggle.Checked; };
            tips.SetToolTip(runButton, "按当前分析模式运行仿真 (F5)");
            tips.SetToolTip(runTransientButton, "直接运行瞬态分析并刷新示波器波形 (Shift+F5)");
            tips.SetToolTip(pauseButton, "暂停/继续实时仿真，冻结当前波形与仪表读数");
            tips.SetToolTip(stopButton, "立即中止正在运行的仿真并关闭实时求解");
            tips.SetToolTip(live, "停止编辑约 350 ms 后重算电路及各台仪器。关闭仪器窗口仍可在画布上查看读数。");
            tips.SetToolTip(resultsButton, "打开独立结果窗口，查看仿真结果、元件参数和测量诊断");
            tips.SetToolTip(readoutsToggle, "在原理图命名节点与元件旁直接显示仿真电压与电流");
            var openBtn = Button("", "open", delegate { Open(); });
            var saveBtn = Button("", "save", delegate { Save(); });
            var newBtn = Button("", "new", delegate { Replace(Project.Create("未命名工程"), null); });
            foreach (var ib in new[] { newBtn, openBtn, saveBtn }) { ib.AutoSize = false; ib.Size = new Size(34, 30); ib.MinimumSize = new Size(34, 30); ib.Padding = Padding.Empty; }
            tips.SetToolTip(newBtn, "新建空白工程 (Ctrl+N)");
            tips.SetToolTip(openBtn, "打开工程… (Ctrl+O)");
            tips.SetToolTip(saveBtn, "保存工程 (Ctrl+S)");
            actions.Controls.AddRange(new Control[] {
                newBtn, openBtn, saveBtn,
                undoButton, redoButton,
                Separator(),
                analysis, Button("设置", "settings", delegate { OpenSimulationSettings(); }),
                runTransientButton, pauseButton, stopButton, live, readoutsToggle,
                Separator(),
                resultsButton, MakeToolsButton()
            });
            UpdateTransportButtons();
            actions.Dock = DockStyle.Top;
            actions.BackColor = Theme.Surface;
            actions.WrapContents = true;
            actions.AutoSize = true;
            actions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            root.SizeChanged += delegate
            {
                actions.MaximumSize = new Size(root.ClientSize.Width, 0);
            };
            root.Controls.Add(actions, 0, 1);

            var connections = new TabPage("原理图") { BackColor = Theme.Surface, Padding = new Padding(0) };
            connections.Controls.Add(view);
            var simulationTab = new TabPage("仿真结果") { BackColor = Theme.Surface };
            simulationTab.Controls.Add(results);
            tabs.TabPages.Add(connections);
            tabs.TabPages.Add(modelTab);
            var properties = new TabPage("元件参数") { BackColor = Theme.Surface };
            properties.Controls.Add(Editor());
            details.TabPages.Add(properties);
            details.TabPages.Add(simulationTab);
            var diagnosisTab = new TabPage("测量与诊断") { BackColor = Theme.Surface };
            details.Padding = new Point(12, 5);
            diagnosisTab.Controls.Add(CreateDiagnosisPanel());
            details.TabPages.Add(diagnosisTab);
            AddInstruments();
            tabs.SelectedIndexChanged += delegate
            {
                if (tabs.SelectedTab != connections) view.CancelPlacement();
                if (!switchingStage && tabs.SelectedTab == modelTab && currentStage == 1) Refresh3D();
                OnBenchTabChanged();
            };
            root.Controls.Add(Workbench(), 0, 2);
            root.Controls.Add(status, 0, 3);

            agentPanel.ReadProject = () => Snapshot();
            agentPanel.Solver = ActiveSolver;
            agentPanel.ReadMeasurements = () => observations == null ? null : observations.ToList();
            agentPanel.ReadModules = AgentModules;
            agentPanel.Revision = () => revision;
            agentPanel.Analysis = CurrentAnalysis;
            agentPanel.UseResult = ApplyAgentResult;
            if (deferredStartup)
            {
                startupOverlay = new StartupOverlay();
                Controls.Add(startupOverlay);
                startupOverlay.Start();
                Shown += async delegate
                {
                    if (startupOverlay == null || IsDisposed) return;
                    try
                    {
                        startupOverlay.SetProgress(0.22, "正在解析 KiCad 9.0 符号库…");
                        var preloaded = await Task.Run(() => ReadBundledLibraryFiles());
                        if (IsDisposed) return;
                        startupOverlay.SetProgress(0.72, "正在构建元件库与默认工程…");
                        CanvasCommand(() => ApplyBundledLibrary(preloaded));
                        SetProject(CreateWorkspaceSample(Samples.Divider), null);
                        SetStage(0);
                        startupOverlay.SetProgress(1.0, "工作台已就绪");
                        await Task.Delay(180);
                    }
                    finally
                    {
                        if (startupOverlay != null && !startupOverlay.IsDisposed)
                        {
                            startupOverlay.StopAndHide();
                            startupOverlay = null;
                        }
                    }
                };
            }
            else
            {
                SetProject(CreateWorkspaceSample(Samples.Divider), null);
                SetStage(0);
            }
            name.TextChanged += delegate { Changed(); RefreshExplorer(); };
            circuit.CellBeginEdit += BeginPartHistory;
            circuit.CellEndEdit += EndPartHistory;
            duration.ValueChanged += delegate { Changed(); };
            interval.ValueChanged += delegate { Changed(); };
            light.ValueChanged += delegate { Changed(); RefreshConnections(); };
            temp.ValueChanged += delegate { Changed(); RefreshConnections(); };
            analysis.SelectedIndexChanged += delegate
            {
                UpdateTiming();
                if (!loading) Changed();
            };
            live.CheckedChanged += delegate
            {
                if (live.Checked && !simPaused) ScheduleSimulation();
                else rerun.Stop();
                UpdateTransportButtons();
            };
            rerun.Tick += async delegate
            {
                if (running || instrumentRunning || simPaused) return;
                rerun.Stop();
                if (live.Checked && currentStage == 0) await Run(false);
            };
            view.Wire += (from, to) => ChangeSchematic(() => SchematicConnections.Connect(Snapshot(), from, to));
            view.CanvasMenu += BuildCanvasMenu;
            view.Disconnect += (id, terminal) => ChangeSchematic(() => Devices.Disconnect(Snapshot(), id, terminal));
            view.RemoveWire += id => ChangeSchematic(() => SchematicConnections.RemoveWire(Snapshot(), id));
            view.EditRoute += (id, points) => ChangeSchematic(() => SchematicConnections.SetRoute(Snapshot(), id, points));
            view.BranchWire += (id, position, from) => ChangeSchematic(() => SchematicConnections.Branch(Snapshot(), id, position.X, position.Y, from));
            view.RemoveItem += id => ChangeSchematic(() => SchematicConnections.RemoveItem(Snapshot(), id));
            view.PlaceItem += PlaceSchematicItem;
            view.Mirror += id => ChangeSchematic(() =>
            {
                var next = Snapshot();
                var part = next.Parts.Single(item => item.Id == id);
                part.Mirrored = !LayoutItem.IsMirrored(part);
                return next;
            });
            view.Rotate += id => ChangeSchematic(() =>
            {
                var next = Snapshot();
                var part = next.Parts.Single(item => item.Id == id);
                part.Rotation = (part.Rotation + 1) % 4;
                return next;
            });
            view.Probe += async net => await Probe(result => SimulationProbes.Voltage(result, net));
            view.SimulationSettings += () => OpenSimulationSettings();
            view.ProbeDifference += async (positive, negative) =>
                await Probe(result => SimulationProbes.Difference(result, positive, negative));
            view.ProbeReference += net => ShowMessage("已选正端 " + net + " · 右键选参考端，或 Ctrl+Shift 点击参考端");
            view.ProbeCurrent += async id =>
            {
                try
                {
                    var part = Devices.Expand(Snapshot()).SingleOrDefault(item => item.Id == id);
                    if (part != null) await Probe(result => SimulationProbes.Current(result, part));
                }
                catch (InvalidDataException error) { ShowMessage(error.Message, true); }
            };
            view.MoveItems += MoveOnSchematic;
            view.Edit += EditOnSchematic;
            view.InspectDevice += InspectModule;
            results.NetworkLocateRequested += net =>
            {
                if (string.IsNullOrEmpty(net)) return;
                SetStage(0);
                view.HighlightNetwork(net);
            };
            FormClosed += delegate { StopSimulation(); rerun.Dispose(); searchDebounce.Dispose(); };
            FormClosing += delegate(object _, FormClosingEventArgs e) { if (running || instrumentRunning || agentPanel.Running || !CanReplace()) e.Cancel = true; };
            KeyDown += async delegate(object _, KeyEventArgs e)
            {
                if (HandleGlobalShortcut(e.KeyData)) { e.SuppressKeyPress = true; return; }
                if (running) return;
                if (currentStage == 1 && modelView != null && modelView.HandleDriveKey(e.KeyData))
                { e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.F5 && e.Shift) { e.SuppressKeyPress = true; await Run(true, "tran"); }
                else if (e.KeyCode == Keys.F5) { e.SuppressKeyPress = true; await RunPrimaryAction(); }
            };
        }

        internal bool HandleGlobalShortcut(Keys keyData)
        {
            if (keyData == Keys.F1) { OpenUserGuide(); return true; }
            if (running) return false;
            if (keyData == (Keys.Control | Keys.Shift | Keys.H)) { ShowStartHub(); return true; }
            if (keyData == (Keys.Control | Keys.N)) { Replace(Project.Create("未命名工程"), null); SetStage(0); return true; }
            if (keyData == (Keys.Control | Keys.S)) { Save(); return true; }
            if (keyData == (Keys.Control | Keys.O)) { Open(); return true; }
            if (keyData == (Keys.Control | Keys.K)) { ShowCommandPalette(); return true; }
            if (keyData == (Keys.Control | Keys.J)) { ToggleAgent(); return true; }
            if (keyData == (Keys.Control | Keys.D1)) { SetStage(0); return true; }
            if (keyData == (Keys.Control | Keys.D2)) { SetStage(1); return true; }
            return false;
        }

        private Control Header()
        {
            header.SolverReady = solverPath != null;
            return header;
        }

        private void RefreshChrome()
        {
            header.ProjectName = name.Text.Trim();
            header.Dirty = dirty;
            header.SolverReady = solverPath != null;
            header.PhysicsRunning = modelView != null && modelView.IsForgeRunMode;
            header.Invalidate();
            status.SolverReady = solverPath != null;
            status.Invalidate();
            RefreshWorkflowGuide();
        }

        private Control Editor()
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                BackColor = Theme.Surface, Padding = new Padding(12, 8, 12, 8), Margin = Padding.Empty };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            var tools = Toolbar();
            name.Dock = DockStyle.None;
            name.Width = 214;
            name.Height = 30;
            name.Margin = new Padding(0, 1, 10, 0);
            kinds.Width = 122;
            tools.WrapContents = true;
            tools.AutoSize = true;
            tools.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            panel.RowStyles[0].SizeType = SizeType.AutoSize;
            tools.Controls.AddRange(new Control[] {
                BarLabel("工程名称"), name,
                kinds, Button("添加元件", "plus", delegate { AddPart(); }), Button("放置 GND", delegate { AddGround(); }),
                Button("移除选中", "trash", delegate { RemovePart(); })
            });
            panel.Controls.Add(tools, 0, 0);

            circuit.AccessibleName = "可编辑的电路元件表";
            circuit.ReadOnly = false;
            circuit.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            circuit.Columns.Add(new DataGridViewTextBoxColumn { Name = "ref", HeaderText = "位号", FillWeight = 52, SortMode = DataGridViewColumnSortMode.NotSortable });
            circuit.Columns.Add(new DataGridViewTextBoxColumn { Name = "kind", HeaderText = "类型", FillWeight = 110, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
            circuit.Columns.Add(new DataGridViewTextBoxColumn { Name = "positive", HeaderText = "端子 +", FillWeight = 71, SortMode = DataGridViewColumnSortMode.NotSortable });
            circuit.Columns.Add(new DataGridViewTextBoxColumn { Name = "negative", HeaderText = "端子 −", FillWeight = 71, SortMode = DataGridViewColumnSortMode.NotSortable });
            circuit.Columns.Add(new DataGridViewTextBoxColumn { Name = "value", HeaderText = "数值", FillWeight = 83, SortMode = DataGridViewColumnSortMode.NotSortable });
            circuit.Columns.Add(new DataGridViewTextBoxColumn { Name = "unit", HeaderText = "单位", FillWeight = 43, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
            circuit.ShowCellToolTips = true;
            circuit.CellFormatting += (sender, args) =>
            {
                if (args.RowIndex < 0 || (args.ColumnIndex != 2 && args.ColumnIndex != 3) ||
                    (circuit.IsCurrentCellInEditMode && circuit.CurrentCellAddress == new Point(args.ColumnIndex, args.RowIndex))) return;
                var cell = circuit.Rows[args.RowIndex].Cells[args.ColumnIndex];
                if (cell.ToolTipText.Length == 0 || !(cell.Tag is string)) return;
                args.Value = cell.Tag;
                args.FormattingApplied = true;
            };
            panel.Controls.Add(circuit, 0, 1);

            var strip = new Panel { Dock = DockStyle.Fill, BackColor = Theme.SurfaceAlt, Margin = Padding.Empty };
            strip.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, strip.Width, 0);
            };
            var timings = Toolbar();
            timings.Padding = new Padding(10, 7, 0, 0);
            timings.Controls.AddRange(new Control[] { BarLabel("时长 (ms)"), duration, BarLabel("步长 (ms)"), interval,
                BarLabel("光照 (lx)"), light, BarLabel("温度 (°C)"), temp });
            strip.Controls.Add(timings);
            panel.Controls.Add(strip, 0, 2);
            return panel;
        }

        internal static DataGridView MakeGrid()
        {
            return Theme.Grid();
        }

        internal static FlowLayoutPanel Toolbar()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        }

        internal static UiButton Button(string text, EventHandler handler, bool primary = false)
        {
            return Button(text, null, handler, primary, ButtonKind.Normal);
        }

        internal static UiButton Button(string text, string icon, EventHandler handler, bool primary = false)
        {
            return Button(text, icon, handler, primary, ButtonKind.Normal);
        }

        internal static UiButton Button(string text, string icon, EventHandler handler, bool primary, ButtonKind kind)
        {
            var button = new UiButton { Text = text, Icon = icon, Kind = primary ? ButtonKind.Primary : kind,
                AutoSize = true, Margin = new Padding(0, 0, 6, 4) };
            button.Click += handler;
            return button;
        }

        internal static Control Separator()
        {
            return new Panel { Width = 1, Height = 22, BackColor = Theme.Border, Margin = new Padding(2, 5, 8, 4) };
        }

        internal static Label BarLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, Margin = new Padding(2, 8, 5, 4), ForeColor = Theme.Muted, Font = Theme.Small };
        }

        internal static UiPicker Picker(params string[] items)
        {
            var picker = new UiPicker { Width = 132, Margin = new Padding(0, 1, 6, 4) };
            picker.Items.AddRange(items);
            picker.DropDown += delegate
            {
                var textWidth = picker.Items.Cast<object>().Select(item =>
                    Theme.Measure(picker.GetItemText(item), picker.Font).Width).DefaultIfEmpty().Max();
                picker.DropDownWidth = Math.Max(picker.Width, textWidth + 20 + SystemInformation.VerticalScrollBarWidth);
            };
            if (items.Length > 0) picker.SelectedIndex = 0;
            return picker;
        }

        private static NumericUpDown TimeBox(string label, decimal value)
        {
            return new UiNumeric { AccessibleName = label, Minimum = 0.000001M, Maximum = 1000000,
                DecimalPlaces = 6, Increment = 0.001M, Value = value, Width = 104, Height = 30, Margin = new Padding(0, 1, 6, 0) };
        }

        private void UpdateTiming()
        {
            duration.Enabled = interval.Enabled = !running && analysis.SelectedIndex == 1;
        }

        private void Changed(bool keepModelFresh = false)
        {
            if (loading) return;
            if (!schematicHistoryChange) ClearSchematicHistory();
            dirty = true;
            revision++;
            UpdateAgentActions();
            if (!keepModelFresh) modelStale = true;
            Text = "ElectroForge · " + name.Text.Trim() + " *";
            if (!simPaused)
            {
                if (running || instrumentRunning)
                {
                    var cts = activeRunCancellation;
                    if (cts != null)
                    {
                        try { cts.Cancel(); } catch (ObjectDisposedException) { }
                    }
                }
                results.ShowResult(null);
                InvalidateInstruments();
            }
            else { pendingAfterPause = true; results.MarkFrozen(); InvalidateInstruments(); }
            clearDiagnosis();
            ScheduleSimulation();
            RefreshChrome();
        }

        private void ScheduleSimulation()
        {
            if (!live.Checked || loading || simPaused || currentStage != 0) return;
            // In-process libngspice solves in <1 ms, enabling smooth 60 FPS interactive parameter/instrument updates.
            rerun.Interval = NativeNgspiceRuntime.FindDll(solverPath) != null ? 16 : 350;
            rerun.Stop();
            rerun.Start();
        }

        private void UpdateTransportButtons()
        {
            var busy = running || instrumentRunning;
            if (runButton != null) runButton.Enabled = !busy;
            if (runTransientButton != null) runTransientButton.Enabled = !busy;
            if (pauseButton != null)
            {
                pauseButton.Text = simPaused ? "继续" : "暂停";
                pauseButton.Icon = simPaused ? "play" : "pause";
                pauseButton.Kind = simPaused ? ButtonKind.Tinted : ButtonKind.Normal;
                pauseButton.Enabled = !busy;
            }
            if (stopButton != null) stopButton.Enabled = busy || live.Checked || simPaused;
            foreach (var window in instrumentWindows.Values)
            {
                window.SetBusy(busy);
                window.Form.Text = InstrumentWindowTitle(project, window.Instrument);
            }
            if (header != null) { header.Busy = busy; header.Invalidate(); }
        }

        private void TogglePauseSimulation()
        {
            simPaused = !simPaused;
            if (simPaused)
            {
                rerun.Stop();
                ShowMessage("仿真已暂停 · 当前波形与仪表读数已冻结，点击“继续”恢复");
            }
            else
            {
                ShowMessage("已继续仿真");
                if (pendingAfterPause)
                {
                    pendingAfterPause = false;
                    if (live.Checked) ScheduleSimulation();
                    else { results.ShowResult(null); InvalidateInstruments(); }
                }
            }
            UpdateTransportButtons();
        }

        private void StopSimulation()
        {
            rerun.Stop();
            var cancelled = false;
            var cts = activeRunCancellation;
            if (cts != null)
            {
                try { cts.Cancel(); cancelled = true; } catch (ObjectDisposedException) { }
            }
            if (live.Checked) live.Checked = false;
            simPaused = false;
            pendingAfterPause = false;
            UpdateTransportButtons();
            if (cancelled) ShowMessage("正在停止仿真…");
            else if (!IsDisposed) ShowMessage("已停止仿真");
        }

        private Simulation ExecuteSolver(ISolver solver, Project snapshot, string mode, CancellationToken token)
        {
            var spice = solver as SpiceSolver;
            var solution = spice != null ? spice.Run(snapshot, mode, token) : solver.Run(snapshot, mode);
            ValidateReadings(solution, mode);
            return solution;
        }

        private static void ValidateReadings(Simulation solution, string mode)
        {
            if (solution == null || solution.Analysis != mode || solution.Signals == null || solution.Signals.Count == 0)
                throw new InvalidDataException("求解结果为空或分析类型不匹配。");
            var axis = mode == "ac" ? solution.FrequencyHz : mode == "dc" ? solution.SweepVolts : solution.Time;
            if (mode != "op")
            {
                if (axis == null || axis.Count == 0) throw new InvalidDataException("求解结果缺少采样坐标。");
                for (var i = 0; i < axis.Count; i++)
                    if (!Circuit.Finite(axis[i]) || (mode == "ac" && axis[i] <= 0) || (i > 0 && axis[i] < axis[i - 1]))
                        throw new InvalidDataException("采样坐标无效或顺序错误。");
            }
            var count = mode == "op" ? 1 : axis.Count;
            Func<List<double>, bool> valid = samples => samples != null && samples.Count == count && samples.All(Circuit.Finite);
            foreach (var signal in solution.Signals)
                if (signal == null || string.IsNullOrWhiteSpace(signal.Name) || string.IsNullOrWhiteSpace(signal.Unit) ||
                    !valid(signal.Values) || (mode == "ac" && (!valid(signal.Real) || !valid(signal.Imaginary))))
                    throw new InvalidDataException("信号名、单位、采样点数或数值无效，已停止显示。");
        }

        private void ShowMessage(string text, bool error = false)
        {
            status.Message = text.Replace('\r', ' ').Replace('\n', ' ');
            status.Error = error;
            status.Invalidate();
        }

        private void SetProject(Project next, string openedPath)
        {
            view.CancelPlacement();
            ClearSchematicHistory();
            loading = true;
            try
            {
                project = next;
                path = openedPath;
                revision++;
                lastSolvedRevision = 0;
                lastSolveMs = 0;
                lastSignalCount = 0;
                UpdateAgentActions();
                modelStale = true;
                if (modelView != null) modelView.ClearImported();
                circuit.Rows.Clear();
                foreach (var part in next.Parts) AddRow(part);
                name.Text = next.Name;
                duration.Value = Math.Max(duration.Minimum, Math.Min(duration.Maximum, (decimal)(next.Stop * 1000)));
                interval.Value = Math.Max(interval.Minimum, Math.Min(interval.Maximum, (decimal)(next.Step * 1000)));
                var environment = next.Environment ?? Conditions.Default();
                light.Value = (decimal)environment.Lux;
                temp.Value = (decimal)environment.TempC;
                analysis.SelectedIndex = next.PreferredAnalysis == null
                    ? (Devices.Expand(next).Any(p => Circuit.IsTimeSource(p.Kind)) ? 1 : 0)
                    : Math.Max(0, Array.IndexOf(AnalysisModes, next.PreferredAnalysis));
                UpdateTiming();
                dirty = false;
                Text = "ElectroForge · " + next.Name;
                RefreshChrome();
                InvalidateInstruments(true);
                view.Project = next;
                UpdateTerminalCells(next);
                results.ShowResult(null);
                RestoreMeasurement();
                tabs.SelectedIndex = 0;
                detailsWindow.Hide();
                details.SelectedIndex = 0;
                if (currentStage != 0) SetStage(0);
                view.FitAll();
                RefreshExplorer();
                ShowMessage(solverPath != null ? "本机求解器已就绪 · F5 运行仿真" : "未找到 ngspice · 请检查软件旁的 solver 文件夹", solverPath == null);
            }
            finally { loading = false; }
            ScheduleSimulation();
        }

        private void AddRow(Part part)
        {
            int index = circuit.Rows.Add(part.Designator, Circuit.Label(part.Kind), part.Positive, part.Negative,
                part.Value.ToString("R", CultureInfo.InvariantCulture), Circuit.Unit(part.Kind));
            circuit.Rows[index].Tag = part;
        }

        private static string Cell(DataGridViewRow row, int column) { return Convert.ToString(row.Cells[column].Value).Trim(); }

        private Project Snapshot(bool validate = true)
        {
            if (!circuit.EndEdit()) throw new InvalidDataException("请先结束当前单元格编辑。");
            return ReadProject(validate, true);
        }

        private Project ReadOnlySnapshot()
        {
            return ReadProject(false, false);
        }

        private Project ReadProject(bool validate, bool deepCopy = true)
        {
            var snapshot = Project.Create(name.Text.Trim());
            snapshot.Id = project.Id;
            snapshot.Devices = project.Devices;
            snapshot.References = project.References;
            snapshot.Wires = project.Wires;
            snapshot.Grounds = project.Grounds;
            snapshot.Junctions = project.Junctions;
            snapshot.Oscilloscopes = project.Oscilloscopes;
            snapshot.Sweep = project.Sweep;
            snapshot.AcSweep = project.AcSweep;
            snapshot.Mechanical = project.Mechanical;
            // The hidden Forge view may still belong to another project or undo revision.
            snapshot.Blocks = project.Blocks;
            snapshot.BenchmarkKey = project.BenchmarkKey;
            snapshot.BenchmarkRuleVersion = !string.IsNullOrEmpty(snapshot.BenchmarkKey)
                ? (project.BenchmarkRuleVersion > 0 ? project.BenchmarkRuleVersion : EngineeringBenchmarks.CurrentRuleVersion)
                : 0;
            snapshot.PreferredAnalysis = CurrentAnalysis();
            snapshot.Environment = new Conditions { Lux = (double)light.Value, TempC = (double)temp.Value };
            snapshot.Stop = (double)(duration.Value / 1000);
            snapshot.Step = (double)(interval.Value / 1000);
            foreach (DataGridViewRow row in circuit.Rows)
            {
                var source = (Part)row.Tag;
                double value;
                if (!Circuit.TryParseEngineeringValue(Cell(row, 4), out value))
                    throw new InvalidDataException(Cell(row, 0) + " 的数值无效，可使用十进制、科学计数法或工程单位，例如 2.2k、2200、10u 或 1e-6。");
                snapshot.Parts.Add(new Part { Id = source.Id, Kind = source.Kind, Designator = Cell(row, 0),
                    Positive = Circuit.Net(Cell(row, 2)), Negative = Circuit.Net(Cell(row, 3)), Value = value,
                    X = source.X, Y = source.Y, Mirrored = source.Mirrored, Rotation = source.Rotation, LibrarySymbol = source.LibrarySymbol,
                    PhaseDegrees = source.PhaseDegrees, FrequencyHz = source.FrequencyHz,
                    ControlPositive = source.ControlPositive, ControlNegative = source.ControlNegative,
                    ImportedSymbol = source.ImportedSymbol });
            }
            if (validate) Circuit.Validate(snapshot, false);
            return deepCopy ? ProjectStore.Copy(snapshot) : snapshot;
        }

        private void RefreshConnections()
        {
            try
            {
                var next = Snapshot();
                RefreshConnections(next);
            }
            catch (InvalidDataException error) { ShowMessage(error.Message, true); }
        }

        private void RefreshConnections(Project next)
        {
            view.Project = next;
            UpdateTerminalCells(next);
        }

        private void UpdateTerminalCells(Project next)
        {
            var nets = SchematicConnections.Resolve(next);
            var aliases = Circuit.BuildReadableNetAliases(next);
            var counts = nets.Values.GroupBy(net => net).ToDictionary(group => group.Key, group => group.Count());
            foreach (DataGridViewRow row in circuit.Rows)
                for (var index = 0; index < 2; index++)
                {
                    var cell = row.Cells[2 + index];
                    var raw = Cell(row, 2 + index);
                    var resolved = nets[new SchematicTerminal(((Part)row.Tag).Id, index)];
                    Tuple<string, string> alias;
                    var isUnconnected = counts[resolved] == 1 && resolved.StartsWith("n_", StringComparison.Ordinal);
                    if (isUnconnected)
                    {
                        cell.Tag = "未接";
                        cell.ToolTipText = "未连接端子 · 原始网络 " + resolved + " · F2 编辑标签";
                    }
                    else if (aliases.TryGetValue(resolved, out alias))
                    {
                        cell.Tag = alias.Item1;
                        cell.ToolTipText = alias.Item1 + " (" + alias.Item2 + ") · 原始网络 " + resolved + " · F2 编辑标签";
                    }
                    else
                    {
                        cell.Tag = resolved;
                        cell.ToolTipText = "端子标签 " + raw + " · 实际网络 " + resolved + " · F2 编辑标签";
                    }
                }
            circuit.Invalidate();
        }

        private void AddPart() { BeginSchematicPlacement(Circuit.Kinds[kinds.SelectedIndex]); }
        private void AddGround() { BeginSchematicPlacement(SchematicEditor.GroundItem); }

        private void BeginSchematicPlacement(string kind, KiCadLibrarySymbol symbol = null)
        {
            if (running || instrumentRunning) return;
            var drawingSymbol = symbol ?? DefaultSchematicSymbol(kind);
            tabs.SelectedIndex = 0;
            view.BeginPlacement(kind, drawingSymbol == null ? null : drawingSymbol.Drawing,
                point => AddSchematicItem(kind, point, symbol));
        }

        private void PlaceSchematicItem(string kind, PointF position)
        {
            KiCadLibrarySymbol symbol;
            if (librarySymbols.TryGetValue(kind, out symbol)) AddSchematicItem(symbol.Kind, position, symbol);
            else AddSchematicItem(kind, position);
        }

        private void AddSchematicItem(string kind, PointF position, KiCadLibrarySymbol symbol = null)
        {
            if (running || instrumentRunning) return;
            try
            {
                var next = Snapshot();
                string id;
                if (SchematicEditor.IsInstrumentItem(kind))
                {
                    var instrument = SchematicConnections.PlaceInstrument(next, SchematicEditor.InstrumentKind(kind), position.X, position.Y);
                    id = instrument.Id;
                }
                else if (kind == SchematicEditor.GroundItem) id = SchematicConnections.PlaceGround(next, position.X, position.Y).Id;
                else
                {
                    var part = symbol == null ? next.AddUnconnected(kind, Circuit.DefaultValue(kind)) : symbol.Place(next);
                    if (symbol == null) UseStandardSymbol(part);
                    part.X = position.X;
                    part.Y = position.Y;
                    id = part.Id;
                }
                ApplySchematic(next);
                tabs.SelectedIndex = 0;
                view.SelectItem(id);
                if (kind == SchematicEditor.GroundItem) ShowMessage("已放置 GND · 请将要设为参考地的端子接到接地符号");
                else if (SchematicEditor.IsInstrumentItem(kind)) ShowMessage("已放置" + SchematicInstrument.Label(SchematicEditor.InstrumentKind(kind)) +
                    " · 用普通导线连接端子，双击打开独立面板");
                else ShowMessage("已放置" + Circuit.Label(kind) + " · 点击端子开始接线");
            }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }

        private void RemovePart()
        {
            if (circuit.CurrentRow == null) return;
            var id = ((Part)circuit.CurrentRow.Tag).Id;
            ChangeSchematic(() => SchematicConnections.RemoveItem(Snapshot(), id));
        }

        private bool CanReplace()
        {
            if (!dirty) return true;
            var choice = MessageBox.Show(this, "当前工程有未保存的改动。是否先保存？", "ElectroForge", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            return choice == DialogResult.No || (choice == DialogResult.Yes && Save());
        }

        private void Replace(Project next, string openedPath)
        {
            if (CanReplace()) SetProject(next, openedPath);
        }

        private void Open()
        {
            using (var dialog = new OpenFileDialog { Filter = "ElectroForge 工程 (*.efproj)|*.efproj|所有文件 (*.*)|*.*" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var loaded = ProjectStore.Load(dialog.FileName);
                    Replace(loaded, dialog.FileName);
                    RecentProjects.Record(dialog.FileName, loaded);
                }
                catch (Exception error) { ShowMessage("打开失败 · " + error.Message, true); }
            }
        }

        private void OpenSample()
        {
            var selected = (string)examples.SelectedItem;
            var fileName = selected == Samples.Lamp ? "light.efproj" : selected == Samples.Fan ? "fan.efproj" :
                selected == Samples.Fault ? "fault.efproj" : null;
            try
            {
                if (fileName == null) { Replace(CreateWorkspaceSample(selected), null); return; }
                var file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "examples", fileName);
                var sample = ProjectStore.Load(file);
                ResolveAssets(sample.References, file);
                Replace(sample, null);
            }
            catch (Exception error) { ShowMessage("载入示例失败 · " + error.Message, true); }
        }

        private void Recover()
        {
            using (var dialog = new OpenFileDialog {
                Title = "选择需要恢复的原工程或备份",
                Filter = "工程和备份 (*.efproj;*.efproj.bak)|*.efproj;*.efproj.bak" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var file = dialog.FileName;
                var backup = file.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ? file : ProjectStore.RecoveryPath(file);
                var recovered = ProjectStore.Load(backup);
                ResolveAssets(recovered.References, backup);
                if (!CanReplace()) return;
                SetProject(recovered, null);
                ShowMessage("已打开上次保存的备份 · 请另存为新工程");
            }
        }

        private bool Save()
        {
            try
            {
                var next = Snapshot();
                var destination = path;
                if (currentStage == 0 && next.Blocks != null && next.Blocks.CircuitLinks != null)
                    next.Blocks = BlockCircuitSync.SyncFromProject(next);
                if (destination == null)
                {
                    using (var dialog = new SaveFileDialog { Filter = "ElectroForge 工程 (*.efproj)|*.efproj", DefaultExt = "efproj", FileName = "电路工程.efproj" })
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                        destination = dialog.FileName;
                    }
                }
                ProjectStore.Save(destination, next, true);
                project = next;
                path = destination;
                dirty = false;
                RecentProjects.Record(destination, next);
                Text = "ElectroForge · " + next.Name;
                RefreshChrome();
                ShowMessage("已保存 · " + Path.GetFileName(destination));
                return true;
            }
            catch (Exception error) { ShowMessage("保存失败 · " + error.Message, true); return false; }
        }

        private async Task Run(bool manual, string overrideMode = null)
        {
            if (running || instrumentRunning) return;
            if (simPaused && manual) { simPaused = false; pendingAfterPause = false; }
            lastSolvedRevision = 0;
            results.ShowResult(null);
            view.SetLiveSimulation(null, null);
            RefreshWorkflowGuide();
            var currentRevision = revision;
            CancellationTokenSource cts = null;
            try
            {
                var next = Snapshot();
                currentRevision = revision;
                Circuit.Validate(next, true);
                var mode = overrideMode ?? CurrentAnalysis();
                var solver = ActiveSolver();
                running = true;
                cts = new CancellationTokenSource();
                activeRunCancellation = cts;
                var busyTitle = mode == "tran" ? "正在运行瞬态仿真…" : mode == "ac" ? "正在执行交流扫频…" :
                    mode == "dc" ? "正在运行直流扫描…" : "正在求解电路工作点…";
                results.SetBusy(true, busyTitle);
                UpdateTransportButtons();
                if (manual)
                {
                    circuit.Parent.Enabled = view.Enabled = false;
                    ShowMessage(busyTitle);
                }
                var token = cts.Token;
                var extraModes = live.Checked && next.Oscilloscopes != null
                    ? next.Oscilloscopes.Select(InstrumentAnalysisMode).Where(m => m != mode).Distinct().ToList()
                    : new List<string>();
                var primaryTask = Task.Run(() => ExecuteSolver(solver, next, mode, token));
                var extraTasks = extraModes.Select(extraMode => Task.Run(() =>
                {
                    try
                    {
                        return Tuple.Create(extraMode, ExecuteSolver(solver, next, extraMode, token), (Exception)null);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { return Tuple.Create(extraMode, (Simulation)null, ex); }
                })).ToList();

                var solved = await primaryTask;
                Tuple<string, Simulation, Exception>[] extraResults = extraTasks.Count > 0
                    ? await Task.WhenAll(extraTasks)
                    : new Tuple<string, Simulation, Exception>[0];

                if (token.IsCancellationRequested) return;
                if (revision != currentRevision || (!manual && (!live.Checked || simPaused))) return;
                var meterErrors = ApplySimulationBatch(solved, extraResults, next, currentRevision);
                if (token.IsCancellationRequested || revision != currentRevision) return;
                lastSolvedRevision = currentRevision;
                lastSolveMs = (int)solved.ElapsedMilliseconds;
                lastSignalCount = solved.Signals != null ? solved.Signals.Count : 0;
                RefreshWorkflowGuide();
                if (manual)
                {
                    ShowDetails(1);
                }
                if (!string.IsNullOrEmpty(meterErrors))
                {
                    ShowMessage("主分析完成，部分仪器未更新 · " + meterErrors, true);
                    return;
                }
                var output = solved.Analysis == "op" ? solved.Signals.FirstOrDefault(signal => signal.Name == "v(out)" || signal.Name == "v(fan)") : null;
                var brief = output == null ? "" : " · " + output.Name + " = " + output.Values[0].ToString("G5") + " " + output.Unit;
                ShowMessage((manual ? (mode == "tran" ? "瞬态仿真完成" : "仿真完成") : "实时仿真已更新") + " · " + solved.ElapsedMilliseconds + " ms" + brief +
                    (solved.Warnings != null && solved.Warnings.Count > 0 ? " · " + solved.Warnings.Count + " 条求解提示" : ""));
            }
            catch (OperationCanceledException)
            {
                if (revision == currentRevision) ShowMessage("已停止仿真");
            }
            catch (Exception error)
            {
                if (revision == currentRevision)
                {
                    lastSolvedRevision = 0;
                    results.ShowResult(null);
                    InvalidateInstruments();
                    RefreshWorkflowGuide();
                    ShowMessage(error.Message, true);
                }
            }
            finally
            {
                if (ReferenceEquals(activeRunCancellation, cts)) activeRunCancellation = null;
                if (cts != null) cts.Dispose();
                running = false;
                results.SetBusy(false);
                circuit.Parent.Enabled = view.Enabled = true;
                UpdateTiming();
                UpdateTransportButtons();
                if (revision != currentRevision && !simPaused) ScheduleSimulation();
            }
        }

        private string CurrentAnalysis() { return AnalysisModes[Math.Max(0, analysis.SelectedIndex)]; }

        private void UpdateAgentActions()
        {
            agentPanel.ProjectChanged();
            if (undoAgent != null) undoAgent.Enabled = beforeAgent != null && revision == agentAppliedRevision;
        }

        private void ApplyAgentResult(AgentRun run)
        {
            if (run.Draft != null)
            {
                beforeAgent = ProjectStore.Copy(Snapshot());
                SetProject(run.Draft, path);
                Changed();
                ShowMessage("AI 草稿已应用 · Ctrl+S 保存工程");
            }
            if (run.Simulation != null && (run.SimulationConditions == null ||
                ((double)temp.Value == run.SimulationConditions.TempC && (double)light.Value == run.SimulationConditions.Lux)))
            {
                analysis.SelectedIndex = Math.Max(0, Array.IndexOf(AnalysisModes, run.Simulation.Analysis));
                ShowSimulation(run.Simulation, Snapshot());
                ShowDetails(1);
                if (run.Draft == null) ShowMessage("AI 仿真已完成 · " + run.Simulation.ElapsedMilliseconds + " ms");
            }
            if (run.Draft != null) agentAppliedRevision = revision;
            if (run.Diagnosis != null) { showDiagnosis(run.Diagnosis); ShowDetails(2); }
            UpdateAgentActions();
            if (run.OpenMechanicalPlayback) OpenMotorPlayback(run);
        }

        private void UndoAgent()
        {
            if (beforeAgent == null || revision != agentAppliedRevision) return;
            SetProject(beforeAgent, path);
            beforeAgent = null;
            Changed();
            ShowMessage("已撤销 AI 工程修改");
        }
    }
}
