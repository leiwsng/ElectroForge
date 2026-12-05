using System;
using System.Drawing;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        private readonly TabControl details = new TabControl { Dock = DockStyle.Fill };
        private readonly TreeView explorer = new TreeView { Dock = DockStyle.Fill, HideSelection = false,
            BorderStyle = BorderStyle.None, AccessibleName = "工程树与元件库" };
        private readonly TreeNode projectNode = new TreeNode("当前工程");
        private ColumnStyle commandColumn;
        private Control instrumentRail;
        private bool agentVisible;

        private Control Workbench()
        {
            var workbench = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
                Margin = new Padding(12, 0, 12, 0), BackColor = Color.FromArgb(213, 226, 244), SplitterWidth = 7 };
            var design = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Paper };
            design.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 184));
            design.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            commandColumn = new ColumnStyle(SizeType.Absolute, 112);
            design.ColumnStyles.Add(commandColumn);
            design.Controls.Add(Explorer(), 0, 0);
            design.Controls.Add(tabs, 1, 0);
            var right = new Panel { Dock = DockStyle.Fill, Margin = new Padding(6, 2, 0, 0) };
            instrumentRail = Rail();
            right.Controls.Add(instrumentRail);
            right.Controls.Add(agentPanel);
            design.Controls.Add(right, 2, 0);
            agentPanel.Visible = false;
            workbench.Panel1.Controls.Add(design);
            workbench.Panel2.Controls.Add(details);
            Shown += delegate
            {
                if (workbench.Height < 315) return;
                workbench.Panel1MinSize = 178;
                workbench.Panel2MinSize = 125;
                workbench.SplitterDistance = Math.Max(178, workbench.Height - 228);
            };
            return workbench;
        }

        private void ToggleAgent()
        {
            agentVisible = !agentVisible;
            commandColumn.Width = agentVisible ? 365 : 112;
            instrumentRail.Visible = !agentVisible;
            agentPanel.Visible = agentVisible;
            if (agentVisible) { agentPanel.BringToFront(); agentPanel.FocusTask(); }
        }

        private Control Explorer()
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
                Margin = new Padding(0, 0, 8, 0), BackColor = Color.White };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.Controls.Add(new Label { Text = "工程浏览器", Dock = DockStyle.Fill, Padding = new Padding(10, 7, 0, 0),
                ForeColor = Accent, Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold) }, 0, 0);
            explorer.ItemHeight = 25;
            explorer.ForeColor = Ink;
            explorer.ShowNodeToolTips = true;
            explorer.Nodes.Add(projectNode);
            var library = explorer.Nodes.Add("元件库");
            var sources = library.Nodes.Add("激励源");
            AddLibrary(sources, Circuit.Voltage, Circuit.Pulse);
            var passives = library.Nodes.Add("无源元件");
            AddLibrary(passives, Circuit.Resistor, Circuit.Capacitor, Circuit.Inductor);
            var sensors = library.Nodes.Add("环境与负载");
            AddLibrary(sensors, Circuit.Led, Circuit.PhotoSwitch, Circuit.ThermalSwitch);
            library.ExpandAll();
            explorer.NodeMouseDoubleClick += (sender, args) =>
            {
                var tag = args.Node.Tag as string;
                if (tag == null || running) return;
                if (tag == "diagram") tabs.SelectedIndex = 0;
                else if (tag == "preview") tabs.SelectedTab = modelTab;
                else if (tag == "components") details.SelectedIndex = 0;
                else
                {
                    var index = Array.IndexOf(Circuit.Kinds, tag);
                    if (index < 0) return;
                    kinds.SelectedIndex = index;
                    AddPart();
                    details.SelectedIndex = 0;
                }
            };
            panel.Controls.Add(explorer, 0, 1);
            return panel;
        }

        private static void AddLibrary(TreeNode root, params string[] entries)
        {
            foreach (var kind in entries)
            {
                var node = root.Nodes.Add(Circuit.Label(kind));
                node.Tag = kind;
                node.ToolTipText = "双击放置 " + Circuit.Label(kind);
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
            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, AutoScroll = true, Padding = new Padding(8, 8, 0, 0), Margin = Padding.Empty, BackColor = Paper };
            bar.Controls.Add(BarLabel("仪表工具"));
            var tools = new[] {
                Button("工作点", async delegate { analysis.SelectedIndex = 0; await Run(true); }),
                Button("示波器", async delegate { analysis.SelectedIndex = 1; await Run(true); }),
                Button("直流扫描", async delegate { analysis.SelectedIndex = 2; await Run(true); }),
                Button("三维视图", delegate { tabs.SelectedTab = modelTab; }),
                Button("故障诊断", delegate { details.SelectedIndex = 2; }),
                Button("AI 工程助手", delegate { ToggleAgent(); })
            };
            foreach (var button in tools)
            {
                button.Width = 92;
                button.AutoSize = false;
                button.Padding = Padding.Empty;
                button.Font = new Font("Microsoft YaHei UI", 9f);
                button.Margin = new Padding(0, 2, 0, 2);
                bar.Controls.Add(button);
            }
            bar.Controls.Add(BarLabel("画布缩放"));
            foreach (var zoom in new[] {
                Button("放大 +", delegate { view.Zoom(0.2f); }),
                Button("缩小 −", delegate { view.Zoom(-0.2f); }),
                Button("100%", delegate { view.ResetZoom(); })
            })
            {
                zoom.Width = 86;
                zoom.AutoSize = false;
                zoom.Margin = new Padding(0, 2, 0, 2);
                bar.Controls.Add(zoom);
            }
            return bar;
        }
    }
}
