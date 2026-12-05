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
        private readonly TextBox task = new TextBox { Multiline = true, Dock = DockStyle.Fill, MaxLength = 2000, AccessibleName = "AI 工程任务" };
        private readonly TextBox transcript = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical, BackColor = Color.FromArgb(235, 242, 247), AccessibleName = "工程操作及仿真记录" };
        private readonly CheckBox automatic = new CheckBox { Text = "仿真通过后自动应用", AutoSize = true, Margin = new Padding(4, 4, 0, 0) };
        private readonly Label status = new Label { Dock = DockStyle.Fill, ForeColor = Workspace.Muted, AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft, Text = "快速操作可离线使用" };
        private readonly Button start, stop, apply, export, configure;
        private TableLayoutPanel settings;
        private ModelPlanner model;
        private string endpoint = "http://127.0.0.1:1234/v1/chat/completions", modelName = "", key = "";
        private int rounds = 12, tokens = 384, startRevision;
        private CancellationTokenSource cancellation;
        private AgentRun completed;

        internal ProjectAgentPanel()
        {
            Dock = DockStyle.Fill;
            BackColor = Color.White;
            Padding = new Padding(10, 4, 8, 7);
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8 };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            Controls.Add(panel);

            var head = Workspace.Toolbar();
            head.Controls.Add(new Label { Text = "AI 工程助手", AutoSize = true, ForeColor = Workspace.Ink,
                Font = new Font("Microsoft YaHei UI", 12, FontStyle.Bold), Margin = new Padding(0, 4, 12, 0) });
            configure = Workspace.Button("模型设置", delegate { Configure(); });
            head.Controls.Add(configure);
            panel.Controls.Add(head, 0, 0);

            var shortcuts = Workspace.Toolbar();
            shortcuts.Controls.Add(Workspace.Button("检查与仿真", async delegate { await Execute("check"); }));
            shortcuts.Controls.Add(Workspace.Button("测量诊断", async delegate { await Execute("diagnose"); }));
            panel.Controls.Add(shortcuts, 0, 1);
            panel.Controls.Add(new Label { Text = "任务 · 例如：把输出调到 3.3 V 并验证", AutoSize = true, ForeColor = Workspace.Muted }, 0, 2);
            panel.Controls.Add(task, 0, 3);

            var controls = Workspace.Toolbar();
            start = Workspace.Button("执行任务", async delegate { await Execute(null); }, true);
            stop = Workspace.Button("停止", delegate { if (cancellation != null) cancellation.Cancel(); });
            controls.Controls.AddRange(new Control[] { start, stop, automatic });
            panel.Controls.Add(controls, 0, 4);
            panel.Controls.Add(transcript, 0, 5);
            panel.Controls.Add(status, 0, 6);

            var toolbar = Workspace.Toolbar();
            apply = Workspace.Button("应用草稿", delegate { Apply(); }, true);
            export = Workspace.Button("保存结果…", delegate { SaveOutput(); });
            toolbar.Controls.AddRange(new Control[] { apply, export });
            panel.Controls.Add(toolbar, 0, 7);
            UpdateActions();
        }

        internal Func<Project> ReadProject;
        internal Func<ISolver> Solver;
        internal Func<List<Measurement>> ReadMeasurements;
        internal Func<int> Revision;
        internal Func<string> Analysis;
        internal Action<AgentRun> UseResult;

        internal void FocusTask() { task.Focus(); }
        internal void ProjectChanged()
        {
            if (!Running && completed != null && completed.Draft != null && Revision != null && startRevision != Revision())
                status.Text = "工程已更新 · 历史草稿不可应用";
            UpdateActions();
        }
        internal bool Running { get { return cancellation != null; } }

        private void UpdateActions()
        {
            var fresh = completed != null && Revision != null && startRevision == Revision();
            start.Enabled = configure.Enabled = !Running;
            stop.Enabled = Running;
            automatic.Enabled = !Running;
            apply.Enabled = !Running && fresh && completed.Draft != null;
            export.Enabled = !Running && completed != null && (completed.Netlist != null || completed.Diagnosis != null || completed.Simulation != null);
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
                    if (preset == null) return ProjectAgent.WithModel(project, activeSolver, data, goal, model, rounds, log, token);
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
                    else if (completed.Simulation != null) Json.Save(dialog.FileName, completed.Simulation);
                    status.Text = "已保存 · " + Path.GetFileName(dialog.FileName);
                }
                catch (Exception error) { status.Text = error.Message; }
            }
        }

        private void Configure()
        {
            if (settings != null) return;
            settings = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 9, Padding = new Padding(4), BackColor = Color.White };
            var rows = settings;
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 109));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            for (var i = 2; i < rows.RowCount - 1; i++) rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            rows.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(rows);
            rows.BringToFront();
            var heading = new Label { Text = "配置模型", AutoSize = true, Font = new Font(Font, FontStyle.Bold) };
            rows.Controls.Add(heading, 0, 0);
            rows.Controls.Add(Workspace.Button("返回任务", delegate { CloseSettings(); }), 1, 0);
            var note = new Label { Text = "填写 OpenAI 兼容 Chat Completions 地址。模型可读取项目参数及仿真结果，密钥仅用于本次运行。",
                Dock = DockStyle.Fill, ForeColor = Workspace.Muted };
            rows.Controls.Add(note, 0, 1);
            rows.SetColumnSpan(note, 2);
            var address = new TextBox { Dock = DockStyle.Fill, Text = endpoint, AccessibleName = "Chat Completions 地址" };
            var id = new TextBox { Dock = DockStyle.Fill, Text = modelName, AccessibleName = "模型 ID" };
            var secret = new TextBox { Dock = DockStyle.Fill, Text = key, UseSystemPasswordChar = true, AccessibleName = "API 密钥" };
            var limit = new NumericUpDown { Minimum = 1, Maximum = 18, Value = rounds, AccessibleName = "最多步骤" };
            var budget = new NumericUpDown { Minimum = 64, Maximum = 512, Value = tokens, Increment = 64, AccessibleName = "单步输出 token" };
            var names = new[] { "接口地址", "模型 ID", "密钥（可选）", "最多步骤", "单步输出 token" };
            var fields = new Control[] { address, id, secret, limit, budget };
            for (var i = 0; i < fields.Length; i++)
            {
                rows.Controls.Add(Workspace.BarLabel(names[i]), 0, i + 2);
                rows.Controls.Add(fields[i], 1, i + 2);
            }
            var errorText = new Label { Dock = DockStyle.Fill, ForeColor = Color.Firebrick };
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
