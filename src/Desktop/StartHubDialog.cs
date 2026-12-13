using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ElectroForge.Desktop
{
    /// <summary>
    /// Unified Start Hub dialog (工程启动台): lets users enter ElectroForge through 5 clear engineering
    /// workflows (2D Circuit, 3D Forge3D, Course Labs, Fault Diagnosis, AI Copilot), quick templates, or recent projects.
    /// </summary>
    internal sealed class StartHubDialog : Form
    {
        internal Action SelectedAction { get; private set; }

        internal sealed class ScenarioItem
        {
            public string Badge;
            public string Title;
            public string Description;
            public string Icon;
            public Action Action;
        }

        internal sealed class QuickTemplateItem
        {
            public string Title;
            public Action Action;
        }

        internal StartHubDialog(
            IList<ScenarioItem> scenarios,
            IList<QuickTemplateItem> templates,
            IList<RecentProjectEntry> recents,
            Action<string> openRecent,
            Action openFile)
        {
            Text = "ElectroForge · 工程启动台";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Width = 1100;
            Height = 770;
            Font = Theme.Body;
            BackColor = Theme.AppBg;
            ForeColor = Theme.Ink;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            Theme.ApplyDarkTitleBar(this);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(18, 16, 18, 14),
                BackColor = Theme.AppBg
            };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 72));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 132));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 28));
            Controls.Add(root);

            // Header banner
            var head = new Panel { Dock = DockStyle.Fill, BackColor = Theme.AppBg, Margin = Padding.Empty };
            var title = new Label
            {
                Text = "开始创作",
                Font = Theme.Title,
                ForeColor = Theme.Ink,
                AutoSize = true,
                Location = new Point(0, 2)
            };
            var sub = new Label
            {
                Text = "电路仿真  /  机电沙盒  /  课程实验与诊断",
                Font = Theme.Small,
                ForeColor = Theme.Muted,
                AutoSize = true,
                Location = new Point(0, 40)
            };
            var openBtn = Workspace.Button("打开工程…", "open", delegate
            {
                SelectedAction = openFile;
                DialogResult = DialogResult.OK;
                Close();
            });
            openBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            openBtn.Location = new Point(head.Width - openBtn.PreferredSize.Width, 8);
            head.Resize += delegate { openBtn.Location = new Point(Math.Max(0, head.Width - openBtn.Width), 8); };
            head.Controls.AddRange(new Control[] { title, sub, openBtn });
            root.Controls.Add(head, 0, 0);

            // Reserve room for two rows of scenarios at the default size.
            var cards = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                WrapContents = true,
                BackColor = Theme.AppBg,
                Margin = new Padding(0, 6, 0, 6)
            };
            foreach (var item in scenarios)
            {
                var captured = item;
                cards.Controls.Add(BuildScenarioCard(captured));
            }
            root.Controls.Add(cards, 0, 1);

            // Quick templates strip
            var templateBox = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(12, 8, 12, 8), Margin = new Padding(0, 4, 0, 8) };
            templateBox.Paint += delegate(object sender, PaintEventArgs e)
            {
                Theme.StrokeRounded(e.Graphics, new Rectangle(0, 0, templateBox.Width - 1, templateBox.Height - 1), 8, Theme.Border);
            };
            var tTitle = new Label { Text = "一键载入典型模板", Font = Theme.SmallBold, ForeColor = Theme.Muted, Dock = DockStyle.Top, Height = 20 };
            var tFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, AutoScroll = true, BackColor = Theme.Surface, Padding = new Padding(0, 4, 0, 0) };
            foreach (var tpl in templates)
            {
                var captured = tpl;
                var btn = Workspace.Button(captured.Title, null, delegate
                {
                    SelectedAction = captured.Action;
                    DialogResult = DialogResult.OK;
                    Close();
                }, false, ButtonKind.Tinted);
                btn.Font = Theme.Small;
                btn.MinimumSize = new Size(54, 28);
                tFlow.Controls.Add(btn);
            }
            templateBox.Controls.Add(tFlow);
            templateBox.Controls.Add(tTitle);
            root.Controls.Add(templateBox, 0, 2);

            // Recent projects panel
            var recentPanel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(12, 8, 12, 8), Margin = Padding.Empty };
            recentPanel.Paint += delegate(object sender, PaintEventArgs e)
            {
                Theme.StrokeRounded(e.Graphics, new Rectangle(0, 0, recentPanel.Width - 1, recentPanel.Height - 1), 8, Theme.Border);
            };
            var rTitle = new Label { Text = "最近打开的工程", Font = Theme.SmallBold, ForeColor = Theme.Muted, Dock = DockStyle.Top, Height = 22 };
            if (recents == null || recents.Count == 0)
            {
                var empty = new Label
                {
                    Text = "暂无最近工程记录。打开或保存任意 .efproj 工程后，这里会自动显示快捷入口。",
                    Font = Theme.Small,
                    ForeColor = Theme.Faint,
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleCenter
                };
                recentPanel.Controls.Add(empty);
            }
            else
            {
                var list = new ListBox
                {
                    Dock = DockStyle.Fill,
                    BackColor = Theme.Surface,
                    ForeColor = Theme.Ink,
                    BorderStyle = BorderStyle.None,
                    Font = Theme.Body,
                    IntegralHeight = false,
                    ItemHeight = 26
                };
                foreach (var entry in recents)
                    list.Items.Add(string.Format("[{0}]  {1}  —  {2}", entry.Mode ?? "2D", entry.Name, Path.GetFileName(entry.Path)));
                list.DoubleClick += delegate
                {
                    if (list.SelectedIndex < 0 || list.SelectedIndex >= recents.Count) return;
                    var path = recents[list.SelectedIndex].Path;
                    SelectedAction = delegate { openRecent(path); };
                    DialogResult = DialogResult.OK;
                    Close();
                };
                list.KeyDown += delegate(object sender, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Enter && list.SelectedIndex >= 0 && list.SelectedIndex < recents.Count)
                    {
                        var path = recents[list.SelectedIndex].Path;
                        SelectedAction = delegate { openRecent(path); };
                        DialogResult = DialogResult.OK;
                        Close();
                    }
                };
                recentPanel.Controls.Add(list);
            }
            recentPanel.Controls.Add(rTitle);
            root.Controls.Add(recentPanel, 0, 3);

            KeyPreview = true;
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
            };
        }

        private Control BuildScenarioCard(ScenarioItem item)
        {
            var card = new Panel
            {
                Width = 330,
                Height = 142,
                AccessibleName = item.Title,
                AccessibleDescription = item.Description,
                AccessibleRole = AccessibleRole.PushButton,
                Margin = new Padding(0, 0, 12, 12),
                BackColor = Theme.Surface,
                Cursor = Cursors.Hand
            };
            var hover = false;
            card.Paint += delegate(object sender, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var box = new Rectangle(0, 0, card.Width - 1, card.Height - 1);
                Theme.FillRounded(g, box, 10, hover ? Theme.SurfaceHover : Theme.Surface);
                Theme.StrokeRounded(g, box, 10, hover ? Theme.AccentBorder : Theme.Border);

                var iconRect = new RectangleF(14, 14, 20, 20);
                Theme.DrawIcon(g, item.Icon ?? "bolt", iconRect, Theme.Accent);
                Theme.Label(g, item.Badge ?? "", Theme.Small, new Rectangle(card.Width - 94, 12, 82, 20),
                    Theme.Teal, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                Theme.Label(g, item.Title ?? "", Theme.BodyBold, new Rectangle(40, 12, card.Width - 134, 24),
                    hover ? Theme.Accent : Theme.Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                Theme.Label(g, item.Description ?? "", Theme.Small, new Rectangle(14, 42, card.Width - 28, card.Height - 52),
                    Theme.Muted, TextFormatFlags.WordBreak);
            };
            card.MouseEnter += delegate { hover = true; card.Invalidate(); };
            card.MouseLeave += delegate { hover = false; card.Invalidate(); };
            card.Click += delegate
            {
                SelectedAction = item.Action;
                DialogResult = DialogResult.OK;
                Close();
            };
            return card;
        }
    }
}
