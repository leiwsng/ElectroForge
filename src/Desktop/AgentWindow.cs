using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed class AgentWindow : Form
    {
        internal Project Approved { get; private set; }
        private readonly ISolver solver;
        private readonly UiCheck useModel = new UiCheck { Text = "使用我的模型接口", AutoSize = true, Switch = true };
        private readonly UiTextBox endpoint = new UiTextBox { AccessibleName = "模型端点", Dock = DockStyle.Fill };
        private readonly UiTextBox model = new UiTextBox { AccessibleName = "模型 ID", Dock = DockStyle.Fill };
        private readonly UiTextBox key = new UiTextBox { AccessibleName = "API 密钥", Dock = DockStyle.Fill, UseSystemPasswordChar = true };
        private readonly UiNumeric rounds = new UiNumeric { AccessibleName = "最大修改次数", Minimum = 0, Maximum = 6, Value = 4, TextAlign = HorizontalAlignment.Left };
        private readonly UiNumeric tokens = new UiNumeric { AccessibleName = "单次输出 token", Minimum = 64, Maximum = 512, Value = 128, Increment = 64, TextAlign = HorizontalAlignment.Left };
        private bool busy;

        internal AgentWindow(ISolver solver)
        {
            this.solver = solver;
            Text = "Agent 自动设计 5 V 感光灯";
            Size = new Size(640, 540);
            StartPosition = FormStartPosition.CenterParent;
            Font = Theme.Body;
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
            ShowInTaskbar = false;
            MaximizeBox = MinimizeBox = false;
            Theme.ApplyDarkTitleBar(this);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 10, Padding = new Padding(18, 14, 18, 14) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var i = 0; i < 8; i++) root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            Controls.Add(root);
            var instruction = new IconLabel { Text = "验收目标：暗态 8–15 mA，亮态不超过 0.1 mA。", Icon = "info",
                Dock = DockStyle.Fill, AutoSize = false, ForeColor = Theme.InkSoft };
            root.SetColumnSpan(instruction, 2);
            root.Controls.Add(instruction, 0, 0);
            root.SetColumnSpan(useModel, 2);
            root.Controls.Add(useModel, 0, 1);
            Input(root, "模型端点", endpoint, 2);
            Input(root, "模型 ID", model, 3);
            Input(root, "API 密钥（可选）", key, 4);
            Input(root, "最大修改次数", rounds, 5);
            Input(root, "单次输出 token", tokens, 6);
            var notice = new IconLabel { Text = "默认离线运行；模型模式仅发送仿真数值和阻值约束。", Icon = "info",
                Dock = DockStyle.Fill, AutoSize = false, ForeColor = Theme.Muted, Font = Theme.Small };
            root.SetColumnSpan(notice, 2);
            root.Controls.Add(notice, 0, 7);
            var log = new UiTextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.SurfaceAlt, ForeColor = Theme.InkSoft, Font = Theme.Small, AccessibleName = "Agent 仿真和修改记录" };
            root.SetColumnSpan(log, 2);
            root.Controls.Add(log, 0, 8);
            var bar = Workspace.Toolbar();
            bar.Padding = new Padding(0, 6, 0, 0);
            root.SetColumnSpan(bar, 2);
            root.Controls.Add(bar, 0, 9);
            var apply = Workspace.Button("应用通过验收的工程", "check", delegate { DialogResult = DialogResult.OK; });
            apply.Enabled = false;
            var start = Workspace.Button("设计并验证", "play", async delegate
            {
                busy = true;
                foreach (Control control in bar.Controls) control.Enabled = false;
                Approved = null;
                try
                {
                    Func<LightTrial, double> policy = null;
                    if (useModel.Checked) policy = new ModelPlanner(endpoint.Text.Trim(), model.Text.Trim(), key.Text, (int)tokens.Value).Suggest;
                    var count = (int)rounds.Value;
                    log.Text = "正在测试不同光照下的 ngspice 结果…";
                    var report = await Task.Run(() => DesignAgent.Light(solver, count, policy));
                    var lines = report.Trials.Select(item => string.Format(CultureInfo.CurrentCulture,
                        "{0:G6} Ω · 暗态 {1:F3} mA · 亮态 {2:G4} mA · {3}",
                        item.Ohms, item.DarkAmps * 1000, item.BrightAmps * 1000, item.Passed ? "通过" : "待改进"));
                    log.Text = report.Planner + Environment.NewLine + string.Join(Environment.NewLine, lines) +
                        Environment.NewLine + (report.Passed ? "已达到设定阈值，可应用工程。" : "修改次数用尽，保留当前工程。");
                    Approved = report.Project;
                }
                catch (Exception error) { log.Text = error.Message; }
                finally
                {
                    busy = false;
                    foreach (Control control in bar.Controls) control.Enabled = true;
                    apply.Enabled = Approved != null;
                }
            }, true);
            bar.Controls.Add(start);
            bar.Controls.Add(apply);
            useModel.CheckedChanged += delegate { UpdateAvailability(); };
            UpdateAvailability();
            FormClosing += (sender, args) => { if (busy) args.Cancel = true; };
        }

        private void UpdateAvailability() { endpoint.Enabled = model.Enabled = key.Enabled = tokens.Enabled = useModel.Checked; }
        private static void Input(TableLayoutPanel parent, string label, Control control, int row)
        {
            parent.Controls.Add(Workspace.BarLabel(label), 0, row);
            parent.Controls.Add(control, 1, row);
        }
    }
}
