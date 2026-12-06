using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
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
