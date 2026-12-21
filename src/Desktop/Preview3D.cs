using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ElectroForge.Core;
using HelixToolkit.Wpf;

namespace ElectroForge.Desktop
{
    /// <summary>
    /// Interactive 3D Assembly & Electromechanical Run Workbench.
    /// Shows schematic block layout when no MechanicalWorld is attached, and renders an editable
    /// 3D rigid-body/wheel/joint/slope/obstacle assembly with real ngspice co-simulation playback
    /// when MechanicalWorld is present.
    /// </summary>
    internal sealed class Preview3D : UserControl
    {
        private HelixViewport3D viewport;
        private readonly ListBox bodyList = new ListBox { Height = 108, AccessibleName = "三维刚体部件列表" };
        private readonly UiTextBox nameBox = new UiTextBox { AccessibleName = "部件名称" };
        private readonly UiPicker rolePicker = Workspace.Picker("chassis", "wheel", "payload", "arm");
        private readonly UiPicker shapePicker = Workspace.Picker("box", "cylinder");
        private readonly UiTextBox massBox = new UiTextBox { AccessibleName = "质量 (kg)" };
        private readonly UiTextBox posXBox = new UiTextBox { AccessibleName = "位置 X (m)" };
        private readonly UiTextBox posYBox = new UiTextBox { AccessibleName = "位置 Y (m)" };
        private readonly UiTextBox posZBox = new UiTextBox { AccessibleName = "位置 Z (m)" };
        private readonly UiTextBox dimABox = new UiTextBox { AccessibleName = "长度或半径 (m)" };
        private readonly UiTextBox dimBBox = new UiTextBox { AccessibleName = "宽度 (m)" };
        private readonly UiTextBox dimCBox = new UiTextBox { AccessibleName = "高度 (m)" };
        private readonly UiTextBox slopeBox = new UiTextBox { AccessibleName = "坡度 (°)" };
        private readonly UiTextBox frictionBox = new UiTextBox { AccessibleName = "摩擦系数" };
        private readonly CheckBox blockLeft = new CheckBox { Text = "左轮堵转", AutoSize = true };
        private readonly CheckBox blockRight = new CheckBox { Text = "右轮堵转", AutoSize = true };
        private readonly Label telemetry = new Label { AutoSize = true, ForeColor = Theme.InkSoft, Font = Theme.Small, Padding = new Padding(8, 7, 6, 4) };
        private readonly UiButton runBtn, playBtn, resetBtn, carBtn, enableBtn, forgeBtn;
        private readonly Panel inspector = new Panel { Dock = DockStyle.Right, Width = 296, BackColor = Theme.SurfaceAlt, AutoScroll = true, Padding = new Padding(10) };
        private readonly Timer playback = new Timer { Interval = 30 };
        private Forge3DView forgeView;
        private readonly FlowLayoutPanel legacyTools;
        private ElementHost legacyHost;
        private bool forgeMode;

