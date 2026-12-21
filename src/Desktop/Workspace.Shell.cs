using System;
using System.Drawing;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        private readonly UiTabs details = new UiTabs { Dock = DockStyle.Fill };
        private readonly UiTree explorer = new UiTree { Dock = DockStyle.Fill, AccessibleName = "工程树与元件库" };
        private readonly TreeNode projectNode = new TreeNode("当前工程");
        private readonly ToolTip tips = Theme.Tip();
        private readonly UiStageLoader stageLoader = new UiStageLoader();
        private ColumnStyle agentColumn;
        private bool agentVisible;

        private Control Workbench()
        {
            benchShell = new Panel { Dock = DockStyle.Fill, BackColor = Theme.AppBg, Margin = Padding.Empty };
            workflowBar = new WorkflowGuideBar();
            workflowBar.StepClicked += HandleWorkflowStep;
            var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
                Padding = new Padding(8, 6, 8, 6), Margin = Padding.Empty, BackColor = Theme.AppBg };
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            agentColumn = new ColumnStyle(SizeType.Absolute, 0);
            shell.ColumnStyles.Add(agentColumn);

            designLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.AppBg, Margin = Padding.Empty };
            designLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 272));
            designLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            explorerPanel = Explorer();
            designLayout.Controls.Add(explorerPanel, 0, 0);
            tabs.Margin = Padding.Empty;
            designLayout.Controls.Add(BuildBenchArea(), 1, 0);

            agentPanel.Margin = new Padding(8, 0, 0, 0);
            shell.Controls.Add(designLayout, 0, 0);
            shell.Controls.Add(agentPanel, 1, 0);
            agentPanel.Visible = false;
            benchShell.Controls.Add(stageLoader);
            benchShell.Controls.Add(shell);
            benchShell.Controls.Add(workflowBar);
            return benchShell;
        }

        private Form CreateToolWindow(string title, int width, int height, Control content)
        {
            var window = Window(title, width, height);
            window.ShowInTaskbar = true;
            content.Dock = DockStyle.Fill;
            window.Controls.Add(content);
            window.FormClosing += (sender, args) =>
            {
                if (args.CloseReason != CloseReason.UserClosing) return;
                args.Cancel = true;
                window.Hide();
            };
            return window;
        }

        private void ToggleAgent()
        {
            agentVisible = !agentVisible;
            float scale;
            using (var graphics = CreateGraphics()) scale = graphics.DpiX / 96f;
            agentColumn.Width = agentVisible ? Math.Min(384 * scale, ClientSize.Width * 0.46f) : 0;
            agentPanel.Visible = agentVisible;
            if (agentVisible) { agentPanel.BringToFront(); agentPanel.FocusTask(); }
        }

        private Control Explorer()
        {
            var host = new UiSurfaceCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 0) };
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6,
                Margin = Padding.Empty, BackColor = Theme.Surface };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 114));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            var head = new Panel { Dock = DockStyle.Fill, BackColor = Theme.SurfaceAlt, Margin = Padding.Empty };
            head.Paint += delegate(object sender, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var bg = new System.Drawing.Drawing2D.LinearGradientBrush(
                    new Rectangle(0, 0, Math.Max(1, head.Width), Math.Max(2, head.Height)),
                    Theme.Blend(Theme.SurfaceAlt, Color.White, Theme.IsLight ? 0.22f : 0.04f), Theme.SurfaceAlt,
                    System.Drawing.Drawing2D.LinearGradientMode.Vertical))
                    g.FillRectangle(bg, head.ClientRectangle);
                var badge = new Rectangle(10, 7, 24, 24);
                Theme.FillRounded(g, badge, 7, Theme.AccentSoft);
                Theme.StrokeRounded(g, badge, 7, Theme.AccentBorder);
                Theme.DrawIcon(g, "chip", new RectangleF(14, 11, 16, 16), Theme.Accent);
                Theme.Label(g, "元件与工程", Theme.BodyBold, new Rectangle(42, 0, head.Width - 48, head.Height), Theme.Ink,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, 0, head.Height - 1, head.Width, head.Height - 1);
            };
            panel.Controls.Add(head, 0, 0);
            panel.Controls.Add(librarySearch, 0, 1);
            tips.SetToolTip(librarySearch, "按名称或型号搜索元件 (Ctrl+F)");
            var quickGrid = new QuickPartGrid { Dock = DockStyle.Fill, Margin = Padding.Empty };
            quickGrid.PartRequested += kind => BeginSchematicPlacement(kind);
            panel.Controls.Add(quickGrid, 0, 2);
            explorer.Nodes.Add(projectNode);
            explorer.ShowNodeToolTips = true;
            explorer.Nodes.Add(instrumentsNode);
            explorer.Nodes.Add(kiCadNode);
            if (!deferredStartup) CanvasCommand(LoadBundledLibrary);
            var library = new TreeNode("内置仿真元件");
            explorer.Nodes.Insert(2, library);
            var sources = new TreeNode("电源与接地");
            AddLibrary(sources, Circuit.Voltage, Circuit.Pulse, Circuit.Sine, Circuit.CurrentSource, Circuit.Battery);
            var ground = sources.Nodes.Add("GND 接地");
            ground.Tag = SchematicEditor.GroundItem;
            library.Nodes.Add(sources);
            AddLibraryGroup(library, "无源元件", Circuit.Resistor, Circuit.Capacitor, Circuit.PolarizedCapacitor, Circuit.Inductor);
            AddLibraryGroup(library, "温度传感器", Circuit.NtcThermistor, Circuit.PlatinumRtd);
            AddLibraryGroup(library, "环境与负载", Circuit.ManualSwitch, Circuit.PhotoSwitch, Circuit.ThermalSwitch);
            AddLibraryGroup(library, "二极管", Circuit.Led, Circuit.SwitchingDiode, Circuit.RectifierDiode, Circuit.SchottkyDiode, Circuit.ZenerDiode);
            AddLibraryGroup(library, "受控源与有源器件", Circuit.Vcvs, Circuit.Vccs, Circuit.OpAmp, Circuit.BjtNpn, Circuit.Transformer);
            AddLibraryGroup(library, "机电元件", Circuit.DcMotor, Circuit.Conveyor, Circuit.Hoist);
            AddLibraryGroup(library, "数字逻辑", Circuit.LogicInverter);
            library.Expand();
            libraryRoots = new[] { projectNode, instrumentsNode, library, kiCadNode };
            explorer.NodeMouseDoubleClick += (sender, args) => ActivateExplorerNode(args.Node);
            explorer.AfterSelect += delegate { UpdateLibraryDetail(); };
            explorer.KeyDown += (sender, args) =>
            {
                if (args.KeyCode != Keys.Enter) return;
                args.SuppressKeyPress = true;
                ActivateExplorerNode(explorer.SelectedNode);
            };
            searchDebounce.Tick += delegate { searchDebounce.Stop(); RefreshPartSearch(); };
            librarySearch.TextChanged += delegate { SchedulePartSearch(); };
            librarySearch.KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Escape && librarySearch.TextLength > 0) librarySearch.Clear();
                else if (args.KeyCode == Keys.Down && searchResults.TreeView == explorer) explorer.Focus();
                else if (args.KeyCode == Keys.Enter && searchResults.TreeView == explorer) ActivateExplorerNode(explorer.SelectedNode);
                else return;
                args.SuppressKeyPress = true;
            };
            explorer.ItemDrag += (sender, args) =>
            {
                var node = args.Item as TreeNode;
                if (node == null || running || instrumentRunning) return;
                var symbol = node.Tag as KiCadLibrarySymbol;
                var kind = node.Tag as string;
                if (symbol != null) kind = symbol.Id;
                else if (kind != SchematicEditor.GroundItem && !SchematicEditor.IsInstrumentItem(kind) &&
                    Array.IndexOf(Circuit.Kinds, kind) < 0) return;
                tabs.SelectedIndex = 0;
                var data = new DataObject(SchematicEditor.LibraryDragFormat, kind);
                explorer.DoDragDrop(data, DragDropEffects.Copy);
            };
            var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(4, 4, 4, 0), Margin = Padding.Empty };
            body.Controls.Add(explorer);
            panel.Controls.Add(body, 0, 3);
            libraryDetail = new LibraryDetail { Dock = DockStyle.Fill, Margin = Padding.Empty, Visible = false };
            libraryDetail.PlaceRequested += PlaceFromDetail;
            libraryDetail.MapRequested += symbol => ShowLibraryBrowser(new[] { symbol });
            libraryDetail.FavoriteRequested += ToggleFavorite;
            libraryDetail.Opened += delegate { ShowLibraryBrowser(librarySymbols.Values, includeBuiltIns: true); };
            panel.Controls.Add(libraryDetail, 0, 4);
            var hint = new Label { Dock = DockStyle.Fill, Text = "拖入画布或单击速取卡放置", ForeColor = Theme.Faint,
                Font = Theme.Small, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 6, 0), BackColor = Theme.SurfaceAlt };
            hint.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, hint.Width, 0);
            };
            panel.Controls.Add(hint, 0, 5);
            host.Controls.Add(panel);
            return host;
        }

        private void ActivateExplorerNode(TreeNode node)
        {
            if (node == null || running || instrumentRunning) return;
            var projectPart = node.Tag as Part;
            if (projectPart != null)
            {
                SetStage(0);
                view.SelectItem(projectPart.Id);
                for (var i = 0; i < circuit.Rows.Count; i++)
                {
                    var rowPart = circuit.Rows[i].Tag as Part;
                    if (rowPart != null && rowPart.Id == projectPart.Id)
                    {
                        circuit.ClearSelection();
                        circuit.Rows[i].Selected = true;
                        circuit.CurrentCell = circuit.Rows[i].Cells[0];
                        break;
                    }
                }
                ShowMessage("已定位本工程元件 " + projectPart.Designator + "（" + Circuit.FormatValue(projectPart.Value, projectPart.Kind) + "）");
                return;
            }
            var symbol = node.Tag as KiCadLibrarySymbol;
            if (symbol != null)
            {
                if (symbol.Drawing == null)
                {
                    ShowMessage(symbol.Kind == null
                        ? "“" + symbol.Id + "”没有仿真模型 · 在符号库中映射后即可放置"
                        : "“" + symbol.Id + "”的绘制数据不可用", true);
                    ShowLibraryBrowser(new[] { symbol });
                    return;
                }
                BeginSchematicPlacement(symbol.Kind, symbol);
                return;
            }
            var instrument = node.Tag as SchematicInstrument;
            if (instrument != null)
            {
                LocateInstrument(instrument.Id);
                return;
            }
            var tag = node.Tag as string;
            if (SchematicEditor.IsInstrumentItem(tag))
            {
                BeginSchematicPlacement(tag);
                return;
            }
            if (tag == "diagram") tabs.SelectedIndex = 0;
            else if (tag == "preview") tabs.SelectedTab = modelTab;
            else if (tag == "components") ShowDetails(0);
            else if (tag == "search-all-symbols") CanvasCommand(() =>
                ShowLibraryBrowser(librarySymbols.Values, initialQuery: librarySearch.Text, includeBuiltIns: true));
            else if (tag == "import-kicad") CanvasCommand(BrowseKiCadLibrary);
            else if (tag == "import-records") ShowImportRecords();
            else if (tag == SchematicEditor.GroundItem) AddGround();
            else
            {
                var index = Array.IndexOf(Circuit.Kinds, tag);
                if (index < 0) return;
                kinds.SelectedIndex = index;
                AddPart();
            }
        }

        private void AddLibraryGroup(TreeNode root, string label, params string[] entries)
        {
            var group = new TreeNode(label);
            AddLibrary(group, entries);
            if (group.Nodes.Count > 0) root.Nodes.Add(group);
        }

        private void AddLibrary(TreeNode root, params string[] entries)
        {
            foreach (var kind in entries)
            {
                var node = root.Nodes.Add(Circuit.Label(kind));
                node.Tag = kind;
            }
        }

        private void RefreshExplorer()
        {
            projectNode.Text = string.IsNullOrWhiteSpace(name.Text) ? "当前工程" : name.Text;
            if (projectNode.Nodes.Count == 0)
            {
                projectNode.Nodes.Add("原理图").Tag = "diagram";
                projectNode.Nodes.Add("三维预览").Tag = "preview";
                projectNode.Nodes.Add("元件参数").Tag = "components";
            }
            projectNode.Expand();
        }
    }
}
