using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal static class RobotDesigner
    {
        internal static bool EditKeys(Control owner, BlockAssembly assembly)
        {
            using (var form = Workspace.Window("控制器 · 键位与执行器", 1010, 640))
            {
                form.Padding = new Padding(16);
                form.MinimumSize = new Size(870, 610);
                var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
                main.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 450));
                main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                form.Controls.Add(main);
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 11, ColumnCount = 2 };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
                main.Controls.Add(layout, 0, 0);
                var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(14, 0, 0, 0) };
                right.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
                right.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
                right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                right.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
                main.Controls.Add(right, 1, 0);
                var momentary = new UiCheck { AutoSize = true, Text = "按住运行，松开回中（启动时零油门）", Checked = assembly.MomentaryDrive };
                right.Controls.Add(momentary, 0, 0);
                var actuators = assembly.CompilePlan("controller").Actuators;
                right.Controls.Add(new Label { Dock = DockStyle.Fill, ForeColor = Theme.InkSoft,
                    Text = actuators.Count == 0 ? "当前没有可驱动的执行器。键位可先保存。" :
                    "自动模式下左右轮差速，舵机跟随转向，推杆跟随油门。也可以把两台车分别分配给油门和转向。坐标为积木格。" }, 0, 1);
                var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.SurfaceAlt };
                var routeTable = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(6) };
                routeTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 61));
                routeTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 39));
                scroll.Controls.Add(routeTable);
                right.Controls.Add(scroll, 0, 2);
                var routes = new UiPicker[actuators.Count];
                for (int i = 0; i < actuators.Count; i++)
                {
                    var act = actuators[i];
                    var block = assembly.Instances.First(b => b.Id == act.BlockId);
                    var name = string.Format("#{0} {1} ({2},{3},{4})", assembly.Instances.IndexOf(block) + 1,
                        BlockCatalog.Get(block.Type).Name, block.X, block.Y, block.Z);
                    var route = routes[i] = Workspace.Picker("自动", "自动反向", "油门轴", "油门反向", "转向轴", "转向反向", "归零");
                    route.AccessibleName = name + " 控制轴";
                    route.Dock = DockStyle.Fill;
                    route.SelectedIndex = (int)act.Route;
                    routeTable.Controls.Add(new Label { Text = name, Dock = DockStyle.Fill, AutoSize = true, TextAlign = ContentAlignment.MiddleLeft });
                    routeTable.Controls.Add(route);
                }
                var presets = Workspace.Toolbar();
                presets.Controls.Add(Workspace.Button("全部自动", delegate { foreach (var r in routes) r.SelectedIndex = 0; }));
                presets.Controls.Add(Workspace.Button("左右轮分控", delegate
                {
                    for (var i = 0; i < routes.Length; i++)
                        if (actuators[i].Kind == "wheel" && actuators[i].Side != "center")
                            routes[i].SelectedIndex = (int)(actuators[i].Side == "left" ? DriveRoute.Throttle : DriveRoute.Steer);
                }));
                right.Controls.Add(presets, 0, 3);
                var labels = new[] { "油门 / 推杆  +20%", "油门 / 推杆  −20%", "转向 / 舵机  −25%", "转向 / 舵机  +25%",
                    "油门与转向归零", "主电源开关", "暂停 / 继续", "重置位姿" };
                var keys = DriveController.Read(assembly);
                var choices = "ABCDEFGIJKLMNOPQRSTUVWXYZ".Select(c => c.ToString()).Concat(new[] { "Space" }).ToArray();
                var boxes = new UiPicker[keys.Length];
                for (int i = 0; i < keys.Length; i++)
                {
                    layout.RowStyles.Add(new RowStyle(SizeType.Percent, 12.5f));
                    layout.Controls.Add(new Label { Text = labels[i], Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, i);
                    var box = boxes[i] = Workspace.Picker(choices);
                    box.Dock = DockStyle.Fill;
                    box.AccessibleName = labels[i];
                    box.SelectedItem = keys[i];
                    layout.Controls.Add(box, 1, i);
                }
                var note = new Label { Dock = DockStyle.Fill, Text = "方向键始终可用。H 聚焦，Esc 返回搭建。", ForeColor = Theme.InkSoft };
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
                layout.Controls.Add(note, 0, 8);
                layout.SetColumnSpan(note, 2);
                var bar = Workspace.Toolbar();
                bar.AutoSize = true;
                Action<string[]> use = mapping => { for (int i = 0; i < boxes.Length; i++) boxes[i].SelectedItem = mapping[i]; };
                bar.Controls.Add(Workspace.Button("默认 WASD", delegate { use(DriveController.Defaults()); }));
                bar.Controls.Add(Workspace.Button("右手 IJKL", delegate { use(new[] { "I", "K", "J", "L", "X", "Space", "P", "R" }); }));
                bar.Controls.Add(Workspace.Button("应用", "check", delegate
                {
                    var selected = boxes.Select(b => (string)b.SelectedItem).ToArray();
                    var duplicate = selected.GroupBy(k => k).FirstOrDefault(g => g.Count() > 1);
                    if (duplicate != null)
                    {
                        note.ForeColor = Theme.Danger;
                        note.Text = "键位冲突 · " + duplicate.Key + " 已绑定多个动作，请重新选择。";
                        return;
                    }
                    keys = selected;
                    form.DialogResult = DialogResult.OK;
                }, true));
                var cancel = Workspace.Button("取消", delegate { form.DialogResult = DialogResult.Cancel; });
                bar.Controls.Add(cancel);
                form.CancelButton = cancel;
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.Controls.Add(bar, 0, 9);
                layout.SetColumnSpan(bar, 2);
                if (form.ShowDialog(owner) != DialogResult.OK) return false;
                assembly.MomentaryDrive = momentary.Checked;
                if (!DriveController.Read(assembly).SequenceEqual(keys)) DriveController.Bind(assembly, keys);
                for (int i = 0; i < routes.Length; i++)
                    DriveController.SetRoute(assembly, actuators[i].BlockId, (DriveRoute)routes[i].SelectedIndex);
                return true;
            }
        }

        internal static BlockAssembly Design(Control owner, BlockAssembly original, Func<IModelProvider> getProvider, string model)
        {
            using (var form = Workspace.Window("机器人设计 · 先审阅，再替换装配", 765, 570))
            using (var cancel = new CancellationTokenSource())
            {
                form.MinimumSize = new Size(660, 470);
                form.Padding = new Padding(16);
                var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
                foreach (var height in new[] { 35, 46, 44, 46 }) rows.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
                rows.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
                form.Controls.Add(rows);
                rows.Controls.Add(new Label { Text = "你想让机器人做什么？", Font = Theme.BodyBold, Dock = DockStyle.Fill }, 0, 0);
                var goal = new UiTextBox { Text = "设计一辆四驱越野巡检小车", AccessibleName = "机器人需求", Dock = DockStyle.Fill, MaxLength = 2000 };
                rows.Controls.Add(goal, 0, 1);
                var examples = Workspace.Toolbar();
                foreach (var title in new[] { "双驱差速小车", "四驱越野车", "模块化底盘", "双舵机机械臂", "电动升降台" })
                {
                    var sample = title;
                    examples.Controls.Add(Workspace.Button(sample, delegate { goal.Text = "设计一台" + sample; }));
                }
                rows.Controls.Add(examples, 0, 2);
                var tools = Workspace.Toolbar();
                var local = Workspace.Button("仿真迭代调参过障", "play", null, true);
                var quickTemplate = Workspace.Button("仅套用本地模板", "cube", null);
                var ai = Workspace.Button("用 AI 设计…", "ai", null);
                tools.Controls.AddRange(new Control[] { local, quickTemplate, ai });
                rows.Controls.Add(tools, 0, 3);
                var output = new TextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
                    BackColor = Theme.SurfaceAlt, ForeColor = Theme.Ink, BorderStyle = BorderStyle.None, AccessibleName = "结构与试算结果",
                    Text = "「仿真迭代调参过障」基于真实 MuJoCo 4.1.0 + ngspice 47 逐轮评估当前场地（挡墙、坡度、压降、熔断），自动加装测距/H 桥闭环或升级驱动直到通过。\r\n\r\n「用 AI 设计…」调用已配置的 OpenAI / Gemini / Claude 模型，经工具闭环识别场地、修改电路/装配并试跑验证。\r\n\r\n应用会替换当前积木与接线，保留场地和自定义键位。取消不会修改工程。" };
                rows.Controls.Add(output, 0, 4);
                var footer = Workspace.Toolbar();
                var apply = Workspace.Button("应用装配", "check", delegate { form.DialogResult = DialogResult.OK; }, true);
                var dismiss = Workspace.Button("取消", delegate { form.DialogResult = DialogResult.Cancel; });
                apply.Enabled = false;
                footer.Controls.AddRange(new Control[] { apply, dismiss });
                rows.Controls.Add(footer, 0, 5);
                form.CancelButton = dismiss;
                BlockAssembly draft = null;
                goal.TextChanged += delegate { draft = null; apply.Enabled = false; output.Text = "需求已改变，请重新生成草稿。"; };
                form.FormClosing += delegate { cancel.Cancel(); };
                var token = cancel.Token;
                Func<string, Task> generate = async mode =>
                {
                    var online = mode == "ai";
                    var optimize = mode == "optimize";
                    var request = goal.Text.Trim();
                    if (request.Length == 0) { output.Text = "请先填写需求。"; return; }
                    if (online && MessageBox.Show(form, "将向 " + model + " 发送需求和模型工具请求的装配数据，服务商可能收费。继续吗？",
                        "确认 AI 设计", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    apply.Enabled = local.Enabled = quickTemplate.Enabled = ai.Enabled = goal.Enabled = examples.Enabled = false;
                    output.Text = optimize ? "正在运行 MuJoCo + ngspice 多轮仿真迭代过障…" : "正在构建草稿并执行物理试算…";
                    draft = null;
                    try
                    {
                        var provider = online ? getProvider() : null;
                        var summary = await Task.Run(() =>
                        {
                            string source;
                            BlockAssembly robot;
                            string extraLog = "";
                            if (online)
                            {
                                var run = BlockAgent.Run(original, request, provider, 16, null, token);
                                if (!run.Finished || run.Draft == null || run.Steps.Count == 0 || Json.ToString(run.Draft) == Json.ToString(original))
                                    throw new InvalidOperationException("模型没有完成有效的装配修改，请检查需求或模型工具支持。");
                                robot = run.Draft;
                                source = "AI 草稿 · " + run.Provider + " · " + run.Steps.Count + " 次工具调用";
                            }
                            else if (optimize)
                            {
                                var solverBin = SpiceSolver.Find();
                                ISolver slv = !string.IsNullOrEmpty(solverBin) ? new SpiceSolver(solverBin) : null;
                                var opt = SandboxOptimizer.OptimizeForArena(original, request, slv, 6);
                                robot = opt.BestDraft;
                                source = "仿真迭代调参 · " + opt.Summary;
                                extraLog = "\r\n场地：" + opt.ArenaSummary + "\r\n" +
                                    string.Join("\r\n", opt.Iterations.Select(it =>
                                        string.Format("  第 {0} 轮 [{1}] {2} | X={3:F3} m, Vbus={4:F2} V, Ipk={5:F2} A, 碰撞={6}",
                                            it.Iteration, it.Passed ? "PASS" : "继续", it.Action, it.FinalX, it.MinBusVolts, it.PeakCurrentAmps, it.CollisionDetected ? "是" : "否")));
                            }
                            else
                            {
                                var kind = RobotWorkshop.Match(request);
                                robot = RobotWorkshop.Create(kind, original);
                                source = "本地模板 · " + kind + " · 只匹配基础结构，额外功能需自行确认";
                            }
                            token.ThrowIfCancellationRequested();
                            robot.Validate();
                            if (robot.Instances.Count == 0) throw new InvalidOperationException("草稿中没有零件。");
                            var s = robot.Summarize();
                            var parts = string.Join("、", robot.Instances.GroupBy(b => b.Type).Select(g => BlockCatalog.Get(g.Key).Name + " ×" + g.Count()));
                            var trial = MuJoCoSession.RunCoupledScenario(robot, 2, .75, 0, true);
                            if (trial.HasNaNOrDivergence) throw new InvalidOperationException("模型试算发散，未应用。");
                            var metrics = trial.Available ? string.Format("2 秒试算 · 油门 75%，转向 0，电源开\r\n末端 X {0:F3} m    峰值速度 {1:F2} m/s    峰值电流 {2:F2} A",
                                trial.FinalX, trial.MaxSpeedMps, trial.PeakCurrentAmps) : "未完成试算 · " + trial.Error;
                            draft = robot;
                            return source + extraLog + "\r\n" + string.Format("{0} 块积木    {1} 根导线    {2} 个执行器    {3:F3} kg", s.BlockCount, s.WireCount, s.ActuatorCount, s.TotalMassKg)
                                + "\r\n\r\n" + metrics + "\r\n\r\n" + parts + "\r\n" + string.Join("\r\n", s.Warnings)
                                + "\r\n应用将替换原装配和接线，保留场地及键位。";
                        }, token);
                        if (token.IsCancellationRequested) return;
                        output.Text = summary;
                        apply.Enabled = true;
                    }
                    catch (Exception ex) { if (!token.IsCancellationRequested) output.Text = ex.Message; }
                    finally { if (!token.IsCancellationRequested) local.Enabled = quickTemplate.Enabled = ai.Enabled = goal.Enabled = examples.Enabled = true; }
                };
                local.Click += async delegate { await generate("optimize"); };
                quickTemplate.Click += async delegate { await generate("template"); };
                ai.Click += async delegate { await generate("ai"); };
                return form.ShowDialog(owner) == DialogResult.OK ? draft : null;
            }
        }
    }
}
