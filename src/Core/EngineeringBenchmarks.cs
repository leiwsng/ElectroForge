using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class RunMetricsSnapshot
    {
        [DataMember(Name = "label", EmitDefaultValue = false, Order = 1)] public string Label { get; set; }
        [DataMember(Name = "totalMassKg", Order = 2)] public double TotalMassKg { get; set; }
        [DataMember(Name = "durationSeconds", Order = 3)] public double DurationSeconds { get; set; }
        [DataMember(Name = "maxDisplacementMeters", Order = 4)] public double MaxDisplacementMeters { get; set; }
        [DataMember(Name = "maxVerticalLiftMeters", Order = 5)] public double MaxVerticalLiftMeters { get; set; }
        [DataMember(Name = "peakSpeedMps", Order = 6)] public double PeakSpeedMps { get; set; }
        [DataMember(Name = "peakCurrentAmps", Order = 7)] public double PeakCurrentAmps { get; set; }
        [DataMember(Name = "minBusVolts", Order = 8)] public double MinBusVolts { get; set; }
        [DataMember(Name = "maxAbsPitchDeg", Order = 9)] public double MaxAbsPitchDeg { get; set; }
        [DataMember(Name = "maxAbsRollDeg", Order = 10)] public double MaxAbsRollDeg { get; set; }
        [DataMember(Name = "diverged", Order = 11)] public bool Diverged { get; set; }
        [DataMember(Name = "tippedOver", Order = 12)] public bool TippedOver { get; set; }
        [DataMember(Name = "comInsideSupport", Order = 13)] public bool ComInsideSupport { get; set; }
        [DataMember(Name = "stabilityMarginMeters", Order = 14)] public double StabilityMarginMeters { get; set; }
        [DataMember(Name = "frameCount", Order = 15)] public int FrameCount { get; set; }

        public static RunMetricsSnapshot FromFrames(BlockAssembly assembly, IList<SimFrame> frames, string label = null)
        {
            var hasBlocks = assembly != null && assembly.Instances != null && assembly.Instances.Count > 0;
            var stab = hasBlocks ? assembly.ComputeStability() : null;
            var snap = new RunMetricsSnapshot
            {
                Label = label ?? "试跑",
                TotalMassKg = assembly != null ? assembly.TotalMassKg() : 0.0,
                ComInsideSupport = stab == null || stab.IsComInsideSupport,
                StabilityMarginMeters = stab != null ? stab.StabilityMarginMeters : 0.0,
                FrameCount = frames == null ? 0 : frames.Count
            };
            if (frames == null || frames.Count == 0) return snap;

            var first = frames[0];
            var last = frames[frames.Count - 1];
            snap.DurationSeconds = Math.Max(0.0, last.TimeSeconds - first.TimeSeconds);

            var initPoses = first.Poses ?? new BodyPose[0];
            double maxDisp = 0.0;
            double maxLift = 0.0;
            double peakSpeed = 0.0;
            double peakI = 0.0;
            double minV = double.MaxValue;
            double maxPitch = 0.0;
            double maxRoll = 0.0;
            var diverged = false;

            for (var fi = 0; fi < frames.Count; fi++)
            {
                var fr = frames[fi];
                if (fr == null) continue;
                if (!Circuit.Finite(fr.SpeedMps) || !Circuit.Finite(fr.TotalCurrentAmps) || !Circuit.Finite(fr.BusVolts))
                    diverged = true;
                if (Circuit.Finite(fr.SpeedMps) && fr.SpeedMps > peakSpeed) peakSpeed = fr.SpeedMps;
                if (Circuit.Finite(fr.TotalCurrentAmps) && fr.TotalCurrentAmps > peakI) peakI = fr.TotalCurrentAmps;
                if (fr.PowerOn && Circuit.Finite(fr.BusVolts) && fr.BusVolts > 0.05 && fr.BusVolts < minV) minV = fr.BusVolts;
                if (Circuit.Finite(fr.PitchDeg) && Math.Abs(fr.PitchDeg) > maxPitch) maxPitch = Math.Abs(fr.PitchDeg);
                if (Circuit.Finite(fr.RollDeg) && Math.Abs(fr.RollDeg) > maxRoll) maxRoll = Math.Abs(fr.RollDeg);

                if (fr.Poses != null && initPoses.Length > 0)
                {
                    if (fr.Poses.Length > 0)
                    {
                        var p0 = fr.Poses[0];
                        var i0 = initPoses[0];
                        if (!Circuit.Finite(p0.X) || !Circuit.Finite(p0.Y) || !Circuit.Finite(p0.Z) ||
                            Math.Abs(p0.X) > 100 || Math.Abs(p0.Y) > 100 || Math.Abs(p0.Z) > 100)
                        {
                            diverged = true;
                        }
                        else
                        {
                            var d = Math.Sqrt(Math.Pow(p0.X - i0.X, 2) + Math.Pow(p0.Y - i0.Y, 2) + Math.Pow(p0.Z - i0.Z, 2));
                            if (d > maxDisp) maxDisp = d;
                        }
                    }
                    var bodyCount = Math.Min(fr.Poses.Length, initPoses.Length);
                    for (var bi = 0; bi < bodyCount; bi++)
                    {
                        var bp = fr.Poses[bi];
                        var ip = initPoses[bi];
                        if (!Circuit.Finite(bp.X) || !Circuit.Finite(bp.Y) || !Circuit.Finite(bp.Z) ||
                            Math.Abs(bp.X) > 100 || Math.Abs(bp.Y) > 100 || Math.Abs(bp.Z) > 100)
                        {
                            diverged = true;
                            continue;
                        }
                        var dz = bp.Z - ip.Z;
                        if (dz > maxLift) maxLift = dz;
                        var bd = Math.Sqrt(Math.Pow(bp.X - ip.X, 2) + Math.Pow(bp.Y - ip.Y, 2) + Math.Pow(bp.Z - ip.Z, 2));
                        if (bd > maxDisp) maxDisp = bd;
                    }
                }
            }

            snap.MaxDisplacementMeters = maxDisp;
            snap.MaxVerticalLiftMeters = maxLift;
            snap.PeakSpeedMps = peakSpeed;
            snap.PeakCurrentAmps = peakI;
            snap.MinBusVolts = minV < double.MaxValue ? minV : 0.0;
            snap.MaxAbsPitchDeg = maxPitch;
            snap.MaxAbsRollDeg = maxRoll;
            snap.Diverged = diverged;
            snap.TippedOver = maxPitch > 55.0 || maxRoll > 55.0;
            return snap;
        }

        public static string FormatComparison(RunMetricsSnapshot current, RunMetricsSnapshot previous)
        {
            if (current == null) return "尚无试跑记录。按 F5 试跑后自动记录关键指标并与上次对照。";
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            if (previous == null)
            {
                sb.AppendLine(string.Format(inv, "【本次试跑】时长 {0:0.00} s（共 {1} 帧）", current.DurationSeconds, current.FrameCount));
                sb.AppendLine(string.Format(inv, "• 总质量：{0:0.000} kg", current.TotalMassKg));
                sb.AppendLine(string.Format(inv, "• 最远位移：{0:0.000} m ｜ 最大举升：{1:0.000} m", current.MaxDisplacementMeters, current.MaxVerticalLiftMeters));
                sb.AppendLine(string.Format(inv, "• 峰值速度：{0:0.000} m/s", current.PeakSpeedMps));
                sb.AppendLine(string.Format(inv, "• 峰值电流：{0:0.00} A ｜ 最低母线：{1:0.00} V", current.PeakCurrentAmps, current.MinBusVolts));
                sb.Append(string.Format(inv, "• 状态：{0} ｜ {1}（倾角 {2:0.0}°/{3:0.0}°）",
                    current.Diverged ? "⚠ 发散" : "收敛稳定",
                    current.TippedOver ? "⚠ 倾翻" : "未倾翻",
                    current.MaxAbsPitchDeg, current.MaxAbsRollDeg));
                return sb.ToString();
            }

            Func<double, string, string> delta = (d, fmt) =>
                (d >= 0 ? "+" : "") + d.ToString(fmt, inv);

            sb.AppendLine("【本次 vs 上次 指标对照】");
            sb.AppendLine(string.Format(inv, "• 总质量：{0:0.000} vs {1:0.000} kg ({2})",
                current.TotalMassKg, previous.TotalMassKg, delta(current.TotalMassKg - previous.TotalMassKg, "0.000")));
            sb.AppendLine(string.Format(inv, "• 最远位移：{0:0.000} vs {1:0.000} m ({2})",
                current.MaxDisplacementMeters, previous.MaxDisplacementMeters, delta(current.MaxDisplacementMeters - previous.MaxDisplacementMeters, "0.000")));
            sb.AppendLine(string.Format(inv, "• 最大举升：{0:0.000} vs {1:0.000} m ({2})",
                current.MaxVerticalLiftMeters, previous.MaxVerticalLiftMeters, delta(current.MaxVerticalLiftMeters - previous.MaxVerticalLiftMeters, "0.000")));
            sb.AppendLine(string.Format(inv, "• 峰值速度：{0:0.000} vs {1:0.000} m/s ({2})",
                current.PeakSpeedMps, previous.PeakSpeedMps, delta(current.PeakSpeedMps - previous.PeakSpeedMps, "0.000")));
            sb.AppendLine(string.Format(inv, "• 峰值电流：{0:0.00} vs {1:0.00} A ({2})",
                current.PeakCurrentAmps, previous.PeakCurrentAmps, delta(current.PeakCurrentAmps - previous.PeakCurrentAmps, "0.00")));
            sb.AppendLine(string.Format(inv, "• 最低母线：{0:0.00} vs {1:0.00} V ({2})",
                current.MinBusVolts, previous.MinBusVolts, delta(current.MinBusVolts - previous.MinBusVolts, "0.00")));
            sb.Append(string.Format(inv, "• 稳定性：{0}/{1}（上次 {2}/{3}）",
                current.Diverged ? "发散" : "正常", current.TippedOver ? "倾翻" : "稳态",
                previous.Diverged ? "发散" : "正常", previous.TippedOver ? "倾翻" : "稳态"));
            return sb.ToString();
        }
    }

    [DataContract]
    public sealed class BenchmarkEvaluation
    {
        [DataMember(Name = "benchmarkKey", Order = 1)] public string BenchmarkKey { get; set; }
        [DataMember(Name = "title", Order = 2)] public string Title { get; set; }
        [DataMember(Name = "passed", Order = 3)] public bool Passed { get; set; }
        [DataMember(Name = "summary", Order = 4)] public string Summary { get; set; }
        [DataMember(Name = "checks", Order = 5)] public List<string> Checks { get; set; }
        [DataMember(Name = "ruleVersion", Order = 6)] public int RuleVersion { get; set; }
    }

    /// <summary>
    /// B3.1 Standard engineering benchmark examples (Climber, Lift, Two-Servo Arm)
    /// and pure physics-based criteria evaluation.
    /// </summary>
    public static class EngineeringBenchmarks
    {
        public const string ClimberKey = "bench-climber";
        public const string LiftKey = "bench-lift";
        public const string ArmKey = "bench-arm";
        public const int CurrentRuleVersion = 1;

        public static Project CreateBenchClimber()
        {
            var a = BlockAssembly.Create();
            // 12-deg climb slope + low speed bump
            a.Environment = new BlockEnvironment
            {
                Preset = BlockEnvironment.PresetClimb12,
                SlopeDegrees = 12.0,
                GroundFriction = 0.95,
                GravityMps2 = 9.81,
                Obstacles = new List<TerrainObstacle>
                {
                    new TerrainObstacle
                    {
                        Id = "climber_bump_1",
                        Kind = "box",
                        X = 0.28,
                        Y = 0.04,
                        LengthX = 0.025,
                        WidthY = 0.60,
                        HeightZ = 0.004,
                        Rgba = "0.86 0.58 0.16 1"
                    }
                }
            };

            // Rigid chassis plate + 500g ballast payload + 3S battery + toggle switch
            a.PlaceOnGrid("plate_100", 0, 0, 1, 0);
            var ballast = a.Place("ballast_500g", 2, 1, 2, 0);
            var bat = a.Place("battery_3s", 0, 3, 2, 0);
            a.SetBlockParam(bat.Id, "voltageV", 11.4);
            a.SetBlockParam(bat.Id, "internalResistanceOhm", 0.22);
            var sw = a.Place("switch_toggle", 0, 2, 2, 0);

            // Dual 90mm high-torque 775 drive wheels (left/right symmetric) + front/rear casters
            var wLeft = a.Place("wheel_90", 1, 5, 0, 0);
            var wRight = a.Place("wheel_90", 1, -2, 0, 0);
            a.Place("caster_wheel", -2, 1, 0, 0);
            a.Place("caster_wheel", 5, 1, 0, 0);

            // Closed power circuit: Battery(+) -> Switch -> Left/Right 775 motors -> Battery(-)
            a.Wire(bat.Id, "+", sw.Id, "IN");
            a.Wire(sw.Id, "OUT", wLeft.Id, "M+");
            a.Wire(sw.Id, "OUT", wRight.Id, "M+");
            a.Wire(wLeft.Id, "M-", bat.Id, "-");
            a.Wire(wRight.Id, "M-", bat.Id, "-");

            var p = Project.Create("差速驱动爬坡试验台 (bench-climber)");
            p.BenchmarkKey = ClimberKey;
            p.BenchmarkRuleVersion = CurrentRuleVersion;
            p.Blocks = a;
            int netCount;
            BlockCircuitSync.SyncToProject(a, p, out netCount);
            return p;
        }

        public static Project CreateBenchLift()
        {
            var a = BlockAssembly.Create();
            a.Environment = BlockEnvironment.Default();

            // Heavy grounded base plate + stabilizing ballast + battery + switch
            var basePlate = a.PlaceOnGrid("plate_100", 0, 0, 0, 0);
            a.Place("ballast_500g", 0, 0, 1, 0);
            var bat = a.Place("battery_3s", 0, 3, 1, 0);
            var sw = a.Place("switch_toggle", 3, 3, 1, 0);

            // Vertical linear actuator (orient rotating +X axis -> +Z) + 500g payload on top
            var vertOrient = FindOrientMappingXToZ();
            var lin = a.Place("linear_actuator", 2, 2, 1, vertOrient);
            var payload = a.Place("ballast_500g", 2, 2, 5, 0);

            // Explicit prismatic constraint along +Z with [0, 0.06] m stroke
            a.AddConstraint(BlockConstraint.Prismatic, basePlate.Id, lin.Id, 0, 0, 1, "lift_screw_slide",
                hasLimits: true, lowerLimit: 0.0, upperLimit: 0.06, damping: 0.15, stiffness: 0.0, enabled: true);

            a.Wire(bat.Id, "+", sw.Id, "IN");
            a.Wire(sw.Id, "OUT", lin.Id, "M+");
            a.Wire(lin.Id, "M-", bat.Id, "-");

            var p = Project.Create("电动丝杆升降台 (bench-lift)");
            p.BenchmarkKey = LiftKey;
            p.BenchmarkRuleVersion = CurrentRuleVersion;
            p.Blocks = a;
            int netCount;
            BlockCircuitSync.SyncToProject(a, p, out netCount);
            return p;
        }

        public static Project CreateBenchArm()
        {
            var a = BlockAssembly.Create();
            a.Environment = BlockEnvironment.Default();

            // Heavy grounded base with balanced 2x500g counterweights
            var basePlate = a.PlaceOnGrid("plate_100", 0, 0, 0, 0);
            a.Place("ballast_500g", 0, 0, 1, 0);
            a.Place("ballast_500g", 3, 3, 1, 0);
            var bat = a.Place("battery_3s", 0, 3, 1, 0);
            var sw = a.Place("switch_toggle", 3, 0, 1, 0);

            // Two-stage servo arm: base -> shoulder servo -> upper arm -> elbow servo -> forearm
            var shoulder = a.Place("hinge_servo", 2, 2, 1, 0);
            var upperArm = a.Place("beam_2020_short", 2, 2, 3, 0);
            var elbow = a.Place("hinge_servo", 4, 2, 4, 0);
            a.Place("beam_2020_short", 4, 2, 6, 0);

            a.AddConstraint(BlockConstraint.Revolute, basePlate.Id, shoulder.Id, 0, 1, 0, "arm_shoulder",
                hasLimits: true, lowerLimit: -0.7, upperLimit: 0.7, damping: 0.05, enabled: true);
            a.AddConstraint(BlockConstraint.Revolute, upperArm.Id, elbow.Id, 0, 1, 0, "arm_elbow",
                hasLimits: true, lowerLimit: -0.9, upperLimit: 0.9, damping: 0.05, enabled: true);

            a.Wire(bat.Id, "+", sw.Id, "IN");
            a.Wire(sw.Id, "OUT", shoulder.Id, "VCC");
            a.Wire(sw.Id, "OUT", elbow.Id, "VCC");
            a.Wire(shoulder.Id, "GND", bat.Id, "-");
            a.Wire(elbow.Id, "GND", bat.Id, "-");

            a.Inputs.Add(new BlockInput { BlockId = shoulder.Id, Source = "throttle" });
            a.Inputs.Add(new BlockInput { BlockId = elbow.Id, Source = "steer" });

            var p = Project.Create("双舵机机械臂 (bench-arm)");
            p.BenchmarkKey = ArmKey;
            p.BenchmarkRuleVersion = CurrentRuleVersion;
            p.Blocks = a;
            int netCount;
            BlockCircuitSync.SyncToProject(a, p, out netCount);
            return p;
        }

        public static string NormalizeBenchmarkKey(string benchmarkKey)
        {
            if (string.IsNullOrWhiteSpace(benchmarkKey)) return null;
            var k = benchmarkKey.Trim().ToLowerInvariant();
            if (k == ClimberKey) return ClimberKey;
            if (k == LiftKey) return LiftKey;
            if (k == ArmKey) return ArmKey;
            return null;
        }

        public static string ResolveBenchmarkKey(Project project)
        {
            if (project == null) return null;
            return NormalizeBenchmarkKey(project.BenchmarkKey);
        }

        public static int ResolveRuleVersion(Project project)
        {
            if (project == null || project.BenchmarkRuleVersion <= 0) return CurrentRuleVersion;
            return project.BenchmarkRuleVersion;
        }

        public static BenchmarkEvaluation Evaluate(Project project, RunMetricsSnapshot metrics)
        {
            var key = ResolveBenchmarkKey(project);
            if (string.IsNullOrEmpty(key)) return null;
            return Evaluate(key, metrics, ResolveRuleVersion(project));
        }

        public static BenchmarkEvaluation Evaluate(string benchmarkKey, RunMetricsSnapshot metrics, int ruleVersion = CurrentRuleVersion)
        {
            var normalizedKey = NormalizeBenchmarkKey(benchmarkKey);
            if (string.IsNullOrWhiteSpace(normalizedKey) || metrics == null) return null;
            var effectiveRuleVersion = ruleVersion > 0 ? ruleVersion : CurrentRuleVersion;
            var inv = CultureInfo.InvariantCulture;
            var checks = new List<string>();
            if (normalizedKey == ClimberKey)
            {
                var okDisp = metrics.MaxDisplacementMeters >= 0.6;
                var okVolt = metrics.MinBusVolts >= 9.0;
                var okStable = !metrics.Diverged && !metrics.TippedOver;
                checks.Add((okDisp ? "✓ " : "✗ ") + string.Format(inv, "12° 爬坡位移 {0:0.000} m（目标 ≥ 0.600 m）", metrics.MaxDisplacementMeters));
                checks.Add((okVolt ? "✓ " : "✗ ") + string.Format(inv, "最低母线电压 {0:0.00} V（目标 ≥ 9.00 V）", metrics.MinBusVolts));
                checks.Add((okStable ? "✓ " : "✗ ") + "无发散/无倾翻");
                var pass = okDisp && okVolt && okStable;
                return new BenchmarkEvaluation
                {
                    BenchmarkKey = ClimberKey,
                    RuleVersion = effectiveRuleVersion,
                    Title = "差速驱动爬坡试验台工况达标检查",
                    Passed = pass,
                    Checks = checks,
                    Summary = (pass ? "✓ 工况达标：" : "✗ 尚未达标：") + string.Join("；", checks)
                };
            }
            if (normalizedKey == LiftKey)
            {
                var okLift = metrics.MaxVerticalLiftMeters >= 0.05;
                var okCom = metrics.ComInsideSupport;
                var okStable = !metrics.Diverged && !metrics.TippedOver;
                checks.Add((okLift ? "✓ " : "✗ ") + string.Format(inv, "500g 载荷举升 {0:0.000} m（目标 ≥ 0.050 m）", metrics.MaxVerticalLiftMeters));
                checks.Add((okCom ? "✓ " : "✗ ") + "质心保持在支撑多边形内");
                checks.Add((okStable ? "✓ " : "✗ ") + "平稳无发散");
                var pass = okLift && okCom && okStable;
                return new BenchmarkEvaluation
                {
                    BenchmarkKey = LiftKey,
                    RuleVersion = effectiveRuleVersion,
                    Title = "电动丝杆升降台工况达标检查",
                    Passed = pass,
                    Checks = checks,
                    Summary = (pass ? "✓ 工况达标：" : "✗ 尚未达标：") + string.Join("；", checks)
                };
            }
            if (normalizedKey == ArmKey)
            {
                var okMotion = metrics.MaxDisplacementMeters >= 0.015 || metrics.MaxVerticalLiftMeters >= 0.01;
                var okCom = metrics.ComInsideSupport;
                var okStable = !metrics.Diverged && !metrics.TippedOver;
                checks.Add((okMotion ? "✓ " : "✗ ") + string.Format(inv, "两级关节有效位移 {0:0.000} m / 高度变化 {1:0.000} m", metrics.MaxDisplacementMeters, metrics.MaxVerticalLiftMeters));
                checks.Add((okCom ? "✓ " : "✗ ") + "底座质心稳定（裕度 " + (metrics.StabilityMarginMeters * 1000.0).ToString("0.0", inv) + " mm）");
                checks.Add((okStable ? "✓ " : "✗ ") + "无倾翻/无穿模发散");
                var pass = okMotion && okCom && okStable;
                return new BenchmarkEvaluation
                {
                    BenchmarkKey = ArmKey,
                    RuleVersion = effectiveRuleVersion,
                    Title = "双舵机机械臂工况达标检查",
                    Passed = pass,
                    Checks = checks,
                    Summary = (pass ? "✓ 工况达标：" : "✗ 尚未达标：") + string.Join("；", checks)
                };
            }
            return null;
        }

        private static int FindOrientMappingXToZ()
        {
            for (var o = 0; o < 24; o++)
            {
                var v = BlockOrientation.RotateVector(o, 1, 0, 0);
                if (v[0] == 0 && v[1] == 0 && v[2] == 1) return o;
            }
            return 0;
        }
    }
}
