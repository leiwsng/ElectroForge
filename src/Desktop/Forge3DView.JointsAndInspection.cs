using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ElectroForge.Core;
using HelixToolkit.Wpf;
using Color = System.Windows.Media.Color;

namespace ElectroForge.Desktop
{
    internal sealed partial class Forge3DView
    {
        private readonly ListBox jointListBox = new ListBox
        {
            Dock = DockStyle.Fill,
            Height = 96,
            BorderStyle = BorderStyle.FixedSingle,
            IntegralHeight = false,
            AccessibleName = "机械关节列表"
        };
        private readonly Label jointPairLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(0, 2, 0, 4),
            Text = "在 3D 视口 Ctrl+选中两个零件，或在上方列表选择已有约束"
        };
        private readonly UiPicker jointKindPicker = new UiPicker { AccessibleName = "关节类型" };
        private readonly UiPicker jointAxisPresetPicker = new UiPicker { AccessibleName = "局部轴预设" };
        private readonly UiTextBox jointAxisBox = new UiTextBox { AccessibleName = "局部轴向量 (X,Y,Z)", Text = "0, 1, 0" };
        private readonly UiCheck jointHasLimitsCheck = new UiCheck { Text = "启用限位（转动 rad / 移动 m）", AutoSize = true, Checked = false };
        private readonly UiTextBox jointLowerBox = new UiTextBox { AccessibleName = "下限值", Text = "-1.5708" };
        private readonly UiTextBox jointUpperBox = new UiTextBox { AccessibleName = "上限值", Text = "1.5708" };
        private readonly UiTextBox jointDampingBox = new UiTextBox { AccessibleName = "阻尼系数", Text = "0.015" };
        private readonly UiTextBox jointStiffnessBox = new UiTextBox { AccessibleName = "刚度系数", Text = "0" };
        private readonly UiCheck jointEnabledCheck = new UiCheck { Text = "启用关节（取消勾选则锁定）", AutoSize = true, Checked = true };
        private string selectedConstraintId;
        private bool updatingJointEditor;

