using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    public enum PowerConnectionStatus
    {
        Open = 0,
        Closed = 1,
        ClosedBrake = 2,
        Conflict = 3,
        Unsupported = 4
    }

    [DataContract]
    public sealed class TerminalRef
    {
        [DataMember(Name = "blockId", Order = 1)] public string BlockId { get; set; }
        [DataMember(Name = "blockType", Order = 2)] public string BlockType { get; set; }
        [DataMember(Name = "blockLabel", EmitDefaultValue = false, Order = 3)] public string BlockLabel { get; set; }
        [DataMember(Name = "terminal", Order = 4)] public string Terminal { get; set; }

        public string DisplayName()
        {
            var name = !string.IsNullOrWhiteSpace(BlockLabel)
                ? BlockLabel
                : (!string.IsNullOrWhiteSpace(BlockType) ? BlockCatalog.Get(BlockType).Name : (BlockId ?? "?"));
            return name + " [" + (Terminal ?? "?") + "]";
        }
    }

    [DataContract]
    public sealed class PowerTopologyIssue
    {
        [DataMember(Name = "code", Order = 1)] public string Code { get; set; }
        [DataMember(Name = "severity", Order = 2)] public string Severity { get; set; }
        [DataMember(Name = "status", Order = 3)] public string Status { get; set; }
        [DataMember(Name = "message", Order = 4)] public string Message { get; set; }
        [DataMember(Name = "terminals", EmitDefaultValue = false, Order = 5)] public List<TerminalRef> Terminals { get; set; }
    }

    [DataContract]
    public sealed class PowerDomainInfo
    {
        [DataMember(Name = "domainId", Order = 1)] public int DomainId { get; set; }
        [DataMember(Name = "status", Order = 2)] public string StatusCode { get; set; }
        [DataMember(Name = "sourceBlockId", EmitDefaultValue = false, Order = 3)] public string SourceBlockId { get; set; }
        [DataMember(Name = "sourceBlockIds", EmitDefaultValue = false, Order = 4)] public List<string> SourceBlockIds { get; set; }
        [DataMember(Name = "openCircuitVoltageV", Order = 5)] public double OpenCircuitVoltageV { get; set; }
        [DataMember(Name = "internalResistanceOhm", Order = 6)] public double InternalResistanceOhm { get; set; }
        [DataMember(Name = "faultReason", EmitDefaultValue = false, Order = 7)] public string FaultReason { get; set; }
        [DataMember(Name = "offendingTerminals", EmitDefaultValue = false, Order = 8)] public List<TerminalRef> OffendingTerminals { get; set; }

        public PowerConnectionStatus Status { get; internal set; }
        internal int PositiveNode { get; set; }
        internal int NegativeNode { get; set; }
        internal double ShuntConductanceSiemens { get; set; }
    }

    [DataContract]
    public sealed class MotorBranchTopology
    {
        [DataMember(Name = "electricalBlockId", Order = 1)] public string ElectricalBlockId { get; set; }
        [DataMember(Name = "blockType", Order = 2)] public string BlockType { get; set; }
        [DataMember(Name = "blockLabel", EmitDefaultValue = false, Order = 3)] public string BlockLabel { get; set; }
        [DataMember(Name = "status", Order = 4)] public string StatusCode { get; set; }
        [DataMember(Name = "domainId", Order = 5)] public int DomainId { get; set; }
        [DataMember(Name = "sourceBlockId", EmitDefaultValue = false, Order = 6)] public string SourceBlockId { get; set; }
        [DataMember(Name = "driverBlockId", EmitDefaultValue = false, Order = 7)] public string DriverBlockId { get; set; }
        [DataMember(Name = "driverChannel", EmitDefaultValue = false, Order = 8)] public string DriverChannel { get; set; }
        [DataMember(Name = "polarity", Order = 9)] public int Polarity { get; set; }
        [DataMember(Name = "seriesResistanceOhm", EmitDefaultValue = false, Order = 10)] public double SeriesResistanceOhm { get; set; }
        [DataMember(Name = "brakeLoopResistanceOhm", EmitDefaultValue = false, Order = 11)] public double? BrakeLoopResistanceOhm { get; set; }
        [DataMember(Name = "reason", EmitDefaultValue = false, Order = 12)] public string Reason { get; set; }
        [DataMember(Name = "offendingTerminals", EmitDefaultValue = false, Order = 13)] public List<TerminalRef> OffendingTerminals { get; set; }

        public PowerConnectionStatus Status { get; internal set; }
        internal int PositiveNode { get; set; }
        internal int NegativeNode { get; set; }
        internal int PassiveLoopGroupId { get; set; }
        internal int PassiveLoopSign { get; set; }
    }

    internal sealed class PassiveLoopGroup
    {
        public int GroupId;
        public int NodeA;
        public int NodeB;
        public double ParallelConductanceSiemens;
    }

    internal sealed class DriverChannelTopology
    {
        public string DriverBlockId;
        public string Channel;
        public int DomainId;
        public string SourceBlockId;
        public PowerConnectionStatus Status;
        public int Out1Node;
        public int Out2Node;
        public string FaultCode;
        public string FaultReason;
        public List<TerminalRef> OffendingTerminals;
    }

    [DataContract]
    public sealed class PowerTopologyReport
    {
        [DataMember(Name = "powerOn", Order = 1)] public bool PowerOn { get; set; }
        [DataMember(Name = "hasBlockingConflict", Order = 2)] public bool HasBlockingConflict { get; set; }
        [DataMember(Name = "domains", Order = 3)] public List<PowerDomainInfo> Domains { get; set; }
        [DataMember(Name = "branches", Order = 4)] public List<MotorBranchTopology> Branches { get; set; }
        [DataMember(Name = "issues", Order = 5)] public List<PowerTopologyIssue> Issues { get; set; }

        internal long TopologyStamp { get; set; }
        internal Dictionary<string, MotorBranchTopology> BranchByBlockId { get; set; }
        internal Dictionary<int, PowerDomainInfo> DomainById { get; set; }
        internal Dictionary<int, PassiveLoopGroup> PassiveLoopById { get; set; }
        internal List<DriverChannelTopology> DriverChannels { get; set; }

        public MotorBranchTopology GetBranch(string electricalBlockId)
        {
            if (string.IsNullOrWhiteSpace(electricalBlockId) || BranchByBlockId == null) return null;
            MotorBranchTopology b;
            return BranchByBlockId.TryGetValue(electricalBlockId, out b) ? b : null;
        }

        public PowerDomainInfo GetDomain(int domainId)
        {
            if (DomainById == null) return null;
            PowerDomainInfo d;
            return DomainById.TryGetValue(domainId, out d) ? d : null;
        }
    }

    /// <summary>
    /// Phase A electrical power-topology analyzer for Forge3D BlockAssemblies.
    /// Reuses BlockCircuitSync terminal/wire-net semantics without ever treating motor windings
    /// or passive loads as ideal wires. Produces order-independent supply domains, per-actuator
    /// branch status (open / closed / closed_brake / conflict / unsupported), polarity, and
    /// terminal-pinpointed diagnostics.
    /// </summary>
    public static class BlockPowerTopology
    {
        public static string StatusToCode(PowerConnectionStatus status)
        {
            switch (status)
            {
                case PowerConnectionStatus.Closed: return "closed";
                case PowerConnectionStatus.ClosedBrake: return "closed_brake";
                case PowerConnectionStatus.Conflict: return "conflict";
                case PowerConnectionStatus.Unsupported: return "unsupported";
                default: return "open";
            }
        }

        public static bool IsPowerSource(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return false;
            return type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "bench_source", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSwitch(string type)
        {
            return string.Equals(type, "switch_toggle", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsFuse(string type)
        {
            return string.Equals(type, "fuse_breaker", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsMosfet(string type)
        {
            return string.Equals(type, "power_mosfet", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsTriggerSwitchSensor(string type)
        {
            return string.Equals(type, "sensor_bumper", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "sensor_limit", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsDriver(string type)
        {
            return string.Equals(type, "driver_tb6612", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "driver_hbridge", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsMotorLoad(string type)
        {
            return string.Equals(type, "bench_motor", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "wheel_65", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "wheel_90", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "dc_motor_tt", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "linear_actuator", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsServoLoad(string type)
        {
            return string.Equals(type, "hinge_servo", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "stepper_motor", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsPassiveResistor(string type)
        {
            return string.Equals(type, "bench_resistor", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsNonlinearBenchPart(string type)
        {
            return string.Equals(type, "bench_diode", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "bench_capacitor", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "bench_inductor", StringComparison.OrdinalIgnoreCase);
        }

        public static void ResolveSourceParams(BlockInstance source, out double voltageV, out double internalResistanceOhm)
        {
            voltageV = 0.0;
            internalResistanceOhm = 0.30;
            if (source == null) return;
            if (string.Equals(source.Type, "battery_3s", StringComparison.OrdinalIgnoreCase))
            {
                voltageV = Math.Max(0.0, MechanicalPhysicsCalculator.GetParam(source, "voltageV", 11.1));
                internalResistanceOhm = Math.Max(0.01, MechanicalPhysicsCalculator.GetParam(source, "internalResistanceOhm", 0.30));
            }
            else if (string.Equals(source.Type, "battery_2s", StringComparison.OrdinalIgnoreCase))
            {
                voltageV = Math.Max(0.0, MechanicalPhysicsCalculator.GetParam(source, "voltageV", 7.4));
                internalResistanceOhm = Math.Max(0.01, MechanicalPhysicsCalculator.GetParam(source, "internalResistanceOhm", 0.25));
            }
            else if (string.Equals(source.Type, "bench_source", StringComparison.OrdinalIgnoreCase))
            {
                voltageV = Math.Max(0.0, MechanicalPhysicsCalculator.GetParam(source, "voltageV", 5.0));
                internalResistanceOhm = Math.Max(0.0, MechanicalPhysicsCalculator.GetParam(source, "internalResistanceOhm", 0.0));
            }
        }

        /// <summary>
        /// Zero-allocation fast fingerprint over assembly electrical state + powerOn so physics stepping
        /// detects wire, block, parameter, or switch edits without rebuilding topology every 2 ms step.
        /// </summary>
        public static long ComputeTopologyStamp(BlockAssembly assembly, bool powerOn)
        {
            unchecked
            {
                long h = powerOn ? 1469598103934665603L : -3750763034362895579L;
                if (assembly == null) return h;

                var insts = assembly.Instances;
                if (insts != null)
                {
                    h = Mix(h, insts.Count);
                    long instSum = 0;
                    for (var i = 0; i < insts.Count; i++)
                    {
                        var b = insts[i];
                        if (b == null) continue;
                        long bh = HashStr(b.Id);
                        bh = Mix(bh, HashStr(b.Type));
                        if (b.Params != null && b.Params.Count > 0)
                        {
                            bh = Mix(bh, b.Params.Count);
                            if (IsPowerSource(b.Type))
                            {
                                bh = MixDouble(bh, MechanicalPhysicsCalculator.GetParam(b, "voltageV", double.NaN));
                                bh = MixDouble(bh, MechanicalPhysicsCalculator.GetParam(b, "internalResistanceOhm", double.NaN));
                            }
                            else if (IsSwitch(b.Type))
                            {
                                bh = MixDouble(bh, MechanicalPhysicsCalculator.GetParam(b, "closed", 1.0));
                            }
                            else if (IsPassiveResistor(b.Type))
                            {
                                bh = MixDouble(bh, MechanicalPhysicsCalculator.GetParam(b, "resistanceOhm", 1000.0));
                            }
                            else if (IsMotorLoad(b.Type) || string.Equals(b.Type, "wheel_hub_65", StringComparison.OrdinalIgnoreCase))
                            {
                                bh = MixDouble(bh, MechanicalPhysicsCalculator.GetParam(b, "armatureResistanceOhm", double.NaN));
                                bh = MixDouble(bh, MechanicalPhysicsCalculator.GetParam(b, "gearRatio", double.NaN));
                                bh = MixDouble(bh, MechanicalPhysicsCalculator.GetParam(b, "ke", double.NaN));
                                bh = MixDouble(bh, MechanicalPhysicsCalculator.GetParam(b, "kt", double.NaN));
                                bh = MixDouble(bh, MechanicalPhysicsCalculator.GetParam(b, "efficiency", double.NaN));
                                bh = MixDouble(bh, MechanicalPhysicsCalculator.GetParam(b, "loadTorqueNm", double.NaN));
                                bh = MixDouble(bh, MechanicalPhysicsCalculator.GetParam(b, "maxTorqueNm", double.NaN));
                            }
                        }
                        instSum += bh;
                    }
                    h = Mix(h, instSum);
                }

                var wires = assembly.Wires;
                if (wires != null)
                {
                    h = Mix(h, wires.Count);
                    long wireSum = 0;
                    for (var i = 0; i < wires.Count; i++)
                    {
                        var w = wires[i];
                        if (w == null) continue;
                        long a = Mix(HashStr(w.FromBlockId), HashStr(w.FromTerminal));
                        long b = Mix(HashStr(w.ToBlockId), HashStr(w.ToTerminal));
                        // Undirected wire hash
                        wireSum += (a + b) ^ (a * b);
                    }
                    h = Mix(h, wireSum);
                }
                return h;
            }
        }

        private static long Mix(long h, long v)
        {
            unchecked
            {
                h ^= v;
                h *= 1099511628211L;
                return h;
            }
        }

        private static long MixDouble(long h, double d)
        {
            return Mix(h, double.IsNaN(d) ? 0L : BitConverter.DoubleToInt64Bits(d));
        }

        private static long HashStr(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0L;
            unchecked
            {
                long h = 2166136261L;
                for (var i = 0; i < s.Length; i++)
                {
                    var c = s[i];
                    if (c >= 'A' && c <= 'Z') c = (char)(c + 32);
                    h = (h ^ c) * 16777619L;
                }
                return h;
            }
        }

        public static PowerTopologyReport Analyze(BlockAssembly assembly, bool powerOn)
        {
            var report = new PowerTopologyReport
            {
                PowerOn = powerOn,
                TopologyStamp = ComputeTopologyStamp(assembly, powerOn),
                Domains = new List<PowerDomainInfo>(),
                Branches = new List<MotorBranchTopology>(),
                Issues = new List<PowerTopologyIssue>(),
                BranchByBlockId = new Dictionary<string, MotorBranchTopology>(StringComparer.OrdinalIgnoreCase),
                DomainById = new Dictionary<int, PowerDomainInfo>(),
                PassiveLoopById = new Dictionary<int, PassiveLoopGroup>(),
                DriverChannels = new List<DriverChannelTopology>()
            };

            if (assembly == null || assembly.Instances == null || assembly.Instances.Count == 0)
                return report;

            // Canonical ID-sorted ordering ensures complete invariance to Instances / Wires list ordering.
            var instances = assembly.Instances
                .Where(b => b != null)
                .OrderBy(b => b.Id ?? "", StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Step 1: Build wire nets (reusing BlockCircuitSync semantics) and conductive super-nodes
            // (wires + closed switches ONLY; never motor windings, resistors, batteries, or drivers).
            var condUF = BlockCircuitSync.BuildWireNetMap(assembly);
            var wiredTerminals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var wires = assembly.Wires ?? new List<BlockWire>();
            foreach (var w in wires)
            {
                if (w == null) continue;
                wiredTerminals.Add(BlockCircuitSync.TermKey(w.FromBlockId, w.FromTerminal));
                wiredTerminals.Add(BlockCircuitSync.TermKey(w.ToBlockId, w.ToTerminal));
            }

            var switches = instances.Where(b => IsSwitch(b.Type)).ToList();
            var openSwitches = new List<BlockInstance>();
            foreach (var sw in switches)
            {
                var swParamClosed = MechanicalPhysicsCalculator.GetParam(sw, "closed", 1.0) > 0.5;
                var swClosed = powerOn && swParamClosed;
                if (swClosed)
                    condUF.Union(BlockCircuitSync.TermKey(sw.Id, "IN"), BlockCircuitSync.TermKey(sw.Id, "OUT"));
                else
                    openSwitches.Add(sw);
            }

            // Fuse breakers conduct IN<->OUT when intact (tripping is enforced dynamically per 2ms step by ClosedLoopFeedback).
            foreach (var fuse in instances.Where(b => IsFuse(b.Type)))
            {
                if (MechanicalPhysicsCalculator.GetParam(fuse, "tripped", 0.0) < 0.5)
                    condUF.Union(BlockCircuitSync.TermKey(fuse.Id, "IN"), BlockCircuitSync.TermKey(fuse.Id, "OUT"));
            }

            // Power MOSFETs conduct D<->S in the base conductive graph when not explicitly forced off;
            // dynamic gate voltage / sensor / channel switching and Rds_on are enforced in ClosedLoopFeedback.
            foreach (var mos in instances.Where(b => IsMosfet(b.Type)))
            {
                if (MechanicalPhysicsCalculator.GetParam(mos, "forcedOff", 0.0) < 0.5)
                    condUF.Union(BlockCircuitSync.TermKey(mos.Id, "D"), BlockCircuitSync.TermKey(mos.Id, "S"));
            }

            // 3D bumper and limit switches conduct COM<->NC by default (normally closed);
            // when physically triggered in 3D, ClosedLoopFeedback dynamically opens downstream branches.
            foreach (var sens in instances.Where(b => IsTriggerSwitchSensor(b.Type)))
            {
                condUF.Union(BlockCircuitSync.TermKey(sens.Id, "COM"), BlockCircuitSync.TermKey(sens.Id, "NC"));
            }

            // Assign canonical integer conductive node IDs
            var allTermKeys = new List<string>();
            foreach (var b in instances)
            {
                var def = BlockCatalog.Get(b.Type);
                if (def.Terminals == null) continue;
                foreach (var t in def.Terminals)
                    allTermKeys.Add(BlockCircuitSync.TermKey(b.Id, t));
            }
            allTermKeys.Sort(StringComparer.OrdinalIgnoreCase);

            var rootToNodeId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var nextNodeId = 0;
            Func<string, string, int> condNode = (blockId, term) =>
            {
                var root = condUF.FindTerminal(blockId, term);
                int id;
                if (!rootToNodeId.TryGetValue(root, out id))
                {
                    id = nextNodeId++;
                    rootToNodeId[root] = id;
                }
                return id;
            };
            foreach (var tk in allTermKeys)
            {
                var root = condUF.Find(tk);
                if (!rootToNodeId.ContainsKey(root))
                    rootToNodeId[root] = nextNodeId++;
            }

            Func<BlockInstance, string, TerminalRef> makeRef = (b, term) => new TerminalRef
            {
                BlockId = b.Id,
                BlockType = b.Type,
                BlockLabel = !string.IsNullOrWhiteSpace(b.Label) ? b.Label : BlockCatalog.Get(b.Type).Name,
                Terminal = term
            };

            // Collect categorized electrical blocks
            var sources = instances.Where(b => IsPowerSource(b.Type)).ToList();
            var drivers = instances.Where(b => IsDriver(b.Type)).ToList();
            var motors = instances.Where(b => IsMotorLoad(b.Type)).ToList();
            var servos = instances.Where(b => IsServoLoad(b.Type)).ToList();
            var resistors = instances.Where(b => IsPassiveResistor(b.Type)).ToList();
            var nonlinears = instances.Where(b => IsNonlinearBenchPart(b.Type)).ToList();

            // Step 2: Build electrical component graph over conductive nodes to separate independent supply domains.
            // Only sources with at least one wire attached join the electrical network; unwired spare batteries stay isolated.
            var compAdj = new Dictionary<int, List<int>>();
            Action<int, int> addCompEdge = (u, v) =>
            {
                List<int> lu;
                if (!compAdj.TryGetValue(u, out lu)) compAdj[u] = lu = new List<int>();
                lu.Add(v);
                List<int> lv;
                if (!compAdj.TryGetValue(v, out lv)) compAdj[v] = lv = new List<int>();
                lv.Add(u);
            };

            var wiredSources = new List<BlockInstance>();
            foreach (var src in sources)
            {
                var hasWire = wiredTerminals.Contains(BlockCircuitSync.TermKey(src.Id, "+")) ||
                              wiredTerminals.Contains(BlockCircuitSync.TermKey(src.Id, "-"));
                if (!hasWire) continue;
                wiredSources.Add(src);
                addCompEdge(condNode(src.Id, "+"), condNode(src.Id, "-"));
            }
            foreach (var drv in drivers)
            {
                if (wiredTerminals.Contains(BlockCircuitSync.TermKey(drv.Id, "VM")) ||
                    wiredTerminals.Contains(BlockCircuitSync.TermKey(drv.Id, "GND")))
                    addCompEdge(condNode(drv.Id, "VM"), condNode(drv.Id, "GND"));
            }
            foreach (var r in resistors)
                addCompEdge(condNode(r.Id, "1"), condNode(r.Id, "2"));
            foreach (var m in motors)
                addCompEdge(condNode(m.Id, "M+"), condNode(m.Id, "M-"));
            foreach (var s in servos)
                addCompEdge(condNode(s.Id, "VCC"), condNode(s.Id, "GND"));
            foreach (var nl in nonlinears)
            {
                var def = BlockCatalog.Get(nl.Type);
                if (def.Terminals != null && def.Terminals.Length >= 2)
                    addCompEdge(condNode(nl.Id, def.Terminals[0]), condNode(nl.Id, def.Terminals[1]));
            }

            // Connected components over conductive nodes
            var nodeToComp = new Dictionary<int, int>();
            var compId = 0;
            for (var n = 0; n < nextNodeId; n++)
            {
                if (nodeToComp.ContainsKey(n)) continue;
                var q = new Queue<int>();
                q.Enqueue(n);
                nodeToComp[n] = compId;
                while (q.Count > 0)
                {
                    var cur = q.Dequeue();
                    List<int> nbrs;
                    if (!compAdj.TryGetValue(cur, out nbrs)) continue;
                    for (var i = 0; i < nbrs.Count; i++)
                    {
                        var nxt = nbrs[i];
                        if (nodeToComp.ContainsKey(nxt)) continue;
                        nodeToComp[nxt] = compId;
                        q.Enqueue(nxt);
                    }
                }
                compId++;
            }

            // Group wired sources by connected electrical component
            var sourcesByComp = new Dictionary<int, List<BlockInstance>>();
            foreach (var src in wiredSources)
            {
                var cid = nodeToComp[condNode(src.Id, "+")];
                List<BlockInstance> list;
                if (!sourcesByComp.TryGetValue(cid, out list))
                    sourcesByComp[cid] = list = new List<BlockInstance>();
                list.Add(src);
            }

            // Step 3: Validate each supply domain (order-independent)
            var nodeToDomain = new Dictionary<int, PowerDomainInfo>();
            var compToDomain = new Dictionary<int, PowerDomainInfo>();
            var orderedComps = sourcesByComp
                .OrderBy(kv => kv.Value.Min(s => s.Id), StringComparer.OrdinalIgnoreCase)
                .ToList();

            var nextDomainId = 0;
            foreach (var kv in orderedComps)
            {
                var cid = kv.Key;
                var domSources = kv.Value.OrderBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ToList();
                var dom = new PowerDomainInfo
                {
                    DomainId = nextDomainId++,
                    SourceBlockIds = domSources.Select(s => s.Id).ToList(),
                    OffendingTerminals = new List<TerminalRef>(),
                    PositiveNode = -1,
                    NegativeNode = -1
                };

                // 3a. Direct short circuit on any source in this domain?
                var shortedSources = domSources
                    .Where(s => condNode(s.Id, "+") == condNode(s.Id, "-"))
                    .ToList();
                if (shortedSources.Count > 0)
                {
                    dom.Status = PowerConnectionStatus.Conflict;
                    dom.StatusCode = StatusToCode(dom.Status);
                    dom.SourceBlockId = shortedSources[0].Id;
                    foreach (var ss in shortedSources)
                    {
                        dom.OffendingTerminals.Add(makeRef(ss, "+"));
                        dom.OffendingTerminals.Add(makeRef(ss, "-"));
                    }
                    dom.FaultReason = "检测到电源正负极理想短接（" +
                        string.Join("、", shortedSources.Select(s => makeRef(s, "+").DisplayName() + " ↔ " + makeRef(s, "-").DisplayName())) +
                        "），已停止该供电域求解。";
                    report.HasBlockingConflict = true;
                    report.Issues.Add(new PowerTopologyIssue
                    {
                        Code = "short_circuit",
                        Severity = "error",
                        Status = dom.StatusCode,
                        Message = dom.FaultReason,
                        Terminals = new List<TerminalRef>(dom.OffendingTerminals)
                    });
                }
                // 3b. Multiple power sources in the same electrical domain (unsupported parallel / multi-source)
                else if (domSources.Count > 1)
                {
                    dom.Status = PowerConnectionStatus.Unsupported;
                    dom.StatusCode = StatusToCode(dom.Status);
                    foreach (var s in domSources)
                    {
                        dom.OffendingTerminals.Add(makeRef(s, "+"));
                        dom.OffendingTerminals.Add(makeRef(s, "-"));
                    }
                    var isDirectParallel = false;
                    for (var i = 0; i < domSources.Count && !isDirectParallel; i++)
                    {
                        var pi = condNode(domSources[i].Id, "+");
                        var ni = condNode(domSources[i].Id, "-");
                        for (var j = i + 1; j < domSources.Count; j++)
                        {
                            var pj = condNode(domSources[j].Id, "+");
                            var nj = condNode(domSources[j].Id, "-");
                            if ((pi == pj && ni == nj) || (pi == nj && ni == pj) || pi == pj)
                            {
                                isDirectParallel = true;
                                break;
                            }
                        }
                    }
                    dom.FaultReason = isDirectParallel
                        ? "检测到未支持的并联电源拓扑（" + domSources.Count + " 块电源接入同一供电母线），已停止该供电域求解；当前模型不支持并联电源，不会静默借用第一块电池。"
                        : "检测到同一电气网络内存在 " + domSources.Count + " 块电源，当前实时耦合器仅支持单电源独立供电域，已停止该供电域求解。";
                    report.HasBlockingConflict = true;
                    report.Issues.Add(new PowerTopologyIssue
                    {
                        Code = "unsupported_parallel_supply",
                        Severity = "error",
                        Status = dom.StatusCode,
                        Message = dom.FaultReason,
                        Terminals = new List<TerminalRef>(dom.OffendingTerminals)
                    });
                }
                else
                {
                    var src = domSources[0];
                    double vOc, rInt;
                    ResolveSourceParams(src, out vOc, out rInt);
                    dom.SourceBlockId = src.Id;
                    dom.OpenCircuitVoltageV = vOc;
                    dom.InternalResistanceOhm = rInt;
                    dom.PositiveNode = condNode(src.Id, "+");
                    dom.NegativeNode = condNode(src.Id, "-");

                    if (!powerOn)
                    {
                        // Global main power OFF disables supply domains even if no switch_toggle is in series.
                        dom.Status = PowerConnectionStatus.Open;
                        dom.StatusCode = StatusToCode(dom.Status);
                        dom.FaultReason = "主电源已关闭，供电域未输出电压。";
                    }
                    else if (vOc <= 0.0)
                    {
                        dom.Status = PowerConnectionStatus.Open;
                        dom.StatusCode = StatusToCode(dom.Status);
                        dom.FaultReason = "电源开路电压为 0 V。";
                    }
                    else
                    {
                        dom.Status = PowerConnectionStatus.Closed;
                        dom.StatusCode = StatusToCode(dom.Status);
                    }
                }

                report.Domains.Add(dom);
                report.DomainById[dom.DomainId] = dom;
                compToDomain[cid] = dom;
            }

            // Map every conductive node in a domain's component to that domain
            for (var n = 0; n < nextNodeId; n++)
            {
                int cid;
                PowerDomainInfo dom;
                if (nodeToComp.TryGetValue(n, out cid) && compToDomain.TryGetValue(cid, out dom))
                    nodeToDomain[n] = dom;
            }

            // Accumulate passive shunt bench_resistors placed directly across a closed domain's rails
            foreach (var r in resistors)
            {
                var n1 = condNode(r.Id, "1");
                var n2 = condNode(r.Id, "2");
                if (n1 == n2) continue;
                PowerDomainInfo dom;
                if (nodeToDomain.TryGetValue(n1, out dom) && dom.Status == PowerConnectionStatus.Closed)
                {
                    if ((n1 == dom.PositiveNode && n2 == dom.NegativeNode) ||
                        (n1 == dom.NegativeNode && n2 == dom.PositiveNode))
                    {
                        var ohms = Math.Max(0.01, MechanicalPhysicsCalculator.GetParam(r, "resistanceOhm", 1000.0));
                        dom.ShuntConductanceSiemens += 1.0 / ohms;
                    }
                }
            }

            // Step 4: Resolve driver_tb6612 modules and their A/B output channels
            var driverChannels = new List<DriverChannelTopology>();
            foreach (var drv in drivers)
            {
                var nVm = condNode(drv.Id, "VM");
                var nGnd = condNode(drv.Id, "GND");
                var vmWired = wiredTerminals.Contains(BlockCircuitSync.TermKey(drv.Id, "VM"));
                var gndWired = wiredTerminals.Contains(BlockCircuitSync.TermKey(drv.Id, "GND"));

                var drvStatus = PowerConnectionStatus.Open;
                var drvDomainId = -1;
                string drvSourceId = null;
                string drvFaultCode = "driver_unpowered";
                string drvFaultReason = "TB6612 驱动板未得电（请检查 VM 与 GND 供电回路）。";
                var drvFaultTerms = new List<TerminalRef>();
                if (!vmWired) drvFaultTerms.Add(makeRef(drv, "VM"));
                if (!gndWired) drvFaultTerms.Add(makeRef(drv, "GND"));
                if (drvFaultTerms.Count == 0)
                {
                    drvFaultTerms.Add(makeRef(drv, "VM"));
                    drvFaultTerms.Add(makeRef(drv, "GND"));
                }

                PowerDomainInfo domVm = null, domGnd = null;
                nodeToDomain.TryGetValue(nVm, out domVm);
                nodeToDomain.TryGetValue(nGnd, out domGnd);

                if ((vmWired || gndWired) && nVm == nGnd)
                {
                    drvStatus = PowerConnectionStatus.Conflict;
                    drvFaultCode = "driver_power_short";
                    drvFaultReason = "TB6612 驱动板 VM 与 GND 短接，已停止输出。";
                    drvFaultTerms = new List<TerminalRef> { makeRef(drv, "VM"), makeRef(drv, "GND") };
                    report.HasBlockingConflict = true;
                    report.Issues.Add(new PowerTopologyIssue
                    {
                        Code = drvFaultCode,
                        Severity = "error",
                        Status = StatusToCode(drvStatus),
                        Message = drvFaultReason,
                        Terminals = new List<TerminalRef>(drvFaultTerms)
                    });
                }
                else if (domVm != null && (domVm.Status == PowerConnectionStatus.Conflict || domVm.Status == PowerConnectionStatus.Unsupported))
                {
                    drvStatus = domVm.Status;
                    drvDomainId = domVm.DomainId;
                    drvFaultCode = domVm.Status == PowerConnectionStatus.Conflict ? "short_circuit" : "unsupported_parallel_supply";
                    drvFaultReason = domVm.FaultReason;
                    drvFaultTerms = new List<TerminalRef>(domVm.OffendingTerminals);
                }
                else if (domGnd != null && (domGnd.Status == PowerConnectionStatus.Conflict || domGnd.Status == PowerConnectionStatus.Unsupported))
                {
                    drvStatus = domGnd.Status;
                    drvDomainId = domGnd.DomainId;
                    drvFaultCode = domGnd.Status == PowerConnectionStatus.Conflict ? "short_circuit" : "unsupported_parallel_supply";
                    drvFaultReason = domGnd.FaultReason;
                    drvFaultTerms = new List<TerminalRef>(domGnd.OffendingTerminals);
                }
                else if (domVm != null && domVm == domGnd && domVm.Status == PowerConnectionStatus.Closed)
                {
                    if (nVm == domVm.PositiveNode && nGnd == domVm.NegativeNode)
                    {
                        drvStatus = PowerConnectionStatus.Closed;
                        drvDomainId = domVm.DomainId;
                        drvSourceId = domVm.SourceBlockId;
                        drvFaultCode = null;
                        drvFaultReason = null;
                        drvFaultTerms = new List<TerminalRef>();
                    }
                    else if (nVm == domVm.NegativeNode && nGnd == domVm.PositiveNode)
                    {
                        drvStatus = PowerConnectionStatus.Conflict;
                        drvDomainId = domVm.DomainId;
                        drvFaultCode = "driver_reverse_polarity";
                        drvFaultReason = "TB6612 驱动板 VM/GND 电源极性反接，已停止输出。";
                        drvFaultTerms = new List<TerminalRef> { makeRef(drv, "VM"), makeRef(drv, "GND") };
                        report.HasBlockingConflict = true;
                        report.Issues.Add(new PowerTopologyIssue
                        {
                            Code = drvFaultCode,
                            Severity = "error",
                            Status = StatusToCode(drvStatus),
                            Message = drvFaultReason,
                            Terminals = new List<TerminalRef>(drvFaultTerms)
                        });
                    }
                }

                var channelDefs = string.Equals(drv.Type, "driver_hbridge", StringComparison.OrdinalIgnoreCase)
                    ? new[] { new[] { "H", "OUT1", "OUT2" } }
                    : new[] { new[] { "A", "A1", "A2" }, new[] { "B", "B1", "B2" } };
                foreach (var cd in channelDefs)
                {
                    var chName = cd[0];
                    var t1 = cd[1];
                    var t2 = cd[2];
                    var n1 = condNode(drv.Id, t1);
                    var n2 = condNode(drv.Id, t2);
                    var chStatus = drvStatus;
                    var chCode = drvFaultCode;
                    var chReason = drvFaultReason;
                    var chTerms = new List<TerminalRef>(drvFaultTerms);

                    if (n1 == n2 && (wiredTerminals.Contains(BlockCircuitSync.TermKey(drv.Id, t1)) ||
                                     wiredTerminals.Contains(BlockCircuitSync.TermKey(drv.Id, t2))))
                    {
                        chStatus = PowerConnectionStatus.Conflict;
                        chCode = "driver_output_short";
                        chReason = "TB6612 驱动板通道 " + chName + " 输出端 " + t1 + "/" + t2 + " 短接，已停止该通道驱动。";
                        chTerms = new List<TerminalRef> { makeRef(drv, t1), makeRef(drv, t2) };
                        report.HasBlockingConflict = true;
                        report.Issues.Add(new PowerTopologyIssue
                        {
                            Code = chCode,
                            Severity = "error",
                            Status = StatusToCode(chStatus),
                            Message = chReason,
                            Terminals = new List<TerminalRef>(chTerms)
                        });
                    }

                    driverChannels.Add(new DriverChannelTopology
                    {
                        DriverBlockId = drv.Id,
                        Channel = chName,
                        DomainId = drvDomainId,
                        SourceBlockId = drvSourceId,
                        Status = chStatus,
                        Out1Node = n1,
                        Out2Node = n2,
                        FaultCode = chCode,
                        FaultReason = chReason,
                        OffendingTerminals = chTerms
                    });
                }
            }
            report.DriverChannels = driverChannels;

            // Build pure passive resistor adjacency (strictly bench_resistor ONLY; NEVER motors or sources)
            var resistorAdj = new Dictionary<int, List<Tuple<int, double>>>();
            foreach (var r in resistors)
            {
                var n1 = condNode(r.Id, "1");
                var n2 = condNode(r.Id, "2");
                if (n1 == n2) continue;
                var ohms = Math.Max(0.01, MechanicalPhysicsCalculator.GetParam(r, "resistanceOhm", 1000.0));
                List<Tuple<int, double>> l1, l2;
                if (!resistorAdj.TryGetValue(n1, out l1)) resistorAdj[n1] = l1 = new List<Tuple<int, double>>();
                if (!resistorAdj.TryGetValue(n2, out l2)) resistorAdj[n2] = l2 = new List<Tuple<int, double>>();
                l1.Add(Tuple.Create(n2, ohms));
                l2.Add(Tuple.Create(n1, ohms));
            }

            // Build closed-switch hypothetical conductive map (only used to explain "switch_open" diagnostics cleanly!)
            BlockCircuitSync.BlockWireNetMap allClosedUF = null;
            if (openSwitches.Count > 0)
            {
                allClosedUF = BlockCircuitSync.BuildWireNetMap(assembly);
                foreach (var sw in switches)
                    allClosedUF.Union(BlockCircuitSync.TermKey(sw.Id, "IN"), BlockCircuitSync.TermKey(sw.Id, "OUT"));
            }

            // Step 5: Resolve every motor / linear actuator branch
            var unpoweredMotors = new List<MotorBranchTopology>();
            foreach (var m in motors)
            {
                var nMp = condNode(m.Id, "M+");
                var nMm = condNode(m.Id, "M-");
                var mpWired = wiredTerminals.Contains(BlockCircuitSync.TermKey(m.Id, "M+"));
                var mmWired = wiredTerminals.Contains(BlockCircuitSync.TermKey(m.Id, "M-"));
                var label = !string.IsNullOrWhiteSpace(m.Label) ? m.Label : BlockCatalog.Get(m.Type).Name;

                var branch = new MotorBranchTopology
                {
                    ElectricalBlockId = m.Id,
                    BlockType = m.Type,
                    BlockLabel = label,
                    Status = PowerConnectionStatus.Open,
                    StatusCode = "open",
                    DomainId = -1,
                    Polarity = 0,
                    PositiveNode = nMp,
                    NegativeNode = nMm,
                    BrakeLoopResistanceOhm = null,
                    PassiveLoopGroupId = -1,
                    PassiveLoopSign = 1,
                    OffendingTerminals = new List<TerminalRef>()
                };

                // 5a. Check TB6612 driver channel attachment
                var matchedChannels = new List<Tuple<DriverChannelTopology, int>>();
                foreach (var ch in driverChannels)
                {
                    if (ch.Out1Node == ch.Out2Node)
                    {
                        // Channel outputs are shorted together; check if this motor sits on that shorted node
                        if ((mpWired || mmWired) && (nMp == ch.Out1Node || nMm == ch.Out1Node))
                            matchedChannels.Add(Tuple.Create(ch, 0));
                    }
                    else if (nMp == ch.Out1Node && nMm == ch.Out2Node)
                    {
                        matchedChannels.Add(Tuple.Create(ch, 1));
                    }
                    else if (nMp == ch.Out2Node && nMm == ch.Out1Node)
                    {
                        matchedChannels.Add(Tuple.Create(ch, -1));
                    }
                }

                if (matchedChannels.Count > 1)
                {
                    branch.Status = PowerConnectionStatus.Conflict;
                    branch.Reason = label + " 同时接入多个驱动输出通道，存在输出冲突。";
                    branch.OffendingTerminals.Add(makeRef(m, "M+"));
                    branch.OffendingTerminals.Add(makeRef(m, "M-"));
                    report.HasBlockingConflict = true;
                    report.Issues.Add(new PowerTopologyIssue
                    {
                        Code = "motor_driver_conflict",
                        Severity = "error",
                        Status = "conflict",
                        Message = branch.Reason,
                        Terminals = new List<TerminalRef>(branch.OffendingTerminals)
                    });
                }
                else if (matchedChannels.Count == 1)
                {
                    var ch = matchedChannels[0].Item1;
                    var pol = matchedChannels[0].Item2;
                    branch.DriverBlockId = ch.DriverBlockId;
                    branch.DriverChannel = ch.Channel;
                    branch.DomainId = ch.DomainId;
                    branch.SourceBlockId = ch.SourceBlockId;
                    branch.Status = ch.Status;
                    branch.Polarity = ch.Status == PowerConnectionStatus.Closed ? pol : 0;
                    branch.Reason = ch.FaultReason;
                    if (ch.OffendingTerminals != null) branch.OffendingTerminals.AddRange(ch.OffendingTerminals);
                    if (ch.Status == PowerConnectionStatus.Open)
                    {
                        report.Issues.Add(new PowerTopologyIssue
                        {
                            Code = ch.FaultCode ?? "driver_unpowered",
                            Severity = "warning",
                            Status = "open",
                            Message = label + "：" + (ch.FaultReason ?? "驱动板未得电。"),
                            Terminals = new List<TerminalRef>(branch.OffendingTerminals)
                        });
                    }
                }
                else
                {
                    // 5b. Check if motor touches a Conflict or Unsupported supply domain
                    PowerDomainInfo domP = null, domM = null;
                    nodeToDomain.TryGetValue(nMp, out domP);
                    nodeToDomain.TryGetValue(nMm, out domM);
                    var faultDom = (domP != null && (domP.Status == PowerConnectionStatus.Conflict || domP.Status == PowerConnectionStatus.Unsupported))
                        ? domP
                        : ((domM != null && (domM.Status == PowerConnectionStatus.Conflict || domM.Status == PowerConnectionStatus.Unsupported)) ? domM : null);

                    if (faultDom != null)
                    {
                        branch.Status = faultDom.Status;
                        branch.DomainId = faultDom.DomainId;
                        branch.Reason = faultDom.FaultReason;
                        branch.OffendingTerminals.AddRange(faultDom.OffendingTerminals);
                    }
                    // 5c. Check direct rail connection to a Closed supply domain (NO motor-winding traversal!)
                    else if (domP != null && domP == domM && domP.Status == PowerConnectionStatus.Closed &&
                             ((nMp == domP.PositiveNode && nMm == domP.NegativeNode) ||
                              (nMp == domP.NegativeNode && nMm == domP.PositiveNode)))
                    {
                        branch.Status = PowerConnectionStatus.Closed;
                        branch.DomainId = domP.DomainId;
                        branch.SourceBlockId = domP.SourceBlockId;
                        branch.Polarity = (nMp == domP.PositiveNode) ? 1 : -1;
                        branch.SeriesResistanceOhm = 0.0;
                    }
                    // 5d. Check single-series linear bench_resistor chain to a Closed supply domain
                    else if (domP != null && domP == domM && domP.Status == PowerConnectionStatus.Closed &&
                             TryFindSeriesResistorRailMatch(nMp, nMm, domP.PositiveNode, domP.NegativeNode, resistorAdj, branch))
                    {
                        branch.Status = PowerConnectionStatus.Closed;
                        branch.DomainId = domP.DomainId;
                        branch.SourceBlockId = domP.SourceBlockId;
                    }
                    // 5e. Check motor terminals directly shorted together (nMp == nMm): passive closed braking loop!
                    else if (nMp == nMm)
                    {
                        branch.Status = PowerConnectionStatus.ClosedBrake;
                        branch.BrakeLoopResistanceOhm = 0.0;
                        branch.Reason = label + " 的 M+ 与 M- 端子短接，无外部驱动电压，处于闭合制动通路（反电动势阻尼）。";
                        branch.OffendingTerminals.Add(makeRef(m, "M+"));
                        branch.OffendingTerminals.Add(makeRef(m, "M-"));
                        report.Issues.Add(new PowerTopologyIssue
                        {
                            Code = "motor_closed_brake",
                            Severity = "warning",
                            Status = "closed_brake",
                            Message = branch.Reason,
                            Terminals = new List<TerminalRef>(branch.OffendingTerminals)
                        });
                    }
                    else
                    {
                        // 5f. Check pure passive bench_resistor braking path across M+ and M- (no active source in path)
                        double rBrake;
                        if (TryFindPureResistorSeriesPath(nMp, nMm, resistorAdj, out rBrake))
                        {
                            branch.Status = PowerConnectionStatus.ClosedBrake;
                            branch.BrakeLoopResistanceOhm = rBrake;
                            branch.Reason = label + " 经 " + rBrake.ToString("0.##", CultureInfo.InvariantCulture) + " Ω 被动电阻形成闭合制动通路。";
                        }
                        // 5g. Check if motor lies on an unsupported series-motor or nonlinear powered path across a closed domain
                        else if (domP != null && domP == domM && domP.Status == PowerConnectionStatus.Closed &&
                                 IsOnUnsupportedPoweredPath(m, nMp, nMm, domP, motors, resistors, nonlinears, condNode))
                        {
                            branch.Status = PowerConnectionStatus.Unsupported;
                            branch.DomainId = domP.DomainId;
                            branch.Reason = label + " 处于串联电机或非线性器件供电路径，当前实时耦合器仅支持单电源并联或 TB6612 驱动板支路，已停止主动驱动。";
                            branch.OffendingTerminals.Add(makeRef(m, "M+"));
                            branch.OffendingTerminals.Add(makeRef(m, "M-"));
                            report.HasBlockingConflict = true;
                            report.Issues.Add(new PowerTopologyIssue
                            {
                                Code = "unsupported_branch_topology",
                                Severity = "error",
                                Status = "unsupported",
                                Message = branch.Reason,
                                Terminals = new List<TerminalRef>(branch.OffendingTerminals)
                            });
                        }
                        else
                        {
                            // 5h. Open circuit: diagnose exact missing terminal or open switch
                            branch.Status = PowerConnectionStatus.Open;
                            DiagnoseOpenMotor(branch, m, label, mpWired, mmWired, nMp, nMm,
                                sources, drivers, openSwitches, driverChannels, allClosedUF, nodeToDomain, makeRef, report);
                            unpoweredMotors.Add(branch);
                        }
                    }
                }

                branch.StatusCode = StatusToCode(branch.Status);
                report.Branches.Add(branch);
                report.BranchByBlockId[branch.ElectricalBlockId] = branch;
            }

            // Step 5i: Group unpowered motors that still share BOTH conductive terminals {nA, nB}
            // (e.g., two parallel motors downstream of an open main switch) for physically exact passive KCL.
            var nextPassiveGroup = 0;
            var passiveBuckets = new Dictionary<long, List<MotorBranchTopology>>();
            foreach (var um in unpoweredMotors)
            {
                if (um.PositiveNode == um.NegativeNode) continue;
                var lo = Math.Min(um.PositiveNode, um.NegativeNode);
                var hi = Math.Max(um.PositiveNode, um.NegativeNode);
                var key = ((long)lo << 32) | (uint)hi;
                List<MotorBranchTopology> bucket;
                if (!passiveBuckets.TryGetValue(key, out bucket))
                    passiveBuckets[key] = bucket = new List<MotorBranchTopology>();
                bucket.Add(um);
            }
            foreach (var kv in passiveBuckets.OrderBy(p => p.Key))
            {
                var bucket = kv.Value;
                var lo = (int)(kv.Key >> 32);
                var hi = (int)(kv.Key & 0xFFFFFFFFL);
                double gPar = 0.0;
                foreach (var r in resistors)
                {
                    var r1 = condNode(r.Id, "1");
                    var r2 = condNode(r.Id, "2");
                    if ((r1 == lo && r2 == hi) || (r1 == hi && r2 == lo))
                        gPar += 1.0 / Math.Max(0.01, MechanicalPhysicsCalculator.GetParam(r, "resistanceOhm", 1000.0));
                }
                if (bucket.Count >= 2 || gPar > 0.0)
                {
                    var gid = nextPassiveGroup++;
                    report.PassiveLoopById[gid] = new PassiveLoopGroup
                    {
                        GroupId = gid,
                        NodeA = lo,
                        NodeB = hi,
                        ParallelConductanceSiemens = gPar
                    };
                    foreach (var mb in bucket)
                    {
                        mb.PassiveLoopGroupId = gid;
                        mb.PassiveLoopSign = (mb.PositiveNode == lo) ? 1 : -1;
                        if (gPar > 0.0 && mb.Status == PowerConnectionStatus.Open)
                        {
                            mb.Status = PowerConnectionStatus.ClosedBrake;
                            mb.StatusCode = "closed_brake";
                            mb.BrakeLoopResistanceOhm = 1.0 / gPar;
                        }
                    }
                }
            }

            // Step 6: Resolve hinge_servo blocks (VCC / GND supply check)
            foreach (var sv in servos)
            {
                var nVcc = condNode(sv.Id, "VCC");
                var nGnd = condNode(sv.Id, "GND");
                var vccWired = wiredTerminals.Contains(BlockCircuitSync.TermKey(sv.Id, "VCC"));
                var gndWired = wiredTerminals.Contains(BlockCircuitSync.TermKey(sv.Id, "GND"));
                var label = !string.IsNullOrWhiteSpace(sv.Label) ? sv.Label : BlockCatalog.Get(sv.Type).Name;

                var branch = new MotorBranchTopology
                {
                    ElectricalBlockId = sv.Id,
                    BlockType = sv.Type,
                    BlockLabel = label,
                    Status = PowerConnectionStatus.Open,
                    StatusCode = "open",
                    DomainId = -1,
                    Polarity = 0,
                    PositiveNode = nVcc,
                    NegativeNode = nGnd,
                    BrakeLoopResistanceOhm = null,
                    PassiveLoopGroupId = -1,
                    PassiveLoopSign = 1,
                    OffendingTerminals = new List<TerminalRef>()
                };

                PowerDomainInfo domV = null, domG = null;
                nodeToDomain.TryGetValue(nVcc, out domV);
                nodeToDomain.TryGetValue(nGnd, out domG);

                if ((vccWired || gndWired) && nVcc == nGnd)
                {
                    branch.Status = PowerConnectionStatus.Conflict;
                    branch.Reason = label + " 的 VCC 与 GND 短接，已停止驱动。";
                    branch.OffendingTerminals.Add(makeRef(sv, "VCC"));
                    branch.OffendingTerminals.Add(makeRef(sv, "GND"));
                    report.HasBlockingConflict = true;
                    report.Issues.Add(new PowerTopologyIssue
                    {
                        Code = "servo_power_short",
                        Severity = "error",
                        Status = "conflict",
                        Message = branch.Reason,
                        Terminals = new List<TerminalRef>(branch.OffendingTerminals)
                    });
                }
                else if (domV != null && (domV.Status == PowerConnectionStatus.Conflict || domV.Status == PowerConnectionStatus.Unsupported))
                {
                    branch.Status = domV.Status;
                    branch.DomainId = domV.DomainId;
                    branch.Reason = domV.FaultReason;
                    branch.OffendingTerminals.AddRange(domV.OffendingTerminals);
                }
                else if (domG != null && (domG.Status == PowerConnectionStatus.Conflict || domG.Status == PowerConnectionStatus.Unsupported))
                {
                    branch.Status = domG.Status;
                    branch.DomainId = domG.DomainId;
                    branch.Reason = domG.FaultReason;
                    branch.OffendingTerminals.AddRange(domG.OffendingTerminals);
                }
                else if (domV != null && domV == domG && domV.Status == PowerConnectionStatus.Closed)
                {
                    if (nVcc == domV.PositiveNode && nGnd == domV.NegativeNode)
                    {
                        branch.Status = PowerConnectionStatus.Closed;
                        branch.DomainId = domV.DomainId;
                        branch.SourceBlockId = domV.SourceBlockId;
                        branch.Polarity = 1;
                    }
                    else if (nVcc == domV.NegativeNode && nGnd == domV.PositiveNode)
                    {
                        branch.Status = PowerConnectionStatus.Conflict;
                        branch.DomainId = domV.DomainId;
                        branch.Reason = label + " 的 VCC 与 GND 极性反接，已停止驱动。";
                        branch.OffendingTerminals.Add(makeRef(sv, "VCC"));
                        branch.OffendingTerminals.Add(makeRef(sv, "GND"));
                        report.HasBlockingConflict = true;
                        report.Issues.Add(new PowerTopologyIssue
                        {
                            Code = "servo_reverse_polarity",
                            Severity = "error",
                            Status = "conflict",
                            Message = branch.Reason,
                            Terminals = new List<TerminalRef>(branch.OffendingTerminals)
                        });
                    }
                }
                else
                {
                    branch.Status = PowerConnectionStatus.Open;
                    if (!vccWired) branch.OffendingTerminals.Add(makeRef(sv, "VCC"));
                    if (!gndWired) branch.OffendingTerminals.Add(makeRef(sv, "GND"));
                    if (branch.OffendingTerminals.Count == 0)
                    {
                        branch.OffendingTerminals.Add(makeRef(sv, "VCC"));
                        branch.OffendingTerminals.Add(makeRef(sv, "GND"));
                    }
                    branch.Reason = !powerOn
                        ? label + " 因主电源关闭未得电。"
                        : label + " 供电回路未闭合（请检查 VCC 与 GND 连线）。";
                    report.Issues.Add(new PowerTopologyIssue
                    {
                        Code = !powerOn ? "switch_open" : "open_circuit",
                        Severity = "warning",
                        Status = "open",
                        Message = branch.Reason,
                        Terminals = new List<TerminalRef>(branch.OffendingTerminals)
                    });
                }

                branch.StatusCode = StatusToCode(branch.Status);
                report.Branches.Add(branch);
                report.BranchByBlockId[branch.ElectricalBlockId] = branch;
            }

            return report;
        }

        private static bool TryFindSeriesResistorRailMatch(int nMp, int nMm, int posRail, int negRail,
            Dictionary<int, List<Tuple<int, double>>> resistorAdj, MotorBranchTopology branch)
        {
            double rp, rm;
            if (TryFindPureResistorSeriesPath(nMp, posRail, resistorAdj, out rp) &&
                TryFindPureResistorSeriesPath(nMm, negRail, resistorAdj, out rm) &&
                (rp > 0 || rm > 0))
            {
                branch.Polarity = 1;
                branch.SeriesResistanceOhm = rp + rm;
                return true;
            }
            if (TryFindPureResistorSeriesPath(nMp, negRail, resistorAdj, out rp) &&
                TryFindPureResistorSeriesPath(nMm, posRail, resistorAdj, out rm) &&
                (rp > 0 || rm > 0))
            {
                branch.Polarity = -1;
                branch.SeriesResistanceOhm = rp + rm;
                return true;
            }
            return false;
        }

        private static bool TryFindPureResistorSeriesPath(int startNode, int targetNode,
            Dictionary<int, List<Tuple<int, double>>> resistorAdj, out double totalResistanceOhm)
        {
            totalResistanceOhm = 0.0;
            if (startNode == targetNode) return true;
            if (resistorAdj == null || !resistorAdj.ContainsKey(startNode)) return false;

            // Only accept a simple linear series chain (no ambiguous branching) through pure bench_resistors.
            var visited = new HashSet<int> { startNode };
            var cur = startNode;
            double sumR = 0.0;
            while (cur != targetNode)
            {
                List<Tuple<int, double>> edges;
                if (!resistorAdj.TryGetValue(cur, out edges)) return false;
                Tuple<int, double> nextEdge = null;
                var candidates = 0;
                for (var i = 0; i < edges.Count; i++)
                {
                    if (visited.Contains(edges[i].Item1)) continue;
                    nextEdge = edges[i];
                    candidates++;
                }
                if (candidates != 1 || nextEdge == null) return false;
                sumR += nextEdge.Item2;
                cur = nextEdge.Item1;
                visited.Add(cur);
            }
            totalResistanceOhm = sumR;
            return true;
        }

        private static bool IsOnUnsupportedPoweredPath(BlockInstance targetMotor, int nMp, int nMm, PowerDomainInfo dom,
            List<BlockInstance> motors, List<BlockInstance> resistors, List<BlockInstance> nonlinears,
            Func<string, string, int> condNode)
        {
            // Build graph of non-source elements EXCLUDING targetMotor itself.
            // If nMp reaches dom.PositiveNode (avoiding dom.NegativeNode) AND nMm reaches dom.NegativeNode (avoiding dom.PositiveNode)
            // (or vice versa), then targetMotor is in a closed powered loop via another motor winding or nonlinear part.
            var adj = new Dictionary<int, List<int>>();
            Action<int, int> add = (u, v) =>
            {
                if (u == v) return;
                List<int> lu, lv;
                if (!adj.TryGetValue(u, out lu)) adj[u] = lu = new List<int>();
                if (!adj.TryGetValue(v, out lv)) adj[v] = lv = new List<int>();
                lu.Add(v);
                lv.Add(u);
            };
            foreach (var m in motors)
            {
                if (string.Equals(m.Id, targetMotor.Id, StringComparison.OrdinalIgnoreCase)) continue;
                add(condNode(m.Id, "M+"), condNode(m.Id, "M-"));
            }
            foreach (var r in resistors)
                add(condNode(r.Id, "1"), condNode(r.Id, "2"));
            foreach (var nl in nonlinears)
            {
                var def = BlockCatalog.Get(nl.Type);
                if (def.Terminals != null && def.Terminals.Length >= 2)
                    add(condNode(nl.Id, def.Terminals[0]), condNode(nl.Id, def.Terminals[1]));
            }

            Func<int, int, int, bool> canReach = (start, goal, forbidden) =>
            {
                if (start == forbidden) return false;
                if (start == goal) return true;
                var seen = new HashSet<int> { start, forbidden };
                var q = new Queue<int>();
                q.Enqueue(start);
                while (q.Count > 0)
                {
                    var cur = q.Dequeue();
                    List<int> nbrs;
                    if (!adj.TryGetValue(cur, out nbrs)) continue;
                    for (var i = 0; i < nbrs.Count; i++)
                    {
                        var nxt = nbrs[i];
                        if (nxt == goal) return true;
                        if (seen.Add(nxt)) q.Enqueue(nxt);
                    }
                }
                return false;
            };

            return (canReach(nMp, dom.PositiveNode, dom.NegativeNode) && canReach(nMm, dom.NegativeNode, dom.PositiveNode)) ||
                   (canReach(nMp, dom.NegativeNode, dom.PositiveNode) && canReach(nMm, dom.PositiveNode, dom.NegativeNode));
        }

        private static void DiagnoseOpenMotor(MotorBranchTopology branch, BlockInstance m, string label,
            bool mpWired, bool mmWired, int nMp, int nMm,
            List<BlockInstance> sources, List<BlockInstance> drivers, List<BlockInstance> openSwitches,
            List<DriverChannelTopology> driverChannels, BlockCircuitSync.BlockWireNetMap allClosedUF,
            Dictionary<int, PowerDomainInfo> nodeToDomain, Func<BlockInstance, string, TerminalRef> makeRef,
            PowerTopologyReport report)
        {
            if (sources.Count == 0)
            {
                branch.Reason = label + " 所在装配缺少电源电池包。";
                branch.OffendingTerminals.Add(makeRef(m, "M+"));
                branch.OffendingTerminals.Add(makeRef(m, "M-"));
                report.Issues.Add(new PowerTopologyIssue
                {
                    Code = "missing_battery",
                    Severity = "warning",
                    Status = "open",
                    Message = branch.Reason,
                    Terminals = new List<TerminalRef>(branch.OffendingTerminals)
                });
                return;
            }

            // Check if closing open switch(es) would complete this motor's supply loop
            if (allClosedUF != null && openSwitches.Count > 0)
            {
                var mpHyp = allClosedUF.FindTerminal(m.Id, "M+");
                var mmHyp = allClosedUF.FindTerminal(m.Id, "M-");
                foreach (var src in sources)
                {
                    var spHyp = allClosedUF.FindTerminal(src.Id, "+");
                    var snHyp = allClosedUF.FindTerminal(src.Id, "-");
                    if ((string.Equals(mpHyp, spHyp, StringComparison.OrdinalIgnoreCase) && string.Equals(mmHyp, snHyp, StringComparison.OrdinalIgnoreCase)) ||
                        (string.Equals(mpHyp, snHyp, StringComparison.OrdinalIgnoreCase) && string.Equals(mmHyp, spHyp, StringComparison.OrdinalIgnoreCase)))
                    {
                        branch.Reason = label + " 供电回路被断开的拨动开关阻断（请闭合主开关）。";
                        foreach (var sw in openSwitches)
                        {
                            var inHyp = allClosedUF.FindTerminal(sw.Id, "IN");
                            if (string.Equals(inHyp, spHyp, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(inHyp, snHyp, StringComparison.OrdinalIgnoreCase))
                            {
                                branch.OffendingTerminals.Add(makeRef(sw, "IN"));
                                branch.OffendingTerminals.Add(makeRef(sw, "OUT"));
                            }
                        }
                        if (branch.OffendingTerminals.Count == 0)
                        {
                            branch.OffendingTerminals.Add(makeRef(m, "M+"));
                            branch.OffendingTerminals.Add(makeRef(m, "M-"));
                        }
                        report.Issues.Add(new PowerTopologyIssue
                        {
                            Code = "switch_open",
                            Severity = "warning",
                            Status = "open",
                            Message = branch.Reason,
                            Terminals = new List<TerminalRef>(branch.OffendingTerminals)
                        });
                        return;
                    }
                }
            }

            if (!mpWired && !mmWired)
            {
                branch.Reason = label + " 的 [M+] 与 [M-] 端子均未接线，回路开路。";
                branch.OffendingTerminals.Add(makeRef(m, "M+"));
                branch.OffendingTerminals.Add(makeRef(m, "M-"));
            }
            else if (!mpWired)
            {
                branch.Reason = label + " 的 [M+] 端子未接线，供电回路未闭合。";
                branch.OffendingTerminals.Add(makeRef(m, "M+"));
            }
            else if (!mmWired)
            {
                branch.Reason = label + " 的 [M-] 端子未接线，回流回路未闭合。";
                branch.OffendingTerminals.Add(makeRef(m, "M-"));
            }
            else
            {
                // Both terminals have wires, but they don't form a closed supply loop
                PowerDomainInfo domP = null, domM = null;
                nodeToDomain.TryGetValue(nMp, out domP);
                nodeToDomain.TryGetValue(nMm, out domM);
                var pOnRail = domP != null && domP.Status == PowerConnectionStatus.Closed &&
                              (nMp == domP.PositiveNode || nMp == domP.NegativeNode);
                var mOnRail = domM != null && domM.Status == PowerConnectionStatus.Closed &&
                              (nMm == domM.PositiveNode || nMm == domM.NegativeNode);

                if (pOnRail && !mOnRail)
                {
                    branch.Reason = label + " 的 [M-] 端子未接到同一电源的回流极，回路未闭合。";
                    branch.OffendingTerminals.Add(makeRef(m, "M-"));
                }
                else if (!pOnRail && mOnRail)
                {
                    branch.Reason = label + " 的 [M+] 端子未接到同一电源的供电极，回路未闭合。";
                    branch.OffendingTerminals.Add(makeRef(m, "M+"));
                }
                else
                {
                    branch.Reason = label + " 的 [M+] / [M-] 未与有效电源或驱动通道形成闭合回路。";
                    branch.OffendingTerminals.Add(makeRef(m, "M+"));
                    branch.OffendingTerminals.Add(makeRef(m, "M-"));
                }
            }

            report.Issues.Add(new PowerTopologyIssue
            {
                Code = "open_circuit",
                Severity = "warning",
                Status = "open",
                Message = branch.Reason,
                Terminals = new List<TerminalRef>(branch.OffendingTerminals)
            });
        }
    }
}
