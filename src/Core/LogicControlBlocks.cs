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
        public Dictionary<string, double> PwmPhase = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, double> PidIntegral = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, double> PidPrevError = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, bool> PidHasPrev = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ControlScriptEngine.ScriptContext> ScriptStates = new Dictionary<string, ControlScriptEngine.ScriptContext>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, double> LastOutputs = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, double> LastDutyCycles = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public double SimTimeSeconds;
        public bool Initialized;
    }

    /// <summary>
    /// Composable, algebraic-loop-free logic &amp; continuous control engine for 3D electromechanical closed-loop control.
    /// Supports combinational blocks (logic_gate, logic_comparator) and stateful loop-breaking blocks
    /// (logic_sr_latch, logic_delay, ctrl_pwm, ctrl_pid, ctrl_script) executing deterministically at every 2 ms MuJoCo substep.
    /// </summary>
    public static class LogicControlEngine
    {
        public static bool IsLogicBlock(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return false;
            return string.Equals(type, "logic_gate", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "logic_comparator", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "logic_sr_latch", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "logic_delay", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "ctrl_pwm", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "ctrl_pid", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "ctrl_script", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsStatefulLogicBlock(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return false;
            return string.Equals(type, "logic_sr_latch", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "logic_delay", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "ctrl_pwm", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "ctrl_pid", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "ctrl_script", StringComparison.OrdinalIgnoreCase);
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
            LogicBlockRuntimeState state, double dtSeconds, Dictionary<string, double> netVoltages,
            Dictionary<string, double> netDutyCycles = null)
        {
            if (assembly == null || assembly.Instances == null || state == null || netVoltages == null) return;
            var logicBlocks = assembly.Instances.Where(b => b != null && IsLogicBlock(b.Type)).ToList();
            if (logicBlocks.Count == 0) return;

            var validation = ValidateAcyclic(assembly);
            if (!validation.Valid) throw new InvalidDataException(validation.Error);
            var dt = Math.Max(1e-4, dtSeconds);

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
                        var delaySec = Math.Max(dt, MechanicalPhysicsCalculator.GetParam(b, "delaySeconds", 0.05));
                        var steps = Math.Max(1, Math.Min(2000, (int)Math.Round(delaySec / dt)));
                        var q = new Queue<double>(steps);
                        var initV = MechanicalPhysicsCalculator.GetParam(b, "initialVolts", 0.0);
                        for (var i = 0; i < steps; i++) q.Enqueue(initV);
                        state.DelayQueues[b.Id] = q;
                    }
                    else if (string.Equals(b.Type, "ctrl_pwm", StringComparison.OrdinalIgnoreCase))
                    {
                        var phase = MechanicalPhysicsCalculator.GetParam(b, "phaseOffset", 0.0);
                        state.PwmPhase[b.Id] = phase - Math.Floor(phase);
                    }
                    else if (string.Equals(b.Type, "ctrl_pid", StringComparison.OrdinalIgnoreCase))
                    {
                        state.PidIntegral[b.Id] = 0.0;
                        state.PidPrevError[b.Id] = 0.0;
                        state.PidHasPrev[b.Id] = false;
                    }
                    else if (string.Equals(b.Type, "ctrl_script", StringComparison.OrdinalIgnoreCase))
                    {
                        state.ScriptStates[b.Id] = new ControlScriptEngine.ScriptContext
                        {
                            State = MechanicalPhysicsCalculator.GetParam(b, "initialState", 0.0),
                            P0 = MechanicalPhysicsCalculator.GetParam(b, "p0", 0.0),
                            P1 = MechanicalPhysicsCalculator.GetParam(b, "p1", 0.0),
                            P2 = MechanicalPhysicsCalculator.GetParam(b, "p2", 0.0)
                        };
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

            Action<string, string, double> driveDuty = (blockId, term, duty) =>
            {
                if (netDutyCycles == null) return;
                var net = wireMap.FindTerminal(blockId, term);
                if (string.IsNullOrEmpty(net)) return;
                netDutyCycles[net] = duty;
            };

            Func<string, string, double> readTerminal = (blockId, term) =>
            {
                var net = wireMap.FindTerminal(blockId, term);
                double v;
                return !string.IsNullOrEmpty(net) && netVoltages.TryGetValue(net, out v) ? v : 0.0;
            };

            Func<string, string, bool> hasDrivenTerminal = (blockId, term) =>
            {
                var net = wireMap.FindTerminal(blockId, term);
                return !string.IsNullOrEmpty(net) && netVoltages.ContainsKey(net);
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
                else if (string.Equals(b.Type, "ctrl_pid", StringComparison.OrdinalIgnoreCase))
                {
                    double prevOut;
                    if (state.LastOutputs.TryGetValue(b.Id + ".OUT", out prevOut))
                    {
                        driveTerminal(b.Id, "OUT", prevOut);
                        double prevDuty;
                        if (state.LastDutyCycles.TryGetValue(b.Id + ".OUT", out prevDuty))
                            driveDuty(b.Id, "OUT", prevDuty);
                    }
                }
                else if (string.Equals(b.Type, "ctrl_script", StringComparison.OrdinalIgnoreCase))
                {
                    ControlScriptEngine.ScriptContext sc;
                    if (state.ScriptStates.TryGetValue(b.Id, out sc))
                    {
                        driveTerminal(b.Id, "OUT", sc.Out);
                        driveTerminal(b.Id, "OUT2", sc.Out2);
                    }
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

            // Phase 3: Update stateful blocks (latches, delays, PID, PWM, script/FSM) and refresh immediate outputs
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
                else if (string.Equals(b.Type, "ctrl_pid", StringComparison.OrdinalIgnoreCase))
                {
                    var kp = MechanicalPhysicsCalculator.GetParam(b, "kp", 2.0);
                    var ki = MechanicalPhysicsCalculator.GetParam(b, "ki", 0.4);
                    var kd = MechanicalPhysicsCalculator.GetParam(b, "kd", 0.05);
                    var outMin = MechanicalPhysicsCalculator.GetParam(b, "outMin", 0.0);
                    var outMax = MechanicalPhysicsCalculator.GetParam(b, "outMax", 5.0);
                    if (outMax <= outMin) outMax = outMin + 5.0;
                    var intLim = Math.Max(0.0, MechanicalPhysicsCalculator.GetParam(b, "integralLimit", 10.0));
                    var invErr = MechanicalPhysicsCalculator.GetParam(b, "invertError", 0.0) > 0.5;
                    var sp = hasDrivenTerminal(b.Id, "SP")
                        ? readTerminal(b.Id, "SP")
                        : MechanicalPhysicsCalculator.GetParam(b, "setpoint", 2.5);
                    var pv = readTerminal(b.Id, "PV");
                    var err = invErr ? (pv - sp) : (sp - pv);

                    double integ;
                    state.PidIntegral.TryGetValue(b.Id, out integ);
                    integ = Math.Max(-intLim, Math.Min(intLim, integ + err * dt));
                    state.PidIntegral[b.Id] = integ;

                    double prevErr;
                    bool hasPrev;
                    state.PidPrevError.TryGetValue(b.Id, out prevErr);
                    state.PidHasPrev.TryGetValue(b.Id, out hasPrev);
                    var deriv = hasPrev ? (err - prevErr) / dt : 0.0;
                    state.PidPrevError[b.Id] = err;
                    state.PidHasPrev[b.Id] = true;

                    var rawOut = kp * err + ki * integ + kd * deriv;
                    var clamped = Math.Max(outMin, Math.Min(outMax, rawOut));
                    var outNet = wireMap.FindTerminal(b.Id, "OUT");
                    if (!string.IsNullOrEmpty(outNet)) netVoltages[outNet] = clamped;
                    var scaleMax = Math.Max(1e-6, Math.Max(Math.Abs(outMin), Math.Abs(outMax)));
                    var normDuty = Math.Max(-1.0, Math.Min(1.0, clamped / scaleMax));
                    driveDuty(b.Id, "OUT", normDuty);
                    state.LastOutputs[b.Id + ".OUT"] = clamped;
                    state.LastDutyCycles[b.Id + ".OUT"] = normDuty;
                }
                else if (string.Equals(b.Type, "ctrl_script", StringComparison.OrdinalIgnoreCase))
                {
                    ControlScriptEngine.ScriptContext sc;
                    if (!state.ScriptStates.TryGetValue(b.Id, out sc))
                    {
                        sc = new ControlScriptEngine.ScriptContext();
                        state.ScriptStates[b.Id] = sc;
                    }
                    sc.In1 = readTerminal(b.Id, "IN1");
                    sc.In2 = readTerminal(b.Id, "IN2");
                    sc.In3 = readTerminal(b.Id, "IN3");
                    sc.TimeSeconds = state.SimTimeSeconds;
                    sc.DtSeconds = dt;
                    sc.PrevOut = sc.Out;
                    sc.PrevOut2 = sc.Out2;
                    sc.P0 = MechanicalPhysicsCalculator.GetParam(b, "p0", 0.0);
                    sc.P1 = MechanicalPhysicsCalculator.GetParam(b, "p1", 0.0);
                    sc.P2 = MechanicalPhysicsCalculator.GetParam(b, "p2", 0.0);

                    var scriptText = b.Script;
                    if (string.IsNullOrWhiteSpace(scriptText))
                    {
                        // Default safe passthrough / threshold script if user hasn't typed custom expressions yet
                        scriptText = "out = clamp(in1, 0, 5)";
                    }
                    ControlScriptEngine.Evaluate(scriptText, sc);

                    var outNet = wireMap.FindTerminal(b.Id, "OUT");
                    var out2Net = wireMap.FindTerminal(b.Id, "OUT2");
                    if (!string.IsNullOrEmpty(outNet)) netVoltages[outNet] = sc.Out;
                    if (!string.IsNullOrEmpty(out2Net)) netVoltages[out2Net] = sc.Out2;
                    var highV = Math.Max(1.0, MechanicalPhysicsCalculator.GetParam(b, "highV", 5.0));
                    var analogOut = MechanicalPhysicsCalculator.GetParam(b, "analogMode", 0.0) > 0.5;
                    if (analogOut)
                    {
                        driveDuty(b.Id, "OUT", Math.Max(-1.0, Math.Min(1.0, sc.Out / highV)));
                        driveDuty(b.Id, "OUT2", Math.Max(-1.0, Math.Min(1.0, sc.Out2 / highV)));
                    }
                    state.LastOutputs[b.Id + ".OUT"] = sc.Out;
                    state.LastOutputs[b.Id + ".OUT2"] = sc.Out2;
                    state.LastOutputs[b.Id + ".STATE"] = sc.State;
                }
                else if (string.Equals(b.Type, "ctrl_pwm", StringComparison.OrdinalIgnoreCase))
                {
                    var freq = Math.Max(0.1, Math.Min(50000.0, MechanicalPhysicsCalculator.GetParam(b, "frequencyHz", 50.0)));
                    var highV = Math.Max(1.0, MechanicalPhysicsCalculator.GetParam(b, "highV", 5.0));
                    var th = MechanicalPhysicsCalculator.GetParam(b, "thresholdV", 2.5);
                    var enabled = !hasDrivenTerminal(b.Id, "EN") || readTerminal(b.Id, "EN") >= th;

                    double duty;
                    if (hasDrivenTerminal(b.Id, "DUTY"))
                        duty = Math.Max(0.0, Math.Min(1.0, readTerminal(b.Id, "DUTY") / highV));
                    else
                        duty = Math.Max(0.0, Math.Min(1.0, MechanicalPhysicsCalculator.GetParam(b, "dutyCycle", 0.5)));

                    if (!enabled) duty = 0.0;

                    double phase;
                    state.PwmPhase.TryGetValue(b.Id, out phase);
                    var isHigh = enabled && duty > 1e-6 && (duty >= 1.0 - 1e-6 || phase < duty);
                    var outV = isHigh ? highV : 0.0;

                    phase = (phase + freq * dt) % 1.0;
                    state.PwmPhase[b.Id] = phase;

                    var outNet = wireMap.FindTerminal(b.Id, "OUT");
                    if (!string.IsNullOrEmpty(outNet)) netVoltages[outNet] = outV;
                    driveDuty(b.Id, "OUT", duty);
                    state.LastOutputs[b.Id + ".OUT"] = outV;
                    state.LastDutyCycles[b.Id + ".OUT"] = duty;
                }
            }
            state.SimTimeSeconds += dt;
        }
    }
}
