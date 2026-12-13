using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class BlockBomItem
    {
        [DataMember(Name = "type")] public string Type { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "category")] public string Category { get; set; }
        [DataMember(Name = "quantity")] public int Quantity { get; set; }
        [DataMember(Name = "unitMassKg")] public double UnitMassKg { get; set; }
        [DataMember(Name = "totalMassKg")] public double TotalMassKg { get; set; }
    }

    [DataContract]
    public sealed class BlockElectricalReport
    {
        [DataMember(Name = "solved")] public bool Solved { get; set; }
        [DataMember(Name = "partCount")] public int PartCount { get; set; }
        [DataMember(Name = "netCount")] public int NetCount { get; set; }
        [DataMember(Name = "suppliedWatts")] public double SuppliedWatts { get; set; }
        [DataMember(Name = "absorbedWatts")] public double AbsorbedWatts { get; set; }
        [DataMember(Name = "blockCurrents")] public Dictionary<string, double> BlockCurrentsAmps { get; set; }
        [DataMember(Name = "wireCurrents")] public Dictionary<string, double> WireCurrentsAmps { get; set; }
        [DataMember(Name = "error")] public string Error { get; set; }
        [DataMember(Name = "bom")] public List<BlockBomItem> Bom { get; set; }
    }

    /// <summary>
    /// Milestone 3.6: Synchronizes a Forge3D BlockAssembly (3D blocks + 3D wires) into an
    /// ElectroForge 2D schematic Project, solves real ngspice DC currents for wire coloring,
    /// and generates structured BOM tables.
    /// </summary>
    public static class BlockCircuitSync
    {
        public static List<BlockBomItem> BuildBom(BlockAssembly assembly)
        {
            if (assembly == null || assembly.Instances == null) return new List<BlockBomItem>();
            return assembly.Instances
                .GroupBy(b => b.Type, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var def = BlockCatalog.Get(g.Key);
                    var count = g.Count();
                    return new BlockBomItem
                    {
                        Type = def.Type,
                        Name = def.Name,
                        Category = def.Category,
                        Quantity = count,
                        UnitMassKg = def.MassKg,
                        TotalMassKg = def.MassKg * count
                    };
                })
                .OrderBy(i => i.Category)
                .ThenBy(i => i.Name)
                .ToList();
        }

        public static string BuildBomMarkdown(BlockAssembly assembly, string projectName)
        {
            var bom = BuildBom(assembly);
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("# Forge3D 物料清单 (BOM) — " + (projectName ?? "未命名工程"));
            sb.AppendLine();
            sb.AppendLine("| 分类 | 型号标识 | 零件名称 | 数量 | 单件质量 (kg) | 小计质量 (kg) |");
            sb.AppendLine("| --- | --- | --- | ---: | ---: | ---: |");
            double total = 0;
            int totalQty = 0;
            foreach (var item in bom)
            {
                total += item.TotalMassKg;
                totalQty += item.Quantity;
                sb.AppendLine("| " + item.Category + " | `" + item.Type + "` | " + item.Name + " | " +
                    item.Quantity + " | " + item.UnitMassKg.ToString("0.000", inv) + " | " +
                    item.TotalMassKg.ToString("0.000", inv) + " |");
            }
            sb.AppendLine();
            sb.AppendLine("**总计**：" + totalQty + " 件，总质量 **" + total.ToString("0.000", inv) + " kg**。");
            return sb.ToString();
        }

        internal sealed class BlockWireNetMap
        {
            private readonly Dictionary<string, string> parent = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string Find(string key)
            {
                string p;
                if (!parent.TryGetValue(key, out p)) { parent[key] = key; return key; }
                if (string.Equals(p, key, StringComparison.OrdinalIgnoreCase)) return p;
                return parent[key] = Find(p);
            }

            public void Union(string a, string b)
            {
                var ra = Find(a);
                var rb = Find(b);
                if (!string.Equals(ra, rb, StringComparison.OrdinalIgnoreCase)) parent[ra] = rb;
            }

            public string FindTerminal(string blockId, string terminal)
            {
                return Find(TermKey(blockId, terminal));
            }
        }

        internal static BlockWireNetMap BuildWireNetMap(BlockAssembly assembly)
        {
            var map = new BlockWireNetMap();
            if (assembly == null) return map;
            if (assembly.Instances != null)
            {
                foreach (var b in assembly.Instances)
                {
                    var d = BlockCatalog.Get(b.Type);
                    if (d.Terminals == null) continue;
                    foreach (var t in d.Terminals) map.Find(TermKey(b.Id, t));
                }
            }
            if (assembly.Wires != null)
            {
                foreach (var w in assembly.Wires)
                {
                    map.Union(TermKey(w.FromBlockId, w.FromTerminal), TermKey(w.ToBlockId, w.ToTerminal));
                }
            }
            return map;
        }

        /// <summary>
        /// Compiles electrical/actuated blocks and 3D wires into targetProject.Parts with clean
        /// 2D schematic coordinates. Returns a map from block ID to generated Part designator.
        /// </summary>
        public static Dictionary<string, string> SyncToProject(BlockAssembly assembly, Project targetProject, out int netCount)
        {
            if (assembly == null) throw new ArgumentNullException("assembly");
            if (targetProject == null) throw new ArgumentNullException("targetProject");
            assembly.Validate();

            var wireNets = BuildWireNetMap(assembly);

            // Identify ground root(s): any battery "-" or "GND" terminal maps to SPICE node "0"
            var groundRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in assembly.Instances)
            {
                var d = BlockCatalog.Get(b.Type);
                if (d.Terminals == null) continue;
                foreach (var t in d.Terminals)
                {
                    if (((b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase) ||
                          b.Type.Equals("bench_source", StringComparison.OrdinalIgnoreCase)) && t == "-") ||
                        string.Equals(t, "GND", StringComparison.OrdinalIgnoreCase))
                        groundRoots.Add(wireNets.FindTerminal(b.Id, t));
                }
            }

            var rootToNet = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var nextNet = 1;
            Func<string, string, string> netFor = (blockId, term) =>
            {
                var root = wireNets.FindTerminal(blockId, term);
                if (groundRoots.Contains(root)) return "0";
                string name;
                if (!rootToNet.TryGetValue(root, out name))
                {
                    name = "n" + (nextNet++);
                    rootToNet[root] = name;
                }
                return name;
            };

            // Reset target schematic parts/wires cleanly for synchronized generation
            targetProject.Parts.Clear();
            if (targetProject.Wires != null) targetProject.Wires.Clear();
            if (targetProject.Grounds != null) targetProject.Grounds.Clear();
            if (targetProject.Junctions != null) targetProject.Junctions.Clear();

            var blockToDesignator = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int srcRow = 0, swRow = 0, loadRow = 0;

            foreach (var b in assembly.Instances)
            {
                var d = BlockCatalog.Get(b.Type);
                if (d.Terminals == null || d.Terminals.Length < 2) continue;

                if (b.Type.Equals("battery_3s", StringComparison.OrdinalIgnoreCase) ||
                    b.Type.Equals("battery_2s", StringComparison.OrdinalIgnoreCase))
                {
                    var defVolts = b.Type.Equals("battery_3s", StringComparison.OrdinalIgnoreCase) ? 11.1 : 7.4;
                    var defRInt = b.Type.Equals("battery_3s", StringComparison.OrdinalIgnoreCase) ? 0.3 : 0.25;
                    var volts = Math.Max(0.0, MechanicalPhysicsCalculator.GetParam(b, "voltageV", defVolts));
                    var rInt = Math.Max(0.01, MechanicalPhysicsCalculator.GetParam(b, "internalResistanceOhm", defRInt));
                    var emfNet = "vbat_emf_" + (srcRow + 1);
                    var posNet = netFor(b.Id, "+");
                    var negNet = netFor(b.Id, "-");
                    var v = targetProject.Add(Circuit.Battery, emfNet, negNet, volts);
                    v.X = 112; v.Y = 120 + srcRow * 144; v.Rotation = 1;
                    var r = targetProject.Add(Circuit.Resistor, emfNet, posNet, rInt);
                    r.X = 240; r.Y = 88 + srcRow * 144;
                    b.Designator = v.Designator;
                    blockToDesignator[b.Id] = r.Designator;
                    srcRow++;
                }
                else if (b.Type.Equals("switch_toggle", StringComparison.OrdinalIgnoreCase))
                {
                    var closed = MechanicalPhysicsCalculator.GetParam(b, "closed", 1.0) > 0.5 ? 1 : 0;
                    var sw = targetProject.Add(Circuit.ManualSwitch, netFor(b.Id, "IN"), netFor(b.Id, "OUT"), closed);
                    sw.X = 384; sw.Y = 88 + swRow * 112;
                    b.Designator = sw.Designator;
                    blockToDesignator[b.Id] = sw.Designator;
                    swRow++;
                }
                else if (b.Type.Equals("wheel_65", StringComparison.OrdinalIgnoreCase) ||
                         b.Type.Equals("wheel_90", StringComparison.OrdinalIgnoreCase) ||
                         b.Type.Equals("dc_motor_tt", StringComparison.OrdinalIgnoreCase) ||
                         b.Type.Equals("linear_actuator", StringComparison.OrdinalIgnoreCase))
                {
                    var m = targetProject.Add(Circuit.DcMotor, netFor(b.Id, "M+"), netFor(b.Id, "M-"), MotorModel.DefaultDamping);
                    m.X = 560; m.Y = 120 + loadRow * 128; m.Rotation = 1;
                    b.Designator = m.Designator;
                    blockToDesignator[b.Id] = m.Designator;
                    loadRow++;
                }
                else if (b.Type.Equals("bench_source", StringComparison.OrdinalIgnoreCase))
                {
                    var volts = Math.Max(0.0, MechanicalPhysicsCalculator.GetParam(b, "voltageV", 5.0));
                    var v = targetProject.Add(Circuit.Voltage, netFor(b.Id, "+"), netFor(b.Id, "-"), volts);
                    v.X = 112; v.Y = 120 + srcRow * 144; v.Rotation = 1;
                    b.Designator = v.Designator;
                    blockToDesignator[b.Id] = v.Designator;
                    srcRow++;
                }
                else if (b.Type.Equals("bench_resistor", StringComparison.OrdinalIgnoreCase))
                {
                    var ohms = Math.Max(0.01, MechanicalPhysicsCalculator.GetParam(b, "resistanceOhm", 1000.0));
                    var r = targetProject.Add(Circuit.Resistor, netFor(b.Id, "1"), netFor(b.Id, "2"), ohms);
                    r.X = 320 + (loadRow % 3) * 144; r.Y = 88 + (loadRow / 3) * 128;
                    b.Designator = r.Designator;
                    blockToDesignator[b.Id] = r.Designator;
                    loadRow++;
                }
                else if (b.Type.Equals("bench_capacitor", StringComparison.OrdinalIgnoreCase))
                {
                    var farads = Math.Max(1e-12, MechanicalPhysicsCalculator.GetParam(b, "capacitanceF", 1e-6));
                    var c = targetProject.Add(Circuit.Capacitor, netFor(b.Id, "+"), netFor(b.Id, "-"), farads);
                    c.X = 320 + (loadRow % 3) * 144; c.Y = 120 + (loadRow / 3) * 128; c.Rotation = 1;
                    b.Designator = c.Designator;
                    blockToDesignator[b.Id] = c.Designator;
                    loadRow++;
                }
                else if (b.Type.Equals("bench_inductor", StringComparison.OrdinalIgnoreCase))
                {
                    var henries = Math.Max(1e-9, MechanicalPhysicsCalculator.GetParam(b, "inductanceH", 1e-3));
                    var l = targetProject.Add(Circuit.Inductor, netFor(b.Id, "1"), netFor(b.Id, "2"), henries);
                    l.X = 320 + (loadRow % 3) * 144; l.Y = 88 + (loadRow / 3) * 128;
                    b.Designator = l.Designator;
                    blockToDesignator[b.Id] = l.Designator;
                    loadRow++;
                }
                else if (b.Type.Equals("bench_diode", StringComparison.OrdinalIgnoreCase))
                {
                    var dio = targetProject.Add(Circuit.SwitchingDiode, netFor(b.Id, "A"), netFor(b.Id, "K"), 0.7);
                    dio.X = 320 + (loadRow % 3) * 144; dio.Y = 88 + (loadRow / 3) * 128;
                    b.Designator = dio.Designator;
                    blockToDesignator[b.Id] = dio.Designator;
                    loadRow++;
                }
                else if (d.Terminals.Contains("VCC") && d.Terminals.Contains("GND"))
                {
                    var loadOhms = b.Type.Equals("hinge_servo", StringComparison.OrdinalIgnoreCase) ? 20.0 : 500.0;
                    var r = targetProject.Add(Circuit.Resistor, netFor(b.Id, "VCC"), netFor(b.Id, "GND"), loadOhms);
                    r.X = 704; r.Y = 120 + loadRow * 112; r.Rotation = 1;
                    b.Designator = r.Designator;
                    blockToDesignator[b.Id] = r.Designator;
                    loadRow++;
                }
            }

            // Synthesize visible 2D schematic wires & GND symbol so 2D view visually matches 3D wiring
            if (targetProject.Parts.Count > 0)
            {
                if (targetProject.Wires == null) targetProject.Wires = new List<SchematicWire>();
                if (targetProject.Grounds == null) targetProject.Grounds = new List<GroundSymbol>();

                var netPins = new Dictionary<string, List<SchematicTerminal>>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in targetProject.Parts)
                {
                    var pNet = p.Positive;
                    var nNet = p.Negative;
                    if (!string.IsNullOrWhiteSpace(pNet))
                    {
                        List<SchematicTerminal> list;
                        if (!netPins.TryGetValue(pNet, out list)) netPins[pNet] = list = new List<SchematicTerminal>();
                        list.Add(new SchematicTerminal(p.Id, 0));
                    }
                    if (!string.IsNullOrWhiteSpace(nNet))
                    {
                        List<SchematicTerminal> list;
                        if (!netPins.TryGetValue(nNet, out list)) netPins[nNet] = list = new List<SchematicTerminal>();
                        list.Add(new SchematicTerminal(p.Id, 1));
                    }
                }

                List<SchematicTerminal> gndPins;
                if (netPins.TryGetValue("0", out gndPins) && gndPins.Count > 0)
                {
                    var gnd = new GroundSymbol { Id = Guid.NewGuid().ToString("D"), X = 112, Y = 264 + Math.Max(0, loadRow - 1) * 64 };
                    targetProject.Grounds.Add(gnd);
                    gndPins.Insert(0, new SchematicTerminal(gnd.Id, 0));
                }

                foreach (var kv in netPins)
                {
                    var pins = kv.Value;
                    for (var i = 1; i < pins.Count; i++)
                    {
                        targetProject.Wires.Add(new SchematicWire
                        {
                            Id = Guid.NewGuid().ToString("D"),
                            From = pins[i - 1],
                            To = pins[i]
                        });
                    }
                }
            }

            netCount = rootToNet.Count + (groundRoots.Count > 0 ? 1 : 0);
            return blockToDesignator;
        }

        /// <summary>
        /// Propagates edited 2D schematic parameters (e.g. battery voltage V1, internal resistance R1)
        /// back into the linked 3D BlockAssembly so 2D edits immediately drive 3D MuJoCo physics.
        /// </summary>
        public static bool SyncParametersFromProject(Project project, BlockAssembly assembly)
        {
            if (project == null || project.Parts == null || assembly == null || assembly.Instances == null)
                return false;
            var changed = false;
            var batBlock = assembly.Instances.FirstOrDefault(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
            if (batBlock != null)
            {
                var batPart = project.Parts.FirstOrDefault(p =>
                    !string.IsNullOrWhiteSpace(batBlock.Designator) &&
                    string.Equals(p.Designator, batBlock.Designator, StringComparison.OrdinalIgnoreCase))
                    ?? project.Parts.FirstOrDefault(p => p.Kind == Circuit.Battery || p.Kind == Circuit.Voltage);
                if (batPart != null && Circuit.Finite(batPart.Value) && batPart.Value >= 0)
                {
                    double curV, curR;
                    MechanicalPhysicsCalculator.ResolveBatteryParams(assembly, out curV, out curR);
                    if (Math.Abs(curV - batPart.Value) > 1e-6)
                    {
                        assembly.SetBlockParam(batBlock.Id, "voltageV", batPart.Value);
                        changed = true;
                    }
                    // Also check series internal resistor connected to battery positive node
                    var rIntPart = project.Parts.FirstOrDefault(p => p.Kind == Circuit.Resistor &&
                        (string.Equals(p.Positive, batPart.Positive, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(p.Negative, batPart.Positive, StringComparison.OrdinalIgnoreCase)));
                    if (rIntPart != null && Circuit.Finite(rIntPart.Value) && rIntPart.Value >= 0.01 && Math.Abs(curR - rIntPart.Value) > 1e-6)
                    {
                        assembly.SetBlockParam(batBlock.Id, "internalResistanceOhm", rIntPart.Value);
                        changed = true;
                    }
                }
            }

            // Sync bench components (bench_source, bench_resistor, bench_capacitor, bench_inductor) by matching Designator
            foreach (var b in assembly.Instances)
            {
                if (string.IsNullOrWhiteSpace(b.Designator)) continue;
                var part = project.Parts.FirstOrDefault(p => string.Equals(p.Designator, b.Designator, StringComparison.OrdinalIgnoreCase));
                if (part == null || !Circuit.Finite(part.Value)) continue;
                if (b.Type.Equals("bench_source", StringComparison.OrdinalIgnoreCase))
                {
                    if (Math.Abs(MechanicalPhysicsCalculator.GetParam(b, "voltageV", 5.0) - part.Value) > 1e-6)
                    { assembly.SetBlockParam(b.Id, "voltageV", part.Value); changed = true; }
                }
                else if (b.Type.Equals("bench_resistor", StringComparison.OrdinalIgnoreCase))
                {
                    if (Math.Abs(MechanicalPhysicsCalculator.GetParam(b, "resistanceOhm", 1000.0) - part.Value) > 1e-6)
                    { assembly.SetBlockParam(b.Id, "resistanceOhm", part.Value); changed = true; }
                }
                else if (b.Type.Equals("bench_capacitor", StringComparison.OrdinalIgnoreCase))
                {
                    if (Math.Abs(MechanicalPhysicsCalculator.GetParam(b, "capacitanceF", 1e-6) - part.Value) > 1e-12)
                    { assembly.SetBlockParam(b.Id, "capacitanceF", part.Value); changed = true; }
                }
                else if (b.Type.Equals("bench_inductor", StringComparison.OrdinalIgnoreCase))
                {
                    if (Math.Abs(MechanicalPhysicsCalculator.GetParam(b, "inductanceH", 1e-3) - part.Value) > 1e-9)
                    { assembly.SetBlockParam(b.Id, "inductanceH", part.Value); changed = true; }
                }
            }
            return changed;
        }

        /// <summary>
        /// Automatically builds a corresponding 3D bench BlockAssembly for ANY 2D schematic Project
        /// (e.g., 5V divider, RC, RL, diode rectifier, motor circuit) with matching Designators and 3D wires.
        /// </summary>
        public static BlockAssembly SyncFromProject(Project project)
        {
            var asm = BlockAssembly.Create();
            if (project == null || project.Parts == null || project.Parts.Count == 0)
                return asm;

            var parts = project.Parts.Where(p => p != null).Take(24).ToList();
            if (parts.Count == 0) return asm;

            // Compute tiled 100x100mm aluminum bench baseplates at z = 0
            var cols = Math.Max(2, Math.Min(4, (int)Math.Ceiling(Math.Sqrt(parts.Count))));
            var rows = Math.Max(1, (int)Math.Ceiling(parts.Count / (double)cols));
            var platesX = Math.Max(1, (int)Math.Ceiling((cols * 3 + 1) / 5.0));
            var platesY = Math.Max(1, (int)Math.Ceiling((rows * 3 + 1) / 5.0));
            for (var px = 0; px < platesX; px++)
                for (var py = 0; py < platesY; py++)
                    asm.Place("plate_100", px * 5, py * 5, 0);

            var resolved = SchematicConnections.Resolve(project);
            var netTerminals = new Dictionary<string, List<Tuple<string, string>>>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                var gx = (i % cols) * 3;
                var gy = (i / cols) * 3;
                string blockType;
                string posTerm = "1", negTerm = "2";
                string paramKey = null;

                switch (p.Kind)
                {
                    case Circuit.Battery:
                    case Circuit.Voltage:
                    case Circuit.Sine:
                    case Circuit.Pulse:
                    case Circuit.CurrentSource:
                        blockType = "bench_source"; posTerm = "+"; negTerm = "-"; paramKey = "voltageV";
                        break;
                    case Circuit.Resistor:
                    case Circuit.NtcThermistor:
                    case Circuit.PlatinumRtd:
                        blockType = "bench_resistor"; posTerm = "1"; negTerm = "2"; paramKey = "resistanceOhm";
                        break;
                    case Circuit.Capacitor:
                    case Circuit.PolarizedCapacitor:
                        blockType = "bench_capacitor"; posTerm = "+"; negTerm = "-"; paramKey = "capacitanceF";
                        break;
                    case Circuit.Inductor:
                        blockType = "bench_inductor"; posTerm = "1"; negTerm = "2"; paramKey = "inductanceH";
                        break;
                    case Circuit.SwitchingDiode:
                    case Circuit.RectifierDiode:
                    case Circuit.Led:
                    case Circuit.SchottkyDiode:
                    case Circuit.ZenerDiode:
                        blockType = "bench_diode"; posTerm = "A"; negTerm = "K";
                        break;
                    case Circuit.ManualSwitch:
                    case Circuit.PhotoSwitch:
                    case Circuit.ThermalSwitch:
                        blockType = "switch_toggle"; posTerm = "IN"; negTerm = "OUT";
                        break;
                    case Circuit.DcMotor:
                        blockType = "dc_motor_tt"; posTerm = "M+"; negTerm = "M-";
                        break;
                    default:
                        blockType = "bench_resistor"; posTerm = "1"; negTerm = "2";
                        break;
                }

                string _;
                if (!asm.CanPlace(blockType, gx, gy, 1, 0, out _)) continue;
                var inst = asm.Place(blockType, gx, gy, 1, 0);
                inst.Designator = p.Designator;
                inst.Label = p.Designator + " (" + Circuit.Label(p.Kind) + ")";
                if (paramKey != null && Circuit.Finite(p.Value) && p.Value >= 0)
                    asm.SetBlockParam(inst.Id, paramKey, p.Value);

                string pNet, nNet;
                if (!resolved.TryGetValue(new SchematicTerminal(p.Id, 0), out pNet)) pNet = p.Positive;
                if (!resolved.TryGetValue(new SchematicTerminal(p.Id, 1), out nNet)) nNet = p.Negative;

                if (!string.IsNullOrWhiteSpace(pNet) && !pNet.StartsWith("nc_", StringComparison.OrdinalIgnoreCase))
                {
                    List<Tuple<string, string>> list;
                    if (!netTerminals.TryGetValue(pNet, out list)) netTerminals[pNet] = list = new List<Tuple<string, string>>();
                    list.Add(Tuple.Create(inst.Id, posTerm));
                }
                if (!string.IsNullOrWhiteSpace(nNet) && !nNet.StartsWith("nc_", StringComparison.OrdinalIgnoreCase))
                {
                    List<Tuple<string, string>> list;
                    if (!netTerminals.TryGetValue(nNet, out list)) netTerminals[nNet] = list = new List<Tuple<string, string>>();
                    list.Add(Tuple.Create(inst.Id, negTerm));
                }
            }

            foreach (var kv in netTerminals)
            {
                var list = kv.Value;
                for (var i = 1; i < list.Count; i++)
                {
                    try { asm.Wire(list[i - 1].Item1, list[i - 1].Item2, list[i].Item1, list[i].Item2); }
                    catch { }
                }
            }

            return asm;
        }

        /// <summary>
        /// Synchronizes to a temporary Project, solves real ngspice DC operating point + branch currents,
        /// and maps actual currents back onto every 3D block and 3D wire.
        /// </summary>
        public static BlockElectricalReport SolveElectrical(BlockAssembly assembly, ISolver solver)
        {
            var report = new BlockElectricalReport
            {
                BlockCurrentsAmps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase),
                WireCurrentsAmps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase),
                Bom = BuildBom(assembly)
            };
            if (assembly == null || assembly.Instances.Count == 0)
            {
                report.Error = "装配为空。";
                return report;
            }
            var temp = Project.Create("Forge3D Electrical Sync");
            int netCount;
            var map = SyncToProject(assembly, temp, out netCount);
            report.PartCount = temp.Parts.Count;
            report.NetCount = netCount;

            if (temp.Parts.Count == 0)
            {
                report.Error = "尚未放置可求解的电气积木（如电池、开关、电机）。";
                return report;
            }

            try
            {
                var pwr = PowerReport.Calculate(temp, solver);
                report.Solved = true;
                report.SuppliedWatts = pwr.SuppliedWatts;
                report.AbsorbedWatts = pwr.AbsorbedWatts;

                var byDesig = pwr.Branches
                    .Where(p => p.Amps.HasValue)
                    .ToDictionary(p => p.Part, p => Math.Abs(p.Amps.Value), StringComparer.OrdinalIgnoreCase);
                foreach (var kv in map)
                {
                    double amps;
                    if (byDesig.TryGetValue(kv.Value, out amps))
                        report.BlockCurrentsAmps[kv.Key] = amps;
                }

                // Assign each wire the minimum positive branch current of its connected endpoints (or max if one is passive)
                foreach (var w in assembly.Wires ?? new List<BlockWire>())
                {
                    double a = 0, b = 0;
                    report.BlockCurrentsAmps.TryGetValue(w.FromBlockId, out a);
                    report.BlockCurrentsAmps.TryGetValue(w.ToBlockId, out b);
                    report.WireCurrentsAmps[w.Id] = (a > 0 && b > 0) ? Math.Min(a, b) : Math.Max(a, b);
                }
            }
            catch (Exception ex)
            {
                report.Solved = false;
                report.Error = ex.Message;
            }
            return report;
        }

        internal static string TermKey(string blockId, string terminal)
        {
            return blockId + "|" + (terminal ?? "").Trim().ToUpperInvariant();
        }
    }
}
