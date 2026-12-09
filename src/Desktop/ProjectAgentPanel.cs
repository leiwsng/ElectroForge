using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed class ProjectAgentPanel : UserControl
    {
        private readonly UiTextBox task = new UiTextBox { Multiline = true, Dock = DockStyle.Fill, MaxLength = 2000, AccessibleName = "AI 工程任务" };
        private readonly UiTextBox transcript = new UiTextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical, BackColor = Theme.SurfaceAlt, ForeColor = Theme.InkSoft, Font = Theme.Small,
            AccessibleName = "工程操作及仿真记录" };
        private readonly UiCheck automatic = new UiCheck { Text = "仿真通过自动应用", AutoSize = true, Switch = true, Margin = new Padding(6, 3, 0, 0) };
        private readonly Label status = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted, AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft, Text = "快速操作可离线使用", Font = Theme.Small };
        private readonly UiButton start, stop, apply, export, configure, check, diagnose, machines;
        private readonly UiButton brief;
        private readonly ContextMenuStrip assemblyMenu = Theme.Menu();
        private TableLayoutPanel settings;
        private ModelPlanner model;
        private string endpoint = "http://127.0.0.1:1234/v1/chat/completions", modelName = "", key = "";
        private int rounds = 12, tokens = 384, startRevision;
        private CancellationTokenSource cancellation;
        private AgentRun completed;

        internal ProjectAgentPanel()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Surface;
            Padding = new Padding(14, 10, 12, 10);
            Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            };
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8 };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            Controls.Add(panel);

            var head = Workspace.Toolbar();
            head.Controls.Add(new IconLabel { Text = "AI 工程助手", Icon = "ai", Font = Theme.BodyBold, ForeColor = Theme.Ink,
                Height = 30, Margin = new Padding(0, 2, 12, 0) });
            configure = Workspace.Button("模型设置", "settings", delegate { Configure(); });
            brief = Workspace.Button("需求向导", delegate { OpenBrief(); });
            head.Controls.AddRange(new Control[] { configure, brief });
            panel.Controls.Add(head, 0, 0);

            var shortcuts = Workspace.Toolbar();
            check = Workspace.Button("检查与仿真", "check", async delegate { await Execute("check"); });
            diagnose = Workspace.Button("测量诊断", "diagnose", async delegate { await Execute("diagnose"); });
            assemblyMenu.Items.Add("温控风扇", null, async delegate { await Execute("motor-fan"); });
            assemblyMenu.Items.Add("减速输送带", null, async delegate { await Execute(Circuit.Conveyor); });
            assemblyMenu.Items.Add("卷扬升降机", null, async delegate { await Execute(Circuit.Hoist); });
            machines = Workspace.Button("组装设备 ▾", "cube", (sender, args) => assemblyMenu.Show(machines, new Point(0, machines.Height)));
            shortcuts.Controls.AddRange(new Control[] { check, diagnose, machines });
            panel.Controls.Add(shortcuts, 0, 1);
            panel.Controls.Add(new Label { Text = "任务 · 例如：把输出调到 3.3 V 并验证", AutoSize = true, ForeColor = Theme.Muted,
                Font = Theme.Small, Margin = new Padding(1, 2, 0, 0) }, 0, 2);
            panel.Controls.Add(task, 0, 3);

            var controls = Workspace.Toolbar();
            start = Workspace.Button("执行任务", "play", async delegate { await Execute(null); }, true);
            stop = Workspace.Button("停止", "stop", delegate { if (cancellation != null) cancellation.Cancel(); });
            controls.Controls.AddRange(new Control[] { start, stop, automatic });
            panel.Controls.Add(controls, 0, 4);
            panel.Controls.Add(transcript, 0, 5);
            panel.Controls.Add(status, 0, 6);

            var toolbar = Workspace.Toolbar();
            apply = Workspace.Button("应用草稿", "check", delegate { Apply(); }, true);
            export = Workspace.Button("保存结果…", "save", delegate { SaveOutput(); });
            toolbar.Controls.AddRange(new Control[] { apply, export });
            panel.Controls.Add(toolbar, 0, 7);
            UpdateActions();
        }

        internal Func<Project> ReadProject;
        internal Func<ISolver> Solver;
        internal Func<List<Measurement>> ReadMeasurements;
        internal Func<List<DeviceDefinition>> ReadModules;
        internal Func<int> Revision;
        internal Func<string> Analysis;
        internal Action<AgentRun> UseResult;
        internal event Action StateChanged;

        internal string StatusText { get { return status.Text; } }
        internal bool HasFreshDraft
        {
            get { return !Running && completed != null && completed.Draft != null && Revision != null && startRevision == Revision(); }
        }
        internal void ApplyDraft() { Apply(); }
        internal Task RunTaskText(string prompt)
        {
            task.Text = prompt ?? string.Empty;
            return Execute(null);
        }
        internal Task RunPreset(string preset)
        {
            return Execute(preset);
        }

        internal void FocusTask() { task.Focus(); }
        internal void ProjectChanged()
        {
            if (!Running && completed != null && completed.Draft != null && Revision != null && startRevision != Revision())
                status.Text = "工程已更新 · 历史草稿不可应用";
            UpdateActions();
        }
        internal bool Running { get { return cancellation != null; } }

        protected override void Dispose(bool disposing)
        {
            if (disposing) assemblyMenu.Dispose();
            base.Dispose(disposing);
        }

        private void UpdateActions()
        {
            var fresh = completed != null && Revision != null && startRevision == Revision();
            start.Enabled = configure.Enabled = brief.Enabled = check.Enabled = diagnose.Enabled = machines.Enabled = !Running;
            stop.Enabled = Running;
            automatic.Enabled = !Running;
            apply.Enabled = !Running && fresh && completed.Draft != null;
            export.Enabled = !Running && completed != null && (completed.Netlist != null || completed.Diagnosis != null ||
                completed.Simulation != null || completed.Measurements.Count > 0);
            if (StateChanged != null) StateChanged();
        }

        private async Task Execute(string preset)
        {
            if (Running) return;
            if (preset == null && model == null) { status.Text = "先设置模型，或使用上方离线快捷操作。"; Configure(); return; }
            if (preset == null && string.IsNullOrWhiteSpace(task.Text)) { status.Text = "请填写任务。"; task.Focus(); return; }
            try
            {
                var project = ProjectStore.Copy(ReadProject());
                var activeSolver = Solver();
                var data = ReadMeasurements();
                var modules = preset == null ? ReadModules() : null;
                var goal = task.Text.Trim();
                var analysis = Analysis();
                var progress = new Progress<string>(Append);
                Action<string> log = line => ((IProgress<string>)progress).Report(line);
                startRevision = Revision();
                transcript.Clear();
                completed = null;
                status.Text = "正在执行 · " + project.Name;
                var autoApply = automatic.Checked && preset == null;
                cancellation = new CancellationTokenSource();
                var token = cancellation.Token;
                UpdateActions();
                completed = await Task.Run(() =>
                {
                    if (preset == null) return ProjectAgent.WithModel(project, activeSolver, data, goal, model, rounds, log, token, modules);
                    if (preset == "motor-fan") return ProjectAgent.AssembleMotorFan(project, activeSolver, log, token);
                    if (MotorModel.HasLinearMotion(preset)) return ProjectAgent.AssembleLinearDrive(project, activeSolver, preset, log, token);
                    var commands = preset == "check" ? new[] { "validate", "simulate", "done" } : new[] { "diagnose", "done" };
                    return ProjectAgent.Run(project, activeSolver, data, commands.Length,
                        (index, _) => new AgentCommand { Tool = commands[index], Analysis = analysis }, log, token);
                });
                if (completed.Answer != null) Append(completed.Answer);
                if (startRevision != Revision()) status.Text = "工程已更新 · 此次结果属于之前的快照";
                else if (completed.Draft != null)
                {
                    status.Text = "工程草稿可应用";
                    if (autoApply && completed.Finished && completed.Simulation != null) Apply();
                }
                else
                {
                    if (completed.Simulation != null || completed.Diagnosis != null) UseResult(completed);
                    status.Text = completed.Simulation != null || completed.Diagnosis != null ? "已完成" : "请查看工具记录";
                }
            }
            catch (OperationCanceledException) { status.Text = "已停止 · 草稿未提交"; }
            catch (Exception error) { status.Text = "执行失败"; Append(error.Message); }
            finally
            {
                if (cancellation != null) cancellation.Dispose();
                cancellation = null;
                UpdateActions();
            }
        }

        private void Append(string value)
        {
            transcript.AppendText((transcript.TextLength == 0 ? "" : "\r\n\r\n") + value.TrimEnd().Replace("\r\n", "\n").Replace("\n", "\r\n"));
        }

        private void OpenBrief()
        {
            using (var dialog = Workspace.Window("设计需求", 640, 365))
            {
                var prompts = new[] { "设备用途与预期行为", "供电范围与输入", "输出、负载及约束", "仿真验收条件" };
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5, Padding = new Padding(14) };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var answers = new TextBox[prompts.Length];
                for (var index = 0; index < prompts.Length; index++)
                {
                    layout.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
                    layout.Controls.Add(Workspace.BarLabel(prompts[index]), 0, index);
                    var field = new UiTextBox { AccessibleName = prompts[index], Dock = DockStyle.Fill, Multiline = true, MaxLength = 400 };
                    answers[index] = field;
                    layout.Controls.Add(field, 1, index);
                }
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
                var fill = Workspace.Button("写入任务", delegate
                {
                    if (string.IsNullOrWhiteSpace(answers[0].Text)) { answers[0].Focus(); return; }
                    var lines = new List<string>();
                    for (var index = 0; index < prompts.Length; index++)
                        lines.Add(prompts[index] + "：" + (string.IsNullOrWhiteSpace(answers[index].Text) ? "待确认" : answers[index].Text.Trim()));
                    task.Text = string.Join(Environment.NewLine, lines) + Environment.NewLine +
                        "根据以上需求先检查约束。有影响设计的未知项时，先提出澄清问题；约束足够时修改草稿、仿真并说明验证结果。";
                    dialog.DialogResult = DialogResult.OK;
                }, true);
                layout.Controls.Add(fill, 1, 4);
                dialog.Controls.Add(layout);
                dialog.ShowDialog(this);
            }
        }

        private void Apply()
        {
            if (completed == null || completed.Draft == null || startRevision != Revision()) return;
            UseResult(completed);
            status.Text = "已应用到当前工程";
            UpdateActions();
        }

        private void SaveOutput()
        {
            if (completed == null) return;
            using (var dialog = new SaveFileDialog { Filter = completed.Netlist == null ? "JSON (*.json)|*.json" :
                "SPICE 网表 (*.cir)|*.cir", DefaultExt = completed.Netlist == null ? "json" : "cir" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    if (completed.Netlist != null) File.WriteAllText(dialog.FileName, completed.Netlist, Encoding.ASCII);
                    else if (completed.Diagnosis != null) Json.Save(dialog.FileName, completed.Diagnosis);
                    else if (completed.Measurements.Count > 0) Json.Save(dialog.FileName, completed.Measurements);
                    else if (completed.Simulation != null) Json.Save(dialog.FileName, completed.Simulation);
                    status.Text = "已保存 · " + Path.GetFileName(dialog.FileName);
                }
                catch (Exception error) { status.Text = error.Message; }
            }
        }

        private void Configure()
        {
            if (settings != null) return;
            settings = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 9, Padding = new Padding(4), BackColor = Theme.Surface };
            var rows = settings;
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 109));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            for (var i = 2; i < rows.RowCount - 1; i++) rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            rows.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(rows);
            rows.BringToFront();
            var heading = new Label { Text = "配置模型", AutoSize = true, Font = Theme.BodyBold, ForeColor = Theme.Ink };
            rows.Controls.Add(heading, 0, 0);
            rows.Controls.Add(Workspace.Button("返回任务", delegate { CloseSettings(); }), 1, 0);
            var note = new Label { Text = "填写 OpenAI 兼容 Chat Completions 地址。模型可读取项目参数及仿真结果，密钥仅用于本次运行。",
                Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Small };
            rows.Controls.Add(note, 0, 1);
            rows.SetColumnSpan(note, 2);
            var address = new UiTextBox { Dock = DockStyle.Fill, Text = endpoint, AccessibleName = "Chat Completions 地址" };
            var id = new UiTextBox { Dock = DockStyle.Fill, Text = modelName, AccessibleName = "模型 ID" };
            var secret = new UiTextBox { Dock = DockStyle.Fill, Text = key, UseSystemPasswordChar = true, AccessibleName = "API 密钥" };
            var limit = new UiNumeric { Minimum = 1, Maximum = 18, Value = rounds, AccessibleName = "最多步骤", TextAlign = HorizontalAlignment.Left };
            var budget = new UiNumeric { Minimum = 64, Maximum = 512, Value = tokens, Increment = 64, AccessibleName = "单步输出 token", TextAlign = HorizontalAlignment.Left };
            var names = new[] { "接口地址", "模型 ID", "密钥（可选）", "最多步骤", "单步输出 token" };
            var fields = new Control[] { address, id, secret, limit, budget };
            for (var i = 0; i < fields.Length; i++)
            {
                rows.Controls.Add(Workspace.BarLabel(names[i]), 0, i + 2);
                rows.Controls.Add(fields[i], 1, i + 2);
            }
            var errorText = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Danger, Font = Theme.Small };
            rows.Controls.Add(errorText, 0, 8);
            rows.SetColumnSpan(errorText, 2);
            var confirm = Workspace.Button("保存本次设置", delegate
            {
                try
                {
                    model = new ModelPlanner(address.Text.Trim(), id.Text.Trim(), secret.Text, (int)budget.Value);
                    endpoint = address.Text.Trim();
                    modelName = id.Text.Trim();
                    key = secret.Text;
                    rounds = (int)limit.Value;
                    tokens = (int)budget.Value;
                    status.Text = "已配置 · " + modelName;
                    CloseSettings();
                }
                catch (ArgumentException error) { errorText.Text = error.Message; }
            }, true);
            rows.Controls.Add(confirm, 1, 7);
            address.SelectAll();
            address.Focus();
        }

        private void CloseSettings()
        {
            Controls.Remove(settings);
            settings.Dispose();
            settings = null;
            task.Focus();
        }
    }
}
