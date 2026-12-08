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
using System.Windows.Media.Media3D;
using ElectroForge.Core;
using HelixToolkit.Wpf;

namespace ElectroForge.Desktop
{
    /// <summary>
    /// Forge3D Milestone 3.1: Besiege-style grid-snapped 3D electromechanical block builder.
    /// Supports raycast face-snapping, translucent green/red ghost preview, 24 discrete orientations (R/F),
    /// Y-mirror symmetry (M), undo/redo (Ctrl+Z/Y), live engineering summary, and MuJoCo MJCF export.
    /// </summary>
    internal sealed class Forge3DView : UserControl
    {
        private readonly HelixViewport3D viewport = new HelixViewport3D();
        private readonly ElementHost host;
        private readonly FlowLayoutPanel palette = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 96,
            AutoScroll = true,
            WrapContents = true,
            BackColor = Theme.SurfaceAlt,
            Padding = new Padding(8, 6, 8, 6)
        };
        private readonly Panel sidePanel = new Panel
        {
            Dock = DockStyle.Right,
            Width = 250,
            BackColor = Theme.SurfaceAlt,
            AutoScroll = true,
            Padding = new Padding(10)
        };
        private readonly Label statusLabel = new Label
        {
            AutoSize = true,
            ForeColor = Theme.InkSoft,
            Font = Theme.Small,
            Padding = new Padding(8, 7, 6, 4)
        };
        private readonly Label summaryLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.Ink,
            MaximumSize = new System.Drawing.Size(226, 0)
        };
        private readonly Label warningsLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = System.Drawing.Color.FromArgb(180, 60, 20),
            MaximumSize = new System.Drawing.Size(226, 0),
            Padding = new Padding(0, 8, 0, 0)
        };
        private readonly Label partInfoLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.Muted,
            MaximumSize = new System.Drawing.Size(226, 0),
            Padding = new Padding(0, 8, 0, 0)
        };

        private readonly UiButton mirrorBtn;
        private readonly UiButton modeBtn;
        private readonly UiButton undoBtn;
        private readonly UiButton redoBtn;
        private readonly UiButton mujocoBtn;
        private readonly UiPicker aiProviderPicker = Workspace.Picker("openai", "gemini", "claude");
        private readonly UiTextBox aiEndpointBox = new UiTextBox { AccessibleName = "AI 端点" };
        private readonly UiTextBox aiModelBox = new UiTextBox { AccessibleName = "AI 模型" };
        private readonly UiTextBox aiKeyBox = new UiTextBox { AccessibleName = "API Key（仅内存）", UseSystemPasswordChar = true };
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
            MaximumSize = new System.Drawing.Size(226, 0),
            Padding = new Padding(0, 4, 0, 0)
        };
        private BlockAssembly pendingAiDraft;
        private ModelVisual3D aiDraftGhostVisual;

        private readonly Dictionary<Visual3D, BlockInstance> visualToBlock = new Dictionary<Visual3D, BlockInstance>();
        private readonly Stack<BlockAssembly> undoStack = new Stack<BlockAssembly>();
        private readonly Stack<BlockAssembly> redoStack = new Stack<BlockAssembly>();
        private readonly Dictionary<string, UiButton> paletteButtons = new Dictionary<string, UiButton>(StringComparer.OrdinalIgnoreCase);

        private ModelVisual3D ghostVisual;
        private BlockAssembly assembly = BlockAssembly.Create();
        private string projectName = "electroforge_machine";
        private string selectedType = "beam_2020";
        private int currentOrient = 0;
        private bool mirrorY = false;
        private bool deleteMode = false;
        private bool hasGhost = false;
        private int ghostX, ghostY, ghostZ;
        private bool ghostValid = false;
        private string ghostReason = "";
        private string activeCategory = "全部";

        internal event Action<BlockAssembly> BlocksChanged;
        internal event Action SwitchToLegacyRequested;

        public Forge3DView()
        {
            Dock = DockStyle.Fill;

            viewport.ShowCoordinateSystem = true;
            viewport.ShowViewCube = true;
            viewport.Background = new LinearGradientBrush(
                Color.FromRgb(245, 248, 252),
                Color.FromRgb(222, 230, 240),
                new Point(0, 0), new Point(0, 1));
            viewport.Camera = new PerspectiveCamera(
                new Point3D(0.45, -0.55, 0.38),
                new Vector3D(-0.40, 0.55, -0.32),
                new Vector3D(0, 0, 1), 42);

            viewport.MouseMove += OnViewportMouseMove;
            viewport.MouseLeftButtonDown += OnViewportLeftDown;
            viewport.MouseLeave += delegate { ClearGhost(); };

            var topBar = Workspace.Toolbar();
            topBar.Dock = DockStyle.Top;
            topBar.AutoSize = true;
            topBar.WrapContents = true;
            topBar.Padding = new Padding(8, 4, 8, 4);
            topBar.BackColor = Theme.SurfaceAlt;

            var legacyBtn = Workspace.Button("返回传统装配", "undo", delegate
            {
                if (SwitchToLegacyRequested != null) SwitchToLegacyRequested();
            });
            var demoBtn = Workspace.Button("载入示例小车", "cube", delegate { LoadDemoCar(); }, true);
            var clearBtn = Workspace.Button("清空", "trash", delegate { ClearAssembly(); });
            var yawBtn = Workspace.Button("水平旋转 (R)", "rotate", delegate { RotateYaw(); });
            var pitchBtn = Workspace.Button("俯仰旋转 (F)", "rotate", delegate { RotatePitch(); });
            mirrorBtn = Workspace.Button("镜像: 关 (M)", "cube", delegate { ToggleMirror(); });
            modeBtn = Workspace.Button("模式: 放置", "plus", delegate { ToggleDeleteMode(); });
            undoBtn = Workspace.Button("撤销", "undo", delegate { Undo(); });
            redoBtn = Workspace.Button("重做", "redo", delegate { Redo(); });
            var exportBtn = Workspace.Button("导出 MJCF…", "export", delegate { ExportMjcf(); });
            mujocoBtn = Workspace.Button("运行 MuJoCo", "play", delegate { RunMuJoCoStep(); });

            aiRunBtn = Workspace.Button("AI 生成草稿", "play", delegate { RunAiBuild(); }, true);
            aiApplyBtn = Workspace.Button("应用草稿", "check", delegate { ApplyAiDraft(); });
            aiDiscardBtn = Workspace.Button("放弃", "undo", delegate { DiscardAiDraft(); });
            aiApplyBtn.Enabled = aiDiscardBtn.Enabled = false;
            aiProviderPicker.SelectedIndex = 0;
            aiModelBox.Text = "gpt-4o-mini";
            aiGoalBox.Text = "搭建一台带3S电池、拨动开关和双驱动轮的小车并接线";

            undoBtn.Enabled = redoBtn.Enabled = false;
            statusLabel.Text = "左键贴面放置 · 右键拖动旋转视角 · R/F 旋转积木 · M 对称镜像 · Alt+左键快速删除";
            topBar.Controls.AddRange(new Control[]
            {
                legacyBtn, demoBtn, clearBtn, yawBtn, pitchBtn, mirrorBtn, modeBtn, undoBtn, redoBtn, exportBtn, mujocoBtn, statusLabel
            });

            BuildSidePanel();
            BuildPalette();

            host = new ElementHost { Dock = DockStyle.Fill, Child = viewport, AccessibleName = "Forge3D 积木构建视口" };
            Controls.Add(host);
            Controls.Add(sidePanel);
            Controls.Add(palette);
            Controls.Add(topBar);
        }

        protected override bool ProcessCmdKey(ref System.Windows.Forms.Message msg, Keys keyData)
        {
            if (keyData == Keys.R) { RotateYaw(); return true; }
            if (keyData == Keys.F) { RotatePitch(); return true; }
            if (keyData == Keys.M) { ToggleMirror(); return true; }
            if (keyData == Keys.Delete || keyData == Keys.X) { ToggleDeleteMode(); return true; }
            if (keyData == (Keys.Control | Keys.Z)) { Undo(); return true; }
            if (keyData == (Keys.Control | Keys.Y)) { Redo(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void BuildSidePanel()
        {
            var title = new Label
            {
                Text = "Forge3D 工程摘要",
                Font = Theme.BodyBold,
                ForeColor = Theme.Ink,
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(0, 0, 0, 6)
            };
            var help = new Label
            {
                Text = "快捷键：\n• R / F：水平 / 俯仰 90° 旋转\n• M：开启 Y 轴对称镜像\n• Alt+左键：快速删除积木\n• Ctrl+Z / Y：撤销 / 重做\n• 右键拖动：旋转三维视角",
                Font = Theme.Small,
                ForeColor = Theme.Muted,
                Dock = DockStyle.Bottom,
                AutoSize = true,
                Padding = new Padding(0, 8, 0, 0)
            };
            var aiPanel = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(0, 10, 0, 4) };
            aiPanel.Controls.Add(new Label { Text = "AI 副驾（文字 → 积木草稿）", Font = Theme.BodyBold, ForeColor = Theme.Ink, AutoSize = true });
            aiPanel.Controls.Add(new Label { Text = "协议 (openai / gemini / claude)", Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = true });
            aiProviderPicker.Dock = DockStyle.Fill; aiPanel.Controls.Add(aiProviderPicker);
            aiPanel.Controls.Add(new Label { Text = "端点（留空用官方默认，本机可用 http://127.0.0.1）", Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = true });
            aiEndpointBox.Dock = DockStyle.Fill; aiPanel.Controls.Add(aiEndpointBox);
            aiPanel.Controls.Add(new Label { Text = "模型 ID", Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = true });
            aiModelBox.Dock = DockStyle.Fill; aiPanel.Controls.Add(aiModelBox);
            aiPanel.Controls.Add(new Label { Text = "API Key（仅内存，不写入工程）", Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = true });
            aiKeyBox.Dock = DockStyle.Fill; aiPanel.Controls.Add(aiKeyBox);
            aiPanel.Controls.Add(new Label { Text = "构建需求", Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = true });
            aiGoalBox.Dock = DockStyle.Fill; aiPanel.Controls.Add(aiGoalBox);
            var aiBtns = Workspace.Toolbar();
            aiBtns.AutoSize = true;
            aiBtns.Controls.AddRange(new Control[] { aiRunBtn, aiApplyBtn, aiDiscardBtn });
            aiPanel.Controls.Add(aiBtns);

            sidePanel.Controls.Add(aiLogLabel);
            sidePanel.Controls.Add(aiPanel);
            sidePanel.Controls.Add(warningsLabel);
            sidePanel.Controls.Add(partInfoLabel);
            sidePanel.Controls.Add(summaryLabel);
            sidePanel.Controls.Add(title);
            sidePanel.Controls.Add(help);
        }

        private void BuildPalette()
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

            foreach (var def in BlockCatalog.All)
            {
                if (activeCategory != "全部" && def.Category != activeCategory) continue;
                var d = def;
                var label = d.Name + " [" + d.SizeX + "×" + d.SizeY + "×" + d.SizeZ + "]";
                var btn = Workspace.Button(label, null, delegate { SelectBlockType(d.Type); },
                    string.Equals(selectedType, d.Type, StringComparison.OrdinalIgnoreCase));
                btn.Margin = new Padding(2, 2, 4, 4);
                paletteButtons[d.Type] = btn;
                palette.Controls.Add(btn);
            }
            UpdatePartInfo();
        }

        private void SelectBlockType(string type)
        {
            selectedType = type;
            deleteMode = false;
            modeBtn.Text = "模式: 放置";
            BuildPalette();
            UpdatePartInfo();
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
                "占用格数：" + sz[0] + "×" + sz[1] + "×" + sz[2] + "（朝向 #" + currentOrient + "）\n" +
                "电气端子：" + terms;
        }

        public void Render(Project project)
        {
            projectName = project == null || string.IsNullOrWhiteSpace(project.Name) ? "electroforge_machine" : project.Name;
            assembly = project != null && project.Blocks != null ? project.Blocks.Copy() : BlockAssembly.Create();
            undoStack.Clear();
            redoStack.Clear();
            UpdateUndoButtons();
            RebuildScene(true);
        }

        private void PushUndo()
        {
            undoStack.Push(assembly.Copy());
            redoStack.Clear();
            UpdateUndoButtons();
        }

        private void Undo()
        {
            if (undoStack.Count == 0) return;
            redoStack.Push(assembly.Copy());
            assembly = undoStack.Pop();
            UpdateUndoButtons();
            CommitAndRefresh(false);
        }

        private void Redo()
        {
            if (redoStack.Count == 0) return;
            undoStack.Push(assembly.Copy());
            assembly = redoStack.Pop();
            UpdateUndoButtons();
            CommitAndRefresh(false);
        }

        private void UpdateUndoButtons()
        {
            undoBtn.Enabled = undoStack.Count > 0;
            redoBtn.Enabled = redoStack.Count > 0;
        }

        private void LoadDemoCar()
        {
            PushUndo();
            assembly = BlockAssembly.DemoCar();
            CommitAndRefresh(true);
            statusLabel.Text = "已载入 Forge3D 示例小车（7 块积木，5 根导线）· 可继续点面拼装或导出 MJCF";
        }

        private void ClearAssembly()
        {
            if (assembly.Instances.Count == 0) return;
            PushUndo();
            assembly = BlockAssembly.Create();
            CommitAndRefresh(false);
            statusLabel.Text = "已清空积木装配 · 点击地面网格放置第一块积木";
        }

        private void RotateYaw()
        {
            currentOrient = BlockOrientation.RotateYaw(currentOrient);
            UpdatePartInfo();
            if (hasGhost) UpdateGhost(ghostX, ghostY, ghostZ);
        }

        private void RotatePitch()
        {
            currentOrient = BlockOrientation.RotatePitch(currentOrient);
            UpdatePartInfo();
            if (hasGhost) UpdateGhost(ghostX, ghostY, ghostZ);
        }

        private void ToggleMirror()
        {
            mirrorY = !mirrorY;
            mirrorBtn.Text = mirrorY ? "镜像: 开 (M)" : "镜像: 关 (M)";
            if (hasGhost) UpdateGhost(ghostX, ghostY, ghostZ);
        }

        private void ToggleDeleteMode()
        {
            deleteMode = !deleteMode;
            modeBtn.Text = deleteMode ? "模式: 删除" : "模式: 放置";
            if (deleteMode) ClearGhost();
        }

        private async void RunMuJoCoStep()
        {
            if (assembly.Instances.Count == 0)
            {
                System.Windows.Forms.MessageBox.Show(this, "请先搭建积木或载入示例小车。", "MuJoCo 物理运行");
                return;
            }
            mujocoBtn.Enabled = false;
            statusLabel.Text = "正在调用 MuJoCo (mujoco.dll) 求解 1.0 s 多体动力学…";
            try
            {
                var xml = assembly.ToMjcf(projectName);
                var result = await Task.Run(() => MuJoCoRuntime.StepMjcf(xml, 1.0));
                if (!result.Available)
                {
                    statusLabel.Text = "MuJoCo 未安装 · 需放入 third_party\\mujoco\\bin\\mujoco.dll";
                    System.Windows.Forms.MessageBox.Show(this, result.Error, "MuJoCo 未就绪");
                }
                else if (!result.ModelLoaded)
                {
                    statusLabel.Text = "MuJoCo 加载 MJCF 失败：" + result.Error;
                }
                else
                {
                    statusLabel.Text = "MuJoCo " + result.VersionString + " 实测通过：" +
                        result.StepsExecuted + " 步（" + result.SimulatedSeconds.ToString("0.00", CultureInfo.InvariantCulture) +
                        " s），耗时 " + result.ElapsedMilliseconds + " ms";
                }
            }
            catch (Exception ex) { statusLabel.Text = "MuJoCo 运行异常：" + ex.Message; }
            finally { mujocoBtn.Enabled = true; }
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
                var run = await Task.Run(() => BlockAgent.Run(snapshot, goal, provider, 16, null, CancellationToken.None));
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
            aiDraftGhostVisual = new ModelVisual3D();
            foreach (var b in draft.Instances)
                aiDraftGhostVisual.Children.Add(CreateBlockVisual(b, true, true));
            viewport.Children.Add(aiDraftGhostVisual);
        }

        private void ApplyAiDraft()
        {
            if (pendingAiDraft == null) return;
            PushUndo();
            assembly = pendingAiDraft.Copy();
            pendingAiDraft = null;
            aiDraftGhostVisual = null;
            aiApplyBtn.Enabled = aiDiscardBtn.Enabled = false;
            CommitAndRefresh(true);
            aiLogLabel.Text = "已应用 AI 积木草稿（可用 Ctrl+Z 撤销）。";
        }

        private void DiscardAiDraft()
        {
            pendingAiDraft = null;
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

        private void CommitAndRefresh(bool zoom)
        {
            if (BlocksChanged != null) BlocksChanged(assembly.Copy());
            RebuildScene(zoom);
        }

        private void RebuildScene(bool zoom)
        {
            viewport.Children.Clear();
            visualToBlock.Clear();
            ghostVisual = null;
            hasGhost = false;

            viewport.Children.Add(new DefaultLights());
            var g = assembly.GridMeters;

            // Ground reference grid (1 cell = 20 mm, major = 100 mm)
            viewport.Children.Add(new GridLinesVisual3D
            {
                Center = new Point3D(0, 0, 0),
                Length = 1.6,
                Width = 1.6,
                MinorDistance = g,
                MajorDistance = g * 5,
                Thickness = 0.0012,
                Fill = new SolidColorBrush(Color.FromRgb(160, 174, 192))
            });

            // Render blocks
            foreach (var b in assembly.Instances)
            {
                var vis = CreateBlockVisual(b, false, false);
                visualToBlock[vis] = b;
                viewport.Children.Add(vis);
            }

            // Render 3D wires
            if (assembly.Wires != null)
            {
                foreach (var w in assembly.Wires)
                {
                    var from = assembly.Instances.FirstOrDefault(b => b.Id == w.FromBlockId);
                    var to = assembly.Instances.FirstOrDefault(b => b.Id == w.ToBlockId);
                    if (from == null || to == null) continue;
                    var p1 = BlockCenter(from);
                    var p2 = BlockCenter(to);
                    var mid = new Point3D((p1.X + p2.X) * 0.5, (p1.Y + p2.Y) * 0.5, Math.Max(p1.Z, p2.Z) + g * 0.8);
                    viewport.Children.Add(new LinesVisual3D
                    {
                        Color = w.FromTerminal == "-" || w.ToTerminal == "-" || w.FromTerminal == "M-" || w.ToTerminal == "M-"
                            ? Color.FromRgb(55, 65, 81) : Color.FromRgb(220, 38, 38),
                        Thickness = 2.5,
                        Points = new Point3DCollection { p1, mid, p2 }
                    });
                }
            }

            UpdateSummary();
            if (zoom && assembly.Instances.Count > 0) viewport.ZoomExtents();
        }

        private Point3D BlockCenter(BlockInstance b)
        {
            var g = assembly.GridMeters;
            var sz = BlockAssembly.EffectiveSize(b);
            return new Point3D((b.X + sz[0] * 0.5) * g, (b.Y + sz[1] * 0.5) * g, (b.Z + sz[2] * 0.5) * g);
        }

        private Visual3D CreateBlockVisual(BlockInstance b, bool isGhost, bool validGhost)
        {
            var d = BlockCatalog.Get(b.Type);
            var g = assembly.GridMeters;
            var sz = BlockAssembly.EffectiveSize(b);
            var cx = (b.X + sz[0] * 0.5) * g;
            var cy = (b.Y + sz[1] * 0.5) * g;
            var cz = (b.Z + sz[2] * 0.5) * g;

            var color = isGhost
                ? (validGhost ? Color.FromArgb(135, 34, 197, 94) : Color.FromArgb(135, 239, 68, 68))
                : ParseRgba(d.Rgba);
            var brush = new SolidColorBrush(color);

            if (d.Kind == "wheel" || d.Kind == "caster")
            {
                var axis = BlockOrientation.RotateVector(b.Orient, d.AxisX, d.AxisY, d.AxisZ);
                var halfW = d.WidthMeters * 0.5;
                var p1 = new Point3D(cx - axis[0] * halfW, cy - axis[1] * halfW, cz - axis[2] * halfW);
                var p2 = new Point3D(cx + axis[0] * halfW, cy + axis[1] * halfW, cz + axis[2] * halfW);
                return new PipeVisual3D
                {
                    Point1 = p1,
                    Point2 = p2,
                    Diameter = d.RadiusMeters * 2,
                    InnerDiameter = 0,
                    Fill = brush
                };
            }

            return new BoxVisual3D
            {
                Center = new Point3D(cx, cy, cz),
                Length = Math.Max(0.005, sz[0] * g - 0.0008),
                Width = Math.Max(0.005, sz[1] * g - 0.0008),
                Height = Math.Max(0.005, sz[2] * g - 0.0008),
                Fill = brush
            };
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
                var inv = CultureInfo.InvariantCulture;
                summaryLabel.Text =
                    "积木数量：" + s.BlockCount + " 块\n" +
                    "总质量：" + s.TotalMassKg.ToString("0.000", inv) + " kg\n" +
                    "质心 (m)：(" + s.ComX.ToString("0.000", inv) + ", " + s.ComY.ToString("0.000", inv) + ", " + s.ComZ.ToString("0.000", inv) + ")\n" +
                    "刚体组：" + s.RigidBodyCount + " · 关节：" + s.JointCount + " · 执行器：" + s.ActuatorCount + "\n" +
                    "三维导线：" + s.WireCount + " 根";
                warningsLabel.Text = s.Warnings.Count == 0
                    ? "状态：结构与基础检查正常"
                    : "提示：\n" + string.Join("\n", s.Warnings.Select(w => "• " + w));
                warningsLabel.ForeColor = s.Warnings.Count == 0
                    ? System.Drawing.Color.FromArgb(22, 128, 70)
                    : System.Drawing.Color.FromArgb(180, 60, 20);
            }
            catch (Exception ex)
            {
                warningsLabel.Text = "校验异常：" + ex.Message;
            }
        }

        private void OnViewportMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (deleteMode || Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Alt)
            {
                ClearGhost();
                return;
            }
            var pos = e.GetPosition(viewport.Viewport);
            int tx, ty, tz;
            if (TryComputeSnapCell(pos, out tx, out ty, out tz))
                UpdateGhost(tx, ty, tz);
            else
                ClearGhost();
        }

        private void OnViewportLeftDown(object sender, MouseButtonEventArgs e)
        {
            var pos = e.GetPosition(viewport.Viewport);
            var isDelete = deleteMode || Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Alt;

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
                    e.Handled = true;
                }
                return;
            }

            int tx, ty, tz;
            if (!TryComputeSnapCell(pos, out tx, out ty, out tz)) return;
            string reason;
            if (!assembly.CanPlace(selectedType, tx, ty, tz, currentOrient, out reason))
            {
                statusLabel.Text = "无法放置：" + reason;
                return;
            }

            PushUndo();
            assembly.Place(selectedType, tx, ty, tz, currentOrient);
            if (mirrorY)
            {
                var my = ComputeMirroredY(ty, selectedType, currentOrient);
                string mirrorReason;
                if (my != ty && assembly.CanPlace(selectedType, tx, my, tz, currentOrient, out mirrorReason))
                    assembly.Place(selectedType, tx, my, tz, currentOrient);
            }
            CommitAndRefresh(false);
            statusLabel.Text = "已放置 " + BlockCatalog.Get(selectedType).Name + " @ (" + tx + ", " + ty + ", " + tz + ")";
            e.Handled = true;
        }

        private int ComputeMirroredY(int y, string type, int orient)
        {
            var d = BlockCatalog.Get(type);
            var sz = BlockOrientation.RotatedSize(orient, d.SizeX, d.SizeY, d.SizeZ);
            // Mirror across assembly center Y (default plane Y = 1.5 grid units for 3-wide chassis, or 0 for empty)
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
            hasGhost = false;
        }

        private void UpdateGhost(int x, int y, int z)
        {
            ghostX = x; ghostY = y; ghostZ = z;
            hasGhost = true;
            ghostValid = assembly.CanPlace(selectedType, x, y, z, currentOrient, out ghostReason);

            if (ghostVisual != null) viewport.Children.Remove(ghostVisual);
            ghostVisual = new ModelVisual3D();
            var probe = new BlockInstance { Id = "ghost", Type = selectedType, X = x, Y = y, Z = z, Orient = currentOrient };
            ghostVisual.Children.Add(CreateBlockVisual(probe, true, ghostValid));

            if (mirrorY && ghostValid)
            {
                var my = ComputeMirroredY(y, selectedType, currentOrient);
                string mReason;
                if (my != y)
                {
                    var mValid = assembly.CanPlace(selectedType, x, my, z, currentOrient, out mReason);
                    var mProbe = new BlockInstance { Id = "ghost_m", Type = selectedType, X = x, Y = my, Z = z, Orient = currentOrient };
                    ghostVisual.Children.Add(CreateBlockVisual(mProbe, true, mValid));
                }
            }

            viewport.Children.Add(ghostVisual);
            statusLabel.Text = ghostValid
                ? "预览：" + BlockCatalog.Get(selectedType).Name + " @ (" + x + ", " + y + ", " + z + ") · 左键放置"
                : "无法放置 @ (" + x + ", " + y + ", " + z + ")：" + ghostReason;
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

        private bool TryComputeSnapCell(Point mousePos, out int tx, out int ty, out int tz)
        {
            tx = ty = tz = 0;
            var g = assembly.GridMeters;
            var d = BlockCatalog.Get(selectedType);
            var newSz = BlockOrientation.RotatedSize(currentOrient, d.SizeX, d.SizeY, d.SizeZ);

            BlockInstance hit;
            Point3D pt;
            if (TryHitBlock(mousePos, out hit, out pt))
            {
                var hitSz = BlockAssembly.EffectiveSize(hit);
                var minX = hit.X * g; var maxX = (hit.X + hitSz[0]) * g;
                var minY = hit.Y * g; var maxY = (hit.Y + hitSz[1]) * g;
                var minZ = hit.Z * g; var maxZ = (hit.Z + hitSz[2]) * g;

                // Pick the AABB face closest to the ray hit point
                var dists = new[]
                {
                    Math.Abs(pt.X - maxX), Math.Abs(pt.X - minX),
                    Math.Abs(pt.Y - maxY), Math.Abs(pt.Y - minY),
                    Math.Abs(pt.Z - maxZ), Math.Abs(pt.Z - minZ)
                };
                var face = 0;
                for (var i = 1; i < 6; i++) if (dists[i] < dists[face]) face = i;

                var gx = (int)Math.Floor(pt.X / g);
                var gy = (int)Math.Floor(pt.Y / g);
                var gz = (int)Math.Floor(pt.Z / g);

                tx = Clamp(gx - newSz[0] / 2, hit.X - newSz[0] + 1, hit.X + hitSz[0] - 1);
                ty = Clamp(gy - newSz[1] / 2, hit.Y - newSz[1] + 1, hit.Y + hitSz[1] - 1);
                tz = Clamp(gz - newSz[2] / 2, hit.Z - newSz[2] + 1, hit.Z + hitSz[2] - 1);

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

            // Empty scene: snap to ground plane Z = 0
            if (assembly.Instances.Count == 0)
            {
                var ray = Viewport3DHelper.Point2DtoRay3D(viewport.Viewport, mousePos);
                if (ray != null && Math.Abs(ray.Direction.Z) > 1e-6)
                {
                    var t = -ray.Origin.Z / ray.Direction.Z;
                    if (t > 0)
                    {
                        var p = ray.Origin + ray.Direction * t;
                        tx = (int)Math.Floor(p.X / g) - newSz[0] / 2;
                        ty = (int)Math.Floor(p.Y / g) - newSz[1] / 2;
                        tz = 0;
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
}
