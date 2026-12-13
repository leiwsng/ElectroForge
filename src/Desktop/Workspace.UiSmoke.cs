using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    /// <summary>
    /// Optional desktop self-check: --ui-smoke &lt;folder&gt;. It drives the real WinForms
    /// workbench (placement, wiring, panels, F5-equivalent runs, save/reopen) and captures
    /// composed screenshots with GDI. It is a diagnostic entry point, not a replacement for
    /// a person clicking through the application.
    /// </summary>
    internal sealed partial class Workspace
    {
        internal int RunUiSmoke(string output)
        {
            Directory.CreateDirectory(output);
            var log = new List<string>();
            var logPath = Path.Combine(output, "ui-smoke.log");
            var failures = 0;
            Action flush = delegate { try { File.WriteAllLines(logPath, log.ToArray(), System.Text.Encoding.UTF8); } catch (IOException) { } };
            Action<bool, string, string> check = delegate(bool ok, string name, string detail)
            {
                if (!ok) failures++;
                log.Add((ok ? "PASS " : "FAIL ") + name + (detail == null ? "" : " · " + detail));
                flush();
            };
            Action<string> note = delegate(string text) { log.Add("INFO " + text); flush(); };
            var file = Path.Combine(Path.GetTempPath(), "electroforge-ui-smoke-" + Guid.NewGuid().ToString("N") + ".efproj");
            try
            {
                note("STEP 显示工作台");
                Show();
                note("STEP 已显示窗口 " + Width + "×" + Height);
                live.Checked = false;
                rerun.Stop();
                WindowState = FormWindowState.Normal;
                Activate();
                Pump(700);
                note("STEP 显示后泵完成");
                var smokeSample = CreateWorkspaceSample(Samples.Divider);
                note("STEP 样例已创建");
                SetProject(smokeSample, null);
                note("STEP 工程已设置");
                Pump(500);
                note("STEP 设置后泵完成");
                Capture(output, "01-workbench", "启动后的中文工作台（分压示例）", check, note);

                // --- Component library: search, category, preview, placement -----------------
                var libraryCount = librarySymbols.Count;
                check(libraryCount > 100, "符号库已加载", libraryCount + " 个符号");
                check(instrumentsNode.Text == "虚拟仪器" && instrumentsNode.Nodes.Count >= 2, "侧栏虚拟仪器区域存在",
                    instrumentsNode.Nodes.Count + " 个分组");
                note("STEP 元件库搜索");
                librarySearch.Text = "1N4148";
                Pump(400);
                var hit = searchResults.TreeView == explorer && searchResults.Nodes.Count > 0;
                check(hit, "搜索 1N4148 返回结果", searchResults.Text);
                var firstLeaf = FirstLeaf(searchResults);
                check(firstLeaf != null && firstLeaf.Text.StartsWith("1N4148", StringComparison.OrdinalIgnoreCase),
                    "首条结果为 1N4148", firstLeaf == null ? "无" : firstLeaf.Text);
                if (firstLeaf != null) explorer.SelectedNode = firstLeaf;
                Pump(200);
                check(libraryDetail.TitleText == "1N4148", "选中符号显示预览与端子", "详情标题 " + libraryDetail.TitleText);
                Capture(output, "02-library-search", "按型号搜索 1N4148 并显示符号预览", check, note);
                var diodeChoice = SearchParts(librarySymbols.Values, "1N4148", false).FirstOrDefault();
                if (diodeChoice != null)
                {
                    PlacePartChoice(diodeChoice, new PointF(640, 250));
                    Pump(300);
                    var placed = view.DisplayedProject.Parts.FirstOrDefault(part => part.LibrarySymbol != null &&
                        part.LibrarySymbol.EndsWith(":1N4148", StringComparison.OrdinalIgnoreCase));
                    check(placed != null && placed.ImportedSymbol != null, "从搜索结果放置到画布",
                        placed == null ? "未找到 1N4148" : placed.Designator + " · " + placed.LibrarySymbol);
                    if (placed != null)
                    {
                        ChangeSchematic(() => SchematicConnections.RemoveItem(Snapshot(), placed.Id));
                        Pump(200);
                    }
                }
                librarySearch.Clear();
                Pump(300);
                check(kiCadNode.Nodes.Count >= 5, "元件树包含收藏/最近/分类/导入", kiCadNode.Nodes.Count + " 个顶层节点");

                // --- Scope: place, wire, panel, run, canvas readout ---------------------------
                note("STEP 放置示波器");
                AddSchematicItem(SchematicEditor.ScopeItem, new PointF(560, 96));
                Pump(200);
                var scopeOne = view.DisplayedProject.Oscilloscopes.First();
                WireInstrument(scopeOne.Id, 0, view.DisplayedProject.Parts[2].Id, 0);
                WireInstrument(scopeOne.Id, 1, view.DisplayedProject.Parts[2].Id, 1);
                WireInstrument(scopeOne.Id, 2, view.DisplayedProject.Parts[0].Id, 0);
                WireInstrument(scopeOne.Id, 3, view.DisplayedProject.Parts[0].Id, 1);
                Pump(250);
                var scopeNode = instrumentsNode.Nodes.Cast<TreeNode>().SelectMany(Family).FirstOrDefault(node =>
                    node.Tag is SchematicInstrument && ((SchematicInstrument)node.Tag).Id == scopeOne.Id);
                check(scopeNode != null && scopeNode.Text.Contains("A+B 已接"), "仪器区域显示示波器接线状态",
                    scopeNode == null ? "未找到节点" : scopeNode.Text);
                note("STEP 打开示波器面板");
                OpenInstrumentPanel(scopeOne.Id);
                Pump(500);
                var scopeWindow = instrumentWindows[scopeOne.Id];
                check(scopeWindow.Form.Visible && scopeWindow.Form.Text.StartsWith("示波器 1", StringComparison.Ordinal),
                    "双击仪器打开独立面板", scopeWindow.Form.Text);
                PumpTask(RunInstrument(scopeOne.Id));
                Pump(400);
                check(scopeWindow.Scope.StatusText.Contains("瞬态"), "示波器面板运行瞬态", scopeWindow.Scope.StatusText);
                check(scopeWindow.Scope.ConnectionTextA.Contains("V(out)"), "A 通道读数目标为 V(out)",
                    scopeWindow.Scope.ConnectionTextA);
                check(scopeWindow.Scope.CanvasReadingA.Replace(" ", "").StartsWith("2.5", StringComparison.Ordinal),
                    "A 通道游标读数 2.5 V", scopeWindow.Scope.CanvasReadingA);
                check(scopeWindow.Scope.StatsTextA.Contains("有效值"), "示波器显示有效值统计", scopeWindow.Scope.StatsTextA);
                Activate();
                Pump(300);
                Capture(output, "03-scope-panel", "示波器 1 面板与画布接线标记", check, note);

                // --- A second scope stays independent ---------------------------------------
                AddSchematicItem(SchematicEditor.ScopeItem, new PointF(560, 280));
                Pump(200);
                var scopeTwo = view.DisplayedProject.Oscilloscopes.Last();
                WireInstrument(scopeTwo.Id, 0, view.DisplayedProject.Parts[0].Id, 0);
                WireInstrument(scopeTwo.Id, 1, view.DisplayedProject.Parts[0].Id, 1);
                OpenInstrumentPanel(scopeTwo.Id);
                Pump(400);
                var secondWindow = instrumentWindows[scopeTwo.Id];
                PumpTask(RunInstrument(scopeTwo.Id));
                Pump(300);
                check(secondWindow.Scope.CanvasReadingA.Replace(" ", "").StartsWith("5", StringComparison.Ordinal),
                    "示波器 2 独立读取 5 V", secondWindow.Scope.CanvasReadingA);
                check(scopeWindow.Scope.CanvasReadingA != secondWindow.Scope.CanvasReadingA, "两台示波器读数互不影响",
                    scopeWindow.Scope.CanvasReadingA + " / " + secondWindow.Scope.CanvasReadingA);
                check(scopeWindow.Scope.SelectTimebase(2), "示波器 1 改为 2 ms/格", null);
                Pump(200);
                check(scopeWindow.Scope.TimebaseText.StartsWith("2", StringComparison.Ordinal) &&
                    secondWindow.Scope.TimebaseText == "全程", "时基设置各自独立",
                    scopeWindow.Scope.TimebaseText + " / " + secondWindow.Scope.TimebaseText);
                scopeWindow.Scope.SetCursorSeconds(false, 0.001);
                scopeWindow.Scope.SetCursorSeconds(true, 0.0005);
                Pump(200);
                check(scopeWindow.Scope.CanvasReadingA.Length > 0, "双游标可在面板设置",
                    scopeWindow.Scope.CanvasReadingA);
                secondWindow.Form.Hide();
                Pump(200);

                // --- Voltmeter in parallel ---------------------------------------------------
                var beforeMeters = view.DisplayedProject.Oscilloscopes.Count;
                note("STEP 放置电压表");
                AddSchematicItem(SchematicEditor.VoltmeterItem, new PointF(760, 150));
                Pump(200);
                var voltmeter = view.DisplayedProject.Oscilloscopes.Last();
                WireInstrument(voltmeter.Id, 0, view.DisplayedProject.Parts[2].Id, 0);
                WireInstrument(voltmeter.Id, 1, view.DisplayedProject.Parts[2].Id, 1);
                OpenInstrumentPanel(voltmeter.Id);
                Pump(400);
                var voltWindow = instrumentWindows[voltmeter.Id];
                PumpTask(RunInstrument(voltmeter.Id));
                Pump(300);
                check(voltWindow.Meter.ReadingText.StartsWith("2.4998", StringComparison.Ordinal),
                    "电压表并联读 2.499875 V（含 10 MΩ 负载）", voltWindow.Meter.ReadingText);
                check(voltWindow.Meter.TargetText.Contains("V(out) − V(0)"), "电压表目标与正方向", voltWindow.Meter.TargetText);

                // --- Ammeter in series -------------------------------------------------------
                var meterProject = Snapshot();
                var source = meterProject.Parts[0];
                var upper = meterProject.Parts[1];
                var bridge = meterProject.Wires.FirstOrDefault(wire =>
                    (wire.From.Id == source.Id && wire.To.Id == upper.Id) || (wire.From.Id == upper.Id && wire.To.Id == source.Id));
                if (bridge != null) ChangeSchematic(() => SchematicConnections.RemoveWire(Snapshot(), bridge.Id));
                Pump(200);
                ChangeSchematic(() =>
                {
                    var draft = Snapshot();
                    draft.Parts[1].Positive = "in";
                    return draft;
                });
                Pump(200);
                note("STEP 放置电流表");
                AddSchematicItem(SchematicEditor.AmmeterItem, new PointF(300, 240));
                Pump(200);
                var ammeter = view.DisplayedProject.Oscilloscopes.Last();
                WireInstrument(ammeter.Id, 0, view.DisplayedProject.Parts[0].Id, 0);
                WireInstrument(ammeter.Id, 1, view.DisplayedProject.Parts[1].Id, 0);
                OpenInstrumentPanel(ammeter.Id);
                Pump(400);
                var ampWindow = instrumentWindows[ammeter.Id];
                PumpTask(RunInstrument(ammeter.Id));
                Pump(300);
                // The 10 MΩ voltmeter is still across R2 when the 0.1 Ω ammeter is inserted.
                var loadedR2 = 1.0 / (1.0 / 1000 + 1.0 / 1e7);
                var expectedMa = 5000.0 / (1000 + 0.1 + loadedR2);
                check(ampWindow.Meter.ReadingText == expectedMa.ToString("G8", CultureInfo.InvariantCulture) + " mA",
                    "双表同时接入时的串联电流", ampWindow.Meter.ReadingText);
                var screen = Screen.FromControl(this).WorkingArea;
                voltWindow.Form.Location = new Point(screen.Left + 12, screen.Top + 12);
                ampWindow.Form.Location = new Point(Math.Max(screen.Left + 12, screen.Right - ampWindow.Form.Width - 12), screen.Top + 12);
                voltWindow.Form.Show();
                voltWindow.Form.BringToFront();
                ampWindow.Form.BringToFront();
                Pump(400);
                Capture(output, "04-meter-panels", "电压表与电流表独立面板（电压表并联、电流表串联）", check, note);
                voltWindow.Form.Hide();
                check(view.DisplayedProject.Oscilloscopes.Count == beforeMeters + 2, "工程记录全部虚拟仪器",
                    view.DisplayedProject.Oscilloscopes.Count + " 台");

                // --- Editing invalidates old readings ---------------------------------------
                ChangeSchematic(() =>
                {
                    var draft = Snapshot();
                    draft.Parts[2].Value = 2000;
                    return draft;
                });
                Pump(400);
                check(voltWindow.Meter.ReadingText == "—", "修改电路后旧读数失效", voltWindow.Meter.ReadingText);
                check(scopeWindow.Scope.StatusText.Contains("尚未运行"), "示波器波形同步失效", scopeWindow.Scope.StatusText);
                PumpTask(RunInstrument(ammeter.Id));
                Pump(300);
                check(ampWindow.Meter.ReadingText.StartsWith("1.66", StringComparison.Ordinal),
                    "修改后重新测量得到新电流", ampWindow.Meter.ReadingText);

                // --- Save and reopen ----------------------------------------------------------
                note("STEP 保存并重开");
                ProjectStore.Save(file, Snapshot());
                SetProject(ProjectStore.Load(file), null);
                Pump(500);
                check(instrumentWindows.Count == 0, "重开工程后旧面板关闭", instrumentWindows.Count + " 个残留");
                check(view.DisplayedProject.Oscilloscopes.Count == beforeMeters + 2, "仪器随工程保存/重开",
                    view.DisplayedProject.Oscilloscopes.Count + " 台");
                var reScope = view.DisplayedProject.Oscilloscopes.First(item => item.Id == scopeOne.Id);
                check(reScope.TimebaseMsPerDiv == 2 && reScope.Cursor2Seconds.HasValue, "示波器时基与游标已保存",
                    reScope.TimebaseMsPerDiv + " ms/格");
                OpenInstrumentPanel(reScope.Id);
                Pump(400);
                var reopenedScope = instrumentWindows[reScope.Id];
                check(reopenedScope.Scope.TimebaseText.StartsWith("2", StringComparison.Ordinal), "重开后恢复 2 ms/格",
                    reopenedScope.Scope.TimebaseText);
                PumpTask(RunInstrument(reScope.Id));
                Pump(300);
                check(reopenedScope.Scope.StatusText.Contains("瞬态"), "重开后可继续运行", reopenedScope.Scope.StatusText);

                // --- Narrow window ------------------------------------------------------------
                note("STEP 窄窗布局");
                var restore = Size;
                Size = MinimumSize;
                Pump(600);
                Activate();
                Pump(300);
                Capture(output, "05-narrow", "最小窗口 860×575 下的中文布局", check, note);
                check(view.Width > 200 && explorer.Width > 150, "窄窗保留画布与浏览器", view.Width + "px / " + explorer.Width + "px");
                Size = restore;
                Pump(400);

                note("STEP 带接线的机电沙盒场地撤销、重做和存储");
                CloseAllInstrumentPanels();
                var sandbox = Project.Create("造场验收");
                sandbox.Blocks = BlockAssembly.DemoCar();
                sandbox.Blocks.Environment = BlockEnvironment.Default();
                int netCount;
                BlockCircuitSync.SyncToProject(sandbox.Blocks, sandbox, out netCount);
                SetProject(sandbox, null);
                SetStage(1);
                Pump(400);
                var forge = modelView.Controls.OfType<Forge3DView>().Single();
                var beforeWires = Json.ToString(project.Blocks.Wires);
                var beforeParts = Json.ToString(project.Parts);
                forge.ApplyArenaPreset(BlockEnvironment.PresetBumpsSteps);
                check(project.Blocks.Environment.Obstacles.Count > 0, "应用障碍场地", null);
                forge.HandleForgeShortcut(Keys.Control | Keys.Z);
                check(project.Blocks.Environment.Obstacles.Count == 0, "带接线装配撤销场地", null);
                forge.HandleForgeShortcut(Keys.Control | Keys.Y);
                check(project.Blocks.Environment.Obstacles.Count > 0, "带接线装配重做场地", null);
                check(project.Parts.Count > 0 && project.Blocks.Wires.Count > 0 &&
                    Json.ToString(project.Blocks.Wires) == beforeWires && Json.ToString(project.Parts) == beforeParts,
                    "场地修改保留接线和原理图", null);
                var arenaFile = Path.ChangeExtension(file, ".arena.efproj");
                try
                {
                    ProjectStore.Save(arenaFile, Snapshot(false));
                    var restored = ProjectStore.Load(arenaFile);
                    check(restored.Blocks.Environment.Preset == BlockEnvironment.PresetBumpsSteps &&
                        Json.ToString(restored.Blocks.Wires) == beforeWires, "场地及导线随工程保存重开", null);
                }
                finally { if (File.Exists(arenaFile)) File.Delete(arenaFile); }
            }
            catch (Exception error)
            {
                failures++;
                log.Add("FAIL 桌面自检异常 · " + error);
                try { Capture(output, "99-failure", "自检失败时的界面", check, note); }
                catch (Exception) { }
            }
            finally
            {
                try { if (File.Exists(file)) File.Delete(file); }
                catch (IOException) { }
                log.Add("RESULT " + (failures == 0 ? "PASS" : "FAIL") + " · " + failures + " 项失败");
                File.WriteAllLines(Path.Combine(output, "ui-smoke.log"), log.ToArray());
                CloseAllInstrumentPanels();
                Hide();
            }
            return failures == 0 ? 0 : 1;
        }

        private static IEnumerable<TreeNode> Family(TreeNode node)
        {
            yield return node;
            foreach (TreeNode child in node.Nodes)
                foreach (var item in Family(child)) yield return item;
        }

        private static TreeNode FirstLeaf(TreeNode node)
        {
            foreach (TreeNode child in node.Nodes)
            {
                var leaf = FirstLeaf(child);
                if (leaf != null) return leaf;
            }
            return node.Nodes.Count == 0 && node.Tag != null ? node : null;
        }

        private void WireInstrument(string instrumentId, int pin, string itemId, int itemPin)
        {
            var terminal = new SchematicTerminal(instrumentId, pin);
            ChangeSchematic(() => SchematicConnections.Connect(Snapshot(), terminal, new SchematicTerminal(itemId, itemPin)));
            Pump(80);
        }

        private void PumpTask(Task task)
        {
            var deadline = Environment.TickCount + 30000;
            while (!task.IsCompleted && Environment.TickCount < deadline)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            if (!task.IsCompleted) throw new TimeoutException("界面任务在 30 秒内未完成。");
            Application.DoEvents();
            if (task.IsFaulted) throw task.Exception.GetBaseException();
            Pump(250);
        }

        private void Pump(int milliseconds)
        {
            var deadline = Environment.TickCount + milliseconds;
            while (Environment.TickCount < deadline)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
        }

        /// <summary>Captures the composed desktop area of the workbench and any panel that is
        /// currently floating above it, so occlusion and focus states are visible.</summary>
        private new void Capture(string folder, string name, string caption, Action<bool, string, string> check, Action<string> note)
        {
            Activate();
            Pump(250);
            var area = Bounds;
            foreach (var window in instrumentWindows.Values)
                if (window.Form.Visible) area = Rectangle.Union(area, window.Form.Bounds);
            area.Inflate(10, 10);
            var screen = Screen.FromControl(this).WorkingArea;
            area = Rectangle.Intersect(area, screen);
            if (area.Width < 40 || area.Height < 40) area = screen;
            var path = Path.Combine(folder, name + ".png");
            try
            {
                using (var bitmap = new Bitmap(area.Width, area.Height))
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CopyFromScreen(area.Location, Point.Empty, area.Size);
                    bitmap.Save(path, ImageFormat.Png);
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                using (var bitmap = new Bitmap(Math.Max(1, Width), Math.Max(1, Height)))
                {
                    DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(path, ImageFormat.Png);
                }
            }
            note("截图 " + name + ".png · " + area.Width + "×" + area.Height + " · " + caption);
            check(File.Exists(path), "截图生成 " + name, new FileInfo(path).Length + " 字节");
        }
    }
}
