using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        private async void OpenPowerReport()
        {
            if (running || instrumentRunning) return;
            try
            {
                var snapshot = Snapshot();
                var sourceRevision = revision;
                var solver = ActiveSolver();
                running = true;
                PowerReport report;
                try { report = await Task.Run(() => PowerReport.Calculate(snapshot, solver)); }
                finally { running = false; }
                if (sourceRevision != revision) { ScheduleSimulation(); return; }
                using (var dialog = Window("直流功率报告", 760, 480))
                {
                    var grid = MakeGrid();
                    grid.Dock = DockStyle.Fill;
                    grid.ReadOnly = true;
                    grid.Columns.Add("reference", "位号");
                    grid.Columns.Add("kind", "类型");
                    grid.Columns.Add("volts", "压差 (V)");
                    grid.Columns.Add("amps", "支路电流 (A)");
                    grid.Columns.Add("watts", "吸收功率 (W)");
                    foreach (var row in report.Branches)
                        grid.Rows.Add(row.Part, Circuit.Label(row.Kind), PowerNumber(row.Volts), PowerNumber(row.Amps), PowerNumber(row.Watts));
                    var summary = BarLabel("吸收 " + PowerNumber(report.AbsorbedWatts) + " W · 输出 " +
                        PowerNumber(report.SuppliedWatts) + " W" + (report.Complete ? "" : " · 部分支路缺少数据"));
                    summary.Dock = DockStyle.Top;
                    summary.Padding = new Padding(8, 6, 8, 6);
                    dialog.Controls.Add(grid);
                    dialog.Controls.Add(summary);
                    dialog.ShowDialog(this);
                }
            }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }

        private static string PowerNumber(double? value)
        {
            return value.HasValue ? value.Value.ToString("G7", CultureInfo.InvariantCulture) : "—";
        }

        private async void OpenAcPowerReport()
        {
            if (running || instrumentRunning) return;
            try
            {
                var snapshot = Snapshot();
                var sourceRevision = revision;
                var solver = ActiveSolver();
                running = true;
                AcPowerReport report;
                try { report = await Task.Run(() => PowerReport.CalculateAc(snapshot, solver)); }
                finally { running = false; }
                if (sourceRevision != revision) { ScheduleSimulation(); return; }

                using (var dialog = Window("交流功率、功率因数与相量图", 1040, 580))
                {
                    var split = new SplitContainer
                    {
                        Dock = DockStyle.Fill,
                        Orientation = Orientation.Vertical,
                        SplitterDistance = 580,
                        Panel1MinSize = 360,
                        Panel2MinSize = 320
                    };
                    var grid = MakeGrid();
                    grid.Dock = DockStyle.Fill;
                    grid.ReadOnly = true;
                    grid.Columns.Add("reference", "位号");
                    grid.Columns.Add("uRms", "Urms (V)");
                    grid.Columns.Add("uPhi", "∠U (°)");
                    grid.Columns.Add("iRms", "Irms (A)");
                    grid.Columns.Add("iPhi", "∠I (°)");
                    grid.Columns.Add("p", "有功 P (W)");
                    grid.Columns.Add("q", "无功 Q (var)");
                    grid.Columns.Add("s", "视在 S (VA)");
                    grid.Columns.Add("pf", "功率因数");
                    grid.Columns.Add("phi", "φ=∠U−∠I (°)");
                    grid.Columns.Add("nature", "性质");
                    foreach (var row in report.Branches)
                    {
                        grid.Rows.Add(row.Part, PowerNumber(row.VoltageRms), FormatAngle(row.VoltagePhaseDegrees),
                            PowerNumber(row.CurrentRms), FormatAngle(row.CurrentPhaseDegrees),
                            PowerNumber(row.ActiveWatts), PowerNumber(row.ReactiveVar), PowerNumber(row.ApparentVA),
                            row.PowerFactor.HasValue ? row.PowerFactor.Value.ToString("F4", CultureInfo.InvariantCulture) : "—",
                            FormatAngle(row.PhaseDegrees), row.Nature ?? "—");
                    }
                    var phasor = new PhasorCanvas { Dock = DockStyle.Fill };
                    phasor.SetReport(report);
                    split.Panel1.Controls.Add(grid);
                    split.Panel2.Controls.Add(phasor);

                    var freqText = report.FrequencyHz.HasValue
                        ? "基波 " + report.FrequencyHz.Value.ToString("G5", CultureInfo.InvariantCulture) + " Hz"
                        : "未检出周期";
                    var summary = BarLabel(freqText + " · 统计窗 " +
                        (report.WindowStartSeconds * 1000).ToString("G5", CultureInfo.InvariantCulture) + "–" +
                        (report.WindowEndSeconds * 1000).ToString("G5", CultureInfo.InvariantCulture) + " ms · 总吸收 P = " +
                        PowerNumber(report.AbsorbedActiveWatts) + " W · 电源输出 P = " + PowerNumber(report.SuppliedActiveWatts) + " W");
                    summary.Dock = DockStyle.Top;
                    summary.Padding = new Padding(8, 6, 8, 6);

                    var bar = Toolbar();
                    bar.Dock = DockStyle.Bottom;
                    bar.Controls.Add(Button("导出相量图 PNG…", "export", delegate
                    {
                        using (var save = new SaveFileDialog { Filter = "PNG 图片 (*.png)|*.png", FileName = "electroforge-phasor.png" })
                        {
                            if (save.ShowDialog(dialog) == DialogResult.OK)
                            {
                                phasor.ExportPng(save.FileName);
                                ShowMessage("已导出高清相量图 · " + Path.GetFileName(save.FileName));
                            }
                        }
                    }, true));
                    bar.Controls.Add(Button("导出功率表 CSV…", "export", delegate
                    {
                        using (var save = new SaveFileDialog { Filter = "CSV 表格 (*.csv)|*.csv", FileName = "electroforge-ac-power.csv" })
                        {
                            if (save.ShowDialog(dialog) == DialogResult.OK)
                            {
                                var csv = new StringBuilder();
                                csv.AppendLine("Part,Kind,Urms_V,Uphase_deg,Irms_A,Iphase_deg,Active_W,Reactive_var,Apparent_VA,PowerFactor,Phi_deg,Nature");
                                foreach (var row in report.Branches)
                                    csv.AppendLine(string.Join(",", row.Part, row.Kind,
                                        CsvNum(row.VoltageRms), CsvNum(row.VoltagePhaseDegrees),
                                        CsvNum(row.CurrentRms), CsvNum(row.CurrentPhaseDegrees),
                                        CsvNum(row.ActiveWatts), CsvNum(row.ReactiveVar),
                                        CsvNum(row.ApparentVA), CsvNum(row.PowerFactor),
                                        CsvNum(row.PhaseDegrees), row.Nature ?? ""));
                                File.WriteAllText(save.FileName, csv.ToString(), new UTF8Encoding(true));
                                ShowMessage("已导出交流功率表 · " + Path.GetFileName(save.FileName));
                            }
                        }
                    }));

                    dialog.Controls.Add(split);
                    dialog.Controls.Add(summary);
                    dialog.Controls.Add(bar);
                    dialog.ShowDialog(this);
                }
            }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }

        private static string FormatAngle(double? degrees)
        {
            return degrees.HasValue ? degrees.Value.ToString("0.00", CultureInfo.InvariantCulture) : "—";
        }

        private static string CsvNum(double? value)
        {
            return value.HasValue ? value.Value.ToString("G9", CultureInfo.InvariantCulture) : "";
        }

        private void OpenCourseCases()
        {
            if (running || instrumentRunning) return;
            using (var dialog = Window("大学电路课程验收案例（10 项）", 960, 560))
            {
                var split = new SplitContainer
                {
                    Dock = DockStyle.Fill,
                    Orientation = Orientation.Vertical,
                    SplitterDistance = 300,
                    Panel1MinSize = 240,
                    Panel2MinSize = 420
                };
                var list = new ListBox { Dock = DockStyle.Fill, AccessibleName = "课程实验列表", Font = Theme.Body };
                foreach (var item in CourseCases.All) list.Items.Add(item.Title);

                var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(8) };
                right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

                var theory = new Label { AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Theme.Ink, Font = Theme.Body, Margin = new Padding(2, 2, 2, 6) };
                var guide = new Label { AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(2, 0, 2, 8) };
                var grid = MakeGrid();
                grid.Dock = DockStyle.Fill;
                grid.ReadOnly = true;
                grid.Columns.Add("metric", "指标");
                grid.Columns.Add("formula", "理论公式");
                grid.Columns.Add("expected", "理论值");
                grid.Columns.Add("actual", "实测值");
                grid.Columns.Add("err", "相对误差");
                grid.Columns.Add("status", "结论");

                right.Controls.Add(theory, 0, 0);
                right.Controls.Add(guide, 0, 1);
                right.Controls.Add(grid, 0, 2);
                split.Panel1.Controls.Add(list);
                split.Panel2.Controls.Add(right);

                var bar = Toolbar();
                bar.Dock = DockStyle.Bottom;
                var loadBtn = Button("加载到画布", "open", delegate
                {
                    if (list.SelectedIndex < 0) return;
                    var info = CourseCases.All[list.SelectedIndex];
                    if (!CanReplace()) return;
                    var loaded = CourseCases.Create(info.Key);
                    foreach (var part in loaded.Parts) UseStandardSymbol(part);
                    SetProject(loaded, null);
                    ShowMessage("已载入 " + info.Title + " · 按 F5 运行仿真");
                    dialog.DialogResult = DialogResult.OK;
                    dialog.Close();
                }, true);
                var verifyBtn = Button("运行真实求解误差对照", "play", async delegate
                {
                    if (list.SelectedIndex < 0) return;
                    var info = CourseCases.All[list.SelectedIndex];
                    var solver = ActiveSolver();
                    grid.Rows.Clear();
                    grid.Rows.Add("正在调用 ngspice 求解…", "", "", "", "", "");
                    try
                    {
                        var report = await Task.Run(() => CourseCases.Verify(info.Key, solver));
                        grid.Rows.Clear();
                        foreach (var c in report.Checks)
                        {
                            var unit = string.IsNullOrEmpty(c.Unit) ? "" : " " + c.Unit;
                            var rel = c.RelativeErrorPercent.HasValue
                                ? c.RelativeErrorPercent.Value.ToString("0.000", CultureInfo.InvariantCulture) + "%"
                                : "Δ=" + c.AbsoluteError.ToString("G3", CultureInfo.InvariantCulture);
                            grid.Rows.Add(c.Metric, c.Formula,
                                c.Expected.ToString("G6", CultureInfo.InvariantCulture) + unit,
                                c.Actual.ToString("G6", CultureInfo.InvariantCulture) + unit,
                                rel, c.Passed ? "通过" : "超差");
                        }
                    }
                    catch (Exception error)
                    {
                        grid.Rows.Clear();
                        grid.Rows.Add("求解失败", error.Message, "", "", "", "失败");
                    }
                });
                bar.Controls.AddRange(new Control[] { loadBtn, verifyBtn });

                list.SelectedIndexChanged += delegate
                {
                    if (list.SelectedIndex < 0) return;
                    var info = CourseCases.All[list.SelectedIndex];
                    theory.Text = "理论基准：" + info.TheorySummary;
                    guide.Text = "操作说明：" + info.Instructions;
                    grid.Rows.Clear();
                };
                list.SelectedIndex = 0;

                dialog.Controls.Add(split);
                dialog.Controls.Add(bar);
                dialog.ShowDialog(this);
            }
        }

        private void ExportSchematicPng()
        {
            using (var save = new SaveFileDialog { Filter = "PNG 图片 (*.png)|*.png", FileName = "electroforge-schematic-gb.png" })
            {
                if (save.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    GbSchematicExport.SavePng(Snapshot(), save.FileName);
                    ShowMessage("已按《电路（第六版）》/ GB/T 4728 规范导出高清原理图 · " + Path.GetFileName(save.FileName));
                }
                catch (Exception error) { ShowMessage("导出原理图失败 · " + error.Message, true); }
            }
        }

        private async void ExportLabReport()
        {
            if (running || instrumentRunning) return;
            using (var save = new SaveFileDialog { Filter = "Markdown 实验报告 (*.md)|*.md", FileName = "electroforge-report.md" })
            {
                if (save.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var snapshot = Snapshot();
                    var solver = ActiveSolver();
                    var mode = new[] { "op", "tran", "dc", "ac" }[Math.Max(0, analysis.SelectedIndex)];
                    running = true;
                    LabReportData report;
                    try { report = await Task.Run(() => LabReport.Generate(snapshot, solver, mode)); }
                    finally { running = false; }
                    File.WriteAllText(save.FileName, report.Markdown, new UTF8Encoding(true));
                    ShowMessage("已生成实验报告 · " + Path.GetFileName(save.FileName));
                }
                catch (Exception error) { ShowMessage("生成实验报告失败 · " + error.Message, true); }
            }
        }

        private void OpenPluginCenter()
        {
            if (running || instrumentRunning || agentPanel.Running) return;
            using (var dialog = Window("插件管理中心", 690, 425))
            {
                var list = new ListBox { Dock = DockStyle.Left, Width = 245, AccessibleName = "已加载插件" };
                var info = new ListBox { Dock = DockStyle.Fill, AccessibleName = "选定插件的贡献" };
                var toolbar = Toolbar();
                toolbar.Dock = DockStyle.Bottom;
                var disable = Button("禁用选定插件", delegate
                {
                    var id = list.SelectedItem as string;
                    if (id != null) DisablePlugin(id);
                });
                var load = Button("加载本地 DLL…", delegate
                {
                    try { LoadPlugin(); }
                    catch (Exception error) { MessageBox.Show(dialog, error.Message, "插件加载失败"); }
                }, true);
                var catalog = Button("验证发布索引…", delegate
                {
                    try { OpenVerifiedCatalog(dialog); }
                    catch (Exception error) { MessageBox.Show(dialog, error.Message, "验证索引失败"); }
                });
                var defaultSolver = Button("恢复默认求解器", delegate
                {
                    if (solverExtension != null) SelectSolver(null);
                });
                Action describe = delegate
                {
                    info.Items.Clear();
                    info.Items.Add("当前求解器 · " + (solverExtension ?? "ngspice"));
                    var id = list.SelectedItem as string;
                    disable.Enabled = id != null;
                    defaultSolver.Enabled = solverExtension != null;
                    if (id == null) return;
                    foreach (var entry in new[] { "solver", "environment", "device", "agent", "format", "view" })
                        foreach (var item in plugins.Names(entry).Where(name => name.StartsWith(id + ":", StringComparison.Ordinal)))
                            info.Items.Add(entry + " · " + item.Substring(id.Length + 1));
                };
                Action refresh = delegate
                {
                    var previous = list.SelectedItem;
                    list.Items.Clear();
                    list.Items.AddRange(plugins.Installed());
                    if (previous != null && list.Items.Contains(previous)) list.SelectedItem = previous;
                    else if (list.Items.Count > 0) list.SelectedIndex = 0;
                    describe();
                };
                disable.Click += delegate { refresh(); };
                load.Click += delegate { refresh(); };
                defaultSolver.Click += delegate { describe(); };
                list.SelectedIndexChanged += delegate { describe(); };
                toolbar.Controls.AddRange(new Control[] { load, catalog, disable, defaultSolver });
                dialog.Controls.Add(info);
                dialog.Controls.Add(list);
                dialog.Controls.Add(toolbar);
                refresh();
                dialog.ShowDialog(this);
            }
        }

        private void OpenVerifiedCatalog(Form owner)
        {
            string index;
            using (var open = new OpenFileDialog { Filter = "签名插件索引 (*.json)|*.json" })
            {
                if (open.ShowDialog(owner) != DialogResult.OK) return;
                index = open.FileName;
            }
            var fingerprint = Ask("验证发布者", "输入通过独立渠道获得的发布者证书 SHA-256。索引旁需有同名 .sig 和 .cer 文件。",
                new[] { Tuple.Create("证书 SHA-256", "") });
            if (fingerprint == null) return;
            var catalog = PluginCatalog.Read(index, System.IO.Path.ChangeExtension(index, ".sig"),
                System.IO.Path.ChangeExtension(index, ".cer"), fingerprint[0].Trim());
            using (var dialog = Window("已验证的设备包索引", 690, 415))
            {
                var entries = new ListBox { Dock = DockStyle.Fill };
                entries.Items.AddRange(catalog.Entries.Select(entry => entry.Name + " · " + entry.Id + " · " + entry.Url).ToArray());
                var load = Button("校验本地设备包…", delegate
                {
                    if (entries.SelectedIndex < 0) return;
                    using (var file = new OpenFileDialog { Filter = "ElectroForge 设备包 (*.efdevice)|*.efdevice" })
                    {
                        if (file.ShowDialog(dialog) != DialogResult.OK) return;
                        try
                        {
                            var definition = PluginCatalog.LoadDevice(catalog.Entries[entries.SelectedIndex], file.FileName);
                            if (loadedModules.All(module => module.Id != definition.Id)) loadedModules.Add(definition);
                            MessageBox.Show(dialog, "已校验并注册 " + definition.Name + "。可从 Agent 模块库使用。", "设备包");
                        }
                        catch (Exception error) { MessageBox.Show(dialog, error.Message, "设备包验证失败"); }
                    }
                }, true);
                load.Dock = DockStyle.Bottom;
                dialog.Controls.Add(entries);
                dialog.Controls.Add(load);
                dialog.ShowDialog(owner);
            }
        }

        private void SelectSolver(string name)
        {
            solverExtension = name;
            revision++;
            results.ShowResult(null);
            InvalidateInstruments();
            clearDiagnosis();
            UpdateAgentActions();
            ScheduleSimulation();
            ShowMessage("仿真已切换到 " + (name ?? "ngspice"));
        }
    }
}
