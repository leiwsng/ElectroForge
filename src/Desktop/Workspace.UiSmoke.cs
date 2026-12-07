using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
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
    /// workbench (placement, wiring, panels, solver runs, save/reopen) inside a normal
    /// application message loop and captures composed screenshots with GDI. It is a
    /// diagnostic entry point, not a substitute for a person clicking through the app.
    /// </summary>
    internal sealed partial class Workspace
    {
        internal static int RunUiSmokeApp(string output)
        {
            var code = 1;
            Directory.CreateDirectory(output);
            var workspace = new Workspace(Path.Combine(output, "library-smoke.json"));
            workspace.Shown += async delegate
            {
                try { code = await workspace.RunUiSmokeAsync(output); }
                catch (Exception error)
                {
                    try
                    {
                        Directory.CreateDirectory(output);
                        File.AppendAllText(Path.Combine(output, "ui-smoke.log"),
                            Environment.NewLine + "FATAL " + error, System.Text.Encoding.UTF8);
                    }
                    catch (IOException) { }
                }
                finally
                {
                    workspace.Hide();
                    Application.ExitThread();
                }
            };
            Application.Run(workspace);
            return code;
        }

        private async Task<int> RunUiSmokeAsync(string output)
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
                note("STEP 工作台已显示 " + Width + "×" + Height);
                live.Checked = false;
                note("STEP 实时已关");
                rerun.Stop();
                note("STEP 计时器已停");
                WindowState = FormWindowState.Normal;
                note("STEP 窗口状态已设");
                Activate();
                note("STEP 已激活");
                await Delay(600);
                note("STEP 首次延时完成");
                var sample = CreateWorkspaceSample(Samples.Divider);
                note("STEP 示例工程已创建");
                SetProject(sample, null);
                note("STEP 示例工程已设置");
                await Delay(300);
                // Renaming must repaint the whole row; a stale glyph remained when only the
                // new node bounds were invalidated.
                var originalName = name.Text;
                name.Text = "分压器审查工程";
                await Delay(200);
                check(projectNode.Text == "分压器审查工程", "工程改名后树节点同步", projectNode.Text);
                name.Text = originalName;
                await Delay(250);
                await Capture(output, "01-workbench", "启动后的中文工作台（5 V 分压）", check, note);

                // --- Component library: search, category, preview, placement -----------------
                var libraryCount = librarySymbols.Count;
                check(libraryCount > 100, "符号库已加载", libraryCount + " 个符号");
                check(railInstruments.Controls.Count >= 1, "右栏存在虚拟仪器区域",
                    railInstruments.Controls.Count + " 行");
                note("STEP 元件库搜索");
                librarySearch.Text = "1N4148";
                await Delay(350);
                check(searchResults.TreeView == explorer && searchResults.Nodes.Count > 0, "搜索 1N4148 返回结果", searchResults.Text);
                var firstLeaf = FirstLeaf(searchResults);
                check(firstLeaf != null && firstLeaf.Text.StartsWith("1N4148", StringComparison.OrdinalIgnoreCase),
                    "首条结果为 1N4148", firstLeaf == null ? "无" : firstLeaf.Text);
                if (firstLeaf != null) explorer.SelectedNode = firstLeaf;
                await Delay(200);
                check(libraryDetail.TitleText == "1N4148", "选中符号显示预览与端子", "详情标题 " + libraryDetail.TitleText);
                check(libraryDetail.MetaText.Contains("端"), "详情显示端子信息", libraryDetail.MetaText.Replace(Environment.NewLine, " / "));
                await Capture(output, "02-library-search", "按型号搜索 1N4148 并显示符号预览", check, note);
                var sidebar = libraryDetail.Parent ?? libraryDetail;
                using (var shot = new Bitmap(sidebar.Width, sidebar.Height))
                {
                    sidebar.DrawToBitmap(shot, new Rectangle(0, 0, shot.Width, shot.Height));
                    shot.Save(Path.Combine(output, "06-sidebar.png"), ImageFormat.Png);
                }
                var diodeChoice = SearchParts(librarySymbols.Values, "1N4148", false).FirstOrDefault();
                if (diodeChoice != null)
                {
                    PlacePartChoice(diodeChoice, new PointF(640, 250));
                    await Delay(300);
                    var placed = view.DisplayedProject.Parts.FirstOrDefault(part => part.LibrarySymbol != null &&
                        part.LibrarySymbol.EndsWith(":1N4148", StringComparison.OrdinalIgnoreCase));
                    check(placed != null && placed.ImportedSymbol != null, "从搜索结果放置到画布",
                        placed == null ? "未找到 1N4148" : placed.Designator + " · " + placed.LibrarySymbol);
                    if (placed != null)
                    {
                        ChangeSchematic(() => SchematicConnections.RemoveItem(Snapshot(), placed.Id));
                        await Delay(200);
                    }
                }
                librarySearch.Clear();
                await Delay(300);
                check(kiCadNode.Nodes.Count >= 5, "元件树包含收藏/最近/分类/导入", kiCadNode.Nodes.Count + " 个顶层节点");

                // --- Scope: place, wire, panel, run, canvas readout ---------------------------
                // The toolbar/rail path uses BeginPlacement + a canvas click; drive it here so
                // a placement exception cannot hide behind direct AddSchematicItem calls.
                note("STEP 放置仪器（落位路径）");
                var beforePlacement = (view.DisplayedProject.Oscilloscopes ?? new List<SchematicInstrument>()).Count;
                BeginSchematicPlacement(SchematicEditor.ScopeItem);
                check(view.PlacementActive, "点击放置示波器进入落位状态", null);
                view.CommitPlacementAt(new PointF(360, 360));
                await Delay(250);
                check(view.DisplayedProject.Oscilloscopes.Count == beforePlacement + 1, "落位后新增仪器",
                    view.DisplayedProject.Oscilloscopes.Count + " 台");
                ChangeSchematic(() => SchematicConnections.RemoveItem(Snapshot(),
                    view.DisplayedProject.Oscilloscopes.Last().Id));
                await Delay(200);

                note("STEP 放置示波器");
                AddSchematicItem(SchematicEditor.ScopeItem, new PointF(560, 96));
                await Delay(200);
                var scopeOne = view.DisplayedProject.Oscilloscopes.First();
                WireInstrument(scopeOne.Id, 0, view.DisplayedProject.Parts[2].Id, 0);
                WireInstrument(scopeOne.Id, 1, view.DisplayedProject.Parts[2].Id, 1);
                WireInstrument(scopeOne.Id, 2, view.DisplayedProject.Parts[0].Id, 0);
                WireInstrument(scopeOne.Id, 3, view.DisplayedProject.Parts[0].Id, 1);
                await Delay(250);
                var scopeRow = railInstruments.Controls.Cast<Control>()
                    .FirstOrDefault(control => control is UiButton && control.Text.StartsWith("示波器1", StringComparison.Ordinal));
                check(scopeRow != null && scopeRow.Text.Contains("A+B"), "右栏显示示波器接线状态",
                    scopeRow == null ? "未找到行" : scopeRow.Text);
                if (scopeRow is UiButton)
                {
                    ((UiButton)scopeRow).PerformClick();
                    await Delay(350);
                    check(instrumentWindows.ContainsKey(scopeOne.Id) && instrumentWindows[scopeOne.Id].Form.Visible,
                        "右栏点击打开仪表面板", instrumentWindows.ContainsKey(scopeOne.Id) ? "已打开" : "未打开");
                }
                // Opening an already visible panel must focus it, not throw.
                try
                {
                    OpenInstrumentPanel(scopeOne.Id);
                    check(true, "重复打开同一面板不报错", null);
                }
                catch (Exception error) { check(false, "重复打开同一面板不报错", error.Message); }

                // Clicking the instrument row while a placement is armed cancels placement.
                var rowAgain = railInstruments.Controls.Cast<Control>()
                    .FirstOrDefault(control => control is UiButton && control.Text.StartsWith("示波器1", StringComparison.Ordinal));
                BeginSchematicPlacement(SchematicEditor.AmmeterItem);
                check(view.PlacementActive, "落位状态已激活", null);
                if (rowAgain is UiButton) ((UiButton)rowAgain).PerformClick();
                await Delay(300);
                check(!view.PlacementActive, "点击仪器行取消落位", null);

                // Removing an instrument must close its panel and leave the rail consistent.
                AddSchematicItem(SchematicEditor.VoltmeterItem, new PointF(300, 430));
                await Delay(200);
                var tempMeter = view.DisplayedProject.Oscilloscopes.Last();
                OpenInstrumentPanel(tempMeter.Id);
                await Delay(300);
                check(instrumentWindows.ContainsKey(tempMeter.Id), "临时表计面板已打开", null);
                ChangeSchematic(() => SchematicConnections.RemoveItem(Snapshot(), tempMeter.Id));
                await Delay(350);
                check(!instrumentWindows.ContainsKey(tempMeter.Id), "删除仪器时关闭面板",
                    instrumentWindows.ContainsKey(tempMeter.Id) ? "仍存在" : "已关闭");

                // Undo must restore the instrument list and the rail rows.
                var beforeUndo = view.DisplayedProject.Oscilloscopes.Count;
                AddSchematicItem(SchematicEditor.AmmeterItem, new PointF(500, 430));
                await Delay(200);
                check(view.DisplayedProject.Oscilloscopes.Count == beforeUndo + 1, "临时电流表已放置", null);
                UndoSchematic();
                await Delay(300);
                check(view.DisplayedProject.Oscilloscopes.Count == beforeUndo, "撤销仪器放置",
                    view.DisplayedProject.Oscilloscopes.Count + " 台");
                note("STEP 打开示波器面板");
                OpenInstrumentPanel(scopeOne.Id);
                await Delay(450);
                var scopeWindow = instrumentWindows[scopeOne.Id];
                check(scopeWindow.Form.Visible && scopeWindow.Form.Text.StartsWith("示波器 1", StringComparison.Ordinal),
                    "双击仪器打开独立面板", scopeWindow.Form.Text);
                check(scopeWindow.Scope.ChartHeight >= 150, "空态示波器仍保留波形区",
                    scopeWindow.Scope.ChartHeight + " px");
                await Capture(output, "03a-scope-idle", "未运行时的示波器面板（占位网格与完整文字）", check, note);
                await RunInstrument(scopeOne.Id);
                await Delay(350);
                check(scopeWindow.Scope.StatusText.Contains("瞬态"), "示波器面板运行瞬态", scopeWindow.Scope.StatusText);
                check(scopeWindow.Scope.ConnectionTextA.Contains("V(out)"), "A 通道读数目标为 V(out)",
                    scopeWindow.Scope.ConnectionTextA);
                check(scopeWindow.Scope.CanvasReadingA.Replace(" ", "").StartsWith("2.5", StringComparison.Ordinal),
                    "A 通道游标读数 2.5 V", scopeWindow.Scope.CanvasReadingA);
                check(scopeWindow.Scope.StatsTextA.Contains("有效值"), "示波器显示有效值统计", scopeWindow.Scope.StatsTextA);

                scopeWindow.Form.Location = new Point(Left + 150, Top + 120);
                await Delay(200);
                await Capture(output, "03-scope-panel", "示波器 1 面板与画布接线标记", check, note);

                // --- A second scope stays independent ---------------------------------------
                AddSchematicItem(SchematicEditor.ScopeItem, new PointF(560, 280));
                await Delay(200);
                var scopeTwo = view.DisplayedProject.Oscilloscopes.Last();
                WireInstrument(scopeTwo.Id, 0, view.DisplayedProject.Parts[0].Id, 0);
                WireInstrument(scopeTwo.Id, 1, view.DisplayedProject.Parts[0].Id, 1);
                OpenInstrumentPanel(scopeTwo.Id);
                await Delay(350);
                var secondWindow = instrumentWindows[scopeTwo.Id];
                await RunInstrument(scopeTwo.Id);
                await Delay(300);
                check(secondWindow.Scope.CanvasReadingA.Replace(" ", "").StartsWith("5", StringComparison.Ordinal),
                    "示波器 2 独立读取 5 V", secondWindow.Scope.CanvasReadingA);
                check(scopeWindow.Scope.CanvasReadingA != secondWindow.Scope.CanvasReadingA, "两台示波器读数互不影响",
                    scopeWindow.Scope.CanvasReadingA + " / " + secondWindow.Scope.CanvasReadingA);
                check(scopeWindow.Scope.SelectTimebase(2), "示波器 1 改为 2 ms/格", null);
                await Delay(200);
                check(scopeWindow.Scope.TimebaseText.StartsWith("2", StringComparison.Ordinal) &&
                    secondWindow.Scope.TimebaseText == "全程", "时基设置各自独立",
                    scopeWindow.Scope.TimebaseText + " / " + secondWindow.Scope.TimebaseText);
                var liveScope = FindInstrument(view.DisplayedProject, scopeOne.Id);
                check(liveScope != null && liveScope.TimebaseMsPerDiv == 2, "时基写入工程模型",
                    liveScope == null ? "未找到" : liveScope.TimebaseMsPerDiv + " ms/格 · 引用一致=" +
                        object.ReferenceEquals(scopeWindow.Scope.Instrument, liveScope));
                scopeWindow.Scope.SetCursorSeconds(false, 0.001);
                scopeWindow.Scope.SetCursorSeconds(true, 0.0005);
                await Delay(200);
                check(scopeWindow.Scope.CanvasReadingA.Length > 0, "双游标可在面板设置", scopeWindow.Scope.CanvasReadingA);
                secondWindow.Form.Hide();
                await Delay(200);

                // --- Voltmeter in parallel ---------------------------------------------------
                note("STEP 放置电压表");
                AddSchematicItem(SchematicEditor.VoltmeterItem, new PointF(760, 150));
                await Delay(200);
                var voltmeter = view.DisplayedProject.Oscilloscopes.Last();
                WireInstrument(voltmeter.Id, 0, view.DisplayedProject.Parts[2].Id, 0);
                WireInstrument(voltmeter.Id, 1, view.DisplayedProject.Parts[2].Id, 1);
                OpenInstrumentPanel(voltmeter.Id);
                await Delay(350);
                var voltWindow = instrumentWindows[voltmeter.Id];
                await RunInstrument(voltmeter.Id);
                await Delay(300);
                check(voltWindow.Meter.ReadingText.StartsWith("2.4998", StringComparison.Ordinal),
                    "电压表并联读 2.499875 V（含 10 MΩ 负载）", voltWindow.Meter.ReadingText);
                check(voltWindow.Meter.TargetText.Contains("V(out)"), "电压表目标与正方向", voltWindow.Meter.TargetText);

                // --- Ammeter in series -------------------------------------------------------
                note("STEP 放置电流表");
                var project = Snapshot();
                var source = project.Parts[0];
                var upper = project.Parts[1];
                var bridge = project.Wires.FirstOrDefault(wire =>
                    (wire.From.Id == source.Id && wire.To.Id == upper.Id) || (wire.From.Id == upper.Id && wire.To.Id == source.Id));
                if (bridge != null) ChangeSchematic(() => SchematicConnections.RemoveWire(Snapshot(), bridge.Id));
                await Delay(200);
                ChangeSchematic(() =>
                {
                    var draft = Snapshot();
                    draft.Parts[1].Positive = "in";
                    return draft;
                });
                await Delay(200);
                AddSchematicItem(SchematicEditor.AmmeterItem, new PointF(300, 240));
                await Delay(200);
                var ammeter = view.DisplayedProject.Oscilloscopes.Last();
                WireInstrument(ammeter.Id, 0, view.DisplayedProject.Parts[0].Id, 0);
                WireInstrument(ammeter.Id, 1, view.DisplayedProject.Parts[1].Id, 0);
                OpenInstrumentPanel(ammeter.Id);
                await Delay(350);
                var ampWindow = instrumentWindows[ammeter.Id];
                await RunInstrument(ammeter.Id);
                await Delay(300);
                // With the voltmeter loading R2 to 999.9 Ω and the 0.1 Ω shunt in series the
                // loop is 2000.00001 Ω, so 5 V gives 2.49999999 mA, displayed as 2.5 mA.
                check(ampWindow.Meter.ReadingText == "2.5 mA" &&
                    ampWindow.Meter.TargetText.Contains("I(vin → in)"),
                    "电流表串联读 2.5 mA（含 10 MΩ 与 100 mΩ 负载）", ampWindow.Meter.ReadingText);
                voltWindow.Form.Location = new Point(Left + 20, Top + 70);
                ampWindow.Form.Location = new Point(Left + 700, Top + 70);
                voltWindow.Form.Show();
                voltWindow.Form.BringToFront();
                ampWindow.Form.BringToFront();
                await Delay(350);
                await Capture(output, "04-meter-panels", "电压表与电流表独立面板（并联 / 串联）", check, note);
                voltWindow.Form.Hide();
                check(view.DisplayedProject.Oscilloscopes.Count == 4, "工程记录全部虚拟仪器",
                    view.DisplayedProject.Oscilloscopes.Count + " 台");

                // --- Editing invalidates old readings ---------------------------------------
                ChangeSchematic(() =>
                {
                    var draft = Snapshot();
                    draft.Parts[2].Value = 2000;
                    return draft;
                });
                await Delay(350);
                check(voltWindow.Meter.ReadingText == "—", "修改电路后旧读数失效", voltWindow.Meter.ReadingText);
                check(scopeWindow.Scope.StatusText.Contains("尚未运行"), "示波器波形同步失效", scopeWindow.Scope.StatusText);
                await RunInstrument(ammeter.Id);
                await Delay(300);
                check(ampWindow.Meter.ReadingText.StartsWith("1.66", StringComparison.Ordinal),
                    "修改后重新测量得到新电流", ampWindow.Meter.ReadingText);

                // --- Save and reopen ----------------------------------------------------------
                note("STEP 保存并重开");
                ProjectStore.Save(file, Snapshot());
                SetProject(ProjectStore.Load(file), null);
                await Delay(500);
                check(instrumentWindows.Count == 0, "重开工程后旧面板关闭", instrumentWindows.Count + " 个残留");
                check(view.DisplayedProject.Oscilloscopes.Count == 4, "仪器随工程保存/重开",
                    view.DisplayedProject.Oscilloscopes.Count + " 台");
                var reScope = view.DisplayedProject.Oscilloscopes.First(item => item.Id == scopeOne.Id);
                check(reScope.TimebaseMsPerDiv == 2 && reScope.Cursor2Seconds.HasValue, "示波器时基与游标已保存",
                    reScope.TimebaseMsPerDiv + " ms/格");
                OpenInstrumentPanel(reScope.Id);
                await Delay(350);
                var reopenedScope = instrumentWindows[reScope.Id];
                check(reopenedScope.Scope.TimebaseText.StartsWith("2", StringComparison.Ordinal), "重开后恢复 2 ms/格",
                    reopenedScope.Scope.TimebaseText);
                await RunInstrument(reScope.Id);
                await Delay(300);
                check(reopenedScope.Scope.StatusText.Contains("瞬态"), "重开后可继续运行", reopenedScope.Scope.StatusText);

                var drawing = view.Controls[0];
                var centerBeforePan = view.ViewCenter;
                var revisionBeforePan = revision;
                try
                {
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    var surfaceType = drawing.GetType();
                    var mouseDown = surfaceType.GetMethod("OnMouseDown", flags);
                    var mouseMove = surfaceType.GetMethod("OnMouseMove", flags);
                    var mouseUp = surfaceType.GetMethod("OnMouseUp", flags);
                    mouseDown.Invoke(drawing, new object[] { new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0) });
                    var boxStart = surfaceType.GetField("boxStart", flags).GetValue(drawing);
                    mouseMove.Invoke(drawing, new object[] { new MouseEventArgs(MouseButtons.Left, 0, 30, 30, 0) });
                    mouseUp.Invoke(drawing, new object[] { new MouseEventArgs(MouseButtons.Left, 1, 30, 30, 0) });
                    check(boxStart != null && view.ViewCenter == centerBeforePan && revision == revisionBeforePan,
                        "左键拖空白进入框选，画布不平移", null);

                    drawing.Capture = true;
                    mouseDown.Invoke(drawing, new object[] { new MouseEventArgs(MouseButtons.Middle, 1, 60, 60, 0) });
                    mouseMove.Invoke(drawing, new object[] { new MouseEventArgs(MouseButtons.Middle, 0, 120, 90, 0) });
                    mouseUp.Invoke(drawing, new object[] { new MouseEventArgs(MouseButtons.Middle, 1, 120, 90, 0) });
                    var centerAfterMiddle = view.ViewCenter;
                    check(centerAfterMiddle.X < centerBeforePan.X && centerAfterMiddle.Y < centerBeforePan.Y &&
                        revision == revisionBeforePan && !drawing.Capture, "中键平移只改变视图并释放鼠标", null);

                    var arrow = new KeyEventArgs(Keys.Right);
                    surfaceType.GetMethod("OnKeyDown", flags).Invoke(drawing, new object[] { arrow });
                    check(arrow.SuppressKeyPress && view.ViewCenter.X > centerAfterMiddle.X &&
                        revision == revisionBeforePan, "方向键平移不修改电路", null);
                }
                finally
                {
                    drawing.Capture = false;
                    view.FitAll();
                }

                // --- Narrow window ------------------------------------------------------------
                note("STEP 窄窗布局");
                foreach (var window in instrumentWindows.Values) window.Form.Hide();
                await Delay(200);
                var restore = Size;
                Size = MinimumSize;
                await Delay(600);
                Activate();
                await Delay(250);
                await Capture(output, "05-narrow", "最小窗口 860×575 下的中文布局", check, note);
                check(view.Width >= 360 && explorer.Width > 150, "窄窗保留画布与浏览器", view.Width + "px / " + explorer.Width + "px");
                check(view.Height >= 260, "窄窗仍保留可操作画布高度", view.Height + "px");
                var visibleActions = actions.Controls.Cast<Control>().Where(control => control.Visible).ToArray();
                check(visibleActions.All(control => control.Bounds.Right <= actions.ClientSize.Width) &&
                    visibleActions.Select(control => control.Top).Distinct().Count() <= 2 &&
                    visibleActions.Any(control => control.Text == "工具 ▾"), "窄窗工具栏单行且有溢出",
                    actions.ClientSize.Width + "px / " + string.Join(", ", visibleActions.Select(control => control.Text)));
                check(!libraryDetail.Visible, "窄窗自动收起元件预览卡", "preview=" + libraryDetail.Visible);
                Size = restore;
                await Delay(400);
            }
            catch (Exception error)
            {
                failures++;
                log.Add("FAIL 桌面自检异常 · " + error);
                try { CaptureNow(output, "99-failure", "自检失败时的界面", check, note); }
                catch (Exception) { }
            }
            finally
            {
                try { if (File.Exists(file)) File.Delete(file); }
                catch (IOException) { }
                log.Add("RESULT " + (failures == 0 ? "PASS" : "FAIL") + " · " + failures + " 项失败");
                flush();
                CloseAllInstrumentPanels();
            }
            return failures == 0 ? 0 : 1;
        }

        private static Task Delay(int milliseconds) { return Task.Delay(milliseconds); }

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
        }

        private async Task Capture(string folder, string name, string caption, Action<bool, string, string> check, Action<string> note)
        {
            Activate();
            await Delay(200);
            CaptureNow(folder, name, caption, check, note);
        }

        private void CaptureNow(string folder, string name, string caption, Action<bool, string, string> check, Action<string> note)
        {
            Activate();
            Thread.Sleep(150);
            using (var canvas = new Bitmap(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height)))
            {
                DrawToBitmap(canvas, new Rectangle(0, 0, canvas.Width, canvas.Height));
                var origin = PointToScreen(Point.Empty);
                using (var graphics = Graphics.FromImage(canvas))
                    foreach (var window in instrumentWindows.Values)
                    {
                        if (!window.Form.Visible) continue;
                        var form = window.Form;
                        using (var panel = new Bitmap(Math.Max(1, form.ClientSize.Width), Math.Max(1, form.ClientSize.Height)))
                        {
                            form.DrawToBitmap(panel, new Rectangle(0, 0, panel.Width, panel.Height));
                            var at = form.PointToScreen(Point.Empty);
                            graphics.DrawImage(panel, at.X - origin.X, at.Y - origin.Y);
                        }
                    }
                SaveCapture(canvas, folder, name, caption, check, note);
            }
        }

        private static void SaveCapture(Bitmap canvas, string folder, string name, string caption,
            Action<bool, string, string> check, Action<string> note)
        {
            var path = Path.Combine(folder, name + ".png");
            canvas.Save(path, ImageFormat.Png);
            var scale = Math.Min(1.0, 1000.0 / Math.Max(1, canvas.Width));
            using (var compact = new Bitmap(Math.Max(1, (int)(canvas.Width * scale)), Math.Max(1, (int)(canvas.Height * scale))))
            using (var graphics = Graphics.FromImage(compact))
            {
                graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(canvas, 0, 0, compact.Width, compact.Height);
                compact.Save(Path.Combine(folder, name + ".jpg"), ImageFormat.Jpeg);
            }
            note("截图 " + name + ".png · " + canvas.Width + "×" + canvas.Height + " · " + caption);
            check(File.Exists(path), "截图生成 " + name, new FileInfo(path).Length + " 字节");
        }
    }
}
