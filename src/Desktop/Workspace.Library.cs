using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        private readonly Dictionary<string, KiCadLibrarySymbol> librarySymbols =
            new Dictionary<string, KiCadLibrarySymbol>(StringComparer.OrdinalIgnoreCase);
        private readonly TreeNode kiCadNode = new TreeNode("KiCad 开源符号库");

        private void LoadBundledLibrary()
        {
            var folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "kicad-symbols-9.0.0");
            if (Directory.Exists(folder))
                RegisterLibrary(Directory.GetFiles(folder, "*.kicad_sym").OrderBy(file => file).SelectMany(KiCadLibrary.Read));
            else RefreshLibraryTree();
        }

        private void RegisterLibrary(IEnumerable<KiCadLibrarySymbol> entries)
        {
            foreach (var symbol in entries)
                if (!librarySymbols.ContainsKey(symbol.Id)) librarySymbols.Add(symbol.Id, symbol);
            RefreshLibraryTree();
        }

        private void RefreshLibraryTree()
        {
            explorer.BeginUpdate();
            try
            {
                var expanded = kiCadNode.Nodes.Cast<TreeNode>().Where(node => node.IsExpanded).Select(node => node.Text).ToArray();
                kiCadNode.Nodes.Clear();
                kiCadNode.Nodes.Add("浏览完整符号库…").Tag = "search-all-symbols";
                kiCadNode.Nodes.Add("导入 .kicad_sym…").Tag = "import-kicad";
                var groups = librarySymbols.Values.Where(item => item.Drawing != null)
                    .OrderBy(item => item.Id, StringComparer.OrdinalIgnoreCase).GroupBy(item => item.Id.Split(':')[0]);
                foreach (var group in groups)
                {
                    var folder = kiCadNode.Nodes.Add(group.Key);
                    foreach (var symbol in group)
                    {
                        var node = folder.Nodes.Add(symbol.Id.Substring(group.Key.Length + 1));
                        node.Tag = symbol;
                        node.ToolTipText = symbol.Id + " · 仿真模型 " + Circuit.Label(symbol.Kind);
                    }
                    if (expanded.Contains(group.Key)) folder.Expand();
                }
                kiCadNode.Expand();
            }
            finally { explorer.EndUpdate(); }
            RefreshPartSearch();
        }

        private void ApplyStandardSymbols()
        {
            if (!Circuit.Kinds.Any(kind => DefaultSchematicSymbol(kind) != null))
                throw new InvalidDataException("请先浏览并加载 KiCad 符号库。");
            var next = Snapshot();
            var count = 0;
            foreach (var part in next.Parts.Where(item => item.ImportedSymbol == null))
                if (UseStandardSymbol(part)) count++;
            if (count > 0) ApplySchematic(next);
            ShowMessage("已应用 " + count + " 个 KiCad 标准符号");
        }

        private Project CreateWorkspaceSample(string example)
        {
            var sample = Samples.CreateWired(example);
            foreach (var part in sample.Parts) UseStandardSymbol(part);
            return sample;
        }

        private KiCadLibrarySymbol DefaultSchematicSymbol(string kind)
        {
            KiCadLibrarySymbol symbol;
            var id = KiCadLibrary.PreferredSymbolId(kind);
            return id != null && librarySymbols.TryGetValue(id, out symbol) && symbol.Kind == kind &&
                symbol.Drawing != null ? symbol : null;
        }

        private bool UseStandardSymbol(Part part)
        {
            KiCadLibrarySymbol symbol;
            if (part.LibrarySymbol == null)
            {
                symbol = DefaultSchematicSymbol(part.Kind);
                if (symbol == null) return false;
            }
            else if (!librarySymbols.TryGetValue(part.LibrarySymbol, out symbol) ||
                symbol.Kind != part.Kind || symbol.Drawing == null) return false;
            symbol.ApplyDrawing(part);
            return true;
        }

        private void BrowseKiCadLibrary() { BrowseKiCadLibrary(null); }

        private void BrowseKiCadLibrary(PointF? position)
        {
            using (var open = new OpenFileDialog { Filter = "KiCad 符号库 (*.kicad_sym)|*.kicad_sym", Multiselect = true,
                InitialDirectory = FindKiCadSymbolDirectory() })
            {
                if (open.ShowDialog(this) != DialogResult.OK) return;
                var entries = open.FileNames.SelectMany(KiCadLibrary.Read).ToArray();
                RegisterLibrary(entries);
                ShowLibraryBrowser(entries, position);
            }
        }

        private void ShowLibraryBrowser(IEnumerable<KiCadLibrarySymbol> symbols, PointF? position = null,
            string initialQuery = "", bool includeBuiltIns = false)
        {
            var entries = symbols.ToArray();
            using (var dialog = Window(includeBuiltIns ? "放置元件" : "KiCad 符号库", 730, 510))
            {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, Padding = new Padding(12) };
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
                dialog.Controls.Add(layout);
                var search = new UiTextBox { Dock = DockStyle.Top, AccessibleName = "搜索元件", CueText = "搜索元件名称、型号或库名",
                    Text = initialQuery };
                layout.Controls.Add(search, 0, 0);
                var list = new ListBox { Dock = DockStyle.Fill, AccessibleName = "KiCad 符号" };
                layout.Controls.Add(list, 0, 1);
                var detail = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = Theme.Muted };
                layout.Controls.Add(detail, 0, 2);
                var selected = new PartChoice[0];
                var add = Button("放置到原理图", delegate { dialog.DialogResult = DialogResult.OK; }, true);
                KiCadLibrarySymbol custom = null;
                var map = Button("手动映射模型…", delegate
                {
                    if (list.SelectedIndex < 0 || selected[list.SelectedIndex].Symbol == null) return;
                    var kinds = KiCadLibrary.MappableKinds;
                    var modelIndex = Choose("选择双端仿真模型", kinds.Select(Circuit.Label).ToArray());
                    if (modelIndex < 0) return;
                    try
                    {
                        custom = selected[list.SelectedIndex].Symbol.WithModel(kinds[modelIndex]);
                        librarySymbols[custom.Id] = custom;
                        RefreshLibraryTree();
                        dialog.DialogResult = DialogResult.OK;
                    }
                    catch (Exception error) { MessageBox.Show(dialog, error.Message, "无法映射"); }
                });
                var buttons = Toolbar();
                buttons.Controls.AddRange(new Control[] { add, map });
                layout.Controls.Add(buttons, 0, 3);
                dialog.AcceptButton = add;
                Action describe = delegate
                {
                    var choice = list.SelectedIndex < 0 ? null : selected[list.SelectedIndex];
                    var symbol = choice == null ? null : choice.Symbol;
                    add.Enabled = choice != null && choice.CanPlace;
                    map.Enabled = symbol != null;
                    detail.Text = choice == null ? "未找到匹配元件" : symbol == null ? choice.ToString() :
                        (symbol.Description ?? symbol.Id) + Environment.NewLine +
                        (symbol.Kind == null ? "当前无求解模型" : symbol.Drawing == null ? "当前无法绘制该符号" :
                            "原始库符号 · 仿真映射 " + Circuit.Label(symbol.Kind)) +
                        (string.IsNullOrEmpty(symbol.Datasheet) ? "" : " · " + symbol.Datasheet);
                };
                Action refresh = delegate
                {
                    selected = SearchParts(entries, search.Text, includeBuiltIns).ToArray();
                    list.BeginUpdate();
                    list.Items.Clear();
                    list.Items.AddRange(selected);
                    list.EndUpdate();
                    if (list.Items.Count > 0) list.SelectedIndex = 0;
                    describe();
                };
                list.SelectedIndexChanged += delegate { describe(); };
                list.DoubleClick += delegate { if (add.Enabled) dialog.DialogResult = DialogResult.OK; };
                search.TextChanged += delegate { refresh(); };
                search.KeyDown += (sender, args) =>
                {
                    if (args.KeyCode != Keys.Down || list.Items.Count == 0) return;
                    list.Focus();
                    args.SuppressKeyPress = true;
                };
                dialog.ActiveControl = search;
                search.SelectAll();
                refresh();
                if (dialog.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0) return;
                var placed = custom == null ? selected[list.SelectedIndex] : new PartChoice(custom.Kind, custom);
                if (placed.CanPlace) PlacePartChoice(placed, position);
            }
        }

        private static string FindKiCadSymbolDirectory()
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "KiCad");
            if (!Directory.Exists(root)) return "";
            return Directory.GetDirectories(root).OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => Path.Combine(path, "share", "kicad", "symbols"))
                .FirstOrDefault(Directory.Exists) ?? "";
        }
    }
}
