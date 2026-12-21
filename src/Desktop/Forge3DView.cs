using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using ElectroForge.Core;
using HelixToolkit.Wpf;

namespace ElectroForge.Desktop
{
    /// <summary>
    /// Forge3D Stage 2 Workbench (Phase 4 M4.1 + Ergonomic 3D Interaction Overhaul):
    /// - Deterministic Z-up Turntable Camera (never tilts horizon crooked; frames actual machine instead of background grid;
    ///   supports Left-Drag OR Right-Drag orbit, Middle-Drag OR Shift+Drag pan, clamped wheel zoom, and 1-click view presets including Bottom/Chassis view).
    /// - Continuous Ground + Block-Face Snapping with composite translucent ghosts, Ctrl+Wheel rotation, Shift+Wheel (Q/E) alignment nudge,
    ///   right-click block context menu, and middle-click eyedropper.
    /// - Direct 2-Click 3D Terminal Sphere Wiring with live rubber-band wire preview (no forced popup menus).
    /// - Live 60fps MuJoCo 4.1.0 physics, multi-trace telemetry chart, and UTF-8 CSV export.
    /// </summary>
    internal sealed partial class Forge3DView : UserControl
    {
        private static readonly string[][] ArenaPresetItems =
        {
            new[] { BlockEnvironment.PresetFlat, "场地：平地基准 (0°, μ=0.80)" },
            new[] { BlockEnvironment.PresetClimb12, "场地：12° 爬坡道 (μ=0.90)" },
            new[] { BlockEnvironment.PresetBumpsSteps, "场地：连续减速带与双级台阶" },
            new[] { BlockEnvironment.PresetWetLowFriction, "场地：低摩擦湿滑地面 (μ=0.25)" }
        };

        private sealed class TerminalPinTag
        {
            public BlockInstance Block;
            public string Terminal;
            public Point3D Position;
        }

        private readonly HelixViewport3D viewport = new HelixViewport3D();
        private readonly System.Windows.Controls.Border transformHudBorder;
        private readonly System.Windows.Controls.TextBlock transformHudHeader;
        private readonly System.Windows.Controls.TextBlock transformHudCoords;
        private readonly System.Windows.Controls.TextBlock transformHudStatus;
        private readonly ElementHost host;
        private readonly FlowLayoutPanel topBar;
        private readonly FlowLayoutPanel cameraBar;
        private readonly FlowLayoutPanel palette = new FlowLayoutPanel
        {
            AutoScroll = false,
            WrapContents = true,
            BackColor = Theme.SurfaceAlt,
            Padding = new Padding(8, 6, 8, 6)
        };
        private readonly UiScrollHost paletteScrollHost;
        private readonly ForgeTelemetryChart telemetryChart = new ForgeTelemetryChart
        {
            Dock = DockStyle.Bottom,
            Height = 116,
            Visible = false
        };
        private sealed class DarkNoHScrollTreeView : TreeView
        {
            private const int TvsNoHScroll = 0x8000;
            protected override CreateParams CreateParams
            {
                get
                {
                    var cp = base.CreateParams;
                    cp.Style |= TvsNoHScroll;
                    return cp;
                }
            }
            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                Theme.ApplyDarkScrollBar(this);
            }
        }

