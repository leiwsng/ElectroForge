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
    public static partial class BlockCircuitSync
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

            if (assembly.CircuitLinks != null && (assembly.CircuitLinks.Count == 0 || targetProject.Parts.Count > 0))
                return UpdateSchematic(assembly, targetProject, out netCount);
            var links = new Dictionary<string, string[]>();
            var result = CompileAssembly(assembly, targetProject, links, out netCount);
            assembly.CircuitLinks = links;
            // The visible wires now carry connectivity. Keeping a second implicit
            // connection on every pin would leave a deleted wire electrically live.
            var labelled = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "0" };
            foreach (var part in targetProject.Parts)
                for (int i = 0; i < 2; i++)
                    if (!labelled.Add(part.GetNet(i))) part.SetNet(i, Devices.UnconnectedNet());
            return result;
        }

        private static Dictionary<string, string> CompileAssembly(BlockAssembly assembly, Project targetProject,
            Dictionary<string, string[]> links, out int netCount)
        {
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
            const double topRailY = 112.0;
            const double branchCenterY = 160.0;
            const double rowStepY = 192.0;
            const double loadStartX = 624.0;
            const double loadColStepX = 176.0;
            const int loadsPerRow = 6;
            int srcRow = 0, swRow = 0, benchIdx = 0;
            var loadParts = new List<Part>();

            foreach (var b in assembly.Instances)
            {
                var d = BlockCatalog.Get(b.Type);
                if (d.Terminals == null || d.Terminals.Length < 2) continue;
                var firstPart = targetProject.Parts.Count;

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
                    v.X = 112; v.Y = branchCenterY + srcRow * rowStepY; v.Rotation = 1;
                    var r = targetProject.Add(Circuit.Resistor, emfNet, posNet, rInt);
                    r.X = 272; r.Y = topRailY + srcRow * rowStepY;
                    b.Designator = v.Designator;
                    blockToDesignator[b.Id] = r.Designator;
                    srcRow++;
                }
                else if (b.Type.Equals("switch_toggle", StringComparison.OrdinalIgnoreCase))
                {
                    var closed = MechanicalPhysicsCalculator.GetParam(b, "closed", 1.0) > 0.5 ? 1 : 0;
                    var sw = targetProject.Add(Circuit.ManualSwitch, netFor(b.Id, "IN"), netFor(b.Id, "OUT"), closed);
                    sw.X = 448; sw.Y = topRailY + swRow * rowStepY;
                    b.Designator = sw.Designator;
                    blockToDesignator[b.Id] = sw.Designator;
                    swRow++;
                }
                else if (b.Type.Equals("wheel_65", StringComparison.OrdinalIgnoreCase) ||
                         b.Type.Equals("wheel_90", StringComparison.OrdinalIgnoreCase) ||
                         b.Type.Equals("dc_motor_tt", StringComparison.OrdinalIgnoreCase) ||
                         b.Type.Equals("bench_motor", StringComparison.OrdinalIgnoreCase) ||
                         b.Type.Equals("linear_actuator", StringComparison.OrdinalIgnoreCase))
                {
                    var m = targetProject.Add(Circuit.DcMotor, netFor(b.Id, "M+"), netFor(b.Id, "M-"),
                        MechanicalPhysicsCalculator.GetParam(b, "damping", MotorModel.DefaultDamping));
                    m.Rotation = 1;
                    loadParts.Add(m);
                    b.Designator = m.Designator;
                    blockToDesignator[b.Id] = m.Designator;
                }
                else if (b.Type.Equals("bench_source", StringComparison.OrdinalIgnoreCase))
                {
                    var volts = MechanicalPhysicsCalculator.GetParam(b, "voltageV", 5.0);
                    var rInt = Math.Max(0.0, MechanicalPhysicsCalculator.GetParam(b, "internalResistanceOhm", 0.0));
                    if (rInt > 0)
                    {
                        var emfNet = "vsrc_emf_" + (srcRow + 1);
                        var v = targetProject.Add(Circuit.Voltage, emfNet, netFor(b.Id, "-"), volts);
                        v.X = 112; v.Y = branchCenterY + srcRow * rowStepY; v.Rotation = 1;
                        var r = targetProject.Add(Circuit.Resistor, emfNet, netFor(b.Id, "+"), rInt);
                        r.X = 272; r.Y = topRailY + srcRow * rowStepY;
                        b.Designator = v.Designator;
                        blockToDesignator[b.Id] = r.Designator;
                    }
                    else
                    {
                        var v = targetProject.Add(Circuit.Voltage, netFor(b.Id, "+"), netFor(b.Id, "-"), volts);
                        v.X = 112; v.Y = branchCenterY + srcRow * rowStepY; v.Rotation = 1;
                        b.Designator = v.Designator;
                        blockToDesignator[b.Id] = v.Designator;
                    }
                    srcRow++;
                }
                else if (b.Type.Equals("fuse_breaker", StringComparison.OrdinalIgnoreCase))
                {
                    var tripped = MechanicalPhysicsCalculator.GetParam(b, "tripped", 0.0) > 0.5;
                    var rFuse = tripped ? 1e9 : Math.Max(0.01, MechanicalPhysicsCalculator.GetParam(b, "resistanceOhm", 0.05));
                    var r = targetProject.Add(Circuit.Resistor, netFor(b.Id, "IN"), netFor(b.Id, "OUT"), rFuse);
                    r.X = 360; r.Y = topRailY + swRow * rowStepY;
                    b.Designator = r.Designator;
                    blockToDesignator[b.Id] = r.Designator;
                    swRow++;
                }
                else if (b.Type.Equals("power_mosfet", StringComparison.OrdinalIgnoreCase))
                {
                    var forcedOff = MechanicalPhysicsCalculator.GetParam(b, "forcedOff", 0.0) > 0.5;
                    var rds = forcedOff ? 1e9 : Math.Max(0.01, MechanicalPhysicsCalculator.GetParam(b, "rdsOnOhm", 0.08));
                    var r = targetProject.Add(Circuit.Resistor, netFor(b.Id, "D"), netFor(b.Id, "S"), rds);
                    r.X = 448; r.Y = topRailY + (swRow + 1) * 96;
                    b.Designator = r.Designator;
                    blockToDesignator[b.Id] = r.Designator;
                    swRow++;
                }
                else if (b.Type.Equals("driver_hbridge", StringComparison.OrdinalIgnoreCase))
                {
                    var rds = Math.Max(0.02, MechanicalPhysicsCalculator.GetParam(b, "rdsOnOhm", 0.15));
                    var r = targetProject.Add(Circuit.Resistor, netFor(b.Id, "VM"), netFor(b.Id, "OUT1"), rds);
                    r.X = 448; r.Y = topRailY + swRow * rowStepY;
                    var rLow = targetProject.Add(Circuit.Resistor, netFor(b.Id, "OUT2"), netFor(b.Id, "GND"), rds);
                    rLow.X = 448; rLow.Y = branchCenterY + swRow * rowStepY;
                    b.Designator = r.Designator;
                    blockToDesignator[b.Id] = r.Designator;
                    swRow++;
                }
                else if (b.Type.Equals("driver_tb6612", StringComparison.OrdinalIgnoreCase))
                {
                    var rds = Math.Max(0.02, MechanicalPhysicsCalculator.GetParam(b, "rdsOnOhm", 0.15));
                    var rA1 = targetProject.Add(Circuit.Resistor, netFor(b.Id, "VM"), netFor(b.Id, "A1"), rds);
                    rA1.X = 448; rA1.Y = topRailY + swRow * rowStepY;
                    var rA2 = targetProject.Add(Circuit.Resistor, netFor(b.Id, "A2"), netFor(b.Id, "GND"), rds);
                    rA2.X = 448; rA2.Y = branchCenterY + swRow * rowStepY;
                    var rB1 = targetProject.Add(Circuit.Resistor, netFor(b.Id, "VM"), netFor(b.Id, "B1"), rds);
                    rB1.X = 528; rB1.Y = topRailY + swRow * rowStepY;
                    var rB2 = targetProject.Add(Circuit.Resistor, netFor(b.Id, "B2"), netFor(b.Id, "GND"), rds);
                    rB2.X = 528; rB2.Y = branchCenterY + swRow * rowStepY;
                    b.Designator = rA1.Designator;
                    blockToDesignator[b.Id] = rA1.Designator;
                    swRow++;
                }
                else if (b.Type.Equals("sensor_bumper", StringComparison.OrdinalIgnoreCase) ||
                         b.Type.Equals("sensor_limit", StringComparison.OrdinalIgnoreCase))
                {
                    var sw = targetProject.Add(Circuit.ManualSwitch, netFor(b.Id, "COM"), netFor(b.Id, "NC"), 1);
                    sw.X = 448; sw.Y = topRailY + swRow * rowStepY;
                    b.Designator = sw.Designator;
                    blockToDesignator[b.Id] = sw.Designator;
                    swRow++;
                }
                else if (b.Type.Equals("sensor_photo", StringComparison.OrdinalIgnoreCase))
                {
                    var r = targetProject.Add(Circuit.PhotoSwitch, netFor(b.Id, "VCC"), netFor(b.Id, "GND"), 5000.0);
                    r.Rotation = 1;
                    loadParts.Add(r);
                    b.Designator = r.Designator;
                    blockToDesignator[b.Id] = r.Designator;
                }
                else if (b.Type.Equals("bench_resistor", StringComparison.OrdinalIgnoreCase))
                {
                    var ohms = Math.Max(0.01, MechanicalPhysicsCalculator.GetParam(b, "resistanceOhm", 1000.0));
                    var r = targetProject.Add(Circuit.Resistor, netFor(b.Id, "1"), netFor(b.Id, "2"), ohms);
                    r.X = 272 + (benchIdx % 3) * 160; r.Y = topRailY + (benchIdx / 3) * 160;
                    b.Designator = r.Designator;
                    blockToDesignator[b.Id] = r.Designator;
                    benchIdx++;
                }
                else if (b.Type.Equals("bench_capacitor", StringComparison.OrdinalIgnoreCase))
                {
                    var farads = Math.Max(1e-12, MechanicalPhysicsCalculator.GetParam(b, "capacitanceF", 1e-6));
                    var c = targetProject.Add(Circuit.Capacitor, netFor(b.Id, "+"), netFor(b.Id, "-"), farads);
                    c.X = 272 + (benchIdx % 3) * 160; c.Y = branchCenterY + (benchIdx / 3) * 160; c.Rotation = 1;
                    b.Designator = c.Designator;
                    blockToDesignator[b.Id] = c.Designator;
                    benchIdx++;
                }
                else if (b.Type.Equals("bench_inductor", StringComparison.OrdinalIgnoreCase))
                {
                    var henries = Math.Max(1e-9, MechanicalPhysicsCalculator.GetParam(b, "inductanceH", 1e-3));
                    var l = targetProject.Add(Circuit.Inductor, netFor(b.Id, "1"), netFor(b.Id, "2"), henries);
                    l.X = 272 + (benchIdx % 3) * 160; l.Y = topRailY + (benchIdx / 3) * 160;
                    b.Designator = l.Designator;
                    blockToDesignator[b.Id] = l.Designator;
                    benchIdx++;
                }
                else if (b.Type.Equals("bench_diode", StringComparison.OrdinalIgnoreCase))
                {
                    var dio = targetProject.Add(Circuit.SwitchingDiode, netFor(b.Id, "A"), netFor(b.Id, "K"), 0.7);
                    dio.X = 272 + (benchIdx % 3) * 160; dio.Y = topRailY + (benchIdx / 3) * 160;
                    b.Designator = dio.Designator;
                    blockToDesignator[b.Id] = dio.Designator;
                    benchIdx++;
                }
                else if (b.Type.StartsWith("schematic_", StringComparison.Ordinal))
                {
                    var kind = b.Type.Substring("schematic_".Length);
                    var part = targetProject.AddUnconnected(kind, MechanicalPhysicsCalculator.GetParam(b, "valueSI", 1));
                    for (var pin = 0; pin < d.Terminals.Length; pin++) part.SetNet(pin, netFor(b.Id, d.Terminals[pin]));
                    part.PhaseDegrees = MechanicalPhysicsCalculator.GetParam(b, "phaseDegrees", 0);
                    part.FrequencyHz = MechanicalPhysicsCalculator.GetParam(b, "frequencyHz", 0);
                    part.X = 272 + (benchIdx % 3) * 160; part.Y = topRailY + (benchIdx / 3) * 160;
                    benchIdx++;
                    blockToDesignator[b.Id] = b.Designator = part.Designator;
                }
                else if (d.Terminals.Contains("VCC") && d.Terminals.Contains("GND"))
                {
                    var loadOhms = b.Type.Equals("hinge_servo", StringComparison.OrdinalIgnoreCase) ? 20.0 : 500.0;
                    var r = targetProject.Add(Circuit.Resistor, netFor(b.Id, "VCC"), netFor(b.Id, "GND"), loadOhms);
                    r.Rotation = 1;
                    loadParts.Add(r);
                    b.Designator = r.Designator;
                    blockToDesignator[b.Id] = r.Designator;
                }
                if (targetProject.Parts.Count > firstPart)
                    links[b.Id] = targetProject.Parts.Skip(firstPart).Select(p => p.Id).ToArray();
            }

            // Place parallel vertical loads side-by-side, keeping same-net groups contiguous on one row
            if (loadParts.Count > 0)
            {
                var groups = new List<List<Part>>();
                var groupByKey = new Dictionary<string, List<Part>>(StringComparer.OrdinalIgnoreCase);
                foreach (var lp in loadParts)
                {
                    var key = (lp.Positive ?? "") + "|" + (lp.Negative ?? "");
                    List<Part> grp;
                    if (!groupByKey.TryGetValue(key, out grp))
                    {
                        grp = new List<Part>();
                        groupByKey[key] = grp;
                        groups.Add(grp);
                    }
                    grp.Add(lp);
                }
                // Ground-referenced groups first so the main power/ground rails run cleanly from left to right
                var orderedGroups = groups
                    .OrderByDescending(g => string.Equals(g[0].Negative, "0", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                int row = 0, col = 0;
                foreach (var grp in orderedGroups)
                {
                    if (col > 0 && grp.Count <= loadsPerRow && col + grp.Count > loadsPerRow)
                    {
                        row++;
                        col = 0;
                    }
                    foreach (var lp in grp)
                    {
                        if (col >= loadsPerRow)
                        {
                            row++;
                            col = 0;
                        }
                        lp.X = loadStartX + col * loadColStepX;
                        lp.Y = branchCenterY + row * rowStepY;
                        col++;
                    }
                }
            }

            // Synthesize visible 2D schematic wires & GND symbol so 2D view visually matches 3D wiring
            if (targetProject.Parts.Count > 0)
            {
                if (targetProject.Wires == null) targetProject.Wires = new List<SchematicWire>();
                if (targetProject.Grounds == null) targetProject.Grounds = new List<GroundSymbol>();

                var partById = targetProject.Parts.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
                var gndById = new Dictionary<string, GroundSymbol>(StringComparer.OrdinalIgnoreCase);
                Func<SchematicTerminal, Tuple<double, double>> pinPos = term =>
                {
                    GroundSymbol gs;
                    if (gndById.TryGetValue(term.Id, out gs)) return Tuple.Create(gs.X, gs.Y);
                    Part p;
                    if (!partById.TryGetValue(term.Id, out p)) return Tuple.Create(0.0, 0.0);
                    var cx = p.X ?? 0.0;
                    var cy = p.Y ?? 0.0;
                    var side = term.Pin == 0 ? -1.0 : 1.0;
                    switch (p.Rotation % 4)
                    {
                        case 1: return Tuple.Create(cx, cy + side * 48.0);
                        case 2: return Tuple.Create(cx - side * 48.0, cy);
                        case 3: return Tuple.Create(cx, cy - side * 48.0);
                        default: return Tuple.Create(cx + side * 48.0, cy);
                    }
                };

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
                    gndPins.Sort((a, b) =>
                    {
                        var pa = pinPos(a);
                        var pb = pinPos(b);
                        var cy = pa.Item2.CompareTo(pb.Item2);
                        return cy != 0 ? cy : pa.Item1.CompareTo(pb.Item1);
                    });
                    var anchor = pinPos(gndPins[0]);
                    var gnd = new GroundSymbol { Id = Guid.NewGuid().ToString("D"), X = anchor.Item1, Y = anchor.Item2 + 32.0 };
                    targetProject.Grounds.Add(gnd);
                    gndById[gnd.Id] = gnd;
                    gndPins.Insert(0, new SchematicTerminal(gnd.Id, 0));
                }

                foreach (var kv in netPins)
                {
                    var pins = kv.Value;
                    if (pins.Count < 2) continue;
                    // Sort deterministically so Prim MST breaks ties cleanly left-to-right along rails
                    if (!string.Equals(kv.Key, "0", StringComparison.OrdinalIgnoreCase))
                    {
                        pins.Sort((a, b) =>
                        {
                            var pa = pinPos(a);
                            var pb = pinPos(b);
                            var cy = pa.Item2.CompareTo(pb.Item2);
                            return cy != 0 ? cy : pa.Item1.CompareTo(pb.Item1);
                        });
                    }
                    var pts = pins.Select(pinPos).ToArray();
                    var used = new bool[pins.Count];
                    used[0] = true;
                    for (var step = 1; step < pins.Count; step++)
                    {
                        int bestFrom = -1, bestTo = -1;
                        var bestDist = double.MaxValue;
                        for (var i = 0; i < pins.Count; i++)
                        {
                            if (!used[i]) continue;
                            for (var j = 0; j < pins.Count; j++)
                            {
                                if (used[j]) continue;
                                var dist = Math.Abs(pts[i].Item1 - pts[j].Item1) + Math.Abs(pts[i].Item2 - pts[j].Item2);
                                if (dist < bestDist - 1e-6)
                                {
                                    bestDist = dist;
                                    bestFrom = i;
                                    bestTo = j;
                                }
                            }
                        }
                        if (bestTo < 0) break;
                        used[bestTo] = true;
                        targetProject.Wires.Add(new SchematicWire
                        {
                            Id = Guid.NewGuid().ToString("D"),
                            From = pins[bestFrom],
                            To = pins[bestTo]
                        });
                    }
                }
            }

            netCount = rootToNet.Count + (groundRoots.Count > 0 ? 1 : 0);
            return blockToDesignator;
        }

        /// <summary>
        /// Synchronizes to a temporary Project, solves real ngspice DC operating point + branch currents,
        /// and maps actual currents back onto every 3D block and 3D wire.
        /// </summary>
        public static BlockElectricalReport SolveElectrical(BlockAssembly assembly, ISolver solver)
        {
            return SolveElectrical(assembly, solver, null);
        }

        public static BlockElectricalReport SolveElectrical(BlockAssembly assembly, ISolver solver, Project schematic)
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
            var useProject = schematic != null && assembly.CircuitLinks != null;
            var temp = useProject ? schematic : Project.Create("Forge3D Electrical Sync");
            int netCount;
            var map = !useProject
                ? CompileAssembly(assembly.Copy(), temp, new Dictionary<string, string[]>(), out netCount)
                : LinkedDesignators(assembly, temp, out netCount);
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
