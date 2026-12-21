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
        private readonly List<DeviceDefinition> loadedModules = new List<DeviceDefinition>();

        private List<DeviceDefinition> AgentModules()
        {
            return loadedModules.Concat(plugins.Names("device").Select(registered =>
                plugins.Resolve<Func<DeviceDefinition>>("device", registered)())).ToList();
        }

        private List<Measurement> observations;
        private Diagnosis lastDiagnosis;
        private string measurementPath;
        private Action clearDiagnosis;
        private Action<string> loadMeasurement;
        private Action<Diagnosis> showDiagnosis;

        private ISolver ActiveSolver()
        {
            if (solverExtension == null) return new SpiceSolver(solverPath);
            return plugins.Resolve<Func<ISolver>>("solver", solverExtension)();
        }

        private UiButton MakeToolsButton()
        {
            var menu = Theme.Menu();
            AddMenu(menu, "恢复上次保存的版本…", Recover);
            undoAgent = menu.Items.Add("撤销 AI 修改", null, delegate { UndoAgent(); });
            undoAgent.Enabled = false;
            menu.Items.Add(new ToolStripSeparator());
            AddMenu(menu, "电气规则检查…", CheckCircuit);
            AddMenu(menu, "直流功率报告…", OpenPowerReport);
            AddMenu(menu, "交流功率与相量图…", OpenAcPowerReport);
            AddMenu(menu, "大学电路课程案例 (10 项)…", OpenCourseCases);
            AddMenu(menu, "导出高清原理图 PNG（《电路》第六版规范）…", ExportSchematicPng);
            AddMenu(menu, "生成实验报告 (Markdown)…", ExportLabReport);
            AddMenu(menu, "逻辑分析仪…", OpenLogicCapture);
            AddMenu(menu, "蒙特卡洛容差分析…", OpenMonteCarlo);
            AddMenu(menu, "连接所选模块总线…", ConnectSelectedBus);
            AddMenu(menu, "设置直流扫描…", () => OpenSimulationSettings(2));
            AddMenu(menu, "元件参数扫描…", () => RunOperatingSweep(false));
            AddMenu(menu, "温度扫描…", () => RunOperatingSweep(true));
            AddMenu(menu, "机电运行…", () => OpenMotorPlayback(null));
            AddMenu(menu, "封装当前电路…", PackDevice);
            AddMenu(menu, "放置设备文件…", OpenDevice);
            AddMenu(menu, "浏览 KiCad 符号库…", BrowseKiCadLibrary);
            AddMenu(menu, "应用 KiCad 标准符号", ApplyStandardSymbols);
            menu.Items.Add(new ToolStripSeparator());
            AddMenu(menu, "导入 SPICE 网表…", () => ImportFormat(new SpiceFormat(), "SPICE 网表 (*.cir;*.sp)|*.cir;*.sp"));
            AddMenu(menu, "导出 SPICE 网表…", () => ExportFormat(new SpiceFormat().Save, "SPICE 网表 (*.cir)|*.cir"));
            AddMenu(menu, "导出到 Multisim…", () => ExportFormat(new SpiceFormat().SaveForMultisim,
                "Multisim SPICE 网表 (*.cir)|*.cir", "electroforge-multisim.cir", "在 Multisim 中用「文件 → 打开」导入，再设置仿真"));
            AddMenu(menu, "导出 KiCad 原理图…", () => ExportFormat(new KiCadFormat().Save,
                "KiCad 原理图 (*.kicad_sch)|*.kicad_sch", "electroforge.kicad_sch", "模块已展开，需在 KiCad 中映射封装与模型"));
            AddMenu(menu, "添加照片或固件参考…", AddReference);
            AddMenu(menu, "导入三维模型…", ImportModel);
            AddMenu(menu, "工程资料…", ShowReferences);
            menu.Items.Add(new ToolStripSeparator());
            AddMenu(menu, "Agent 自动设计感光灯…", OpenAgent);
            AddMenu(menu, "插件管理中心…", OpenPluginCenter);
            AddMenu(menu, "使用插件贡献…", UsePlugin);
            toolsMenu = menu;
            return Button("工具 ▾", "tools", (sender, args) => menu.Show((Control)sender, new Point(0, ((Control)sender).Height)));
        }

        private void CheckCircuit()
        {
            var issues = ElectricalRules.Check(Snapshot(false));
            if (issues.Count == 0) { ShowMessage("电气规则检查通过"); return; }
            using (var dialog = Window("电气规则检查", 780, 440))
            {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Theme.AppBg };
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

                var grid = MakeGrid();
                grid.Dock = DockStyle.Fill;
                grid.ReadOnly = true;
                grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
                grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
                grid.Columns.Add("severity", "级别");
                grid.Columns.Add("part", "对象");
                grid.Columns.Add("message", "问题与修复建议");
                grid.Columns[0].FillWeight = 14;
                grid.Columns[1].FillWeight = 18;
                grid.Columns[2].FillWeight = 68;
                var hasMissingGround = false;
                foreach (var issue in issues)
                {
                    var isGnd = string.Equals(issue.Code, "missing_ground", StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(issue.Message) && (issue.Message.Contains("参考地") || issue.Message.Contains("GND")));
                    if (isGnd) hasMissingGround = true;
                    grid.Rows.Add(issue.Severity == "error" ? "错误" : "警告",
                        string.IsNullOrWhiteSpace(issue.Part) ? "全局电路" : issue.Part,
                        issue.Message);
                }

                Action<int> actOnRow = rowIndex =>
                {
                    if (rowIndex < 0 || rowIndex >= issues.Count) return;
                    var issue = issues[rowIndex];
                    var isGnd = string.Equals(issue.Code, "missing_ground", StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(issue.Message) && (issue.Message.Contains("参考地") || issue.Message.Contains("GND")));
                    if (isGnd)
                    {
                        dialog.Close();
                        SetStage(0);
                        AddGround();
                        return;
                    }
                    if (!string.IsNullOrEmpty(issue.Net))
                    {
                        SetStage(0);
                        view.HighlightNetwork(issue.Net);
                        dialog.Close();
                    }
                };
                grid.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs args) { actOnRow(args.RowIndex); };

                var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 6, 10, 6), BackColor = Theme.AppBg };
                actions.Controls.Add(Button("关闭", null, delegate { dialog.Close(); }));
                if (hasMissingGround)
                    actions.Controls.Add(Button("放置参考地 (GND)", "ground", delegate { dialog.Close(); SetStage(0); AddGround(); }, true));
                actions.Controls.Add(Button("定位所选问题", "search", delegate
                {
                    var idx = grid.CurrentRow != null ? grid.CurrentRow.Index : 0;
                    actOnRow(idx);
                }));

                layout.Controls.Add(grid, 0, 0);
                layout.Controls.Add(actions, 0, 1);
                dialog.Controls.Add(layout);
                dialog.ShowDialog(this);
            }
        }

        private void AddMenu(ContextMenuStrip menu, string text, Action action)
        {
            AddMenu(menu.Items, text, action);
        }

        private ToolStripMenuItem AddMenu(ToolStripItemCollection items, string text, Action action, Keys shortcut = Keys.None, bool enabled = true)
        {
            var command = new ToolStripMenuItem(text) { Enabled = enabled };
            if (shortcut != Keys.None) command.ShortcutKeyDisplayString = new KeysConverter().ConvertToString(shortcut);
            command.Click += delegate
            {
                try { action(); }
                catch (Exception error) { ShowMessage(error.Message, true); }
            };
            items.Add(command);
            return command;
        }

        private void ChangeSchematic(Func<Project> operation)
        {
            try { ApplySchematic(operation()); }
            catch (Exception error) { ShowMessage(error.Message, true); RefreshConnections(); }
        }

        private void ApplySchematic(Project next, bool fromForge = false, bool positionsOnly = false)
        {
            Circuit.Validate(next, false);
            if (!fromForge && !positionsOnly && next.Blocks != null && next.Blocks.CircuitLinks != null)
                next.Blocks = BlockCircuitSync.SyncFromProject(next);
            var previous = schematicHistoryChange ? null : Snapshot();
            loading = true;
            try
            {
                project = next;
                if (positionsOnly && circuit.Rows.Count == next.Parts.Count)
                {
                    for (var i = 0; i < next.Parts.Count; i++)
                        circuit.Rows[i].Tag = next.Parts[i];
                }
                else
                {
                    circuit.SuspendLayout();
                    try
                    {
                        circuit.Rows.Clear();
                        foreach (var part in next.Parts) AddRow(part);
                    }
                    finally { circuit.ResumeLayout(false); }
                    UpdateTerminalCells(next);
                }
                view.Project = next;
            }
            finally { loading = false; }
            if (previous != null) RememberSchematic(previous, next);
            schematicHistoryChange = true;
            try { Changed(positionsOnly); }
            finally { schematicHistoryChange = false; }
            // A synchronous echo of a Forge edit would reset its camera and undo stacks.
            if (fromForge) modelStale = false;
            else if (tabs.SelectedTab == modelTab) Refresh3D();
        }

        private void MoveOnSchematic(Dictionary<string, PointF> positions)
        {
            try
            {
                var next = Snapshot();
                foreach (var position in positions)
                {
                    var id = position.Key;
                    var x = position.Value.X;
                    var y = position.Value.Y;
                    var part = next.Parts.Find(item => item.Id == id);
                    var ground = (next.Grounds ?? new List<GroundSymbol>()).Find(item => item.Id == id);
                    var junction = (next.Junctions ?? new List<WireJunction>()).Find(item => item.Id == id);
                    var device = (next.Devices ?? new List<DeviceInstance>()).Find(item => item.Id == id);
                    var scope = (next.Oscilloscopes ?? new List<SchematicInstrument>()).Find(item => item.Id == id);
                    if (part != null) { part.X = x; part.Y = y; }
                    if (ground != null) { ground.X = x; ground.Y = y; }
                    if (junction != null) { junction.X = x; junction.Y = y; }
                    if (device != null) { device.X = x; device.Y = y; }
                    if (scope != null) { scope.X = x; scope.Y = y; }
                }
                ApplySchematic(next, false, true);
            }
            catch (Exception error) { ShowMessage(error.Message, true); RefreshConnections(); }
        }

        private void EditOnSchematic(string id)
        {
            try
            {
                var row = circuit.Rows.Cast<DataGridViewRow>().FirstOrDefault(item => ((Part)item.Tag).Id == id);
                if (row != null)
                {
                    if (((Part)row.Tag).Kind == Circuit.Sine)
                    {
                        var draft = Snapshot();
                        var sine = draft.Parts.Single(item => item.Id == id);
                        var rms = Math.Abs(sine.Value) / Math.Sqrt(2);
                        var setting = Ask("正弦交流源 " + sine.Designator,
                            "有效值约 " + rms.ToString("G5", CultureInfo.InvariantCulture) + " Vrms（峰值 = √2 × 有效值）。频率与初相位参与真实 ngspice 求解。", new[] {
                            Tuple.Create("峰值 (Vpk)", Circuit.Number(sine.Value)),
                            Tuple.Create("频率 (Hz)", Circuit.Number(sine.EffectiveFrequencyHz)),
                            Tuple.Create("初相位 (°)", Circuit.Number(sine.PhaseDegrees))
                        });
                        if (setting == null) return;
                        sine.Value = double.Parse(setting[0], CultureInfo.InvariantCulture);
                        sine.FrequencyHz = double.Parse(setting[1], CultureInfo.InvariantCulture);
                        sine.PhaseDegrees = double.Parse(setting[2], CultureInfo.InvariantCulture);
                        ApplySchematic(draft);
                        return;
                    }
                    var componentDraft = Snapshot();
                    var part = componentDraft.Parts.Single(item => item.Id == id);
                    double value = part.Value;
                    var hint = Circuit.Label(part.Kind);
                    if (componentDraft.Blocks != null && componentDraft.Blocks.CircuitLinks != null)
                    {
                        var owner = componentDraft.Blocks.Instances.Find(b => {
                            string[] ids;
                            return BlockPowerTopology.IsPowerSource(b.Type) &&
                                componentDraft.Blocks.CircuitLinks.TryGetValue(b.Id, out ids) && ids.Length == 2 && ids[1] == id;
                        });
                        if (owner != null) hint = owner.Designator + " 的串联内阻 · 与 3D 电源属性同步";
                    }
                    var componentSetting = Ask("编辑元件 " + part.Designator, hint, new[] {
                        Tuple.Create("数值 (" + Circuit.Unit(part.Kind) + ")", Circuit.Number(part.Value))
                    }, delegate(string input) {
                        if (!double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                            !Circuit.Finite(value))
                            return part.Designator + " 请输入有效数字，例如 1000 或 1e3，无需填写单位。";
                        if (part.Kind == Circuit.Resistor && value <= 0)
                            return part.Designator + " 的电阻必须大于 0 Ω。";
                        return null;
                    });
                    if (componentSetting == null) return;
                    if (value == part.Value) return;
                    part.Value = value;
                    ApplySchematic(componentDraft);
                    return;
                }
                var next = Snapshot();
                if ((next.Oscilloscopes ?? new List<SchematicInstrument>()).Any(item => item.Id == id))
                {
                    OpenInstrumentPanel(id);
                    return;
                }
                var device = (next.Devices ?? new List<DeviceInstance>()).Single(item => item.Id == id);
                var netFields = new[] { Tuple.Create("端口 " + string.Join(", ", device.Definition.Ports), string.Join(",", device.Nets)) };
                var fields = netFields.Concat(device.Definition.Parts.Select(part =>
                {
                    var existing = (device.Overrides ?? new List<DeviceParameter>()).FirstOrDefault(parameter => parameter.PartId == part.Id);
                    return Tuple.Create(part.Designator + " (" + Circuit.Unit(part.Kind) + ")", existing == null ? "" : Circuit.Number(existing.Value));
                })).ToArray();
                var edited = Ask("编辑设备 " + device.Name, "输入端口对应的网络名。元件参数留空时沿用设备定义。", fields);
                if (edited == null) return;
                var updatedNets = SplitValues(edited[0]).ToList();
                if (updatedNets.Count != device.Nets.Count) throw new InvalidDataException("请按顺序填写所有设备端口。");
                if (next.Wires != null)
                    for (var index = 0; index < updatedNets.Count; index++)
                    {
                        if (Circuit.Net(updatedNets[index]) == Circuit.Net(device.Nets[index])) continue;
                        var terminal = new SchematicTerminal(device.Id, index);
                        next.Wires.RemoveAll(wire => wire.From.Equals(terminal) || wire.To.Equals(terminal));
                    }
                device.Nets = updatedNets;
                device.Overrides = device.Definition.Parts.Select((part, index) => new { part, raw = edited[index + 1] })
                    .Where(item => !string.IsNullOrWhiteSpace(item.raw))
                    .Select(item => new DeviceParameter { PartId = item.part.Id, Value = double.Parse(item.raw, CultureInfo.InvariantCulture) }).ToList();
                ApplySchematic(next);
            }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }

        private void PackDevice()
        {
            var source = Snapshot();
            var available = Devices.Expand(source).SelectMany(part => new[] { part.Positive, part.Negative }).Distinct().ToArray();
            if (available.Length < 2) throw new InvalidDataException("需要先搭建电路。");
            var reply = Ask("封装设备", "用逗号列出向外公开的网络。其余网络会在实例化时隔离。",
                new[] { Tuple.Create("端口网络", string.Join(",", available.Take(4))) });
            if (reply == null) return;
            var definition = Devices.Pack(source, SplitValues(reply[0]));
            ResolveAssets(definition.References, path);
            using (var dialog = new SaveFileDialog { Filter = "ElectroForge 设备 (*.efdevice)|*.efdevice", DefaultExt = "efdevice" })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    Devices.Save(dialog.FileName, definition);
                    ShowMessage("设备已封装 · " + definition.Ports.Count + " 个可复用端口");
                }
        }

        private void OpenDevice() { OpenDevice(null); }

        private void OpenDevice(PointF? position)
        {
            using (var dialog = new OpenFileDialog { Filter = "ElectroForge 设备 (*.efdevice)|*.efdevice" })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    var definition = Devices.Load(dialog.FileName);
                    ResolveAssets(definition.References, dialog.FileName);
                    loadedModules.RemoveAll(item => string.Equals(item.Id, definition.Id, StringComparison.OrdinalIgnoreCase));
                    loadedModules.Add(definition);
                    PlaceDevice(definition, position);
                }
        }

        private void PlaceDevice(DeviceDefinition definition, PointF? position = null)
        {
            Devices.Validate(definition);
            var reply = Ask("放置 " + definition.Name, "按端口顺序填写逗号分隔的目标网络。整行留空可先放置，再从原理图接线。",
                new[] { Tuple.Create("端口 " + string.Join(", ", definition.Ports), "") });
            if (reply == null) return;
            var next = Snapshot();
            var instance = Devices.Instantiate(next, definition, string.IsNullOrWhiteSpace(reply[0]) ? null : SplitValues(reply[0]));
            if (position.HasValue)
            {
                instance.X = position.Value.X;
                instance.Y = position.Value.Y;
            }
            ApplySchematic(next);
            tabs.SelectedIndex = 0;
            ShowMessage("已放置 " + instance.Name + " · " + definition.Name + "，双击可编辑端口与参数。");
        }

        private static string[] SplitValues(string text)
        {
            return text.Split(',').Select(field => field.Trim()).ToArray();
        }

        private void ImportFormat(IProjectFormat format, string filter)
        {
            using (var dialog = new OpenFileDialog { Filter = filter })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    var imported = format.Open(dialog.FileName);
                    Circuit.Validate(imported, false);
                    Replace(imported, null);
                }
        }

        private void ExportFormat(Action<string, Project> save, string filter = "格式文件 (*.*)|*.*",
            string fileName = "electroforge.cir", string nextStep = null)
        {
            using (var dialog = new SaveFileDialog { Filter = filter, FileName = fileName })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    save(dialog.FileName, Snapshot());
                    ShowMessage("已导出 " + Path.GetFileName(dialog.FileName) + (nextStep == null ? "" : " · " + nextStep));
                }
        }

        private void AddReference()
        {
            using (var dialog = new OpenFileDialog { Filter = "照片 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|固件或其他资料 (*.*)|*.*" })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    var kind = dialog.FilterIndex == 1 ? "photo" : "firmware";
                    Reference(kind, dialog.FileName);
                    if (kind == "photo") PreviewPhoto(dialog.FileName);
                }
        }

        private void Reference(string kind, string file)
        {
            var next = Snapshot();
            if (next.References == null) next.References = new List<AssetReference>();
            if (kind == "measurement") next.References.RemoveAll(item => item.Kind == kind);
            if (!next.References.Any(item => item.Kind == kind && item.Uri == file))
                next.References.Add(new AssetReference { Kind = kind, Uri = file });
            Circuit.Validate(next, false);
            project.References = next.References;
            Changed();
            ShowMessage("已关联 " + Path.GetFileName(file));
        }

        private void ShowReferences()
        {
            var next = Snapshot();
            var assets = (next.References ?? new List<AssetReference>()).Concat(
                (next.Devices ?? new List<DeviceInstance>()).SelectMany(item => item.Definition.References ?? new List<AssetReference>())).ToList();
            if (assets.Count == 0) { ShowMessage("此工程还没有关联资料。"); return; }
            var labels = assets.Select(item => item.Kind + " · " + item.Uri).ToArray();
            var selected = Choose("工程资料", labels);
            if (selected < 0) return;
            var asset = assets[selected];
            var file = ResolveAsset(asset.Uri, path);
            if (asset.Kind == "photo") PreviewPhoto(file);
            else if (asset.Kind == "model3d") OpenModel(file);
            else ShowMessage(file);
        }

        private static string ResolveAsset(string asset, string document)
        {
            if (Path.IsPathRooted(asset)) return Path.GetFullPath(asset);
            var folder = document == null ? AppDomain.CurrentDomain.BaseDirectory : Path.GetDirectoryName(Path.GetFullPath(document));
            return Path.GetFullPath(Path.Combine(folder, asset));
        }

        private static void ResolveAssets(List<AssetReference> assets, string document)
        {
            foreach (var item in assets ?? new List<AssetReference>()) item.Uri = ResolveAsset(item.Uri, document);
        }

        private void RestoreMeasurement()
        {
            observations = null;
            measurementPath = null;
            clearDiagnosis();
            var reference = (project.References ?? new List<AssetReference>()).LastOrDefault(item => item.Kind == "measurement");
            if (reference != null) loadMeasurement(reference.Uri);
        }

        private void PreviewPhoto(string path)
        {
            if (new FileInfo(path).Length > 20 * 1024 * 1024) throw new InvalidDataException("照片不得超过 20 MiB。");
            using (var original = Image.FromFile(path))
            {
                if ((long)original.Width * original.Height > 25000000) throw new InvalidDataException("照片像素超过 2500 万。");
                using (var image = new Bitmap(original))
                using (var dialog = Window("照片参考 · " + Path.GetFileName(path), 740, 520))
                {
                    dialog.Controls.Add(new PictureBox { Image = image, SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill });
                    dialog.ShowDialog(this);
                }
            }
        }

        private void EnsureModelView()
        {
            if (modelView != null) return;
            modelView = new Preview3D();
            modelView.MechanicalChanged += world =>
            {
                project.Mechanical = world;
                Changed();
            };
            modelView.BlocksChanged += (blocks, preserveCircuit, restore) =>
            {
                if (preserveCircuit)
                {
                    project.Blocks = blocks;
                    dirty = true;
                    revision++;
                    UpdateAgentActions();
                    Text = "ElectroForge · " + name.Text.Trim() + " *";
                    RefreshChrome();
                    return Snapshot(false);
                }
                var next = Snapshot(false);
                if (restore != null)
                {
                    var prior = ProjectStore.Copy(restore);
                    next.Parts = prior.Parts;
                    next.Wires = prior.Wires;
                    next.Grounds = prior.Grounds;
                    next.Junctions = prior.Junctions;
                    next.BenchmarkKey = prior.BenchmarkKey;
                    next.BenchmarkRuleVersion = prior.BenchmarkRuleVersion;
                }
                else
                {
                    if (blocks.CircuitLinks == null)
                    {
                        next.BenchmarkKey = null;
                        next.BenchmarkRuleVersion = 0;
                    }
                    int nets;
                    BlockCircuitSync.SyncToProject(blocks, next, out nets);
                }
                next.Blocks = blocks;
                ApplySchematic(next, true);
                return next;
            };
            modelView.SyncSchematicRequested += blocks =>
            {
                var next = Snapshot();
                var before = Json.ToString(next);
                int nets;
                BlockCircuitSync.SyncToProject(blocks, next, out nets);
                next.Blocks = blocks;
                if (Json.ToString(next) != before) ApplySchematic(next, true);
                return next;
            };
            modelView.ForgeStateChanged += delegate
            {
                RefreshChrome();
                RefreshWorkflowGuide();
            };
            modelView.GlobalShortcutRequested += keyData => HandleGlobalShortcut(keyData);
            modelView.LoadCarRequested += delegate
            {
                if (!CanReplace()) return;
                var car = MechanicalBuilder.AssembleDualMotorCar();
                SetProject(car, null);
                tabs.SelectedTab = modelTab;
                modelStale = true;
                Refresh3D();
                ShowMessage("已载入双电机差速电动小车 · 可在右侧手动编辑三维部件或点击「运行机电仿真」");
            };
            modelTab.Controls.Add(modelView);
        }

        private void Refresh3D()
        {
            try
            {
                EnsureModelView();
                if (modelStale) { modelView.Render(Snapshot()); modelStale = false; }
            }
            catch (Exception error) { ShowMessage("三维预览失败 · " + error.Message, true); }
        }

        private void OpenModel(string file)
        {
            tabs.SelectedTab = modelTab;
            Refresh3D();
            if (modelView == null) throw new InvalidOperationException("三维视图初始化失败。");
            modelView.Import(file);
        }

        private void ImportModel()
        {
            using (var dialog = new OpenFileDialog { Filter = "三维模型 (*.obj;*.stl)|*.obj;*.stl" })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    OpenModel(dialog.FileName);
                    Reference("model3d", dialog.FileName);
                }
        }

        private Panel CreateDiagnosisPanel()
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1,
                Padding = new Padding(14, 10, 14, 10), BackColor = Theme.Surface };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 57));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 43));
            var status = new IconLabel { Dock = DockStyle.Fill, AutoSize = false, Icon = "info", Text = "导入含信号、单位和测量容差的 CSV。",
                ForeColor = Theme.Muted };
            var detail = new UiTextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.SurfaceAlt, ForeColor = Theme.InkSoft, Font = Theme.Small, AccessibleName = "测量残差和诊断依据" };
            var table = MakeGrid();
            table.ReadOnly = true;
            table.Columns.Add("case", "基准或故障候选");
            table.Columns.Add("score", "标准化残差");
            table.Columns.Add("note", "运行状态");
            table.CurrentCellChanged += delegate
            {
                if (table.CurrentRow == null || lastDiagnosis == null) return;
                var entry = table.CurrentRow.Tag as FaultResult;
                if (entry == null) return;
                var rows = (entry.Residuals ?? new List<Residual>()).Take(100).Select(value =>
                    string.Format(CultureInfo.CurrentCulture, "{0} · 测量 {1:G6} {2} · 仿真 {3:G6} {2} · 标准化残差 {4:G5}",
                        value.Measurement.Signal, value.Measurement.Value, value.Measurement.Unit, value.Simulated, value.Error));
                detail.Text = lastDiagnosis.Interpretation + Environment.NewLine +
                    (entry.Error ?? string.Join(Environment.NewLine, rows));
            };

            var example = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "examples", "monitor.csv");
            Func<string> sourceLabel = () => Path.GetFileName(measurementPath) +
                (string.Equals(measurementPath, example, StringComparison.OrdinalIgnoreCase) ? " · 合成示例" : "");
            UiButton diagnoseBtn = null;
            UiButton exportDiagBtn = null;
            Action updateDiagnosisButtons = () =>
            {
                if (diagnoseBtn != null) diagnoseBtn.Enabled = observations != null;
                if (exportDiagBtn != null) exportDiagBtn.Enabled = lastDiagnosis != null;
            };
            clearDiagnosis = delegate
            {
                lastDiagnosis = null;
                table.Rows.Clear();
                detail.Clear();
                status.Text = observations == null
                    ? "尚未载入测量数据 · 请先点击「导入 CSV…」或「试用示例数据」"
                    : (string.Equals(measurementPath, example, StringComparison.OrdinalIgnoreCase) ? "[示例数据] " : "[用户实测] ") +
                      sourceLabel() + " · " + observations.Count + " 条数据（可点击「开始诊断」）";
                updateDiagnosisButtons();
            };
            loadMeasurement = asset =>
            {
                try
                {
                    var file = ResolveAsset(asset, path);
                    observations = Measurements.Load(file);
                    measurementPath = file;
                    clearDiagnosis();
                }
                catch (Exception error) { status.Text = "测量资料读取失败 · " + error.Message; updateDiagnosisButtons(); }
            };
            showDiagnosis = report =>
            {
                lastDiagnosis = report;
                table.Rows.Clear();
                foreach (var result in new[] { report.Baseline }.Concat(report.Candidates))
                {
                    var index = table.Rows.Add(result.Candidate, result.Score.HasValue ? result.Score.Value.ToString("G5") : "—",
                        result.Error ?? "已求解");
                    table.Rows[index].Tag = result;
                }
                if (table.Rows.Count > 1) table.CurrentCell = table.Rows[1].Cells[0];
                var scored = report.Candidates.Where(c => c.Score.HasValue).OrderBy(c => c.Score.Value).ToList();
                var tiedTop = scored.Count > 1
                    ? scored.Count(c => Math.Abs(c.Score.Value - scored[0].Score.Value) <= Math.Max(1e-6, Math.Abs(scored[0].Score.Value) * 1e-4))
                    : 0;
                var dataTag = string.Equals(measurementPath, example, StringComparison.OrdinalIgnoreCase) ? "[示例数据] " : "[用户实测] ";
                status.Text = tiedTop > 1
                    ? "⚠ " + dataTag + "发现 " + tiedTop + " 个并列候选（残差相同，无法仅凭当前测点唯一定位，请补充测量）· 共 " + report.Candidates.Count + " 项"
                    : dataTag + "诊断完成 · " + report.Candidates.Count + " 个候选 · " + sourceLabel();
                updateDiagnosisButtons();
            };
            Action<string> associate = file =>
            {
                loadMeasurement(file);
                if (measurementPath == file) Reference("measurement", file);
            };
            var bar = Toolbar();
            bar.Controls.Add(Button("导入 CSV…", "import", delegate
            {
                using (var dialog = new OpenFileDialog { Filter = "CSV 文件 (*.csv)|*.csv" })
                    if (dialog.ShowDialog(this) == DialogResult.OK) associate(dialog.FileName);
            }, true));
            bar.Controls.Add(Button("试用示例数据", "folder", delegate
            {
                associate(example);
            }));
            diagnoseBtn = Button("开始诊断", "diagnose", async delegate
            {
                if (observations == null) { status.Text = "尚未载入测量数据 · 请先导入 CSV 或试用示例数据。"; return; }
                bar.Enabled = false;
                table.Rows.Clear();
                lastDiagnosis = null;
                try
                {
                    var project = Snapshot();
                    var benchmark = ActiveSolver();
                    var inputs = observations;
                    var checkedRevision = revision;
                    status.Text = "正在比较正常基准和电阻故障候选…";
                    var report = await Task.Run(() => Measurements.Evaluate(benchmark, project, inputs));
                    if (IsDisposed) return;
                    if (checkedRevision != revision) return;
                    showDiagnosis(report);
                }
                catch (Exception error) { if (!IsDisposed) status.Text = error.Message; }
                finally { if (!IsDisposed) { bar.Enabled = true; updateDiagnosisButtons(); } }
            });
            diagnoseBtn.Enabled = false;
            bar.Controls.Add(diagnoseBtn);
            exportDiagBtn = Button("导出报告…", "export", delegate
            {
                if (lastDiagnosis == null) return;
                using (var dialog = new SaveFileDialog { Filter = "JSON 文件 (*.json)|*.json", FileName = "diagnosis.json" })
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        try { Json.Save(dialog.FileName, lastDiagnosis); }
                        catch (Exception error) { status.Text = error.Message; }
                    }
            });
            exportDiagBtn.Enabled = false;
            bar.Controls.Add(exportDiagBtn);
            clearDiagnosis();
            panel.Controls.Add(bar, 0, 0);
            panel.Controls.Add(status, 0, 1);
            panel.Controls.Add(table, 0, 2);
            panel.Controls.Add(detail, 0, 3);
            return panel;
        }

        private void OpenAgent()
        {
            using (var dialog = new AgentWindow(ActiveSolver()))
                if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Approved != null)
                    Replace(dialog.Approved, null);
        }

        private void LoadPlugin()
        {
            using (var dialog = new OpenFileDialog { Filter = "本地插件 DLL (*.dll)|*.dll" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var approval = MessageBox.Show(this, "插件会在 ElectroForge 进程中执行。只加载你信任的本地代码。\n" +
                    Path.GetFileName(dialog.FileName), "加载本地插件", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
                if (approval == DialogResult.OK) ShowMessage("已加载插件 " + plugins.Load(dialog.FileName));
            }
        }

        private void DisablePlugin(string id)
        {
            if (!plugins.Remove(id)) return;
            if (solverExtension != null && solverExtension.StartsWith(id + ":", StringComparison.Ordinal))
                SelectSolver(null);
            ShowMessage("已禁用 " + id);
        }

        private void UsePlugin()
        {
            var kinds = new[] { "solver", "environment", "device", "agent", "format", "view" };
            var types = new[] { "求解器", "环境模型", "设备和元件库", "Agent 工具", "文件格式", "工程视图" };
            var choice = Choose("选择插件能力", types);
            if (choice < 0) return;
            var kind = kinds[choice];
            var entries = plugins.Names(kind);
            var entry = Choose(types[choice], entries);
            if (entry < 0) return;
            var name = entries[entry];
            switch (kind)
            {
                case "solver":
                    SelectSolver(name);
                    break;
                case "environment":
                    var update = plugins.Resolve<Func<Conditions, Conditions>>(kind, name)(Snapshot().Environment);
                    update.Validate();
                    light.Value = (decimal)update.Lux;
                    temp.Value = (decimal)update.TempC;
                    ShowMessage("已应用插件工况 " + name);
                    break;
                case "device":
                    PlaceDevice(plugins.Resolve<Func<DeviceDefinition>>(kind, name)());
                    break;
                case "agent":
                    using (var dialog = Window("Agent 工具 · " + name, 530, 330))
                    {
                        dialog.Controls.Add(new TextBox { Text = plugins.Resolve<Func<Project, string, string>>(kind, name)(Snapshot(), "{}"),
                            Dock = DockStyle.Fill, ReadOnly = true, Multiline = true });
                        dialog.ShowDialog(this);
                    }
                    break;
                case "format":
                    var format = plugins.Resolve<IProjectFormat>(kind, name);
                    var direction = Choose("格式操作", new[] { "导入", "导出" });
                    if (direction == 0) ImportFormat(format, "格式文件 (*.*)|*.*");
                    else if (direction == 1) ExportFormat(format.Save);
                    break;
                case "view":
                    using (var dialog = Window("插件视图 · " + name, 570, 400))
                    {
                        var rendered = plugins.Resolve<Func<Project, PluginView>>(kind, name)(Snapshot());
                        var rows = new ListBox { Dock = DockStyle.Fill };
                        if (rendered.Rows != null) rows.Items.AddRange(rendered.Rows.ToArray());
                        dialog.Controls.Add(rows);
                        if (rendered.X != null && rendered.Y != null && rendered.X.Count > 1 && rendered.X.Count == rendered.Y.Count &&
                            rendered.X.All(Circuit.Finite) && rendered.Y.All(Circuit.Finite) &&
                            rendered.X[0] >= 0 && rendered.X[rendered.X.Count - 1] > 0)
                        {
                            var graph = new Waveform { Dock = DockStyle.Bottom, Height = 220 };
                            graph.SetAxis(rendered.XLabel ?? "数据点");
                            graph.SetSignal(rendered.X, new Signal { Values = rendered.Y, Unit = rendered.YUnit ?? "" });
                            dialog.Controls.Add(graph);
                        }
                        dialog.ShowDialog(this);
                    }
                    break;
            }
        }

        internal static Form Window(string title, int width, int height)
        {
            var form = new Form { Text = title, StartPosition = FormStartPosition.CenterParent, Width = width, Height = height,
                Font = Theme.Body, BackColor = Theme.Surface, ForeColor = Theme.Ink, ShowInTaskbar = false, MinimizeBox = false,
                AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96, 96) };
            Theme.ApplyDarkTitleBar(form);
            return form;
        }

        private int Choose(string title, string[] choices)
        {
            if (choices.Length == 0) { ShowMessage("暂无可用插件贡献，先加载插件 DLL。"); return -1; }
            using (var dialog = Window(title, 480, 160))
            {
                dialog.Padding = new Padding(16);
                var selector = Picker(choices);
                selector.Dock = DockStyle.Top;
                var confirm = Button("确定", delegate { dialog.DialogResult = DialogResult.OK; }, true);
                confirm.Dock = DockStyle.Bottom;
                dialog.Controls.Add(selector);
                dialog.Controls.Add(confirm);
                dialog.AcceptButton = confirm;
                return dialog.ShowDialog(this) == DialogResult.OK ? selector.SelectedIndex : -1;
            }
        }

        private string[] Ask(string title, string hint, Tuple<string, string>[] fields,
            Func<string, string> validateFirst = null)
        {
            using (var dialog = Window(title, 590, Math.Min(570, 198 + fields.Length * 38)))
            {
                dialog.Padding = new Padding(16);
                var inputs = new List<TextBox>();
                var rows = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(0, 8, 0, 8) };
                rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
                rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
                foreach (var item in fields)
                {
                    rows.Controls.Add(BarLabel(item.Item1));
                    var entry = new UiTextBox { Text = item.Item2, Dock = DockStyle.Top, Margin = new Padding(0, 5, 0, 5), AccessibleName = item.Item1 };
                    rows.Controls.Add(entry);
                    inputs.Add(entry);
                }
                var message = new IconLabel { Text = hint, Icon = "info", Dock = DockStyle.Top, Height = 34,
                    AutoSize = false, ForeColor = Theme.Muted, Font = Theme.Small };
                var confirm = Button("确定", delegate {
                    var error = validateFirst == null ? null : validateFirst(inputs[0].Text);
                    if (error != null)
                    {
                        message.Text = error;
                        message.ForeColor = Theme.Danger;
                        message.Invalidate();
                        inputs[0].AccessibleDescription = error;
                        inputs[0].Focus();
                        inputs[0].SelectAll();
                        return;
                    }
                    dialog.DialogResult = DialogResult.OK;
                }, true);
                confirm.Dock = DockStyle.Bottom;
                dialog.Controls.Add(rows);
                dialog.Controls.Add(confirm);
                dialog.Controls.Add(message);
                dialog.AcceptButton = confirm;
                return dialog.ShowDialog(this) == DialogResult.OK ? inputs.Select(input => input.Text).ToArray() : null;
            }
        }
    }
}
