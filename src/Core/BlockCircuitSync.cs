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

        /// <summary>
        /// Compiles electrical/actuated blocks and 3D wires into targetProject.Parts with clean
        /// 2D schematic coordinates. Returns a map from block ID to generated Part designator.
        /// </summary>
        public static Dictionary<string, string> SyncToProject(BlockAssembly assembly, Project targetProject, out int netCount)
        {
            if (assembly == null) throw new ArgumentNullException("assembly");
            if (targetProject == null) throw new ArgumentNullException("targetProject");
            assembly.Validate();

            // Union-Find over (blockId|terminal) endpoints
            var parent = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Func<string, string> find = null;
            find = key =>
            {
                if (!parent.ContainsKey(key)) { parent[key] = key; return key; }
                if (parent[key] == key) return key;
                return parent[key] = find(parent[key]);
            };
            Action<string, string> union = (a, b) =>
            {
                var ra = find(a);
                var rb = find(b);
                if (ra != rb) parent[ra] = rb;
            };

            foreach (var b in assembly.Instances)
            {
                var d = BlockCatalog.Get(b.Type);
                if (d.Terminals == null) continue;
                foreach (var t in d.Terminals) find(TermKey(b.Id, t));
            }
            foreach (var w in assembly.Wires ?? new List<BlockWire>())
            {
                union(TermKey(w.FromBlockId, w.FromTerminal), TermKey(w.ToBlockId, w.ToTerminal));
            }

            // Identify ground root(s): any battery "-" or "GND" terminal maps to SPICE node "0"
            var groundRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in assembly.Instances)
            {
                var d = BlockCatalog.Get(b.Type);
                if (d.Terminals == null) continue;
                foreach (var t in d.Terminals)
                {
                    if ((b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase) && t == "-") ||
                        string.Equals(t, "GND", StringComparison.OrdinalIgnoreCase))
                        groundRoots.Add(find(TermKey(b.Id, t)));
                }
            }

            var rootToNet = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var nextNet = 1;
            Func<string, string, string> netFor = (blockId, term) =>
            {
                var root = find(TermKey(blockId, term));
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
                    blockToDesignator[b.Id] = r.Designator;
                    srcRow++;
                }
                else if (b.Type.Equals("switch_toggle", StringComparison.OrdinalIgnoreCase))
                {
                    var sw = targetProject.Add(Circuit.ManualSwitch, netFor(b.Id, "IN"), netFor(b.Id, "OUT"), 1);
                    sw.X = 384; sw.Y = 88 + swRow * 112;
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
                    blockToDesignator[b.Id] = m.Designator;
                    loadRow++;
                }
                else if (d.Terminals.Contains("VCC") && d.Terminals.Contains("GND"))
                {
                    var loadOhms = b.Type.Equals("hinge_servo", StringComparison.OrdinalIgnoreCase) ? 20.0 : 500.0;
                    var r = targetProject.Add(Circuit.Resistor, netFor(b.Id, "VCC"), netFor(b.Id, "GND"), loadOhms);
                    r.X = 704; r.Y = 120 + loadRow * 112; r.Rotation = 1;
                    blockToDesignator[b.Id] = r.Designator;
                    loadRow++;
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

        private static string TermKey(string blockId, string terminal)
        {
            return blockId + "|" + (terminal ?? "").Trim().ToUpperInvariant();
        }
    }
}
