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
        private ColumnStyle commandColumn, agentColumn;
        private Control instrumentRail;
        private bool agentVisible;
        private float? previousScopeZoom;
        private SplitContainer workbench;

        private Control Workbench()
        {
            var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
                Margin = new Padding(12, 10, 12, 8), BackColor = Theme.AppBg };
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            agentColumn = new ColumnStyle(SizeType.Absolute, 0);
            shell.ColumnStyles.Add(agentColumn);
            workbench = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
                Margin = Padding.Empty, BackColor = Theme.AppBg, SplitterWidth = 10 };
            workbench.Panel1.BackColor = Theme.AppBg;
            workbench.Panel2.BackColor = Theme.AppBg;
            workbench.Panel1.Padding = new Padding(0, 0, 0, 4);
            workbench.Panel2.Padding = new Padding(0, 4, 0, 0);
            var design = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Theme.AppBg };
            design.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 216));
            design.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            commandColumn = new ColumnStyle(SizeType.Absolute, 154);
            design.ColumnStyles.Add(commandColumn);
            design.Controls.Add(Explorer(), 0, 0);
            tabs.Margin = Padding.Empty;
            design.Controls.Add(tabs, 1, 0);
            var right = new Panel { Dock = DockStyle.Fill, Margin = new Padding(6, 0, 0, 0), BackColor = Theme.AppBg };
            instrumentRail = Rail();
            right.Controls.Add(instrumentRail);
            design.Controls.Add(right, 2, 0);
            agentPanel.Margin = new Padding(10, 0, 0, 0);
            shell.Controls.Add(workbench, 0, 0);
            shell.Controls.Add(agentPanel, 1, 0);
            agentPanel.Visible = false;
            workbench.Panel1.Controls.Add(design);
            workbench.Panel2.Controls.Add(details);
            Shown += delegate
            {
                if (workbench.Height < 315) return;
                const int minimumCanvas = 260;
                workbench.Panel1MinSize = minimumCanvas;
                workbench.Panel2MinSize = 125;
                workbench.SplitterDistance = Math.Max(minimumCanvas, workbench.Height - (Height <= 700 ? 245 : 292));
            };
            details.SelectedIndexChanged += delegate
            {
                if (details.SelectedTab == scopeTab && workbench.Height >= 380)
                {
                    var available = workbench.Height - workbench.SplitterWidth - 220;
                    var scopeHeight = Math.Min(325, available);
                    if (workbench.Panel2.Height < scopeHeight)
                    {
                        workbench.Panel1MinSize = 220;
                        workbench.SplitterDistance = workbench.Height - workbench.SplitterWidth - scopeHeight;
                        var zoom = view.FitHeight(view.ClientSize.Height - 12);
                        if (zoom < view.ZoomFactor)
                        {
                            previousScopeZoom = view.ZoomFactor;
                            view.Zoom(zoom - view.ZoomFactor);
                        }
                    }
                }
                else if (workbench.Panel1MinSize == 220)
                {
                    workbench.SplitterDistance = Math.Max(260, workbench.SplitterDistance);
                    workbench.Panel1MinSize = 260;
                    if (previousScopeZoom.HasValue)
                    {
                        view.Zoom(previousScopeZoom.Value - view.ZoomFactor);
                        previousScopeZoom = null;
                    }
                }
            };
            return shell;
        }

        private void MakeRoomForBodePlot()
        {
            var available = workbench.ClientSize.Height - workbench.SplitterWidth - workbench.Panel1MinSize;
            var resultHeight = Math.Min(360, available);
            if (resultHeight >= workbench.Panel2MinSize && resultHeight > workbench.Panel2.Height)
                workbench.SplitterDistance = workbench.ClientSize.Height - workbench.SplitterWidth - resultHeight;
        }

        private void ToggleAgent()
        {
            agentVisible = !agentVisible;
            float scale;
            using (var graphics = CreateGraphics()) scale = graphics.DpiX / 96f;
            commandColumn.Width = agentVisible ? 0 : 154 * scale;
            agentColumn.Width = agentVisible ? Math.Min(384 * scale, ClientSize.Width * 0.46f) : 0;
            instrumentRail.Visible = !agentVisible;
            agentPanel.Visible = agentVisible;
            if (agentVisible) { agentPanel.BringToFront(); agentPanel.FocusTask(); }
        }

        private Control Explorer()
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
                Margin = new Padding(0, 0, 10, 0), BackColor = Theme.Surface };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            var head = new Panel { Dock = DockStyle.Fill, BackColor = Theme.SurfaceAlt, Margin = Padding.Empty };
            head.Paint += delegate(object sender, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Theme.DrawIcon(e.Graphics, "chip", new RectangleF(12, 12, 18, 18), Theme.Accent);
                Theme.Label(e.Graphics, "工程浏览器", Theme.BodyBold, new Rectangle(38, 0, head.Width - 44, head.Height), Theme.Ink,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, head.Height - 1, head.Width, head.Height - 1);
            };
            panel.Controls.Add(head, 0, 0);
            panel.Controls.Add(librarySearch, 0, 1);
            tips.SetToolTip(librarySearch, "按名称或型号搜索元件 (Ctrl+F)");
            explorer.Nodes.Add(projectNode);
            explorer.ShowNodeToolTips = true;
            explorer.Nodes.Add(kiCadNode);
            CanvasCommand(LoadBundledLibrary);
            var library = new TreeNode("内置仿真元件");
            explorer.Nodes.Insert(1, library);
            var sources = new TreeNode("电源与接地");
            AddLibrary(sources, Circuit.Voltage, Circuit.Pulse, Circuit.Sine, Circuit.CurrentSource, Circuit.Battery);
            var ground = sources.Nodes.Add("GND 接地");
            ground.Tag = SchematicEditor.GroundItem;
            library.Nodes.Add(sources);
            AddLibraryGroup(library, "无源元件", Circuit.Resistor, Circuit.Capacitor, Circuit.PolarizedCapacitor, Circuit.Inductor);
            AddLibraryGroup(library, "温度传感器", Circuit.NtcThermistor, Circuit.PlatinumRtd);
            AddLibraryGroup(library, "环境与负载", Circuit.ManualSwitch, Circuit.PhotoSwitch, Circuit.ThermalSwitch);
            AddLibraryGroup(library, "二极管", Circuit.Led, Circuit.SwitchingDiode, Circuit.RectifierDiode, Circuit.SchottkyDiode, Circuit.ZenerDiode);
            AddLibraryGroup(library, "机电元件", Circuit.DcMotor, Circuit.Conveyor, Circuit.Hoist);
            AddLibraryGroup(library, "数字逻辑", Circuit.LogicInverter);
            library.Expand();
            libraryRoots = new[] { projectNode, library, kiCadNode };
            explorer.NodeMouseDoubleClick += (sender, args) => ActivateExplorerNode(args.Node);
            explorer.KeyDown += (sender, args) =>
            {
                if (args.KeyCode != Keys.Enter) return;
                args.SuppressKeyPress = true;
                ActivateExplorerNode(explorer.SelectedNode);
            };
            librarySearch.TextChanged += delegate { RefreshPartSearch(); };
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
                else if (kind != SchematicEditor.GroundItem && Array.IndexOf(Circuit.Kinds, kind) < 0) return;
                tabs.SelectedIndex = 0;
                var data = new DataObject(SchematicEditor.LibraryDragFormat, kind);
                explorer.DoDragDrop(data, DragDropEffects.Copy);
            };
            var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(4, 6, 4, 0), Margin = Padding.Empty };
            body.Controls.Add(explorer);
            panel.Controls.Add(body, 0, 2);
            var hint = new Label { Dock = DockStyle.Fill, Text = "拖入画布，或双击后点击落位", ForeColor = Theme.Faint,
                Font = Theme.Small, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(13, 0, 0, 0), BackColor = Theme.SurfaceAlt };
            hint.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, hint.Width, 0);
            };
            panel.Controls.Add(hint, 0, 3);
            return panel;
        }

        private void ActivateExplorerNode(TreeNode node)
        {
            if (node == null || running || instrumentRunning) return;
            var symbol = node.Tag as KiCadLibrarySymbol;
            if (symbol != null)
            {
                BeginSchematicPlacement(symbol.Kind, symbol);
                return;
            }
            var tag = node.Tag as string;
            if (tag == "diagram") tabs.SelectedIndex = 0;
            else if (tag == "preview") tabs.SelectedTab = modelTab;
            else if (tag == "components") details.SelectedIndex = 0;
            else if (tag == "search-all-symbols") CanvasCommand(() =>
                ShowLibraryBrowser(librarySymbols.Values, initialQuery: librarySearch.Text, includeBuiltIns: true));
            else if (tag == "import-kicad") CanvasCommand(BrowseKiCadLibrary);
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

        private Control Rail()
        {
            var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty, BackColor = Theme.AppBg };
            var bar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, Padding = Padding.Empty, Margin = Padding.Empty, BackColor = Theme.AppBg };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            viewport.Controls.Add(bar);
            bar.Controls.Add(RailSection("仪表工具"));
            var tools = new[] {
                Tile("工作点", "op", "直流工作点设置", delegate { OpenSimulationSettings(0); }),
                Tile("瞬态", "scope", "瞬态分析设置", delegate { OpenSimulationSettings(1); }),
                Tile("直流扫描", "sweep", "直流电压扫描设置", delegate { OpenSimulationSettings(2); }),
                Tile("交流扫频", "sweep", "交流扫频与波特图", delegate { OpenSimulationSettings(3); }),
                Tile("示波器", "scope", "双通道示波器", delegate { SelectInstrument(scopeTab); }),
                Tile("万用表", "op", "直流万用表", delegate { SelectInstrument(meterTab); }),
                Tile("三维视图", "cube", "三维装配预览", delegate { tabs.SelectedTab = modelTab; }),
                Tile("故障诊断", "diagnose", "测量与故障诊断", delegate { details.SelectedIndex = 2; })
            };
            bar.Controls.AddRange(tools);
            bar.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border, Margin = new Padding(0, 1, 0, 7) });
            bar.Controls.Add(Tile("AI 工程助手", "ai", "打开 AI 工程助手 · Ctrl+K", delegate { ToggleAgent(); }, ButtonKind.Tinted));
            bar.Controls.Add(RailSection("画布缩放"));
            var zoom = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
                Margin = new Padding(0, 2, 0, 0), BackColor = Theme.AppBg };
            zoom.Controls.AddRange(new Control[] {
                Square("zoom-in", "放大画布", delegate { view.Zoom(0.2f); }),
                Square("zoom-out", "缩小画布", delegate { view.Zoom(-0.2f); }),
                Square("fit", "显示全部元件", delegate { view.FitAll(); })
            });
            bar.Controls.Add(zoom);
            return viewport;
        }

        private UiSection RailSection(string text)
        {
            return new UiSection { Text = text, Dock = DockStyle.Top, Height = 24, Margin = new Padding(0, 0, 0, 4) };
        }

        private UiButton Tile(string text, string icon, string tip, EventHandler handler, ButtonKind kind = ButtonKind.Normal)
        {
            var button = new UiButton { Text = text, Icon = icon, Kind = kind, AlignLeft = true, Radius = 8,
                AutoSize = true, Dock = DockStyle.Top, Height = 34, Margin = new Padding(0, 0, 0, 5), AccessibleName = tip };
            button.Click += handler;
            tips.SetToolTip(button, tip);
            return button;
        }

        private UiButton Square(string icon, string tip, EventHandler handler)
        {
            var button = new UiButton { Icon = icon, AutoSize = false, MinimumSize = new Size(30, 30), Width = 30, Height = 30,
                Margin = new Padding(0, 0, 4, 0), Padding = Padding.Empty, AccessibleName = tip };
            button.Click += handler;
            tips.SetToolTip(button, tip);
            return button;
        }
    }
}
