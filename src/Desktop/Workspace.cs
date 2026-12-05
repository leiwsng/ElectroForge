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
    internal sealed class Workspace : Form
    {
        internal static readonly Color Ink = Color.FromArgb(22, 41, 53);
        internal static readonly Color Muted = Color.FromArgb(81, 106, 117);
        internal static readonly Color Accent = Color.FromArgb(0, 111, 105);
        internal static readonly Color Paper = Color.FromArgb(242, 247, 247);

        private readonly TextBox name = new TextBox { AccessibleName = "工程名称", Dock = DockStyle.Fill };
        private readonly DataGridView circuit = MakeGrid();
        private readonly ComboBox examples = Picker(Samples.Divider, Samples.Rc, Samples.Rl);
        private readonly ComboBox kinds = Picker(Circuit.Kinds.Select(Circuit.Label).ToArray());
        private readonly ComboBox analysis = Picker("直流工作点", "瞬态");
        private readonly NumericUpDown duration = TimeBox("仿真时长（毫秒）", 5);
        private readonly NumericUpDown interval = TimeBox("采样步长（毫秒）", 0.01M);
        private readonly Label message = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(16, 0, 0, 0), AutoEllipsis = true };
        private readonly Viewport view = new Viewport();
        private readonly Results results = new Results();
        private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        private readonly FlowLayoutPanel actions = Toolbar();
        private readonly string solverPath = SpiceSolver.Find();
        private Project project;
        private string path;
        private bool dirty;
        private bool loading;
        private bool running;

        internal Workspace()
        {
            Text = "ElectroForge";
            AccessibleName = "ElectroForge 中文电路工作台";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(1050, 650);
            Size = new Size(1260, 805);
            BackColor = Paper;
            ForeColor = Ink;
            Font = new Font("Microsoft YaHei UI", 10f);
            KeyPreview = true;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Paper };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 71));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            Controls.Add(root);
            root.Controls.Add(Header(), 0, 0);

            actions.Padding = new Padding(13, 9, 0, 0);
            actions.Controls.AddRange(new Control[] {
                Button("新建", delegate { Replace(Project.Create("未命名工程"), null); }),
                Button("打开…", delegate { Open(); }),
                Button("保存", delegate { Save(); }),
                BarLabel("示例"), examples, Button("载入示例", delegate { Replace(Samples.Create((string)examples.SelectedItem), null); }),
                BarLabel("分析"), analysis, Button("运行仿真", async delegate { await Run(); }, true)
            });
            root.Controls.Add(actions, 0, 1);

            var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(14, 0, 14, 0) };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 496));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            content.Controls.Add(Editor(), 0, 0);
            var connections = new TabPage("电路连接") { BackColor = Color.White, Padding = new Padding(0) };
            connections.Controls.Add(view);
            var observations = new TabPage("仿真结果") { BackColor = Color.White };
            observations.Controls.Add(results);
            tabs.TabPages.Add(connections);
            tabs.TabPages.Add(observations);
            content.Controls.Add(tabs, 1, 0);
            root.Controls.Add(content, 0, 2);
            root.Controls.Add(message, 0, 3);

            SetProject(Samples.Create(Samples.Divider), null);
            name.TextChanged += delegate { Changed(); };
            circuit.CellEndEdit += delegate { Changed(); RefreshConnections(); };
            duration.ValueChanged += delegate { Changed(); };
            interval.ValueChanged += delegate { Changed(); };
            analysis.SelectedIndexChanged += delegate { UpdateTiming(); };
            FormClosing += delegate(object _, FormClosingEventArgs e) { if (running || !CanReplace()) e.Cancel = true; };
            KeyDown += async delegate(object _, KeyEventArgs e)
            {
                if (running) return;
                if (e.KeyCode == Keys.F5) { e.SuppressKeyPress = true; await Run(); }
                else if (e.Control && e.KeyCode == Keys.S) { e.SuppressKeyPress = true; Save(); }
                else if (e.Control && e.KeyCode == Keys.O) { e.SuppressKeyPress = true; Open(); }
            };
        }

        private Control Header()
        {
            var bar = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Ink };
            var wordmark = new Label { Text = "ElectroForge", Left = 21, Top = 8, AutoSize = true, ForeColor = Color.White,
                Font = new Font("Segoe UI", 21f, FontStyle.Bold) };
            var description = new Label { Text = "电路编辑与仿真", Left = 24, Top = 47, AutoSize = true,
                ForeColor = Color.FromArgb(157, 213, 202), Font = new Font("Microsoft YaHei UI", 9f) };
            bar.Controls.AddRange(new Control[] { wordmark, description });
            return bar;
        }

        private Control Editor()
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6,
                BackColor = Color.White, Padding = new Padding(13, 8, 13, 9), Margin = new Padding(0, 0, 10, 0) };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            panel.Controls.Add(new Label { Text = "工程名称", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
            panel.Controls.Add(name, 0, 1);
            var tools = Toolbar();
            kinds.Width = 108;
            tools.Controls.AddRange(new Control[] {
                kinds, Button("添加元件", delegate { AddPart(); }), Button("移除选中", delegate { RemovePart(); })
            });
            panel.Controls.Add(tools, 0, 2);

            circuit.AccessibleName = "可编辑的电路元件表";
            circuit.ReadOnly = false;
            circuit.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            circuit.Columns.Add(new DataGridViewTextBoxColumn { Name = "ref", HeaderText = "位号", FillWeight = 52, SortMode = DataGridViewColumnSortMode.NotSortable });
            circuit.Columns.Add(new DataGridViewTextBoxColumn { Name = "kind", HeaderText = "类型", FillWeight = 110, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
            circuit.Columns.Add(new DataGridViewTextBoxColumn { Name = "positive", HeaderText = "端子 +", FillWeight = 71, SortMode = DataGridViewColumnSortMode.NotSortable });
            circuit.Columns.Add(new DataGridViewTextBoxColumn { Name = "negative", HeaderText = "端子 −", FillWeight = 71, SortMode = DataGridViewColumnSortMode.NotSortable });
            circuit.Columns.Add(new DataGridViewTextBoxColumn { Name = "value", HeaderText = "数值", FillWeight = 83, SortMode = DataGridViewColumnSortMode.NotSortable });
            circuit.Columns.Add(new DataGridViewTextBoxColumn { Name = "unit", HeaderText = "单位", FillWeight = 43, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
            panel.Controls.Add(circuit, 0, 3);

            var timings = Toolbar();
            timings.Controls.AddRange(new Control[] { BarLabel("时长 (ms)"), duration, BarLabel("步长 (ms)"), interval });
            panel.Controls.Add(timings, 0, 4);
            panel.Controls.Add(new Label { Text = "双击单元格编辑。同名端子相连，0 为地。", ForeColor = Muted,
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopLeft }, 0, 5);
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
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(199, 234, 224);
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
            button.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(199, 214, 215);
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
            Text = "ElectroForge · " + name.Text.Trim() + " *";
            results.ShowResult(null);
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
                circuit.Rows.Clear();
                foreach (var part in next.Parts) AddRow(part);
                name.Text = next.Name;
                duration.Value = Math.Max(duration.Minimum, Math.Min(duration.Maximum, (decimal)(next.Stop * 1000)));
                interval.Value = Math.Max(interval.Minimum, Math.Min(interval.Maximum, (decimal)(next.Step * 1000)));
                analysis.SelectedIndex = next.Parts.Any(p => p.Kind == Circuit.Pulse) ? 1 : 0;
                UpdateTiming();
                dirty = false;
                Text = "ElectroForge · " + next.Name;
                view.Project = next;
                results.ShowResult(null);
                tabs.SelectedIndex = 0;
                ShowMessage(solverPath != null ? "本机求解器已就绪 · F5 运行仿真" : "未找到 ngspice · 请检查软件旁的 solver 文件夹", solverPath == null);
            }
            finally { loading = false; }
        }

        private void AddRow(Part part)
        {
            int index = circuit.Rows.Add(part.Designator, Circuit.Label(part.Kind), part.Positive, part.Negative, Circuit.Number(part.Value), Circuit.Unit(part.Kind));
            circuit.Rows[index].Tag = part;
        }

        private static string Cell(DataGridViewRow row, int column) { return Convert.ToString(row.Cells[column].Value).Trim(); }

        private Project Snapshot()
        {
            if (!circuit.EndEdit()) throw new InvalidDataException("请先结束当前单元格编辑。");
            var snapshot = Project.Create(name.Text.Trim());
            snapshot.Id = project.Id;
            snapshot.Stop = (double)(duration.Value / 1000);
            snapshot.Step = (double)(interval.Value / 1000);
            foreach (DataGridViewRow row in circuit.Rows)
            {
                var source = (Part)row.Tag;
                double value;
                if (!double.TryParse(Cell(row, 4), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                    throw new InvalidDataException(Cell(row, 0) + " 的数值需要使用十进制或科学计数法，例如 1000 或 1e-6。");
                snapshot.Parts.Add(new Part { Id = source.Id, Kind = source.Kind, Designator = Cell(row, 0),
                    Positive = Circuit.Net(Cell(row, 2)), Negative = Circuit.Net(Cell(row, 3)), Value = value });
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
                var value = kind == Circuit.Resistor ? 1000 : kind == Circuit.Capacitor ? 1e-6 : kind == Circuit.Inductor ? 0.1 : 5;
                if (next.Parts.Count >= 100) throw new InvalidDataException("本预览版每个工程支持最多 100 个元件。");
                var part = next.Add(kind, "n1", "0", value);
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
                ProjectStore.Save(destination, next);
                project = next;
                path = destination;
                dirty = false;
                Text = "ElectroForge · " + next.Name;
                ShowMessage("已保存 · " + Path.GetFileName(destination));
                return true;
            }
            catch (Exception error) { ShowMessage("保存失败 · " + error.Message, true); return false; }
        }

        private async Task Run()
        {
            if (running) return;
            try
            {
                var next = Snapshot();
                Circuit.Validate(next, true);
                var mode = analysis.SelectedIndex == 1 ? "tran" : "op";
                running = true;
                actions.Enabled = circuit.Enabled = name.Enabled = false;
                UpdateTiming();
                var editor = circuit.Parent;
                editor.Enabled = false;
                ShowMessage("正在用 ngspice 求解…");
                results.ShowResult(null);
                var solved = await Task.Run(() => new SpiceSolver(solverPath).Run(next, mode));
                results.ShowResult(solved);
                tabs.SelectedIndex = 1;
                ShowMessage("仿真完成 · " + solved.ElapsedMilliseconds + " ms · " +
                    (solved.Warnings.Count > 0 ? solved.Warnings.Count + " 条求解提示" : "ngspice"));
            }
            catch (Exception error) { ShowMessage(error.Message, true); }
            finally
            {
                running = false;
                circuit.Parent.Enabled = actions.Enabled = circuit.Enabled = name.Enabled = true;
                UpdateTiming();
            }
        }
    }
}