        private readonly Label inspectionSummaryLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(0, 2, 0, 4),
            Text = "仿真前装配体检：待分析"
        };
        private readonly ListBox inspectionListBox = new ListBox
        {
            Dock = DockStyle.Fill,
            Height = 112,
            BorderStyle = BorderStyle.FixedSingle,
            IntegralHeight = false,
            AccessibleName = "仿真前装配体检条目列表"
        };
        private readonly List<AssemblyInspectionIssue> lastInspectionIssues = new List<AssemblyInspectionIssue>();
        private AssemblyInspectionReport lastInspectionReport;

        private readonly UiPicker cameraModePicker = new UiPicker { AccessibleName = "观察机位模式", Width = 112 };
        private readonly Label runCompareLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(0, 2, 0, 4),
            Text = "尚无试跑记录。按 F5 试跑后自动记录关键指标并与上次对照。"
        };
        private readonly Label benchmarkStatusLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(0, 2, 0, 4),
            Text = ""
        };
        private RunMetricsSnapshot currentRunMetrics;
        private RunMetricsSnapshot previousRunMetrics;

        private readonly Label propVisualStatusLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(0, 2, 0, 2),
            Text = "外观状态：标准件几何"
        };
        private UiButton propResetVisualBtn;

        private void InitCameraModePicker()
        {
            cameraModePicker.Items.AddRange(new object[]
            {
                "机位：跟随主刚体",
                "机位：全场总览",
                "机位：固定机位"
            });
            cameraModePicker.SelectedIndex = 0;
            cameraModePicker.SelectedIndexChanged += delegate
            {
                if (cameraModePicker.SelectedIndex == 1)
                {
                    FocusCameraOnAssembly(true);
                    camDistance = Math.Max(1.35, camDistance * 1.45);
                    ApplyCameraTransform();
                }
                statusLabel.Text = "已切换观察视角：" + (cameraModePicker.SelectedItem as string ?? "");
            };
        }

        private void ApplyObservationCameraMode(SimFrame frame)
        {
            if (pointerDown || frame == null || frame.Poses == null || frame.Poses.Length == 0) return;
            var mode = cameraModePicker.SelectedIndex;
            if (mode == 2) return; // Fixed camera: never auto-move target
            if (mode == 1)
            {
                // Arena overview: gently frame arena center and keep wide distance
                var targetOverview = new Point3D(0.18, 0.04, 0.06);
                camTarget = new Point3D(
                    camTarget.X + (targetOverview.X - camTarget.X) * 0.15,
                    camTarget.Y + (targetOverview.Y - camTarget.Y) * 0.15,
                    camTarget.Z + (targetOverview.Z - camTarget.Z) * 0.15);
                if (camDistance < 1.35) camDistance = 1.35;
                ApplyCameraTransform();
                return;
            }
            // Mode 0: Follow primary rigid body
            var center = LiveCenter();
            camTarget = new Point3D(
                camTarget.X + (center.X - camTarget.X) * 0.32,
                camTarget.Y + (center.Y - camTarget.Y) * 0.32,
                camTarget.Z + (Math.Max(0.02, center.Z) - camTarget.Z) * 0.32);
            ApplyCameraTransform();
        }

        private void RecordRunComparison(IList<SimFrame> frames)
        {
            if (assembly == null || frames == null || frames.Count == 0) return;
            var latest = RunMetricsSnapshot.FromFrames(assembly, frames, projectName);
            previousRunMetrics = currentRunMetrics;
            currentRunMetrics = latest;
            RefreshRunComparisonPanel();
        }

        private void RefreshRunComparisonPanel()
        {
            runCompareLabel.Text = RunMetricsSnapshot.FormatComparison(currentRunMetrics, previousRunMetrics);
            var key = EngineeringBenchmarks.NormalizeBenchmarkKey(benchmarkKey);
            if (!string.IsNullOrEmpty(key) && currentRunMetrics != null)
            {
                var eval = EngineeringBenchmarks.Evaluate(key, currentRunMetrics, benchmarkRuleVersion);
                benchmarkStatusLabel.Text = eval != null ? ("【工程基准验收 v" + eval.RuleVersion + "】" + eval.Summary) : "";
                benchmarkStatusLabel.Visible = !string.IsNullOrEmpty(benchmarkStatusLabel.Text);
            }
            else if (!string.IsNullOrEmpty(key))
            {
                var ver = benchmarkRuleVersion > 0 ? benchmarkRuleVersion : EngineeringBenchmarks.CurrentRuleVersion;
                benchmarkStatusLabel.Text = "【工程基准已载入 · " + key + " v" + ver + "】按 F5 试跑后自动按真实 MuJoCo + 电气结果核对达标项。";
                benchmarkStatusLabel.Visible = true;
            }
            else
            {
                benchmarkStatusLabel.Text = "";
                benchmarkStatusLabel.Visible = false;
            }
        }

        private void UpdateSelectedBlockVisualStatus(BlockInstance b)
        {
            if (b == null)
            {
                propVisualStatusLabel.Text = "外观状态：未选中零件";
                if (propResetVisualBtn != null) propResetVisualBtn.Enabled = false;
                return;
            }
            if (b.VisualMesh != null)
            {
                var solidCount = b.VisualMesh.Parts != null ? b.VisualMesh.Parts.Length : 0;
                var triCount = b.VisualMesh.Indices != null ? b.VisualMesh.Indices.Length / 3 : 0;
                propVisualStatusLabel.Text = "外观状态：自定义 Blender 外观（" + solidCount + " 实体，" + triCount + " 三角面）";
                if (propResetVisualBtn != null) propResetVisualBtn.Enabled = true;
            }
            else
            {
                propVisualStatusLabel.Text = "外观状态：默认标准件几何";
                if (propResetVisualBtn != null) propResetVisualBtn.Enabled = false;
            }
        }

        private void RestoreSelectedBlockDefaultVisual()
        {
            if (runMode || string.IsNullOrEmpty(selectedInspectorBlockId)) return;
            var b = assembly.Instances.FirstOrDefault(x => string.Equals(x.Id, selectedInspectorBlockId, StringComparison.OrdinalIgnoreCase));
            if (b == null || b.VisualMesh == null) return;
            PushUndo();
            b.VisualMesh = null;
            CommitAndRefresh(false, false);
            UpdateSelectedBlockVisualStatus(b);
            statusLabel.Text = "已恢复默认标准件外观（物理与电气参数不变，Ctrl+Z 可撤销）";
        }

        private void ExportAssemblyVisualObj()
        {
            if (assembly == null || assembly.Instances == null || assembly.Instances.Count == 0)
            {
                System.Windows.Forms.MessageBox.Show(this, "当前装配为空，无法导出外观 OBJ。", "导出装配外观 OBJ");
                return;
            }
            using (var dlg = new SaveFileDialog
            {
                Title = "导出当前装配外观 OBJ（SI 米制，+Z 朝上）",
                Filter = "Wavefront OBJ (*.obj)|*.obj",
                FileName = "assembly-visual.obj"
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    BlenderPlugin.ExportAssemblyObjToFile(assembly, dlg.FileName);
                    statusLabel.Text = "已导出装配外观 OBJ：" + dlg.FileName + "（离线可用，不依赖 Blender）";
                }
                catch (Exception ex)
                {
                    System.Windows.Forms.MessageBox.Show(this, ex.Message, "导出 OBJ 失败");
                }
            }
        }

        internal void LoadBenchmarkProject(Project benchProj)
        {
            if (benchProj == null || benchProj.Blocks == null) return;
            if (runMode) ToggleRunMode();
            PushUndo();
            lastPhotoDraft = null;
            assembly = benchProj.Blocks.Copy();
            projectName = benchProj.Name ?? projectName;
            benchmarkKey = EngineeringBenchmarks.ResolveBenchmarkKey(benchProj);
            benchmarkRuleVersion = !string.IsNullOrEmpty(benchmarkKey) ? EngineeringBenchmarks.ResolveRuleVersion(benchProj) : 0;
            currentRunMetrics = null;
            previousRunMetrics = null;
            placeMode = false;
            deleteMode = false;
            ClearGhost();
            UpdateModeButtonText();
            electricalSynced = false;
            lastRecordedFrames = 0;
            wireCurrents.Clear();
            SyncArenaPickerFromEnvironment();
            // The benchmark already owns a complete circuit. Its part IDs cannot
            // be resolved against the previous document's schematic.
            if (!CommitAndRefresh(true, false, benchProj)) return;
            RefreshRunComparisonPanel();
            statusLabel.Text = "已载入工程基准：" + projectName + " · 按 F5 试跑并查看侧栏指标达标对照";
            NotifyStateChanged();
        }

        private void BuildJointAndInspectionPanels(out Control[] controlsToAddBottomUp)
        {
            var jointSection = new UiSection { Text = "机械关节编辑（转动副 / 移动副）", Dock = DockStyle.Top };
            var jointBox = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(0, 4, 0, 6) };
            jointListBox.BackColor = Theme.Surface;
            jointListBox.ForeColor = Theme.Ink;
            jointListBox.SelectedIndexChanged += delegate { OnJointListSelected(); };
            jointBox.Controls.Add(jointListBox);
            jointBox.Controls.Add(jointPairLabel);

            jointKindPicker.Items.AddRange(new object[]
            {
                "revolute · 转动副",
                "prismatic · 移动副",
                "fixed · 固定副",
                "spring_damper · 弹簧阻尼",
                "gear · 齿轮传动",
                "universal · 万向节"
            });
            jointKindPicker.SelectedIndex = 0;
            jointKindPicker.Dock = DockStyle.Fill;
            jointBox.Controls.Add(Caption("关节类型"));
            jointBox.Controls.Add(jointKindPicker);

            jointAxisPresetPicker.Items.AddRange(new object[]
            {
                "+Y (0, 1, 0)",
                "-Y (0, -1, 0)",
                "+X (1, 0, 0)",
                "-X (-1, 0, 0)",
                "+Z (0, 0, 1)",
                "-Z (0, 0, -1)",
                "自定义轴向量"
            });
            jointAxisPresetPicker.SelectedIndex = 0;
            jointAxisPresetPicker.Dock = DockStyle.Fill;
            jointAxisPresetPicker.SelectedIndexChanged += delegate { OnJointAxisPresetChanged(); };
            jointBox.Controls.Add(Caption("局部轴方向（快捷选择 / 自定义 X,Y,Z）"));
            jointBox.Controls.Add(jointAxisPresetPicker);
            jointAxisBox.Dock = DockStyle.Fill;
            jointBox.Controls.Add(jointAxisBox);

            jointBox.Controls.Add(jointHasLimitsCheck);
            var limRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            limRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            limRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            limRow.Controls.Add(Caption("下限 (rad / m)"), 0, 0);
            limRow.Controls.Add(Caption("上限 (rad / m)"), 1, 0);
            jointLowerBox.Dock = DockStyle.Fill;
            jointUpperBox.Dock = DockStyle.Fill;
            limRow.Controls.Add(jointLowerBox, 0, 1);
            limRow.Controls.Add(jointUpperBox, 1, 1);
            jointBox.Controls.Add(limRow);

            var dynRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            dynRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            dynRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            dynRow.Controls.Add(Caption("阻尼 (N·m·s/rad 或 N·s/m)"), 0, 0);
            dynRow.Controls.Add(Caption("刚度 (N·m/rad 或 N/m)"), 1, 0);
            jointDampingBox.Dock = DockStyle.Fill;
            jointStiffnessBox.Dock = DockStyle.Fill;
            dynRow.Controls.Add(jointDampingBox, 0, 1);
            dynRow.Controls.Add(jointStiffnessBox, 1, 1);
            jointBox.Controls.Add(dynRow);

            jointBox.Controls.Add(jointEnabledCheck);

            var jointBtns = Workspace.Toolbar();
            jointBtns.AutoSize = true;
            jointBtns.WrapContents = true;
            jointBtns.Controls.AddRange(new Control[]
            {
                Workspace.Button("创建关节", "plus", delegate { CreateConstraintFromSelection(); }, true),
                Workspace.Button("保存修改", "check", delegate { ApplySelectedConstraintEdits(); }),
                Workspace.Button("一键反向", "rotate", delegate { ReverseSelectedConstraintAxis(); }),
                Workspace.Button("启用/禁用", "bolt", delegate { ToggleSelectedConstraintEnabled(); }),
                Workspace.Button("删除关节", "trash", delegate { RemoveSelectedConstraint(); })
            });
            jointBox.Controls.Add(jointBtns);

            var inspSection = new UiSection { Text = "仿真前装配体检（双击高亮定位）", Dock = DockStyle.Top };
            var inspBox = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(0, 4, 0, 6) };
            inspBox.Controls.Add(inspectionSummaryLabel);
            inspectionListBox.BackColor = Theme.Surface;
            inspectionListBox.ForeColor = Theme.Ink;
            inspectionListBox.DoubleClick += delegate { LocateSelectedInspectionIssue(); };
            inspBox.Controls.Add(inspectionListBox);
            var inspBtns = Workspace.Toolbar();
            inspBtns.AutoSize = true;
            inspBtns.WrapContents = true;
            inspBtns.Controls.AddRange(new Control[]
            {
                Workspace.Button("重新体检", "check", delegate { RefreshPreSimInspection(); }),
                Workspace.Button("定位选中项", "bolt", delegate { LocateSelectedInspectionIssue(); })
            });
            inspBox.Controls.Add(inspBtns);

            var compareSection = new UiSection { Text = "前后试跑指标对照与基准验收", Dock = DockStyle.Top };
            var compareBox = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(0, 4, 0, 6) };
            compareBox.Controls.Add(benchmarkStatusLabel);
            compareBox.Controls.Add(runCompareLabel);

            // Side panel uses DockStyle.Top, so items added earlier appear lower.
            controlsToAddBottomUp = new Control[]
            {
                jointBox, jointSection,
                inspBox, inspSection,
                compareBox, compareSection
            };
        }

        private void RefreshJointEditorList()
        {
            if (assembly == null) return;
            updatingJointEditor = true;
            try
            {
                var constraints = assembly.Constraints ?? new List<BlockConstraint>();
                jointListBox.Items.Clear();
                var selIdx = -1;
                for (var i = 0; i < constraints.Count; i++)
                {
                    var c = constraints[i];
                    var stateIcon = c.Enabled ? "●" : "○";
                    var p = assembly.Instances.FirstOrDefault(b => string.Equals(b.Id, c.ParentBlockId, StringComparison.OrdinalIgnoreCase));
                    var ch = assembly.Instances.FirstOrDefault(b => string.Equals(b.Id, c.ChildBlockId, StringComparison.OrdinalIgnoreCase));
                    var pName = p != null ? BlockCatalog.Get(p.Type).Name : "?";
                    var chName = ch != null ? BlockCatalog.Get(ch.Type).Name : "?";
                    var limText = c.HasLimits
                        ? string.Format(CultureInfo.InvariantCulture, " [{0:0.##},{1:0.##}]", c.LowerLimit, c.UpperLimit)
                        : " [无限位]";
                    jointListBox.Items.Add(stateIcon + " " + c.Kind + " · " + pName + " → " + chName + limText);
                    if (string.Equals(c.Id, selectedConstraintId, StringComparison.OrdinalIgnoreCase))
                        selIdx = i;
                }
                if (selIdx >= 0 && selIdx < jointListBox.Items.Count)
                {
                    jointListBox.SelectedIndex = selIdx;
                    LoadConstraintIntoEditor(constraints[selIdx]);
                }
                else
                {
                    selectedConstraintId = null;
                    UpdateJointPairHint();
                }
            }
            finally { updatingJointEditor = false; }
        }

        private void UpdateJointPairHint()
        {
            if (!string.IsNullOrEmpty(selectedConstraintId))
            {
                var cst = assembly.FindConstraint(selectedConstraintId);
                if (cst != null)
                {
                    var p = assembly.Instances.FirstOrDefault(b => string.Equals(b.Id, cst.ParentBlockId, StringComparison.OrdinalIgnoreCase));
                    var ch = assembly.Instances.FirstOrDefault(b => string.Equals(b.Id, cst.ChildBlockId, StringComparison.OrdinalIgnoreCase));
                    jointPairLabel.Text = "编辑约束：" + (cst.Name ?? cst.Kind) + "（" +
                        (p != null ? BlockCatalog.Get(p.Type).Name : "?") + " → " +
                        (ch != null ? BlockCatalog.Get(ch.Type).Name : "?") + "）· " + (cst.Enabled ? "已启用" : "已禁用/锁定");
                    return;
                }
            }
            var selList = assembly.Instances.Where(b => selectedBlocks.Contains(b.Id)).ToList();
            if (selList.Count == 2)
            {
                jointPairLabel.Text = "已选中两个零件：" + BlockCatalog.Get(selList[0].Type).Name + " → " +
                    BlockCatalog.Get(selList[1].Type).Name + "，可点击「创建关节」";
            }
            else
            {
                jointPairLabel.Text = "Ctrl+选中两个零件可创建新关节，或点击上方列表编辑已有约束";
            }
        }

        private void OnJointListSelected()
        {
            if (updatingJointEditor || assembly == null || assembly.Constraints == null) return;
            var idx = jointListBox.SelectedIndex;
            if (idx < 0 || idx >= assembly.Constraints.Count) return;
            var cst = assembly.Constraints[idx];
            selectedConstraintId = cst.Id;
            updatingJointEditor = true;
            try { LoadConstraintIntoEditor(cst); }
            finally { updatingJointEditor = false; }

            if (!runMode)
            {
                selectedBlocks.Clear();
                selectedBlocks.Add(cst.ParentBlockId);
                selectedBlocks.Add(cst.ChildBlockId);
                DrawSelection();
                if (showConstraintsCheck.Checked) RebuildScene(false);
            }
        }

        private void LoadConstraintIntoEditor(BlockConstraint cst)
        {
            if (cst == null) return;
            var inv = CultureInfo.InvariantCulture;
            for (var i = 0; i < jointKindPicker.Items.Count; i++)
            {
                var item = jointKindPicker.Items[i] as string;
                if (item != null && item.StartsWith(cst.Kind + " ", StringComparison.OrdinalIgnoreCase))
                {
                    jointKindPicker.SelectedIndex = i;
                    break;
                }
            }
            jointAxisBox.Text = string.Format(inv, "{0:0.###}, {1:0.###}, {2:0.###}", cst.AxisX, cst.AxisY, cst.AxisZ);
            SyncAxisPresetFromVector(cst.AxisX, cst.AxisY, cst.AxisZ);
            jointHasLimitsCheck.Checked = cst.HasLimits;
            jointLowerBox.Text = cst.LowerLimit.ToString("0.####", inv);
            jointUpperBox.Text = cst.UpperLimit.ToString("0.####", inv);
            jointDampingBox.Text = cst.Damping.ToString("0.####", inv);
            jointStiffnessBox.Text = cst.Stiffness.ToString("0.####", inv);
            jointEnabledCheck.Checked = cst.Enabled;
            UpdateJointPairHint();
        }

        private void SyncAxisPresetFromVector(double ax, double ay, double az)
        {
            var idx = 6;
            if (Math.Abs(ax) < 1e-4 && Math.Abs(ay - 1) < 1e-4 && Math.Abs(az) < 1e-4) idx = 0;
            else if (Math.Abs(ax) < 1e-4 && Math.Abs(ay + 1) < 1e-4 && Math.Abs(az) < 1e-4) idx = 1;
            else if (Math.Abs(ax - 1) < 1e-4 && Math.Abs(ay) < 1e-4 && Math.Abs(az) < 1e-4) idx = 2;
            else if (Math.Abs(ax + 1) < 1e-4 && Math.Abs(ay) < 1e-4 && Math.Abs(az) < 1e-4) idx = 3;
            else if (Math.Abs(ax) < 1e-4 && Math.Abs(ay) < 1e-4 && Math.Abs(az - 1) < 1e-4) idx = 4;
            else if (Math.Abs(ax) < 1e-4 && Math.Abs(ay) < 1e-4 && Math.Abs(az + 1) < 1e-4) idx = 5;
            jointAxisPresetPicker.SelectedIndex = idx;
        }

        private void OnJointAxisPresetChanged()
        {
            if (updatingJointEditor) return;
            switch (jointAxisPresetPicker.SelectedIndex)
            {
                case 0: jointAxisBox.Text = "0, 1, 0"; break;
                case 1: jointAxisBox.Text = "0, -1, 0"; break;
                case 2: jointAxisBox.Text = "1, 0, 0"; break;
                case 3: jointAxisBox.Text = "-1, 0, 0"; break;
                case 4: jointAxisBox.Text = "0, 0, 1"; break;
                case 5: jointAxisBox.Text = "0, 0, -1"; break;
            }
        }

        private bool TryParseJointEditorInputs(out string kind, out double ax, out double ay, out double az,
            out bool hasLimits, out double lo, out double hi, out double damping, out double stiffness, out bool enabled, out string error)
        {
            kind = BlockConstraint.Revolute;
            ax = 0; ay = 1; az = 0;
            hasLimits = jointHasLimitsCheck.Checked;
            lo = 0; hi = 0; damping = 0.015; stiffness = 0;
            enabled = jointEnabledCheck.Checked;
            error = null;

            var kindText = (jointKindPicker.SelectedItem as string) ?? "revolute";
            kind = kindText.Split(' ')[0].Trim().ToLowerInvariant();
            var inv = CultureInfo.InvariantCulture;
            var parts = (jointAxisBox.Text ?? "").Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 ||
                !double.TryParse(parts[0], NumberStyles.Float, inv, out ax) ||
                !double.TryParse(parts[1], NumberStyles.Float, inv, out ay) ||
                !double.TryParse(parts[2], NumberStyles.Float, inv, out az))
            {
                error = "局部轴向量格式应为三个实数，例如 0, 1, 0。";
                return false;
            }
            if (hasLimits)
            {
                if (!double.TryParse(jointLowerBox.Text.Trim(), NumberStyles.Float, inv, out lo) ||
                    !double.TryParse(jointUpperBox.Text.Trim(), NumberStyles.Float, inv, out hi) ||
                    lo > hi)
                {
                    error = "限位上下限无效，请确认下限 ≤ 上限。";
                    return false;
                }
            }
            if (!double.TryParse(jointDampingBox.Text.Trim(), NumberStyles.Float, inv, out damping) || damping < 0 ||
                !double.TryParse(jointStiffnessBox.Text.Trim(), NumberStyles.Float, inv, out stiffness) || stiffness < 0)
            {
                error = "阻尼与刚度必须为非负实数。";
                return false;
            }
            return true;
        }

        private void CreateConstraintFromSelection()
        {
            if (runMode) return;
            var sel = assembly.Instances.Where(b => selectedBlocks.Contains(b.Id)).ToList();
            if (sel.Count != 2)
            {
                System.Windows.Forms.MessageBox.Show(this, "请先在 3D 视口中 Ctrl+选中恰好两个零件，再创建机械关节。", "创建机械关节");
                return;
            }
            string kind, err;
            double ax, ay, az, lo, hi, damp, stiff;
            bool hasLim, en;
            if (!TryParseJointEditorInputs(out kind, out ax, out ay, out az, out hasLim, out lo, out hi, out damp, out stiff, out en, out err))
            {
                System.Windows.Forms.MessageBox.Show(this, err, "关节参数错误");
                return;
            }
            try
            {
                PushUndo();
                var created = assembly.AddConstraint(kind, sel[0].Id, sel[1].Id, ax, ay, az,
                    hasLimits: hasLim, lowerLimit: lo, upperLimit: hi, damping: damp, stiffness: stiff, enabled: en);
                selectedConstraintId = created.Id;
                showConstraintsCheck.Checked = true;
                CommitAndRefresh(false, false);
                statusLabel.Text = "已创建 " + created.Kind + " 关节：" + BlockCatalog.Get(sel[0].Type).Name + " → " + BlockCatalog.Get(sel[1].Type).Name + "（Ctrl+Z 可撤销）";
            }
            catch (Exception ex)
            {
                if (undoStack.Count > 0) undoStack.Pop();
                UpdateUndoButtons();
                System.Windows.Forms.MessageBox.Show(this, ex.Message, "创建关节失败");
            }
        }

        private void ApplySelectedConstraintEdits()
        {
            if (runMode) return;
            if (string.IsNullOrEmpty(selectedConstraintId) || assembly.FindConstraint(selectedConstraintId) == null)
            {
                System.Windows.Forms.MessageBox.Show(this, "请先在上方关节列表中选择要编辑的约束。", "保存关节修改");
                return;
            }
            string kind, err;
            double ax, ay, az, lo, hi, damp, stiff;
            bool hasLim, en;
            if (!TryParseJointEditorInputs(out kind, out ax, out ay, out az, out hasLim, out lo, out hi, out damp, out stiff, out en, out err))
            {
                System.Windows.Forms.MessageBox.Show(this, err, "关节参数错误");
                return;
            }
            try
            {
                PushUndo();
                var updated = assembly.UpdateConstraint(selectedConstraintId, kind: kind,
                    axisX: ax, axisY: ay, axisZ: az,
                    hasLimits: hasLim, lowerLimit: lo, upperLimit: hi,
                    damping: damp, stiffness: stiff, enabled: en);
                showConstraintsCheck.Checked = true;
                CommitAndRefresh(false, false);
                statusLabel.Text = "已更新关节「" + updated.Name + "」（Ctrl+Z 可撤销）";
            }
            catch (Exception ex)
            {
                if (undoStack.Count > 0) undoStack.Pop();
                UpdateUndoButtons();
                System.Windows.Forms.MessageBox.Show(this, ex.Message, "更新关节失败");
            }
        }

        private void ReverseSelectedConstraintAxis()
        {
            if (runMode) return;
            if (!string.IsNullOrEmpty(selectedConstraintId) && assembly.FindConstraint(selectedConstraintId) != null)
            {
                try
                {
                    PushUndo();
                    var updated = assembly.ReverseConstraintAxis(selectedConstraintId);
                    showConstraintsCheck.Checked = true;
                    CommitAndRefresh(false, false);
                    statusLabel.Text = "已反向关节「" + updated.Name + "」的局部轴方向（Ctrl+Z 可撤销）";
                }
                catch (Exception ex)
                {
                    if (undoStack.Count > 0) undoStack.Pop();
                    UpdateUndoButtons();
                    System.Windows.Forms.MessageBox.Show(this, ex.Message, "轴向反转失败");
                }
                return;
            }
            // If no constraint selected yet, flip the editor axis input directly
            string kind, err;
            double ax, ay, az, lo, hi, damp, stiff;
            bool hasLim, en;
            if (TryParseJointEditorInputs(out kind, out ax, out ay, out az, out hasLim, out lo, out hi, out damp, out stiff, out en, out err))
            {
                var inv = CultureInfo.InvariantCulture;
                jointAxisBox.Text = string.Format(inv, "{0:0.###}, {1:0.###}, {2:0.###}", -ax, -ay, -az);
                SyncAxisPresetFromVector(-ax, -ay, -az);
            }
        }

        private void ToggleSelectedConstraintEnabled()
        {
            if (runMode) return;
            var cst = !string.IsNullOrEmpty(selectedConstraintId) ? assembly.FindConstraint(selectedConstraintId) : null;
            if (cst == null)
            {
                System.Windows.Forms.MessageBox.Show(this, "请先在上方关节列表中选择要启用或禁用的约束。", "启用/禁用关节");
                return;
            }
            try
            {
                PushUndo();
                var updated = assembly.SetConstraintEnabled(cst.Id, !cst.Enabled);
                CommitAndRefresh(false, false);
                statusLabel.Text = "关节「" + updated.Name + "」已" + (updated.Enabled ? "启用" : "禁用（仿真中锁定）") + "（Ctrl+Z 可撤销）";
            }
            catch (Exception ex)
            {
                if (undoStack.Count > 0) undoStack.Pop();
                UpdateUndoButtons();
                System.Windows.Forms.MessageBox.Show(this, ex.Message, "切换启用状态失败");
            }
        }

        private void RemoveSelectedConstraint()
        {
            if (runMode) return;
            if (string.IsNullOrEmpty(selectedConstraintId) || assembly.FindConstraint(selectedConstraintId) == null)
            {
                System.Windows.Forms.MessageBox.Show(this, "请先在上方关节列表中选择要删除的约束。", "删除机械关节");
                return;
            }
            PushUndo();
            assembly.RemoveConstraint(selectedConstraintId);
            selectedConstraintId = null;
            CommitAndRefresh(false, false);
            statusLabel.Text = "已删除所选机械关节（Ctrl+Z 可撤销）";
        }

        private void RenderJointLimitVisuals(BlockConstraint c, Point3D pivot, Vector3D ax, Color col)
        {
            if (!c.Enabled)
            {
                // Draw a small gray cross at pivot to indicate disabled/locked constraint
                var r = 0.008;
                var pts = new Point3DCollection
                {
                    new Point3D(pivot.X - r, pivot.Y - r, pivot.Z), new Point3D(pivot.X + r, pivot.Y + r, pivot.Z),
                    new Point3D(pivot.X - r, pivot.Y + r, pivot.Z), new Point3D(pivot.X + r, pivot.Y - r, pivot.Z)
                };
                viewport.Children.Add(new LinesVisual3D { Color = col, Thickness = 2.2, Points = pts });
                return;
            }
            if (!c.HasLimits) return;

            var perp = Math.Abs(ax.Z) < 0.9 ? Vector3D.CrossProduct(ax, new Vector3D(0, 0, 1)) : Vector3D.CrossProduct(ax, new Vector3D(1, 0, 0));
            if (perp.Length < 1e-6) perp = new Vector3D(1, 0, 0);
            perp.Normalize();
            var perp2 = Vector3D.CrossProduct(ax, perp);
            perp2.Normalize();

            if (string.Equals(c.Kind, BlockConstraint.Prismatic, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.Kind, BlockConstraint.SpringDamper, StringComparison.OrdinalIgnoreCase))
            {
                var pLo = pivot + ax * c.LowerLimit;
                var pHi = pivot + ax * c.UpperLimit;
                var tick = perp * 0.007;
                var pts = new Point3DCollection
                {
                    pLo, pHi,
                    pLo - tick, pLo + tick,
                    pHi - tick, pHi + tick
                };
                viewport.Children.Add(new LinesVisual3D { Color = col, Thickness = 2.6, Points = pts });
            }
            else if (string.Equals(c.Kind, BlockConstraint.Revolute, StringComparison.OrdinalIgnoreCase))
            {
                var radius = 0.022;
                var span = Math.Max(0.01, Math.Min(Math.PI * 2.0, c.UpperLimit - c.LowerLimit));
                var segs = Math.Max(8, (int)Math.Ceiling(span / (Math.PI / 12.0)));
                var pts = new Point3DCollection();
                Point3D? prev = null;
                for (var i = 0; i <= segs; i++)
                {
                    var ang = c.LowerLimit + span * i / segs;
                    var pt = pivot + (perp * Math.Cos(ang) + perp2 * Math.Sin(ang)) * radius;
                    if (prev.HasValue)
                    {
                        pts.Add(prev.Value);
                        pts.Add(pt);
                    }
                    prev = pt;
                }
                // Radial rays at lower & upper limits
                var pStart = pivot + (perp * Math.Cos(c.LowerLimit) + perp2 * Math.Sin(c.LowerLimit)) * radius;
                var pEnd = pivot + (perp * Math.Cos(c.UpperLimit) + perp2 * Math.Sin(c.UpperLimit)) * radius;
                pts.Add(pivot); pts.Add(pStart);
                pts.Add(pivot); pts.Add(pEnd);
                viewport.Children.Add(new LinesVisual3D { Color = col, Thickness = 2.2, Points = pts });
            }
        }

        private void RefreshPreSimInspection()
        {
            if (assembly == null) return;
            try
            {
                var report = assembly.InspectPreSimulation(!runMode || powerSwitch.Checked);
                lastInspectionReport = report;
                lastInspectionIssues.Clear();
                inspectionListBox.Items.Clear();

                var inv = CultureInfo.InvariantCulture;
                inspectionSummaryLabel.Text = string.Format(inv,
                    "贴面固定 {0} · 显式关节 {1}{2} · 独立刚体 {3}\n错误 {4} · 预警 {5} · 质心{6}（裕度 {7:0.0} mm）",
                    report.FaceFixedConnectionCount,
                    report.ExplicitJointCount,
                    report.DisabledConstraintCount > 0 ? ("（禁用 " + report.DisabledConstraintCount + "）") : "",
                    report.IndependentRigidBodyCount,
                    report.ErrorCount,
                    report.WarningCount,
                    report.IsComInsideSupport ? "稳定" : "超界",
                    report.StabilityMarginMeters * 1000.0);

                if (report.Issues != null && report.Issues.Count > 0)
                {
                    foreach (var issue in report.Issues)
                    {
                        lastInspectionIssues.Add(issue);
                        var tag = string.Equals(issue.Severity, "error", StringComparison.OrdinalIgnoreCase) ? "[错误]"
                            : (string.Equals(issue.Severity, "warning", StringComparison.OrdinalIgnoreCase) ? "[预警]" : "[提示]");
                        inspectionListBox.Items.Add(tag + " " + issue.Title + " — " + issue.Message);
                    }
                }
                else
                {
                    inspectionListBox.Items.Add("✓ 装配体检通过，未发现悬空、过约束、接线或失稳异常");
                }
            }
            catch (Exception ex)
            {
                inspectionSummaryLabel.Text = "体检失败：" + ex.Message;
            }
        }

        private void LocateSelectedInspectionIssue()
        {
            var idx = inspectionListBox.SelectedIndex;
            if (idx < 0 || idx >= lastInspectionIssues.Count) return;
            var issue = lastInspectionIssues[idx];
            if (runMode) ToggleRunMode();

            highlightedIssueTerminals.Clear();
            selectedBlocks.Clear();
            if (issue.Terminals != null)
            {
                highlightedIssueTerminals.AddRange(issue.Terminals);
                foreach (var tr in issue.Terminals)
                    if (!string.IsNullOrEmpty(tr.BlockId)) selectedBlocks.Add(tr.BlockId);
            }
            if (issue.BlockIds != null)
            {
                foreach (var id in issue.BlockIds)
                    if (!string.IsNullOrEmpty(id)) selectedBlocks.Add(id);
            }
            if (issue.ConstraintIds != null && issue.ConstraintIds.Count > 0)
            {
                selectedConstraintId = issue.ConstraintIds[0];
                showConstraintsCheck.Checked = true;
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
            statusLabel.Text = "体检定位：" + issue.Title + " — " + issue.Message;
        }
    }
}
