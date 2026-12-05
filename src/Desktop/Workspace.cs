using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace : Form
    {
        internal static readonly Color Ink = Color.FromArgb(22, 37, 60);
        internal static readonly Color Muted = Color.FromArgb(72, 91, 115);
        internal static readonly Color Accent = Color.FromArgb(39, 91, 204);
        internal static readonly Color Paper = Color.FromArgb(239, 244, 251);

        private readonly TextBox name = new TextBox { AccessibleName = "工程名称", Dock = DockStyle.Fill };
        private readonly DataGridView circuit = MakeGrid();
        private readonly ComboBox examples = Picker(Samples.Names);
        private readonly ComboBox kinds = Picker(Circuit.Kinds.Select(Circuit.Label).ToArray());
        private readonly ComboBox analysis = Picker("直流工作点", "瞬态", "直流扫描");
        private readonly NumericUpDown duration = TimeBox("仿真时长（毫秒）", 5);
        private readonly NumericUpDown interval = TimeBox("采样步长（毫秒）", 0.01M);
        private readonly Label message = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(16, 0, 0, 0), AutoEllipsis = true };
        private readonly SchematicEditor view = new SchematicEditor();
        private readonly Results results = new Results();
        private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        private readonly FlowLayoutPanel actions = Toolbar();
        private readonly string solverPath = SpiceSolver.Find();
        private readonly PluginRegistry plugins = new PluginRegistry();
        private readonly CheckBox live = new CheckBox { Text = "实时", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
        private readonly Timer rerun = new Timer { Interval = 350 };
        private readonly NumericUpDown light = new NumericUpDown { AccessibleName = "光照", Maximum = 10000000, Width = 91, Value = 300 };
        private readonly NumericUpDown temp = new NumericUpDown { AccessibleName = "温度", Minimum = -100, Maximum = 250, DecimalPlaces = 1, Width = 75, Value = 27 };
        private readonly TabPage modelTab = new TabPage("三维预览");
        private Preview3D modelView;
        private bool modelStale = true;
        private string solverExtension;
        private int revision;
        private Project project;
        private string path;
        private bool dirty;
        private bool loading;
        private bool running;
        private readonly ProjectAgentPanel agentPanel = new ProjectAgentPanel();
        private Project beforeAgent;
        private int agentAppliedRevision;
        private ToolStripItem undoAgent;

        internal Workspace()
        {
            Text = "ElectroForge";
            AccessibleName = "ElectroForge 中文电路工作台";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(1050, 650);
            Size = new Size(1260, 805);
            BackColor = Paper;
            ForeColor = Ink;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            KeyPreview = true;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Paper };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            Controls.Add(root);
            root.Controls.Add(Header(), 0, 0);

            actions.Padding = new Padding(13, 8, 0, 0);
            actions.Controls.AddRange(new Control[] {
                Button("新建", delegate { Replace(Project.Create("未命名工程"), null); }),
                Button("打开…", delegate { Open(); }),
                Button("保存", delegate { Save(); }),
                BarLabel("示例"), examples, Button("载入示例", delegate { OpenSample(); }),
                BarLabel("分析"), analysis, Button("运行仿真", async delegate { await Run(true); }, true),
                live, MakeToolsButton(), Button("AI 工程助手", delegate { ToggleAgent(); })
            });
            root.Controls.Add(actions, 0, 1);

            var connections = new TabPage("原理图") { BackColor = Color.White, Padding = new Padding(0) };
            connections.Controls.Add(view);
            var simulationTab = new TabPage("仿真结果") { BackColor = Color.White };
            simulationTab.Controls.Add(results);
            tabs.TabPages.Add(connections);
            tabs.TabPages.Add(modelTab);
            var properties = new TabPage("元件参数") { BackColor = Color.White };
            properties.Controls.Add(Editor());
            details.TabPages.Add(properties);
            details.TabPages.Add(simulationTab);
            details.TabPages.Add(CreateDiagnosisTab());
            tabs.SelectedIndexChanged += delegate
            {
                if (tabs.SelectedTab == modelTab) Refresh3D();
            };
            root.Controls.Add(Workbench(), 0, 2);
            root.Controls.Add(message, 0, 3);

            agentPanel.ReadProject = Snapshot;
            agentPanel.Solver = ActiveSolver;
            agentPanel.ReadMeasurements = () => observations == null ? null : observations.ToList();
            agentPanel.Revision = () => revision;
            agentPanel.Analysis = CurrentAnalysis;
            agentPanel.UseResult = ApplyAgentResult;
            SetProject(Samples.Create(Samples.Divider), null);
            name.TextChanged += delegate { Changed(); RefreshExplorer(); };
            circuit.CellEndEdit += delegate { Changed(); RefreshConnections(); };
            duration.ValueChanged += delegate { Changed(); };
            interval.ValueChanged += delegate { Changed(); };
            light.ValueChanged += delegate { Changed(); };
            temp.ValueChanged += delegate { Changed(); };
            analysis.SelectedIndexChanged += delegate
            {
                UpdateTiming();
                if (!loading) Changed();
            };
            live.CheckedChanged += delegate { if (live.Checked) ScheduleSimulation(); else rerun.Stop(); };
            rerun.Tick += async delegate
            {
                if (running) return;
                rerun.Stop();
                if (live.Checked) await Run(false);
            };
            view.Wire += (from, to) => ChangeSchematic(() => Devices.Join(Snapshot(), from, to));
            view.Disconnect += (id, terminal) => ChangeSchematic(() => Devices.Disconnect(Snapshot(), id, terminal));
            view.Mirror += id => ChangeSchematic(() =>
            {
                var next = Snapshot();
                var part = next.Parts.Single(item => item.Id == id);
                part.Mirrored = !LayoutItem.IsMirrored(part);
                return next;
            });
            view.Probe += async net =>
            {
                if (Circuit.Net(net) == "0") { ShowMessage("网络 0 · 参考电压 0 V"); return; }
                if (!results.Probe(net)) await Run(true);
                if (results.Probe(net)) details.SelectedIndex = 1;
            };
            view.MovePart += MoveOnSchematic;
            view.Edit += EditOnSchematic;
            FormClosed += delegate { rerun.Dispose(); };
            FormClosing += delegate(object _, FormClosingEventArgs e) { if (running || agentPanel.Running || !CanReplace()) e.Cancel = true; };
            KeyDown += async delegate(object _, KeyEventArgs e)
            {
                if (running) return;
                if (e.KeyCode == Keys.F5) { e.SuppressKeyPress = true; await Run(true); }
                else if (e.Control && e.KeyCode == Keys.S) { e.SuppressKeyPress = true; Save(); }
                else if (e.Control && e.KeyCode == Keys.O) { e.SuppressKeyPress = true; Open(); }
                else if (e.Control && e.KeyCode == Keys.K) { e.SuppressKeyPress = true; ToggleAgent(); }
            };
        }

        private Control Header()
        {
            var bar = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Ink };
            var wordmark = new Label { Text = "ElectroForge", Left = 17, Top = 6, AutoSize = true, ForeColor = Color.White,
                Font = new Font("Segoe UI", 15f, FontStyle.Bold) };
            var description = new Label { Text = "电路工作台", Left = 150, Top = 11, AutoSize = true,
                ForeColor = Color.FromArgb(157, 213, 202), Font = new Font("Microsoft YaHei UI", 9f) };
            bar.Controls.AddRange(new Control[] { wordmark, description });
            return bar;
        }

        private Control Editor()
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                BackColor = Color.White, Padding = new Padding(10, 5, 10, 5), Margin = Padding.Empty };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            var tools = Toolbar();
            name.Dock = DockStyle.None;
            name.Width = 210;
            kinds.Width = 108;
            tools.Controls.AddRange(new Control[] {
                BarLabel("工程名称"), name,
                kinds, Button("添加元件", delegate { AddPart(); }), Button("移除选中", delegate { RemovePart(); })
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
            panel.Controls.Add(circuit, 0, 1);

            var timings = Toolbar();
            timings.Controls.AddRange(new Control[] { BarLabel("时长 (ms)"), duration, BarLabel("步长 (ms)"), interval,
                BarLabel("光照 (lx)"), light, BarLabel("温度 (°C)"), temp });
            panel.Controls.Add(timings, 0, 2);
            return panel;
        }

        internal static DataGridView MakeGrid()
        {
            var grid = new DataGridView {
                Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackgroundColor = Color.White,
                GridColor = Color.FromArgb(224, 232, 231), RowHeadersVisible = false, AllowUserToAddRows = false,
                AllowUserToDeleteRows = false, AllowUserToResizeRows = false, MultiSelect = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.CellSelect,
                EnableHeadersVisualStyles = false
            };
            grid.ColumnHeadersDefaultCellStyle.BackColor = Paper;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
            grid.DefaultCellStyle.ForeColor = Ink;
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(211, 227, 252);
            grid.DefaultCellStyle.SelectionForeColor = Ink;
            grid.RowTemplate.Height = 30;
            return grid;
        }

        internal static FlowLayoutPanel Toolbar()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        }

        internal static Button Button(string text, EventHandler handler, bool primary = false)
        {
            var button = new Button { Text = text, AutoSize = true, Height = 31, MinimumSize = new Size(55, 31),
                Padding = new Padding(6, 0, 6, 0), FlatStyle = FlatStyle.Flat, BackColor = primary ? Accent : Color.White,
                ForeColor = primary ? Color.White : Ink, Margin = new Padding(0, 0, 7, 0) };
            button.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(206, 218, 234);
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(32, 74, 175) : Color.FromArgb(224, 236, 252);
            button.Cursor = Cursors.Hand;
            button.EnabledChanged += delegate
            {
                button.BackColor = !button.Enabled ? Paper : primary ? Accent : Color.White;
                button.ForeColor = !button.Enabled ? Muted : primary ? Color.White : Ink;
            };
            button.Click += handler;
            return button;
        }

        internal static Label BarLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, Margin = new Padding(7, 5, 6, 0), ForeColor = Muted };
        }

        internal static ComboBox Picker(params string[] items)
        {
            var picker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 123, Margin = new Padding(0, 2, 8, 0) };
            picker.Items.AddRange(items);
            if (items.Length > 0) picker.SelectedIndex = 0;
            return picker;
        }

        private static NumericUpDown TimeBox(string label, decimal value)
        {
            return new NumericUpDown { AccessibleName = label, Minimum = 0.000001M, Maximum = 1000000,
                DecimalPlaces = 6, Increment = 0.001M, Value = value, Width = 99, Margin = new Padding(0, 2, 5, 0) };
        }

        private void UpdateTiming()
        {
            duration.Enabled = interval.Enabled = !running && analysis.SelectedIndex == 1;
        }

        private void Changed()
        {
            if (loading) return;
            dirty = true;
            revision++;
            UpdateAgentActions();
            modelStale = true;
            Text = "ElectroForge · " + name.Text.Trim() + " *";
            results.ShowResult(null);
            clearDiagnosis();
            ScheduleSimulation();
        }

        private void ScheduleSimulation()
        {
            if (!live.Checked || loading) return;
            rerun.Stop();
            rerun.Start();
        }

        private void ShowMessage(string text, bool error = false)
        {
            message.ForeColor = error ? Color.FromArgb(158, 46, 44) : Muted;
            message.Text = text.Replace('\r', ' ').Replace('\n', ' ');
        }

        private void SetProject(Project next, string openedPath)
        {
            loading = true;
            try
            {
                project = next;
                path = openedPath;
                revision++;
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
                analysis.SelectedIndex = next.PreferredAnalysis == "dc" ? 2 : next.PreferredAnalysis == "tran" ||
                    (next.PreferredAnalysis == null && Devices.Expand(next).Any(p => p.Kind == Circuit.Pulse)) ? 1 : 0;
                UpdateTiming();
                dirty = false;
                Text = "ElectroForge · " + next.Name;
                view.Project = next;
                results.ShowResult(null);
                RestoreMeasurement();
                tabs.SelectedIndex = 0;
                details.SelectedIndex = 0;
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

        private Project Snapshot()
        {
            if (!circuit.EndEdit()) throw new InvalidDataException("请先结束当前单元格编辑。");
            var snapshot = Project.Create(name.Text.Trim());
            snapshot.Id = project.Id;
            snapshot.Devices = project.Devices;
            snapshot.References = project.References;
            snapshot.Sweep = project.Sweep;
            snapshot.PreferredAnalysis = CurrentAnalysis();
            snapshot.Environment = new Conditions { Lux = (double)light.Value, TempC = (double)temp.Value };
            snapshot.Stop = (double)(duration.Value / 1000);
            snapshot.Step = (double)(interval.Value / 1000);
            foreach (DataGridViewRow row in circuit.Rows)
            {
                var source = (Part)row.Tag;
                double value;
                if (!double.TryParse(Cell(row, 4), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                    throw new InvalidDataException(Cell(row, 0) + " 的数值需要使用十进制或科学计数法，例如 1000 或 1e-6。");
                snapshot.Parts.Add(new Part { Id = source.Id, Kind = source.Kind, Designator = Cell(row, 0),
                    Positive = Circuit.Net(Cell(row, 2)), Negative = Circuit.Net(Cell(row, 3)), Value = value,
                    X = source.X, Y = source.Y, Mirrored = source.Mirrored });
            }
            Circuit.Validate(snapshot, false);
            return snapshot;
        }

        private void RefreshConnections()
        {
            try { view.Project = Snapshot(); }
            catch (InvalidDataException error) { ShowMessage(error.Message, true); }
        }

        private void AddPart()
        {
            try
            {
                var next = Snapshot();
                var kind = Circuit.Kinds[kinds.SelectedIndex];
                var value = Circuit.DefaultValue(kind);
                if (next.Parts.Count >= 100) throw new InvalidDataException("本预览版每个工程支持最多 100 个元件。");
                var part = next.Add(kind, "n_" + Guid.NewGuid().ToString("N").Substring(0, 8), "0", value);
                AddRow(part);
                circuit.CurrentCell = circuit.Rows[circuit.Rows.Count - 1].Cells[2];
                Changed();
                view.Project = next;
                circuit.Focus();
            }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }

        private void RemovePart()
        {
            if (circuit.CurrentRow == null) return;
            circuit.Rows.RemoveAt(circuit.CurrentRow.Index);
            Changed();
            RefreshConnections();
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
                try { Replace(ProjectStore.Load(dialog.FileName), dialog.FileName); }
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
                if (fileName == null) { Replace(Samples.Create(selected), null); return; }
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
                Text = "ElectroForge · " + next.Name;
                ShowMessage("已保存 · " + Path.GetFileName(destination));
                return true;
            }
            catch (Exception error) { ShowMessage("保存失败 · " + error.Message, true); return false; }
        }

        private async Task Run(bool manual)
        {
            if (running) return;
            var currentRevision = revision;
            try
            {
                var next = Snapshot();
                currentRevision = revision;
                Circuit.Validate(next, true);
                var mode = CurrentAnalysis();
                var solver = ActiveSolver();
                running = true;
                if (manual)
                {
                    actions.Enabled = circuit.Parent.Enabled = view.Enabled = false;
                    ShowMessage("正在求解…");
                    results.ShowResult(null);
                }
                var solved = await Task.Run(() => solver.Run(next, mode));
                if (revision != currentRevision || (!manual && !live.Checked)) return;
                results.ShowResult(solved);
                if (manual) details.SelectedIndex = 1;
                var output = solved.Analysis == "op" ? solved.Signals.FirstOrDefault(signal => signal.Name == "v(out)" || signal.Name == "v(fan)") : null;
                var brief = output == null ? "" : " · " + output.Name + " = " + output.Values[0].ToString("G5") + " " + output.Unit;
                ShowMessage((manual ? "仿真完成" : "实时仿真已更新") + " · " + solved.ElapsedMilliseconds + " ms" + brief +
                    (solved.Warnings != null && solved.Warnings.Count > 0 ? " · " + solved.Warnings.Count + " 条求解提示" : ""));
            }
            catch (Exception error) { if (revision == currentRevision) ShowMessage(error.Message, true); }
            finally
            {
                running = false;
                circuit.Parent.Enabled = actions.Enabled = view.Enabled = true;
                UpdateTiming();
                if (revision != currentRevision) ScheduleSimulation();
            }
        }

        private string CurrentAnalysis() { return analysis.SelectedIndex == 1 ? "tran" : analysis.SelectedIndex == 2 ? "dc" : "op"; }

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
            if (run.Simulation != null)
            {
                analysis.SelectedIndex = run.Simulation.Analysis == "tran" ? 1 : run.Simulation.Analysis == "dc" ? 2 : 0;
                results.ShowResult(run.Simulation);
                details.SelectedIndex = 1;
                if (run.Draft == null) ShowMessage("AI 仿真已完成 · " + run.Simulation.ElapsedMilliseconds + " ms");
            }
            if (run.Draft != null) agentAppliedRevision = revision;
            if (run.Diagnosis != null) { showDiagnosis(run.Diagnosis); details.SelectedIndex = 2; }
            UpdateAgentActions();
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
