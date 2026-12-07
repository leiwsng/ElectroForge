using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class KiCadLibrarySymbol
    {
        [DataMember(Name = "id")] public string Id { get; internal set; }
        [DataMember(Name = "description", EmitDefaultValue = false)] public string Description { get; internal set; }
        [DataMember(Name = "datasheet", EmitDefaultValue = false)] public string Datasheet { get; internal set; }
        [DataMember(Name = "kind", EmitDefaultValue = false)] public string Kind { get; internal set; }
        [DataMember(Name = "drawing", EmitDefaultValue = false)] public ImportedSymbol Drawing { get; internal set; }
        /// <summary>General preview of the original KiCad drawing, normalised to 96×96.
        /// Available for symbols that have no two-terminal simulation mapping.</summary>
        [IgnoreDataMember] public ImportedSymbol Preview { get; internal set; }
        [IgnoreDataMember] public string SourceFile { get; internal set; }
        internal List<SymbolNode> Geometry { get; set; }

        public bool HasSimulationModel { get { return Kind != null && Drawing != null; } }
        public int PinCount { get { return Preview == null || Preview.PinNumbers == null ? 0 : Preview.PinNumbers.Length; } }
        public string PinSummary
        {
            get
            {
                if (Preview == null || Preview.PinNumbers == null || Preview.PinNumbers.Length == 0) return "无引脚信息";
                return Preview.PinNumbers.Length + " 端 · " + string.Join(" ", Preview.PinNumbers.Take(8)) +
                    (Preview.PinNumbers.Length > 8 ? " …" : "");
            }
        }

        public KiCadLibrarySymbol WithModel(string kind)
        {
            if (Id.Length > 240 || !KiCadLibrary.MappableKinds.Contains(kind) || Geometry == null)
                throw new InvalidDataException("该条目无法映射到双端模型。");
            var drawing = ImportedSymbol.Read(Geometry, kind);
            if (drawing == null) throw new InvalidDataException("符号需要两个直线引脚；二极管引脚须标明 A 与 K。");
            return new KiCadLibrarySymbol { Id = Id, Kind = kind, Drawing = drawing, Geometry = Geometry,
                Description = Description, Datasheet = Datasheet };
        }

        public Part Place(Project project)
        {
            if (Kind == null || Drawing == null) throw new InvalidDataException("此条目缺少可用的原始符号或求解模型。");
            var part = project.AddUnconnected(Kind, Circuit.DefaultValue(Kind));
            ApplyDrawing(part);
            return part;
        }

        public void ApplyDrawing(Part part)
        {
            if (Drawing == null || Kind == null || part.Kind != Kind)
                throw new InvalidDataException("库符号图元与当前元件类型不匹配。");
            part.LibrarySymbol = Id;
            part.ImportedSymbol = Drawing;
        }
    }

    public static class KiCadLibrary
    {
        private static readonly Dictionary<string, string> PreferredIds = new Dictionary<string, string>
        {
            { Circuit.Voltage, "Simulation_SPICE:VDC" },
            { Circuit.CurrentSource, "Simulation_SPICE:IDC" },
            { Circuit.Pulse, "Simulation_SPICE:VPULSE" },
            { Circuit.Sine, "Simulation_SPICE:VSIN" },
            { Circuit.Resistor, "Device:R" },
            { Circuit.Capacitor, "Device:C" },
            { Circuit.PolarizedCapacitor, "Device:C_Polarized" },
            { Circuit.NtcThermistor, "Device:Thermistor_NTC" },
            { Circuit.Inductor, "Device:L" },
            { Circuit.Led, "Device:LED" },
            { Circuit.Battery, "Device:Battery" },
            { Circuit.SwitchingDiode, "Diode:1N4148" },
            { Circuit.RectifierDiode, "Diode:1N4007" },
            { Circuit.SchottkyDiode, "Diode:1N5819" },
            { Circuit.ZenerDiode, "Device:D_Zener" },
            { Circuit.ManualSwitch, "Switch:SW_SPST" }
        };
        private static readonly Dictionary<string, string> PreferredKinds = PreferredIds.ToDictionary(pair => pair.Value, pair => pair.Key);

        public static string PreferredSymbolId(string kind)
        {
            string id;
            return kind != null && PreferredIds.TryGetValue(kind, out id) ? id : null;
        }

        public static readonly System.Collections.ObjectModel.ReadOnlyCollection<string> MappableKinds = Array.AsReadOnly(new[] {
            Circuit.Resistor, Circuit.Capacitor, Circuit.PolarizedCapacitor, Circuit.NtcThermistor, Circuit.PlatinumRtd,
            Circuit.Inductor, Circuit.Led, Circuit.SwitchingDiode,
            Circuit.RectifierDiode, Circuit.SchottkyDiode, Circuit.ZenerDiode, Circuit.ManualSwitch
        });

        public static List<KiCadLibrarySymbol> Read(string file)
        {
            var result = new List<KiCadLibrarySymbol>();
            var path = new FileInfo(file);
            if (!path.Exists || path.Length > 32 * 1024 * 1024)
                throw new InvalidDataException("KiCad 符号库不存在或超过 32 MiB。");
            var library = path.Directory != null && path.Directory.Extension.Equals(".kicad_symdir", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileNameWithoutExtension(path.Directory.Name) : Path.GetFileNameWithoutExtension(path.Name);
            var sourceFile = path.FullName;
            var source = new Tokens(File.ReadAllText(file));
            var bodies = new Dictionary<string, List<SymbolNode>>(StringComparer.Ordinal);
            if (source.Next() != "(" || source.Next() != "kicad_symbol_lib")
                throw new InvalidDataException("文件缺少 KiCad 符号库标头。");
            for (var token = source.Next(); token != ")"; token = source.Next())
            {
                if (token != "(") throw new InvalidDataException("无效的 KiCad 符号库结构。");
                if (source.Next() != "symbol") { source.SkipList(); continue; }
                var name = source.Next();
                if (name == null || name == "(" || name == ")" || name.Any(char.IsControl))
                    throw new InvalidDataException("无效的 KiCad 符号名称。");
                var id = library + ":" + name;
                var symbol = new KiCadLibrarySymbol { Id = id, Kind = id.Length <= 240 ? Map(library, name) : null, SourceFile = sourceFile };
                var body = new List<SymbolNode>();
                for (var field = source.Next(); field != ")"; field = source.Next())
                {
                    if (field != "(") throw new InvalidDataException("无效的 KiCad 符号字段。");
                    var tag = source.Next();
                    if (tag == "symbol" || tag == "extends")
                    {
                        body.Add(source.ReadNode(tag, 0));
                        continue;
                    }
                    if (tag == "property")
                    {
                        var key = source.Next();
                        var value = source.Next();
                        if (value == null || value == "(" || value == ")") throw new InvalidDataException("KiCad 属性缺少文本。");
                        if (key == "Description" || key == "ki_description") symbol.Description = value;
                        if (key == "Datasheet" && value != "~") symbol.Datasheet = value;
                    }
                    source.SkipList();
                }
                if (!bodies.ContainsKey(name)) bodies.Add(name, body);
                result.Add(symbol);
            }
            if (source.Next() != null) throw new InvalidDataException("KiCad 符号库结尾含有额外内容。");
            foreach (var entry in result)
            {
                var name = entry.Id.Substring(library.Length + 1);
                List<SymbolNode> body;
                var visited = new HashSet<string>();
                while (visited.Add(name) && bodies.TryGetValue(name, out body))
                {
                    var parent = body.FirstOrDefault(node => node.Tag == "extends");
                    if (parent == null)
                    {
                        entry.Geometry = body;
                        entry.Preview = ImportedSymbol.Preview(body);
                        if (entry.Kind != null) entry.Drawing = ImportedSymbol.Read(body, entry.Kind);
                        break;
                    }
                    name = parent.Value(0);
                }
            }
            return result;
        }

        private static string Map(string library, string name)
        {
            string kind;
            if (PreferredKinds.TryGetValue(library + ":" + name, out kind)) return kind;
            if (library == "Device")
                switch (name)
                {
                    case "R_Small": return Circuit.Resistor;
                    case "C_Small": return Circuit.Capacitor;
                    case "C_Polarized_Small":
                    case "C_Polarized_US":
                    case "C_Polarized_Small_US": return Circuit.PolarizedCapacitor;
                    case "L_Small": return Circuit.Inductor;
                    case "Battery_Cell": return Circuit.Battery;
                }
            if (library == "Diode" && name == "BZX55C5V1") return Circuit.ZenerDiode;
            return null;
        }

        private sealed class Tokens
        {
            private readonly string text;
            private int index;
            private bool quoted;
            internal Tokens(string text) { this.text = text; }

            internal string Next()
            {
                quoted = false;
                while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
                if (index == text.Length) return null;
                var first = text[index++];
                if (first == '(' || first == ')') return first.ToString();
                if (first != '"')
                {
                    var start = index - 1;
                    while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] != '(' && text[index] != ')') index++;
                    return text.Substring(start, index - start);
                }
                quoted = true;
                var value = new StringBuilder();
                while (index < text.Length)
                {
                    var next = text[index++];
                    if (next == '"') return value.ToString();
                    if (next == '\\' && index < text.Length)
                    {
                        next = text[index++];
                        if (next == 'n') next = '\n';
                        else if (next == 'r') next = '\r';
                        else if (next == 't') next = '\t';
                    }
                    value.Append(next);
                }
                throw new InvalidDataException("KiCad 文本未闭合。");
            }

            internal void SkipList()
            {
                var depth = 1;
                while (depth > 0)
                {
                    var token = Next();
                    if (token == null) throw new InvalidDataException("KiCad 符号库缺少右括号。");
                    if (!quoted && token == "(") depth++;
                    if (!quoted && token == ")") depth--;
                }
            }

            internal SymbolNode ReadNode(string tag, int depth)
            {
                if (depth > 32) throw new InvalidDataException("KiCad 符号嵌套过深。");
                var node = new SymbolNode { Tag = tag };
                for (var token = Next(); quoted || token != ")"; token = Next())
                {
                    if (token == null) throw new InvalidDataException("KiCad 图元未闭合。");
                    if (!quoted && token == "(") node.Children.Add(ReadNode(Next(), depth + 1));
                    else node.Values.Add(token);
                }
                return node;
            }
        }
    }
}
