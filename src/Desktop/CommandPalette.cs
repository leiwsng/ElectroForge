using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace ElectroForge.Desktop
{
    internal sealed class PaletteCommand
    {
        public string Category;
        public string Title;
        public string Subtitle;
        public string Shortcut;
        public string Icon;
        public Action Execute;

        public PaletteCommand(string category, string title, string subtitle, string icon, Action execute, string shortcut = null)
        {
            Category = category;
            Title = title;
            Subtitle = subtitle;
            Icon = icon;
            Execute = execute;
            Shortcut = shortcut;
        }
    }

    /// <summary>Ctrl+K searchable command &amp; tool launcher that replaces long nested dropdown menus.</summary>
    internal sealed class CommandPaletteDialog : Form
    {
        private static readonly string[] Categories = { "全部", "仿真与分析", "国标与课程", "机电与 3D", "导入导出", "工程与扩展" };

        private readonly List<PaletteCommand> allCommands;
        private readonly Action<string> sendToAi;
        private readonly UiTextBox searchBox;
        private readonly CommandListView listView;
        private readonly List<UiButton> categoryButtons = new List<UiButton>();
        private string activeCategory = "全部";

        internal CommandPaletteDialog(List<PaletteCommand> commands, Action<string> aiFallback)
        {
            allCommands = commands ?? new List<PaletteCommand>();
            sendToAi = aiFallback;

            Text = "ElectroForge 命令与工具箱 (Ctrl+K)";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(680, 470);
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
            Font = Theme.Body;
            Padding = new Padding(14, 12, 14, 12);
            Theme.ApplyDarkTitleBar(this);

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                BackColor = Theme.Surface,
                Margin = Padding.Empty
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            Controls.Add(layout);

            var searchRow = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = Padding.Empty,
                BackColor = Theme.Surface
            };
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var searchIcon = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = Padding.Empty };
            searchIcon.Paint += delegate(object sender, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.DrawIcon(e.Graphics, "search", new RectangleF(4, 7, 16, 16), Theme.Accent);
            };
            searchBox = new UiTextBox
            {
                Dock = DockStyle.Fill,
                Font = Theme.Body,
                BackColor = Theme.SurfaceAlt,
                ForeColor = Theme.Ink,
                CueText = "搜索 30+ 项分析工具、国标导出、机电模板，或直接输入 AI 任务按 Enter…",
                AccessibleName = "命令搜索框",
                Margin = new Padding(0, 3, 0, 3)
            };
            searchRow.Controls.Add(searchIcon, 0, 0);
            searchRow.Controls.Add(searchBox, 1, 0);
            layout.Controls.Add(searchRow, 0, 0);

            var filterBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                BackColor = Theme.Surface,
                Padding = new Padding(0, 4, 0, 2),
                Margin = Padding.Empty
            };
            foreach (var cat in Categories)
            {
                var currentCat = cat;
                var btn = new UiButton
                {
                    Text = currentCat,
                    AutoSize = true,
                    MinimumSize = new Size(48, 26),
                    Padding = new Padding(10, 0, 10, 0),
                    Font = Theme.Small,
                    Kind = currentCat == activeCategory ? ButtonKind.Tinted : ButtonKind.Subtle,
                    Margin = new Padding(0, 0, 5, 0)
                };
                btn.Click += delegate
                {
                    activeCategory = currentCat;
                    UpdateCategoryButtons();
                    RefreshResults();
                    searchBox.Focus();
                };
                categoryButtons.Add(btn);
                filterBar.Controls.Add(btn);
            }
            layout.Controls.Add(filterBar, 0, 1);

            listView = new CommandListView { Dock = DockStyle.Fill };
            listView.ItemActivated += ExecuteCommand;
            layout.Controls.Add(listView, 0, 2);

            var footer = new Label
            {
                Dock = DockStyle.Fill,
                Text = "↑↓ 选择命令 · Enter 立即执行 · Esc 关闭 · 输入自然语言需求可直接转交 AI 工程助手",
                Font = Theme.Small,
                ForeColor = Theme.Faint,
                TextAlign = ContentAlignment.BottomLeft
            };
            layout.Controls.Add(footer, 0, 3);

            searchBox.TextChanged += delegate { RefreshResults(); };
            KeyDown += OnDialogKeyDown;
            Shown += delegate { searchBox.Focus(); };
            RefreshResults();
        }

        public Action PendingAction { get; private set; }

        private void UpdateCategoryButtons()
        {
            foreach (var btn in categoryButtons)
            {
                btn.Kind = btn.Text == activeCategory ? ButtonKind.Tinted : ButtonKind.Subtle;
                btn.Invalidate();
            }
        }

        private void RefreshResults()
        {
            var q = (searchBox.Text ?? string.Empty).Trim();
            var items = new List<PaletteCommand>();
            foreach (var cmd in allCommands)
            {
                if (activeCategory != "全部" && cmd.Category != activeCategory) continue;
                if (q.Length > 0)
                {
                    var match = ContainsIgnoreCase(cmd.Title, q) ||
                        ContainsIgnoreCase(cmd.Subtitle, q) ||
                        ContainsIgnoreCase(cmd.Category, q) ||
                        ContainsIgnoreCase(cmd.Shortcut, q);
                    if (!match) continue;
                }
                items.Add(cmd);
            }

            if (q.Length >= 2 && sendToAi != null)
            {
                var captured = q;
                items.Add(new PaletteCommand(
                    "AI 助手",
                    "交给 AI 工程助手执行：“" + captured + "”",
                    "在独立工程草稿中执行修改并调用真实 ngspice 验证",
                    "ai",
                    delegate { sendToAi(captured); },
                    "AI 任务"));
            }
            listView.SetItems(items);
        }

        private static bool ContainsIgnoreCase(string source, string query)
        {
            return !string.IsNullOrEmpty(source) && source.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void OnDialogKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                DialogResult = DialogResult.Cancel;
                Close();
            }
            else if (e.KeyCode == Keys.Down)
            {
                e.SuppressKeyPress = true;
                listView.MoveSelection(1);
            }
            else if (e.KeyCode == Keys.Up)
            {
                e.SuppressKeyPress = true;
                listView.MoveSelection(-1);
            }
            else if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                var selected = listView.SelectedCommand;
                if (selected != null) ExecuteCommand(selected);
            }
        }

        private void ExecuteCommand(PaletteCommand cmd)
        {
            if (cmd == null || cmd.Execute == null) return;
            PendingAction = cmd.Execute;
            DialogResult = DialogResult.OK;
            Close();
        }

        private sealed class CommandListView : Panel
        {
            private const int RowHeight = 46;
            private List<PaletteCommand> items = new List<PaletteCommand>();
            private int selectedIndex;
            private int hoverIndex = -1;
            private int scrollOffset;

            internal event Action<PaletteCommand> ItemActivated;

            internal CommandListView()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
                BackColor = Theme.SurfaceSunken;
                Cursor = Cursors.Hand;
            }

            internal PaletteCommand SelectedCommand
            {
                get { return selectedIndex >= 0 && selectedIndex < items.Count ? items[selectedIndex] : null; }
            }

            internal void SetItems(List<PaletteCommand> next)
            {
                items = next ?? new List<PaletteCommand>();
                selectedIndex = items.Count > 0 ? 0 : -1;
                hoverIndex = -1;
                scrollOffset = 0;
                Invalidate();
            }

            internal void MoveSelection(int delta)
            {
                if (items.Count == 0) return;
                selectedIndex = Math.Max(0, Math.Min(items.Count - 1, selectedIndex + delta));
                EnsureVisible(selectedIndex);
                Invalidate();
            }

            private void EnsureVisible(int index)
            {
                var top = index * RowHeight;
                var bottom = top + RowHeight;
                var viewHeight = Math.Max(RowHeight, Height - 4);
                if (top < scrollOffset) scrollOffset = top;
                else if (bottom > scrollOffset + viewHeight) scrollOffset = bottom - viewHeight;
                scrollOffset = Math.Max(0, Math.Min(MaxScroll(), scrollOffset));
            }

            private int MaxScroll()
            {
                return Math.Max(0, items.Count * RowHeight - Math.Max(1, Height - 4));
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                scrollOffset = Math.Max(0, Math.Min(MaxScroll(), scrollOffset - (e.Delta > 0 ? RowHeight : -RowHeight)));
                Invalidate();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                var idx = IndexAt(e.Y);
                if (idx != hoverIndex)
                {
                    hoverIndex = idx;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (hoverIndex != -1) { hoverIndex = -1; Invalidate(); }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                var idx = IndexAt(e.Y);
                if (idx >= 0 && idx < items.Count)
                {
                    selectedIndex = idx;
                    Invalidate();
                    if (ItemActivated != null) ItemActivated(items[idx]);
                }
            }

            private int IndexAt(int y)
            {
                var idx = (y - 2 + scrollOffset) / RowHeight;
                return idx >= 0 && idx < items.Count ? idx : -1;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var outer = new Rectangle(0, 0, Width - 1, Height - 1);
                Theme.FillRounded(g, outer, 8, Theme.SurfaceSunken);
                Theme.StrokeRounded(g, outer, 8, Theme.Border);

                if (items.Count == 0)
                {
                    Theme.Label(g, "没有匹配的命令 · 试试输入“相量”“小车”“KiCad”或自然语言电路任务", Theme.Body,
                        outer, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    return;
                }

                var state = g.Save();
                g.SetClip(new Rectangle(1, 1, Width - 2, Height - 2));
                for (var i = 0; i < items.Count; i++)
                {
                    var y = 2 + i * RowHeight - scrollOffset;
                    if (y + RowHeight < 0 || y > Height) continue;
                    var row = new Rectangle(4, y, Width - 14, RowHeight - 2);
                    var selected = i == selectedIndex;
                    var hot = i == hoverIndex && !selected;
                    if (selected)
                    {
                        Theme.FillRounded(g, row, 6, Theme.AccentSoft);
                        Theme.StrokeRounded(g, row, 6, Theme.AccentBorder);
                    }
                    else if (hot)
                    {
                        Theme.FillRounded(g, row, 6, Theme.SurfaceHover);
                    }

                    var cmd = items[i];
                    Theme.DrawIcon(g, cmd.Icon ?? "bolt", new RectangleF(row.X + 10, row.Y + 13, 18, 18),
                        selected ? Theme.Accent : Theme.Teal);

                    var rightStop = row.Right - 10;
                    if (!string.IsNullOrEmpty(cmd.Shortcut))
                    {
                        var sw = Theme.Measure(cmd.Shortcut, Theme.MonoSmall).Width + 16;
                        var badge = new Rectangle(rightStop - sw, row.Y + 11, sw, 22);
                        Theme.FillRounded(g, badge, 5, Theme.SurfaceAlt);
                        Theme.StrokeRounded(g, badge, 5, Theme.Border);
                        Theme.Label(g, cmd.Shortcut, Theme.MonoSmall, badge, Theme.Muted,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                        rightStop = badge.Left - 8;
                    }

                    var catW = Theme.Measure(cmd.Category, Theme.Small).Width + 14;
                    var catBadge = new Rectangle(rightStop - catW, row.Y + 11, catW, 22);
                    Theme.FillRounded(g, catBadge, 5, Theme.Surface);
                    Theme.Label(g, cmd.Category, Theme.Small, catBadge, Theme.Faint,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                    rightStop = catBadge.Left - 8;

                    var textWidth = Math.Max(60, rightStop - (row.X + 38));
                    Theme.Label(g, cmd.Title, Theme.BodyBold,
                        new Rectangle(row.X + 36, row.Y + 4, textWidth, 20),
                        selected ? Theme.Accent : Theme.Ink,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                    Theme.Label(g, cmd.Subtitle ?? string.Empty, Theme.Small,
                        new Rectangle(row.X + 36, row.Y + 23, textWidth, 18),
                        Theme.Muted,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                }

                // Subtle custom scroll thumb
                if (MaxScroll() > 0)
                {
                    var totalH = items.Count * RowHeight;
                    var thumbH = Math.Max(24, (Height - 8) * (Height - 8) / totalH);
                    var thumbY = 4 + (Height - 8 - thumbH) * scrollOffset / MaxScroll();
                    using (var thumb = new SolidBrush(Theme.BorderStrong))
                        g.FillRectangle(thumb, Width - 6, thumbY, 3, thumbH);
                }
                g.Restore(state);
            }
        }
    }
}
