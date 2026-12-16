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
        private readonly TreeNode kiCadNode = new TreeNode("KiCad 符号库");
        private readonly LibraryState libraryState = LibraryState.Load();
        private LibraryDetail libraryDetail;

        private static List<List<KiCadLibrarySymbol>> ReadBundledLibraryFiles()
        {
            var groups = new List<List<KiCadLibrarySymbol>>();
            var folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "kicad-symbols-9.0.0");
            if (Directory.Exists(folder))
                foreach (var file in Directory.GetFiles(folder, "*.kicad_sym").OrderBy(path => path))
                    groups.Add(KiCadLibrary.Read(file).ToList());
            return groups;
        }

        private void ApplyBundledLibrary(List<List<KiCadLibrarySymbol>> groups)
        {
            if (groups != null)
                foreach (var entries in groups)
                    RegisterLibrary(entries, null, false, false);
            libraryState.KeepKnown(librarySymbols.Keys);
            RefreshLibraryTree();
        }

        private void LoadBundledLibrary()
        {
            ApplyBundledLibrary(ReadBundledLibraryFiles());
        }

        /// <summary>Registers imported symbols, keeping the first definition of a duplicated id.</summary>
        private int RegisterLibrary(IEnumerable<KiCadLibrarySymbol> entries, string sourceFile = null, bool record = false, bool refreshTree = true)
        {
            var added = 0;
            var duplicates = 0;
            var withoutModel = 0;
            foreach (var symbol in entries)
            {
                if (librarySymbols.ContainsKey(symbol.Id)) { duplicates++; continue; }
                librarySymbols.Add(symbol.Id, symbol);
                added++;
                if (symbol.Drawing == null) withoutModel++;
            }
            if (record)
            {
                libraryState.AddImport(new LibraryImportRecord {
                    File = sourceFile == null ? "多个文件" : Path.GetFileName(sourceFile),
                    Path = sourceFile, ImportedAt = LibraryState.Now(),
                    Symbols = added + duplicates, Added = added, Duplicates = duplicates, WithoutModel = withoutModel });
                try { libraryState.Save(); }
                catch (Exception error) { ShowMessage("导入记录保存失败 · " + error.Message, true); }
            }
            if (refreshTree) RefreshLibraryTree();
            return added;
        }

        private void RefreshLibraryTree()
        {
            if (explorer.IsDisposed) return;
            explorer.BeginUpdate();
            try
            {
                var expanded = kiCadNode.Nodes.Cast<TreeNode>().Where(node => node.IsExpanded).Select(node => node.Text).ToArray();
                kiCadNode.Nodes.Clear();
                var favorites = new TreeNode("收藏 (" + Resolve(libraryState.Favorites).Count() + ")");
                foreach (var symbol in Resolve(libraryState.Favorites)) AddLibrarySymbol(favorites, symbol);
                if (favorites.Nodes.Count == 0) favorites.Nodes.Add("在元件详情中点击“收藏”").Tag = null;
                kiCadNode.Nodes.Add(favorites);
                var recent = new TreeNode("最近使用 (" + Resolve(libraryState.Recent).Count() + ")");
                foreach (var symbol in Resolve(libraryState.Recent)) AddLibrarySymbol(recent, symbol);
                if (recent.Nodes.Count == 0) recent.Nodes.Add("放置过的元件会出现在这里").Tag = null;
                kiCadNode.Nodes.Add(recent);

                var categories = new TreeNode("按类别浏览 (" + librarySymbols.Count + ")");
                foreach (var category in librarySymbols.Values.GroupBy(symbol => LibraryCatalog.CategoryOf(symbol.Id, symbol.Kind))
                    .OrderBy(group => group.Key == LibraryCatalog.Uncategorised ? 1 : 0).ThenBy(group => group.Key, StringComparer.Ordinal))
                {
                    var categoryNode = categories.Nodes.Add(category.Key + " (" + category.Count() + ")");
                    foreach (var library in category.GroupBy(symbol => symbol.Id.Split(':')[0]).OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        var libraryNode = categoryNode.Nodes.Add(library.Key + " (" + library.Count() + ")");
                        foreach (var symbol in library.OrderBy(item => item.Id, StringComparer.OrdinalIgnoreCase))
                            AddLibrarySymbol(libraryNode, symbol);
                    }
                }
                kiCadNode.Nodes.Add(categories);
                kiCadNode.Nodes.Add(new TreeNode("浏览完整符号库…") { Tag = "search-all-symbols", ToolTipText = "带分类、搜索与预览的符号库窗口" });
                kiCadNode.Nodes.Add(new TreeNode("导入 .kicad_sym…") { Tag = "import-kicad" });
                kiCadNode.Nodes.Add(new TreeNode("导入记录 (" + (libraryState.Imports == null ? 0 : libraryState.Imports.Count) + ")") { Tag = "import-records" });
                foreach (var node in kiCadNode.Nodes.Cast<TreeNode>())
                    if (node.Text.StartsWith("收藏") || node.Text.StartsWith("最近")) node.Expand();
                kiCadNode.Expand();
            }
            finally { explorer.EndUpdate(); }
            RefreshPartSearch();
        }

        private IEnumerable<KiCadLibrarySymbol> Resolve(IEnumerable<string> ids)
        {
            if (ids == null) return Enumerable.Empty<KiCadLibrarySymbol>();
            return ids.Select(id => { KiCadLibrarySymbol symbol; return librarySymbols.TryGetValue(id, out symbol) ? symbol : null; })
                .Where(symbol => symbol != null);
        }

        private static void AddLibrarySymbol(TreeNode parent, KiCadLibrarySymbol symbol)
        {
            var node = parent.Nodes.Add(symbol.Id.Substring(symbol.Id.IndexOf(':') + 1));
            node.Tag = symbol;
            node.ToolTipText = symbol.Id + " · " + LibraryCatalog.ModelStatus(symbol) +
                (symbol.Description == null ? "" : " · " + symbol.Description);
        }

        private void UpdateLibraryDetail()
        {
            if (libraryDetail == null) return;
            var selected = explorer.SelectedNode == null ? null : explorer.SelectedNode.Tag;
            var symbol = selected as KiCadLibrarySymbol;
            var type = selected as string;
            var show = symbol != null || SchematicEditor.IsInstrumentItem(type) ||
                (type != null && (Array.IndexOf(Circuit.Kinds, type) >= 0 || type == SchematicEditor.GroundItem));
            var panel = (TableLayoutPanel)libraryDetail.Parent;
            panel.RowStyles[4].Height = show ? 158 : 0;
            libraryDetail.Visible = show;
            if (symbol != null)
            {
                libraryDetail.Show(symbol, libraryState.IsFavorite(symbol.Id));
                return;
            }
            var kind = explorer.SelectedNode == null ? null : explorer.SelectedNode.Tag as string;
            if (SchematicEditor.IsInstrumentItem(kind))
            {
                var instrumentKind = SchematicEditor.InstrumentKind(kind);
                libraryDetail.ShowInfo(SchematicInstrument.Label(instrumentKind),
                    "虚拟仪器 · " + SchematicInstrument.Model(instrumentKind),
                    "拖入画布或双击后点击落位；连接端子后双击仪器打开独立面板。", true,
                    () => BeginSchematicPlacement(kind));
                return;
            }
            if (kind != null && (Array.IndexOf(Circuit.Kinds, kind) >= 0 || kind == SchematicEditor.GroundItem))
            {
                var label = kind == SchematicEditor.GroundItem ? "GND 接地" : Circuit.Label(kind);
                libraryDetail.ShowInfo(label, "内置仿真元件 · " + PartChoice.BuiltInCategory(kind), "由 ElectroForge 直接求解，无需外部符号。", true,
                    () => BeginSchematicPlacement(kind));
                return;
            }
            libraryDetail.Show(null);
        }

        private void ToggleFavorite(KiCadLibrarySymbol symbol)
        {
            if (symbol == null) return;
            try
            {
                var favorite = libraryState.ToggleFavorite(symbol.Id);
                libraryState.Save();
                RefreshLibraryTree();
                libraryDetail.Show(symbol, favorite);
                ShowMessage(favorite ? "已收藏 " + symbol.Id : "已取消收藏 " + symbol.Id);
            }
            catch (Exception error) { ShowMessage("收藏保存失败 · " + error.Message, true); }
        }

        private void PlaceFromDetail(KiCadLibrarySymbol symbol)
        {
            if (symbol == null) return;
            if (symbol.Drawing == null) { ShowLibraryBrowser(new[] { symbol }); return; }
            NoteLibraryUse(symbol);
            BeginSchematicPlacement(symbol.Kind, symbol);
            ShowMessage("点击画布放置 " + symbol.Id);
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
                var imported = new List<KiCadLibrarySymbol>();
                foreach (var file in open.FileNames)
                {
                    try
                    {
                        var entries = KiCadLibrary.Read(file).ToArray();
                        imported.AddRange(entries);
                        var added = RegisterLibrary(entries, file, true);
                        var duplicates = entries.Length - added;
                        ShowMessage("导入 " + Path.GetFileName(file) + " · 新增 " + added + " · 重复 " + duplicates +
                            " · 无模型 " + entries.Count(item => item.Drawing == null));
                    }
                    catch (Exception error) { ShowMessage("导入失败 · " + Path.GetFileName(file) + " · " + error.Message, true); }
                }
                if (imported.Count > 0) ShowLibraryBrowser(imported, position);
            }
        }

        private void ShowImportRecords()
        {
            using (var dialog = Window("符号库导入记录", 720, 420))
            {
                dialog.Padding = new Padding(14);
                var list = new ListBox { Dock = DockStyle.Fill, Font = Theme.Small, IntegralHeight = false };
                foreach (var record in libraryState.Imports ?? new List<LibraryImportRecord>()) list.Items.Add(record.Summary);
                if (list.Items.Count == 0) list.Items.Add("尚无导入记录。通过“导入 .kicad_sym…”添加符号库。");
                var footer = new Label { Dock = DockStyle.Bottom, Height = 52, ForeColor = Theme.Muted, Font = Theme.Small,
                    Text = "记录保存在用户配置中（" + LibraryState.DefaultPath + "），不写入工程文件。" +
                        (libraryState.LoadError == null ? "" : Environment.NewLine + libraryState.LoadError) };
                var close = Button("关闭", delegate { dialog.DialogResult = DialogResult.OK; }, true);
                close.Dock = DockStyle.Bottom;
                dialog.Controls.Add(list);
                dialog.Controls.Add(footer);
                dialog.Controls.Add(close);
                dialog.AcceptButton = close;
                dialog.ShowDialog(this);
            }
        }

        private void ShowLibraryBrowser(IEnumerable<KiCadLibrarySymbol> symbols, PointF? position = null,
            string initialQuery = "", bool includeBuiltIns = false)
        {
            var entries = symbols.GroupBy(symbol => symbol.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First()).ToArray();
            using (var dialog = Window(includeBuiltIns ? "放置元件" : "KiCad 符号库", 900, 600))
            {
                dialog.MinimumSize = new Size(720, 480);
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 5, ColumnCount = 1, Padding = new Padding(12) };
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
                dialog.Controls.Add(layout);
                var search = new UiTextBox { Dock = DockStyle.Top, AccessibleName = "搜索元件",
                    CueText = "型号、别名、关键词或库名；例如 1N4148、电阻、zener", Text = initialQuery };
                layout.Controls.Add(search, 0, 0);
                var categories = entries.Select(symbol => LibraryCatalog.CategoryOf(symbol.Id, symbol.Kind)).Distinct()
                    .OrderBy(name => name, StringComparer.Ordinal).ToArray();
                var libraries = entries.Select(symbol => symbol.Id.Split(':')[0]).Distinct()
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
                var category = Picker(new[] { "全部类别" }.Concat(categories).ToArray());
                var library = Picker(new[] { "全部库" }.Concat(libraries).ToArray());
                var placeable = new UiCheck { Text = "只看可放置", AutoSize = true, Margin = new Padding(6, 3, 6, 0) };
                category.Width = 132;
                library.Width = 132;
                layout.Controls.Add(ScopePanel.Row(category, library, placeable, BarLabel("共 " + entries.Length + " 个符号")), 0, 1);

                var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 4, 0, 4) };
                split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
                split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
                var list = new ListBox { Dock = DockStyle.Fill, AccessibleName = "符号列表", IntegralHeight = false };
                var detail = new LibraryDetail { Dock = DockStyle.Fill, Margin = new Padding(8, 0, 0, 0) };
                split.Controls.Add(list, 0, 0);
                split.Controls.Add(detail, 1, 0);
                layout.Controls.Add(split, 0, 2);

                var explanation = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = Theme.Muted, Font = Theme.Small };
                layout.Controls.Add(explanation, 0, 3);
                var selected = new PartChoice[0];
                KiCadLibrarySymbol custom = null;
                var add = Button("放置到原理图", delegate { dialog.DialogResult = DialogResult.OK; }, true);
                var close = Button("关闭", delegate { dialog.DialogResult = DialogResult.Cancel; });
                layout.Controls.Add(ScopePanel.Row(add, close), 0, 4);
                dialog.AcceptButton = add;

                Action describe = delegate
                {
                    var choice = list.SelectedIndex < 0 ? null : selected[list.SelectedIndex];
                    add.Enabled = choice != null && choice.CanPlace;
                    if (choice == null) { detail.Show(null); explanation.Text = "未找到匹配元件。"; return; }
                    if (choice.Symbol != null)
                    {
                        detail.Show(choice.Symbol, libraryState.IsFavorite(choice.Symbol.Id));
                        explanation.Text = choice.Symbol.Id + " · " + choice.Category + " · " + LibraryCatalog.ModelStatus(choice.Symbol) +
                            (choice.Symbol.Description == null ? "" : " · " + choice.Symbol.Description);
                    }
                    else
                    {
                        detail.ShowInfo(choice.Name, "内置仿真元件 · " + choice.Category, "无需外部符号，直接由 ElectroForge 求解。", true,
                            () => { dialog.DialogResult = DialogResult.OK; });
                        explanation.Text = choice.Name + " · 内置仿真模型，不依赖 KiCad 符号。";
                    }
                };
                Action refresh = delegate
                {
                    var query = search.Text.Trim();
                    var categoryFilter = category.SelectedIndex <= 0 ? null : Convert.ToString(category.SelectedItem);
                    var libraryFilter = library.SelectedIndex <= 0 ? null : Convert.ToString(library.SelectedItem);
                    selected = SearchParts(entries, query, includeBuiltIns)
                        .Where(choice => (categoryFilter == null || choice.Category == categoryFilter) &&
                            (libraryFilter == null || choice.Library == libraryFilter) &&
                            (!placeable.Checked || choice.CanPlace)).ToArray();
                    var previous = list.SelectedIndex;
                    list.BeginUpdate();
                    list.Items.Clear();
                    list.Items.AddRange(selected);
                    list.EndUpdate();
                    if (selected.Length > 0) list.SelectedIndex = Math.Max(0, Math.Min(previous, selected.Length - 1));
                    describe();
                };
                Action<KiCadLibrarySymbol> map = symbol =>
                {
                    var kinds = KiCadLibrary.MappableKinds;
                    var modelIndex = Choose("把 " + symbol.Id + " 映射为双端仿真模型", kinds.Select(Circuit.Label).ToArray());
                    if (modelIndex < 0) return;
                    try
                    {
                        var mapped = symbol.WithModel(kinds[modelIndex]);
                        librarySymbols[mapped.Id] = mapped;
                        for (var index = 0; index < entries.Length; index++)
                            if (string.Equals(entries[index].Id, mapped.Id, StringComparison.OrdinalIgnoreCase)) entries[index] = mapped;
                        custom = mapped;
                        RefreshLibraryTree();
                        refresh();
                        ShowMessage("已映射 " + mapped.Id + " · 现在可以放置");
                    }
                    catch (Exception error) { MessageBox.Show(dialog, error.Message, "无法映射"); }
                };
                detail.PlaceRequested += symbol => { custom = symbol; if (symbol.Drawing != null) dialog.DialogResult = DialogResult.OK; };
                detail.MapRequested += map;
                detail.FavoriteRequested += ToggleFavorite;
                detail.Opened += delegate
                {
                    var choice = list.SelectedIndex < 0 ? null : selected[list.SelectedIndex];
                    if (choice != null && choice.Symbol != null && choice.CanPlace) dialog.DialogResult = DialogResult.OK;
                };
                list.SelectedIndexChanged += delegate
                {
                    if (custom != null && (list.SelectedIndex < 0 || selected[list.SelectedIndex].Symbol == null ||
                        !string.Equals(selected[list.SelectedIndex].Symbol.Id, custom.Id, StringComparison.OrdinalIgnoreCase)))
                        custom = null;
                    describe();
                };
                list.DoubleClick += delegate { if (add.Enabled) dialog.DialogResult = DialogResult.OK; };
                search.TextChanged += delegate { refresh(); };
                category.SelectedIndexChanged += delegate { refresh(); };
                library.SelectedIndexChanged += delegate { refresh(); };
                placeable.CheckedChanged += delegate { refresh(); };
                search.KeyDown += (sender, args) =>
                {
                    if (args.KeyCode != Keys.Down || list.Items.Count == 0) return;
                    list.Focus();
                    args.SuppressKeyPress = true;
                };
                dialog.ActiveControl = search;
                search.SelectAll();
                refresh();
                var answer = dialog.ShowDialog(this);
                if (answer != DialogResult.OK) return;
                var placed = custom != null && (list.SelectedIndex < 0 || selected[list.SelectedIndex].Symbol == null ||
                    selected[list.SelectedIndex].Symbol.Id == custom.Id) ? new PartChoice(custom.Kind, custom) :
                    list.SelectedIndex < 0 ? null : selected[list.SelectedIndex];
                if (placed == null) return;
                if (!placed.CanPlace)
                {
                    ShowMessage("该符号没有可用的仿真映射，请先映射模型。", true);
                    return;
                }
                if (placed.Symbol != null) NoteLibraryUse(placed.Symbol);
                PlacePartChoice(placed, position);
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