        private readonly Panel sidePanel = new Panel
        {
            BackColor = Theme.SurfaceAlt,
            AutoScroll = false,
            Padding = new Padding(10, 10, 10, 10)
        };
        private readonly UiScrollHost sideScrollHost;
        private int lastSideWrapWidth = -1;
        private bool hasRenderedOnce;
        private string lastRenderedFingerprint;
        private readonly Label statusLabel = new Label
        {
            AutoSize = true,
            ForeColor = Theme.InkSoft,
            Font = Theme.Small,
            Padding = new Padding(6, 7, 6, 4)
        };
        private readonly Label summaryLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.Ink,
            MaximumSize = new System.Drawing.Size(272, 0)
        };
        private readonly Label warningsLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.Warning,
            MaximumSize = new System.Drawing.Size(272, 0),
            Padding = new Padding(0, 6, 0, 4)
        };
        private readonly Label partInfoLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.Muted,
            MaximumSize = new System.Drawing.Size(272, 0),
            Padding = new Padding(0, 6, 0, 4)
        };
        private readonly Label arenaInfoLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.Muted,
            MaximumSize = new System.Drawing.Size(272, 0),
            Padding = new Padding(0, 4, 0, 4)
        };
        private readonly Label helpLabel = new Label
        {
            Text = "三维操控：\n• 左/右键拖拽：平稳旋转视角\n• 中键或 Shift+拖拽：平移视角\n• 滚轮：缩放 · H：聚焦整机\n• Ctrl+滚轮 或 R/F：旋转待放积木\n• Shift+滚轮 或 Q/E：微调吸附偏移\n• 左键单击：放置积木 / 点选端子\n• 右键单击积木：旋转/拆线/删除菜单\n• 中键单击积木：吸管拾取同款",
            Font = Theme.Small,
            ForeColor = Theme.Muted,
            Dock = DockStyle.Top,
            AutoSize = true,
            MaximumSize = new System.Drawing.Size(272, 0),
            Padding = new Padding(0, 8, 0, 8)
        };

        private readonly UiCheck showComCheck = new UiCheck
        {
            Text = "显示质心与接地支撑多边形",
            Checked = true,
            Dock = DockStyle.Top,
            Height = 28
        };
        private readonly UiCheck showConstraintsCheck = new UiCheck
        {
            Text = "显示机械约束与旋转轴线",
            Checked = true,
            Dock = DockStyle.Top,
            Height = 28
        };
        private readonly TreeView assemblyTree = new DarkNoHScrollTreeView
        {
            Height = 128,
            Dock = DockStyle.Top,
            Font = Theme.Small,
            BorderStyle = BorderStyle.FixedSingle,
            HideSelection = false,
            FullRowSelect = true,
            ShowNodeToolTips = true,
            Indent = 16,
            AccessibleName = "零件与约束树"
        };
        private readonly UiTextBox propMassBox = new UiTextBox { AccessibleName = "质量 (kg)", CueText = "质量 kg" };
        private readonly UiTextBox propVoltBox = new UiTextBox { AccessibleName = "电压/负载参数", CueText = "电池电压 V / 电机负载 N·m" };
        private Label parameterCaption, resistanceCaption;
        private readonly UiTextBox sourceResistance = new UiTextBox { AccessibleName = "电源内阻 (Ω)", Dock = DockStyle.Fill };
        private readonly UiPicker propMaterialPicker = new UiPicker { AccessibleName = "零件材料" };
        private readonly Label propSelectedLabel = new Label
        {
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.InkSoft,
            MaximumSize = new System.Drawing.Size(268, 0),
            Text = "在零件树中点选零件可编辑参数"
        };
        private string selectedInspectorBlockId;
        private readonly List<TerminalRef> highlightedIssueTerminals = new List<TerminalRef>();
        private UiButton locatePowerIssueBtn;
        private UiButton buildLocateIssueBtn;
        private PhotoIntakeDraft lastPhotoDraft;
        private bool simPaused = false;
        private UiButton pauseRunBtn;
        private Control[] driveTools;
        private string[] driveKeys = DriveController.Defaults();
        private readonly HashSet<Keys> heldDriveKeys = new HashSet<Keys>();
        private readonly List<Point3D> liveLocalCenters = new List<Point3D>();
        private readonly List<Transform3DGroup> liveBodyTransforms = new List<Transform3DGroup>();
        private UiButton resetDrive;
        private readonly TranslateTransform3D floorOffset = new TranslateTransform3D();
        private readonly UiPicker arenaPicker;
        private bool suppressArenaEvent;

        private readonly UiButton mirrorBtn;
        private readonly UiButton modeBtn;
        private readonly UiButton wireBtn;
        private readonly UiButton autoWireBtn;
        private readonly UiButton undoBtn;
        private readonly UiButton redoBtn;
        private readonly UiButton mujocoBtn;
        private readonly UiButton syncBtn;
        private readonly UiPicker wireFromPicker = new UiPicker { AccessibleName = "接线起点端子" };
        private readonly UiPicker wireToPicker = new UiPicker { AccessibleName = "接线终点端子" };
        private readonly ListBox wireListBox = new ListBox
        {
            Height = 96,
            Dock = DockStyle.Top,
            Font = Theme.Small,
            BorderStyle = BorderStyle.FixedSingle,
            AccessibleName = "三维导线列表"
        };
        private readonly List<TerminalPinTag> inspectorPins = new List<TerminalPinTag>();
        private readonly List<BlockWire> inspectorWires = new List<BlockWire>();
        private readonly Panel runControlBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 42,
            Visible = false,
            BackColor = Theme.Surface,
            Padding = new Padding(8, 5, 8, 5)
        };
        private readonly Label throttleCaption = new Label { Text = "油门 (W/S):", AutoSize = true, Font = Theme.Small, Padding = new Padding(0, 7, 2, 0) };
        private readonly Label steerCaption = new Label { Text = "差速转向 (A/D):", AutoSize = true, Font = Theme.Small, Padding = new Padding(8, 7, 2, 0) };
        private readonly TrackBar throttleSlider = new TrackBar { Minimum = -100, Maximum = 100, Value = 75, Width = 112, TickStyle = TickStyle.None };
        private readonly TrackBar steerSlider = new TrackBar { Minimum = -100, Maximum = 100, Value = 0, Width = 96, TickStyle = TickStyle.None };
        private readonly UiCheck powerSwitch = new UiCheck { Text = "主电源 (Space)", Switch = true, Checked = true, AutoSize = true };
        private readonly System.Windows.Forms.Timer liveTimer = new System.Windows.Forms.Timer { Interval = 16 };
        private MuJoCoSession liveSession;
        private bool runMode = false;
        private bool replayMode = false;
        private int replayIndex = 0;
        private readonly List<QuaternionRotation3D> bodyQuats = new List<QuaternionRotation3D>();
        private readonly List<TranslateTransform3D> bodyTranslates = new List<TranslateTransform3D>();
        private bool wireMode = false;
        private string wireStartBlockId;
        private string wireStartTerminal;
        private Point3D wireStartPoint;
        private LinesVisual3D rubberWireVisual;
        private SphereVisual3D hoverPinHighlight;
        private TerminalPinTag lastHoveredPin;
        private bool lastGhostActive;
        private int lastGhostX, lastGhostY, lastGhostZ, lastGhostOrient, lastGhostNudge;
        private string lastGhostType;
        private bool lastGhostMirror;
        private Dictionary<string, double> wireCurrents = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        private readonly UiPicker aiProviderPicker = Workspace.Picker("openai", "gemini", "claude");
        private readonly UiTextBox aiEndpointBox = new UiTextBox { AccessibleName = "AI 端点", CueText = "留空用默认，本机可用 http://127.0.0.1" };
        private readonly UiTextBox aiModelBox = new UiTextBox { AccessibleName = "AI 模型" };
        private readonly UiTextBox aiKeyBox = new UiTextBox { AccessibleName = "API Key（仅内存）", UseSystemPasswordChar = true, CueText = "仅驻留内存，不写入工程" };
        private readonly UiTextBox aiGoalBox = new UiTextBox { AccessibleName = "构建需求" };
        private readonly UiButton aiRunBtn;
        private readonly UiButton aiApplyBtn;
        private readonly UiButton aiDiscardBtn;
        private readonly Label aiLogLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.InkSoft,
            MaximumSize = new System.Drawing.Size(272, 0),
            Padding = new Padding(0, 6, 0, 0)
        };
        private readonly List<Label> fieldCaptions = new List<Label>();
        private BlockAssembly pendingAiDraft;
        private string pendingAiBaseFingerprint;
        private MultiCandidateDesignReport pendingDesignReport;
        private PhotoAnnotationDocument lastPhotoAnnotations;
        private ModelVisual3D aiDraftGhostVisual;

        private readonly Dictionary<Visual3D, BlockInstance> visualToBlock = new Dictionary<Visual3D, BlockInstance>();
        private readonly Dictionary<Visual3D, TerminalPinTag> visualToPin = new Dictionary<Visual3D, TerminalPinTag>();
        private readonly List<TerminalPinTag> activePins = new List<TerminalPinTag>();
        private sealed class EditSnapshot
        {
            public BlockAssembly Model;
            public Project CircuitState;
            public PhotoIntakeDraft Photo;
            public bool PreserveCircuit;
        }
        private readonly Stack<EditSnapshot> undoStack = new Stack<EditSnapshot>();
        private readonly Stack<EditSnapshot> redoStack = new Stack<EditSnapshot>();
        private readonly Dictionary<string, UiButton> paletteButtons = new Dictionary<string, UiButton>(StringComparer.OrdinalIgnoreCase);

        // Deterministic Z-up Turntable Camera state (eliminates crooked roll & ant-sized ZoomExtents)
        private readonly PerspectiveCamera turntableCamera = new PerspectiveCamera { FieldOfView = 40, NearPlaneDistance = 0.005, FarPlaneDistance = 30.0 };
        private Point3D camTarget = new Point3D(0.05, 0.04, 0.025);
        private double camYawDeg = -52.0;
        private double camPitchDeg = 30.0;
        private double camDistance = 0.34;
        private bool pointerDown;
        private MouseButton pointerButton;
        private bool pointerPanMode;
        private bool pointerDragged;
        private Point pointerDownPos;
        private Point pointerLastPos;
        private const double DragThresholdPx = 5.0;

        private ModelVisual3D ghostVisual;
        private LinesVisual3D snapFaceVisual;
        private BlockAssembly assembly = BlockAssembly.Create();
        private string projectName = "electroforge_machine";
        private string benchmarkKey;
        private int benchmarkRuleVersion;
        public string CurrentBenchmarkKey { get { return benchmarkKey; } }
        public int CurrentBenchmarkRuleVersion { get { return benchmarkRuleVersion; } }
        private string selectedType = "beam_2020";
        private int currentOrient = 0;
        private int snapOffsetNudge = 0;
        private bool mirrorY = false;
        private bool placeMode = false;
        private bool deleteMode = false;
        private bool ghostValid = false;
        private string ghostReason = "";
        private string activeCategory = "全部";

        internal event Func<BlockAssembly, bool, Project, Project> BlocksChanged;
        internal event Func<BlockAssembly, Project> SyncSchematicRequested;
        private Project linkedProject;
        private int circuitRevision;
        internal event Action SwitchToLegacyRequested;
        internal event Action StateChanged;
        internal event Func<Keys, bool> GlobalShortcutRequested;

        private bool electricalSynced;
        private bool schematicSynced;
        private string lastElectricalError;
        private int lastRecordedFrames;

        internal bool IsRunMode { get { return runMode; } }
        internal bool IsWireMode { get { return wireMode; } }
        internal bool HasElectricalSync { get { return electricalSynced; } }
        internal bool HasSchematicSync { get { return schematicSynced; } }
        internal string LastElectricalError { get { return lastElectricalError; } }
        internal int RecordedFrameCount { get { return liveSession != null && liveSession.RecordedFrames != null ? liveSession.RecordedFrames.Count : lastRecordedFrames; } }
        internal BlockAssembly CurrentBlocks { get { return assembly == null ? null : assembly.Copy(); } }

        internal void ToggleRunModePublic() { ToggleRunMode(); }
        internal void ToggleWireModePublic() { ToggleWireMode(); }
        internal void TriggerSyncElectrical() { SyncAndSolveElectrical(); }
        internal void TriggerExportBom() { ExportBom(); }
        internal void TriggerExportMjcf() { ExportMjcf(); }
        internal void TriggerExportTelemetryCsv() { ExportTelemetryCsv(); }
        internal void LoadBlankAssembly()
        {
            if (runMode) ToggleRunMode();
            PushUndo();
            lastPhotoDraft = null;
            assembly = BlockAssembly.Create();
            electricalSynced = false;
            lastRecordedFrames = 0;
            SyncArenaPickerFromEnvironment();
            CommitAndRefresh(true);
            statusLabel.Text = "已新建空白 3D 积木场地 · 从底部零件栏选择积木左键放置";
            NotifyStateChanged();
        }

        private void NotifyStateChanged()
        {
            if (StateChanged != null) StateChanged();
        }

        public Forge3DView()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.AppBg;

            arenaPicker = Workspace.Picker(ArenaPresetItems.Select(p => p[1]).ToArray());
            arenaPicker.SelectedIndex = 0;
            arenaPicker.SelectedIndexChanged += delegate { OnArenaPresetSelected(); };

            showComCheck.CheckedChanged += delegate { if (!runMode) RebuildScene(false); };

            // Disable HelixViewport3D's quirky trackball/WASD bindings and drive our own deterministic Z-up turntable camera
            viewport.ShowCoordinateSystem = true;
            viewport.ShowViewCube = false;
            viewport.Focusable = true;
            InputMethod.SetIsInputMethodEnabled(viewport, false);
            viewport.IsRotationEnabled = false;
            viewport.IsPanEnabled = false;
            viewport.IsZoomEnabled = false;
            viewport.ModelUpDirection = new Vector3D(0, 0, 1);
            viewport.Camera = turntableCamera;
            ApplyCameraTransform();

            viewport.PreviewMouseDown += OnViewportPreviewMouseDown;
            viewport.PreviewMouseMove += OnViewportPreviewMouseMove;
            viewport.PreviewMouseUp += OnViewportPreviewMouseUp;
            viewport.PreviewMouseWheel += OnViewportPreviewMouseWheel;
            viewport.PreviewKeyDown += OnViewportPreviewKeyDown;
            viewport.PreviewKeyUp += (s, e) => ReleaseDriveKey((Keys)KeyInterop.VirtualKeyFromKey(e.Key));
            viewport.LostKeyboardFocus += delegate { ReleaseDriveKeys(); };
            viewport.MouseLeave += delegate
            {
                if (!pointerDown) ClearGhost();
            };

            topBar = Workspace.Toolbar();
            topBar.Dock = DockStyle.Top;
            topBar.AutoSize = true;
            topBar.WrapContents = true;
            topBar.Padding = new Padding(8, 4, 8, 4);
            topBar.BackColor = Theme.SurfaceAlt;

            var templateBtn = Workspace.Button("预制机构 ▾", "cube", (sender, args) => ShowTemplateMenu((Control)sender), true);
            BuildEditTools();
            var yawBtn = Workspace.Button("水平转 (R)", "rotate", delegate { RotateYaw(); });
            var pitchBtn = Workspace.Button("俯仰转 (F)", "rotate", delegate { RotatePitch(); });
            mirrorBtn = Workspace.Button("镜像: 关 (M)", "cube", delegate { ToggleMirror(); });
            modeBtn = Workspace.Button("模式: 选择", "plus", delegate { CycleEditMode(); });
            wireBtn = Workspace.Button("手动接线 (W)", "wire", delegate { ToggleWireMode(); });
            autoWireBtn = Workspace.Button("智能接线", "bolt", delegate { RunAutoWire(); }, false, ButtonKind.Tinted);
            undoBtn = Workspace.Button("撤销", "undo", delegate { Undo(); });
            redoBtn = Workspace.Button("重做", "redo", delegate { Redo(); });
            syncBtn = Workspace.Button("同步原理图 & 测电流", "bolt", delegate { SyncAndSolveElectrical(); });
            buildLocateIssueBtn = Workspace.Button("定位接线异常", "bolt", delegate { LocatePowerIssueAndReturnToBuild(); }, false, ButtonKind.Tinted);
            buildLocateIssueBtn.Visible = false;
            var photoBtn = Workspace.Button("照片匹配装配…", "cube", delegate { RunPhotoIntakeDialog(); });
            var diagBtn = Workspace.Button("CSV 故障诊断…", "check", delegate { RunEmDiagnosisFromCsv(); });
            var arenaBtn = Workspace.Button("自由造场", "compass", delegate { EditArena(); }, false, ButtonKind.Tinted);
            var designBtn = Workspace.Button("设计机器人", "ai", delegate { DesignRobot(); }, false, ButtonKind.Tinted);
            var keysBtn = Workspace.Button("控制器", "settings", delegate { EditController(); });
            mujocoBtn = Workspace.Button("试跑 (F5)", "play", delegate { ToggleRunMode(); }, true);
            var more = Theme.Menu();
            more.Items.Add("全选积木    Ctrl+A", null, delegate { ExitToSelectMode(); SelectionShortcut(Keys.Control | Keys.A); });
            more.Items.Add("将选区另存为可复用组件…", null, delegate { ExportSelectionComponent(); });
            more.Items.Add("从其他工程导入组件…", null, delegate { ImportComponentFromProject(); });
            more.Items.Add("设置 Blender 路径…", null, delegate {
                using (var picker = new OpenFileDialog { Title = "选择受信任的 Blender（支持免安装版）", Filter = "Blender|blender.exe" })
                {
                    if (picker.ShowDialog(this) != DialogResult.OK) return;
                    try
                    {
                        BlenderPlugin.Configure(picker.FileName);
                        System.Windows.Forms.MessageBox.Show(this, "当前 Blender（环境变量优先）：" + BlenderPlugin.Find() +
                            "\n可在照片匹配装配后，在 AI 构建需求中输入 Blender 进行建模。");
                    }
                    catch (Exception ex) { System.Windows.Forms.MessageBox.Show(this, ex.Message, "Blender 路径设置失败"); }
                }
            });
            more.Items.Add("导出 BOM…", null, delegate { ExportBom(); });
            more.Items.Add("导出 MJCF…", null, delegate { ExportMjcf(); });
            more.Items.Add("导出当前装配外观 OBJ…", null, delegate { ExportAssemblyVisualObj(); });
            more.Items.Add("导出工程数据包 (.zip)…", null, delegate { ExportEngineeringPackageZip(); });
            more.Items.Add("多候选方案实算对比…", null, delegate { RunMultiCandidateComparison(); });
            more.Items.Add("照片标注与接线核对…", null, delegate { OpenPhotoAnnotator(); });
            more.Items.Add("传统刚体视图", null, delegate { if (SwitchToLegacyRequested != null) SwitchToLegacyRequested(); });
            more.Items.Add("清空积木（可撤销）", null, delegate { ClearAssembly(); });
            var moreBtn = Workspace.Button("更多 ▾", (s, e) => more.Show((Control)s, new System.Drawing.Point(0, ((Control)s).Height)));
            moreBtn.Disposed += delegate { more.Dispose(); };

            aiRunBtn = Workspace.Button("AI 生成草稿", "ai", delegate { RunAiBuild(); }, true);
            aiApplyBtn = Workspace.Button("应用草稿", "check", delegate { ApplyAiDraft(); });
            aiDiscardBtn = Workspace.Button("放弃", "undo", delegate { DiscardAiDraft(); });
            aiApplyBtn.Enabled = aiDiscardBtn.Enabled = false;
            aiProviderPicker.SelectedIndex = 0;
            aiModelBox.Text = "gpt-4o-mini";
            aiGoalBox.Text = "搭建一台带3S电池、拨动开关、前后万向轮和双驱动轮的小车并接线";

            undoBtn.Enabled = redoBtn.Enabled = false;
            topBar.Controls.AddRange(new Control[]
            {
                templateBtn, designBtn, keysBtn, arenaBtn, mujocoBtn, undoBtn, redoBtn, freeGrid, moveSelection, copySelection,
                yawBtn, pitchBtn, mirrorBtn, modeBtn, wireBtn, autoWireBtn, syncBtn, buildLocateIssueBtn, photoBtn, diagBtn, moreBtn
            });
            topBar.Controls.AddRange(transformTools);

            InitCameraModePicker();
            cameraBar = Workspace.Toolbar();
            cameraBar.Dock = DockStyle.Top;
            cameraBar.AutoSize = true;
            cameraBar.WrapContents = true;
            cameraBar.Padding = new Padding(8, 2, 8, 3);
            cameraBar.BackColor = Theme.Surface;
            cameraBar.Controls.AddRange(new Control[]
            {
                cameraModePicker,
                Workspace.Button("聚焦整机 (H)", "compass", delegate { FocusCameraOnAssembly(); }),
                Workspace.Button("等轴测", null, delegate { SetCameraPreset(-52, 30); }),
                Workspace.Button("前视 (+X)", null, delegate { SetCameraPreset(0, 12); }),
                Workspace.Button("侧视 (-Y)", null, delegate { SetCameraPreset(-90, 12); }),
                Workspace.Button("俯视 (+Z)", null, delegate { SetCameraPreset(-90, 84); }),
                Workspace.Button("仰视底盘", null, delegate { SetCameraPreset(-52, -48); }),
                Workspace.Button("偏移 - (Q)", null, delegate { NudgeSnapOffset(-1); }),
                Workspace.Button("偏移 + (E)", null, delegate { NudgeSnapOffset(1); })
            });

            statusLabel.Text = "Ctrl+单击多选 · G 移动 · Ctrl+D 复制 · 拖动旋转视角 · 中键平移";

            BuildRunControlBar();
            BuildSidePanel();
            sideScrollHost = new UiScrollHost(sidePanel) { Dock = DockStyle.Right, Width = 316, BackColor = Theme.SurfaceAlt };
            paletteScrollHost = new UiScrollHost(palette) { Dock = DockStyle.Bottom, Height = 100, BackColor = Theme.SurfaceAlt };
            BuildPalette();
            sideScrollHost.SizeChanged += delegate { SyncSidePanelWrapWidth(); };
            ApplyViewportTheme();
            SyncSidePanelWrapWidth();
            Theme.Changed += OnThemeChanged;

            transformHudHeader = new System.Windows.Controls.TextBlock
            {
                FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI"),
                FontSize = 12,
                FontWeight = System.Windows.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(241, 245, 249))
            };
            transformHudCoords = new System.Windows.Controls.TextBlock
            {
                FontFamily = new System.Windows.Media.FontFamily("Consolas, Microsoft YaHei UI"),
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                Margin = new System.Windows.Thickness(0, 3, 0, 0)
            };
            transformHudStatus = new System.Windows.Controls.TextBlock
            {
                FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI"),
                FontSize = 11.5,
                FontWeight = System.Windows.FontWeights.Medium,
                TextWrapping = System.Windows.TextWrapping.Wrap,
                MaxWidth = 340,
                Margin = new System.Windows.Thickness(0, 4, 0, 0)
            };
            var hudStack = new System.Windows.Controls.StackPanel();
            hudStack.Children.Add(transformHudHeader);
            hudStack.Children.Add(transformHudCoords);
            hudStack.Children.Add(transformHudStatus);
            transformHudBorder = new System.Windows.Controls.Border
            {
                Child = hudStack,
                Background = new SolidColorBrush(Color.FromArgb(218, 15, 23, 42)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
                BorderThickness = new System.Windows.Thickness(1.2),
                CornerRadius = new System.Windows.CornerRadius(8),
                Padding = new System.Windows.Thickness(12, 8, 12, 8),
                Margin = new System.Windows.Thickness(12, 12, 0, 0),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = System.Windows.VerticalAlignment.Top,
                IsHitTestVisible = false,
                Visibility = System.Windows.Visibility.Collapsed
            };
            var viewportOverlayRoot = new System.Windows.Controls.Grid();
            viewportOverlayRoot.Children.Add(viewport);
            viewportOverlayRoot.Children.Add(transformHudBorder);

            host = new ElementHost { Dock = DockStyle.Fill, Child = viewportOverlayRoot, ImeMode = ImeMode.Disable, AccessibleName = "Forge3D 积木构建视口" };
            topBar.ImeMode = cameraBar.ImeMode = runControlBar.ImeMode = palette.ImeMode = paletteScrollHost.ImeMode = ImeMode.Disable;
            Controls.Add(host);
            Controls.Add(sideScrollHost);
            Controls.Add(telemetryChart);
            Controls.Add(paletteScrollHost);
            Controls.Add(runControlBar);
            statusLabel.AutoSize = false;
            statusLabel.AutoEllipsis = true;
            statusLabel.Height = 32;
            statusLabel.Dock = DockStyle.Top;
            Controls.Add(statusLabel);
            Controls.Add(cameraBar);
            Controls.Add(topBar);

            liveTimer.Tick += delegate { OnLiveTick(); };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Theme.Changed -= OnThemeChanged;
                liveTimer.Stop();
                if (liveSession != null) { liveSession.Dispose(); liveSession = null; }
            }
            base.Dispose(disposing);
        }

        // ==================== Deterministic Z-up Turntable Camera ====================

        private void ApplyCameraTransform()
        {
            if (camPitchDeg > 85.0) camPitchDeg = 85.0;
            else if (camPitchDeg < -80.0) camPitchDeg = -80.0;
            if (camDistance < 0.10) camDistance = 0.10;
            else if (camDistance > 4.50) camDistance = 4.50;

            var yawRad = camYawDeg * Math.PI / 180.0;
            var pitchRad = camPitchDeg * Math.PI / 180.0;
            var cosP = Math.Cos(pitchRad);
            var sinP = Math.Sin(pitchRad);
            var cosY = Math.Cos(yawRad);
            var sinY = Math.Sin(yawRad);

            var dx = camDistance * cosP * cosY;
            var dy = camDistance * cosP * sinY;
            var dz = camDistance * sinP;

            turntableCamera.Position = new Point3D(camTarget.X + dx, camTarget.Y + dy, camTarget.Z + dz);
            turntableCamera.LookDirection = new Vector3D(-dx, -dy, -dz);
            // Orthogonal camera up vector (smoothly handles steep top-down +85 deg and bottom-up -80 deg without gimbal flip)
            turntableCamera.UpDirection = new Vector3D(-sinP * cosY, -sinP * sinY, cosP);
        }

        private void FocusCameraOnAssembly(bool preserveAngles = true)
        {
            if (assembly == null || assembly.Instances == null || assembly.Instances.Count == 0)
            {
                camTarget = new Point3D(0.04, 0.04, 0.02);
                camDistance = 0.34;
                if (!preserveAngles) { camYawDeg = -52.0; camPitchDeg = 30.0; }
                ApplyCameraTransform();
                return;
            }

            var g = assembly.GridMeters > 0 ? assembly.GridMeters : BlockAssembly.DefaultGrid;
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            foreach (var b in assembly.Instances)
            {
                var d = BlockCatalog.Get(b.Type);
                var sz = BlockAssembly.EffectiveSize(b);
                var x0 = b.X * g; var x1 = (b.X + sz[0]) * g;
                var y0 = b.Y * g; var y1 = (b.Y + sz[1]) * g;
                var z0 = b.Z * g; var z1 = (b.Z + sz[2]) * g;
                if (d.Kind == "wheel" || d.Kind == "caster")
                {
                    var cz = (b.Z + sz[2] * 0.5) * g;
                    z0 = Math.Min(z0, cz - d.RadiusMeters);
                    z1 = Math.Max(z1, cz + d.RadiusMeters);
                }
                if (x0 < minX) minX = x0; if (x1 > maxX) maxX = x1;
                if (y0 < minY) minY = y0; if (y1 > maxY) maxY = y1;
                if (z0 < minZ) minZ = z0; if (z1 > maxZ) maxZ = z1;
            }

            camTarget = new Point3D((minX + maxX) * 0.5, (minY + maxY) * 0.5, (minZ + maxZ) * 0.5);
            var dx = maxX - minX; var dy = maxY - minY; var dz = maxZ - minZ;
            var radius = Math.Sqrt(dx * dx + dy * dy + dz * dz) * .5;
            // WPF uses a horizontal field of view. A wide viewport needs more distance vertically.
            var aspect = host != null && host.Height > 0 ? Math.Max(1, (double)host.Width / host.Height) : 1.6;
            var halfAngle = Math.Atan(Math.Tan(turntableCamera.FieldOfView * Math.PI / 360) / aspect);
            camDistance = Math.Max(.24, radius * 1.08 / Math.Sin(halfAngle));
            if (!preserveAngles)
            {
                camYawDeg = -52.0;
                camPitchDeg = 28.0;
            }
            ApplyCameraTransform();
        }

        private void SetCameraPreset(double yawDeg, double pitchDeg)
        {
            FocusCameraOnAssembly(true);
            camYawDeg = yawDeg;
            camPitchDeg = pitchDeg;
            ApplyCameraTransform();
        }

        private void PanCameraByPixels(double dxPx, double dyPx)
        {
            var yawRad = camYawDeg * Math.PI / 180.0;
            var pitchRad = camPitchDeg * Math.PI / 180.0;
            var right = new Vector3D(-Math.Sin(yawRad), Math.Cos(yawRad), 0);
            var up = new Vector3D(-Math.Sin(pitchRad) * Math.Cos(yawRad), -Math.Sin(pitchRad) * Math.Sin(yawRad), Math.Cos(pitchRad));
            var scale = camDistance * 0.0017;
            camTarget = camTarget + (-right * dxPx + up * dyPx) * scale;
            ApplyCameraTransform();
        }

        // ==================== Theme & State ====================

        private void OnThemeChanged()
        {
            ApplyViewportTheme();
            UpdateSummary();
            if (runMode && liveSession != null)
            {
                BuildLiveScene(assembly.CompilePlan(projectName));
                ApplyLiveFrame(liveSession.CaptureFrame());
            }
            else
            {
                RebuildScene(false);
            }
            telemetryChart.Invalidate();
            Invalidate(true);
        }

        private void ApplyViewportTheme()
        {
            BackColor = Theme.AppBg;
            topBar.BackColor = Theme.SurfaceAlt;
            cameraBar.BackColor = Theme.Surface;
            runControlBar.BackColor = Theme.Surface;
            palette.BackColor = Theme.SurfaceAlt;
            sidePanel.BackColor = Theme.SurfaceAlt;
            if (paletteScrollHost != null) paletteScrollHost.BackColor = Theme.SurfaceAlt;
            if (sideScrollHost != null) sideScrollHost.BackColor = Theme.SurfaceAlt;
            statusLabel.ForeColor = Theme.InkSoft;
            summaryLabel.ForeColor = Theme.Ink;
            partInfoLabel.ForeColor = Theme.Muted;
            arenaInfoLabel.ForeColor = Theme.Muted;
            helpLabel.ForeColor = Theme.Muted;
            aiLogLabel.ForeColor = Theme.InkSoft;
            throttleCaption.ForeColor = Theme.InkSoft;
            steerCaption.ForeColor = Theme.InkSoft;
            throttleSlider.BackColor = Theme.Surface;
            steerSlider.BackColor = Theme.Surface;
            powerSwitch.BackColor = Theme.Surface;
            powerSwitch.ForeColor = Theme.Ink;
            showComCheck.BackColor = Theme.SurfaceAlt;
            showComCheck.ForeColor = Theme.Ink;
            foreach (var cap in fieldCaptions) cap.ForeColor = Theme.Muted;
            foreach (var box in new[] { aiEndpointBox, aiModelBox, aiKeyBox, aiGoalBox })
            {
                box.BackColor = Theme.Surface;
                box.ForeColor = Theme.Ink;
            }
            foreach (var pk in new[] { arenaPicker, aiProviderPicker })
            {
                pk.BackColor = Theme.Surface;
                pk.ForeColor = Theme.Ink;
                pk.Invalidate();
            }

            var top = Theme.Canvas;
            var bot = Theme.AppBg;
            viewport.Background = new LinearGradientBrush(
                Color.FromRgb(top.R, top.G, top.B),
                Color.FromRgb(bot.R, bot.G, bot.B),
                new Point(0, 0), new Point(0, 1));
            Theme.ApplyDarkScrollBarTree(this);
        }

        private void SyncSidePanelWrapWidth()
        {
            var hostWidth = sideScrollHost != null ? sideScrollHost.ViewportWidth : sidePanel.ClientSize.Width;
            var avail = Math.Max(180, hostWidth - sidePanel.Padding.Horizontal - 4);
            if (avail == lastSideWrapWidth) return;
            lastSideWrapWidth = avail;
            var wrap = new System.Drawing.Size(avail, 0);
            summaryLabel.MaximumSize = wrap;
            warningsLabel.MaximumSize = wrap;
            partInfoLabel.MaximumSize = wrap;
            arenaInfoLabel.MaximumSize = wrap;
            helpLabel.MaximumSize = wrap;
            aiLogLabel.MaximumSize = wrap;
            propSelectedLabel.MaximumSize = new System.Drawing.Size(Math.Max(172, avail - 4), 0);
            if (sideScrollHost != null) sideScrollHost.SyncScrollMetrics();
        }

        internal void EnsureStarterCarIfEmpty()
        {
            if (assembly == null || assembly.Instances == null || assembly.Instances.Count == 0)
            {
                LoadDemoCar();
            }
        }

        internal void ApplyArenaPreset(string presetKey)
        {
            if (runMode) { SyncArenaPickerFromEnvironment(); return; }
            CommitTerrain(BlockEnvironment.FromPreset(presetKey));
            var env = assembly.Environment;
            statusLabel.Text = "已切换测试场地：" + GetArenaDisplayName(env.Preset) +
                "（坡度 " + env.SlopeDegrees.ToString("0.#", CultureInfo.InvariantCulture) + "°，摩擦 μ=" +
                env.GroundFriction.ToString("0.00", CultureInfo.InvariantCulture) + "，障碍物 " +
                (env.Obstacles == null ? 0 : env.Obstacles.Count) + " 处）";
        }

        private void BuildRunControlBar()
        {
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Surface };
            flow.Controls.Add(throttleCaption);
            flow.Controls.Add(throttleSlider);
            flow.Controls.Add(steerCaption);
            flow.Controls.Add(steerSlider);
            powerSwitch.Margin = new Padding(10, 4, 8, 0);
            flow.Controls.Add(powerSwitch);
            pauseRunBtn = Workspace.Button("暂停 (P)", "play", delegate { ToggleRunPause(); });
            flow.Controls.Add(pauseRunBtn);
            resetDrive = Workspace.Button("重置 (R)", "undo", delegate { ResetRunPose(); });
            flow.Controls.Add(resetDrive);
            var slow = new UiCheck { Text = "慢放 ×¼", AutoSize = true, Margin = new Padding(6, 5, 4, 0) };
            slow.CheckedChanged += delegate { liveTimer.Interval = slow.Checked ? 64 : 16; };
            flow.Controls.Add(slow);
            locatePowerIssueBtn = Workspace.Button("返回定位异常", "bolt", delegate { LocatePowerIssueAndReturnToBuild(); }, false, ButtonKind.Tinted);
            driveTools = new Control[] {
                locatePowerIssueBtn,
                Workspace.Button("回放录制", "play", delegate { StartReplay(); }),
                Workspace.Button("导出 CSV…", "export", delegate { ExportTelemetryCsv(); }),
                Workspace.Button("ngspice 校核", "check", delegate { CrossCheckWithNgspice(); })
            };
            foreach (var tool in driveTools) tool.Visible = false;
            topBar.Controls.AddRange(driveTools);
            runControlBar.Controls.Add(flow);
            Theme.Changed += delegate { flow.BackColor = Theme.Surface; };
        }

        private bool IsTextInputFocused()
        {
            var cur = ActiveControl;
            while (cur != null)
            {
                if (cur is TextBoxBase) return true;
                var cc = cur as ContainerControl;
                cur = cc != null ? cc.ActiveControl : null;
            }
            return aiEndpointBox.Focused || aiModelBox.Focused || aiKeyBox.Focused || aiGoalBox.Focused;
        }

        protected override bool ProcessCmdKey(ref System.Windows.Forms.Message msg, Keys keyData)
        {
            if (IsTextInputFocused())
            {
                if (keyData == Keys.Escape)
                {
                    host.Focus();
                    viewport.Focus();
                    return true;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }
            if (HandleForgeShortcut(keyData)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void OnViewportPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (IsTextInputFocused()) return;
            var mods = Keyboard.Modifiers;
            var ctrl = (mods & System.Windows.Input.ModifierKeys.Control) != 0;
            var shift = (mods & System.Windows.Input.ModifierKeys.Shift) != 0;
            var alt = (mods & System.Windows.Input.ModifierKeys.Alt) != 0;
            var winKey = (Keys)KeyInterop.VirtualKeyFromKey(e.Key);
            var fullKeyData = winKey | (ctrl ? Keys.Control : Keys.None) | (shift ? Keys.Shift : Keys.None) | (alt ? Keys.Alt : Keys.None);

            // UX-05: Dispatch global shortcuts consistently regardless of 3D viewport focus.
            if (e.Key == Key.F1 ||
                (ctrl && !alt && (winKey == Keys.D1 || winKey == Keys.D2 || winKey == Keys.S ||
                 winKey == Keys.O || winKey == Keys.N || winKey == Keys.K || winKey == Keys.J ||
                 (shift && winKey == Keys.H))))
            {
                if (GlobalShortcutRequested != null && GlobalShortcutRequested(fullKeyData))
                {
                    e.Handled = true;
                    return;
                }
            }

            if (e.Key == Key.F5 && mods == System.Windows.Input.ModifierKeys.None)
            {
                if (!e.IsRepeat) ToggleRunMode();
                e.Handled = true;
                return;
            }
            if (runMode)
            {
                if (mods == System.Windows.Input.ModifierKeys.None)
                    e.Handled = HandleForgeShortcut(winKey);
                return;
            }
            if (SelectionShortcut(ctrl ? Keys.Control | winKey : winKey)) { e.Handled = true; return; }
            Keys k = Keys.None;
            if (ctrl && !alt)
            {
                if (e.Key == Key.Z) k = Keys.Control | Keys.Z;
                else if (e.Key == Key.Y) k = Keys.Control | Keys.Y;
            }
            else if (!ctrl && !alt)
            {
                switch (e.Key)
                {
                    case Key.R: k = Keys.R; break;
                    case Key.F: k = Keys.F; break;
                    case Key.Q: k = Keys.Q; break;
                    case Key.E: k = Keys.E; break;
                    case Key.H: k = Keys.H; break;
                    case Key.M: k = Keys.M; break;
                    case Key.W: k = Keys.W; break;
                    case Key.S: k = Keys.S; break;
                    case Key.A: k = Keys.A; break;
                    case Key.D: k = Keys.D; break;
                    case Key.X:
                    case Key.Delete: k = Keys.Delete; break;
                    case Key.Space: k = Keys.Space; break;
                    case Key.P: k = Keys.P; break;
                    case Key.Escape: k = Keys.Escape; break;
                    case Key.Up: k = Keys.Up; break;
                    case Key.Down: k = Keys.Down; break;
                    case Key.Left: k = Keys.Left; break;
                    case Key.Right: k = Keys.Right; break;
                    case Key.D1: k = Keys.D1; break;
                    case Key.D2: k = Keys.D2; break;
                    case Key.D3: k = Keys.D3; break;
                    case Key.D4: k = Keys.D4; break;
                    case Key.D5: k = Keys.D5; break;
                    case Key.D6: k = Keys.D6; break;
                    case Key.D7: k = Keys.D7; break;
                    case Key.D8: k = Keys.D8; break;
                    case Key.D9: k = Keys.D9; break;
                }
            }
            if (k != Keys.None && HandleForgeShortcut(k))
            {
                e.Handled = true;
            }
        }

        private int DriveAction(Keys key)
        {
            if (key == Keys.Up) return 0;
            if (key == Keys.Down) return 1;
            if (key == Keys.Left) return 2;
            if (key == Keys.Right) return 3;
            return Array.IndexOf(driveKeys, key.ToString());
        }

        private void ReadHeldControls()
        {
            var axes = heldDriveKeys.Select(DriveAction).ToArray();
            throttleSlider.Value = (axes.Contains(0) ? 100 : 0) - (axes.Contains(1) ? 100 : 0);
            steerSlider.Value = (axes.Contains(3) ? 100 : 0) - (axes.Contains(2) ? 100 : 0);
        }

        internal void ReleaseDriveKey(Keys key)
        {
            if (heldDriveKeys.Remove(key)) ReadHeldControls();
        }

        internal void ReleaseDriveKeysPublic()
        {
            ReleaseDriveKeys();
        }

        internal void ResetDriveInputs()
        {
            heldDriveKeys.Clear();
            throttleSlider.Value = 0;
            steerSlider.Value = 0;
        }

        private void ReleaseDriveKeys()
        {
            if (heldDriveKeys.Count == 0) return;
            heldDriveKeys.Clear();
            ReadHeldControls();
        }

        internal bool HandleForgeShortcut(Keys keyData)
        {
            if (runMode)
            {
                var action = DriveAction(keyData);
                if (action >= 0 && action <= 3 && assembly.MomentaryDrive)
                {
                    heldDriveKeys.Add(keyData);
                    ReadHeldControls();
                    return true;
                }
                if (action == 0) { throttleSlider.Value = Math.Min(100, throttleSlider.Value + 20); return true; }
                if (action == 1) { throttleSlider.Value = Math.Max(-100, throttleSlider.Value - 20); return true; }
                if (action == 2) { steerSlider.Value = Math.Max(-100, steerSlider.Value - 25); return true; }
                if (action == 3) { steerSlider.Value = Math.Min(100, steerSlider.Value + 25); return true; }
                if (action == 4) { ReleaseDriveKeys(); throttleSlider.Value = steerSlider.Value = 0; return true; }
                if (action == 5) { powerSwitch.Checked = !powerSwitch.Checked; return true; }
                if (action == 6) { ToggleRunPause(); return true; }
                if (action == 7) { ResetRunPose(); return true; }
                if (keyData == Keys.H) { FocusCameraOnAssembly(true); return true; }
                if (keyData == Keys.Escape) { ToggleRunMode(); return true; }
                return false;
            }

            if (SelectionShortcut(keyData)) return true;
            if (keyData == Keys.Space && host.ContainsFocus) { ToggleRunMode(); return true; }
            if (keyData == Keys.R) { RotateYaw(); return true; }
            if (keyData == Keys.F) { RotatePitch(); return true; }
            if (keyData == Keys.Q) { NudgeSnapOffset(-1); return true; }
            if (keyData == Keys.E) { NudgeSnapOffset(1); return true; }
            if (keyData == Keys.H) { FocusCameraOnAssembly(true); return true; }
            if (keyData == Keys.M) { ToggleMirror(); return true; }
            if (keyData == Keys.W) { ToggleWireMode(); return true; }
            if (keyData == Keys.Escape)
            {
                if (wireMode)
                {
                    if (wireStartBlockId != null)
                    {
                        ClearWirePreview();
                        statusLabel.Text = "已取消当前接线起点 · 请重新点击任意黄色/红色端子球开始连线（再按 Esc 退出接线模式）";
                    }
                    else ToggleWireMode();
                    return true;
                }
                if (deleteMode || placeMode)
                {
                    ExitToSelectMode();
                    return true;
                }
                return false;
            }
            if (keyData == Keys.Delete || keyData == Keys.X) { ToggleDeleteMode(); return true; }
            if (keyData == (Keys.Control | Keys.Z)) { Undo(); return true; }
            if (keyData == (Keys.Control | Keys.Y)) { Redo(); return true; }
            if (keyData >= Keys.D1 && keyData <= Keys.D9)
            {
                SelectPartByQuickIndex((int)(keyData - Keys.D1));
                return true;
            }
            return false;
        }

        private void NudgeSnapOffset(int delta)
        {
            if (transformDraft != null) { ShiftTransform(0, 0, delta); return; }
            snapOffsetNudge = Math.Max(-100, Math.Min(100, snapOffsetNudge + delta));
            RefreshHoverPreviewAtCurrentMouse();
            statusLabel.Text = "吸附对齐偏移：" + (snapOffsetNudge >= 0 ? "+" : "") + snapOffsetNudge +
                " 格（" + (snapOffsetNudge * assembly.GridMeters * 1000).ToString("0.##") + " mm）· Shift+滚轮 或 Q/E 可继续微调";
        }

        private void SelectPartByQuickIndex(int index)
        {
            var visible = BlockCatalog.All
                .Where(d => activeCategory == "全部" || d.Category == activeCategory)
                .ToList();
            if (index >= 0 && index < visible.Count)
                SelectBlockType(visible[index].Type);
        }

        // ==================== Viewport Mouse Handling ====================

        private void OnViewportPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            host.Focus();
            viewport.Focus();

            pointerDown = true;
            pointerButton = e.ChangedButton;
            pointerDragged = false;
            pointerDownPos = e.GetPosition(viewport.Viewport);
            pointerLastPos = pointerDownPos;

            var shift = (Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) != 0;
            pointerPanMode = (e.ChangedButton == MouseButton.Middle) ||
                             (shift && (e.ChangedButton == MouseButton.Left || e.ChangedButton == MouseButton.Right));
            BlockInstance hit;
            Point3D at;
            grabSelection = !runMode && !placeMode && !wireMode && !deleteMode && transformDraft == null &&
                pointerButton == MouseButton.Left && Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None &&
                selectedBlocks.Count > 0 && TryHitBlock(pointerDownPos, out hit, out at) && selectedBlocks.Contains(hit.Id);

            viewport.Viewport.CaptureMouse();
            e.Handled = true;
        }

        private void OnViewportPreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            var pos = e.GetPosition(viewport.Viewport);

            if (pointerDown)
            {
                var totalDx = pos.X - pointerDownPos.X;
                var totalDy = pos.Y - pointerDownPos.Y;
                if (!pointerDragged && (Math.Abs(totalDx) > DragThresholdPx || Math.Abs(totalDy) > DragThresholdPx))
                {
                    pointerDragged = true;
                    ClearGhost();
                    if (grabSelection) BeginGrab();
                }

                if (pointerDragged)
                {
                    var dx = pos.X - pointerLastPos.X;
                    var dy = pos.Y - pointerLastPos.Y;
                    if (grabSelection) PositionTransform(pos);
                    else if (pointerPanMode)
                    {
                        PanCameraByPixels(dx, dy);
                    }
                    else
                    {
                        camYawDeg -= dx * 0.45;
                        camPitchDeg += dy * 0.40;
                        ApplyCameraTransform();
                    }
                }
                pointerLastPos = pos;
                e.Handled = true;
                return;
            }

            if (runMode) return;
            if (transformDraft != null) { PositionTransform(pos); return; }

            if (wireMode)
            {
                UpdateWireHover(pos);
                return;
            }

            if (deleteMode || (Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Alt) != 0)
            {
                ClearGhost();
                BlockInstance delHit;
                Point3D delPt;
                if (TryHitBlock(pos, out delHit, out delPt))
                    statusLabel.Text = "删除瞄准：" + BlockCatalog.Get(delHit.Type).Name + " · 左键单击立即移除";
                return;
            }

            if (!placeMode)
            {
                ClearGhost();
                return;
            }

            int tx, ty, tz;
            SnapFaceHighlight snapFace;
            if (TryComputeSnapCell(pos, out tx, out ty, out tz, out snapFace))
                UpdateGhost(tx, ty, tz, snapFace);
            else
                ClearGhost();
        }

        private void OnViewportPreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (viewport.Viewport.IsMouseCaptured) viewport.Viewport.ReleaseMouseCapture();
            var wasDragged = pointerDragged;
            var btn = pointerButton;
            pointerDown = false;
            pointerDragged = false;
            var pos = e.GetPosition(viewport.Viewport);
            e.Handled = true;

            if (wasDragged)
            {
                if (grabSelection && transformDraft != null)
                {
                    grabSelection = false;
                    FinishTransform(true);
                    return;
                }
                if (transformDraft != null) return;
                if (!runMode && !wireMode && !deleteMode)
                    RefreshHoverPreviewAtPoint(pos);
                return;
            }

            if (runMode) return;
            grabSelection = false;

            if (transformDraft != null)
            {
                if (btn == MouseButton.Left) FinishTransform(true);
                else if (btn == MouseButton.Right) FinishTransform(false);
                return;
            }

            if (btn == MouseButton.Middle)
            {
                // Eyedropper / Pipette: pick hovered block's type and orientation
                BlockInstance pipHit;
                Point3D pipPt;
                if (TryHitBlock(pos, out pipHit, out pipPt))
                {
                    currentOrient = pipHit.Orient;
                    SelectBlockType(pipHit.Type);
                    statusLabel.Text = "吸管已拾取：" + BlockCatalog.Get(pipHit.Type).Name + "（朝向 #" + currentOrient + "）";
                }
                return;
            }

            if (btn == MouseButton.Right)
            {
                // Right-click tap on a block opens context menu (or cancels wire/place mode on empty space)
                if (wireMode && wireStartBlockId != null)
                {
                    ClearWirePreview();
                    statusLabel.Text = "已取消接线起点 · 请重新点击任意端子球";
                    return;
                }
                BlockInstance ctxHit;
                Point3D ctxPt;
                if (TryHitBlock(pos, out ctxHit, out ctxPt))
                {
                    ShowBlockContextMenu(ctxHit);
                }
                else if (placeMode || deleteMode)
                {
                    ExitToSelectMode();
                }
                return;
            }

            if (btn == MouseButton.Left)
            {
                HandleLeftClickTap(pos);
            }
        }

        private void OnViewportPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var mods = Keyboard.Modifiers;
            if (!runMode && (mods & System.Windows.Input.ModifierKeys.Control) != 0)
            {
                // Ctrl + Wheel: rotate block orientation right in place
                if (e.Delta > 0) RotateYaw();
                else RotatePitch();
                e.Handled = true;
                return;
            }
            if (!runMode && (mods & System.Windows.Input.ModifierKeys.Shift) != 0)
            {
                // Shift + Wheel: nudge snap offset (+1 / -1 cell)
                NudgeSnapOffset(e.Delta > 0 ? 1 : -1);
                e.Handled = true;
                return;
            }

            var factor = Math.Pow(0.87, e.Delta / 120.0);
            camDistance *= factor;
            ApplyCameraTransform();
            e.Handled = true;
        }

        private void RefreshHoverPreviewAtCurrentMouse()
        {
            if (runMode || wireMode || deleteMode || !placeMode) { ClearGhost(); return; }
            var pos = Mouse.GetPosition(viewport.Viewport);
            if (pos.X < 0 || pos.Y < 0 || pos.X > viewport.ActualWidth || pos.Y > viewport.ActualHeight) return;
            RefreshHoverPreviewAtPoint(pos);
        }

        private void RefreshHoverPreviewAtPoint(Point pos)
        {
            if (!placeMode) { ClearGhost(); return; }
            int tx, ty, tz;
            SnapFaceHighlight snapFace;
            if (TryComputeSnapCell(pos, out tx, out ty, out tz, out snapFace))
                UpdateGhost(tx, ty, tz, snapFace);
            else
                ClearGhost();
        }

        private void HandleLeftClickTap(Point pos)
        {
            if (wireMode)
            {
                var pin = FindNearestPinAtCursor(pos);
                if (pin != null)
                {
                    HandleTerminalPinClicked(pin);
                    return;
                }
                BlockInstance hitWireBlock;
                Point3D hitWirePt;
                if (TryHitBlock(pos, out hitWireBlock, out hitWirePt))
                {
                    HandleWireClickFallbackMenu(hitWireBlock);
                }
                return;
            }

            var isDelete = deleteMode || (Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Alt) != 0;
            if (isDelete)
            {
                BlockInstance hitBlock;
                Point3D hitPt;
                if (TryHitBlock(pos, out hitBlock, out hitPt))
                {
                    PushUndo();
                    assembly.Remove(hitBlock.Id);
                    CommitAndRefresh(false);
                    statusLabel.Text = "已删除积木：" + BlockCatalog.Get(hitBlock.Type).Name;
                }
                return;
            }

            if (!placeMode)
            {
                // Select / Inspect mode: clicking a block selects it in the Part Tree & Property Inspector
                BlockInstance selHit;
                Point3D selPt;
                TryHitBlock(pos, out selHit, out selPt);
                SelectBlocks(selHit, (Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0);
                return;
            }

            int tx, ty, tz;
            SnapFaceHighlight snapFace;
            if (!TryComputeSnapCell(pos, out tx, out ty, out tz, out snapFace)) return;
            string reason;
            if (!CanPlaceHere(tx, ty, tz, out reason))
            {
                statusLabel.Text = "无法放置：" + reason;
                return;
            }

            PushUndo();
            PlaceHere(tx, ty, tz);
            if (mirrorY)
            {
                var my = ComputeMirroredY(ty, selectedType, currentOrient);
                string mirrorReason;
                if (my != ty && CanPlaceHere(tx, my, tz, out mirrorReason))
                    PlaceHere(tx, my, tz);
            }
            CommitAndRefresh(false);
            RefreshHoverPreviewAtPoint(pos);
            statusLabel.Text = "已放置 " + BlockCatalog.Get(selectedType).Name + " @ (" + tx + ", " + ty + ", " + tz + ")";
        }

        private void ShowBlockContextMenu(BlockInstance target)
        {
            var def = BlockCatalog.Get(target.Type);
            var menu = Theme.Menu();
            if (!selectedBlocks.Contains(target.Id)) SelectBlocks(target, false);
            menu.Items.Add("移动所选积木    G", null, delegate { StartTransform(false); });
            menu.Items.Add("复制所选积木    Ctrl+D", null, delegate { StartTransform(true); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("拾取同款零件与朝向（吸管）", null, delegate
            {
                currentOrient = target.Orient;
                SelectBlockType(target.Type);
                statusLabel.Text = "已拾取：" + def.Name + "（朝向 #" + currentOrient + "）";
            });
            menu.Items.Add("原地水平旋转 90°", null, delegate
            {
                try
                {
                    PushUndo();
                    assembly.Rotate(target.Id, BlockOrientation.RotateYaw(target.Orient));
                    CommitAndRefresh(false);
                    statusLabel.Text = "已旋转 " + def.Name;
                }
                catch (Exception ex)
                {
                    undoStack.Pop();
                    UpdateUndoButtons();
                    statusLabel.Text = "旋转受阻：" + ex.Message;
                }
            });
            if (def.Terminals != null && def.Terminals.Length > 0)
            {
                menu.Items.Add(new ToolStripSeparator());
                foreach (var term in def.Terminals)
                {
                    var t = term;
                    menu.Items.Add("从端子 [" + t + "] 开始拉线", null, delegate
                    {
                        if (!wireMode) ToggleWireMode();
                        wireStartBlockId = target.Id;
                        wireStartTerminal = t;
                        wireStartPoint = ComputeTerminalWorldPoint(target, t);
                        statusLabel.Text = "接线起点：" + def.Name + " [" + t + "] · 请直接点击目标积木上的彩色端子球";
                    });
                }
                var attachedWires = assembly.Wires == null ? 0 :
                    assembly.Wires.Count(w => w.FromBlockId == target.Id || w.ToBlockId == target.Id);
                if (attachedWires > 0)
                {
                    menu.Items.Add("断开此积木的 " + attachedWires + " 根导线", null, delegate
                    {
                        PushUndo();
                        assembly.Wires.RemoveAll(w => w.FromBlockId == target.Id || w.ToBlockId == target.Id);
                        CommitAndRefresh(false);
                        statusLabel.Text = "已断开 " + def.Name + " 上的全部三维导线";
                    });
                }
            }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("删除 " + def.Name, null, delegate
            {
                PushUndo();
                assembly.Remove(target.Id);
                CommitAndRefresh(false);
                statusLabel.Text = "已删除：" + def.Name;
            });
            menu.Show(System.Windows.Forms.Cursor.Position);
        }

        // ==================== Direct 3D Terminal Sphere Wiring ====================

        private Point3D ComputeTerminalWorldPoint(BlockInstance b, string terminal)
        {
            var d = BlockCatalog.Get(b.Type);
            var g = assembly.GridMeters > 0 ? assembly.GridMeters : BlockAssembly.DefaultGrid;
            var terms = d.Terminals ?? new string[0];
            var idx = 0;
            for (var i = 0; i < terms.Length; i++)
                if (string.Equals(terms[i], terminal, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }

            var lx = d.SizeX * g;
            var ly = d.SizeY * g;
            var lz = d.SizeZ * g;
            double ox = 0, oy = 0, oz = lz * 0.5 + 0.0045;
            if (d.Kind == "wheel")
            {
                // Place M+ / M- pins neatly on top of the inner motor gearbox housing
                ox = -0.010;
                oy = -d.WidthMeters * 0.35 + (idx == 0 ? -0.005 : 0.005);
                oz = 0.016;
            }
            else if (terms.Length > 1)
            {
                var span = Math.Max(0.010, (lx >= ly ? lx : ly) * 0.62);
                var pos = -span * 0.5 + span * idx / (terms.Length - 1.0);
                if (lx >= ly) ox = pos; else oy = pos;
            }

            var c = BlockCenter(b);
            var ex = BlockOrientation.RotateVector(b.Orient, 1, 0, 0);
            var ey = BlockOrientation.RotateVector(b.Orient, 0, 1, 0);
            var ez = BlockOrientation.RotateVector(b.Orient, 0, 0, 1);
            return new Point3D(
                c.X + ex[0] * ox + ey[0] * oy + ez[0] * oz,
                c.Y + ex[1] * ox + ey[1] * oy + ez[1] * oz,
                c.Z + ex[2] * ox + ey[2] * oy + ez[2] * oz);
        }

        private TerminalPinTag FindNearestPinAtCursor(Point mousePos)
        {
            // 1. Direct ray hit on a terminal sphere
            TerminalPinTag directPin = null;
            double bestRayDist = double.MaxValue;
            VisualTreeHelper.HitTest(viewport.Viewport, null, result =>
            {
                var ray = result as RayMeshGeometry3DHitTestResult;
                if (ray != null && ray.DistanceToRayOrigin < bestRayDist)
                {
                    TerminalPinTag tag;
                    if (visualToPin.TryGetValue(ray.VisualHit, out tag))
                    {
                        bestRayDist = ray.DistanceToRayOrigin;
                        directPin = tag;
                    }
                }
                return HitTestResultBehavior.Continue;
            }, new PointHitTestParameters(mousePos));
            if (directPin != null) return directPin;

            // 2. Screen-space proximity magnetic snap within 28 pixels of any visible terminal sphere!
            TerminalPinTag closest = null;
            double bestPx2 = 28.0 * 28.0;
            foreach (var pin in activePins)
            {
                var pt2d = Viewport3DHelper.Point3DtoPoint2D(viewport.Viewport, pin.Position);
                var dx = pt2d.X - mousePos.X;
                var dy = pt2d.Y - mousePos.Y;
                var d2 = dx * dx + dy * dy;
                if (d2 < bestPx2)
                {
                    bestPx2 = d2;
                    closest = pin;
                }
            }
            return closest;
        }

        private void ClearWirePreview()
        {
            wireStartBlockId = null;
            wireStartTerminal = null;
            lastHoveredPin = null;
            if (rubberWireVisual != null) { viewport.Children.Remove(rubberWireVisual); rubberWireVisual = null; }
            if (hoverPinHighlight != null) { viewport.Children.Remove(hoverPinHighlight); hoverPinHighlight = null; }
        }

        private void UpdateWireHover(Point mousePos)
        {
            var pin = FindNearestPinAtCursor(mousePos);
            var pinChanged = !ReferenceEquals(pin, lastHoveredPin);
            if (pinChanged)
            {
                lastHoveredPin = pin;
                if (pin == null)
                {
                    if (hoverPinHighlight != null)
                    {
                        viewport.Children.Remove(hoverPinHighlight);
                        hoverPinHighlight = null;
                    }
                }
                else
                {
                    if (hoverPinHighlight == null)
                    {
                        hoverPinHighlight = new SphereVisual3D
                        {
                            Center = pin.Position,
                            Radius = 0.0072,
                            Fill = new SolidColorBrush(ToWpfColor(Theme.Success))
                        };
                        viewport.Children.Add(hoverPinHighlight);
                    }
                    else
                    {
                        hoverPinHighlight.Center = pin.Position;
                    }
                    var bName = BlockCatalog.Get(pin.Block.Type).Name;
                    if (wireStartBlockId == null)
                    {
                        statusLabel.Text = "瞄准端子：" + bName + " [" + pin.Terminal + "] · 左键单击设为起点";
                    }
                    else
                    {
                        var startBlock = assembly.Instances.FirstOrDefault(b => b.Id == wireStartBlockId);
                        var startName = startBlock != null ? BlockCatalog.Get(startBlock.Type).Name : "起点";
                        statusLabel.Text = "左键完成连线：" + startName + " [" + wireStartTerminal + "] ──▶ " + bName + " [" + pin.Terminal + "]";
                    }
                }
            }

            if (pin != null && wireStartBlockId != null)
            {
                UpdateRubberWire(wireStartPoint, pin.Position);
            }
            else if (pin == null && wireStartBlockId != null)
            {
                var ray = Viewport3DHelper.Point2DtoRay3D(viewport.Viewport, mousePos);
                if (ray != null)
                {
                    var hover3D = ray.Origin + ray.Direction * (camDistance * 0.85);
                    UpdateRubberWire(wireStartPoint, hover3D);
                }
            }
        }

        private void UpdateRubberWire(Point3D p1, Point3D p2)
        {
            var mid = new Point3D((p1.X + p2.X) * 0.5, (p1.Y + p2.Y) * 0.5, Math.Max(p1.Z, p2.Z) + 0.018);
            if (rubberWireVisual == null)
            {
                rubberWireVisual = new LinesVisual3D
                {
                    Color = ToWpfColor(Theme.Accent),
                    Thickness = 3.2,
                    Points = new Point3DCollection { p1, mid, mid, p2 }
                };
                viewport.Children.Add(rubberWireVisual);
            }
            else
            {
                rubberWireVisual.Points = new Point3DCollection { p1, mid, mid, p2 };
            }
        }

        private void HandleTerminalPinClicked(TerminalPinTag pin)
        {
            var def = BlockCatalog.Get(pin.Block.Type);
            if (wireStartBlockId == null)
            {
                wireStartBlockId = pin.Block.Id;
                wireStartTerminal = pin.Terminal;
                wireStartPoint = pin.Position;
                statusLabel.Text = "已选起点：" + def.Name + " [" + pin.Terminal + "] · 请移动鼠标点击目标端子球（右键或 Esc 取消）";
                return;
            }

            try
            {
                PushUndo();
                assembly.Wire(wireStartBlockId, wireStartTerminal, pin.Block.Id, pin.Terminal);
                ClearWirePreview();
                CommitAndRefresh(false);
                statusLabel.Text = "已连接三维导线至 " + def.Name + " [" + pin.Terminal + "] · 可继续点选下一对端子";
            }
            catch (Exception ex)
            {
                undoStack.Pop();
                UpdateUndoButtons();
                ClearWirePreview();
                statusLabel.Text = "接线未成功：" + ex.Message;
            }
        }

        private void HandleWireClickFallbackMenu(BlockInstance hitBlock)
        {
            var def = BlockCatalog.Get(hitBlock.Type);
            if (def.Terminals == null || def.Terminals.Length == 0)
            {
                statusLabel.Text = def.Name + " 为纯结构件，没有电气端子。";
                return;
            }
            var menu = Theme.Menu();
            foreach (var term in def.Terminals)
            {
                var t = term;
                menu.Items.Add(def.Name + "  [" + t + "]", null, delegate
                {
                    HandleTerminalPinClicked(new TerminalPinTag
                    {
                        Block = hitBlock,
                        Terminal = t,
                        Position = ComputeTerminalWorldPoint(hitBlock, t)
                    });
                });
            }
            menu.Show(System.Windows.Forms.Cursor.Position);
        }

        // ==================== Side Panel & Palette ====================

        private Label Caption(string text)
        {
            var lbl = new Label { Text = text, Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = true, Margin = new Padding(0, 4, 0, 2) };
            fieldCaptions.Add(lbl);
            return lbl;
        }

        private void BuildSidePanel()
        {
            var secSummary = new UiSection { Text = "工程与稳定性", Dock = DockStyle.Top };
            showConstraintsCheck.CheckedChanged += delegate { if (!runMode) RebuildScene(false); };

            var treeSection = new UiSection { Text = "零件树与属性面板", Dock = DockStyle.Top };
            var propBox = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(0, 4, 0, 6) };
            assemblyTree.BackColor = Theme.Surface;
            assemblyTree.ForeColor = Theme.Ink;
            assemblyTree.AfterSelect += delegate { OnAssemblyTreeSelected(); };
            propBox.Controls.Add(assemblyTree);
            propBox.Controls.Add(propSelectedLabel);
            propBox.Controls.Add(Caption("质量覆盖 (kg)"));
            propMassBox.Dock = DockStyle.Fill;
            propBox.Controls.Add(propMassBox);
            propBox.Controls.Add(parameterCaption = Caption("电气参数 / 负载转矩"));
            propVoltBox.Dock = DockStyle.Fill;
            propBox.Controls.Add(propVoltBox);
            propBox.Controls.Add(resistanceCaption = Caption("电源内阻 (Ω)"));
            propBox.Controls.Add(sourceResistance);
            resistanceCaption.Visible = sourceResistance.Visible = false;
            propBox.Controls.Add(Caption("工程材料"));
            foreach (var mat in MaterialCatalog.All)
                propMaterialPicker.Items.Add(mat.Id + " · " + mat.Name);
            if (propMaterialPicker.Items.Count > 0) propMaterialPicker.SelectedIndex = 0;
            propMaterialPicker.Dock = DockStyle.Fill;
            propBox.Controls.Add(propMaterialPicker);
            propBox.Controls.Add(propVisualStatusLabel);
            propResetVisualBtn = Workspace.Button("恢复默认外观", "undo", delegate { RestoreSelectedBlockDefaultVisual(); });
            propResetVisualBtn.Enabled = false;
            var propBtns = Workspace.Toolbar();
            propBtns.AutoSize = true;
            propBtns.WrapContents = true;
            propBtns.Controls.AddRange(new Control[]
            {
                Workspace.Button("应用参数", "check", delegate { ApplySelectedBlockProperties(); }, true),
                Workspace.Button("自动识别约束", "tools", delegate { RunAutoConstraints(); }),
                propResetVisualBtn
            });
            propBox.Controls.Add(propBtns);

            var wireSection = new UiSection { Text = "接线管理器（可视化配线）", Dock = DockStyle.Top };
            var wireBox = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(0, 4, 0, 6) };
            wireBox.Controls.Add(Caption("起点端子"));
            wireFromPicker.Dock = DockStyle.Fill;
            wireBox.Controls.Add(wireFromPicker);
            wireBox.Controls.Add(Caption("终点端子"));
            wireToPicker.Dock = DockStyle.Fill;
            wireBox.Controls.Add(wireToPicker);
            var wireActions = Workspace.Toolbar();
            wireActions.AutoSize = true;
            wireActions.WrapContents = true;
            wireActions.Controls.AddRange(new Control[]
            {
                Workspace.Button("连接端子", "wire", delegate { ConnectSelectedInspectorPins(); }, true),
                Workspace.Button("智能接线", "bolt", delegate { RunAutoWire(); }, false, ButtonKind.Tinted),
                Workspace.Button("删选中线", "trash", delegate { RemoveSelectedInspectorWire(); }),
                Workspace.Button("清全部线", "trash", delegate { ClearAllWires(); })
            });
            wireBox.Controls.Add(wireActions);
            wireBox.Controls.Add(Caption("已连接导线（选中可删）"));
            wireListBox.BackColor = Theme.Surface;
            wireListBox.ForeColor = Theme.Ink;
            wireBox.Controls.Add(wireListBox);

            var arenaSection = new UiSection { Text = "测试场地与三维地形", Dock = DockStyle.Top };
            var arenaBox = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(0, 4, 0, 6) };
            arenaPicker.Dock = DockStyle.Fill;
            arenaBox.Controls.Add(arenaPicker);
            var obsBtns = Workspace.Toolbar();
            obsBtns.AutoSize = true;
            obsBtns.WrapContents = true;
            obsBtns.Controls.AddRange(new Control[]
            {
                Workspace.Button("+斜坡", "plus", delegate { AddQuickObstacle("ramp"); }),
                Workspace.Button("+减速带", "plus", delegate { AddQuickObstacle("box"); }),
                Workspace.Button("+台阶", "plus", delegate { AddQuickObstacle("step"); }),
                Workspace.Button("清障碍", "trash", delegate { ClearObstacles(); })
            });
            arenaBox.Controls.Add(obsBtns);

            var aiSection = new UiSection { Text = "AI 机电副驾（草稿闭环）", Dock = DockStyle.Top };
            var aiPanel = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(0, 4, 0, 4) };
            aiPanel.Controls.Add(Caption("协议 (openai / gemini / claude)"));
            aiProviderPicker.Dock = DockStyle.Fill; aiPanel.Controls.Add(aiProviderPicker);
            aiPanel.Controls.Add(Caption("模型端点"));
            aiEndpointBox.Dock = DockStyle.Fill; aiPanel.Controls.Add(aiEndpointBox);
            aiPanel.Controls.Add(Caption("模型 ID"));
            aiModelBox.Dock = DockStyle.Fill; aiPanel.Controls.Add(aiModelBox);
            aiPanel.Controls.Add(Caption("API Key（仅内存）"));
            aiKeyBox.Dock = DockStyle.Fill; aiPanel.Controls.Add(aiKeyBox);
            aiPanel.Controls.Add(Caption("构建需求"));
            aiGoalBox.Dock = DockStyle.Fill; aiPanel.Controls.Add(aiGoalBox);
            var aiBtns = Workspace.Toolbar();
            aiBtns.AutoSize = true;
            aiBtns.WrapContents = true;
            aiBtns.Controls.AddRange(new Control[]
            {
                aiRunBtn,
                Workspace.Button("看图自查", "cube", delegate { RunAiVisualReview(); }),
                Workspace.Button("需求自动优化", "play", delegate { RunRequirementOptimization(); }),
                aiApplyBtn,
                aiDiscardBtn
            });
            aiPanel.Controls.Add(aiBtns);

            Control[] jointAndInspectionControls;
            BuildJointAndInspectionPanels(out jointAndInspectionControls);

            sidePanel.Controls.Add(helpLabel);
            sidePanel.Controls.Add(aiLogLabel);
            sidePanel.Controls.Add(aiPanel);
            sidePanel.Controls.Add(aiSection);
            sidePanel.Controls.Add(arenaInfoLabel);
            sidePanel.Controls.Add(arenaBox);
            sidePanel.Controls.Add(arenaSection);
            sidePanel.Controls.Add(wireBox);
            sidePanel.Controls.Add(wireSection);
            foreach (var ctrl in jointAndInspectionControls)
                sidePanel.Controls.Add(ctrl);
            sidePanel.Controls.Add(propBox);
            sidePanel.Controls.Add(treeSection);
            sidePanel.Controls.Add(partInfoLabel);
            sidePanel.Controls.Add(showConstraintsCheck);
            sidePanel.Controls.Add(showComCheck);
            sidePanel.Controls.Add(warningsLabel);
            sidePanel.Controls.Add(summaryLabel);
            sidePanel.Controls.Add(secSummary);
        }

        private void ExportSelectionComponent()
        {
            if (runMode) return;
            if (selectedBlocks.Count == 0)
            {
                System.Windows.Forms.MessageBox.Show(this, "请先在 3D 视口中选中至少一块积木（Ctrl+单击可多选），再另存为可复用组件。", "另存为可复用组件");
                return;
            }
            using (var dlg = new SaveFileDialog { Title = "将选区另存为可复用组件", Filter = "ElectroForge 工程 (*.efproj)|*.efproj", FileName = "component.efproj" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var name = Path.GetFileNameWithoutExtension(dlg.FileName);
                    var comp = BlockTransform.ExportSelection(assembly, selectedBlocks, name);
                    ProjectStore.Save(dlg.FileName, comp);
                    var info = BlockTransform.InspectImport(null, comp);
                    statusLabel.Text = "已另存组件 " + info.Name + "（" + info.BlockCount + " 块积木，" + info.WireCount + " 根内部导线，" + info.ConstraintCount + " 条约束）";
                }
                catch (Exception ex) { System.Windows.Forms.MessageBox.Show(this, ex.Message, "另存组件失败"); }
            }
        }

        private void ImportComponentFromProject()
        {
            if (runMode) return;
            using (var dlg = new OpenFileDialog { Title = "从其他工程导入 3D 组件", Filter = "ElectroForge 工程 (*.efproj)|*.efproj" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var compProj = ProjectStore.Load(dlg.FileName);
                    var info = BlockTransform.InspectImport(assembly, compProj);
                    var preview = new StringBuilder();
                    preview.AppendLine("组件名称：" + info.Name);
                    preview.AppendLine("单位 / 网格：" + info.Unit + " / " + (info.GridMeters * 1000.0).ToString("0.##", CultureInfo.InvariantCulture) + " mm");
                    preview.AppendLine("包含：" + info.BlockCount + " 块积木，" + info.WireCount + " 根导线，" + info.ConstraintCount + " 条机械约束" +
                        (info.CustomVisualCount > 0 ? ("，" + info.CustomVisualCount + " 个自定义外观网格") : ""));
                    if (info.MissingTypes != null && info.MissingTypes.Count > 0)
                        preview.AppendLine("缺失标准件依赖：" + string.Join(", ", info.MissingTypes));
                    if (info.Warnings != null && info.Warnings.Count > 0)
                        preview.AppendLine("提示：" + string.Join("；", info.Warnings));
                    if (!info.Compatible)
                    {
                        System.Windows.Forms.MessageBox.Show(this, preview.ToString() + "\n组件不兼容，原工程保持不变。", "导入组件检查未通过", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    preview.AppendLine("\n是否确认导入到当前装配空位？（导入后可用 Ctrl+Z 撤销）");
                    if (System.Windows.Forms.MessageBox.Show(this, preview.ToString(), "导入组件预览", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        return;

                    int offsetX = assembly.Instances.Count == 0 ? 0 : (assembly.Instances.Max(b => b.X + BlockAssembly.EffectiveSize(b)[0]) + 2);
                    string[] importedIds;
                    var merged = BlockTransform.ImportInto(assembly, compProj, offsetX, 0, 0, out importedIds);
                    PushUndo();
                    assembly = merged;
                    selectedBlocks.Clear();
                    foreach (var id in importedIds) selectedBlocks.Add(id);
                    if (!CommitAndRefresh(false)) return;
                    statusLabel.Text = "已导入组件 " + info.Name + "（" + importedIds.Length + " 块积木，偏移 X=" + offsetX + "），可按 G 移动或 Ctrl+Z 撤销";
                }
                catch (Exception ex) { System.Windows.Forms.MessageBox.Show(this, "导入失败（原工程未修改）：" + ex.Message, "导入组件失败"); }
            }
        }

        private void RunPhotoIntakeDialog()
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "导入实物设备照片（照片导入 → 零件匹配 → 人工确认 → 装配）",
                Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp"
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    PhotoIntakeDraft draft;
                    var hasExternalModel = !string.IsNullOrWhiteSpace(aiKeyBox.Text) ||
                        (!string.IsNullOrWhiteSpace(aiEndpointBox.Text) && aiEndpointBox.Text.Contains("127.0.0.1"));
                    if (hasExternalModel)
                    {
                        var provName = (aiProviderPicker.SelectedItem as string) ?? "openai";
                        var prov = ModelProviderFactory.Create(provName, aiEndpointBox.Text.Trim(), aiModelBox.Text.Trim(), aiKeyBox.Text.Trim(), 1024);
                        draft = PhotoIntakeWorkflow.RecognizeWithModel(dlg.FileName, prov);
                    }
                    else
                    {
                        var input = PromptThemedInput(
                            "照片可见零件标注（离线模式）",
                            "未配置外部多模态模型 API Key，请用逗号输入照片中可见零件描述（将自动匹配标准件，并进入人工确认）：",
                            "2020铝型材底盘, 3S锂电池 11.1V, 拨动开关, TT直流减速电机, 钢制传动轴, 608滚珠轴承, 65mm独立车轮, 万向轮");
                        if (string.IsNullOrWhiteSpace(input)) return;
                        var obs = input.Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => new PhotoPartObservation { RawName = s.Trim(), Quantity = 1, EvidenceNote = "人工标注自照片 " + Path.GetFileName(dlg.FileName) })
                            .ToList();
                        draft = PhotoIntakeWorkflow.CreateFromObservations(dlg.FileName, obs, "human-annotated-photo");
                    }

                    var lines = new StringBuilder();
                    lines.AppendLine("照片文件：" + Path.GetFileName(draft.PhotoPath));
                    lines.AppendLine("识别来源：" + draft.RecognitionSource);
                    lines.AppendLine("----------------------------------------");
                    foreach (var it in draft.Items)
                    {
                        var matchStr = string.IsNullOrEmpty(it.MatchedBlockType)
                            ? "[未知/未匹配]"
                            : (it.MatchedBlockName + " (" + it.MatchedBlockType + ", 置信度 " + (it.MatchConfidence * 100).ToString("0", CultureInfo.InvariantCulture) + "%)");
                        lines.AppendLine("• " + it.RawName + " → " + matchStr);
                    }
                    lines.AppendLine();
                    lines.AppendLine("是否人工确认以上匹配结果并自动生成机械装配与电气连接？");
                    if (System.Windows.Forms.MessageBox.Show(this, lines.ToString(), "人工确认标准件匹配", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    {
                        statusLabel.Text = "已取消照片装配（未经人工确认不会修改当前工程）。";
                        return;
                    }

                    PhotoIntakeWorkflow.ConfirmAllMatched(draft);
                    var built = PhotoIntakeWorkflow.BuildAssemblyFromConfirmedDraft(draft);
                    LoadTemplateAssembly(built, "照片确认装配（" + Path.GetFileName(draft.PhotoPath) + "）", draft);
                    if (BlenderPlugin.Find() != null && aiLogLabel != null)
                        aiLogLabel.Text = "已关联照片 " + Path.GetFileName(draft.PhotoPath) +
                            "。可在上方 AI 需求中提及「Blender」「照片」或「建模」，由多模态模型结合预览图生成并修正三维外观。";
                }
                catch (Exception ex)
                {
                    System.Windows.Forms.MessageBox.Show(this, ex.Message, "照片识别与匹配失败");
                }
            }
        }

        private string PromptThemedInput(string title, string prompt, string defaultValue)
        {
            using (var dlg = new Form
            {
                Text = title,
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false,
                ClientSize = new System.Drawing.Size(520, 175),
                BackColor = Theme.Surface,
                ForeColor = Theme.Ink,
                Font = Font
            })
            {
                var lbl = new Label
                {
                    Text = prompt,
                    Left = 16,
                    Top = 14,
                    Width = 488,
                    Height = 46,
                    ForeColor = Theme.Ink
                };
                var box = new TextBox
                {
                    Text = defaultValue ?? "",
                    Left = 16,
                    Top = 66,
                    Width = 488,
                    Height = 44,
                    Multiline = true,
                    BackColor = Theme.SurfaceAlt,
                    ForeColor = Theme.Ink,
                    BorderStyle = BorderStyle.FixedSingle
                };
                var ok = new System.Windows.Forms.Button
                {
                    Text = "确定",
                    DialogResult = DialogResult.OK,
                    Left = 330,
                    Top = 126,
                    Width = 82,
                    Height = 32,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Theme.Accent,
                    ForeColor = System.Drawing.Color.White
                };
                var cancel = new System.Windows.Forms.Button
                {
                    Text = "取消",
                    DialogResult = DialogResult.Cancel,
                    Left = 422,
                    Top = 126,
                    Width = 82,
                    Height = 32,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Theme.SurfaceAlt,
                    ForeColor = Theme.Ink
                };
                dlg.Controls.AddRange(new Control[] { lbl, box, ok, cancel });
                dlg.AcceptButton = ok;
                dlg.CancelButton = cancel;
                return dlg.ShowDialog(this) == DialogResult.OK ? box.Text : "";
            }
        }

        private async void RunEmDiagnosisFromCsv()
        {
            if (assembly == null || assembly.Instances == null || assembly.Instances.Count == 0)
            {
                System.Windows.Forms.MessageBox.Show(this, "请先构建或载入机电装配模型，再导入实测 CSV 进行故障诊断。", "机电故障诊断");
                return;
            }
            using (var dlg = new OpenFileDialog
            {
                Title = "导入机电实测数据 CSV（信号表或遥测 CSV）",
                Filter = "CSV 文件 (*.csv)|*.csv"
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                statusLabel.Text = "正在对 6 类机电故障假设运行真实 MuJoCo + 双向电路联合仿真比对…";
                try
                {
                    var snapshot = assembly.Copy();
                    var csvPath = dlg.FileName;
                    var pName = projectName;
                    var report = await Task.Run(() =>
                    {
                        var samples = ElectromechanicalDiagnosis.LoadMeasurementsCsv(csvPath);
                        return ElectromechanicalDiagnosis.Evaluate(snapshot, samples, pName, Path.GetFileName(csvPath));
                    });
                    var md = ElectromechanicalDiagnosis.FormatMarkdownReport(report, lastPhotoDraft, snapshot);
                    statusLabel.Text = "机电联合仿真诊断完成：最佳假设 = " + report.TopFaultId + "（点击弹窗可导出完整报告）";
                    var ans = System.Windows.Forms.MessageBox.Show(this,
                        report.Interpretation + "\n\n是否导出完整 Markdown 诊断报告？",
                        "机电联合仿真辅助故障诊断", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                    if (ans == DialogResult.Yes)
                    {
                        using (var save = new SaveFileDialog
                        {
                            Title = "保存机电辅助故障诊断报告",
                            Filter = "Markdown (*.md)|*.md",
                            FileName = "em_diagnosis_report.md"
                        })
                        {
                            if (save.ShowDialog(this) == DialogResult.OK)
                            {
                                File.WriteAllText(save.FileName, md, new UTF8Encoding(false));
                                statusLabel.Text = "已导出诊断报告：" + Path.GetFileName(save.FileName);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    statusLabel.Text = "机电故障诊断失败：" + ex.Message;
                    System.Windows.Forms.MessageBox.Show(this, ex.Message, "机电故障诊断失败");
                }
            }
        }

        private void ToggleRunPause()
        {
            if (!runMode || liveSession == null) return;
            simPaused = !simPaused;
            UpdateDriveLabels();
            if (!simPaused && !liveTimer.Enabled) liveTimer.Start();
            statusLabel.Text = simPaused ? "物理仿真已暂停 · 点击「继续」或「重置位姿」" : "物理仿真已继续运行";
        }

        private void RunAutoConstraints()
        {
            if (assembly == null || assembly.Instances == null || assembly.Instances.Count < 2)
            {
                statusLabel.Text = "至少需要 2 个相邻零件才能识别机械约束。";
                return;
            }
            PushUndo();
            var added = assembly.AutoGenerateConstraints();
            CommitAndRefresh(false);
            statusLabel.Text = added > 0
                ? "自动识别并建立 " + added + " 个机械约束（共 " + (assembly.Constraints == null ? 0 : assembly.Constraints.Count) + " 个）。"
                : "当前装配约束已完整（共 " + (assembly.Constraints == null ? 0 : assembly.Constraints.Count) + " 个）。";
        }

        private void RefreshAssemblyTree()
        {
            assemblyTree.BeginUpdate();
            try
            {
                assemblyTree.Nodes.Clear();
                var partsRoot = new TreeNode("零件 (" + (assembly.Instances == null ? 0 : assembly.Instances.Count) + ")");
                if (assembly.Instances != null)
                {
                    for (var i = 0; i < assembly.Instances.Count; i++)
                    {
                        var b = assembly.Instances[i];
                        var def = BlockCatalog.Get(b.Type);
                        var props = MechanicalPhysicsCalculator.ComputeProperties(b, assembly.GridMeters);
                        var desTag = string.IsNullOrWhiteSpace(b.Designator) ? "" : ("[" + b.Designator + "] ");
                        var title = "#" + (i + 1) + " " + desTag + (string.IsNullOrWhiteSpace(b.Label) ? def.Name : b.Label) +
                            " (" + props.MassKg.ToString("0.###", CultureInfo.InvariantCulture) + " kg)";
                        partsRoot.Nodes.Add(new TreeNode(title) { Tag = b });
                    }
                }
                var cstCount = assembly.Constraints == null ? 0 : assembly.Constraints.Count;
                var cstRoot = new TreeNode("机械约束 (" + cstCount + ")");
                if (assembly.Constraints != null)
                {
                    foreach (var c in assembly.Constraints)
                    {
                        cstRoot.Nodes.Add(new TreeNode("[" + c.Kind + "] " + (c.Name ?? c.Id.Substring(0, 8))) { Tag = c });
                    }
                }
                assemblyTree.Nodes.Add(partsRoot);
                assemblyTree.Nodes.Add(cstRoot);
                partsRoot.Expand();
                cstRoot.Expand();
            }
            finally
            {
                assemblyTree.EndUpdate();
            }
        }

        private void OnAssemblyTreeSelected()
        {
            var node = assemblyTree.SelectedNode;
            var b = node != null ? node.Tag as BlockInstance : null;
            if (b == null) return;
            selectedInspectorBlockId = b.Id;
            if (!selectingFromViewport)
            {
                selectedBlocks.Clear();
                selectedBlocks.Add(b.Id);
                DrawSelection();
            }
            var def = BlockCatalog.Get(b.Type);
            var props = MechanicalPhysicsCalculator.ComputeProperties(b, assembly.GridMeters);
            var inv = CultureInfo.InvariantCulture;
            propSelectedLabel.Text = "正在编辑：" + (string.IsNullOrWhiteSpace(b.Label) ? def.Name : b.Label) +
                " · 惯量 (" + props.Ixx.ToString("0.0E0", inv) + ", " + props.Iyy.ToString("0.0E0", inv) + ", " + props.Izz.ToString("0.0E0", inv) + ")";
            propSelectedLabel.ForeColor = Theme.Accent;
            propMassBox.Text = props.MassKg.ToString("0.####", inv);
            var key = BlockCircuitSync.ElectricalParameter(b.Type);
            parameterCaption.Text = key == "resistanceOhm" ? "电阻 (Ω)" : key == "capacitanceF" ? "电容 (F)" :
                key == "inductanceH" ? "电感 (H)" : key == "closed" ? "开关 (0 断开 / 1 闭合)" :
                key == "damping" ? "电机阻尼 (N·m·s/rad)" :
                key == "voltageV" ? "电源电压 (V)" : key == "valueSI" ? "电路参数 (" + Circuit.Unit(b.Type.Substring(10)) + ")" :
                "控制参数 / 负载转矩 (N·m)";
            propVoltBox.AccessibleName = propVoltBox.CueText = parameterCaption.Text;
            resistanceCaption.Visible = sourceResistance.Visible = key == "voltageV";
            if (b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase) || string.Equals(b.Type, "bench_source", StringComparison.OrdinalIgnoreCase))
            {
                var defV = b.Type.Equals("battery_3s", StringComparison.OrdinalIgnoreCase) ? 11.1 : (b.Type.Equals("battery_2s", StringComparison.OrdinalIgnoreCase) ? 7.4 : 5.0);
                propVoltBox.Text = MechanicalPhysicsCalculator.GetParam(b, "voltageV", defV).ToString("R", inv);
                var defR = b.Type == "battery_3s" ? 0.3 : b.Type == "battery_2s" ? 0.25 : 0;
                sourceResistance.Text = MechanicalPhysicsCalculator.GetParam(b, "internalResistanceOhm", defR).ToString("R", inv);
            }
            else if (key != null)
            {
                var fallback = key == "damping" ? MotorModel.DefaultDamping :
                    key == "capacitanceF" ? 1e-6 : key == "inductanceH" ? 1e-3 : key == "resistanceOhm" ? 1000 : 1;
                propVoltBox.Text = MechanicalPhysicsCalculator.GetParam(b, key, fallback).ToString("R", inv);
            }
            else if (string.Equals(b.Type, "ctrl_pwm", StringComparison.OrdinalIgnoreCase))
            {
                propVoltBox.Text = MechanicalPhysicsCalculator.GetParam(b, "dutyCycle", 0.5).ToString("0.###", inv);
            }
            else if (string.Equals(b.Type, "ctrl_pid", StringComparison.OrdinalIgnoreCase))
            {
                propVoltBox.Text = MechanicalPhysicsCalculator.GetParam(b, "kp", 2.0).ToString("0.###", inv);
            }
            else if (string.Equals(b.Type, "fuse_breaker", StringComparison.OrdinalIgnoreCase))
            {
                propVoltBox.Text = MechanicalPhysicsCalculator.GetParam(b, "ratedCurrentAmps", 5.0).ToString("0.##", inv);
            }
            else if (string.Equals(b.Type, "stepper_motor", StringComparison.OrdinalIgnoreCase))
            {
                propVoltBox.Text = MechanicalPhysicsCalculator.GetParam(b, "stepAngleDeg", 1.8).ToString("0.##", inv);
            }
            else
            {
                propVoltBox.Text = MechanicalPhysicsCalculator.GetParam(b, "loadTorqueNm", 0.0).ToString("0.####", inv);
            }
            for (var i = 0; i < propMaterialPicker.Items.Count; i++)
            {
                var s = propMaterialPicker.Items[i] as string;
                if (s != null && s.StartsWith(props.MaterialId + " ", StringComparison.OrdinalIgnoreCase))
                {
                    propMaterialPicker.SelectedIndex = i;
                    break;
                }
            }
            UpdateSelectedBlockVisualStatus(b);
        }

        private void ApplySelectedBlockProperties()
        {
            if (string.IsNullOrEmpty(selectedInspectorBlockId))
            {
                statusLabel.Text = "请先在零件树中选中一个零件。";
                return;
            }
            var b = assembly.Instances.FirstOrDefault(x => string.Equals(x.Id, selectedInspectorBlockId, StringComparison.OrdinalIgnoreCase));
            if (b == null) return;
            var inv = CultureInfo.InvariantCulture;
            PushUndo();
            try
            {
                double massVal;
                if (double.TryParse((propMassBox.Text ?? "").Trim(), NumberStyles.Float, inv, out massVal) && massVal > 0)
                    assembly.SetBlockParam(b.Id, "massKg", massVal);
                double auxVal;
                var key = BlockCircuitSync.ElectricalParameter(b.Type);
                if (key != null)
                {
                    if (!double.TryParse(propVoltBox.Text, NumberStyles.Float, inv, out auxVal) || !Circuit.Finite(auxVal) ||
                        (key == "closed" && auxVal != 0 && auxVal != 1) ||
                        ((key == "resistanceOhm" || key == "capacitanceF" || key == "inductanceH") && auxVal <= 0))
                        throw new InvalidDataException(parameterCaption.Text + " 数值无效。");
                    if (key == "voltageV")
                    {
                        double ohms;
                        var min = b.Type == "bench_source" ? 0 : 0.01;
                        if (!double.TryParse(sourceResistance.Text, NumberStyles.Float, inv, out ohms) || !Circuit.Finite(ohms) || ohms < min)
                            throw new InvalidDataException("电源内阻须为有限数，最小值为 " + min + " Ω。");
                        assembly.SetBlockParam(b.Id, "internalResistanceOhm", ohms);
                    }
                    assembly.SetBlockParam(b.Id, key, auxVal);
                }
                else if (double.TryParse((propVoltBox.Text ?? "").Trim(), NumberStyles.Float, inv, out auxVal) && auxVal >= 0)
                {
                    if (string.Equals(b.Type, "ctrl_pwm", StringComparison.OrdinalIgnoreCase))
                        assembly.SetBlockParam(b.Id, "dutyCycle", Math.Max(0.0, Math.Min(1.0, auxVal)));
                    else if (string.Equals(b.Type, "ctrl_pid", StringComparison.OrdinalIgnoreCase))
                        assembly.SetBlockParam(b.Id, "kp", auxVal);
                    else if (string.Equals(b.Type, "fuse_breaker", StringComparison.OrdinalIgnoreCase))
                        assembly.SetBlockParam(b.Id, "ratedCurrentAmps", Math.Max(0.1, auxVal));
                    else if (string.Equals(b.Type, "stepper_motor", StringComparison.OrdinalIgnoreCase))
                        assembly.SetBlockParam(b.Id, "stepAngleDeg", Math.Max(0.05, Math.Min(90.0, auxVal)));
                    else
                        assembly.SetBlockParam(b.Id, "loadTorqueNm", auxVal);
                }
                if (string.Equals(b.Type, "ctrl_script", StringComparison.OrdinalIgnoreCase))
                {
                    var editedScript = PromptThemedInput(
                        "编辑控制脚本 / 状态机表达式 (" + (b.Label ?? b.Id) + ")",
                        "可用变量：in1, in2, in3, t, state, s0..s3, prev, p0..p2；输出：out, out2。示例：state = in1 > 2.5 ? 1 : state; out = state > 0 ? 0 : 5; out2 = state > 0 ? 5 : 0",
                        string.IsNullOrWhiteSpace(b.Script) ? "out = clamp(in1, 0, 5)" : b.Script);
                    if (!string.IsNullOrWhiteSpace(editedScript))
                    {
                        string scriptErr;
                        if (!ControlScriptEngine.Validate(editedScript, out scriptErr))
                            throw new InvalidDataException("脚本语法校验失败：" + scriptErr);
                        b.Script = editedScript.Trim();
                    }
                }
                var matText = propMaterialPicker.SelectedItem as string;
                if (!string.IsNullOrWhiteSpace(matText))
                {
                    var matId = matText.Split(' ')[0];
                    assembly.SetBlockMaterial(b.Id, matId);
                }
                CommitAndRefresh(false);
                statusLabel.Text = "已更新零件参数（下次运行 MuJoCo 物理仿真将立即按新参数求解）。";
            }
            catch (Exception ex)
            {
                assembly = undoStack.Pop().Model;
                UpdateUndoButtons();
                statusLabel.Text = "参数应用失败：" + ex.Message;
            }
        }

        private void ShowTemplateMenu(Control anchor)
        {
            var menu = Theme.Menu();
            var headerItem = new ToolStripMenuItem("以下模板将替换当前装配与关联电路（支持 Ctrl+Z 撤销）") { Enabled = false };
            menu.Items.Add(headerItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("模块化电动小车（阶段一验收：独立电机+轴+轴承+轮+旋转副）", null, delegate { LoadTemplateAssembly(BlockAssembly.DemoModularCar(), "模块化电动小车（独立电机/轴/轴承/轮与显式旋转副）", null, true); });
            menu.Items.Add("双驱差速小车（65mm 集成轮 + 万向轮）", null, delegate { LoadTemplateAssembly(BlockAssembly.DemoCar(), "双驱差速小车（10 块积木，5 根导线）", null, true); });
            menu.Items.Add("PID 测距定距闭环小车（3D 测距 + PID + H 桥 + 挡墙）", null, delegate { LoadTemplateAssembly(BlockAssembly.DemoPidClosedLoopCar(), "PID 测距定距闭环小车（无需手操油门，自动控距）", null, true); });
            menu.Items.Add("四驱越野越障小车（4×90mm 轮 + TB6612 + IMU）", null, delegate { LoadTemplateAssembly(BlockAssembly.Demo4wdOffroad(), "四驱越野小车（含 TB6612 驱动板与 IMU，已自动接线）", null, true); });
            menu.Items.Add("电动丝杆升降台（60mm 推杆 + 平台）", null, delegate { LoadTemplateAssembly(BlockAssembly.DemoLiftPlatform(), "电动丝杆升降台（含 60mm 推杆，已自动接线）", null, true); });
            menu.Items.Add("桌面双舵机机械臂（2×MG996R + 控制板）", null, delegate { LoadTemplateAssembly(BlockAssembly.DemoServoArm(), "桌面双舵机机械臂（含控制板与双舵机，已自动接线）", null, true); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("工程基准 1：差速驱动爬坡试验台（12° 坡 + 500g 载荷）", null, delegate { LoadBenchmarkProject(EngineeringBenchmarks.CreateBenchClimber()); });
            menu.Items.Add("工程基准 2：电动丝杆升降台（500g 举升 + 限位）", null, delegate { LoadBenchmarkProject(EngineeringBenchmarks.CreateBenchLift()); });
            menu.Items.Add("工程基准 3：双舵机机械臂（两级可控关节 + 底座稳态）", null, delegate { LoadBenchmarkProject(EngineeringBenchmarks.CreateBenchArm()); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("空白 3D 场地（从零拼装）", null, delegate { LoadBlankAssembly(); });
            menu.Show(anchor, new System.Drawing.Point(0, anchor.Height));
        }

        private void LoadTemplateAssembly(BlockAssembly next, string desc, PhotoIntakeDraft photo = null, bool confirmReplace = false)
        {
            if (confirmReplace && assembly != null && assembly.Instances != null && assembly.Instances.Count > 0)
            {
                var answer = System.Windows.Forms.MessageBox.Show(this,
                    "载入预制机构「" + desc + "」将替换当前的 3D 装配与关联的 2D 电路。\n\n" +
                    "• 替换后支持按 Ctrl+Z 撤销恢复原装配与原电路\n" +
                    "• 不会自动覆盖磁盘上已保存的工程文件\n\n是否继续替换？",
                    "替换当前装配确认",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;
            }
            if (runMode) ToggleRunMode();
            PushUndo();
            var prevEnv = assembly != null ? assembly.Environment : null;
            DriveController.Inherit(assembly, next);
            lastPhotoDraft = photo;
            assembly = next;
            if (prevEnv != null) assembly.Environment = prevEnv;
            placeMode = false;
            deleteMode = false;
            ClearGhost();
            UpdateModeButtonText();
            ClearElectricalResults();
            ClearPropertySelectionUi();
            lastRecordedFrames = 0;
            SyncArenaPickerFromEnvironment();
            CommitAndRefresh(true);
            statusLabel.Text = "已载入" + desc + "（支持 Ctrl+Z 撤销）· 可按 W 调整接线、点「同步原理图」或按 F5 运行物理";
            NotifyStateChanged();
        }

        private void RunAutoWire()
        {
            if (assembly == null || assembly.Instances == null || assembly.Instances.Count == 0)
            {
                statusLabel.Text = "当前没有积木 · 请先放置电池包与电机/开关等电气件";
                return;
            }
            PushUndo();
            string msg;
            var added = assembly.AutoWire(out msg);
            if (added == 0)
            {
                undoStack.Pop();
                UpdateUndoButtons();
            }
            else
            {
                electricalSynced = false;
                CommitAndRefresh(false);
            }
            statusLabel.Text = msg;
            NotifyStateChanged();
        }

        private void ConnectSelectedInspectorPins()
        {
            if (wireFromPicker.SelectedIndex < 0 || wireToPicker.SelectedIndex < 0 ||
                wireFromPicker.SelectedIndex >= inspectorPins.Count || wireToPicker.SelectedIndex >= inspectorPins.Count)
            {
                statusLabel.Text = "请先在右侧「接线管理器」选择起点端子和终点端子。";
                return;
            }
            var from = inspectorPins[wireFromPicker.SelectedIndex];
            var to = inspectorPins[wireToPicker.SelectedIndex];
            try
            {
                PushUndo();
                assembly.Wire(from.Block.Id, from.Terminal, to.Block.Id, to.Terminal);
                electricalSynced = false;
                CommitAndRefresh(false);
                statusLabel.Text = "已连接导线：" + FormatPinLabel(from.Block, from.Terminal) + " ──▶ " + FormatPinLabel(to.Block, to.Terminal);
                NotifyStateChanged();
            }
            catch (Exception ex)
            {
                undoStack.Pop();
                UpdateUndoButtons();
                statusLabel.Text = "接线未成功：" + ex.Message;
            }
        }

        private void RemoveSelectedInspectorWire()
        {
            var idx = wireListBox.SelectedIndex;
            if (idx < 0 || idx >= inspectorWires.Count)
            {
                statusLabel.Text = "请先在导线列表中选中一条导线再删除。";
                return;
            }
            var target = inspectorWires[idx];
            PushUndo();
            assembly.Unwire(target.Id);
            electricalSynced = false;
            CommitAndRefresh(false);
            statusLabel.Text = "已删除选中三维导线。";
            NotifyStateChanged();
        }

        private void ClearAllWires()
        {
            if (assembly == null || assembly.Wires == null || assembly.Wires.Count == 0) return;
            PushUndo();
            assembly.Wires.Clear();
            wireCurrents.Clear();
            electricalSynced = false;
            CommitAndRefresh(false);
            statusLabel.Text = "已清空全部三维导线 · 可点击「智能接线」一键重连。";
            NotifyStateChanged();
        }

        private string FormatPinLabel(BlockInstance block, string terminal)
        {
            if (block == null) return "? [" + terminal + "]";
            var idx = assembly.Instances != null ? assembly.Instances.IndexOf(block) + 1 : 0;
            var def = BlockCatalog.Get(block.Type);
            var shortName = def.Name.Length > 10 ? def.Name.Substring(0, 10) : def.Name;
            return "#" + idx + " " + shortName + " [" + terminal + "]";
        }

        private void RefreshWiringInspector()
        {
            var prevFrom = wireFromPicker.SelectedItem as string;
            var prevTo = wireToPicker.SelectedItem as string;
            inspectorPins.Clear();
            inspectorWires.Clear();
            wireFromPicker.Items.Clear();
            wireToPicker.Items.Clear();
            wireListBox.Items.Clear();

            if (assembly != null && assembly.Instances != null)
            {
                foreach (var b in assembly.Instances)
                {
                    var def = BlockCatalog.Get(b.Type);
                    if (def.Terminals == null || def.Terminals.Length == 0) continue;
                    foreach (var t in def.Terminals)
                    {
                        var tag = new TerminalPinTag { Block = b, Terminal = t, Position = ComputeTerminalWorldPoint(b, t) };
                        inspectorPins.Add(tag);
                        var label = FormatPinLabel(b, t);
                        wireFromPicker.Items.Add(label);
                        wireToPicker.Items.Add(label);
                    }
                }
            }

            if (wireFromPicker.Items.Count > 0)
            {
                var fi = prevFrom != null ? wireFromPicker.Items.IndexOf(prevFrom) : 0;
                wireFromPicker.SelectedIndex = fi >= 0 ? fi : 0;
            }
            if (wireToPicker.Items.Count > 0)
            {
                var ti = prevTo != null ? wireToPicker.Items.IndexOf(prevTo) : Math.Min(1, wireToPicker.Items.Count - 1);
                wireToPicker.SelectedIndex = ti >= 0 ? ti : Math.Min(1, wireToPicker.Items.Count - 1);
            }

            if (assembly != null && assembly.Wires != null)
            {
                foreach (var w in assembly.Wires)
                {
                    var fb = assembly.Instances.FirstOrDefault(b => b.Id == w.FromBlockId);
                    var tb = assembly.Instances.FirstOrDefault(b => b.Id == w.ToBlockId);
                    if (fb == null || tb == null) continue;
                    inspectorWires.Add(w);
                    double amps;
                    var currentNote = wireCurrents != null && wireCurrents.TryGetValue(w.Id, out amps)
                        ? " (≈" + amps.ToString("G5", CultureInfo.InvariantCulture) + " A)"
                        : "";
                    wireListBox.Items.Add(FormatPinLabel(fb, w.FromTerminal) + " ──▶ " + FormatPinLabel(tb, w.ToTerminal) + currentNote);
                }
            }
        }

        private void DesignRobot()
        {
            if (runMode) return;
            var robot = RobotDesigner.Design(this, assembly.Copy(), ConfiguredProvider, ModelDescription());
            if (robot == null) return;
            DiscardAiDraft();
            LoadTemplateAssembly(robot, "机器人草稿");
            host.Focus();
            viewport.Focus();
        }

        private string ModelDescription()
        {
            var endpoint = aiEndpointBox.Text.Trim();
            Uri uri;
            return aiProviderPicker.Text + " / " + aiModelBox.Text.Trim() +
                (Uri.TryCreate(endpoint, UriKind.Absolute, out uri) ? " (" + uri.Host + ")" : " (默认端点)");
        }

        private IModelProvider ConfiguredProvider()
        {
            return ModelProviderFactory.Create(aiProviderPicker.Text, aiEndpointBox.Text.Trim(),
                aiModelBox.Text.Trim(), aiKeyBox.Text, 2048);
        }

        private void EditController()
        {
            if (runMode) return;
            var draft = assembly.Copy();
            if (!RobotDesigner.EditKeys(this, draft) || Json.ToString(assembly) == Json.ToString(draft)) return;
            draft.Validate();
            PushUndo(true);
            assembly = draft;
            if (assembly.MomentaryDrive) throttleSlider.Value = steerSlider.Value = 0;
            CommitAndRefresh(false, true);
            statusLabel.Text = "控制器已更新 · " + string.Join(" / ", DriveController.Read(assembly)) + " · Ctrl+S 随工程保存";
            host.Focus();
            viewport.Focus();
        }

        private void UpdateDriveLabels()
        {
            driveKeys = DriveController.Read(assembly);
            throttleCaption.Text = "油门 (" + driveKeys[0] + "/" + driveKeys[1] + ")";
            steerCaption.Text = "转向 (" + driveKeys[2] + "/" + driveKeys[3] + ")";
            powerSwitch.Text = "主电源 (" + driveKeys[5] + ")";
            pauseRunBtn.Text = (simPaused ? "继续" : "暂停") + " (" + driveKeys[6] + ")";
            resetDrive.Text = "重置 (" + driveKeys[7] + ")";
        }

        private void EditArena()
        {
            if (runMode) return;
            var draft = assembly.Copy();
            var result = ArenaEditor.Edit(this, draft, throttleSlider.Value, steerSlider.Value, powerSwitch.Checked);
            if (result == DialogResult.Cancel) return;
            if (Json.ToString(draft.Environment) != Json.ToString(assembly.Environment ?? BlockEnvironment.Default()))
            {
                CommitTerrain(draft.Environment);
            }
            statusLabel.Text = "场地已应用 · F5 试跑 · Esc 返回改装";
            if (result == DialogResult.Yes) ToggleRunMode();
            else viewport.Focus();
        }

        private void CommitTerrain(BlockEnvironment terrain)
        {
            terrain.Validate();
            PushUndo(true);
            assembly.Environment = terrain;
            SyncArenaPickerFromEnvironment();
            CommitAndRefresh(false, true);
        }

        private void OnArenaPresetSelected()
        {
            if (suppressArenaEvent) return;
            var idx = arenaPicker.SelectedIndex;
            if (idx < 0 || idx >= ArenaPresetItems.Length) return;
            ApplyArenaPreset(ArenaPresetItems[idx][0]);
        }

        private void SyncArenaPickerFromEnvironment()
        {
            suppressArenaEvent = true;
            try
            {
                var preset = assembly.Environment != null && !string.IsNullOrWhiteSpace(assembly.Environment.Preset)
                    ? assembly.Environment.Preset
                    : BlockEnvironment.PresetFlat;
                var found = -1;
                for (var i = 0; i < ArenaPresetItems.Length; i++)
                {
                    if (string.Equals(ArenaPresetItems[i][0], preset, StringComparison.OrdinalIgnoreCase))
                    {
                        found = i;
                        break;
                    }
                }
                arenaPicker.SelectedIndex = found;
                if (found < 0)
                {
                    if (arenaPicker.Items.Count == ArenaPresetItems.Length) arenaPicker.Items.Add("场地：自由造场");
                    arenaPicker.SelectedIndex = ArenaPresetItems.Length;
                }
                else if (arenaPicker.Items.Count > ArenaPresetItems.Length) arenaPicker.Items.RemoveAt(ArenaPresetItems.Length);
            }
            finally { suppressArenaEvent = false; }
        }

        private static string GetArenaDisplayName(string preset)
        {
            for (var i = 0; i < ArenaPresetItems.Length; i++)
                if (string.Equals(ArenaPresetItems[i][0], preset, StringComparison.OrdinalIgnoreCase))
                    return ArenaPresetItems[i][1];
            return "自定义场地";
        }

        private void AddQuickObstacle(string kind)
        {
            if (runMode) return;
            if (assembly.Environment != null && assembly.Environment.Obstacles != null && assembly.Environment.Obstacles.Count >= 256)
            { statusLabel.Text = "场地最多支持 256 个障碍物"; return; }
            var terrain = assembly.Copy().Environment ?? BlockEnvironment.Default();
            if (terrain.Obstacles == null) terrain.Obstacles = new List<TerrainObstacle>();
            var count = terrain.Obstacles.Count;
            var nextX = 0.16 + count * 0.09;
            terrain.Preset = "custom";
            terrain.Obstacles.Add(new TerrainObstacle
            {
                Id = "obs_" + Guid.NewGuid().ToString("N"),
                Kind = kind,
                X = nextX,
                Y = 0.04,
                LengthX = kind == "ramp" ? 0.04 : (kind == "step" ? 0.06 : 0.02),
                WidthY = 0.60,
                HeightZ = kind == "step" ? 0.006 : 0.005,
                Rgba = kind == "step" ? "0.52 0.56 0.62 1" : "0.86 0.62 0.16 1"
            });
            CommitTerrain(terrain);
            statusLabel.Text = "已在 X=" + nextX.ToString("0.00", CultureInfo.InvariantCulture) + " m 添加障碍 · 点击「自由造场」调整位置和尺寸";
        }

        private void ClearObstacles()
        {
            if (runMode || assembly.Environment == null || assembly.Environment.Obstacles == null || assembly.Environment.Obstacles.Count == 0) return;
            var terrain = assembly.Copy().Environment;
            terrain.Obstacles.Clear();
            terrain.Preset = "custom";
            CommitTerrain(terrain);
            statusLabel.Text = "已清除全部地形障碍物";
        }

        private void BuildPalette()
        {
            palette.SuspendLayout();
            try
            {
                palette.Controls.Clear();
                paletteButtons.Clear();

                var cats = new[] { "全部", "结构件", "驱动与关节", "电气与控制" };
                foreach (var cat in cats)
                {
                    var c = cat;
                    var btn = Workspace.Button(c, null, delegate { activeCategory = c; BuildPalette(); }, activeCategory == c);
                    btn.Margin = new Padding(2, 2, 4, 4);
                    palette.Controls.Add(btn);
                }

                var quickIdx = 1;
                foreach (var def in BlockCatalog.All)
                {
                    if (activeCategory != "全部" && def.Category != activeCategory) continue;
                    var d = def;
                    var massLabel = d.MassKg >= 0.1
                        ? d.MassKg.ToString("0.00", CultureInfo.InvariantCulture) + "kg"
                        : (d.MassKg * 1000).ToString("0", CultureInfo.InvariantCulture) + "g";
                    var prefix = quickIdx <= 9 ? (quickIdx + ". ") : "";
                    quickIdx++;
                    var label = prefix + d.Name + " [" + d.SizeX + "×" + d.SizeY + "×" + d.SizeZ + " · " + massLabel + "]";
                    var btn = Workspace.Button(label, null, delegate { SelectBlockType(d.Type); },
                        placeMode && string.Equals(selectedType, d.Type, StringComparison.OrdinalIgnoreCase));
                    btn.Margin = new Padding(2, 2, 4, 4);
                    paletteButtons[d.Type] = btn;
                    palette.Controls.Add(btn);
                }
            }
            finally { palette.ResumeLayout(true); }
            if (paletteScrollHost != null) paletteScrollHost.SyncScrollMetrics();
            UpdatePartInfo();
        }

        private void SelectBlockType(string type)
        {
            if (transformDraft != null) return;
            selectedBlocks.Clear();
            DrawSelection();
            if (placeMode && string.Equals(selectedType, type, StringComparison.OrdinalIgnoreCase))
            {
                ExitToSelectMode();
                return;
            }
            selectedType = type;
            snapOffsetNudge = 0;
            deleteMode = false;
            placeMode = true;
            if (wireMode) ToggleWireMode();
            UpdateModeButtonText();
            BuildPalette();
            UpdatePartInfo();
            RefreshHoverPreviewAtCurrentMouse();
            statusLabel.Text = "放置 " + BlockCatalog.Get(type).Name + (freeGrid.Checked ? " · 空地或积木表面" : " · 贴面") + " · Q/E 微调 · Esc 放下";
        }

        private void ExitToSelectMode()
        {
            placeMode = false;
            deleteMode = false;
            ClearGhost();
            UpdateModeButtonText();
            BuildPalette();
            statusLabel.Text = "选择/浏览模式 · 左键点选零件查看属性，点击底部零件栏开始放置";
        }

        private void CycleEditMode()
        {
            if (wireMode) ToggleWireMode();
            if (!placeMode && !deleteMode)
            {
                placeMode = true;
                deleteMode = false;
                UpdateModeButtonText();
                RefreshHoverPreviewAtCurrentMouse();
                statusLabel.Text = "放置模式：" + BlockCatalog.Get(selectedType).Name + " · 悬停在已有积木面上左键放置（Esc 或右键空白处放下）";
            }
            else if (placeMode)
            {
                ToggleDeleteMode();
            }
            else
            {
                ExitToSelectMode();
            }
        }

        private void UpdateModeButtonText()
        {
            if (modeBtn == null) return;
            modeBtn.Text = deleteMode ? "模式: 删除" : (placeMode ? "模式: 放置 (Esc放下)" : "模式: 选择");
        }

        private void SelectBlockInInspector(BlockInstance target)
        {
            if (target == null) return;
            selectedInspectorBlockId = target.Id;
            if (assemblyTree.Nodes.Count > 0)
            {
                foreach (TreeNode n in assemblyTree.Nodes[0].Nodes)
                {
                    var b = n.Tag as BlockInstance;
                    if (b != null && string.Equals(b.Id, target.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        assemblyTree.SelectedNode = n;
                        return;
                    }
                }
            }
            OnAssemblyTreeSelected();
        }

        private void UpdatePartInfo()
        {
            BlockDefinition d;
            if (!BlockCatalog.TryGet(selectedType, out d)) { partInfoLabel.Text = ""; return; }
            var sz = BlockOrientation.RotatedSize(currentOrient, d.SizeX, d.SizeY, d.SizeZ);
            var terms = d.Terminals == null || d.Terminals.Length == 0 ? "无" : string.Join(", ", d.Terminals);
            partInfoLabel.Text =
                "当前零件：" + d.Name + "\n" +
                "分类：" + d.Category + " · 质量：" + (d.MassKg * 1000).ToString("0.#", CultureInfo.InvariantCulture) + " g\n" +
                "占用格数：" + sz[0] + "×" + sz[1] + "×" + sz[2] + " · 朝向 #" + currentOrient +
                (snapOffsetNudge != 0 ? " · 偏移 " + (snapOffsetNudge > 0 ? "+" : "") + snapOffsetNudge : "") + "\n" +
                "电气端子：" + terms;
        }

        private static string ComputeBlocksFingerprint(string name, string benchKey, BlockAssembly blocks)
        {
            var sb = new StringBuilder(256);
            sb.Append(name ?? "").Append('|').Append(benchKey ?? "").Append('|');
            if (blocks == null) return sb.Append("null").ToString();
            sb.Append(blocks.GridMeters.ToString("R", CultureInfo.InvariantCulture)).Append('|');
            if (blocks.Environment != null)
            {
                sb.Append(blocks.Environment.Preset ?? "").Append(',')
                  .Append(blocks.Environment.SlopeDegrees.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                  .Append(blocks.Environment.GroundFriction.ToString("R", CultureInfo.InvariantCulture)).Append(',');
                if (blocks.Environment.Obstacles != null)
                    foreach (var o in blocks.Environment.Obstacles)
                        sb.Append(o.Id).Append(':').Append(o.Kind).Append(':').Append(o.X).Append(',').Append(o.Y).Append(',').Append(o.HeightZ).Append(';');
            }
            sb.Append('|');
            if (blocks.Instances != null)
                foreach (var b in blocks.Instances)
                {
                    sb.Append(b.Id).Append(':').Append(b.Type).Append(':')
                      .Append(b.X).Append(',').Append(b.Y).Append(',').Append(b.Z).Append(',').Append(b.Orient)
                      .Append(',').Append(b.MaterialId ?? "").Append(',').Append(b.Label ?? "")
                      .Append(',').Append(b.Designator ?? "")
                      .Append(',').Append(b.VisualMesh != null ? (b.VisualMesh.Indices != null ? b.VisualMesh.Indices.Length : 1) : 0).Append(';');
                    if (b.Params != null)
                        foreach (var kv in b.Params.OrderBy(p => p.Key, StringComparer.Ordinal))
                            sb.Append(kv.Key).Append('=').Append(kv.Value.ToString("R", CultureInfo.InvariantCulture)).Append(',');
                }
            sb.Append('|');
            if (blocks.Wires != null)
                foreach (var w in blocks.Wires)
                    sb.Append(w.Id).Append(':').Append(w.FromBlockId).Append('.').Append(w.FromTerminal)
                      .Append('>').Append(w.ToBlockId).Append('.').Append(w.ToTerminal).Append(';');
            sb.Append('|');
            if (blocks.Constraints != null)
                foreach (var c in blocks.Constraints)
                    sb.Append(c.Id).Append(':').Append(c.Kind).Append(':').Append(c.ParentBlockId)
                      .Append('>').Append(c.ChildBlockId).Append(':').Append(c.Enabled).Append(';');
            return sb.ToString();
        }

        public void Render(Project project)
        {
            var sameProject = linkedProject != null && project != null && linkedProject.Id == project.Id;
            linkedProject = project;
            var nextName = project == null || string.IsNullOrWhiteSpace(project.Name) ? "electroforge_machine" : project.Name;
            var nextBenchKey = EngineeringBenchmarks.ResolveBenchmarkKey(project);
            var incoming = project != null && project.Blocks != null ? project.Blocks : null;
            var fp = ComputeBlocksFingerprint(nextName, nextBenchKey, incoming ?? BlockAssembly.Create());
            if (sameProject && hasRenderedOnce && !runMode && transformDraft == null && string.Equals(fp, lastRenderedFingerprint, StringComparison.Ordinal))
            {
                return;
            }
            if (transformDraft != null) FinishTransform(false);
            selectedBlocks.Clear();
            if (runMode) ToggleRunMode();
            if (!sameProject) ResetProjectContext();
            projectName = nextName;
            benchmarkKey = nextBenchKey;
            benchmarkRuleVersion = !string.IsNullOrEmpty(benchmarkKey) ? EngineeringBenchmarks.ResolveRuleVersion(project) : 0;
            // A stage refresh can re-render the same assembly. Keep its photo only while block IDs overlap.
            if (lastPhotoDraft != null && (project == null || project.Blocks == null ||
                !project.Blocks.Instances.Select(b => b.Id).Intersect(assembly.Instances.Select(b => b.Id)).Any()))
                lastPhotoDraft = null;
            assembly = incoming != null ? incoming.Copy() : BlockAssembly.Create();
            ClearElectricalResults();
            ClearPropertySelectionUi();
            SyncArenaPickerFromEnvironment();
            undoStack.Clear();
            redoStack.Clear();
            UpdateUndoButtons();
            RefreshRunComparisonPanel();
            RebuildScene(true);
            if (!sameProject)
            {
                statusLabel.Text = assembly.Instances.Count == 0
                    ? "空白 3D 场地已就绪 · 选择左侧零件放置，或从「预制机构」载入示例"
                    : "已载入工程「" + projectName + "」· 积木 " + assembly.Instances.Count + " 块";
                NotifyStateChanged();
            }
        }

        private void ResetProjectContext()
        {
            lastRecordedFrames = 0;
            currentRunMetrics = null;
            previousRunMetrics = null;
            selectedInspectorBlockId = null;
            wireMode = false;
            wireStartBlockId = null;
            pendingAiBaseFingerprint = null;
            lastInspectionReport = null;
            lastInspectionIssues.Clear();
            if (inspectionListBox != null) inspectionListBox.Items.Clear();
            if (inspectionSummaryLabel != null)
                inspectionSummaryLabel.Text = "点击「装配体检」检查连接、供电与稳定性";
            if (telemetryChart != null) telemetryChart.Bind(null, -1);
            if (locatePowerIssueBtn != null) locatePowerIssueBtn.Visible = false;
            ResetDriveInputs();
        }

        private void ClearPropertySelectionUi()
        {
            selectedInspectorBlockId = null;
            propSelectedLabel.Text = "正在编辑：未选中零件（点击 3D 零件或装配树后编辑）";
            propSelectedLabel.ForeColor = Theme.Muted;
            propMassBox.Text = "";
            propVoltBox.Text = "";
            sourceResistance.Text = "";
            resistanceCaption.Visible = sourceResistance.Visible = false;
            UpdateSelectedBlockVisualStatus(null);
        }

        private void PushUndo(bool preserveCircuit = false)
        {
            undoStack.Push(new EditSnapshot { Model = assembly.Copy(), CircuitState = linkedProject, Photo = lastPhotoDraft, PreserveCircuit = preserveCircuit });
            redoStack.Clear();
            UpdateUndoButtons();
        }

        private void Undo() { RestoreEdit(undoStack, redoStack); }
        private void Redo() { RestoreEdit(redoStack, undoStack); }

        private void RestoreEdit(Stack<EditSnapshot> source, Stack<EditSnapshot> destination)
        {
            if (runMode || source.Count == 0) return;
            var edit = source.Pop();
            destination.Push(new EditSnapshot { Model = assembly.Copy(), CircuitState = linkedProject, Photo = lastPhotoDraft, PreserveCircuit = edit.PreserveCircuit });
            assembly = edit.Model;
            lastPhotoDraft = edit.Photo;
            SyncArenaPickerFromEnvironment();
            UpdateUndoButtons();
            if (!CommitAndRefresh(false, edit.PreserveCircuit, edit.CircuitState, true))
            {
                source.Push(edit);
                lastPhotoDraft = destination.Pop().Photo;
                UpdateUndoButtons();
                return;
            }
            statusLabel.Text = (source == undoStack ? "已撤销" : "已重做") + (edit.PreserveCircuit ? "沙盒设置" : "装配编辑");
        }

        private void UpdateUndoButtons()
        {
            undoBtn.Enabled = undoStack.Count > 0;
            redoBtn.Enabled = redoStack.Count > 0;
        }

        private void LoadDemoCar()
        {
            PushUndo();
            var prevEnv = assembly != null ? assembly.Environment : null;
            lastPhotoDraft = null;
            assembly = BlockAssembly.DemoCar();
            if (prevEnv != null) assembly.Environment = prevEnv;
            SyncArenaPickerFromEnvironment();
            CommitAndRefresh(true);
            statusLabel.Text = "已载入稳定四轮示例小车（10 块积木，前后防倾万向轮，5 根导线）· 左/右键拖拽旋转，点击「运行物理」直接试跑";
        }

        private void ClearAssembly()
        {
            if (assembly.Instances.Count == 0) return;
            PushUndo();
            var prevEnv = assembly.Environment;
            lastPhotoDraft = null;
            assembly = BlockAssembly.Create();
            assembly.Environment = prevEnv;
            CommitAndRefresh(true);
            statusLabel.Text = "已清空积木装配 · 直接点击地面网格放置第一块积木";
        }

        private void RotateYaw()
        {
            if (SelectionShortcut(Keys.R)) return;
            currentOrient = BlockOrientation.RotateYaw(currentOrient);
            UpdatePartInfo();
            RefreshHoverPreviewAtCurrentMouse();
        }

        private void RotatePitch()
        {
            if (SelectionShortcut(Keys.F)) return;
            currentOrient = BlockOrientation.RotatePitch(currentOrient);
            UpdatePartInfo();
            RefreshHoverPreviewAtCurrentMouse();
        }

        private void ToggleMirror()
        {
            mirrorY = !mirrorY;
            mirrorBtn.Text = mirrorY ? "镜像: 开 (M)" : "镜像: 关 (M)";
            RefreshHoverPreviewAtCurrentMouse();
        }

        private void ToggleDeleteMode()
        {
            deleteMode = !deleteMode;
            if (deleteMode)
            {
                placeMode = false;
                if (wireMode) ToggleWireMode();
                ClearGhost();
                statusLabel.Text = "删除模式：左键点击任意积木即可移除（按 Esc 或右键空白处退出）";
            }
            else
            {
                statusLabel.Text = "选择/浏览模式 · 点击底部零件栏可重新进入放置模式";
            }
            UpdateModeButtonText();
        }

        private void ToggleWireMode()
        {
            wireMode = !wireMode;
            ClearWirePreview();
            if (wireMode)
            {
                deleteMode = false;
                modeBtn.Text = "模式: 放置";
                ClearGhost();
                wireBtn.Text = "接线: 开 (W)";
                RebuildScene(false);
                statusLabel.Text = "三维直连模式：直接依次点击两个彩色端子球即可完成连线（红=正极/输入，青=负极/地，金=信号/输出，Esc 退出）";
            }
            else
            {
                wireBtn.Text = "接线 (W)";
                RebuildScene(false);
                statusLabel.Text = "已退出接线模式 · 左键贴面放置积木";
            }
            NotifyStateChanged();
        }

        // ==================== Sync, Export & Live MuJoCo Run ====================

        private void SyncAndSolveElectrical()
        {
            if (assembly.Instances.Count == 0) { statusLabel.Text = "装配为空，请先放置电气元件。"; return; }
            if (!syncBtn.Enabled) { statusLabel.Text = "正在校核当前电路，请稍候。"; return; }
            ClearElectricalResults();
            syncBtn.Enabled = false;
            NotifyStateChanged();
            statusLabel.Text = "正在用当前原理图进行 ngspice 直流工作点校核…";
            try
            {
                var snapshot = assembly.Copy();
                var schematic = SyncSchematicRequested == null ? null : SyncSchematicRequested(snapshot);
                AcceptCircuitState(schematic);
                schematicSynced = schematic != null;
                var version = circuitRevision;
                Task.Run(() => BlockCircuitSync.SolveElectrical(snapshot, new SpiceSolver(SpiceSolver.Find()), schematic))
                    .ContinueWith(task =>
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        try { BeginInvoke(new Action(() => FinishElectricalSolve(task, version))); }
                        catch (InvalidOperationException) { if (!IsDisposed && IsHandleCreated) throw; }
                    });
            }
            catch (Exception ex)
            {
                syncBtn.Enabled = true;
                statusLabel.Text = "同步求解失败：" + ex.Message;
                NotifyStateChanged();
            }
        }

        private void FinishElectricalSolve(Task<BlockElectricalReport> task, int version)
        {
            try
            {
                if (version != circuitRevision) return;
                var report = task.GetAwaiter().GetResult();
                if (report.Solved)
                {
                    wireCurrents = report.WireCurrentsAmps ?? new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    RebuildScene(false);
                    electricalSynced = true;
                    schematicSynced = true;
                    lastElectricalError = null;
                    var maxI = wireCurrents.Count == 0 ? 0 : wireCurrents.Values.Max();
                    statusLabel.Text = "ngspice 直流校核完成：" + report.PartCount + " 元件 / " + report.NetCount +
                        " 网络 · 供电 " + report.SuppliedWatts.ToString("G6", CultureInfo.InvariantCulture) +
                        " W · 最大导线电流估计 " + maxI.ToString("G5", CultureInfo.InvariantCulture) + " A";
                }
                else
                {
                    electricalSynced = false;
                    schematicSynced = true;
                    string focusBlockId;
                    var msg3d = BlockCircuitSync.FormatErrorFor3D(assembly, linkedProject, report.Error, out focusBlockId);
                    lastElectricalError = msg3d;
                    if (!string.IsNullOrEmpty(focusBlockId))
                    {
                        selectedBlocks.Clear();
                        selectedBlocks.Add(focusBlockId);
                        DrawSelection();
                    }
                    statusLabel.Text = "✓ 原理图已同步 · ⚠ 电气校核未通过：" + msg3d;
                }
            }
            catch (Exception ex) { statusLabel.Text = "同步求解失败：" + ex.Message; }
            finally { syncBtn.Enabled = true; NotifyStateChanged(); }
        }

        private void ExportBom()
        {
            if (assembly.Instances.Count == 0)
            {
                System.Windows.Forms.MessageBox.Show(this, "当前没有积木可导出 BOM。", "导出 BOM");
                return;
            }
            using (var dlg = new SaveFileDialog
            {
                Title = "导出 Forge3D 物料清单 (BOM)",
                Filter = "Markdown (*.md)|*.md",
                FileName = "forge3d_bom.md"
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(dlg.FileName, BlockCircuitSync.BuildBomMarkdown(assembly, projectName), new UTF8Encoding(true));
                statusLabel.Text = "已导出 BOM：" + Path.GetFileName(dlg.FileName);
            }
        }

        private void ExportTelemetryCsv()
        {
            if (liveSession == null || liveSession.RecordedFrames == null || liveSession.RecordedFrames.Count == 0)
            {
                System.Windows.Forms.MessageBox.Show(this, "当前尚无运行录制帧可导出，请先运行一段物理仿真。", "导出遥测 CSV");
                return;
            }
            var wasRunning = liveTimer.Enabled;
            liveTimer.Stop();
            try
            {
                using (var dlg = new SaveFileDialog
                {
                    Title = "导出 Forge3D 实时遥测曲线 (UTF-8 CSV)",
                    Filter = "CSV 遥测数据 (*.csv)|*.csv",
                    FileName = "forge3d_telemetry.csv"
                })
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    SimTelemetryCsv.Export(dlg.FileName, liveSession.RecordedFrames);
                    statusLabel.Text = "已导出 " + liveSession.RecordedFrames.Count + " 帧遥测数据至 " + Path.GetFileName(dlg.FileName);
                }
            }
            finally
            {
                if (wasRunning && runMode) liveTimer.Start();
            }
        }

        private void ToggleRunMode()
        {
            if (transformDraft != null) { statusLabel.Text = "请按 Enter 确认变换，或 Esc 取消预览后试跑。"; return; }
            if (runMode)
            {
                liveTimer.Stop();
                ResetDriveInputs();
                if (liveSession != null && liveSession.RecordedFrames != null)
                {
                    lastRecordedFrames = liveSession.RecordedFrames.Count;
                    RecordRunComparison(liveSession.RecordedFrames);
                }
                runMode = false;
                replayMode = false;
                SetBuildToolsEnabled(true);
                if (liveSession != null) { liveSession.Dispose(); liveSession = null; }
                runControlBar.Visible = false;
                telemetryChart.Visible = false;
                paletteScrollHost.Visible = true;
                mujocoBtn.Text = "试跑 (F5)";
                RebuildScene(true);
                host.Focus();
                viewport.Focus();
                statusLabel.Text = "已返回构建 · 空格试跑 · 从下方选积木继续搭建";
                NotifyStateChanged();
                return;
            }

            if (assembly.Instances.Count == 0)
            {
                System.Windows.Forms.MessageBox.Show(this, "请先搭建积木或载入示例小车。", "MuJoCo 实时运行");
                return;
            }
            try
            {
                var plan = assembly.CompilePlan(projectName);
                liveSession = MuJoCoRuntime.CreateSession(plan);
                BuildLiveScene(plan);
                runMode = true;
                replayMode = false;
                if (assembly.MomentaryDrive) throttleSlider.Value = steerSlider.Value = 0;
                SetBuildToolsEnabled(false);
                simPaused = false;
                UpdateDriveLabels();
                paletteScrollHost.Visible = false;
                telemetryChart.Bind(liveSession.RecordedFrames, -1);
                telemetryChart.Visible = true;
                runControlBar.Visible = true;
                mujocoBtn.Text = "返回 (Esc)";
                mujocoBtn.Width = mujocoBtn.PreferredSize.Width;
                FocusCameraOnAssembly(true);
                camDistance = Math.Max(0.72, camDistance);
                ApplyCameraTransform();
                liveSession.SetControls(throttleSlider.Value / 100.0, steerSlider.Value / 100.0, powerSwitch.Checked);
                ApplyLiveFrame(liveSession.CaptureFrame());
                liveTimer.Start();
                host.Focus();
                viewport.Focus();
                var initTopo = plan.GetOrUpdateTopology(assembly, powerSwitch.Checked);
                var firstIssue = (initTopo.Issues ?? new List<PowerTopologyIssue>())
                    .FirstOrDefault(i => string.Equals(i.Severity, "error", StringComparison.OrdinalIgnoreCase))
                    ?? (initTopo.Issues != null ? initTopo.Issues.FirstOrDefault() : null);
                statusLabel.Text = firstIssue != null
                    ? (initTopo.HasBlockingConflict ? "供电冲突已停止驱动：" : "供电提示：") + firstIssue.Message + " · 可点「返回定位异常」"
                    : "MuJoCo " + liveSession.VersionString + " 实时运行中 · " + driveKeys[4] + " 归零 · Esc 返回";
                NotifyStateChanged();
            }
            catch (Exception ex)
            {
                if (liveSession != null) { liveSession.Dispose(); liveSession = null; }
                liveTimer.Stop();
                runMode = false;
                SetBuildToolsEnabled(true);
                paletteScrollHost.Visible = true;
                runControlBar.Visible = telemetryChart.Visible = false;
                mujocoBtn.Text = "试跑 (F5)";
                RebuildScene(true);
                System.Windows.Forms.MessageBox.Show(this, ex.Message, "MuJoCo 实时运行失败");
            }
        }

        private void SetBuildToolsEnabled(bool enabled)
        {
            var hasIssues = CurrentPowerIssues().Count > 0;
            foreach (Control tool in topBar.Controls)
            {
                if (tool == mujocoBtn) continue;
                if (tool == locatePowerIssueBtn) tool.Visible = !enabled && hasIssues;
                else if (tool == buildLocateIssueBtn) tool.Visible = enabled && hasIssues;
                else tool.Visible = driveTools.Contains(tool) ? !enabled : enabled;
            }
            foreach (var tool in transformTools) tool.Visible = false;
            sideScrollHost.Visible = enabled;
            if (enabled) UpdateUndoButtons();
        }

        private List<PowerTopologyIssue> CurrentPowerIssues()
        {
            if (assembly == null || assembly.Instances == null || assembly.Instances.Count == 0)
                return new List<PowerTopologyIssue>();
            try
            {
                var topo = BlockPowerTopology.Analyze(assembly, !runMode || powerSwitch.Checked);
                return topo.Issues ?? new List<PowerTopologyIssue>();
            }
            catch { return new List<PowerTopologyIssue>(); }
        }

        private void LocatePowerIssueAndReturnToBuild()
        {
            var topo = BlockPowerTopology.Analyze(assembly, !runMode || powerSwitch.Checked);
            var issues = topo.Issues ?? new List<PowerTopologyIssue>();
            var primary = issues.FirstOrDefault(i => string.Equals(i.Severity, "error", StringComparison.OrdinalIgnoreCase))
                ?? issues.FirstOrDefault();
            if (runMode) ToggleRunMode();
            highlightedIssueTerminals.Clear();
            selectedBlocks.Clear();
            if (primary == null)
            {
                RebuildScene(false);
                statusLabel.Text = "当前供电拓扑正常，未发现接线异常。";
                return;
            }
            if (primary.Terminals != null)
            {
                highlightedIssueTerminals.AddRange(primary.Terminals);
                foreach (var tr in primary.Terminals)
                {
                    if (!string.IsNullOrEmpty(tr.BlockId))
                        selectedBlocks.Add(tr.BlockId);
                }
            }
            var firstTarget = assembly.Instances.FirstOrDefault(b => selectedBlocks.Contains(b.Id));
            if (firstTarget != null)
            {
                selectingFromViewport = true;
                try { SelectBlockInInspector(firstTarget); }
                finally { selectingFromViewport = false; }
                camTarget = BlockCenter(firstTarget);
                camDistance = Math.Max(0.24, Math.Min(camDistance, 0.45));
                ApplyCameraTransform();
            }
            RebuildScene(false);
            statusLabel.Text = "已定位异常：" + primary.Message;
        }

        private void BuildLiveScene(CompiledMachinePlan plan)
        {
            viewport.Children.Clear();
            visualToBlock.Clear();
            visualToPin.Clear();
            activePins.Clear();
            bodyQuats.Clear();
            bodyTranslates.Clear();
            liveLocalCenters.Clear();
            liveBodyTransforms.Clear();
            ghostVisual = null;
            snapFaceVisual = null;
            rubberWireVisual = null;
            hoverPinHighlight = null;
            lastHoveredPin = null;
            lastGhostActive = false;

            viewport.Children.Add(new DefaultLights());
            RenderTerrainEnvironment(true);

            var powerState = powerSwitch.Checked ? 1.0 : 0.0;
            foreach (var bodySpec in plan.Bodies)
            {
                var group = new ModelVisual3D();
                var qRot = new QuaternionRotation3D(new Quaternion(0, 0, 0, 1));
                var trans = new TranslateTransform3D(0, 0, 0);
                var xform = new Transform3DGroup();
                xform.Children.Add(new RotateTransform3D(qRot));
                xform.Children.Add(trans);
                group.Transform = xform;

                foreach (var b in bodySpec.Blocks)
                {
                    if (bodySpec.IsCenteredLocal)
                        group.Children.Add(CreateCompositeBlockVisual(b, 0, 0, 0, powerState, true, 1.0, null));
                    else
                    {
                        var c = BlockCenter(b);
                        group.Children.Add(CreateCompositeBlockVisual(b, c.X - bodySpec.LocalOriginX, c.Y - bodySpec.LocalOriginY, c.Z - bodySpec.LocalOriginZ, powerState, false, 1.0, null));
                    }
                }

                bodyQuats.Add(qRot);
                bodyTranslates.Add(trans);
                liveBodyTransforms.Add(xform);
                var centers = bodySpec.Blocks.Select(BlockCenter).ToList();
                liveLocalCenters.Add(bodySpec.IsCenteredLocal || centers.Count == 0 ? new Point3D() :
                    new Point3D(centers.Average(p => p.X) - bodySpec.LocalOriginX, centers.Average(p => p.Y) - bodySpec.LocalOriginY, centers.Average(p => p.Z) - bodySpec.LocalOriginZ));
                viewport.Children.Add(group);
            }
        }

        private void OnLiveTick()
        {
            if (!runMode || liveSession == null) { liveTimer.Stop(); return; }
            if (heldDriveKeys.Count > 0 && (!ContainsFocus || Form.ActiveForm != FindForm())) ReleaseDriveKeys();
            if (simPaused) return;
            try
            {
                if (replayMode)
                {
                    if (replayIndex >= liveSession.RecordedFrames.Count)
                    {
                        replayMode = false;
                        liveTimer.Stop();
                        telemetryChart.Bind(liveSession.RecordedFrames, liveSession.RecordedFrames.Count - 1);
                        statusLabel.Text = "录制回放完成（共 " + liveSession.RecordedFrames.Count + " 帧）· 可点击「导出 CSV…」保存数据";
                        return;
                    }
                    var rFrame = liveSession.RecordedFrames[replayIndex];
                    ApplyLiveFrame(rFrame);
                    FollowChassisCamera(rFrame);
                    telemetryChart.Bind(liveSession.RecordedFrames, replayIndex);
                    replayIndex++;
                    return;
                }

                var frame = liveSession.StepCoupled(assembly, throttleSlider.Value / 100.0, steerSlider.Value / 100.0, powerSwitch.Checked, 8, true);
                ApplyLiveFrame(frame);
                FollowChassisCamera(frame);
                telemetryChart.Bind(liveSession.RecordedFrames, -1);
                var p0 = frame.Poses.Length > 0 ? frame.Poses[0] : new BodyPose();
                var inv = CultureInfo.InvariantCulture;
                var warnSuffix = (!string.IsNullOrEmpty(frame.PowerWarning) && (frame.HasPowerConflict || frame.TotalCurrentAmps < 1e-6))
                    ? " · ⚠ " + frame.PowerWarning
                    : (" · " + driveKeys[4] + " 归零");
                if (locatePowerIssueBtn != null)
                    locatePowerIssueBtn.Visible = !string.IsNullOrEmpty(frame.PowerWarning);
                var hasMotorActuator = assembly != null && assembly.Instances != null &&
                    assembly.Instances.Any(b => b != null && BlockCatalog.Get(b.Type).Actuated);
                var powerSummary = hasMotorActuator
                    ? (" · Vbus=" + frame.BusVolts.ToString("0.00", inv) + "V · I=" + frame.TotalCurrentAmps.ToString("0.00", inv) + "A")
                    : " · 执行器=0（机电耦合不适用）";
                statusLabel.Text = "MuJoCo " + liveSession.VersionString +
                    " · t=" + frame.TimeSeconds.ToString("0.00", inv) +
                    "s · X=" + p0.X.ToString("0.00", inv) +
                    "m · v=" + frame.SpeedMps.ToString("0.00", inv) +
                    "m/s" + powerSummary +
                    " · 俯仰 " + frame.PitchDeg.ToString("+0.0;-0.0;0.0", inv) +
                    "° · 接触 " + frame.ContactCount + warnSuffix;
            }
            catch (Exception ex)
            {
                liveTimer.Stop();
                statusLabel.Text = "物理步进异常：" + ex.Message;
            }
        }

        private void FollowChassisCamera(SimFrame frame)
        {
            ApplyObservationCameraMode(frame);
        }

        private Point3D LiveCenter()
        {
            var total = new Vector3D();
            for (int i = 0; i < liveLocalCenters.Count; i++)
                total += (Vector3D)liveBodyTransforms[i].Transform(liveLocalCenters[i]);
            return (Point3D)(total / Math.Max(1, liveLocalCenters.Count));
        }

        private void ApplyLiveFrame(SimFrame frame)
        {
            if (frame == null || frame.Poses == null) return;
            // The physical ground is infinite. Shift only the visual tile by whole grid periods.
            var count = Math.Min(frame.Poses.Length, bodyQuats.Count);
            for (var i = 0; i < count; i++)
            {
                var p = frame.Poses[i];
                bodyQuats[i].Quaternion = new Quaternion(p.Qx, p.Qy, p.Qz, p.Qw);
                bodyTranslates[i].OffsetX = p.X;
                bodyTranslates[i].OffsetY = p.Y;
                bodyTranslates[i].OffsetZ = p.Z;
            }
            var center = LiveCenter();
            floorOffset.OffsetX = Math.Round(center.X);
            floorOffset.OffsetY = Math.Round(center.Y);
            var slopeDeg = assembly != null && assembly.Environment != null ? assembly.Environment.SlopeDegrees : 0.0;
            floorOffset.OffsetZ = Math.Abs(slopeDeg) > 1e-4 ? floorOffset.OffsetX * Math.Tan(slopeDeg * Math.PI / 180.0) : 0.0;
        }

        private void ResetRunPose()
        {
            if (liveSession == null) return;
            ResetDriveInputs();
            simPaused = false;
            UpdateDriveLabels();
            replayMode = false;
            liveSession.Reset();
            camTarget = new Point3D(0.05, 0.04, 0.03);
            ApplyCameraTransform();
            telemetryChart.Bind(liveSession.RecordedFrames, -1);
            ApplyLiveFrame(liveSession.CaptureFrame());
            if (!liveTimer.Enabled) liveTimer.Start();
        }

        private void StartReplay()
        {
            if (liveSession == null || liveSession.RecordedFrames.Count == 0) return;
            replayMode = true;
            simPaused = false;
            UpdateDriveLabels();
            replayIndex = 0;
            if (!liveTimer.Enabled) liveTimer.Start();
        }

        private async void CrossCheckWithNgspice()
        {
            try
            {
                var snap = assembly.Copy();
                var report = await Task.Run(() => MuJoCoSession.VerifyWithNgspice(snap, new SpiceSolver(SpiceSolver.Find())));
                var inv = CultureInfo.InvariantCulture;
                string msg;
                if (report.HasPowerConflict)
                {
                    msg = "检测到供电冲突或未支持的拓扑，已拒绝求解：\n" + report.Error;
                }
                else if (string.Equals(report.Applicability, "no_motor_load", StringComparison.OrdinalIgnoreCase))
                {
                    msg = "机电联合校核：不适用（当前工程包含 0 个电机执行器支路，无可比对的驱动支路）\n\n" +
                          "• 机械耦合：不适用\n" +
                          "• 机电支路偏差：不适用（未参与计算）\n\n" +
                          "说明：此项校核仅比对闭合的电机驱动支路。\n" +
                          "若需查看纯电路的真实电压、电流与功率，请点击「同步 2D 并电气校核」或在 2D 原理图按 F5 求解。";
                }
                else if (string.Equals(report.Applicability, "open_or_unpowered", StringComparison.OrdinalIgnoreCase))
                {
                    var branchText = "";
                    if (report.BranchComparisons != null && report.BranchComparisons.Count > 0)
                    {
                        var lines = report.BranchComparisons.Select(c =>
                            "• " + c.BlockLabel + " [" + c.Status + "]: 耦合 0.000 A vs ngspice 0.000 A");
                        branchText = "\n\n电机支路状态：\n" + string.Join("\n", lines);
                    }
                    msg = "机电联合校核：当前无闭合通电的电机驱动支路（可能断线或电源开关未合闸）\n" +
                          "实时耦合电流：0.000 A · ngspice 稳态电流：0.000 A\n" +
                          "带载支路偏差：不适用（请先闭合供电回路后再比对带载电流）" + branchText;
                }
                else if (report.NgspiceSolved)
                {
                    var branchText = "";
                    if (report.BranchComparisons != null && report.BranchComparisons.Count > 0)
                    {
                        var lines = report.BranchComparisons.Select(c =>
                            "• " + c.BlockLabel + " [" + c.Status + ", 极性 " + (c.Polarity >= 0 ? "+" : "") + c.Polarity +
                            "]: 耦合 " + c.RealtimeCurrentAmps.ToString("0.000", inv) + " A vs ngspice " +
                            c.NgspiceCurrentAmps.ToString("0.000", inv) + " A");
                        branchText = "\n\n按支路堵转对照（ω=0 rad/s）：\n" + string.Join("\n", lines);
                    }
                    msg = "实时耦合电流：" + report.RealtimeCurrentAmps.ToString("0.000", inv) + " A（母线 " + report.RealtimeBusVolts.ToString("0.00", inv) + " V）\n" +
                          "ngspice 稳态电流：" + report.NgspiceBatteryCurrentAmps.ToString("0.000", inv) + " A（供电 " + report.NgspiceSuppliedWatts.ToString("0.00", inv) + " W）\n" +
                          "最大支路偏差：" + (report.MaxBranchRelativeDiff * 100.0).ToString("0.00", inv) + "%" +
                          branchText + "\n\n" + report.ModelScopeNote;
                }
                else
                {
                    msg = "ngspice 校核失败：" + report.Error;
                }
                System.Windows.Forms.MessageBox.Show(this, msg, "ngspice 机电耦合校核");
            }
            catch (Exception ex) { System.Windows.Forms.MessageBox.Show(this, ex.Message, "ngspice 校核异常"); }
        }

        // ==================== AI Co-Pilot ====================

        private byte[] CaptureViewportPng()
        {
            var w = Math.Max(320, (int)Math.Round(viewport.ActualWidth));
            var h = Math.Max(240, (int)Math.Round(viewport.ActualHeight));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(viewport);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var ms = new MemoryStream()) { enc.Save(ms); return ms.ToArray(); }
        }

        internal void LoadDemoAssembly(BlockAssembly next, string desc, double yawDeg = -62.0, double pitchDeg = 18.0, double dist = 0.78)
        {
            LoadTemplateAssembly(next, desc);
            camYawDeg = yawDeg;
            camPitchDeg = pitchDeg;
            camDistance = dist;
            ApplyCameraTransform();
            var fe = host != null ? host.Child as System.Windows.FrameworkElement : null;
            if (fe != null) fe.UpdateLayout();
        }

        internal void StartDemoRun(int throttlePct, int steerPct)
        {
            if (!runMode) ToggleRunMode();
            liveTimer.Stop();
            if (throttleSlider != null) throttleSlider.Value = Math.Max(throttleSlider.Minimum, Math.Min(throttleSlider.Maximum, throttlePct));
            if (steerSlider != null) steerSlider.Value = Math.Max(steerSlider.Minimum, Math.Min(steerSlider.Maximum, steerPct));
            if (powerSwitch != null) powerSwitch.Checked = true;
            var fe = host != null ? host.Child as System.Windows.FrameworkElement : null;
            if (fe != null) fe.UpdateLayout();
        }

        internal void StepDemoTicks(int ticks)
        {
            for (var i = 0; i < ticks; i++) OnLiveTick();
            var fe = host != null ? host.Child as System.Windows.FrameworkElement : null;
            if (fe != null) fe.UpdateLayout();
        }

        internal void StopDemoRun()
        {
            if (runMode) ToggleRunMode();
            liveTimer.Stop();
        }

        internal void CompositeViewportInto(System.Drawing.Bitmap formBitmap, Control formRoot)
        {
            var rootVisual = host != null ? host.Child as System.Windows.FrameworkElement : null;
            if (host == null || !host.Visible || rootVisual == null) return;
            var w = Math.Max(1, (int)Math.Round(rootVisual.ActualWidth));
            var h = Math.Max(1, (int)Math.Round(rootVisual.ActualHeight));
            if (w <= 1 || h <= 1) return;
            rootVisual.UpdateLayout();
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(rootVisual);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var ms = new MemoryStream())
            {
                enc.Save(ms);
                ms.Position = 0;
                using (var vpBmp = new System.Drawing.Bitmap(ms))
                using (var g = System.Drawing.Graphics.FromImage(formBitmap))
                {
                    var screenPt = host.PointToScreen(System.Drawing.Point.Empty);
                    var formPt = formRoot.PointToClient(screenPt);
                    // Account for non-client border offset if DrawToBitmap captures full window
                    var winOrigin = formRoot.Location;
                    var clientScreen = formRoot.PointToScreen(System.Drawing.Point.Empty);
                    var offsetX = clientScreen.X - winOrigin.X;
                    var offsetY = clientScreen.Y - winOrigin.Y;
                    g.DrawImage(vpBmp, formPt.X + offsetX, formPt.Y + offsetY, host.Width, host.Height);
                }
            }
        }

        private async void RunAiVisualReview()
        {
            if (assembly.Instances.Count == 0) { aiLogLabel.Text = "请先搭建积木再执行看图自查。"; return; }
            aiRunBtn.Enabled = false;
            aiLogLabel.Text = "正在截取三维视口并发送给 AI 多模态审查…";
            try
            {
                var png = CaptureViewportPng();
                var providerName = (aiProviderPicker.SelectedItem as string) ?? "openai";
                var provider = ModelProviderFactory.Create(providerName, aiEndpointBox.Text, aiModelBox.Text.Trim(), aiKeyBox.Text, 1024);
                var snap = assembly.Copy();
                var res = await Task.Run(() => BlockAgent.VisualSelfReview(snap, png, provider, new SpiceSolver(SpiceSolver.Find())));
                aiLogLabel.Text = "[" + res.Provider + " 看图自查]\n" + res.Review;
            }
            catch (Exception ex) { aiLogLabel.Text = "看图自查失败：" + ex.Message; }
            finally { aiRunBtn.Enabled = true; }
        }

        private async void RunRequirementOptimization()
        {
            if (assembly.Instances.Count == 0) { aiLogLabel.Text = "请先搭建积木或载入示例小车。"; return; }
            aiRunBtn.Enabled = false;
            aiLogLabel.Text = "正在运行真实 MuJoCo 4.1.0 + ngspice 需求驱动自动迭代优化…";
            try
            {
                var snap = assembly.Copy();
                var req = MachineRequirement.DefaultClimb();
                if (snap.Environment != null && snap.Environment.SlopeDegrees > 0.5)
                    req.TargetSlopeDegrees = snap.Environment.SlopeDegrees;
                var rep = await Task.Run(() => BlockAgent.OptimizeForRequirement(snap, req, new SpiceSolver(SpiceSolver.Find())));
                pendingAiDraft = rep.BestDraft;
                ShowAiDraftGhost(pendingAiDraft);
                aiApplyBtn.Enabled = aiDiscardBtn.Enabled = pendingAiDraft != null;
                aiLogLabel.Text = rep.Summary + "\n已评估 " + rep.Candidates.Count + " 组候选，点击「应用草稿」采纳最优方案。";
            }
            catch (Exception ex) { aiLogLabel.Text = "自动优化失败：" + ex.Message; }
            finally { aiRunBtn.Enabled = true; }
        }

        private async void RunAiBuild()
        {
            aiRunBtn.Enabled = false;
            aiApplyBtn.Enabled = aiDiscardBtn.Enabled = false;
            aiLogLabel.Text = "正在调用 AI 副驾生成积木草稿…";
            try
            {
                var providerName = (aiProviderPicker.SelectedItem as string) ?? "openai";
                var provider = ModelProviderFactory.Create(providerName, aiEndpointBox.Text, aiModelBox.Text.Trim(), aiKeyBox.Text, 2048);
                var snapshot = assembly.Copy();
                var goal = aiGoalBox.Text.Trim();
                string photo = null;
                if (lastPhotoDraft != null && !string.IsNullOrWhiteSpace(lastPhotoDraft.PhotoPath) &&
                    File.Exists(lastPhotoDraft.PhotoPath) &&
                    (goal.IndexOf("Blender", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     goal.IndexOf("照片", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     goal.IndexOf("建模", StringComparison.OrdinalIgnoreCase) >= 0) &&
                    BlenderPlugin.Find() != null && System.Windows.Forms.MessageBox.Show(this, "将上次确认的照片发送给当前模型进行 Blender 建模和预览修正？\n" +
                        lastPhotoDraft.PhotoPath, "照片建模", MessageBoxButtons.YesNo) == DialogResult.Yes)
                {
                    using (var image = System.Drawing.Image.FromFile(lastPhotoDraft.PhotoPath))
                    using (var png = new MemoryStream())
                    {
                        image.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                        photo = Convert.ToBase64String(png.ToArray());
                    }
                }
                var run = await Task.Run(() => BlockAgent.Run(snapshot, goal, provider, 16, null, CancellationToken.None, photo));
                pendingAiDraft = run.Draft;
                ShowAiDraftGhost(pendingAiDraft);
                aiApplyBtn.Enabled = aiDiscardBtn.Enabled = pendingAiDraft != null;
                aiLogLabel.Text = "[" + run.Provider + "] " + run.Answer + "\n草稿：" +
                    run.Summary.BlockCount + " 块积木，" + run.Summary.TotalMassKg.ToString("0.000", CultureInfo.InvariantCulture) +
                    " kg，执行 " + run.Steps.Count + " 次工具调用。请点击「应用草稿」确认。";
            }
            catch (Exception ex)
            {
                aiLogLabel.Text = "AI 生成失败：" + ex.Message;
            }
            finally { aiRunBtn.Enabled = true; }
        }

        private void ShowAiDraftGhost(BlockAssembly draft)
        {
            if (aiDraftGhostVisual != null) { viewport.Children.Remove(aiDraftGhostVisual); aiDraftGhostVisual = null; }
            if (draft == null) return;
            pendingAiBaseFingerprint = Json.ToString(assembly);
            aiDraftGhostVisual = new ModelVisual3D();
            foreach (var b in draft.Instances)
                aiDraftGhostVisual.Children.Add(CreateGhostBlockVisual(b, true));
            viewport.Children.Add(aiDraftGhostVisual);
        }

        private async void RunMultiCandidateComparison()
        {
            var prompt = aiGoalBox != null && !string.IsNullOrWhiteSpace(aiGoalBox.Text)
                ? aiGoalBox.Text.Trim()
                : "设计一台 10° 爬坡差速或四驱小车，位移 >= 0.15 m，最低母线 >= 8 V";
            var baseSnapshot = assembly.Copy();
            var baseFp = Json.ToString(assembly);
            statusLabel.Text = "正在生成并实算对比最多 3 个候选工程方案（MuJoCo + ngspice）…";
            try
            {
                var ngPath = SpiceSolver.Find();
                var solver = ngPath != null ? new SpiceSolver(ngPath) : null;
                var report = await Task.Run(() => EngineeringDesignAssistant.GenerateAndEvaluateCandidates(baseSnapshot, prompt, solver, 3));
                if (report.Status == "rejected_conflict" || report.Status == "unsupported")
                {
                    System.Windows.Forms.MessageBox.Show(this, report.Summary, "工程需求约束校验", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    statusLabel.Text = report.Summary;
                    return;
                }
                pendingDesignReport = report;
                pendingAiBaseFingerprint = baseFp;
                var winner = report.BestCandidateIndex >= 0 && report.BestCandidateIndex < report.Candidates.Count
                    ? report.Candidates[report.BestCandidateIndex]
                    : null;
                pendingAiDraft = winner != null ? winner.Draft : null;
                if (pendingAiDraft != null) ShowAiDraftGhost(pendingAiDraft);
                pendingAiBaseFingerprint = baseFp;
                aiApplyBtn.Enabled = aiDiscardBtn.Enabled = pendingAiDraft != null;
                aiLogLabel.Text = report.Summary;
                statusLabel.Text = report.Summary;
                ApplyAiDraft();
            }
            catch (Exception ex)
            {
                statusLabel.Text = "多候选方案实算失败：" + ex.Message;
            }
        }

        private void OpenPhotoAnnotator()
        {
            using (var dlg = new PhotoAnnotatorDialog(assembly, lastPhotoAnnotations))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    lastPhotoAnnotations = dlg.Document;
                    var rep = WiringReconciliationEngine.Reconcile(assembly, lastPhotoAnnotations);
                    statusLabel.Text = rep.Summary;
                }
            }
        }

        private void ApplyAiDraft()
        {
            if (pendingAiDraft == null && pendingDesignReport == null) return;
            if (!string.IsNullOrEmpty(pendingAiBaseFingerprint) &&
                !string.Equals(Json.ToString(assembly), pendingAiBaseFingerprint, StringComparison.Ordinal))
            {
                System.Windows.Forms.MessageBox.Show(
                    this,
                    "生成草稿期间当前工程已被修改，为防止覆盖你的手动编辑，已阻止直接应用。\n请重新生成草稿或先撤销当前改动。",
                    "原工程已变更（已阻止覆盖）",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            BlockAssembly chosen = null;
            AssemblyPhysicalDiff diff = null;
            using (var dlg = pendingDesignReport != null
                ? new DraftReviewDialog(assembly, pendingDesignReport)
                : new DraftReviewDialog(assembly, pendingAiDraft))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK || dlg.SelectedDraft == null) return;
                chosen = dlg.SelectedDraft;
                diff = dlg.SelectedDiff;
            }

            PushUndo();
            var prevEnv = assembly.Environment;
            assembly = chosen.Copy();
            if (assembly.Environment == null) assembly.Environment = prevEnv;
            pendingAiDraft = null;
            pendingDesignReport = null;
            pendingAiBaseFingerprint = null;
            aiDraftGhostVisual = null;
            aiApplyBtn.Enabled = aiDiscardBtn.Enabled = false;
            CommitAndRefresh(true);
            aiLogLabel.Text = diff != null && diff.VisualOnlyChange
                ? "已应用外观草稿（仅替换 VisualMesh，质量/碰撞/惯量与接线保持不变；Ctrl+Z 可撤销）。"
                : "已通过差异审阅并应用草稿（可用 Ctrl+Z 一键撤销）。";
        }

        private void ExportEngineeringPackageZip()
        {
            if (assembly.Instances.Count == 0)
            {
                System.Windows.Forms.MessageBox.Show(this, "当前没有可导出的 3D 装配。", "导出工程数据包");
                return;
            }
            var safeName = string.IsNullOrWhiteSpace(projectName) ? "electroforge_package" : projectName.Trim();
            foreach (var ch in Path.GetInvalidFileNameChars()) safeName = safeName.Replace(ch, '_');
            using (var dlg = new SaveFileDialog
            {
                Title = "导出自包含工程数据包 (.zip)",
                Filter = "工程数据包 (*.zip)|*.zip",
                FileName = safeName + "_package.zip"
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var pkgProj = Project.Create(string.IsNullOrWhiteSpace(projectName) ? "ElectroForge 工程" : projectName);
                    pkgProj.Blocks = assembly.Copy();
                    var frames = liveSession != null && liveSession.RecordedFrames != null && liveSession.RecordedFrames.Count > 0
                        ? liveSession.RecordedFrames
                        : null;
                    var manifest = EngineeringPackageExporter.ExportZip(pkgProj, dlg.FileName, frames);
                    statusLabel.Text = "已导出自包含工程数据包：" + Path.GetFileName(manifest.ZipPath) +
                        "（含 " + manifest.Entries.Count + " 个文件，支持离线复现与评审）";
                }
                catch (Exception ex)
                {
                    System.Windows.Forms.MessageBox.Show(this, "导出工程数据包失败：" + ex.Message, "导出工程数据包",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void DiscardAiDraft()
        {
            pendingAiDraft = null;
            pendingDesignReport = null;
            pendingAiBaseFingerprint = null;
            if (aiDraftGhostVisual != null) { viewport.Children.Remove(aiDraftGhostVisual); aiDraftGhostVisual = null; }
            aiApplyBtn.Enabled = aiDiscardBtn.Enabled = false;
            aiLogLabel.Text = "已放弃 AI 草稿。";
        }

        private void ExportMjcf()
        {
            if (assembly.Instances.Count == 0)
            {
                System.Windows.Forms.MessageBox.Show(this, "当前没有可导出的积木。", "导出 MJCF");
                return;
            }
            using (var dlg = new SaveFileDialog
            {
                Title = "导出 MuJoCo MJCF 场景",
                Filter = "MuJoCo XML (*.xml)|*.xml",
                FileName = "forge3d_machine.xml"
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var xml = assembly.ToMjcf(projectName);
                    File.WriteAllText(dlg.FileName, xml, new UTF8Encoding(false));
                    statusLabel.Text = "已导出 MuJoCo 场景：" + Path.GetFileName(dlg.FileName);
                }
                catch (Exception ex)
                {
                    System.Windows.Forms.MessageBox.Show(this, ex.Message, "导出 MJCF 失败");
                }
            }
        }

        // ==================== Scene Rendering ====================

        private void ClearElectricalResults()
        {
            circuitRevision++;
            electricalSynced = false;
            schematicSynced = false;
            lastElectricalError = null;
            wireCurrents.Clear();
        }

        private void AcceptCircuitState(Project next)
        {
            if (next == null || next.Blocks == null) return;
            linkedProject = next;
            benchmarkKey = EngineeringBenchmarks.ResolveBenchmarkKey(next);
            benchmarkRuleVersion = string.IsNullOrEmpty(benchmarkKey) ? 0 : EngineeringBenchmarks.ResolveRuleVersion(next);
            assembly.CircuitLinks = next.Blocks.CircuitLinks;
            var byId = next.Blocks.Instances.ToDictionary(b => b.Id);
            foreach (var block in assembly.Instances)
            {
                BlockInstance committed;
                if (byId.TryGetValue(block.Id, out committed)) block.Designator = committed.Designator;
            }
        }

        private bool CommitAndRefresh(bool focusCamera, bool preserveCircuit = false, Project restore = null,
            bool fromHistory = false)
        {
            lastRecordedFrames = 0;
            highlightedIssueTerminals.Clear();
            if (BlocksChanged != null)
            {
                Project next;
                try { next = BlocksChanged(assembly.Copy(), preserveCircuit, restore); }
                catch (InvalidDataException error)
                {
                    if (linkedProject == null || linkedProject.Blocks == null) throw;
                    assembly = linkedProject.Blocks.Copy();
                    AcceptCircuitState(linkedProject);
                    if (!fromHistory && undoStack.Count > 0) undoStack.Pop();
                    ClearElectricalResults();
                    SyncArenaPickerFromEnvironment();
                    UpdateUndoButtons();
                    RebuildScene(false);
                    BeginInvoke(new Action(() => statusLabel.Text = "同步失败，已恢复原装配 · " + error.Message));
                    return false;
                }
                AcceptCircuitState(next);
            }
            if (!preserveCircuit) ClearElectricalResults();
            RebuildScene(focusCamera);
            return true;
        }

        private void RebuildScene(bool focusCamera)
        {
            viewport.Children.Clear();
            visualToBlock.Clear();
            visualToPin.Clear();
            activePins.Clear();
            ghostVisual = null;
            snapFaceVisual = null;
            rubberWireVisual = null;
            hoverPinHighlight = null;
            lastHoveredPin = null;
            lastGhostActive = false;

            viewport.Children.Add(new DefaultLights());
            RenderTerrainEnvironment(false);

            var g = assembly.GridMeters > 0 ? assembly.GridMeters : BlockAssembly.DefaultGrid;
            var powerState = powerSwitch.Checked ? 1.0 : 0.0;

            // Render blocks using composite BlockVisualSpec descriptors
            foreach (var b in assembly.Instances)
            {
                var c = BlockCenter(b);
                var vis = CreateCompositeBlockVisual(b, c.X, c.Y, c.Z, powerState, false, 1.0, null);
                visualToBlock[vis] = b;
                viewport.Children.Add(vis);

                // Render 3D terminal pins: always visible as subtle port dots in Build Mode,
                // and enlarged clickable spheres + floating 3D labels in Wire Mode!
                var def = BlockCatalog.Get(b.Type);
                if (def.Terminals != null && def.Terminals.Length > 0)
                {
                    foreach (var term in def.Terminals)
                    {
                        var pinPos = ComputeTerminalWorldPoint(b, term);
                        var isStart = wireMode && wireStartBlockId == b.Id && string.Equals(wireStartTerminal, term, StringComparison.OrdinalIgnoreCase);
                        var isIssuePin = highlightedIssueTerminals.Any(t =>
                            string.Equals(t.BlockId, b.Id, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(t.Terminal, term, StringComparison.OrdinalIgnoreCase));
                        var pinColor = isStart ? ToWpfColor(Theme.Success) : (isIssuePin ? ToWpfColor(Theme.Danger) : TerminalPinColor(term));
                        var sphere = new SphereVisual3D
                        {
                            Center = pinPos,
                            Radius = isIssuePin ? 0.0085 : (wireMode ? (isStart ? 0.0076 : 0.0062) : 0.0036),
                            Fill = new SolidColorBrush(pinColor)
                        };
                        if (isIssuePin && !wireMode)
                        {
                            viewport.Children.Add(new BillboardTextVisual3D
                            {
                                Text = "⚠ " + term,
                                Position = new Point3D(pinPos.X, pinPos.Y, pinPos.Z + 0.013),
                                FontSize = 11,
                                FontWeight = FontWeights.Bold,
                                Foreground = new SolidColorBrush(ToWpfColor(Theme.Danger)),
                                Background = new SolidColorBrush(Color.FromArgb(210, 20, 14, 14)),
                                Padding = new Thickness(4, 1, 4, 1)
                            });
                        }
                        if (wireMode)
                        {
                            var tag = new TerminalPinTag { Block = b, Terminal = term, Position = pinPos };
                            visualToPin[sphere] = tag;
                            activePins.Add(tag);
                            viewport.Children.Add(new BillboardTextVisual3D
                            {
                                Text = term,
                                Position = new Point3D(pinPos.X, pinPos.Y, pinPos.Z + 0.011),
                                FontSize = 11,
                                FontWeight = FontWeights.Bold,
                                Foreground = new SolidColorBrush(pinColor),
                                Background = new SolidColorBrush(Color.FromArgb(190, 15, 20, 28)),
                                Padding = new Thickness(3, 1, 3, 1)
                            });
                        }
                        viewport.Children.Add(sphere);
                    }
                }
            }

            // Render 3D wires anchored to exact terminal pin coordinates
            if (assembly.Wires != null)
            {
                foreach (var w in assembly.Wires)
                {
                    var from = assembly.Instances.FirstOrDefault(b => b.Id == w.FromBlockId);
                    var to = assembly.Instances.FirstOrDefault(b => b.Id == w.ToBlockId);
                    if (from == null || to == null) continue;
                    var p1 = ComputeTerminalWorldPoint(from, w.FromTerminal);
                    var p2 = ComputeTerminalWorldPoint(to, w.ToTerminal);
                    var mid = new Point3D((p1.X + p2.X) * 0.5, (p1.Y + p2.Y) * 0.5, Math.Max(p1.Z, p2.Z) + g * 0.65);
                    double amps = 0;
                    var hasI = wireCurrents != null && wireCurrents.TryGetValue(w.Id, out amps);
                    var wireColor = hasI
                        ? (amps < 1e-4 ? Color.FromRgb(148, 163, 184)
                            : amps < 0.2 ? Color.FromRgb(56, 189, 248)
                            : amps < 1.0 ? Color.FromRgb(245, 158, 11)
                            : Color.FromRgb(239, 68, 68))
                        : (w.FromTerminal == "-" || w.ToTerminal == "-" || w.FromTerminal == "M-" || w.ToTerminal == "M-" ||
                           w.FromTerminal == "GND" || w.ToTerminal == "GND"
                            ? (Theme.IsLight ? Color.FromRgb(55, 65, 81) : Color.FromRgb(148, 163, 184))
                            : Color.FromRgb(239, 68, 68));
                    viewport.Children.Add(new LinesVisual3D
                    {
                        Color = wireColor,
                        Thickness = hasI && amps >= 0.2 ? 3.5 : 2.6,
                        Points = new Point3DCollection { p1, mid, mid, p2 }
                    });
                }
            }

            if (showComCheck.Checked && assembly.Instances.Count > 0)
            {
                RenderStabilityOverlay();
            }
            if (showConstraintsCheck.Checked && assembly.Constraints != null && assembly.Constraints.Count > 0)
            {
                RenderConstraintVisuals();
            }

            UpdateSummary();
            RefreshAssemblyTree();
            RefreshWiringInspector();
            RefreshJointEditorList();
            RefreshPreSimInspection();
            DrawSelection();
            if (focusCamera)
            {
                FocusCameraOnAssembly(true);
            }
            hasRenderedOnce = true;
            lastRenderedFingerprint = ComputeBlocksFingerprint(projectName, benchmarkKey, assembly);
            if (sideScrollHost != null) sideScrollHost.SyncScrollMetrics();
        }

        private void RenderConstraintVisuals()
        {
            if (assembly == null || assembly.Constraints == null) return;
            var g = assembly.GridMeters > 0 ? assembly.GridMeters : BlockAssembly.DefaultGrid;
            foreach (var c in assembly.Constraints)
            {
                var parent = assembly.Instances.FirstOrDefault(b => string.Equals(b.Id, c.ParentBlockId, StringComparison.OrdinalIgnoreCase));
                var child = assembly.Instances.FirstOrDefault(b => string.Equals(b.Id, c.ChildBlockId, StringComparison.OrdinalIgnoreCase));
                if (child == null) continue;
                var childDef = BlockCatalog.Get(child.Type);
                Point3D pt;
                if (!childDef.IsArticulated && parent != null)
                {
                    var pv = BlockAssembly.ComputeConstraintPivot(parent, child, g);
                    pt = new Point3D(pv[0], pv[1], pv[2]);
                }
                else
                {
                    pt = BlockCenter(child);
                }
                var ax = new Vector3D(c.AxisX, c.AxisY, c.AxisZ);
                if (ax.Length < 1e-6) ax = new Vector3D(0, 1, 0);
                ax.Normalize();
                var isSelected = !string.IsNullOrEmpty(selectedConstraintId) &&
                    string.Equals(selectedConstraintId, c.Id, StringComparison.OrdinalIgnoreCase);
                var col = !c.Enabled ? Color.FromRgb(148, 163, 184)
                    : (c.Kind == BlockConstraint.Revolute ? Color.FromRgb(14, 165, 233)
                    : (c.Kind == BlockConstraint.Prismatic || c.Kind == BlockConstraint.SpringDamper ? Color.FromRgb(245, 158, 11)
                    : Color.FromRgb(34, 197, 94)));
                viewport.Children.Add(new ArrowVisual3D
                {
                    Point1 = pt - ax * (isSelected ? 0.028 : 0.024),
                    Point2 = pt + ax * (isSelected ? 0.036 : 0.028),
                    Diameter = isSelected ? 0.0044 : 0.0032,
                    HeadLength = 2.6,
                    Fill = new SolidColorBrush(col)
                });
                RenderJointLimitVisuals(c, pt, ax, col);
            }
        }

        private static Color TerminalPinColor(string term)
        {
            var u = (term ?? "").ToUpperInvariant();
            if (u == "+" || u == "M+" || u == "VCC" || u == "5V" || u == "VM" || u == "IN")
                return Color.FromRgb(239, 68, 68);
            if (u == "-" || u == "M-" || u == "GND")
                return Color.FromRgb(56, 189, 248);
            return Color.FromRgb(245, 158, 11);
        }

        private void RenderTerrainEnvironment(bool isLiveRun)
        {
            var env = assembly.Environment ?? BlockEnvironment.Default();
            var g = assembly.GridMeters > 0 ? assembly.GridMeters : BlockAssembly.DefaultGrid;
            var isWet = env.GroundFriction <= 0.35;
            var groundZ = isLiveRun ? 0.0 : ComputeBuildGroundPlaneZ();

            var hasSlope = Math.Abs(env.SlopeDegrees) > 0.05;
            var slopeRad = env.SlopeDegrees * Math.PI / 180.0;
            Transform3D liveFloorTransform = floorOffset;
            if (isLiveRun && hasSlope)
            {
                var grp = new Transform3DGroup();
                grp.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 1, 0), -env.SlopeDegrees)));
                grp.Children.Add(floorOffset);
                liveFloorTransform = grp;
            }

            if (isLiveRun)
            {
                var floorColor = isWet
                    ? (Theme.IsLight ? Color.FromRgb(198, 224, 242) : Color.FromRgb(22, 46, 68))
                    : (Theme.IsLight ? Color.FromRgb(226, 224, 216) : Color.FromRgb(26, 30, 38));
                viewport.Children.Add(new BoxVisual3D
                {
                    Center = new Point3D(0, 0, -0.01),
                    Transform = liveFloorTransform,
                    Length = 8.0,
                    Width = 8.0,
                    Height = 0.02,
                    Fill = new SolidColorBrush(floorColor)
                });
            }

            var gridColor = isWet
                ? Color.FromRgb(56, 189, 248)
                : (Theme.IsLight ? Color.FromRgb(168, 162, 150) : Color.FromRgb(74, 82, 98));
            viewport.Children.Add(new GridLinesVisual3D
            {
                Center = new Point3D(0.05, 0.04, isLiveRun ? 0.0005 : groundZ),
                Transform = isLiveRun ? liveFloorTransform : Transform3D.Identity,
                Length = isLiveRun ? 8.0 : 0.80,
                Width = isLiveRun ? 8.0 : 0.80,
                MinorDistance = isLiveRun ? 0.1 : g,
                MajorDistance = isLiveRun ? 0.5 : g * 5,
                Thickness = isLiveRun ? 0.0018 : 0.0009,
                Fill = new SolidColorBrush(gridColor)
            });

            if (hasSlope)
            {
                var accent = ToWpfColor(Theme.Accent);
                var zLift = (isLiveRun ? 0.0 : groundZ) + 0.002;
                Func<double, double> zAt = x => isLiveRun ? x * Math.Tan(slopeRad) + 0.003 : zLift;
                viewport.Children.Add(new LinesVisual3D
                {
                    Color = accent,
                    Thickness = 3.0,
                    Points = new Point3DCollection
                    {
                        new Point3D(-0.06, -0.08, zAt(-0.06)), new Point3D(0.24, -0.08, zAt(0.24)),
                        new Point3D(0.24, -0.08, zAt(0.24)), new Point3D(0.19, -0.05, zAt(0.19)),
                        new Point3D(0.24, -0.08, zAt(0.24)), new Point3D(0.19, -0.11, zAt(0.19))
                    }
                });
            }

            var obstacles = env.Obstacles;
            if (obstacles == null || obstacles.Count == 0) return;

            foreach (var obs in obstacles)
            {
                if (obs == null) continue;
                var obsBaseZ = isLiveRun && hasSlope ? obs.X * Math.Tan(slopeRad) : groundZ;
                viewport.Children.Add(CreateObstacleVisual(obs, obsBaseZ));
            }
        }

        private double ComputeBuildGroundPlaneZ()
        {
            if (assembly.Instances == null || assembly.Instances.Count == 0) return 0.0;
            var g = assembly.GridMeters > 0 ? assembly.GridMeters : BlockAssembly.DefaultGrid;
            double minZ = double.MaxValue;
            foreach (var b in assembly.Instances)
            {
                var d = BlockCatalog.Get(b.Type);
                var sz = BlockAssembly.EffectiveSize(b);
                var cz = (b.Z + sz[2] * 0.5) * g;
                var halfH = (d.Kind == "wheel" || d.Kind == "caster") ? d.RadiusMeters : sz[2] * 0.5 * g;
                if (cz - halfH < minZ) minZ = cz - halfH;
            }
            return minZ == double.MaxValue ? 0.0 : minZ;
        }

        private static Visual3D CreateObstacleVisual(TerrainObstacle obs, double baseZ)
        {
            var group = new ModelVisual3D();
            var brush = new SolidColorBrush(ParseRgba(string.IsNullOrWhiteSpace(obs.Rgba) ? "0.86 0.62 0.16 1" : obs.Rgba));
            var kind = (obs.Kind ?? "box").ToLowerInvariant();
            var hx = obs.LengthX * 0.5;
            var hy = obs.WidthY * 0.5;
            var hz = obs.HeightZ;

            if (kind == "ramp")
            {
                var mesh = new MeshGeometry3D();
                mesh.Positions.Add(new Point3D(-hx, -hy, 0));
                mesh.Positions.Add(new Point3D(-hx,  hy, 0));
                mesh.Positions.Add(new Point3D( hx, -hy, 0));
                mesh.Positions.Add(new Point3D( hx,  hy, 0));
                mesh.Positions.Add(new Point3D( hx, -hy, hz));
                mesh.Positions.Add(new Point3D( hx,  hy, hz));
                var tris = new[]
                {
                    0, 2, 1,  1, 2, 3,
                    0, 1, 5,  0, 5, 4,
                    2, 4, 3,  3, 4, 5,
                    0, 4, 2,
                    1, 3, 5
                };
                foreach (var idx in tris) mesh.TriangleIndices.Add(idx);
                var mat = MaterialHelper.CreateMaterial(brush);
                group.Content = new GeometryModel3D { Geometry = mesh, Material = mat, BackMaterial = mat };
            }
            else if (kind == "step")
            {
                group.Children.Add(new BoxVisual3D
                {
                    Center = new Point3D(0, 0, hz * 0.25),
                    Length = obs.LengthX,
                    Width = obs.WidthY,
                    Height = hz * 0.5,
                    Fill = brush
                });
                group.Children.Add(new BoxVisual3D
                {
                    Center = new Point3D(hx * 0.5, 0, hz * 0.75),
                    Length = hx,
                    Width = obs.WidthY,
                    Height = hz * 0.5,
                    Fill = brush
                });
            }
            else
            {
                group.Children.Add(new BoxVisual3D
                {
                    Center = new Point3D(0, 0, hz * 0.5),
                    Length = obs.LengthX,
                    Width = obs.WidthY,
                    Height = hz,
                    Fill = brush
                });
            }

            var xf = new Transform3DGroup();
            if (Math.Abs(obs.YawDegrees) > 1e-3)
                xf.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), obs.YawDegrees)));
            xf.Children.Add(new TranslateTransform3D(obs.X, obs.Y, baseZ));
            group.Transform = xf;
            return group;
        }

        private void RenderStabilityOverlay()
        {
            try
            {
                var stab = assembly.ComputeStability();
                var baseZ = ComputeBuildGroundPlaneZ() + 0.0008;
                var comColor = ToWpfColor(Theme.Accent);
                var polyColor = !stab.IsComInsideSupport
                    ? ToWpfColor(Theme.Danger)
                    : (stab.StabilityMarginMeters < 0.008 ? ToWpfColor(Theme.Warning) : ToWpfColor(Theme.Success));

                viewport.Children.Add(new SphereVisual3D
                {
                    Center = new Point3D(stab.ComX, stab.ComY, stab.ComZ),
                    Radius = 0.0065,
                    Fill = new SolidColorBrush(comColor)
                });
                viewport.Children.Add(new SphereVisual3D
                {
                    Center = new Point3D(stab.ComX, stab.ComY, baseZ),
                    Radius = 0.0038,
                    Fill = new SolidColorBrush(polyColor)
                });
                viewport.Children.Add(new LinesVisual3D
                {
                    Color = comColor,
                    Thickness = 2.0,
                    Points = new Point3DCollection
                    {
                        new Point3D(stab.ComX, stab.ComY, stab.ComZ),
                        new Point3D(stab.ComX, stab.ComY, baseZ)
                    }
                });

                if (stab.SupportPolygonXY != null && stab.SupportPolygonXY.Count >= 2)
                {
                    var pts = new Point3DCollection();
                    for (var i = 0; i < stab.SupportPolygonXY.Count; i++)
                    {
                        var a = stab.SupportPolygonXY[i];
                        var b = stab.SupportPolygonXY[(i + 1) % stab.SupportPolygonXY.Count];
                        pts.Add(new Point3D(a[0], a[1], baseZ));
                        pts.Add(new Point3D(b[0], b[1], baseZ));
                    }
                    viewport.Children.Add(new LinesVisual3D
                    {
                        Color = polyColor,
                        Thickness = 2.5,
                        Points = pts
                    });
                }
            }
            catch { }
        }

        private static Color ToWpfColor(System.Drawing.Color c)
        {
            return Color.FromRgb(c.R, c.G, c.B);
        }

        private Point3D BlockCenter(BlockInstance b)
        {
            var g = assembly.GridMeters;
            var sz = BlockAssembly.EffectiveSize(b);
            return new Point3D((b.X + sz[0] * 0.5) * g, (b.Y + sz[1] * 0.5) * g, (b.Z + sz[2] * 0.5) * g);
        }

        private Visual3D CreateCompositeBlockVisual(BlockInstance b, double cx, double cy, double cz,
            double actuationState, bool rotorBodyOnly, double opacity, Color? tintColor)
        {
            var g = assembly.GridMeters > 0 ? assembly.GridMeters : BlockAssembly.DefaultGrid;
            var spec = BlockVisualCatalog.Describe(b.Type, actuationState, g);
            var ex = BlockOrientation.RotateVector(b.Orient, 1, 0, 0);
            var ey = BlockOrientation.RotateVector(b.Orient, 0, 1, 0);
            var ez = BlockOrientation.RotateVector(b.Orient, 0, 0, 1);

            var group = new ModelVisual3D();
            var alpha = (byte)Math.Max(30, Math.Min(255, (int)Math.Round(opacity * 255)));

            if (b.VisualMesh != null)
            {
                var geometry = new MeshGeometry3D();
                var positions = b.VisualMesh.Vertices;
                for (int i = 0; i < positions.Length; i += 3)
                {
                    var x = positions[i];
                    var y = positions[i + 1];
                    var z = positions[i + 2];
                    geometry.Positions.Add(new Point3D(cx + ex[0]*x + ey[0]*y + ez[0]*z,
                        cy + ex[1]*x + ey[1]*y + ez[1]*z, cz + ex[2]*x + ey[2]*y + ez[2]*z));
                }
                foreach (var index in b.VisualMesh.Indices) geometry.TriangleIndices.Add(index);
                var color = tintColor ?? ParseRgba(BlockCatalog.Get(b.Type).Rgba);
                var material = MaterialHelper.CreateMaterial(new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B)));
                group.Content = new GeometryModel3D { Geometry = geometry, Material = material, BackMaterial = material };
                return group;
            }

            foreach (var prim in spec.Primitives)
            {
                if (rotorBodyOnly && (spec.Kind == "wheel" || spec.Kind == "caster") && prim.PartGroup == "static")
                    continue;

                var ox = prim.OffsetMeters[0];
                var oy = prim.OffsetMeters[1];
                var oz = prim.OffsetMeters[2];
                var wx = cx + ex[0] * ox + ey[0] * oy + ez[0] * oz;
                var wy = cy + ex[1] * ox + ey[1] * oy + ez[1] * oz;
                var wz = cz + ex[2] * ox + ey[2] * oy + ez[2] * oz;

                var raw = ParseRgba(prim.Rgba);
                Color finalColor;
                if (tintColor.HasValue)
                {
                    var tc = tintColor.Value;
                    finalColor = Color.FromArgb(alpha,
                        (byte)((raw.R * 35 + tc.R * 65) / 100),
                        (byte)((raw.G * 35 + tc.G * 65) / 100),
                        (byte)((raw.B * 35 + tc.B * 65) / 100));
                }
                else
                {
                    finalColor = alpha == 255 ? raw : Color.FromArgb(alpha, raw.R, raw.G, raw.B);
                }
                var brush = new SolidColorBrush(finalColor);

                if (prim.Shape == "cylinder")
                {
                    var radius = prim.SizeMeters[0];
                    var halfLen = prim.SizeMeters[1] * 0.5;
                    double lax = prim.Axis != null && prim.Axis.Length >= 3 ? prim.Axis[0] : 0;
                    double lay = prim.Axis != null && prim.Axis.Length >= 3 ? prim.Axis[1] : 1;
                    double laz = prim.Axis != null && prim.Axis.Length >= 3 ? prim.Axis[2] : 0;

                    if (Math.Abs(prim.PitchDegrees) > 1e-3)
                    {
                        var rad = prim.PitchDegrees * Math.PI / 180.0;
                        var ca = Math.Cos(rad);
                        var sa = Math.Sin(rad);
                        var rx = lax * ca + laz * sa;
                        var rz = -lax * sa + laz * ca;
                        lax = rx;
                        laz = rz;
                    }

                    var wax = ex[0] * lax + ey[0] * lay + ez[0] * laz;
                    var way = ex[1] * lax + ey[1] * lay + ez[1] * laz;
                    var waz = ex[2] * lax + ey[2] * lay + ez[2] * laz;

                    group.Children.Add(new PipeVisual3D
                    {
                        Point1 = new Point3D(wx - wax * halfLen, wy - way * halfLen, wz - waz * halfLen),
                        Point2 = new Point3D(wx + wax * halfLen, wy + way * halfLen, wz + waz * halfLen),
                        Diameter = Math.Max(0.001, radius * 2.0),
                        InnerDiameter = 0,
                        Fill = brush
                    });
                }
                else
                {
                    var sx = prim.SizeMeters[0];
                    var sy = prim.SizeMeters[1];
                    var sz = prim.SizeMeters[2];
                    var wsx = Math.Abs(ex[0]) * sx + Math.Abs(ey[0]) * sy + Math.Abs(ez[0]) * sz;
                    var wsy = Math.Abs(ex[1]) * sx + Math.Abs(ey[1]) * sy + Math.Abs(ez[1]) * sz;
                    var wsz = Math.Abs(ex[2]) * sx + Math.Abs(ey[2]) * sy + Math.Abs(ez[2]) * sz;

                    group.Children.Add(new BoxVisual3D
                    {
                        Center = new Point3D(wx, wy, wz),
                        Length = Math.Max(0.0012, wsx),
                        Width = Math.Max(0.0012, wsy),
                        Height = Math.Max(0.0012, wsz),
                        Fill = brush
                    });
                }
            }
            return group;
        }

        private Visual3D CreateGhostBlockVisual(BlockInstance b, bool validGhost)
        {
            var c = BlockCenter(b);
            var tint = validGhost ? Color.FromRgb(34, 197, 94) : Color.FromRgb(239, 68, 68);
            // Composite translucent ghost so motor housings, wheel spokes, battery terminals & actuator rods clearly show orientation!
            return CreateCompositeBlockVisual(b, c.X, c.Y, c.Z, 0.4, false, 0.56, tint);
        }

        private static Color ParseRgba(string rgba)
        {
            if (string.IsNullOrWhiteSpace(rgba)) return Color.FromRgb(120, 130, 145);
            var parts = rgba.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return Color.FromRgb(120, 130, 145);
            Func<string, byte> toByte = s =>
            {
                double v;
                if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return 128;
                return (byte)Math.Max(0, Math.Min(255, (int)Math.Round(v * 255)));
            };
            return Color.FromRgb(toByte(parts[0]), toByte(parts[1]), toByte(parts[2]));
        }

        private void UpdateSummary()
        {
            try
            {
                var s = assembly.Summarize();
                var stab = assembly.ComputeStability();
                var env = assembly.Environment ?? BlockEnvironment.Default();
                var inv = CultureInfo.InvariantCulture;

                var marginText = assembly.Instances.Count == 0
                    ? "—"
                    : StabilitySummary.FormatMarginMm(stab.StabilityMarginMeters, includePositiveSign: true);

                summaryLabel.Text =
                    "积木：" + s.BlockCount + " 块 · 导线：" + s.WireCount + " 根\n" +
                    "总质量：" + s.TotalMassKg.ToString("0.000", inv) + " kg\n" +
                    "质心 (m)：(" + s.ComX.ToString("0.000", inv) + ", " + s.ComY.ToString("0.000", inv) + ", " + s.ComZ.ToString("0.000", inv) + ")\n" +
                    "刚体组：" + s.RigidBodyCount + " · 关节：" + s.JointCount + " · 执行器：" + s.ActuatorCount +
                    (s.ActuatorCount > 0 ? "（通电 " + s.PoweredActuatorCount + "）" : "") + "\n" +
                    "抗倾稳定裕度：" + marginText;

                arenaInfoLabel.Text =
                    "坡度：" + env.SlopeDegrees.ToString("0.#", inv) + "° · 摩擦 μ=" + env.GroundFriction.ToString("0.00", inv) +
                    " · g=" + env.GravityMps2.ToString("0.00", inv) +
                    " · 障碍物 " + (env.Obstacles == null ? 0 : env.Obstacles.Count) + " 处";

                var allWarnings = new List<string>(s.Warnings);
                if (!string.IsNullOrEmpty(stab.TipOverRiskWarning))
                    allWarnings.Add(stab.TipOverRiskWarning);

                warningsLabel.Text = allWarnings.Count == 0
                    ? "状态：结构、回路与接地支撑均正常"
                    : "工程提示：\n" + string.Join("\n", allWarnings.Select(w => "• " + w));
                warningsLabel.ForeColor = allWarnings.Count == 0
                    ? Theme.Success
                    : Theme.Warning;
                if (buildLocateIssueBtn != null)
                    buildLocateIssueBtn.Visible = !runMode && s.PowerIssues != null && s.PowerIssues.Count > 0;
            }
            catch (Exception ex)
            {
                warningsLabel.Text = "校验异常：" + ex.Message;
                warningsLabel.ForeColor = Theme.Danger;
            }
        }

        private int ComputeMirroredY(int y, string type, int orient)
        {
            var d = BlockCatalog.Get(type);
            var sz = BlockOrientation.RotatedSize(orient, d.SizeX, d.SizeY, d.SizeZ);
            double centerY = 0;
            if (assembly.Instances.Count > 0)
            {
                var minY = assembly.Instances.Min(b => b.Y);
                var maxY = assembly.Instances.Max(b => b.Y + BlockAssembly.EffectiveSize(b)[1]);
                centerY = (minY + maxY) * 0.5;
            }
            return (int)Math.Round(2 * centerY - y - sz[1]);
        }

        private void ClearGhost()
        {
            if (ghostVisual != null)
            {
                viewport.Children.Remove(ghostVisual);
                ghostVisual = null;
            }
            if (snapFaceVisual != null)
            {
                viewport.Children.Remove(snapFaceVisual);
                snapFaceVisual = null;
            }
            lastGhostActive = false;
        }

        private void UpdateGhost(int x, int y, int z, SnapFaceHighlight snapFace)
        {
            if (lastGhostActive && ghostVisual != null &&
                lastGhostX == x && lastGhostY == y && lastGhostZ == z &&
                lastGhostOrient == currentOrient && lastGhostMirror == mirrorY &&
                lastGhostNudge == snapOffsetNudge &&
                string.Equals(lastGhostType, selectedType, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            lastGhostActive = true;
            lastGhostX = x;
            lastGhostY = y;
            lastGhostZ = z;
            lastGhostOrient = currentOrient;
            lastGhostType = selectedType;
            lastGhostMirror = mirrorY;
            lastGhostNudge = snapOffsetNudge;
            ghostValid = CanPlaceHere(x, y, z, out ghostReason);

            if (ghostVisual != null) viewport.Children.Remove(ghostVisual);
            if (snapFaceVisual != null) { viewport.Children.Remove(snapFaceVisual); snapFaceVisual = null; }

            if (snapFace != null && snapFace.CornersMeters != null && snapFace.CornersMeters.Length == 4)
            {
                var c = snapFace.CornersMeters;
                var pts = new Point3DCollection();
                for (var i = 0; i < 4; i++)
                {
                    var a = c[i];
                    var b = c[(i + 1) % 4];
                    pts.Add(new Point3D(a[0], a[1], a[2]));
                    pts.Add(new Point3D(b[0], b[1], b[2]));
                }
                snapFaceVisual = new LinesVisual3D
                {
                    Color = ghostValid ? ToWpfColor(Theme.Accent) : ToWpfColor(Theme.Danger),
                    Thickness = 3.0,
                    Points = pts
                };
                viewport.Children.Add(snapFaceVisual);
            }

            ghostVisual = new ModelVisual3D();
            var probe = new BlockInstance { Id = "ghost", Type = selectedType, X = x, Y = y, Z = z, Orient = currentOrient };
            ghostVisual.Children.Add(CreateGhostBlockVisual(probe, ghostValid));

            if (mirrorY && ghostValid)
            {
                var my = ComputeMirroredY(y, selectedType, currentOrient);
                string mReason;
                if (my != y)
                {
                    var mValid = CanPlaceHere(x, my, z, out mReason);
                    var mProbe = new BlockInstance { Id = "ghost_m", Type = selectedType, X = x, Y = my, Z = z, Orient = currentOrient };
                    ghostVisual.Children.Add(CreateGhostBlockVisual(mProbe, mValid));
                }
            }

            viewport.Children.Add(ghostVisual);
            statusLabel.Text = ghostValid
                ? "可放置：" + BlockCatalog.Get(selectedType).Name + " @ (" + x + ", " + y + ", " + z + ") · 左键放置 · Ctrl+滚轮旋转 · Shift+滚轮微调"
                : "待贴面 @ (" + x + ", " + y + ", " + z + ")：" + ghostReason;
        }

        private bool TryHitBlock(Point mousePos, out BlockInstance hitBlock, out Point3D hitPoint)
        {
            hitBlock = null;
            hitPoint = new Point3D();
            double bestDist = double.MaxValue;
            BlockInstance bestBlock = null;
            Point3D bestPoint = new Point3D();

            VisualTreeHelper.HitTest(viewport.Viewport, null, result =>
            {
                var ray = result as RayMeshGeometry3DHitTestResult;
                if (ray != null && ray.DistanceToRayOrigin < bestDist)
                {
                    var cur = ray.VisualHit;
                    while (cur != null)
                    {
                        BlockInstance found;
                        if (visualToBlock.TryGetValue(cur, out found))
                        {
                            bestDist = ray.DistanceToRayOrigin;
                            bestBlock = found;
                            bestPoint = ray.PointHit;
                            break;
                        }
                        cur = VisualTreeHelper.GetParent(cur) as Visual3D;
                    }
                }
                return HitTestResultBehavior.Continue;
            }, new PointHitTestParameters(mousePos));

            if (bestBlock != null)
            {
                hitBlock = bestBlock;
                hitPoint = bestPoint;
                return true;
            }
            return false;
        }

        private bool TryComputeSnapCell(Point mousePos, out int tx, out int ty, out int tz, out SnapFaceHighlight snapFace)
        {
            tx = ty = tz = 0;
            snapFace = null;
            var g = assembly.GridMeters > 0 ? assembly.GridMeters : BlockAssembly.DefaultGrid;
            var d = BlockCatalog.Get(selectedType);
            var newSz = BlockOrientation.RotatedSize(currentOrient, d.SizeX, d.SizeY, d.SizeZ);

            BlockInstance hit;
            Point3D pt;
            if (TryHitBlock(mousePos, out hit, out pt))
            {
                snapFace = assembly.DescribeSnapFace(hit, pt.X, pt.Y, pt.Z);
                var face = snapFace.FaceIndex;
                var hitSz = BlockAssembly.EffectiveSize(hit);

                var gx = (int)Math.Floor(pt.X / g);
                var gy = (int)Math.Floor(pt.Y / g);
                var gz = (int)Math.Floor(pt.Z / g);

                // Side faces (+-X, +-Y): Shift+Wheel / Q/E nudges Z height so mounting low/high wheels on beams is effortless!
                // Top/Bottom faces (+-Z): Shift+Wheel / Q/E nudges X alignment!
                var nudgeX = (face == 4 || face == 5) ? snapOffsetNudge : 0;
                var nudgeZ = (face <= 3) ? snapOffsetNudge : 0;

                tx = Clamp(gx - newSz[0] / 2 + nudgeX, hit.X - newSz[0] + 1, hit.X + hitSz[0] - 1);
                ty = Clamp(gy - newSz[1] / 2, hit.Y - newSz[1] + 1, hit.Y + hitSz[1] - 1);
                tz = Clamp(gz - newSz[2] / 2 + nudgeZ, hit.Z - newSz[2] + 1, hit.Z + hitSz[2] - 1);

                switch (face)
                {
                    case 0: tx = hit.X + hitSz[0]; break;
                    case 1: tx = hit.X - newSz[0]; break;
                    case 2: ty = hit.Y + hitSz[1]; break;
                    case 3: ty = hit.Y - newSz[1]; break;
                    case 4: tz = hit.Z + hitSz[2]; break;
                    case 5: tz = hit.Z - newSz[2]; break;
                }
                return true;
            }

            if (!freeGrid.Checked && assembly.Instances.Count > 0) return false;

            var ray = Viewport3DHelper.Point2DtoRay3D(viewport.Viewport, mousePos);
            if (ray != null && Math.Abs(ray.Direction.Z) > 1e-5)
            {
                var t = (snapOffsetNudge * g - ray.Origin.Z) / ray.Direction.Z;
                if (t > 0 && t < 15.0)
                {
                    var p = ray.Origin + ray.Direction * t;
                    if (Math.Abs(p.X) <= 50 && Math.Abs(p.Y) <= 50)
                    {
                        tx = (int)Math.Floor(p.X / g) - newSz[0] / 2;
                        ty = (int)Math.Floor(p.Y / g) - newSz[1] / 2;
                        tz = snapOffsetNudge;
                        return true;
                    }
                }
            }
            return false;
        }

        private static int Clamp(int v, int lo, int hi)
        {
            if (lo > hi) return lo;
            return v < lo ? lo : (v > hi ? hi : v);
        }
    }

    /// <summary>
    /// Theme-integrated 60fps real-time multi-trace telemetry strip chart for Forge3D Run Mode.
    /// Displays Bus Voltage Vbus(t), Total Current I(t), Chassis Speed v(t), and Pitch(t) with hover cursor readout.
    /// </summary>
    internal sealed class ForgeTelemetryChart : Control
    {
        private IList<SimFrame> frames;
        private int playheadIndex = -1;
        private int hoverX = -1;

        internal ForgeTelemetryChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
            AccessibleName = "Forge3D 实时机电遥测曲线";
        }

        public void Bind(IList<SimFrame> recordedFrames, int replayPlayhead)
        {
            frames = recordedFrames;
            playheadIndex = replayPlayhead;
            Invalidate();
        }

        protected override void OnMouseMove(System.Windows.Forms.MouseEventArgs e)
        {
            base.OnMouseMove(e);
            hoverX = e.X;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hoverX = -1;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var bg = new System.Drawing.SolidBrush(Theme.Surface))
                g.FillRectangle(bg, ClientRectangle);
            using (var topBorder = new System.Drawing.Pen(Theme.Border))
                g.DrawLine(topBorder, 0, 0, Width, 0);

            var plot = new System.Drawing.Rectangle(14, 26, Math.Max(60, Width - 28), Math.Max(36, Height - 34));
            Theme.FillRounded(g, plot, 6, Theme.Canvas);
            Theme.StrokeRounded(g, plot, 6, Theme.Border);

            using (var gridPen = new System.Drawing.Pen(Theme.ChartGrid))
            {
                for (var r = 1; r <= 2; r++)
                {
                    var gy = plot.Top + plot.Height * r / 3;
                    g.DrawLine(gridPen, plot.Left + 1, gy, plot.Right - 1, gy);
                }
                for (var c = 1; c <= 5; c++)
                {
                    var gx = plot.Left + plot.Width * c / 6;
                    g.DrawLine(gridPen, gx, plot.Top + 1, gx, plot.Bottom - 1);
                }
            }

            if (frames == null || frames.Count < 2)
            {
                Theme.Label(g, "实时机电遥测波形 · Vbus(V) / 电流 I(A) / 线速度 v(m/s) / 俯仰角 Pitch(°)",
                    Theme.Small, new System.Drawing.Rectangle(14, 4, Width - 28, 20), Theme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                return;
            }

            var count = frames.Count;
            var start = playheadIndex >= 0 ? 0 : Math.Max(0, count - 240);
            var span = count - start;
            if (span < 2) return;

            double maxV = 12.0, maxI = 4.0, maxSpd = 0.3, maxTau = 0.15, maxPwr = 25.0;
            for (var i = start; i < count; i++)
            {
                var f = frames[i];
                if (f.BusVolts > maxV) maxV = f.BusVolts * 1.1;
                if (f.TotalCurrentAmps > maxI) maxI = f.TotalCurrentAmps * 1.1;
                if (f.SpeedMps > maxSpd) maxSpd = f.SpeedMps * 1.15;
                if (f.TotalTorqueNm > maxTau) maxTau = f.TotalTorqueNm * 1.15;
                if (f.ElectricalPowerWatts > maxPwr) maxPwr = f.ElectricalPowerWatts * 1.15;
            }

            DrawSeries(g, plot, start, span, f => f.SpeedMps / maxSpd, Theme.Teal, 1.8f);
            DrawSeries(g, plot, start, span, f => f.TotalCurrentAmps / maxI, Theme.Warning, 1.6f);
            DrawSeries(g, plot, start, span, f => f.TotalTorqueNm / maxTau, Theme.Accent, 1.6f);
            DrawSeries(g, plot, start, span, f => f.ElectricalPowerWatts / maxPwr, Theme.Success, 1.5f);

            int inspectIdx = count - 1;
            if (playheadIndex >= 0 && playheadIndex < count)
            {
                inspectIdx = playheadIndex;
                var px = plot.Left + (int)Math.Round((playheadIndex - start) * (plot.Width - 4.0) / Math.Max(1, span - 1)) + 2;
                using (var pen = new System.Drawing.Pen(Theme.Accent, 1.5f))
                    g.DrawLine(pen, px, plot.Top + 1, px, plot.Bottom - 1);
            }
            else if (hoverX >= plot.Left && hoverX <= plot.Right)
            {
                var frac = (hoverX - plot.Left) / (double)Math.Max(1, plot.Width);
                inspectIdx = Math.Max(start, Math.Min(count - 1, start + (int)Math.Round(frac * (span - 1))));
                using (var pen = new System.Drawing.Pen(Theme.BorderStrong, 1f))
                    g.DrawLine(pen, hoverX, plot.Top + 1, hoverX, plot.Bottom - 1);
            }

            var cur = frames[inspectIdx];
            var inv = CultureInfo.InvariantCulture;
            var xLeft = 14;
            xLeft = DrawLegendItem(g, xLeft, "v " + cur.SpeedMps.ToString("0.000", inv) + " m/s", Theme.Teal);
            xLeft = DrawLegendItem(g, xLeft, "I " + cur.TotalCurrentAmps.ToString("0.00", inv) + " A", Theme.Warning);
            xLeft = DrawLegendItem(g, xLeft, "τ " + cur.TotalTorqueNm.ToString("0.000", inv) + " N·m", Theme.Accent);
            xLeft = DrawLegendItem(g, xLeft, "P " + cur.ElectricalPowerWatts.ToString("0.0", inv) + " W", Theme.Success);

            var rightMeta = "Vbus=" + cur.BusVolts.ToString("0.0", inv) + "V · t=" + cur.TimeSeconds.ToString("0.00", inv) + "s";
            Theme.Label(g, rightMeta, Theme.MonoSmall,
                new System.Drawing.Rectangle(Math.Max(xLeft, Width - 210), 4, 196, 18), Theme.Muted,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        private void DrawSeries(System.Drawing.Graphics g, System.Drawing.Rectangle plot, int start, int span,
            Func<SimFrame, double> normSelector, System.Drawing.Color color, float width)
        {
            var pts = new System.Drawing.PointF[span];
            var innerW = Math.Max(1, plot.Width - 6);
            var innerH = Math.Max(1, plot.Height - 8);
            for (var i = 0; i < span; i++)
            {
                var v = normSelector(frames[start + i]);
                if (double.IsNaN(v) || double.IsInfinity(v)) v = 0;
                if (v < 0) v = 0; else if (v > 1) v = 1;
                var x = plot.Left + 3 + (float)(i * innerW / (double)(span - 1));
                var y = plot.Bottom - 4 - (float)(v * innerH);
                pts[i] = new System.Drawing.PointF(x, y);
            }
            using (var pen = new System.Drawing.Pen(color, width))
                g.DrawLines(pen, pts);
        }

        private static int DrawLegendItem(System.Drawing.Graphics g, int x, string text, System.Drawing.Color dotColor)
        {
            using (var b = new System.Drawing.SolidBrush(dotColor))
                g.FillEllipse(b, x, 9, 8, 8);
            var w = Theme.Measure(text, Theme.MonoSmall).Width + 6;
            Theme.Label(g, text, Theme.MonoSmall, new System.Drawing.Rectangle(x + 11, 3, w, 20), Theme.Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            return x + 11 + w + 12;
        }
    }
}