        private ModelVisual3D attached;
        private ModelVisual3D assemblyGroup;
        private TranslateTransform3D moveTransform = new TranslateTransform3D();
        private RotateTransform3D yawTransform = new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), 0));

        private Project currentProject;
        private ElectromechanicalResult simResult;
        private int playFrame;
        private bool loadingUi;
        private string selectedBodyId;

        internal event Action<MechanicalWorld> MechanicalChanged;
        internal event Func<BlockAssembly, bool, Project, Project> BlocksChanged;
        internal event Func<BlockAssembly, Project> SyncSchematicRequested;
        internal void SelectCircuitParts(string[] ids) { if (forgeView != null) forgeView.SelectCircuitParts(ids); }
        internal string[] SelectedCircuitParts() { return forgeView == null ? new string[0] : forgeView.SelectedCircuitParts(); }
        internal event Action LoadCarRequested;
        internal event Action ForgeStateChanged;
        internal event Func<Keys, bool> GlobalShortcutRequested;

        internal bool IsForgeActive { get { return forgeMode && forgeView != null; } }
        internal Forge3DView ForgeView { get { return forgeView; } }
        internal bool IsForgeRunMode { get { return forgeMode && forgeView != null && forgeView.IsRunMode; } }
        internal bool IsForgeWireMode { get { return forgeMode && forgeView != null && forgeView.IsWireMode; } }
        internal bool HasForgeElectricalSync { get { return forgeView != null && forgeView.HasElectricalSync; } }
        internal bool HasForgeSchematicSync { get { return forgeView != null && forgeView.HasSchematicSync; } }
        internal string LastForgeElectricalError { get { return forgeView != null ? forgeView.LastElectricalError : null; } }
        internal int ForgeRecordedFrames { get { return forgeView != null ? forgeView.RecordedFrameCount : 0; } }
        internal BlockAssembly CurrentForgeBlocks { get { return forgeView != null ? forgeView.CurrentBlocks : (currentProject != null ? currentProject.Blocks : null); } }
        internal string CurrentForgeBenchmarkKey { get { return forgeView != null ? forgeView.CurrentBenchmarkKey : (currentProject != null ? currentProject.BenchmarkKey : null); } }
        internal int CurrentForgeBenchmarkRuleVersion { get { return forgeView != null ? forgeView.CurrentBenchmarkRuleVersion : (currentProject != null ? currentProject.BenchmarkRuleVersion : 0); } }

        internal void ToggleForgeRunMode() { if (forgeView != null) forgeView.ToggleRunModePublic(); }
        internal bool HandleDriveKey(Keys key) { return IsForgeRunMode && forgeView.HandleForgeShortcut(key); }
        internal void ReleaseDriveKey(Keys key) { if (IsForgeRunMode) forgeView.ReleaseDriveKey(key); }
        internal void ReleaseAllDriveKeys() { if (forgeView != null) forgeView.ReleaseDriveKeysPublic(); }
        internal void ToggleForgeWireMode() { if (forgeView != null) forgeView.ToggleWireModePublic(); }
        internal void TriggerForgeSync() { if (forgeView != null) forgeView.TriggerSyncElectrical(); }
        internal void TriggerForgeExportBom() { if (forgeView != null) forgeView.TriggerExportBom(); }
        internal void TriggerForgeExportMjcf() { if (forgeView != null) forgeView.TriggerExportMjcf(); }
        internal void TriggerForgeExportCsv() { if (forgeView != null) forgeView.TriggerExportTelemetryCsv(); }
        internal void OpenForge3DBlank(Project project)
        {
            currentProject = project;
            ShowForge3D(true);
            if (forgeView != null) forgeView.LoadBlankAssembly();
        }

        public Preview3D()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.AppBg;
            Theme.Changed += OnThemeChanged;
            Disposed += delegate { Theme.Changed -= OnThemeChanged; };

            var topBar = legacyTools = Workspace.Toolbar();
            topBar.Dock = DockStyle.Top;
            topBar.AutoSize = true;
            topBar.WrapContents = true;
            topBar.Padding = new Padding(8, 4, 8, 4);
            topBar.BackColor = Theme.SurfaceAlt;

            forgeBtn = Workspace.Button("积木构建 (Forge3D)", "cube", delegate { ShowForge3D(true); }, true);
            carBtn = Workspace.Button("载入双电机小车", "cube", delegate { if (LoadCarRequested != null) LoadCarRequested(); }, false);
            enableBtn = Workspace.Button("新建三维装配", "plus", delegate { EnableMechanicalAssembly(); });
            runBtn = Workspace.Button("运行机电仿真", "play", delegate { RunElectromechanical(); });
            playBtn = Workspace.Button("播放", "play", delegate { TogglePlayback(); });
            resetBtn = Workspace.Button("重置", "undo", delegate { ResetPlayback(); });
            playBtn.Enabled = resetBtn.Enabled = false;
            telemetry.Text = "右键旋转 · 滚轮缩放 · 右侧可手动编辑三维部件与环境";
            topBar.Controls.AddRange(new Control[] { forgeBtn, carBtn, enableBtn, runBtn, playBtn, resetBtn, telemetry });

            BuildInspector();
            Controls.Add(inspector);
            Controls.Add(topBar);
            ApplyViewportTheme();
            Theme.ApplyDarkScrollBarTree(this);

            playback.Tick += delegate { StepPlayback(); };
        }

        private void EnsureLegacyViewport()
        {
            if (viewport != null && legacyHost != null) return;
            viewport = new HelixViewport3D
            {
                ShowCoordinateSystem = true,
                ShowViewCube = true,
                Camera = new PerspectiveCamera(new Point3D(0.7, -0.9, 0.65), new Vector3D(-0.7, 0.9, -0.5),
                    new Vector3D(0, 0, 1), 42)
            };
            legacyHost = new ElementHost { Dock = DockStyle.Fill, Child = viewport, AccessibleName = "三维装配与运行视口" };
            Controls.Add(legacyHost);
            Controls.SetChildIndex(legacyHost, 0);
            ApplyViewportTheme();
        }

        private void BuildInspector()
        {
            var stack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(0, 0, 4, 8) };
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            AddSectionHeader(stack, "三维装配部件（可手动编辑）");
            bodyList.Dock = DockStyle.Fill;
            bodyList.SelectedIndexChanged += delegate { OnBodySelected(); };
            stack.SetColumnSpan(bodyList, 2);
            stack.Controls.Add(bodyList);

            var bodyButtons = Workspace.Toolbar();
            bodyButtons.AutoSize = true;
            bodyButtons.Controls.Add(Workspace.Button("添加刚体", "plus", delegate { AddRigidBody(); }));
            bodyButtons.Controls.Add(Workspace.Button("删除", "trash", delegate { RemoveSelectedBody(); }));
            bodyButtons.Controls.Add(Workspace.Button("加障碍物", "cube", delegate { AddObstacle(); }));
            stack.SetColumnSpan(bodyButtons, 2);
            stack.Controls.Add(bodyButtons);

            AddField(stack, "名称", nameBox);
            AddField(stack, "角色", rolePicker);
            AddField(stack, "形状", shapePicker);
            AddField(stack, "质量 (kg)", massBox);
            AddField(stack, "位置 X (m)", posXBox);
            AddField(stack, "位置 Y (m)", posYBox);
            AddField(stack, "位置 Z (m)", posZBox);
            AddField(stack, "长 / 半径", dimABox);
            AddField(stack, "宽度 (m)", dimBBox);
            AddField(stack, "高度 (m)", dimCBox);

            var applyBody = Workspace.Button("应用部件修改", "check", delegate { ApplySelectedBody(); }, true);
            stack.SetColumnSpan(applyBody, 2);
            stack.Controls.Add(applyBody);

            AddSectionHeader(stack, "物理环境与轮阻设置");
            AddField(stack, "坡度 (°)", slopeBox);
            AddField(stack, "摩擦系数", frictionBox);

            var blockRow = Workspace.Toolbar();
            blockRow.AutoSize = true;
            blockRow.Controls.Add(blockLeft);
            blockRow.Controls.Add(blockRight);
            stack.SetColumnSpan(blockRow, 2);
            stack.Controls.Add(blockRow);

            var applyEnv = Workspace.Button("应用环境修改", "settings", delegate { ApplyEnvironment(); });
            stack.SetColumnSpan(applyEnv, 2);
            stack.Controls.Add(applyEnv);

            inspector.Controls.Add(stack);
        }

        private static void AddSectionHeader(TableLayoutPanel table, string title)
        {
            var lbl = new Label { Text = title, Font = Theme.BodyBold, ForeColor = Theme.Ink, AutoSize = true, Margin = new Padding(0, 8, 0, 4) };
            table.SetColumnSpan(lbl, 2);
            table.Controls.Add(lbl);
        }

        private static void AddField(TableLayoutPanel table, string label, Control input)
        {
            var lbl = new Label { Text = label, Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 4, 2) };
            input.Dock = DockStyle.Fill;
            input.Margin = new Padding(0, 2, 0, 2);
            table.Controls.Add(lbl);
            table.Controls.Add(input);
        }

        private void OnThemeChanged()
        {
            ApplyViewportTheme();
            if (currentProject != null && !forgeMode)
            {
                if (currentProject.Mechanical != null) RenderMechanicalScene(currentProject.Mechanical, false);
                else RenderSchematicPreview(currentProject);
            }
        }

        private void ApplyViewportTheme()
        {
            var top = Theme.Canvas;
            var bot = Theme.AppBg;
            if (viewport != null)
            {
                viewport.Background = new LinearGradientBrush(
                    Color.FromRgb(top.R, top.G, top.B),
                    Color.FromRgb(bot.R, bot.G, bot.B),
                    new System.Windows.Point(0, 0), new System.Windows.Point(0, 1));
            }
            bodyList.BackColor = Theme.Surface;
            bodyList.ForeColor = Theme.Ink;
            blockLeft.ForeColor = Theme.Ink;
            blockRight.ForeColor = Theme.Ink;
            Theme.ApplyDarkScrollBarTree(this);
        }

        public void ResumeForge3D()
        {
            if (forgeView == null) return;
            forgeMode = true;
            legacyTools.Visible = inspector.Visible = false;
            if (legacyHost != null) legacyHost.Visible = false;
            playback.Stop();
            forgeView.Visible = true;
            forgeView.BringToFront();
        }

        public void OpenForge3D(Project project, bool ensureStarterCar = true)
        {
            currentProject = project;
            ShowForge3D(true);
            if (ensureStarterCar && forgeView != null && (project == null || project.Blocks == null || project.Blocks.Instances == null || project.Blocks.Instances.Count == 0))
            {
                forgeView.EnsureStarterCarIfEmpty();
            }
        }

        public void OpenForge3DArena(Project project, string presetKey)
        {
            OpenForge3D(project, true);
            if (forgeView != null) forgeView.ApplyArenaPreset(presetKey);
        }

        private void ShowForge3D(bool enable)
        {
            forgeMode = enable;
            if (!enable) EnsureLegacyViewport();
            legacyTools.Visible = inspector.Visible = !enable;
            if (legacyHost != null) legacyHost.Visible = !enable;
            if (enable) playback.Stop();
            if (enable)
            {
                if (forgeView == null)
                {
                    forgeView = new Forge3DView();
                    forgeView.BlocksChanged += (blocks, preserveCircuit, restore) =>
                    {
                        if (BlocksChanged != null) currentProject = BlocksChanged(blocks, preserveCircuit, restore);
                        return currentProject;
                    };
                    forgeView.SyncSchematicRequested += blocks =>
                    {
                        if (SyncSchematicRequested == null) return null;
                        currentProject = SyncSchematicRequested(blocks);
                        return currentProject;
                    };
                    forgeView.StateChanged += delegate
                    {
                        if (ForgeStateChanged != null) ForgeStateChanged();
                    };
                    forgeView.GlobalShortcutRequested += keyData => GlobalShortcutRequested != null && GlobalShortcutRequested(keyData);
                    forgeView.SwitchToLegacyRequested += delegate { ShowForge3D(false); };
                    Controls.Add(forgeView);
                }
                forgeView.Visible = true;
                forgeView.BringToFront();
                forgeView.Render(currentProject);
            }
            else if (forgeView != null)
            {
                forgeView.Visible = false;
            }
        }

        public void Render(Project project)
        {
            currentProject = project;
            playback.Stop();
            playBtn.Text = "播放";
            simResult = null;
            playBtn.Enabled = resetBtn.Enabled = false;

            if (forgeMode || (project != null && project.Blocks != null && project.Blocks.Instances != null && project.Blocks.Instances.Count > 0))
            {
                ShowForge3D(true);
                return;
            }

            var hasMech = project != null && project.Mechanical != null;
            enableBtn.Visible = !hasMech;
            runBtn.Enabled = hasMech;
            inspector.Enabled = hasMech;

            if (hasMech)
            {
                SyncInspector(project.Mechanical);
                RenderMechanicalScene(project.Mechanical, true);
            }
            else
            {
                bodyList.Items.Clear();
                telemetry.Text = "当前为原理图布局预览 · 点击「载入双电机小车」或「新建三维装配」进入三维组装编辑";
                RenderSchematicPreview(project);
            }
        }

        private void SyncInspector(MechanicalWorld world)
        {
            loadingUi = true;
            try
            {
                var prevId = selectedBodyId;
                bodyList.Items.Clear();
                foreach (var b in world.Bodies) bodyList.Items.Add(b.Name + " (" + b.MassKg.ToString("G4", CultureInfo.InvariantCulture) + " kg)");
                var idx = prevId == null ? 0 : world.Bodies.FindIndex(b => b.Id == prevId);
                if (idx < 0 && world.Bodies.Count > 0) idx = 0;
                if (idx >= 0 && idx < bodyList.Items.Count) bodyList.SelectedIndex = idx;

                var env = world.Environment ?? PhysicsEnvironment.Default();
                slopeBox.Text = env.SlopeDegrees.ToString("G5", CultureInfo.InvariantCulture);
                frictionBox.Text = env.GroundFriction.ToString("G4", CultureInfo.InvariantCulture);

                var leftLink = (world.MotorLinks ?? new List<MotorShaftLink>()).FirstOrDefault(l => string.Equals(l.Side, "left", StringComparison.OrdinalIgnoreCase));
                var rightLink = (world.MotorLinks ?? new List<MotorShaftLink>()).FirstOrDefault(l => string.Equals(l.Side, "right", StringComparison.OrdinalIgnoreCase));
                var leftJoint = leftLink == null ? null : world.Joints.FirstOrDefault(j => j.Id == leftLink.JointId);
                var rightJoint = rightLink == null ? null : world.Joints.FirstOrDefault(j => j.Id == rightLink.JointId);
                blockLeft.Enabled = leftJoint != null;
                blockRight.Enabled = rightJoint != null;
                blockLeft.Checked = leftJoint != null && leftJoint.Blocked;
                blockRight.Checked = rightJoint != null && rightJoint.Blocked;
            }
            finally { loadingUi = false; }
            OnBodySelected();
        }

        private void OnBodySelected()
        {
            if (loadingUi || currentProject == null || currentProject.Mechanical == null) return;
            var world = currentProject.Mechanical;
            if (bodyList.SelectedIndex < 0 || bodyList.SelectedIndex >= world.Bodies.Count) return;
            var body = world.Bodies[bodyList.SelectedIndex];
            selectedBodyId = body.Id;
            nameBox.Text = body.Name ?? "";
            SelectItem(rolePicker, body.Role);
            SelectItem(shapePicker, body.Collider);
            massBox.Text = body.MassKg.ToString("G5", CultureInfo.InvariantCulture);
            posXBox.Text = body.X.ToString("G5", CultureInfo.InvariantCulture);
            posYBox.Text = body.Y.ToString("G5", CultureInfo.InvariantCulture);
            posZBox.Text = body.Z.ToString("G5", CultureInfo.InvariantCulture);
            dimABox.Text = (body.Collider == "cylinder" ? body.RadiusMeters : body.LengthMeters).ToString("G5", CultureInfo.InvariantCulture);
            dimBBox.Text = body.WidthMeters.ToString("G5", CultureInfo.InvariantCulture);
            dimCBox.Text = body.HeightMeters.ToString("G5", CultureInfo.InvariantCulture);
            RenderMechanicalScene(world, false);
        }

        private static void SelectItem(ComboBox picker, string value)
        {
            for (var i = 0; i < picker.Items.Count; i++)
                if (string.Equals(picker.Items[i] as string, value, StringComparison.OrdinalIgnoreCase))
                { picker.SelectedIndex = i; return; }
            if (picker.Items.Count > 0) picker.SelectedIndex = 0;
        }

        private void EnableMechanicalAssembly()
        {
            if (currentProject == null) return;
            var world = MechanicalWorld.CreateDefault();
            world.Bodies.Add(new RigidBody
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = "主底盘",
                Role = "chassis",
                MassKg = 1.5,
                InertiaKgM2 = 0.012,
                X = 0, Y = 0, Z = 0.05,
                LengthMeters = 0.22, WidthMeters = 0.16, HeightMeters = 0.05,
                Collider = "box"
            });
            CommitMechanical(world);
        }

        private void AddRigidBody()
        {
            if (currentProject == null || currentProject.Mechanical == null) return;
            var world = ProjectStore.Copy(currentProject).Mechanical;
            var body = new RigidBody
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = "附加负载 " + (world.Bodies.Count + 1),
                Role = "payload",
                MassKg = 0.5,
                InertiaKgM2 = 0.002,
                X = 0, Y = 0, Z = 0.12 + 0.04 * (world.Bodies.Count - 1),
                LengthMeters = 0.08, WidthMeters = 0.08, HeightMeters = 0.05,
                Collider = "box"
            };
            world.Bodies.Add(body);
            selectedBodyId = body.Id;
            CommitMechanical(world);
        }

        private void RemoveSelectedBody()
        {
            if (currentProject == null || currentProject.Mechanical == null || selectedBodyId == null) return;
            var world = ProjectStore.Copy(currentProject).Mechanical;
            if (world.Bodies.Count <= 1) { MessageBox.Show(this, "至少保留一个刚体部件。", "三维装配"); return; }
            var usedByJoint = (world.Joints ?? new List<MechanicalJoint>()).Any(j => j.ParentBodyId == selectedBodyId || j.ChildBodyId == selectedBodyId);
            if (usedByJoint) { MessageBox.Show(this, "该刚体已关联驱动关节，不能直接删除。", "三维装配"); return; }
            world.Bodies.RemoveAll(b => b.Id == selectedBodyId);
            selectedBodyId = world.Bodies[0].Id;
            CommitMechanical(world);
        }

        private void AddObstacle()
        {
            if (currentProject == null || currentProject.Mechanical == null) return;
            var world = ProjectStore.Copy(currentProject).Mechanical;
            if (world.Environment.Obstacles == null) world.Environment.Obstacles = new List<EnvironmentObstacle>();
            var idx = world.Environment.Obstacles.Count + 1;
            world.Environment.Obstacles.Add(new EnvironmentObstacle
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = "障碍物 " + idx,
                X = 0.55 + (idx - 1) * 0.35,
                Y = (idx % 2 == 0 ? -0.18 : 0.18),
                LengthMeters = 0.12, WidthMeters = 0.12, HeightMeters = 0.10
            });
            CommitMechanical(world);
        }

        private void ApplySelectedBody()
        {
            if (currentProject == null || currentProject.Mechanical == null || selectedBodyId == null) return;
            try
            {
                var world = ProjectStore.Copy(currentProject).Mechanical;
                var body = world.Bodies.First(b => b.Id == selectedBodyId);
                body.Name = string.IsNullOrWhiteSpace(nameBox.Text) ? body.Name : nameBox.Text.Trim();
                body.Role = (rolePicker.SelectedItem as string) ?? body.Role;
                body.Collider = (shapePicker.SelectedItem as string) ?? body.Collider;
                body.MassKg = ParseNum(massBox, "质量");
                body.X = ParseNum(posXBox, "位置 X");
                body.Y = ParseNum(posYBox, "位置 Y");
                body.Z = ParseNum(posZBox, "位置 Z");
                var dimA = ParseNum(dimABox, "长度/半径");
                body.WidthMeters = ParseNum(dimBBox, "宽度");
                body.HeightMeters = ParseNum(dimCBox, "高度");
                if (body.Collider == "cylinder")
                {
                    body.RadiusMeters = Math.Max(0.005, dimA);
                    body.InertiaKgM2 = Math.Max(1e-6, 0.5 * body.MassKg * body.RadiusMeters * body.RadiusMeters);
                }
                else
                {
                    body.LengthMeters = Math.Max(0.01, dimA);
                    body.InertiaKgM2 = Math.Max(1e-6, body.MassKg * (body.LengthMeters * body.LengthMeters + body.WidthMeters * body.WidthMeters) / 12.0);
                }
                world.Validate();
                CommitMechanical(world);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "部件参数无效"); }
        }

        private void ApplyEnvironment()
        {
            if (currentProject == null || currentProject.Mechanical == null) return;
            try
            {
                var world = ProjectStore.Copy(currentProject).Mechanical;
                world.Environment.SlopeDegrees = ParseNum(slopeBox, "坡度");
                world.Environment.GroundFriction = ParseNum(frictionBox, "摩擦系数");
                foreach (var link in world.MotorLinks ?? new List<MotorShaftLink>())
                {
                    var joint = world.Joints.FirstOrDefault(j => j.Id == link.JointId);
                    if (joint == null) continue;
                    if (string.Equals(link.Side, "left", StringComparison.OrdinalIgnoreCase)) joint.Blocked = blockLeft.Checked;
                    if (string.Equals(link.Side, "right", StringComparison.OrdinalIgnoreCase)) joint.Blocked = blockRight.Checked;
                }
                world.Validate();
                CommitMechanical(world);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "环境参数无效"); }
        }

        private void CommitMechanical(MechanicalWorld world)
        {
            if (currentProject != null) currentProject.Mechanical = world;
            if (MechanicalChanged != null) MechanicalChanged(world);
            SyncInspector(world);
            RenderMechanicalScene(world, false);
        }

        private static double ParseNum(TextBox box, string label)
        {
            double v;
            if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v) || !Circuit.Finite(v))
                throw new InvalidDataException(label + "必须是有限数字。");
            return v;
        }

        private async void RunElectromechanical()
        {
            if (currentProject == null || currentProject.Mechanical == null) return;
            runBtn.Enabled = false;
            telemetry.Text = "正在调用真实 ngspice 求解双向机电联合动力学…";
            try
            {
                var snapshot = ProjectStore.Copy(currentProject);
                simResult = await Task.Run(() => ElectromechanicalSim.Run(snapshot, SpiceSolver.Find()));
                playFrame = 0;
                playBtn.Enabled = resetBtn.Enabled = true;
                ApplyFrame(simResult.TimeSeconds.Count - 1);
                telemetry.Text = "实测终速 " + simResult.FinalSpeedMps.ToString("0.000", CultureInfo.InvariantCulture) + " m/s · 里程 " +
                    simResult.DistanceMeters.ToString("0.000", CultureInfo.InvariantCulture) + " m · 偏航 " +
                    simResult.FinalYawDegrees.ToString("0.0", CultureInfo.InvariantCulture) + "° · 电池 " +
                    simResult.BatteryTerminalVolts.ToString("0.00", CultureInfo.InvariantCulture) + " V · 电机 " +
                    string.Join("/", simResult.Motors.Select(m => m.Motor + "=" + m.FinalCurrentAmps.ToString("0.00", CultureInfo.InvariantCulture) + "A"));
            }
            catch (Exception ex)
            {
                telemetry.Text = "机电仿真失败：" + ex.Message;
            }
            finally { runBtn.Enabled = true; }
        }

        private void TogglePlayback()
        {
            if (simResult == null || simResult.TimeSeconds.Count < 2) return;
            if (playback.Enabled)
            {
                playback.Stop();
                playBtn.Text = "播放";
            }
            else
            {
                if (playFrame >= simResult.TimeSeconds.Count - 1) playFrame = 0;
                playback.Start();
                playBtn.Text = "暂停";
            }
        }

        private void ResetPlayback()
        {
            playback.Stop();
            playBtn.Text = "播放";
            playFrame = 0;
            moveTransform.OffsetX = moveTransform.OffsetY = moveTransform.OffsetZ = 0;
            ((AxisAngleRotation3D)yawTransform.Rotation).Angle = 0;
        }

        private void StepPlayback()
        {
            if (simResult == null || simResult.TimeSeconds.Count < 2) { playback.Stop(); return; }
            var stride = Math.Max(1, simResult.TimeSeconds.Count / 60);
            playFrame = Math.Min(simResult.TimeSeconds.Count - 1, playFrame + stride);
            ApplyFrame(playFrame);
            if (playFrame >= simResult.TimeSeconds.Count - 1)
            {
                playback.Stop();
                playBtn.Text = "重播";
            }
        }

        private void ApplyFrame(int index)
        {
            if (simResult == null || index < 0 || index >= simResult.TimeSeconds.Count) return;
            // Integrate trajectory up to frame index for smooth 3D pose along slope plane
            double x = 0, y = 0, psi = 0;
            for (var i = 1; i <= index; i++)
            {
                var dt = simResult.TimeSeconds[i] - simResult.TimeSeconds[i - 1];
                psi = simResult.YawDegrees[i] * Math.PI / 180.0;
                x += simResult.SpeedMps[i] * Math.Cos(psi) * dt;
                y += simResult.SpeedMps[i] * Math.Sin(psi) * dt;
            }
            moveTransform.OffsetX = x;
            moveTransform.OffsetY = y;
            ((AxisAngleRotation3D)yawTransform.Rotation).Angle = simResult.YawDegrees[index];
        }

        private void RenderMechanicalScene(MechanicalWorld world, bool zoom)
        {
            EnsureLegacyViewport();
            viewport.Children.Clear();
            viewport.Children.Add(new DefaultLights());

            var env = world.Environment ?? PhysicsEnvironment.Default();
            var slopeGroup = new ModelVisual3D();
            // Tilt the ground + assembly together by -SlopeDegrees around Y so +X goes uphill
            slopeGroup.Transform = new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 1, 0), -env.SlopeDegrees));

            // Ground / ramp surface + grid
            var groundFill = Theme.IsLight ? Color.FromRgb(226, 222, 212) : Color.FromRgb(30, 32, 40);
            var gridFill = Theme.IsLight ? Color.FromRgb(164, 158, 146) : Color.FromRgb(68, 74, 90);
            slopeGroup.Children.Add(new BoxVisual3D
            {
                Center = new Point3D(0.6, 0, -0.015),
                Length = 3.0, Width = 1.6, Height = 0.03,
                Fill = new SolidColorBrush(groundFill)
            });
            slopeGroup.Children.Add(new GridLinesVisual3D
            {
                Center = new Point3D(0.6, 0, 0.001),
                Length = 3.0, Width = 1.6,
                MinorDistance = 0.1, MajorDistance = 0.5, Thickness = 0.003,
                Fill = new SolidColorBrush(gridFill)
            });

            // Obstacles on ground
            foreach (var obs in env.Obstacles ?? new List<EnvironmentObstacle>())
            {
                slopeGroup.Children.Add(new BoxVisual3D
                {
                    Center = new Point3D(obs.X, obs.Y, obs.HeightMeters * 0.5),
                    Length = Math.Max(0.02, obs.LengthMeters),
                    Width = Math.Max(0.02, obs.WidthMeters),
                    Height = Math.Max(0.02, obs.HeightMeters),
                    Fill = new SolidColorBrush(Color.FromRgb(217, 119, 6))
                });
            }

            // Moving vehicle/device assembly group
            assemblyGroup = new ModelVisual3D();
            var xform = new Transform3DGroup();
            xform.Children.Add(yawTransform);
            xform.Children.Add(moveTransform);
            assemblyGroup.Transform = xform;

            foreach (var body in world.Bodies)
            {
                var selected = string.Equals(body.Id, selectedBodyId, StringComparison.OrdinalIgnoreCase);
                var acc = Theme.Accent;
                var teal = Theme.Teal;
                var color = selected ? Color.FromRgb(acc.R, acc.G, acc.B) :
                    body.Role == "wheel" ? Color.FromRgb(56, 62, 74) :
                    body.Role == "chassis" ? Color.FromRgb(teal.R, teal.G, teal.B) :
                    Color.FromRgb(124, 134, 150);
                var brush = new SolidColorBrush(color);

                if (body.Collider == "cylinder")
                {
                    var halfW = Math.Max(0.005, body.WidthMeters * 0.5);
                    var r = Math.Max(0.008, body.RadiusMeters);
                    assemblyGroup.Children.Add(new PipeVisual3D
                    {
                        Point1 = new Point3D(body.X, body.Y - halfW, body.Z),
                        Point2 = new Point3D(body.X, body.Y + halfW, body.Z),
                        Diameter = r * 2,
                        InnerDiameter = 0,
                        Fill = brush
                    });
                }
                else
                {
                    assemblyGroup.Children.Add(new BoxVisual3D
                    {
                        Center = new Point3D(body.X, body.Y, body.Z),
                        Length = Math.Max(0.02, body.LengthMeters),
                        Width = Math.Max(0.02, body.WidthMeters),
                        Height = Math.Max(0.015, body.HeightMeters),
                        Fill = brush
                    });
                }
            }

            // Joint indicators (green = free, red = blocked/stalled)
            foreach (var joint in world.Joints ?? new List<MechanicalJoint>())
            {
                assemblyGroup.Children.Add(new SphereVisual3D
                {
                    Center = new Point3D(joint.AnchorX, joint.AnchorY, joint.AnchorZ),
                    Radius = 0.014,
                    Fill = new SolidColorBrush(joint.Blocked ? Color.FromRgb(220, 38, 38) : Color.FromRgb(16, 185, 129))
                });
            }

            slopeGroup.Children.Add(assemblyGroup);
            viewport.Children.Add(slopeGroup);
            if (attached != null) viewport.Children.Add(attached);
            if (zoom) viewport.ZoomExtents();
        }

        private void RenderSchematicPreview(Project project)
        {
            EnsureLegacyViewport();
            var items = LayoutItem.For(project);
            viewport.Children.Clear();
            viewport.Children.Add(new DefaultLights());
            if (items.Count == 0) return;
            var spanX = Math.Max(4, items.Max(item => item.Center.X) / 46 + 1.8);
            var spanY = Math.Max(4, items.Max(item => item.Center.Y) / 46 + 1.6);
            viewport.Children.Add(new BoxVisual3D { Center = new Point3D(spanX / 2 - 1, 1 - spanY / 2, -0.15),
                Length = spanX, Width = spanY, Height = 0.24, Fill = new SolidColorBrush(Color.FromRgb(25, 85, 76)) });
            var nets = new Dictionary<string, List<Point3D>>();
            foreach (var item in items)
            {
                var fill = item.Device ? Color.FromRgb(32, 60, 72) :
                    item.Kind == Circuit.Led ? Color.FromRgb(202, 59, 77) : Color.FromRgb(230, 169, 92);
                viewport.Children.Add(new BoxVisual3D { Center = new Point3D(item.Center.X / 46, -item.Center.Y / 46, 0.18),
                    Length = 1.38, Width = item.Device ? Math.Max(0.75, item.Height / 60) : 0.55, Height = 0.42,
                    Fill = new SolidColorBrush(fill) });
                for (var i = 0; i < item.Nets.Length; i++)
                {
                    var point = item.Pin(i);
                    var p = new Point3D(point.X / 46, -point.Y / 46, 0.13);
                    List<Point3D> pins;
                    if (!nets.TryGetValue(item.Nets[i], out pins)) nets.Add(item.Nets[i], pins = new List<Point3D>());
                    pins.Add(p);
                    viewport.Children.Add(new SphereVisual3D { Center = p, Radius = 0.09, Fill = Brushes.Orange });
                }
            }
            foreach (var group in nets)
                for (var i = 1; i < group.Value.Count; i++)
                    viewport.Children.Add(new LinesVisual3D { Color = group.Key == "0" ? Colors.SlateGray : Colors.Gold,
                        Thickness = 2, Points = new Point3DCollection { group.Value[i - 1], group.Value[i] } });
            if (attached != null) viewport.Children.Add(attached);
            viewport.ZoomExtents();
        }

        public void Import(string file)
        {
            EnsureLegacyViewport();
            var info = new FileInfo(file);
            if (info.Length == 0 || info.Length > 20 * 1024 * 1024 ||
                !new[] { ".obj", ".stl" }.Contains(info.Extension.ToLowerInvariant()))
                throw new InvalidDataException("选择小于 20 MiB 的本地 OBJ 或 STL 文件。");
            var model = new ModelImporter().Load(file);
            if (model == null || model.Bounds.IsEmpty) throw new InvalidDataException("模型缺少可显示的几何。");
            if (attached != null) viewport.Children.Remove(attached);
            attached = new ModelVisual3D { Content = model };
            viewport.Children.Add(attached);
            viewport.ZoomExtents();
        }

        public void ClearImported()
        {
            if (attached != null && viewport != null) viewport.Children.Remove(attached);
            attached = null;
        }
    }
}
