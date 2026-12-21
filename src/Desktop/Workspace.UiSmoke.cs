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

                var fittedZoom = view.ZoomFactor;
                var zoomAnchor = new Point(341, 187);
                var zoomRevision = revision;
                view.ZoomByWheel(30, zoomAnchor);
                check(view.ZoomFactor > fittedZoom && view.ZoomFactor < fittedZoom * 1.14f,
                    "小幅滚轮输入立即开始缩放", null);
                view.ZoomByWheel(90, zoomAnchor);
                Pump(180);
                check(Math.Abs(view.ZoomFactor - fittedZoom * 1.14f) < 0.00001f,
                    "连续滚轮累计保持原有倍率", null);
                view.ZoomByWheel(-120, zoomAnchor);
                view.Zoom(0.2f);
                view.FitAll();
                Pump(180);
                check(view.ZoomFactor == fittedZoom && revision == zoomRevision,
                    "适应画布取消未完成的缩放且不修改工程", null);

                // --- Component library: search, category, preview, placement -----------------
                var libraryCount = librarySymbols.Count;
                check(libraryCount > 100, "符号库已加载", libraryCount + " 个符号");
                check(instrumentsNode.Text == "虚拟仪器" && instrumentsNode.Nodes.Count >= 2, "侧栏虚拟仪器区域存在",
                    instrumentsNode.Nodes.Count + " 个分组");
                check(File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "docs", "guide.html")) &&
                    BuildCommands().Any(c => c.Shortcut == "F1" && c.Title.Contains("使用指南")), "离线指南与命令入口", null);
                check(BuildCommands().Any(c => c.Shortcut == "F5" && c.Title == "运行仿真"), "2D 命令箱 F5 运行仿真", null);
                check(Waveform.Envelope(new double[] { 0, 8, -3, 0, 0 }, 5, 5).SequenceEqual(new[] { 0, 1, 2 }),
                    "波形缩放保留单点正负尖峰", null);
                var bad = new Simulation { Analysis = "tran", Time = new List<double> { 0, 1 },
                    Signals = new List<Signal> { new Signal { Name = "v(out)", Unit = "V", Values = new List<double> { 0, double.NaN } } } };
                try { ValidateReadings(bad, "tran"); check(false, "非有限采样被拒绝", null); }
                catch (InvalidDataException) { check(true, "非有限采样被拒绝", null); }
                var canvasBeforeSolve = view.ClientSize;
                PumpTask(() => Run(true, "op"));
                Pump(300);
                var resultHost = results.FindForm();
                if (resultHost == null || resultHost == this || !resultHost.Visible || resultHost.Modal ||
                    view.ClientSize != canvasBeforeSolve)
                    throw new InvalidOperationException("仿真结果必须在独立非模态窗口中显示且画布尺寸不变。");
                check(true, "独立结果窗口不压缩原理图", view.ClientSize.ToString());
                resultHost.Close();
                Pump(100);
                check(!resultHost.Visible && !resultHost.IsDisposed && results.HasResult, "关闭窗口保留有效结果", null);
                ShowDetails(1);
                Pump(150);
                check(resultHost.Visible && results.FindForm() == resultHost && details.SelectedIndex == 1,
                    "测量分析重新打开同一结果窗口", null);
                check(results.CanExportSignals && !results.CanExportWaveform && lastSolvedRevision == revision &&
                    project.Blocks == null, "纯 2D 工作点可导出 CSV 且未创建装配", null);
                PumpTask(() => Run(true, "tran"));
                Pump(300);
                check(results.CanExportWaveform, "瞬态允许导出波形", null);
                check(resultHost == results.FindForm() && resultHost.Visible && view.ClientSize == canvasBeforeSolve,
                    "再次求解复用独立窗口", null);
                ShowDetails(2);
                check(details.SelectedIndex == 2 && details.FindForm() == resultHost, "诊断在独立窗口显示", null);
                ShowDetails(0);
                check(details.SelectedIndex == 0 && details.FindForm() == resultHost, "元件表在独立窗口显示", null);
                ShowDetails(1);
                TogglePauseSimulation();
                Changed();
                check(!results.CanExportSignals && !results.CanExportWaveform, "冻结后编辑禁止导出旧结果", null);
                TogglePauseSimulation();
                SetProject(smokeSample, null);
                check(!resultHost.Visible && !results.HasResult, "切换工程隐藏结果窗口并清除旧读数", null);
                explorer.SelectedNode = instrumentsNode;
                check(!libraryDetail.Visible, "选择分类时收起空白元件预览", null);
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
                check(libraryDetail.Visible && libraryDetail.TitleText == "1N4148", "选中符号显示预览与端子", "详情标题 " + libraryDetail.TitleText);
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
                PumpTask(() => RunInstrument(scopeOne.Id));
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

                using (var testScope = new ScopePanel(new SchematicInstrument { Kind = SchematicInstrument.Scope,
                    TimebaseMsPerDiv = 0.5 }, null, delegate { }, delegate { }))
                {
                    var series = new Signal { Name = "ramp", Unit = "V", Values = new List<double> { 0, 1, 2, 3, 4 } };
                    var transient = new Simulation { Analysis = "tran", Time = new List<double> { 0, .001, .002, .003, .004 } };
                    testScope.ShowResult(transient, series, null, "ramp", "未接", "统计区间测试");
                    check(testScope.StatsTextA.Contains("峰值 2 V") && testScope.StatsTextA.Contains("平均 1 V"),
                        "0.5 ms/格时仅统计画面起始 2 ms", testScope.StatsTextA);

                    // P1: delayed step (flat 0..6 ms, 5 V step 6..10 ms) - flat-window hint, pan/jump, cursors, stats, CSV export, reset
                    var stepTime = new List<double>();
                    var stepVals = new List<double>();
                    for (var i = 0; i <= 100; i++)
                    {
                        var t = i * 0.0001; // 0..10 ms
                        stepTime.Add(t);
                        stepVals.Add(t < 0.006 ? 0.0 : 5.0);
                    }
                    var delayedSig = new Signal { Name = "v(step)", Unit = "V", Values = stepVals };
                    var delayedSim = new Simulation { Analysis = "tran", Solver = "ngspice-test", Time = stepTime, Signals = new List<Signal> { delayedSig } };
                    testScope.ShowResult(delayedSim, delayedSig, delayedSig, "V(step) − GND", "V(step) − GND", "延迟阶跃测试");
                    check(testScope.WindowHintText.Contains("当前窗口无变化") && testScope.WindowHintText.Contains("6"),
                        "固定时基初始平直窗口显示无变化提示并标出变化时刻", testScope.WindowHintText);
                    check(testScope.StatsTextA.Contains("峰值 0 V"), "平直窗口统计为 0 V", testScope.StatsTextA);
                    check(testScope.JumpToFirstChange(), "跳到变化定位到阶跃窗口", null);
                    check(string.IsNullOrEmpty(testScope.WindowHintText) &&
                        testScope.ScopeStartSeconds >= 0.005 && testScope.ScopeStartSeconds <= 0.006 &&
                        testScope.ScopeEndSeconds >= 0.007,
                        "跳转后窗口覆盖阶跃且无变化提示消失",
                        (testScope.ScopeStartSeconds * 1000).ToString("F2", CultureInfo.InvariantCulture) + "–" +
                        (testScope.ScopeEndSeconds * 1000).ToString("F2", CultureInfo.InvariantCulture) + " ms");
                    testScope.SetCursorSeconds(false, 0.0056);
                    testScope.SetCursorSeconds(true, 0.0066);
                    check(testScope.CanvasReadingA.Replace(" ", "").StartsWith("0", StringComparison.Ordinal) &&
                        testScope.CanvasReadingB.Replace(" ", "").StartsWith("5", StringComparison.Ordinal),
                        "平移窗口内双游标读数与阶跃一致",
                        testScope.CanvasReadingA + " / " + testScope.CanvasReadingB);
                    check(testScope.StatsTextA.Contains("峰值 5 V") && testScope.StatsTextA.Contains("峰峰 5 V"),
                        "平移窗口统计反映阶跃幅值", testScope.StatsTextA);
                    var scopedCsv = Path.Combine(output, "delayed-step-window.csv");
                    var scopedNotes = testScope.ExportTo(scopedCsv);
                    var csvLines = File.ReadAllLines(scopedCsv);
                    var firstRowT = double.Parse(csvLines[1].Split(',')[0], CultureInfo.InvariantCulture);
                    var lastRowT = double.Parse(csvLines[csvLines.Length - 1].Split(',')[0], CultureInfo.InvariantCulture);
                    var notesBody = File.ReadAllText(scopedNotes);
                    check(Math.Abs(firstRowT - testScope.ScopeStartSeconds) < 1e-6 &&
                        Math.Abs(lastRowT - testScope.ScopeEndSeconds) < 1e-6 &&
                        notesBody.Contains("示波器显示窗口"),
                        "延迟阶跃导出 CSV 与说明范围与显示窗口一致",
                        firstRowT + ".." + lastRowT + " s (" + (csvLines.Length - 1) + " 行)");
                    testScope.ResetToFullRange();
                    check(testScope.TimebaseText == "全程" && Math.Abs(testScope.ScopeStartSeconds) < 1e-9 &&
                        Math.Abs(testScope.ScopeEndSeconds - 0.01) < 1e-9 && string.IsNullOrEmpty(testScope.WindowHintText),
                        "回到全程恢复完整时程", testScope.TimebaseText);
                }

                // --- A second scope stays independent ---------------------------------------
                AddSchematicItem(SchematicEditor.ScopeItem, new PointF(560, 280));
                Pump(200);
                var scopeTwo = view.DisplayedProject.Oscilloscopes.Last();
                WireInstrument(scopeTwo.Id, 0, view.DisplayedProject.Parts[0].Id, 0);
                WireInstrument(scopeTwo.Id, 1, view.DisplayedProject.Parts[0].Id, 1);
                OpenInstrumentPanel(scopeTwo.Id);
                Pump(400);
                var secondWindow = instrumentWindows[scopeTwo.Id];
                check(!scopeWindow.Form.Visible && secondWindow.Form.Visible, "切换仪器时只显示当前窗口", null);
                PumpTask(() => RunInstrument(scopeTwo.Id));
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
                PumpTask(() => RunInstrument(voltmeter.Id));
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
                PumpTask(() => RunInstrument(ammeter.Id));
                Pump(300);
                // The 10 MΩ voltmeter is still across R2 when the 0.1 Ω ammeter is inserted.
                var loadedR2 = 1.0 / (1.0 / 1000 + 1.0 / 1e7);
                var expectedMa = 5000.0 / (1000 + 0.1 + loadedR2);
                check(ampWindow.Meter.ReadingText == expectedMa.ToString("G8", CultureInfo.InvariantCulture) + " mA",
                    "双表同时接入时的串联电流", ampWindow.Meter.ReadingText);
                OpenInstrumentPanel(voltmeter.Id, ammeter.Id);
                Pump(400);
                check(voltWindow.Form.Visible && ampWindow.Form.Visible &&
                    !voltWindow.Form.Bounds.IntersectsWith(ampWindow.Form.Bounds) &&
                    instrumentWindows.Values.Count(item => item.Form.Visible) == 2, "并排对比两台表计，窗口不重叠", null);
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
                PumpTask(() => RunInstrument(ammeter.Id));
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
                PumpTask(() => RunInstrument(reScope.Id));
                Pump(300);
                check(reopenedScope.Scope.StatusText.Contains("瞬态"), "重开后可继续运行", reopenedScope.Scope.StatusText);

                // Curves and DC instruments must follow one revision, even for unopened meters.
                live.Checked = true;
                rerun.Stop();
                PumpTask(() => Run(false, "op"));
                check(!detailsWindow.Visible && scopeResult != null && meterResult != null &&
                    !instrumentWindows.ContainsKey(ammeter.Id) && canvasReadings[ammeter.Id][0].StartsWith("1.66", StringComparison.Ordinal),
                    "实时联动按需计算瞬态和工作点，不弹窗，未打开的电流表同步显示", canvasReadings[ammeter.Id][0]);
                ChangeSchematic(() =>
                {
                    var draft = Snapshot();
                    draft.Parts[2].Value = 1000;
                    return draft;
                });
                check(rerun.Enabled, "编辑电路后自动安排实时求解", null);
                rerun.Stop();
                PumpTask(() => Run(false, "tran"));
                check(canvasReadings[ammeter.Id][0].StartsWith("2.5", StringComparison.Ordinal) &&
                    reopenedScope.Scope.CanvasReadingA.StartsWith("2.499", StringComparison.Ordinal),
                    "改阻值后画布表计与示波器同步更新", canvasReadings[ammeter.Id][0] + " / " + reopenedScope.Scope.CanvasReadingA);
                live.Checked = false;

                var bench = ProjectStore.Copy(Snapshot());
                foreach (var kind in new[] { SchematicInstrument.Multimeter, SchematicInstrument.Wattmeter,
                    SchematicInstrument.LogicAnalyzer, SchematicInstrument.FunctionGenerator, SchematicInstrument.BodePlotter })
                {
                    var added = SchematicConnections.PlaceInstrument(bench, kind, 800, 300);
                    var panel = EnsureInstrumentWindow(bench, added);
                    check(panel.Body != null && panel.Body.Controls.Count > 0, "仪器面板初始化", kind);
                    CloseInstrumentPanel(added.Id);
                }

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
                // P1 verification: pure 2D startup & simulation never probe MuJoCo until first 3D entry
                check(MuJoCoRuntime.ProbeCount == 0 && modelView == null,
                    "纯 2D 启动与仿真全程未探测 MuJoCo", "ProbeCount=" + MuJoCoRuntime.ProbeCount);

                // P1 verification: batched parallel live-sync refresh & rapid-edit stale-reading guard
                var syncProject = CreateWorkspaceSample(Samples.Divider);
                SetProject(syncProject, null);
                AddSchematicItem(SchematicEditor.VoltmeterItem, new PointF(740, 140));
                AddSchematicItem(SchematicEditor.ScopeItem, new PointF(560, 96));
                var syncVolt = view.DisplayedProject.Oscilloscopes[0];
                var syncScope = view.DisplayedProject.Oscilloscopes[1];
                WireInstrument(syncVolt.Id, 0, view.DisplayedProject.Parts[2].Id, 0);
                WireInstrument(syncVolt.Id, 1, view.DisplayedProject.Parts[2].Id, 1);
                WireInstrument(syncScope.Id, 0, view.DisplayedProject.Parts[2].Id, 0);
                WireInstrument(syncScope.Id, 1, view.DisplayedProject.Parts[2].Id, 1);
                check(BuildCommands().Any(c => c.Title == "整理布局与避障布线"), "命令箱包含整理布局与避障布线", null);
                TidySchematicLayout();
                Pump(120);
                var tidyAudit = SchematicLayout.Audit(Snapshot(false));
                check(tidyAudit.ItemOverlaps == 0 && tidyAudit.WireBodyCollisions == 0 && tidyAudit.Score >= 90,
                    "桌面一键整理布局与避障布线无重叠无穿件",
                    "score=" + tidyAudit.Score + " overlaps=" + tidyAudit.ItemOverlaps + " bodyHits=" + tidyAudit.WireBodyCollisions);
                UndoSchematic();
                Pump(80);
                OpenInstrumentPanel(syncVolt.Id);
                Pump(150);
                live.Checked = true;
                rerun.Stop();
                var refreshesBefore = instrumentRefreshCount;
                PumpTask(() => Run(false, "op"));
                var refreshesDelta = instrumentRefreshCount - refreshesBefore;
                check(meterResult != null && scopeResult != null &&
                    meterRevision == revision && scopeRevision == revision && refreshesDelta == 1,
                    "实时联动并发求解 op+tran 且仅刷新仪器列表一次",
                    "refreshes=" + refreshesDelta + " rev=" + revision);

                // Rapid consecutive edits while live solve is in flight must never leave stale readings
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                var inFlight = Run(false, "op");
                Pump(15);
                project.Parts[2].Value = 3000;
                circuit.Rows[2].Cells[4].Value = "3000";
                Changed();
                Pump(15);
                project.Parts[2].Value = 4000;
                circuit.Rows[2].Cells[4].Value = "4000";
                Changed();
                var settleDeadline = Environment.TickCount + 15000;
                while ((running || rerun.Enabled || !inFlight.IsCompleted || lastSolvedRevision != revision) &&
                    Environment.TickCount < settleDeadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Pump(150);
                var voltWinAfterBurst = instrumentWindows[syncVolt.Id];
                var expectedBurst = 5.0 * (4000.0 * 1e7 / (4000.0 + 1e7)) / (1000.0 + (4000.0 * 1e7 / (4000.0 + 1e7)));
                var burstReading = voltWinAfterBurst.Meter.ReadingText;
                check(lastSolvedRevision == revision && meterRevision == revision && scopeRevision == revision &&
                    burstReading.StartsWith("3.999", StringComparison.Ordinal),
                    "快速连续编辑后无旧读数且收敛至最终阻值 4 kΩ",
                    "reading=" + burstReading + " expected≈" + expectedBurst.ToString("F6", CultureInfo.InvariantCulture) + " V");
                live.Checked = false;
                rerun.Stop();
                CloseAllInstrumentPanels();

                BlockCircuitSync.SyncToProject(sandbox.Blocks, sandbox, out netCount);
                SetProject(sandbox, null);
                SetStage(1);
                Pump(400);
                check(MuJoCoRuntime.ProbeCount >= 1, "首次进入 3D 后触发 MuJoCo 探测", "ProbeCount=" + MuJoCoRuntime.ProbeCount);
                check(BuildCommands().Any(c => c.Shortcut == "F5" && c.Title.Contains("试跑")), "3D 命令箱 F5 试跑", null);
                var forge = modelView.Controls.OfType<Forge3DView>().Single();
                var beforeWires = Json.ToString(project.Blocks.Wires);
                var beforeParts = Json.ToString(project.Parts);
                forge.ApplyArenaPreset(BlockEnvironment.PresetBumpsSteps);
                Pump(450);
                Capture(output, "06-forge3d-sandbox", "3D 机电装配与障碍场地沙盒", check, note);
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

                note("STEP 2D / 3D 同一工程切换与电路校核");
                SetStage(0);
                SetProject(CreateWorkspaceSample(Samples.Divider), null);
                check(Snapshot().Blocks == null, "新工程不继承上一个 3D 场景", null);
                var bridgePart = project.Parts.Single(p => p.Designator == "R1");
                view.SelectItem(bridgePart.Id);
                SetStage(1);
                Pump(200);
                check(forge.SelectedCircuitParts().Contains(bridgePart.Id), "按元件 ID 定位 3D 电阻", null);
                var bridgeId = project.Blocks.Instances.Single(b => b.Designator == "R1").Id;
                SetStage(0);
                check(view.SelectedItems.Contains(bridgePart.Id), "3D 切回 2D 保留选择", null);
                var bridgeEdit = Snapshot();
                bridgeEdit.Parts.Single(p => p.Id == bridgePart.Id).Value = 2200;
                ApplySchematic(bridgeEdit);
                SetStage(1);
                check(forge.CurrentBlocks.Instances.Single(b => b.Id == bridgeId).Params["resistanceOhm"] == 2200,
                    "原装配保留实例并同步电阻", null);
                forge.TriggerSyncElectrical();
                for (int wait = 0; wait < 100 && !forge.HasElectricalSync; wait++) Pump(50);
                check(forge.HasElectricalSync, "3D 校核同一原理图并刷新场景", null);

                note("STEP 已有电路中切换工程基准、重复同步和撤销");
                foreach (var fixture in new[] { EngineeringBenchmarks.CreateBenchClimber(),
                    EngineeringBenchmarks.CreateBenchLift(), EngineeringBenchmarks.CreateBenchArm() })
                {
                    forge.LoadBenchmarkProject(fixture);
                    var expectedIds = fixture.Parts.Select(part => part.Id).ToArray();
                    check(project.BenchmarkKey == fixture.BenchmarkKey &&
                        project.Parts.Select(part => part.Id).SequenceEqual(expectedIds),
                        "基准装配携带对应电路", fixture.Name);
                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        var priorRevision = revision;
                        if (attempt == 0) HandleWorkflowStep("sync2d");
                        else forge.TriggerSyncElectrical();
                        for (int wait = 0; wait < 100 && !forge.HasElectricalSync; wait++) Pump(50);
                        check(forge.HasElectricalSync && priorRevision == revision,
                            "同步并校核成功，未重复修改电路", fixture.Name);
                    }
                    forge.HandleForgeShortcut(Keys.Control | Keys.Z);
                    check(project.Parts.Any(part => part.Id == bridgePart.Id) && string.IsNullOrEmpty(project.BenchmarkKey),
                        "撤销基准载入恢复分压电路", fixture.Name);
                    forge.HandleForgeShortcut(Keys.Control | Keys.Y);
                    check(project.BenchmarkKey == fixture.BenchmarkKey && project.Parts.Select(part => part.Id).SequenceEqual(expectedIds),
                        "重做基准载入恢复原元件关联", fixture.Name);
                    forge.HandleForgeShortcut(Keys.Control | Keys.Z);
                }

                // P0 verification: AC sweep stacked Bode (magnitude + phase) PNG export
                var rcLowpass = Project.Create("RC 低通 1k 1uF");
                rcLowpass.Add(Circuit.Voltage, "in", "0", 1.0);
                rcLowpass.Add(Circuit.Resistor, "in", "out", 1000.0);
                rcLowpass.Add(Circuit.Capacitor, "out", "0", 1e-6);
                rcLowpass.AcSweep = new AcSweep { Source = "V1", Spacing = "dec", Points = 30, StartHz = 10, StopHz = 10000 };
                rcLowpass.PreferredAnalysis = "ac";
                SetStage(0);
                SetProject(rcLowpass, null);
                results.SetBusy(true, "正在执行交流扫频…");
                Pump(160);
                check(results.IsBusy, "仿真计算中显示加载动画", null);
                results.SetBusy(false);
                Pump(60);
                check(!results.IsBusy, "仿真完成后关闭加载动画", null);
                PumpTask(() => Run(true, "ac"));
                var bodePng = Path.Combine(output, "ac-bode-export.png");
                results.ExportImageTo(bodePng);
                check(File.Exists(bodePng), "交流扫频主结果导出 PNG 文件", bodePng);
                if (File.Exists(bodePng))
                {
                    using (var bmp = new Bitmap(bodePng))
                    {
                        var topNonBg = 0;
                        var bottomNonBg = 0;
                        var bg = Theme.Canvas.ToArgb();
                        var midY = bmp.Height / 2;
                        for (var y = 0; y < bmp.Height; y += 4)
                            for (var x = 0; x < bmp.Width; x += 6)
                                if (bmp.GetPixel(x, y).ToArgb() != bg)
                                {
                                    if (y < midY) topNonBg++;
                                    else bottomNonBg++;
                                }
                        check(bmp.Height > 800 && topNonBg > 200 && bottomNonBg > 200,
                            "交流扫频 PNG 包含幅值与相位双图",
                            bmp.Width + "x" + bmp.Height + " · 上半有效点=" + topNonBg + " 下半有效点=" + bottomNonBg);
                    }
                }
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

        internal static int RunBench2D(string outputJsonPath)
        {
            MuJoCoRuntime.ResetProbeCount();
            var startupSw = System.Diagnostics.Stopwatch.StartNew();
            using (var ws = new Workspace(false))
            {
                ws.Show();
                ws.live.Checked = false;
                ws.rerun.Stop();
                ws.Pump(60);
                startupSw.Stop();
                var startupMs = startupSw.Elapsed.TotalMilliseconds;
                var probeAfterStartup = MuJoCoRuntime.ProbeCount;
                var mujocoDisabled = string.Equals(Environment.GetEnvironmentVariable("ELECTROFORGE_DISABLE_MUJOCO"), "1", StringComparison.OrdinalIgnoreCase);

                var lines = new List<string>();
                lines.Add("{");
                lines.Add("  \"mujocoDisabled\": " + (mujocoDisabled ? "true" : "false") + ",");
                lines.Add("  \"startup2dMs\": " + startupMs.ToString("F2", CultureInfo.InvariantCulture) + ",");
                lines.Add("  \"mujocoProbeCountIn2D\": " + probeAfterStartup.ToString(CultureInfo.InvariantCulture) + ",");
                lines.Add("  \"instrumentLatency\": [");

                var counts = new[] { 1, 4, 8 };
                for (var ci = 0; ci < counts.Length; ci++)
                {
                    var count = counts[ci];
                    var proj = ws.CreateWorkspaceSample(Samples.Divider);
                    ws.SetProject(proj, null);
                    for (var k = 0; k < count; k++)
                    {
                        var kind = (k % 2 == 0) ? SchematicEditor.VoltmeterItem : SchematicEditor.ScopeItem;
                        ws.AddSchematicItem(kind, new PointF(540 + (k % 4) * 70, 90 + (k / 4) * 140));
                        var inst = ws.view.DisplayedProject.Oscilloscopes.Last();
                        ws.WireInstrument(inst.Id, 0, ws.view.DisplayedProject.Parts[2].Id, 0);
                        ws.WireInstrument(inst.Id, 1, ws.view.DisplayedProject.Parts[2].Id, 1);
                    }
                    ws.live.Checked = true;
                    ws.rerun.Stop();
                    var samples = new List<double>();
                    for (var iter = 0; iter < 5; iter++)
                    {
                        var ohms = 1000.0 + (iter + 1) * 500.0;
                        ws.project.Parts[2].Value = ohms;
                        ws.circuit.Rows[2].Cells[4].Value = ohms.ToString(CultureInfo.InvariantCulture);
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        ws.Changed();
                        ws.rerun.Stop();
                        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                        var solveTask = ws.Run(false, "op");
                        var iterDeadline = Environment.TickCount + 15000;
                        while (!solveTask.IsCompleted && Environment.TickCount < iterDeadline)
                        {
                            Application.DoEvents();
                            Thread.Sleep(1);
                        }
                        solveTask.GetAwaiter().GetResult();
                        sw.Stop();
                        samples.Add(sw.Elapsed.TotalMilliseconds);
                    }
                    samples.Sort();
                    var mean = samples.Average();
                    var p95 = samples[(int)Math.Min(samples.Count - 1, Math.Ceiling(samples.Count * 0.95) - 1)];
                    lines.Add("    { \"instruments\": " + count + ", \"meanMs\": " + mean.ToString("F2", CultureInfo.InvariantCulture) +
                        ", \"p95Ms\": " + p95.ToString("F2", CultureInfo.InvariantCulture) + " }" + (ci < counts.Length - 1 ? "," : ""));
                }
                lines.Add("  ],");

                // Rapid 5-edit burst stale reading check
                var stale = 0;
                ws.live.Checked = true;
                ws.rerun.Stop();
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                var firstRun = ws.Run(false, "op");
                for (var e = 1; e <= 5; e++)
                {
                    ws.Pump(10);
                    var ohms = 1000.0 + e * 600.0; // final = 4000 ohms
                    ws.project.Parts[2].Value = ohms;
                    ws.circuit.Rows[2].Cells[4].Value = ohms.ToString(CultureInfo.InvariantCulture);
                    ws.Changed();
                    if (ws.meterRevision > 0 && ws.meterRevision != ws.revision) stale++;
                    if (ws.scopeRevision > 0 && ws.scopeRevision != ws.revision) stale++;
                }
                var deadline = Environment.TickCount + 15000;
                while ((ws.running || ws.rerun.Enabled || !firstRun.IsCompleted || ws.lastSolvedRevision != ws.revision) &&
                    Environment.TickCount < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                if (ws.lastSolvedRevision != ws.revision || ws.meterRevision != ws.revision || ws.scopeRevision != ws.revision)
                    stale++;
                lines.Add("  \"rapidEditStaleCount\": " + stale.ToString(CultureInfo.InvariantCulture) + ",");
                lines.Add("  \"finalProbeCountIn2D\": " + MuJoCoRuntime.ProbeCount.ToString(CultureInfo.InvariantCulture));
                lines.Add("}");
                var dir = Path.GetDirectoryName(outputJsonPath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                File.WriteAllLines(outputJsonPath, lines.ToArray(), System.Text.Encoding.UTF8);
                ws.live.Checked = false;
                ws.rerun.Stop();
                ws.CloseAllInstrumentPanels();
                ws.Hide();
                return probeAfterStartup == 0 && MuJoCoRuntime.ProbeCount == 0 && stale == 0 ? 0 : 1;
            }
        }

        private void PumpTask(Func<Task> start)
        {
            // Application.DoEvents can detach the context between manually pumped tests.
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            var task = start();
            var deadline = Environment.TickCount + 30000;
            while (!task.IsCompleted && Environment.TickCount < deadline)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            if (!task.IsCompleted) throw new TimeoutException("界面任务在 30 秒内未完成。");
            Application.DoEvents();
            task.GetAwaiter().GetResult();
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

        // Capture only our controls, never unrelated windows or other monitors.
        private static void SaveControlImage(Control control, string path)
        {
            using (var bitmap = new Bitmap(Math.Max(1, control.Width), Math.Max(1, control.Height)))
            {
                control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                bitmap.Save(path, ImageFormat.Png);
            }
        }

        private new void Capture(string folder, string name, string caption, Action<bool, string, string> check, Action<string> note)
        {
            Activate();
            Pump(250);
            var path = Path.Combine(folder, name + ".png");
            SaveControlImage(this, path);
            foreach (var item in instrumentWindows.Values.Where(w => w.Form.Visible))
                SaveControlImage(item.Form, Path.Combine(folder, name + "-" + InstrumentTitle(project, item.Instrument) + ".png"));
            note("控件截图 " + name + ".png · " + Width + "×" + Height + " · " + caption);
            check(File.Exists(path), "截图生成 " + name, new FileInfo(path).Length + " 字节");
        }
    }
}
