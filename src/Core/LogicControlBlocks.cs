using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ElectroForge.Core
{
    public sealed class LogicValidationResult
    {
        public bool Valid { get; set; }
        public List<string> TopologicalOrder { get; set; }
        public List<string> CycleBlockIds { get; set; }
        public string Error { get; set; }
    }

    public sealed class LogicBlockRuntimeState
    {
        public Dictionary<string, bool> LatchQ = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, bool> ComparatorState = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Queue<double>> DelayQueues = new Dictionary<string, Queue<double>>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, double> LastOutputs = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public bool Initialized;
    }

    /// <summary>
    /// Composable, algebraic-loop-free logic control engine for 3D electromechanical closed-loop control.
    /// Supports combinational blocks (logic_gate, logic_comparator) and stateful loop-breaking blocks
    /// (logic_sr_latch, logic_delay) executing deterministically at every 2 ms MuJoCo substep.
    /// </summary>
    public static class LogicControlEngine
    {
        public static bool IsLogicBlock(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return false;
            return string.Equals(type, "logic_gate", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "logic_comparator", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "logic_sr_latch", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "logic_delay", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsStatefulLogicBlock(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return false;
            return string.Equals(type, "logic_sr_latch", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "logic_delay", StringComparison.OrdinalIgnoreCase);
        }

        public static LogicValidationResult ValidateAcyclic(BlockAssembly assembly)
        {
            var result = new LogicValidationResult
            {
                Valid = true,
                TopologicalOrder = new List<string>(),
                CycleBlockIds = new List<string>()
            };
            if (assembly == null || assembly.Instances == null) return result;

            var combBlocks = assembly.Instances
                .Where(b => b != null && IsLogicBlock(b.Type) && !IsStatefulLogicBlock(b.Type))
                .ToList();
            if (combBlocks.Count == 0) return result;

            var wireMap = BlockCircuitSync.BuildWireNetMap(assembly);
            // Map output net -> combinational block IDs driving that net
            var netDrivers = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in combBlocks)
            {
                var outNet = wireMap.FindTerminal(b.Id, "OUT");
                if (string.IsNullOrEmpty(outNet)) continue;
                List<string> drivers;
                if (!netDrivers.TryGetValue(outNet, out drivers))
                {
                    drivers = new List<string>();
                    netDrivers[outNet] = drivers;
                }
                drivers.Add(b.Id);
            }

            var inDegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var edges = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in combBlocks)
            {
                inDegree[b.Id] = 0;
                edges[b.Id] = new List<string>();
            }

            foreach (var b in combBlocks)
            {
                var inputTerms = string.Equals(b.Type, "logic_comparator", StringComparison.OrdinalIgnoreCase)
                    ? new[] { "IN" }
                    : new[] { "IN1", "IN2" };
                var seenDeps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var term in inputTerms)
                {
                    var net = wireMap.FindTerminal(b.Id, term);
                    List<string> drivers;
                    if (string.IsNullOrEmpty(net) || !netDrivers.TryGetValue(net, out drivers)) continue;
                    foreach (var drv in drivers)
                    {
                        if (!seenDeps.Add(drv)) continue;
                        edges[drv].Add(b.Id);
                        inDegree[b.Id]++;
                    }
                }
            }

            var queue = new Queue<string>(inDegree.Where(kv => kv.Value == 0).Select(kv => kv.Key));
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                result.TopologicalOrder.Add(cur);
                foreach (var next in edges[cur])
                {
                    inDegree[next]--;
                    if (inDegree[next] == 0) queue.Enqueue(next);
                }
            }

            if (result.TopologicalOrder.Count < combBlocks.Count)
            {
                result.Valid = false;
                result.CycleBlockIds = inDegree.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToList();
                result.Error = "检测到无状态元件的纯组合代数环（" + string.Join(", ", result.CycleBlockIds) +
                    "），请插入 logic_sr_latch 或 logic_delay 打破环路。";
            }
            return result;
        }

        /// <summary>
        /// Evaluates all logic blocks for one 2 ms substep and writes their driven wire net voltages
        /// into <paramref name="netVoltages"/>. Stateful blocks read their stored state first (breaking
        /// algebraic loops), combinational blocks evaluate in topological order, then stateful blocks update.
        /// </summary>
        internal static void EvaluateStep(BlockAssembly assembly, BlockCircuitSync.BlockWireNetMap wireMap,
            LogicBlockRuntimeState state, double dtSeconds, Dictionary<string, double> netVoltages)
        {
            if (assembly == null || assembly.Instances == null || state == null || netVoltages == null) return;
            var logicBlocks = assembly.Instances.Where(b => b != null && IsLogicBlock(b.Type)).ToList();
            if (logicBlocks.Count == 0) return;

            var validation = ValidateAcyclic(assembly);
            if (!validation.Valid) throw new InvalidDataException(validation.Error);

            // Initialize stateful blocks once on first substep
            if (!state.Initialized)
            {
                foreach (var b in logicBlocks)
                {
                    if (string.Equals(b.Type, "logic_sr_latch", StringComparison.OrdinalIgnoreCase))
                        state.LatchQ[b.Id] = MechanicalPhysicsCalculator.GetParam(b, "initialQ", 0.0) > 0.5;
                    else if (string.Equals(b.Type, "logic_comparator", StringComparison.OrdinalIgnoreCase))
                        state.ComparatorState[b.Id] = false;
                    else if (string.Equals(b.Type, "logic_delay", StringComparison.OrdinalIgnoreCase))
                    {
                        var delaySec = Math.Max(dtSeconds, MechanicalPhysicsCalculator.GetParam(b, "delaySeconds", 0.05));
                        var steps = Math.Max(1, Math.Min(2000, (int)Math.Round(delaySec / Math.Max(1e-4, dtSeconds))));
                        var q = new Queue<double>(steps);
                        var initV = MechanicalPhysicsCalculator.GetParam(b, "initialVolts", 0.0);
                        for (var i = 0; i < steps; i++) q.Enqueue(initV);
                        state.DelayQueues[b.Id] = q;
                    }
                }
                state.Initialized = true;
            }

            Action<string, string, double> driveTerminal = (blockId, term, volts) =>
            {
                var net = wireMap.FindTerminal(blockId, term);
                if (string.IsNullOrEmpty(net)) return;
                double existing;
                if (!netVoltages.TryGetValue(net, out existing) || volts > existing)
                    netVoltages[net] = volts;
            };

            Func<string, string, double> readTerminal = (blockId, term) =>
            {
                var net = wireMap.FindTerminal(blockId, term);
                double v;
                return !string.IsNullOrEmpty(net) && netVoltages.TryGetValue(net, out v) ? v : 0.0;
            };

            // Phase 1: Emit current outputs of stateful blocks (state from previous step breaks any feedback cycle)
            foreach (var b in logicBlocks)
            {
                if (string.Equals(b.Type, "logic_sr_latch", StringComparison.OrdinalIgnoreCase))
                {
                    bool qVal;
                    state.LatchQ.TryGetValue(b.Id, out qVal);
                    var highV = Math.Max(1.0, MechanicalPhysicsCalculator.GetParam(b, "highV", 5.0));
                    driveTerminal(b.Id, "Q", qVal ? highV : 0.0);
                    driveTerminal(b.Id, "QN", qVal ? 0.0 : highV);
                    state.LastOutputs[b.Id + ".Q"] = qVal ? highV : 0.0;
                    state.LastOutputs[b.Id + ".QN"] = qVal ? 0.0 : highV;
                }
                else if (string.Equals(b.Type, "logic_delay", StringComparison.OrdinalIgnoreCase))
                {
                    Queue<double> q;
                    var outV = state.DelayQueues.TryGetValue(b.Id, out q) && q.Count > 0 ? q.Peek() : 0.0;
                    driveTerminal(b.Id, "OUT", outV);
                    state.LastOutputs[b.Id + ".OUT"] = outV;
                }
            }

            // Phase 2: Evaluate combinational blocks in validated topological order
            var byId = logicBlocks.ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var id in validation.TopologicalOrder)
            {
                BlockInstance b;
                if (!byId.TryGetValue(id, out b)) continue;
                var highV = Math.Max(1.0, MechanicalPhysicsCalculator.GetParam(b, "highV", 5.0));
                if (string.Equals(b.Type, "logic_gate", StringComparison.OrdinalIgnoreCase))
                {
                    var op = (int)Math.Round(MechanicalPhysicsCalculator.GetParam(b, "gateOp", 0.0)); // 0=AND,1=OR,2=NOT,3=NAND,4=NOR,5=XOR
                    var th = MechanicalPhysicsCalculator.GetParam(b, "thresholdV", 2.5);
                    var a = readTerminal(b.Id, "IN1") >= th;
                    var c = readTerminal(b.Id, "IN2") >= th;
                    bool y;
                    switch (op)
                    {
                        case 1: y = a || c; break;
                        case 2: y = !a; break;
                        case 3: y = !(a && c); break;
                        case 4: y = !(a || c); break;
                        case 5: y = a ^ c; break;
                        default: y = a && c; break;
                    }
                    var outV = y ? highV : 0.0;
                    driveTerminal(b.Id, "OUT", outV);
                    state.LastOutputs[b.Id + ".OUT"] = outV;
                }
                else if (string.Equals(b.Type, "logic_comparator", StringComparison.OrdinalIgnoreCase))
                {
                    var th = MechanicalPhysicsCalculator.GetParam(b, "thresholdV", 2.5);
                    var hyst = Math.Max(0.0, MechanicalPhysicsCalculator.GetParam(b, "hysteresisV", 0.3));
                    var inv = MechanicalPhysicsCalculator.GetParam(b, "invert", 0.0) > 0.5;
                    var vIn = readTerminal(b.Id, "IN");
                    bool prev;
                    state.ComparatorState.TryGetValue(b.Id, out prev);
                    var cur = prev ? (vIn >= th - hyst * 0.5) : (vIn >= th + hyst * 0.5);
                    state.ComparatorState[b.Id] = cur;
                    var y = inv ? !cur : cur;
                    var outV = y ? highV : 0.0;
                    driveTerminal(b.Id, "OUT", outV);
                    state.LastOutputs[b.Id + ".OUT"] = outV;
                }
            }

            // Phase 3: Update stateful blocks for the next 2 ms substep and refresh their immediate outputs
            foreach (var b in logicBlocks)
            {
                if (string.Equals(b.Type, "logic_sr_latch", StringComparison.OrdinalIgnoreCase))
                {
                    var th = MechanicalPhysicsCalculator.GetParam(b, "thresholdV", 2.5);
                    var resetDom = MechanicalPhysicsCalculator.GetParam(b, "resetDominant", 1.0) > 0.5;
                    var s = readTerminal(b.Id, "S") >= th;
                    var r = readTerminal(b.Id, "R") >= th;
                    bool q;
                    state.LatchQ.TryGetValue(b.Id, out q);
                    if (s && r) q = !resetDom;
                    else if (s) q = true;
                    else if (r) q = false;
                    state.LatchQ[b.Id] = q;
                    var highV = Math.Max(1.0, MechanicalPhysicsCalculator.GetParam(b, "highV", 5.0));
                    var qNet = wireMap.FindTerminal(b.Id, "Q");
                    var qnNet = wireMap.FindTerminal(b.Id, "QN");
                    if (!string.IsNullOrEmpty(qNet)) netVoltages[qNet] = q ? highV : 0.0;
                    if (!string.IsNullOrEmpty(qnNet)) netVoltages[qnNet] = q ? 0.0 : highV;
                    state.LastOutputs[b.Id + ".Q"] = q ? highV : 0.0;
                    state.LastOutputs[b.Id + ".QN"] = q ? 0.0 : highV;
                }
                else if (string.Equals(b.Type, "logic_delay", StringComparison.OrdinalIgnoreCase))
                {
                    Queue<double> q;
                    if (state.DelayQueues.TryGetValue(b.Id, out q))
                    {
                        var vIn = readTerminal(b.Id, "IN");
                        if (q.Count > 0) q.Dequeue();
                        q.Enqueue(vIn);
                    }
                }
            }
        }
    }
}
