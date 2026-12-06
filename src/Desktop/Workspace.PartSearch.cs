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
            AccessibleName = "搜索元件", CueText = "搜索元件名称或型号" };
        private readonly TreeNode searchResults = new TreeNode();
        private TreeNode[] libraryRoots;

        private sealed class PartChoice
        {
            internal readonly string Kind, Name, Model, Library;
            internal readonly KiCadLibrarySymbol Symbol;
            internal bool CanPlace { get { return Symbol == null || Symbol.Drawing != null; } }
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
                Library = symbol == null ? "" : symbol.Id.Split(':')[0];
                Model = symbol == null ? Name : symbol.Id.Substring(Library.Length + 1);
            }

            public override string ToString()
            {
                if (Symbol == null) return Name + "  ·  内置仿真";
                if (!CanPlace) return Symbol.Id + "  ·  需映射模型";
                return TreeLabel + "  ·  " + Library;
            }

            internal int MatchRank(string query)
            {
                if (query == "") return 0;
                if (Equal(Model, query) || Equal(Name, query) || (Symbol != null && Equal(Symbol.Id, query))) return 0;
                if (Starts(Model, query) || Starts(Name, query)) return 1;
                var terms = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                var fields = new[] { Name, Model, Library, Kind ?? "", Aliases(Kind) };
                if (terms.All(term => fields.Any(field => field.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)))
                    return 2;
                return -1;
            }

            private static bool Equal(string left, string right) { return string.Equals(left, right, StringComparison.OrdinalIgnoreCase); }
            private static bool Starts(string value, string query) { return value.StartsWith(query, StringComparison.OrdinalIgnoreCase); }

            private static string Aliases(string kind)
            {
                switch (kind)
                {
                    case SchematicEditor.GroundItem: return "地 参考地 ground earth";
                    case Circuit.Resistor: return "电阻器 resistor resistance";
                    case Circuit.Capacitor: return "电容器 capacitor capacitance";
                    case Circuit.PolarizedCapacitor: return "电解 电解电容 极性电容 electrolytic polarized capacitor";
                    case Circuit.NtcThermistor: return "热敏 温度传感器 负温度系数 NTC thermistor 10k B3950";
                    case Circuit.PlatinumRtd: return "热敏 温度传感器 正温度系数 铂电阻 RTD platinum Pt100 Pt1000";
                    case Circuit.Inductor: return "电感器 线圈 inductor coil";
                    case Circuit.Voltage: return "电源 直流源 DC voltage source";
                    case Circuit.Sine: return "电源 交流电源 正弦波 AC sine voltage source";
                    case Circuit.Pulse: return "电源 脉冲源 脉冲电压源 pulse voltage source";
                    case Circuit.CurrentSource: return "电源 恒流源 DC current source";
                    case Circuit.Battery: return "电源 battery cell";
                    case Circuit.Led: return "LED 发光管 light emitting diode";
                    case Circuit.ZenerDiode: return "稳压管 zener BZX55C5V1";
                    case Circuit.DcMotor: return "马达 电动机 motor";
                    case Circuit.LogicInverter: return "非门 反相器 NOT gate inverter";
                    case Circuit.ManualSwitch: return "开关 SPST switch";
                    case Circuit.PhotoSwitch: return "光敏 光照 光电开关 photo switch";
                    case Circuit.ThermalSwitch: return "温敏 温度开关 thermal switch";
                    default: return "";
                }
            }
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
                .ThenBy(result => result.Choice.Symbol != null)
                .ThenBy(result => result.Choice.Model, StringComparer.OrdinalIgnoreCase).Select(result => result.Choice);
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
                var choices = SearchParts(librarySymbols.Values.Where(symbol => symbol.Drawing != null), query, true).ToArray();
                searchResults.Nodes.Clear();
                searchResults.Text = choices.Length == 0 ? "未找到可放置元件" : "搜索结果 (" + choices.Length + ")";
                foreach (var choice in choices) AddSearchNode(searchResults, choice);
                searchResults.Nodes.Add("在完整符号库中查找…").Tag = "search-all-symbols";
                searchResults.Expand();
                explorer.SelectedNode = searchResults.FirstNode;
            }
            finally { explorer.EndUpdate(); }
        }

        private static void AddSearchNode(TreeNode parent, PartChoice choice)
        {
            var node = parent.Nodes.Add(choice.TreeLabel);
            node.Tag = choice.Tag;
            node.ToolTipText = choice.Symbol == null ? choice.ToString() : choice.Name + " · " + choice.Symbol.Id;
        }

        private void PlacePartChoice(PartChoice choice, PointF? position)
        {
            if (position.HasValue) AddSchematicItem(choice.Kind, position.Value, choice.Symbol);
            else BeginSchematicPlacement(choice.Kind, choice.Symbol);
        }

        private void FocusPartSearch()
        {
            librarySearch.Focus();
            librarySearch.SelectAll();
        }
    }
}
