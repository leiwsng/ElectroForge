using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    /// <summary>Dual-stage navigation (2D circuit bench / 3D blocks), command palette, independent results window and AI bar.</summary>
    internal sealed partial class Workspace
    {
        private Panel benchShell;
        private WorkflowGuideBar workflowBar;
        private TableLayoutPanel designLayout;
        private Control explorerPanel;
        private float savedExplorerWidth;
        private Form detailsWindow;
        private Panel aiBar;
        private UiTextBox aiTaskBox;
        private Label aiStatus;
        private UiButton aiApplyButton;
        private int currentStage;
        private ContextMenuStrip toolsMenu;
        private ContextMenuStrip projectMenu;
        private ContextMenuStrip deliverMenu;
        private bool? mujocoAvailableCache;
        private bool IsMuJoCoAvailable()
        {
            if (!mujocoAvailableCache.HasValue) mujocoAvailableCache = MuJoCoRuntime.Probe().Available;
            return mujocoAvailableCache.Value;
        }

        private static readonly string[] StageHints =
        {
            "F5 运行仿真 · Shift+F5 瞬态 · Ctrl+K 命令箱 · Ctrl+Shift+H 启动台 · F1 使用指南",
            "F5 运行/停止 MuJoCo · 左键贴面放置 · R/F 旋转 · M 镜像 · W 接线 · Ctrl+1 返回 2D 电路 · F1 使用指南"
        };

        private void WireHeader()
        {
            header.StageSelected += SetStage;
            header.StartHubClicked += ShowStartHub;
            header.ThemeClicked += CycleTheme;
            header.CommandPaletteClicked += ShowCommandPalette;
            header.ProjectClicked += ShowProjectMenu;
            header.RunClicked += async delegate { await RunPrimaryAction(); };
        }

        private async System.Threading.Tasks.Task RunPrimaryAction()
        {
            if (currentStage == 1)
            {
                if (modelView == null) Refresh3D();
                if (modelView != null) modelView.ToggleForgeRunMode();
                RefreshChrome();
                RefreshWorkflowGuide();
                return;
            }
            await Run(true);
        }

        internal int CurrentStage { get { return currentStage; } }

        private bool switchingStage;

        internal void SetStage(int stage)
        {
            stage = Math.Max(0, Math.Min(1, stage));
            var previousStage = currentStage;
            if (currentStage == 1 && modelView != null && modelView.IsForgeRunMode)
            {
                if (stage == 1) return;
                modelView.ToggleForgeRunMode();
            }
            if (benchShell == null) { currentStage = stage; return; }
            if (stage != 0) view.CancelPlacement();
            if (stage == 1 && project != null && (modelStale || modelView == null || project.Blocks == null))
            {
                try
                {
                    var next = Snapshot();
                    if (next.Parts.Count == 0 && next.Blocks != null && next.Blocks.CircuitLinks == null &&
                        next.Blocks.Instances.Count > 0)
                    {
                        int nets;
                        BlockCircuitSync.SyncToProject(next.Blocks, next, out nets);
                        ApplySchematic(next, true);
                    }
                    else project.Blocks = BlockCircuitSync.SyncFromProject(next);
                    modelStale = true;
                }
                catch (Exception ex)
                {
                    ShowMessage("无法同步到 3D，原工程已保留 · " + ex.Message, true);
                    return;
                }
            }

            var needHeavy3D = stage == 1 && (modelView == null || !modelView.IsForgeActive || modelStale ||
                (project != null && (project.Blocks == null || project.Blocks.Instances == null || project.Blocks.Instances.Count == 0)));
            var firstInit3D = stage == 1 && (modelView == null || !modelView.IsForgeActive);

            currentStage = stage;
            header.ActiveStage = stage;
            header.PhysicsRunning = modelView != null && modelView.IsForgeRunMode;
            header.Invalidate();
            status.Hint = StageHints[stage];
            status.Invalidate();

            if (needHeavy3D && Visible)
            {
                header.Update();
                stageLoader.ShowMessage(
                    firstInit3D ? "正在初始化 3D 机电沙盒…" : "正在同步 3D 装配场景…",
                    firstInit3D ? "首次进入需加载三维视口与物理工作台" : "正在更新三维零件、接线与地形视图",
                    "cube");
            }

            switchingStage = true;
            using (new RedrawScope(this))
            {
                SuspendLayout();
                designLayout.SuspendLayout();
                try
                {
                    var bench = stage == 0;
                    var column = designLayout.ColumnStyles[0];
                    if (bench)
                    {
                        if (savedExplorerWidth > 0) column.Width = savedExplorerWidth;
                    }
                    else if (column.Width > 0)
                    {
                        savedExplorerWidth = column.Width;
                        column.Width = 0;
                    }
                    explorerPanel.Visible = bench;
                    actions.Visible = bench;
                    aiBar.Visible = bench;
                    if (!bench) detailsWindow.Hide();

                    if (stage == 1)
                    {
                        EnsureBlenderPlugin();
                        var needRender = modelStale;
                        EnsureModelView();
                        if (tabs.SelectedTab != modelTab) tabs.SelectedTab = modelTab;
                        if (modelView != null)
                        {
                            if (needRender || !modelView.IsForgeActive)
                            {
                                modelView.OpenForge3D(SafeSnapshot(), false);
                                modelStale = false;
                            }
                            else
                            {
                                modelView.ResumeForge3D();
                            }
                            if (previousStage == 0) modelView.SelectCircuitParts(view.SelectedItems);
                        }
                    }
                    else if (stage == 0)
                    {
                        if (tabs.SelectedIndex != 0) tabs.SelectedIndex = 0;
                        if (previousStage == 1 && modelView != null && !loading)
                            view.SelectItems(modelView.SelectedCircuitParts());
                    }
                    stageLoader.Visible = false;
                }
                finally
                {
                    designLayout.ResumeLayout(true);
                    ResumeLayout(true);
                    switchingStage = false;
                }
            }

            header.PhysicsRunning = modelView != null && modelView.IsForgeRunMode;
            header.Invalidate();
            RefreshWorkflowGuide();
        }

        internal void RefreshWorkflowGuide()
        {
            if (workflowBar == null || IsDisposed) return;
            try
            {
                if (currentStage == 1)
                {
                    var blocks = modelView != null && modelView.CurrentForgeBlocks != null
                        ? modelView.CurrentForgeBlocks
                        : (project != null ? project.Blocks : null);
                    var synced = modelView != null && modelView.HasForgeElectricalSync;
                    var schematicSynced = modelView != null && modelView.HasForgeSchematicSync;
                    var solveErr = modelView != null ? modelView.LastForgeElectricalError : null;
                    var runningPhys = modelView != null && modelView.IsForgeRunMode;
                    var frames = modelView != null ? modelView.ForgeRecordedFrames : 0;
                    workflowBar.UpdateSummary(WorkflowGuide.Evaluate3D(blocks, synced, IsMuJoCoAvailable(), runningPhys, frames, dirty, !string.IsNullOrEmpty(path), schematicSynced, solveErr));
                }
                else
                {
                    var snap = project;
                    try { if (!loading && circuit.Rows.Count > 0) snap = ReadOnlySnapshot(); }
                    catch (Exception) { snap = project; }
                    var fresh = lastSolvedRevision > 0 && lastSolvedRevision == revision;
                    workflowBar.UpdateSummary(WorkflowGuide.Evaluate2D(snap, fresh, lastSolveMs, lastSignalCount, dirty, !string.IsNullOrEmpty(path)));
                }
            }
            catch (Exception)
            {
                // Keep UI resilient even during mid-edit invalid cell states.
            }
        }

        private async void HandleWorkflowStep(string stepId)
        {
            if (string.IsNullOrEmpty(stepId)) return;
            switch (stepId)
            {
                case "build":
                    if (currentStage != 0) SetStage(0);
                    librarySearch.Focus();
                    ShowMessage("从左侧速取卡或搜索框选择元件拖入画布，点击端子即可连线");
                    break;
                case "erc":
                    CheckCircuit();
                    break;
                case "simulate":
                    await Run(true);
                    break;
                case "inspect":
                    ShowDetails(1);
                    break;
                case "deliver":
                    ShowDeliverMenu(false);
                    break;
                case "assemble":
                    if (currentStage != 1) SetStage(1);
                    if (modelView != null && modelView.IsForgeRunMode) modelView.ToggleForgeRunMode();
                    if (modelView != null && modelView.IsForgeWireMode) modelView.ToggleForgeWireMode();
                    ShowMessage("构建模式 · 从底部零件栏选择积木左键贴面放置，R/F 旋转，M 镜像");
                    break;
                case "wire3d":
                    if (currentStage != 1) SetStage(1);
                    if (modelView != null) modelView.ToggleForgeWireMode();
                    RefreshWorkflowGuide();
                    break;
                case "sync2d":
                    if (currentStage != 1) SetStage(1);
                    if (modelView != null) modelView.TriggerForgeSync();
                    break;
                case "physics":
                    if (currentStage != 1) SetStage(1);
                    await RunPrimaryAction();
                    break;
                case "export3d":
                    ShowDeliverMenu(true);
                    break;
            }
        }

        private void ShowDeliverMenu(bool for3D)
        {
            if (deliverMenu == null) deliverMenu = Theme.Menu();
            while (deliverMenu.Items.Count > 0) deliverMenu.Items[0].Dispose();
            AddMenu(deliverMenu.Items, "保存工程 (.efproj)", () => Save(), Keys.Control | Keys.S);
            deliverMenu.Items.Add(new ToolStripSeparator());
            if (for3D)
            {
                AddMenu(deliverMenu.Items, "导出三维物料清单 BOM (Markdown)…", delegate { if (modelView != null) modelView.TriggerForgeExportBom(); });
                AddMenu(deliverMenu.Items, "导出 MuJoCo 模型 (MJCF XML)…", delegate { if (modelView != null) modelView.TriggerForgeExportMjcf(); });
                AddMenu(deliverMenu.Items, "导出实时物理遥测 (CSV)…", delegate { if (modelView != null) modelView.TriggerForgeExportCsv(); });
                deliverMenu.Items.Add(new ToolStripSeparator());
                AddMenu(deliverMenu.Items, "切换到 2D 原理图查看同步电路", delegate { SetStage(0); }, Keys.Control | Keys.D1);
            }
            else
            {
                var fresh = !running && lastSolvedRevision > 0 && lastSolvedRevision == revision;
                AddMenu(deliverMenu.Items, "导出仿真结果与探针 (CSV)…", results.Export, Keys.None, fresh && results.CanExportSignals);
                AddMenu(deliverMenu.Items, "导出波形图 (PNG)…", results.ExportImage, Keys.None, fresh && results.CanExportWaveform);
                AddMenu(deliverMenu.Items, "导出高清原理图 PNG（国标规范）…", ExportSchematicPng);
                AddMenu(deliverMenu.Items, "生成实验报告 (Markdown)…", ExportLabReport);
                deliverMenu.Items.Add(new ToolStripSeparator());
                AddMenu(deliverMenu.Items, "导出 SPICE 网表 (.cir)…", () => ExportFormat(new SpiceFormat().Save, "SPICE 网表 (*.cir)|*.cir"));
                AddMenu(deliverMenu.Items, "导出到 Multisim (.cir)…", () => ExportFormat(new SpiceFormat().SaveForMultisim,
                    "Multisim SPICE 网表 (*.cir)|*.cir", "electroforge-multisim.cir", "在 Multisim 中用「文件 → 打开」导入，再设置仿真"));
                AddMenu(deliverMenu.Items, "导出 KiCad 原理图 (.kicad_sch)…", () => ExportFormat(new KiCadFormat().Save,
                    "KiCad 原理图 (*.kicad_sch)|*.kicad_sch", "electroforge.kicad_sch", "模块已展开，需在 KiCad 中映射封装与模型"));
            }
            var anchor = workflowBar != null ? (Control)workflowBar : header;
            deliverMenu.Show(anchor, new Point(Math.Max(12, anchor.Width / 2), anchor.Height));
        }

        private void ShowStartHub()
        {
            Action blankArena = delegate
            {
                if (!CanReplace()) return;
                var blank = Project.Create("空白 3D 机电");
                blank.Blocks = BlockAssembly.Create();
                SetProject(blank, null);
                SetStage(1);
                ShowMessage("从下方选积木，在网格上放置。也可以先点「自由造场」设计环境。");
            };
            var scenarios = new List<StartHubDialog.ScenarioItem>
            {
                new StartHubDialog.ScenarioItem
                {
                    Badge = "电路 2D",
                    Title = "新建 2D 电路工程",
                    Description = "空白原理图画布，拖放元件、接地、连线，按 F5 用真实 ngspice 47 求解并测量波形。",
                    Icon = "bolt",
                    Action = delegate { Replace(Project.Create("未命名电路"), null); SetStage(0); }
                },
                new StartHubDialog.ScenarioItem
                {
                    Badge = "自由创造",
                    Title = "3D 小车改装",
                    Description = "改装双驱小车，摆坡道、搭台阶、调重力。按 F5 试跑，Esc 返回搭建。",
                    Icon = "cube",
                    Action = delegate
                    {
                        if (!CanReplace()) return;
                        var next = Project.Create("Forge3D 机电工程");
                        next.Blocks = BlockAssembly.DemoCar();
                        SetProject(next, null);
                        SetStage(1);
                        ShowMessage("已载入双电机差速小车 · 按 W 接线、同步 2D 或按 F5 运行 MuJoCo 物理");
                    }
                },
                new StartHubDialog.ScenarioItem
                {
                    Badge = "从零搭建",
                    Title = "空白机电沙盒",
                    Description = "自由组合结构件、电机和传感器，接好电路，让自己设计的机器动起来。",
                    Icon = "plus",
                    Action = blankArena
                },
                new StartHubDialog.ScenarioItem
                {
                    Badge = "课程实验",
                    Title = "电路实验 10 例",
                    Description = "覆盖 KCL/KVL、戴维南、RC/RL、RLC 谐振与三相电路，自动对照理论值并生成实验报告。",
                    Icon = "compass",
                    Action = delegate { SetStage(0); OpenCourseCases(); }
                },
                new StartHubDialog.ScenarioItem
                {
                    Badge = "测量诊断",
                    Title = "实测 CSV 故障诊断",
                    Description = "载入低压分压监测示例与合成数据，或导入实测 CSV 自动计算残差并排序故障候选。",
                    Icon = "diagnose",
                    Action = delegate
                    {
                        examples.SelectedItem = Samples.Fault;
                        OpenSample();
                        SetStage(0);
                        ShowDetails(2);
                    }
                },
                new StartHubDialog.ScenarioItem
                {
                    Badge = "AI 副驾",
                    Title = "AI 需求驱动工程",
                    Description = "展开 AI 工程助手面板，用自然语言调整参数、离线检查仿真或自动组装机电设备。",
                    Icon = "ai",
                    Action = delegate
                    {
                        SetStage(0);
                        if (!agentVisible) ToggleAgent();
                        agentPanel.FocusTask();
                    }
                }
            };

            var templates = new List<StartHubDialog.QuickTemplateItem>
            {
                new StartHubDialog.QuickTemplateItem { Title = "5 V 电阻分压", Action = delegate { examples.SelectedItem = Samples.Divider; OpenSample(); SetStage(0); } },
                new StartHubDialog.QuickTemplateItem { Title = "RC 电容充电", Action = delegate { examples.SelectedItem = Samples.Rc; OpenSample(); SetStage(0); } },
                new StartHubDialog.QuickTemplateItem { Title = "1N4148 半波整流", Action = delegate { examples.SelectedItem = Samples.Rectifier; OpenSample(); SetStage(0); } },
                new StartHubDialog.QuickTemplateItem { Title = "三相星形负载", Action = delegate { examples.SelectedItem = Samples.ThreePhase; OpenSample(); SetStage(0); } },
                new StartHubDialog.QuickTemplateItem { Title = "基准：爬坡试验台 (12°)", Action = delegate
                {
                    if (!CanReplace()) return;
                    SetProject(EngineeringBenchmarks.CreateBenchClimber(), null);
                    SetStage(1);
                    RefreshWorkflowGuide();
                }},
                new StartHubDialog.QuickTemplateItem { Title = "基准：电动丝杆升降台", Action = delegate
                {
                    if (!CanReplace()) return;
                    SetProject(EngineeringBenchmarks.CreateBenchLift(), null);
                    SetStage(1);
                    RefreshWorkflowGuide();
                }},
                new StartHubDialog.QuickTemplateItem { Title = "基准：双舵机机械臂", Action = delegate
                {
                    if (!CanReplace()) return;
                    SetProject(EngineeringBenchmarks.CreateBenchArm(), null);
                    SetStage(1);
                    RefreshWorkflowGuide();
                }},
                new StartHubDialog.QuickTemplateItem { Title = "3D 空白积木场地", Action = blankArena }
            };

            var recents = RecentProjects.Load(true);
            Action pending = null;
            using (var hub = new StartHubDialog(scenarios, templates, recents, OpenRecentFile, Open, ProbeStartHubBackends))
            {
                if (hub.ShowDialog(this) == DialogResult.OK) pending = hub.SelectedAction;
            }
            if (pending == null) return;
            try { pending(); }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }

        private IList<StartHubDialog.BackendStatusItem> ProbeStartHubBackends()
        {
            string ngSource;
            var ngPath = SpiceSolver.FindWithSource(out ngSource);
            var ngDllPath = NativeNgspiceRuntime.FindDll(ngPath);
            string mjSource;
            var mjPath = MuJoCoRuntime.FindDllWithSource(out mjSource);
            var blender = BlenderPlugin.GetStatus();

            return new List<StartHubDialog.BackendStatusItem>
            {
                new StartHubDialog.BackendStatusItem
                {
                    Name = ngDllPath != null ? "ngspice (libngspice 进程内)" : "ngspice",
                    Role = ngDllPath != null ? "2D 60 FPS 实时电路求解" : "2D 电路求解",
                    Available = ngPath != null || ngDllPath != null,
                    Source = ngDllPath != null ? "dll+" + ngSource : ngSource,
                    Path = ngDllPath ?? ngPath,
                    FallbackNote = "未检测到 ngspice 运行库，电路原理图可正常编辑，F5 求解前请配置路径或运行 scripts/setup-deps.ps1。",
                    Configure = owner =>
                    {
                        using (var dlg = new OpenFileDialog { Title = "选择 ngspice_con.exe", Filter = "ngspice (ngspice_con.exe)|ngspice_con.exe|可执行文件 (*.exe)|*.exe" })
                        {
                            if (dlg.ShowDialog(owner) != DialogResult.OK) return false;
                            try
                            {
                                SpiceSolver.Configure(dlg.FileName);
                                solverPath = SpiceSolver.Find();
                                header.SolverReady = solverPath != null;
                                status.SolverReady = solverPath != null;
                                return true;
                            }
                            catch (Exception ex) { MessageBox.Show(owner, ex.Message, "配置 ngspice", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
                        }
                    }
                },
                new StartHubDialog.BackendStatusItem
                {
                    Name = "MuJoCo",
                    Role = "3D 物理仿真",
                    Available = mjPath != null,
                    Source = mjSource,
                    Path = mjPath,
                    FallbackNote = string.Equals(mjSource, "disabled", StringComparison.OrdinalIgnoreCase)
                        ? "已通过环境变量禁用；纯 2D 电路功能完全不受影响。"
                        : "未检测到 mujoco.dll；纯 2D 电路功能不受影响，3D 试跑时将提示配置。",
                    Configure = owner =>
                    {
                        using (var dlg = new OpenFileDialog { Title = "选择 mujoco.dll", Filter = "MuJoCo 运行库 (mujoco.dll)|mujoco.dll|DLL 文件 (*.dll)|*.dll" })
                        {
                            if (dlg.ShowDialog(owner) != DialogResult.OK) return false;
                            try
                            {
                                MuJoCoRuntime.Configure(dlg.FileName);
                                mujocoAvailableCache = null;
                                return true;
                            }
                            catch (Exception ex) { MessageBox.Show(owner, ex.Message, "配置 MuJoCo", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
                        }
                    }
                },
                new StartHubDialog.BackendStatusItem
                {
                    Name = "Blender",
                    Role = "可选外观建模",
                    Available = blender.Available,
                    Source = blender.Source,
                    Path = blender.Path,
                    FallbackNote = "可选依赖；未配置时自动使用内置参数化外观，全部仿真功能零影响。",
                    Configure = owner =>
                    {
                        using (var dlg = new OpenFileDialog { Title = "选择受信任的 blender.exe", Filter = "Blender (blender.exe)|blender.exe|可执行文件 (*.exe)|*.exe" })
                        {
                            if (dlg.ShowDialog(owner) != DialogResult.OK) return false;
                            try
                            {
                                BlenderPlugin.Configure(dlg.FileName);
                                blenderChecked = false;
                                EnsureBlenderPlugin();
                                return true;
                            }
                            catch (Exception ex) { MessageBox.Show(owner, ex.Message, "配置 Blender", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
                        }
                    }
                }
            };
        }

        private void OpenRecentFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                ShowMessage("文件不存在：" + filePath, true);
                return;
            }
            try
            {
                var loaded = ProjectStore.Load(filePath);
                Replace(loaded, filePath);
                RecentProjects.Record(filePath, loaded);
                if (loaded.Blocks != null && loaded.Blocks.Instances != null && loaded.Blocks.Instances.Count > 0 &&
                    (loaded.Parts == null || loaded.Parts.Count == 0))
                {
                    SetStage(1);
                }
            }
            catch (Exception error)
            {
                ShowMessage("打开失败 · " + error.Message, true);
            }
        }

        private void OnBenchTabChanged()
        {
            if (benchShell == null) return;
            if (tabs.SelectedTab == modelTab && currentStage != 1) SetStage(1);
            else if (tabs.SelectedIndex == 0 && currentStage == 1) SetStage(0);
        }

        private Project SafeSnapshot()
        {
            try { return Snapshot(); }
            catch (Exception) { return project; }
        }

        private Control BuildBenchArea()
        {
            detailsWindow = CreateToolWindow("仿真结果", 1080, 680, details);
            detailsWindow.MinimumSize = new Size(680, 440);
            detailsWindow.Size = new Size(1080, 680);
            detailsWindow.MinimizeBox = true;
            detailsWindow.KeyPreview = true;
            detailsWindow.KeyDown += async (sender, e) =>
            {
                if (e.KeyData == Keys.F1) { e.SuppressKeyPress = true; OpenUserGuide(); }
                else if (e.KeyData == Keys.F5 || e.KeyData == (Keys.Shift | Keys.F5))
                {
                    e.SuppressKeyPress = true;
                    await Run(true, e.Shift ? "tran" : null);
                }
            };
            details.SelectedIndexChanged += delegate { UpdateDetailsTitle(); };
            Disposed += delegate { detailsWindow.Dispose(); };

            var area = new UiSurfaceCard { Dock = DockStyle.Fill, Margin = Padding.Empty };
            aiBar = BuildAiBar();
            tabs.Dock = DockStyle.Fill;
            area.Controls.Add(tabs);
            area.Controls.Add(aiBar);
            return area;
        }

        private void UpdateDetailsTitle()
        {
            if (details.SelectedTab != null)
                detailsWindow.Text = details.SelectedTab.Text + " · " + name.Text + " · ElectroForge";
        }

        private void ShowDetails(int index)
        {
            if (index < 0 || index >= details.TabCount) return;
            if (currentStage != 0) SetStage(0);
            details.SelectedIndex = index;
            UpdateDetailsTitle();
            if (detailsWindow.WindowState == FormWindowState.Minimized)
                detailsWindow.WindowState = FormWindowState.Normal;
            if (!detailsWindow.Visible)
            {
                PlaceInstrumentWindow(detailsWindow);
                // A separate taskbar window lets users bring the schematic in front on a single monitor.
                detailsWindow.Show();
            }
            detailsWindow.Activate();
        }

        // ---------- Bottom AI bar ----------

        private Panel BuildAiBar()
        {
            var bar = new Panel { Dock = DockStyle.Bottom, Height = 48, BackColor = Theme.SurfaceAlt, Padding = new Padding(12, 8, 10, 8) };
            bar.Paint += delegate(object sender, PaintEventArgs e)
            {
                var g = e.Graphics;
                using (var bg = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, bar.Width), Math.Max(2, bar.Height)),
                    Theme.Blend(Theme.SurfaceAlt, Color.White, Theme.IsLight ? 0.2f : 0.03f), Theme.SurfaceAlt, LinearGradientMode.Vertical))
                    g.FillRectangle(bg, bar.ClientRectangle);
                using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, 0, 0, bar.Width, 0);
                using (var glint = new Pen(Color.FromArgb(Theme.IsLight ? 80 : 20, 255, 255, 255))) g.DrawLine(glint, 0, 1, bar.Width, 1);
            };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Theme.SurfaceAlt, Margin = Padding.Empty };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var badge = new IconLabel { Text = "AI 工程助手", Icon = "ai", Font = Theme.SmallBold, ForeColor = Theme.Accent,
                Height = 30, Margin = new Padding(0, 1, 10, 0), Anchor = AnchorStyles.Left };
            aiTaskBox = new UiTextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 8, 0), MaxLength = 2000,
                CueText = "描述目标，例如：调整 R2 让输出约 3.3 V 并验证 · Enter 执行", AccessibleName = "AI 任务输入" };
            aiTaskBox.KeyDown += async (sender, args) =>
            {
                if (args.KeyCode != Keys.Enter) return;
                args.SuppressKeyPress = true;
                await RunAiFromBar();
            };
            aiStatus = new Label { AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, MaximumSize = new Size(260, 0),
                Margin = new Padding(0, 8, 8, 0), Text = "离线快捷：检查与仿真", AutoEllipsis = true };

            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty, BackColor = Theme.SurfaceAlt };
            var runAi = Button("执行", "play", async delegate { await RunAiFromBar(); });
            var check = Button("检查与仿真", "check", async delegate { await agentPanel.RunPreset("check"); });
            aiApplyButton = Button("应用草稿", "check", delegate { agentPanel.ApplyDraft(); }, true);
            aiApplyButton.Enabled = false;
            var panelBtn = Button("", "chevron-right", delegate { ToggleAgent(); });
            tips.SetToolTip(panelBtn, "展开/收起 AI 详细面板 (Ctrl+J)");
            foreach (var b in new[] { runAi, check, aiApplyButton, panelBtn }) b.Margin = new Padding(0, 0, 6, 0);
            buttons.Controls.AddRange(new Control[] { runAi, check, aiApplyButton, panelBtn });

            layout.Controls.Add(badge, 0, 0);
            layout.Controls.Add(aiTaskBox, 1, 0);
            layout.Controls.Add(aiStatus, 2, 0);
            layout.Controls.Add(buttons, 3, 0);
            bar.Controls.Add(layout);

            agentPanel.StateChanged += delegate
            {
                aiStatus.Text = agentPanel.StatusText;
                aiApplyButton.Enabled = agentPanel.HasFreshDraft;
            };
            return bar;
        }

        private async System.Threading.Tasks.Task RunAiFromBar()
        {
            var text = aiTaskBox.Text.Trim();
            if (text.Length == 0) { aiTaskBox.Focus(); return; }
            await agentPanel.RunTaskText(text);
        }

        // ---------- Theme ----------

        private void CycleTheme()
        {
            var next = Theme.CyclePalette(this);
            Theme.SavePalette();
            view.Invalidate(true);
            ShowMessage("已切换主题 · " + Theme.PaletteLabel(next));
        }

        private void ApplyTheme(ForgePalette palette)
        {
            Theme.ApplyPalette(palette, this);
            Theme.SavePalette();
            view.Invalidate(true);
            ShowMessage("已切换主题 · " + Theme.PaletteLabel(palette));
        }

        // ---------- Project menu ----------

        private void OpenUserGuide()
        {
            var file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "docs", "guide.html");
            if (!File.Exists(file)) { ShowMessage("未找到 docs\\guide.html，请保留完整程序目录。", true); return; }
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                ShowMessage("请用浏览器打开 " + file, true);
            }
        }

        private void ShowProjectMenu()
        {
            if (projectMenu == null) projectMenu = Theme.Menu();
            while (projectMenu.Items.Count > 0) projectMenu.Items[0].Dispose();
            AddMenu(projectMenu.Items, "工程启动台（场景与模板）…", ShowStartHub, Keys.Control | Keys.Shift | Keys.H);
            AddMenu(projectMenu.Items, "使用指南（离线帮助）", OpenUserGuide, Keys.F1);
            projectMenu.Items.Add(new ToolStripSeparator());
            AddMenu(projectMenu.Items, "新建空白 2D 工程", delegate { Replace(Project.Create("未命名工程"), null); SetStage(0); }, Keys.Control | Keys.N);
            AddMenu(projectMenu.Items, "打开工程…", Open, Keys.Control | Keys.O);
            AddMenu(projectMenu.Items, "保存", () => Save(), Keys.Control | Keys.S);
            AddMenu(projectMenu.Items, "恢复上次保存的版本…", Recover);
            var recents = RecentProjects.Load(true);
            if (recents.Count > 0)
            {
                var recentMenu = new ToolStripMenuItem("最近打开");
                foreach (var entry in recents)
                {
                    var p = entry.Path;
                    AddMenu(recentMenu.DropDownItems, entry.Name + " (" + Path.GetFileName(p) + ")", delegate { OpenRecentFile(p); });
                }
                projectMenu.Items.Add(recentMenu);
            }
            projectMenu.Items.Add(new ToolStripSeparator());
            var samples = new ToolStripMenuItem("载入示例");
            foreach (var sample in Samples.Names)
            {
                var name = sample;
                AddMenu(samples.DropDownItems, name, delegate { examples.SelectedItem = name; OpenSample(); SetStage(0); });
            }
            projectMenu.Items.Add(samples);
            projectMenu.Items.Add(new ToolStripSeparator());
            AddMenu(projectMenu.Items, "编辑工程名称与元件表", delegate { ShowDetails(0); });
            projectMenu.Show(header, header.ProjectMenuLocation);
        }

        // ---------- Command palette ----------

        internal List<PaletteCommand> BuildCommands()
        {
            var list = new List<PaletteCommand>
            {
                new PaletteCommand("工程与扩展", "使用指南（离线帮助）", "入门、快捷键、故障排查与导出", "compass", OpenUserGuide, "F1"),
                new PaletteCommand("工程与扩展", "打开工程启动台", "选择 2D/3D 场景、典型模板与最近工程", "compass", ShowStartHub, "Ctrl+Shift+H"),
                new PaletteCommand("工程与扩展", "电路 2D 工作台", "原理图编辑、仿真与探针", "bolt", () => SetStage(0), "Ctrl+1"),
                new PaletteCommand("机电与 3D", "积木 3D (Forge3D)", "三维积木拼装、导线与 MuJoCo 物理", "cube", () => SetStage(1), "Ctrl+2"),
                new PaletteCommand("工程与扩展", "新建空白工程", "清空画布重新开始", "new", () => { Replace(Project.Create("未命名工程"), null); SetStage(0); }, "Ctrl+N"),
                new PaletteCommand("工程与扩展", "打开工程…", ".efproj 工程文件", "open", Open, "Ctrl+O"),
                new PaletteCommand("工程与扩展", "保存工程", "覆盖保存并保留 .bak 备份", "save", () => Save(), "Ctrl+S"),
                new PaletteCommand("原理图布局", "整理布局与避障布线", "自动分区排布元件与外圈仪器，并正交避障布线", "compass", TidySchematicLayout),
                new PaletteCommand("原理图布局", "自动避障布线", "保留元件位置，按最小交叉与避障重算所有导线路径", "bolt", AutoRouteSchematic),
                new PaletteCommand("仿真与分析", currentStage == 1 ? "开始或停止 3D 试跑" : "运行仿真",
                    currentStage == 1 ? "运行或停止 MuJoCo 物理试跑" : "按当前分析模式调用 ngspice", "play", async () => await RunPrimaryAction(), "F5"),
                new PaletteCommand("仿真与分析", "运行瞬态分析", "直接运行瞬态并刷新波形", "scope", async () => await Run(true, "tran"), "Shift+F5"),
                new PaletteCommand("仿真与分析", "仿真设置…", "工作点 / 瞬态 / 直流扫描 / 交流扫频", "settings", () => OpenSimulationSettings()),
                new PaletteCommand("仿真与分析", "切换实时仿真", "编辑停止约 350 ms 后自动重算", "live", () => { live.Checked = !live.Checked; }),
                new PaletteCommand("仿真与分析", "打开仿真结果窗口", "元件参数表、仿真波形与诊断", "table", () => ShowDetails(1)),
                new PaletteCommand("国标与课程", "《电路》10 大验收案例", "理论公式与 ngspice 误差对照", "compass", OpenCourseCases),
                new PaletteCommand("国标与课程", "交流功率与极坐标相量图", "有效值、相角、P/Q/S 与功率因数", "bolt", OpenAcPowerReport),
                new PaletteCommand("仿真与分析", "实测 CSV 故障诊断", "导入测量数据并排序单故障候选", "diagnose", () => ShowDetails(2)),
                new PaletteCommand("工程与扩展", "AI 工程助手面板", "模型设置、需求向导与执行记录", "ai", ToggleAgent, "Ctrl+J"),
                new PaletteCommand("工程与扩展", "AI 离线检查与仿真", "校验工程并运行一次仿真", "check", async () => await agentPanel.RunPreset("check")),
                new PaletteCommand("机电与 3D", "AI 组装温控风扇", "离线组装电机风扇并验证", "cube", async () => await agentPanel.RunPreset("motor-fan")),
                new PaletteCommand("机电与 3D", "AI 组装减速输送带", "离线组装输送带驱动并验证", "cube", async () => await agentPanel.RunPreset(Circuit.Conveyor)),
                new PaletteCommand("机电与 3D", "AI 组装卷扬升降机", "离线组装卷扬机驱动并验证", "cube", async () => await agentPanel.RunPreset(Circuit.Hoist)),
                new PaletteCommand("工程与扩展", "主题：琥珀锻造台", "暖炭底色 + 琥珀强调色（默认）", "palette", () => ApplyTheme(ForgePalette.WarmForge)),
                new PaletteCommand("工程与扩展", "主题：荧光示波器", "深色 + 荧光绿", "palette", () => ApplyTheme(ForgePalette.PhosphorScope)),
                new PaletteCommand("工程与扩展", "主题：国标纸本", "浅色印刷风，适合截图与课堂", "palette", () => ApplyTheme(ForgePalette.GbPaper))
            };
            if (toolsMenu != null)
                foreach (var item in toolsMenu.Items.OfType<ToolStripMenuItem>())
                {
                    if (!item.Enabled) continue;
                    var captured = item;
                    var title = captured.Text.TrimEnd('…', '.').Trim();
                    if (list.Any(existing => existing.Title == title)) continue;
                    list.Add(new PaletteCommand(Categorize(captured.Text), title, "工具 · " + captured.Text, IconFor(captured.Text), () => captured.PerformClick()));
                }
            return list;
        }

        private static string Categorize(string text)
        {
            Func<string[], bool> has = words => words.Any(word => text.IndexOf(word, StringComparison.Ordinal) >= 0);
            if (has(new[] { "课程", "PNG", "实验报告", "相量" })) return "国标与课程";
            if (has(new[] { "导入", "导出", "KiCad", "SPICE", "Multisim", "资料", "照片" })) return "导入导出";
            if (has(new[] { "机电", "三维" })) return "机电与 3D";
            if (has(new[] { "扫描", "分析", "功率", "规则", "逻辑", "蒙特卡洛", "总线" })) return "仿真与分析";
            return "工程与扩展";
        }

        private static string IconFor(string text)
        {
            if (text.Contains("导出")) return "export";
            if (text.Contains("导入") || text.Contains("资料") || text.Contains("照片")) return "import";
            if (text.Contains("扫描")) return "sweep";
            if (text.Contains("功率")) return "bolt";
            if (text.Contains("规则")) return "check";
            if (text.Contains("机电") || text.Contains("三维") || text.Contains("封装") || text.Contains("设备")) return "cube";
            if (text.Contains("插件")) return "chip";
            if (text.Contains("Agent") || text.Contains("AI")) return "ai";
            if (text.Contains("恢复") || text.Contains("撤销")) return "undo";
            return "tools";
        }

        private void ShowCommandPalette()
        {
            Action pending = null;
            using (var dialog = new CommandPaletteDialog(BuildCommands(), text =>
            {
                if (!agentVisible) ToggleAgent();
                var _ = agentPanel.RunTaskText(text);
            }))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) pending = dialog.PendingAction;
            }
            if (pending == null) return;
            try { pending(); }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }
    }

    /// <summary>Two-row grid of the most common parts; click to place, drag onto the canvas.</summary>
    internal sealed class QuickPartGrid : Control
    {
        private static readonly string[][] Items =
        {
            new[] { Circuit.Resistor, "电阻" }, new[] { Circuit.Capacitor, "电容" },
            new[] { Circuit.Voltage, "直流" }, new[] { Circuit.Sine, "交流" },
            new[] { SchematicEditor.GroundItem, "接地" }, new[] { Circuit.DcMotor, "电机" },
            new[] { Circuit.OpAmp, "运放" }, new[] { SchematicEditor.ScopeItem, "示波" }
        };
        private readonly Rectangle[] cells = new Rectangle[Items.Length];
        private int hover = -1;
        private int pressed = -1;
        private Point pressPoint;
        private readonly ToolTip tip = Theme.Tip();

        internal event Action<string> PartRequested;

        internal QuickPartGrid()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
            Height = 112;
            AccessibleName = "常用元件速取";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tip.Dispose();
            base.Dispose(disposing);
        }

        private int At(Point p)
        {
            for (var i = 0; i < cells.Length; i++) if (cells[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var index = At(e.Location);
            if (index != hover)
            {
                hover = index;
                Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
                tip.SetToolTip(this, index >= 0 ? "单击后在画布落位，或直接拖入画布 · " + Items[index][1] : null);
                Invalidate();
            }
            if (pressed >= 0 && e.Button == MouseButtons.Left &&
                (Math.Abs(e.X - pressPoint.X) > 4 || Math.Abs(e.Y - pressPoint.Y) > 4))
            {
                var kind = Items[pressed][0];
                pressed = -1;
                DoDragDrop(new DataObject(SchematicEditor.LibraryDragFormat, kind), DragDropEffects.Copy);
            }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            pressed = At(e.Location);
            pressPoint = e.Location;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || pressed < 0) return;
            var index = pressed;
            pressed = -1;
            if (At(e.Location) == index && PartRequested != null) PartRequested(Items[index][0]);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(Theme.Surface)) g.FillRectangle(back, ClientRectangle);
            const int columns = 4, gap = 5, pad = 8;
            var cellW = (Width - pad * 2 - gap * (columns - 1)) / columns;
            var cellH = (Height - 8 - gap) / 2;
            for (var i = 0; i < Items.Length; i++)
            {
                var rect = new Rectangle(pad + (i % columns) * (cellW + gap), 4 + (i / columns) * (cellH + gap), cellW, cellH);
                cells[i] = rect;
                var hot = i == hover;
                var tileFill = hot ? Theme.AccentSoft : Theme.SurfaceAlt;
                if (hot && !Theme.IsLight)
                {
                    var aura = Rectangle.Inflate(rect, 1, 1);
                    Theme.StrokeRounded(g, aura, 8, Color.FromArgb(65, Theme.Accent));
                }
                Theme.FillRoundedGradient(g, rect, 8,
                    Theme.Blend(tileFill, Color.White, Theme.IsLight ? 0.22f : (hot ? 0.08f : 0.04f)),
                    Theme.Blend(tileFill, Color.Black, Theme.IsLight ? 0.03f : 0.08f));
                Theme.DrawTopBevel(g, rect, 8, Theme.IsLight ? 60 : (hot ? 36 : 18));
                Theme.StrokeRounded(g, rect, 8, hot ? Theme.AccentBorder : Theme.Border);
                var kind = Items[i][0];
                var color = hot ? Theme.Accent : Theme.Symbol;
                var glyph = new RectangleF(rect.X + rect.Width / 2f - 15, rect.Y + 5, 30, rect.Height - 26);
                if (kind == Circuit.OpAmp)
                {
                    using (var pen = new Pen(color, 1.5f))
                    {
                        var cx = glyph.X + glyph.Width / 2f;
                        var cy = glyph.Y + glyph.Height / 2f;
                        g.DrawPolygon(pen, new[] { new PointF(cx - 9, cy - 10), new PointF(cx + 11, cy), new PointF(cx - 9, cy + 10) });
                    }
                }
                else Theme.DrawNodeIcon(g, kind, false, glyph, color);
                Theme.Label(g, Items[i][1], Theme.Small, new Rectangle(rect.X, rect.Bottom - 20, rect.Width, 18),
                    hot ? Theme.Accent : Theme.InkSoft, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }
    }
}
