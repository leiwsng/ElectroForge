using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        private readonly UiTextBox librarySearch = new UiTextBox { Dock = DockStyle.Top, Margin = new Padding(9, 7, 9, 0),
            AccessibleName = "搜索本工程与元件库", CueText = "本工程位号/数值（如 R1、1k）或元件库型号" };
        private readonly Timer searchDebounce = new Timer { Interval = 120 };
        private readonly TreeNode searchResults = new TreeNode();
        private TreeNode[] libraryRoots;

        private sealed class PartChoice
        {
            internal readonly string Kind, Name, Model, Library, Category;
            internal readonly KiCadLibrarySymbol Symbol;
            internal bool CanPlace { get { return Symbol == null || Symbol.Drawing != null; } }
            internal bool HasModel { get { return Symbol == null || Symbol.Kind != null; } }
            internal object Tag { get { return Symbol == null ? (object)Kind : Symbol; } }
            internal string TreeLabel
            {
                get
                {
                    if (Symbol == null || Starts(Name, Model)) return Name;
                    return Name + " · " + Model;
                }
            }

            internal PartChoice(string kind, KiCadLibrarySymbol symbol = null)
            {
                Kind = kind;
                Symbol = symbol;
                Name = kind == null ? "" : kind == SchematicEditor.GroundItem ? "GND 接地" : Circuit.Label(kind);
                Library = symbol == null ? "内置" : symbol.Id.Split(':')[0];
                Model = symbol == null ? Name : symbol.Id.Substring(Library.Length + 1);
                Category = symbol == null ? BuiltInCategory(kind) : LibraryCatalog.CategoryOf(symbol.Id, symbol.Kind);
            }

            public override string ToString()
            {
                if (Symbol == null) return Name + "  ·  内置仿真";
                var status = Symbol.Drawing == null ? (Symbol.Kind == null ? "无模型" : "需映射") : "可仿真";
                return TreeLabel + "  ·  " + Library + "  ·  " + status;
            }

            internal int MatchRank(string query)
            {
                if (query == "") return 0;
                if (Symbol != null) return LibraryCatalog.Rank(Symbol, query);
                if (Equal(Model, query) || Equal(Name, query)) return 0;
                if (Starts(Model, query) || Starts(Name, query)) return 1;
                var terms = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                var fields = new[] { Name, Model, Library, Category, Kind ?? "", LibraryCatalog.Aliases(Kind) };
                if (terms.All(term => fields.Any(field => field.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)))
                    return 2;
                return -1;
            }

            internal static string BuiltInCategory(string kind)
            {
                switch (kind)
                {
                    case Circuit.Voltage:
                    case Circuit.Pulse:
                    case Circuit.Sine:
                    case Circuit.CurrentSource:
                    case Circuit.Battery:
                    case SchematicEditor.GroundItem: return "电源与接地";
                    case Circuit.Resistor:
                    case Circuit.Capacitor:
                    case Circuit.PolarizedCapacitor:
                    case Circuit.Inductor: return "无源元件";
                    case Circuit.NtcThermistor:
                    case Circuit.PlatinumRtd: return "温度传感器";
                    case Circuit.ManualSwitch:
                    case Circuit.PhotoSwitch:
                    case Circuit.ThermalSwitch: return "环境与负载";
                    case Circuit.Led:
                    case Circuit.SwitchingDiode:
                    case Circuit.RectifierDiode:
                    case Circuit.SchottkyDiode:
                    case Circuit.ZenerDiode: return "二极管";
                    case Circuit.DcMotor:
                    case Circuit.Conveyor:
                    case Circuit.Hoist: return "机电元件";
                    default: return "数字逻辑";
                }
            }

            private static bool Equal(string left, string right) { return string.Equals(left, right, StringComparison.OrdinalIgnoreCase); }
            private static bool Starts(string value, string query) { return value.StartsWith(query, StringComparison.OrdinalIgnoreCase); }
        }

        private IEnumerable<PartChoice> SearchParts(IEnumerable<KiCadLibrarySymbol> symbols, string query, bool includeBuiltIns)
        {
            var choices = symbols.GroupBy(symbol => symbol.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => new PartChoice(group.First().Kind, group.First()));
            if (includeBuiltIns)
                choices = choices.Concat(Circuit.Kinds.Concat(new[] { SchematicEditor.GroundItem })
                    .Select(kind => new PartChoice(kind)));
            query = query.Trim();
            return choices.Select(choice => new { Choice = choice, Rank = choice.MatchRank(query) })
                .Where(result => result.Rank >= 0)
                .OrderBy(result => !result.Choice.CanPlace).ThenBy(result => result.Rank)
                .ThenBy(result => !result.Choice.HasModel)
                .ThenBy(result => result.Choice.Symbol != null)
                .ThenBy(result => result.Choice.Model, StringComparer.OrdinalIgnoreCase).Select(result => result.Choice);
        }

        private void SchedulePartSearch()
        {
            if (string.IsNullOrWhiteSpace(librarySearch.Text))
            {
                searchDebounce.Stop();
                RefreshPartSearch();
                return;
            }
            searchDebounce.Stop();
            searchDebounce.Start();
        }

        private void RefreshPartSearch()
        {
            if (libraryRoots == null) return;
            var query = librarySearch.Text.Trim();
            var searching = query.Length != 0;
            var filtered = searchResults.TreeView == explorer;
            if (!searching && !filtered) return;
            explorer.BeginUpdate();
            try
            {
                if (!searching)
                {
                    explorer.Nodes.Remove(searchResults);
                    explorer.Nodes.AddRange(libraryRoots);
                    RefreshExplorer();
                    return;
                }
                if (!filtered)
                {
                    explorer.Nodes.Clear();
                    explorer.Nodes.Add(searchResults);
                }
                var projectMatches = SearchCurrentProjectParts(query).ToArray();
                var choices = SearchParts(librarySymbols.Values, query, true).ToArray();
                searchResults.Nodes.Clear();
                var total = projectMatches.Length + choices.Length;
                searchResults.Text = total == 0 ? "未找到匹配对象" : "搜索结果 (" + total + ")";
                if (projectMatches.Length > 0)
                {
                    var projGroup = searchResults.Nodes.Add("当前工程 (" + projectMatches.Length + ")");
                    foreach (var part in projectMatches)
                    {
                        var valText = Circuit.FormatValue(part.Value, part.Kind);
                        var node = projGroup.Nodes.Add(part.Designator + " · " + Circuit.Label(part.Kind) + " · " + valText);
                        node.Tag = part;
                        node.ToolTipText = "双击定位当前工程中的 " + part.Designator + "（" + valText + "）";
                    }
                }
                foreach (var group in choices.GroupBy(choice => choice.Category))
                {
                    var category = searchResults.Nodes.Add("元件库 · " + group.Key + " (" + group.Count() + ")");
                    foreach (var choice in group) AddSearchNode(category, choice);
                }
                searchResults.Nodes.Add("在完整符号库中查找…").Tag = "search-all-symbols";
                searchResults.Expand();
                if (searchResults.Nodes.Count > 0)
                {
                    searchResults.Nodes[0].Expand();
                    explorer.SelectedNode = searchResults.Nodes[0].FirstNode ?? searchResults.Nodes[0];
                }
            }
            finally { explorer.EndUpdate(); }
        }

        /// <summary>
        /// UX-13: Searches parts in the active project by designator, engineering value (e.g. 1k / 1000 / 2.2k), or type label.
        /// </summary>
        private IEnumerable<Part> SearchCurrentProjectParts(string query)
        {
            if (project == null || project.Parts == null || string.IsNullOrWhiteSpace(query))
                return Enumerable.Empty<Part>();
            var q = query.Trim();
            double parsedVal;
            var hasNumericQuery = Circuit.TryParseEngineeringValue(q, out parsedVal);
            return project.Parts
                .Select(p =>
                {
                    int rank = -1;
                    var des = p.Designator ?? "";
                    var lbl = Circuit.Label(p.Kind) ?? "";
                    var fmt = Circuit.FormatValue(p.Value, p.Kind) ?? "";
                    var raw = p.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                    if (string.Equals(des, q, StringComparison.OrdinalIgnoreCase)) rank = 0;
                    else if (des.StartsWith(q, StringComparison.OrdinalIgnoreCase)) rank = 1;
                    else if (hasNumericQuery && Math.Abs(p.Value - parsedVal) <= Math.Max(1e-12, Math.Abs(parsedVal) * 1e-4)) rank = 1;
                    else if (fmt.Replace(" ", "").IndexOf(q.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) >= 0 ||
                             raw.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) rank = 2;
                    else if (des.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                             lbl.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) rank = 3;
                    return new { Part = p, Rank = rank };
                })
                .Where(x => x.Rank >= 0)
                .OrderBy(x => x.Rank)
                .ThenBy(x => x.Part.Designator, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Part);
        }

        private static void AddSearchNode(TreeNode parent, PartChoice choice)
        {
            var node = parent.Nodes.Add(choice.TreeLabel);
            node.Tag = choice.Tag;
            node.ToolTipText = choice.Symbol == null ? choice.ToString() :
                choice.Symbol.Id + " · " + choice.Category + " · " + LibraryCatalog.ModelStatus(choice.Symbol);
        }

        private void PlacePartChoice(PartChoice choice, PointF? position)
        {
            if (!choice.CanPlace)
            {
                ShowMessage(choice.Symbol != null && choice.Symbol.Kind != null
                    ? "该符号已映射模型，但绘制数据不可用。"
                    : "该符号没有可用的仿真模型，请先在符号库中手动映射。", true);
                return;
            }
            NoteLibraryUse(choice.Symbol);
            if (position.HasValue) AddSchematicItem(choice.Kind, position.Value, choice.Symbol);
            else BeginSchematicPlacement(choice.Kind, choice.Symbol);
        }

        private void NoteLibraryUse(KiCadLibrarySymbol symbol)
        {
            if (symbol == null) return;
            try
            {
                libraryState.Touch(symbol.Id);
                libraryState.Save();
                RefreshLibraryTree();
            }
            catch (Exception error) { ShowMessage("记录最近使用失败 · " + error.Message, true); }
        }

        private void FocusPartSearch()
        {
            librarySearch.Focus();
            librarySearch.SelectAll();
        }
    }
}
