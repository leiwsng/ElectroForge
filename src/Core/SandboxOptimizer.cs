using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class SandboxIterationStep
    {
        [DataMember(Name = "iteration", Order = 1)] public int Iteration { get; set; }
        [DataMember(Name = "action", Order = 2)] public string Action { get; set; }
        [DataMember(Name = "passed", Order = 3)] public bool Passed { get; set; }
        [DataMember(Name = "finalX", Order = 4)] public double FinalX { get; set; }
        [DataMember(Name = "elevationGainZ", Order = 5)] public double ElevationGainZ { get; set; }
        [DataMember(Name = "minBusVolts", Order = 6)] public double MinBusVolts { get; set; }
        [DataMember(Name = "peakCurrentAmps", Order = 7)] public double PeakCurrentAmps { get; set; }
        [DataMember(Name = "collisionDetected", Order = 8)] public bool CollisionDetected { get; set; }
        [DataMember(Name = "minClearanceMeters", Order = 9)] public double MinClearanceMeters { get; set; }
        [DataMember(Name = "sensorTriggered", Order = 10)] public bool SensorTriggered { get; set; }
        [DataMember(Name = "trippedFuseCount", Order = 11)] public int TrippedFuseCount { get; set; }
        [DataMember(Name = "ngspiceSolved", Order = 12)] public bool NgspiceSolved { get; set; }
        [DataMember(Name = "score", Order = 13)] public double Score { get; set; }
        [DataMember(Name = "diagnostics", Order = 14)] public List<string> Diagnostics { get; set; }
    }

    [DataContract]
    public sealed class SandboxOptimizationReport
    {
        [DataMember(Name = "goal", Order = 1)] public string Goal { get; set; }
        [DataMember(Name = "passed", Order = 2)] public bool Passed { get; set; }
        [DataMember(Name = "arenaSummary", Order = 3)] public string ArenaSummary { get; set; }
        [DataMember(Name = "summary", Order = 4)] public string Summary { get; set; }
        [DataMember(Name = "iterations", Order = 5)] public List<SandboxIterationStep> Iterations { get; set; }
        [DataMember(Name = "bestDraft", Order = 6)] public BlockAssembly BestDraft { get; set; }
    }

    /// <summary>
    /// Simulation-driven iterative obstacle-clearing and parameter-tuning engine.
    /// Replaces static keyword template picking with closed-loop MuJoCo 4.1.0 + ngspice 47 evaluation:
    /// inspects real arena obstacles/slope, simulates candidate designs, diagnoses failure modes
    /// (wall collision, slope stall, bus sag, fuse trip, wiring fault), mutates hardware/circuitry,
    /// and re-verifies until mission criteria pass.
    /// </summary>
    public static class SandboxOptimizer
    {
        public static SandboxOptimizationReport OptimizeForArena(BlockAssembly initial, string goal, ISolver solver, int maxIterations = 6)
        {
            var inv = CultureInfo.InvariantCulture;
            var env = (initial != null && initial.Environment != null) ? initial.Environment : BlockEnvironment.Default();
            var obstacles = env.Obstacles ?? new List<TerrainObstacle>();
            var hasTallWall = obstacles.Any(o => o != null && o.HeightZ >= 0.04 && !string.Equals(o.Kind, "ramp", StringComparison.OrdinalIgnoreCase));
            var hasSlope = env.SlopeDegrees >= 4.0;
            var hasSteps = obstacles.Any(o => o != null && (string.Equals(o.Kind, "step", StringComparison.OrdinalIgnoreCase) || o.HeightZ >= 0.008));

            var working = ChooseStartingAssembly(initial, goal, hasSlope, hasSteps);
            var report = new SandboxOptimizationReport
            {
                Goal = string.IsNullOrWhiteSpace(goal) ? "场地自适应过障与参数优化" : goal.Trim(),
                ArenaSummary = string.Format(inv, "坡度 {0:0.#}° · 摩擦 μ={1:0.00} · 障碍 {2} 个（挡墙:{3} / 台阶斜坡:{4}）",
                    env.SlopeDegrees, env.GroundFriction, obstacles.Count, hasTallWall ? "有" : "无", hasSteps ? "有" : "无"),
                Iterations = new List<SandboxIterationStep>()
            };

            var bestDraft = working.Copy();
            var baseline = EvaluateCandidate(working, solver, 0, "基线装配实测", hasTallWall, hasSlope, env);
            report.Iterations.Add(baseline);
            var bestStep = baseline;

            var iter = 1;
            while (!bestStep.Passed && iter <= Math.Max(1, Math.Min(10, maxIterations)))
            {
                var candidate = bestDraft.Copy();
                string actionDesc;
                if (!TryApplyTargetedMutation(candidate, bestStep, hasTallWall, hasSlope, env, iter, out actionDesc))
                    break;

                SandboxIterationStep stepResult;
                try
                {
                    candidate.Validate();
                    stepResult = EvaluateCandidate(candidate, solver, iter, actionDesc, hasTallWall, hasSlope, env);
                }
                catch (Exception ex)
                {
                    stepResult = new SandboxIterationStep
                    {
                        Iteration = iter,
                        Action = actionDesc,
                        Passed = false,
                        Score = -1000,
                        Diagnostics = new List<string> { "候选几何/电气校验失败：" + ex.Message }
                    };
                }

                report.Iterations.Add(stepResult);
                if (stepResult.Passed || stepResult.Score > bestStep.Score)
                {
                    bestStep = stepResult;
                    bestDraft = candidate.Copy();
                }
                iter++;
            }

            report.Passed = bestStep.Passed;
            report.BestDraft = bestDraft;
            report.Summary = report.Passed
                ? string.Format(inv, "仿真迭代调参通过（共 {0} 轮，最优：{1}）：位移 {2:0.000} m，最低母线 {3:0.00} V，峰值电流 {4:0.00} A。",
                    report.Iterations.Count, bestStep.Action, bestStep.FinalX, bestStep.MinBusVolts, bestStep.PeakCurrentAmps)
                : string.Format(inv, "已完成 {0} 轮真实仿真迭代（最优：{1}）：位移 {2:0.000} m，母线 {3:0.00} V，待处理项：{4}。",
                    report.Iterations.Count, bestStep.Action, bestStep.FinalX, bestStep.MinBusVolts,
                    string.Join("；", bestStep.Diagnostics ?? new List<string>()));
            return report;
        }

        private static BlockAssembly ChooseStartingAssembly(BlockAssembly initial, string goal, bool hasSlope, bool hasSteps)
        {
            if (initial != null && initial.Instances != null && initial.Instances.Count > 0)
            {
                // Keep existing user assembly when already present unless goal explicitly asks to create a specific template from scratch
                var g = (goal ?? "").Trim().ToLowerInvariant();
                var wantsReplace = g.Contains("新建") || g.Contains("重新设计") || g.Contains("机械臂") || g.Contains("升降");
                if (!wantsReplace) return initial.Copy();
            }
            try
            {
                var kind = RobotWorkshop.Match(goal);
                return RobotWorkshop.Create(kind, initial);
            }
            catch
            {
                return RobotWorkshop.Create((hasSlope || hasSteps) ? "rover" : "differential", initial);
            }
        }

        private static SandboxIterationStep EvaluateCandidate(BlockAssembly assembly, ISolver solver, int iter, string action,
            bool hasTallWall, bool hasSlope, BlockEnvironment env)
        {
            var diags = new List<string>();
            var topo = BlockPowerTopology.Analyze(assembly, true);
            if (topo.HasBlockingConflict)
                diags.Add("电路拓扑存在冲突：" + string.Join("；", topo.Issues.Select(i => i.Message)));

            var elec = solver != null ? BlockCircuitSync.SolveElectrical(assembly, solver) : null;
            var ngOk = elec == null || elec.Solved;
            if (!ngOk) diags.Add("ngspice 求解失败：" + elec.Error);

            var mj = MuJoCoRuntime.Probe();
            if (!mj.Available)
            {
                diags.Add("未检测到 mujoco.dll，无法运行真实物理迭代。");
                return new SandboxIterationStep
                {
                    Iteration = iter, Action = action, Passed = false, NgspiceSolved = ngOk, Score = -500, Diagnostics = diags
                };
            }

            var dur = hasTallWall ? 1.6 : 1.5;
            var sim = MuJoCoSession.RunCoupledScenario(assembly, dur, 1.0, 0.0, true, null);
            var pred = TrajectoryPredictor.Predict(assembly, dur, 1.0, 0.0, true);
            var sensorTriggered = sim.Sensors != null && sim.Sensors.Any(s => s.Triggered);
            var trippedCount = sim.TrippedFuses != null ? sim.TrippedFuses.Count : 0;
            var elevGain = sim.FinalZ - sim.InitialZ;

            if (sim.HasNaNOrDivergence) diags.Add("物理仿真出现数值发散。");
            if (trippedCount > 0) diags.Add("过流熔断器触发跳闸（电流过载）。");
            if (sim.MinBusVolts < 5.5) diags.Add("母线压降过大（最低 " + sim.MinBusVolts.ToString("0.00", CultureInfo.InvariantCulture) + " V）。");

            if (hasTallWall)
            {
                // With a tall blocking wall ahead, success means autonomous collision avoidance (sensor+circuit stops/reverses with positive clearance)
                if (pred.CollisionDetected && !sensorTriggered)
                    diags.Add("车体包络在 " + pred.FirstCollisionTimeSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s 处撞墙，缺少闭环避障或制动电路。");
                else if (pred.CollisionDetected && pred.MinClearanceMeters <= 0.003)
                    diags.Add("传感器虽已触发但制动/反向距离不足（最小净距 < 3 mm）。");
            }
            else if (hasSlope)
            {
                var minTargetX = env.SlopeDegrees >= 10.0 ? 0.14 : 0.20;
                if (sim.FinalX < minTargetX || elevGain <= 0.01)
                    diags.Add("爬坡位移不足（仅 " + sim.FinalX.ToString("0.000", CultureInfo.InvariantCulture) + " m，目标 ≥ " + minTargetX.ToString("0.00", CultureInfo.InvariantCulture) + " m）。");
            }
            else
            {
                if (sim.FinalX < 0.25)
                    diags.Add("平地/障碍推进位移不足（仅 " + sim.FinalX.ToString("0.000", CultureInfo.InvariantCulture) + " m）。");
            }

            var score = sim.FinalX * 100.0 + sim.MinBusVolts * 2.0 - diags.Count * 80.0
                - (pred.CollisionDetected ? 120.0 : 0.0)
                + (hasTallWall && !pred.CollisionDetected ? 180.0 : 0.0)
                + (sensorTriggered && hasTallWall ? 40.0 : 0.0)
                - trippedCount * 90.0;

            return new SandboxIterationStep
            {
                Iteration = iter,
                Action = action,
                Passed = diags.Count == 0 && !sim.HasNaNOrDivergence,
                FinalX = sim.FinalX,
                ElevationGainZ = elevGain,
                MinBusVolts = sim.MinBusVolts,
                PeakCurrentAmps = sim.PeakCurrentAmps,
                CollisionDetected = pred.CollisionDetected,
                MinClearanceMeters = pred.MinClearanceMeters,
                SensorTriggered = sensorTriggered,
                TrippedFuseCount = trippedCount,
                NgspiceSolved = ngOk,
                Score = score,
                Diagnostics = diags
            };
        }

        private static bool TryApplyTargetedMutation(BlockAssembly candidate, SandboxIterationStep prev,
            bool hasTallWall, bool hasSlope, BlockEnvironment env, int iter, out string actionDesc)
        {
            actionDesc = null;

            // 1. Repair broken wiring or conflicts first
            if (prev.Diagnostics.Any(d => d.Contains("冲突") || d.Contains("ngspice")))
            {
                candidate.Wires.Clear();
                string s;
                candidate.AutoWire(out s);
                actionDesc = "自动修复电路拓扑并重新智能接线";
                return true;
            }

            // 2. Raise fuse rating if fuse tripped under load
            if (prev.TrippedFuseCount > 0)
            {
                foreach (var f in candidate.Instances.Where(b => string.Equals(b.Type, "fuse_breaker", StringComparison.OrdinalIgnoreCase)))
                {
                    if (f.Params == null) f.Params = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    var cur = MechanicalPhysicsCalculator.GetParam(f, "ratedCurrentAmps", 5.0);
                    f.Params["ratedCurrentAmps"] = Math.Max(cur * 1.8, prev.PeakCurrentAmps * 1.35 + 1.0);
                }
                actionDesc = "根据峰值堵转电流上调熔断器额定电流裕度";
                return true;
            }

            // 3. Tall wall collision -> install or tune 3D distance sensor + H-bridge closed-loop autonomous brake/reverse
            if (hasTallWall && prev.CollisionDetected)
            {
                var existingDist = candidate.Instances.FirstOrDefault(b => string.Equals(b.Type, "sensor_distance", StringComparison.OrdinalIgnoreCase));
                var existingHb = candidate.Instances.FirstOrDefault(b => string.Equals(b.Type, "driver_hbridge", StringComparison.OrdinalIgnoreCase));
                if (existingDist != null && existingHb != null)
                {
                    if (existingDist.Params == null) existingDist.Params = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    var curTrig = MechanicalPhysicsCalculator.GetParam(existingDist, "triggerDistanceM", 0.16);
                    existingDist.Params["triggerDistanceM"] = Math.Min(0.45, curTrig + 0.08);
                    existingDist.Params["rangeMeters"] = Math.Max(0.60, existingDist.Params["triggerDistanceM"] + 0.25);
                    if (existingHb.Params == null) existingHb.Params = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    existingHb.Params["triggerMode"] = 1.0; // reverse on trigger
                    actionDesc = "增大测距触发提前量（+" + (existingDist.Params["triggerDistanceM"] * 1000).ToString("0", CultureInfo.InvariantCulture) + " mm）并切换 H 桥自主反向避障";
                    return true;
                }
                if (InstallDistanceHBridgeAvoidance(candidate))
                {
                    actionDesc = "加装前向 3D 测距传感器 + H 桥闭环自主制动/反向避障电路";
                    return true;
                }
            }

            // 4. Low bus voltage or power sag -> upgrade 2S to 3S or reduce internal resistance
            if (prev.MinBusVolts < 6.0 || candidate.Instances.Any(b => string.Equals(b.Type, "battery_2s", StringComparison.OrdinalIgnoreCase)))
            {
                var bats2s = candidate.Instances.Where(b => string.Equals(b.Type, "battery_2s", StringComparison.OrdinalIgnoreCase)).ToList();
                if (bats2s.Count > 0)
                {
                    foreach (var b in bats2s) b.Type = "battery_3s";
                    actionDesc = "将 2S 7.4V 电池升级为 3S 11.1V 高倍率电池包";
                    return true;
                }
                var bats3s = candidate.Instances.Where(b => string.Equals(b.Type, "battery_3s", StringComparison.OrdinalIgnoreCase)).ToList();
                if (bats3s.Count > 0 && MechanicalPhysicsCalculator.GetParam(bats3s[0], "internalResistanceOhm", 0.30) > 0.12)
                {
                    foreach (var b in bats3s)
                    {
                        if (b.Params == null) b.Params = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                        b.Params["internalResistanceOhm"] = 0.10;
                    }
                    actionDesc = "更换低内阻高倍率电芯（R_int → 0.10 Ω）抑制爬坡压降";
                    return true;
                }
            }

            // 5. Shed excess ballast on slope/step
            var ballasts = candidate.Instances.Where(b => string.Equals(b.Type, "ballast_500g", StringComparison.OrdinalIgnoreCase)).Select(b => b.Id).ToList();
            if (ballasts.Count > 0)
            {
                foreach (var id in ballasts) candidate.Remove(id);
                actionDesc = "移除多余 500g 配重降低爬坡重力载荷";
                return true;
            }

            // 6. Upgrade chassis to 4WD off-road high-torque platform for steep slope/steps
            if ((hasSlope || env.Obstacles.Count > 0) && candidate.Instances.Count(b => string.Equals(b.Type, "wheel_90", StringComparison.OrdinalIgnoreCase)) < 4)
            {
                var rover = BlockAssembly.Demo4wdOffroad();
                rover.Environment = candidate.Environment;
                DriveController.Inherit(candidate, rover);
                candidate.Instances = rover.Instances;
                candidate.Wires = rover.Wires;
                candidate.Inputs = rover.Inputs;
                candidate.Constraints = rover.Constraints;
                actionDesc = "升级为四驱 775 高扭矩 90mm 越野底盘以增强爬坡与越障能力";
                return true;
            }

            return false;
        }

        private static bool InstallDistanceHBridgeAvoidance(BlockAssembly asm)
        {
            var bat = asm.Instances.FirstOrDefault(b => b.Type == "battery_3s" || b.Type == "battery_2s");
            var wheels = asm.Instances.Where(b => b.Type == "wheel_65" || b.Type == "wheel_90" || b.Type == "dc_motor_tt").ToList();
            if (bat == null || wheels.Count == 0) return false;

            // Find open spot on top of battery/chassis for H-bridge (2x2x1) and front nose for distance sensor (1x2x1)
            var maxX = asm.Instances.Max(b => b.X + BlockAssembly.EffectiveSize(b)[0]);
            var midY = (int)Math.Round(asm.Instances.Average(b => b.Y));
            var baseZ = asm.Instances.Where(b => !BlockCatalog.Get(b.Type).IsArticulated).Min(b => b.Z);

            BlockInstance dist = null;
            for (var dz = 0; dz <= 2 && dist == null; dz++)
            {
                for (var dy = -1; dy <= 1 && dist == null; dy++)
                {
                    string reason;
                    if (asm.CheckPlacement("sensor_distance", maxX, midY + dy, baseZ + dz, 0, true, out reason))
                        dist = asm.Place("sensor_distance", maxX, midY + dy, baseZ + dz, 0);
                }
            }
            if (dist == null)
            {
                // Fallback: place on top of frontmost structural block
                var frontStruct = asm.Instances.Where(b => !BlockCatalog.Get(b.Type).IsArticulated).OrderByDescending(b => b.X).First();
                var fsz = BlockAssembly.EffectiveSize(frontStruct);
                string reason;
                if (asm.CheckPlacement("sensor_distance", frontStruct.X + fsz[0] - 1, frontStruct.Y, frontStruct.Z + fsz[2], 0, true, out reason))
                    dist = asm.Place("sensor_distance", frontStruct.X + fsz[0] - 1, frontStruct.Y, frontStruct.Z + fsz[2], 0);
                else
                    return false;
            }
            dist.Label = "前向避障测距";
            dist.Params = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                { "rangeMeters", 0.55 }, { "triggerDistanceM", 0.22 }, { "hysteresisMeters", 0.05 }
            };

            BlockInstance hb = null;
            string hbReason;
            if (asm.CheckPlacement("driver_hbridge", bat.X, bat.Y, bat.Z + BlockAssembly.EffectiveSize(bat)[2], 0, true, out hbReason))
                hb = asm.Place("driver_hbridge", bat.X, bat.Y, bat.Z + BlockAssembly.EffectiveSize(bat)[2], 0);
            else
            {
                for (var x = 0; x <= maxX && hb == null; x++)
                    for (var y = -1; y <= 4 && hb == null; y++)
                        for (var z = baseZ + 1; z <= baseZ + 3 && hb == null; z++)
                            if (asm.CheckPlacement("driver_hbridge", x, y, z, 0, true, out hbReason))
                                hb = asm.Place("driver_hbridge", x, y, z, 0);
            }
            if (hb == null) return false;
            hb.Label = "闭环避障 H 桥";
            hb.Params = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                { "rdsOnOhm", 0.12 }, { "triggerMode", 1.0 }
            };

            // Rewire cleanly: Battery -> (Switch) -> H-bridge & Distance Sensor; Distance OUT -> H-bridge IN2; H-bridge OUT1/2 -> Motors
            asm.Wires.Clear();
            var sw = asm.Instances.FirstOrDefault(b => b.Type == "switch_toggle");
            var posId = bat.Id;
            var posTerm = "+";
            if (sw != null)
            {
                asm.Wire(bat.Id, "+", sw.Id, "IN");
                posId = sw.Id;
                posTerm = "OUT";
            }
            asm.Wire(posId, posTerm, hb.Id, "VM");
            asm.Wire(hb.Id, "GND", bat.Id, "-");
            asm.Wire(posId, posTerm, dist.Id, "VCC");
            asm.Wire(dist.Id, "GND", bat.Id, "-");
            asm.Wire(dist.Id, "OUT", hb.Id, "IN2");
            foreach (var w in wheels)
            {
                asm.Wire(hb.Id, "OUT1", w.Id, "M+");
                asm.Wire(hb.Id, "OUT2", w.Id, "M-");
            }
            return true;
        }
    }
}
