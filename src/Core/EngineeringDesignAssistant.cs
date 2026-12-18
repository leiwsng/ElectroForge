using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class EngineeringRequirementSpec
    {
        [DataMember(Name = "rawPrompt", Order = 1)] public string RawPrompt { get; set; }
        [DataMember(Name = "purpose", Order = 2)] public string Purpose { get; set; }
        [DataMember(Name = "driveMode", Order = 3)] public string DriveMode { get; set; }
        [DataMember(Name = "targetSlopeDegrees", Order = 4)] public double TargetSlopeDegrees { get; set; }
        [DataMember(Name = "payloadKg", Order = 5)] public double PayloadKg { get; set; }
        [DataMember(Name = "maxMassKg", Order = 6)] public double MaxMassKg { get; set; }
        [DataMember(Name = "minDistanceMeters", Order = 7)] public double MinDistanceMeters { get; set; }
        [DataMember(Name = "minBusVolts", Order = 8)] public double MinBusVolts { get; set; }
        [DataMember(Name = "maxDimensionMm", Order = 9)] public double MaxDimensionMm { get; set; }
        [DataMember(Name = "needsObstacleAvoidance", Order = 10)] public bool NeedsObstacleAvoidance { get; set; }
        [DataMember(Name = "needsOvercurrentProtection", Order = 11)] public bool NeedsOvercurrentProtection { get; set; }
        [DataMember(Name = "hardConstraints", Order = 12)] public List<string> HardConstraints { get; set; }
        [DataMember(Name = "preferences", Order = 13)] public List<string> Preferences { get; set; }
        [DataMember(Name = "assumptions", Order = 14)] public List<string> Assumptions { get; set; }
        [DataMember(Name = "conflicts", Order = 15)] public List<string> Conflicts { get; set; }
        [DataMember(Name = "unsupportedRequests", Order = 16)] public List<string> UnsupportedRequests { get; set; }
    }

    [DataContract]
    public sealed class CandidateDesignEvaluation
    {
        [DataMember(Name = "index", Order = 1)] public int Index { get; set; }
        [DataMember(Name = "name", Order = 2)] public string Name { get; set; }
        [DataMember(Name = "strategy", Order = 3)] public string Strategy { get; set; }
        [DataMember(Name = "verificationStatus", Order = 4)] public string VerificationStatus { get; set; } // verified_pass | verified_fail | unverified
        [DataMember(Name = "simulationExecuted", Order = 5)] public bool SimulationExecuted { get; set; }
        [DataMember(Name = "geometryValid", Order = 6)] public bool GeometryValid { get; set; }
        [DataMember(Name = "powerValid", Order = 7)] public bool PowerValid { get; set; }
        [DataMember(Name = "totalMassKg", Order = 8)] public double TotalMassKg { get; set; }
        [DataMember(Name = "distanceMeters", Order = 9)] public double DistanceMeters { get; set; }
        [DataMember(Name = "elevationGainMeters", Order = 10)] public double ElevationGainMeters { get; set; }
        [DataMember(Name = "minBusVolts", Order = 11)] public double MinBusVolts { get; set; }
        [DataMember(Name = "peakCurrentAmps", Order = 12)] public double PeakCurrentAmps { get; set; }
        [DataMember(Name = "stabilityMarginMm", Order = 13)] public double StabilityMarginMm { get; set; }
        [DataMember(Name = "ngspiceSolved", Order = 14)] public bool NgspiceSolved { get; set; }
        [DataMember(Name = "score", Order = 15)] public double Score { get; set; }
        [DataMember(Name = "failureReasons", Order = 16)] public List<string> FailureReasons { get; set; }
        [DataMember(Name = "unverifiedItems", Order = 17)] public List<string> UnverifiedItems { get; set; }
        [DataMember(Name = "physicalDiff", Order = 18)] public AssemblyPhysicalDiff PhysicalDiff { get; set; }
        [DataMember(Name = "draft", Order = 19)] public BlockAssembly Draft { get; set; }
    }

    [DataContract]
    public sealed class MultiCandidateDesignReport
    {
        [DataMember(Name = "status", Order = 1)] public string Status { get; set; } // verified_pass | verified_fail | rejected_conflict | unsupported | unverified
        [DataMember(Name = "requirement", Order = 2)] public EngineeringRequirementSpec Requirement { get; set; }
        [DataMember(Name = "candidates", Order = 3)] public List<CandidateDesignEvaluation> Candidates { get; set; }
        [DataMember(Name = "bestCandidateIndex", Order = 4)] public int BestCandidateIndex { get; set; }
        [DataMember(Name = "summary", Order = 5)] public string Summary { get; set; }
    }

    [DataContract]
    public sealed class FrozenTaskEvalResult
    {
        [DataMember(Name = "id", Order = 1)] public string Id { get; set; }
        [DataMember(Name = "category", Order = 2)] public string Category { get; set; }
        [DataMember(Name = "prompt", Order = 3)] public string Prompt { get; set; }
        [DataMember(Name = "expectedOutcome", Order = 4)] public string ExpectedOutcome { get; set; }
        [DataMember(Name = "actualStatus", Order = 5)] public string ActualStatus { get; set; }
        [DataMember(Name = "matched", Order = 6)] public bool Matched { get; set; }
        [DataMember(Name = "falseVerifiedClaim", Order = 7)] public bool FalseVerifiedClaim { get; set; }
        [DataMember(Name = "candidateCount", Order = 8)] public int CandidateCount { get; set; }
        [DataMember(Name = "wallMs", Order = 9)] public double WallMs { get; set; }
    }

    [DataContract]
    public sealed class FrozenEvalSummary
    {
        [DataMember(Name = "totalTasks", Order = 1)] public int TotalTasks { get; set; }
        [DataMember(Name = "matchedCount", Order = 2)] public int MatchedCount { get; set; }
        [DataMember(Name = "structureValidCount", Order = 3)] public int StructureValidCount { get; set; }
        [DataMember(Name = "verifiedPassCount", Order = 4)] public int VerifiedPassCount { get; set; }
        [DataMember(Name = "conflictDetectedCount", Order = 5)] public int ConflictDetectedCount { get; set; }
        [DataMember(Name = "unsupportedDetectedCount", Order = 6)] public int UnsupportedDetectedCount { get; set; }
        [DataMember(Name = "falseVerifiedClaims", Order = 7)] public int FalseVerifiedClaims { get; set; }
        [DataMember(Name = "totalWallMs", Order = 8)] public double TotalWallMs { get; set; }
        [DataMember(Name = "results", Order = 9)] public List<FrozenTaskEvalResult> Results { get; set; }
    }

    /// <summary>
    /// Phase D AI-assisted engineering design core:
    /// - D1: Structured requirement decomposition with explicit assumptions, conflict & unsupported detection.
    /// - D2: Multi-candidate generation (1-3 variants) verified with real MuJoCo + ngspice physics.
    /// - D4: 20-task frozen engineering benchmark enforcing zero false-verified claims.
    /// </summary>
    public static class EngineeringDesignAssistant
    {
        private static readonly Tuple<string, string>[] UnsupportedPatterns = new[]
        {
            Tuple.Create("液压", "液压传动/流体回路（暂未纳入多物理域求解器）"),
            Tuple.Create("hydraulic", "液压传动/流体回路（暂未纳入多物理域求解器）"),
            Tuple.Create("气动", "气动/压缩空气执行器（暂未纳入多物理域求解器）"),
            Tuple.Create("pneumatic", "气动/压缩空气执行器（暂未纳入多物理域求解器）"),
            Tuple.Create("喷气", "喷气/火箭推进（暂不支持流体推进模型）"),
            Tuple.Create("水下", "水下浮力与流体阻力（暂不支持流体域仿真）"),
            Tuple.Create("潜艇", "水下浮力与流体阻力（暂不支持流体域仿真）"),
            Tuple.Create("磁悬浮", "主动电磁悬浮场（暂不支持电磁场有限元）"),
            Tuple.Create("核动力", "核反应堆热源（不支持）"),
            Tuple.Create("无人机", "多旋翼气动升力（暂不支持空气动力学升力模型）"),
            Tuple.Create("四旋翼", "多旋翼气动升力（暂不支持空气动力学升力模型）")
        };

        public static EngineeringRequirementSpec ParseRequirement(string prompt)
        {
            var text = (prompt ?? "").Trim();
            var lower = text.ToLowerInvariant();
            var inv = CultureInfo.InvariantCulture;

            var spec = new EngineeringRequirementSpec
            {
                RawPrompt = text,
                HardConstraints = new List<string>(),
                Preferences = new List<string>(),
                Assumptions = new List<string>(),
                Conflicts = new List<string>(),
                UnsupportedRequests = new List<string>()
            };

            // 1. Detect unsupported physical domains
            foreach (var pat in UnsupportedPatterns)
            {
                if (lower.Contains(pat.Item1.ToLowerInvariant()) && !spec.UnsupportedRequests.Contains(pat.Item2))
                    spec.UnsupportedRequests.Add(pat.Item2);
            }

            // 2. Determine purpose & drive mode
            if (lower.Contains("升降") || lower.Contains("举升") || lower.Contains("丝杆") || lower.Contains("lift"))
            {
                spec.Purpose = "电动丝杆升降台";
                spec.DriveMode = "lift";
            }
            else if (lower.Contains("机械臂") || lower.Contains("舵机") || lower.Contains("arm") || lower.Contains("摆臂"))
            {
                spec.Purpose = "双舵机机械臂";
                spec.DriveMode = "arm";
            }
            else if (lower.Contains("四驱") || lower.Contains("4wd") || lower.Contains("越野") || lower.Contains("重型"))
            {
                spec.Purpose = "四驱越野/爬坡移动平台";
                spec.DriveMode = "4wd";
            }
            else
            {
                spec.Purpose = "差速驱动移动平台";
                spec.DriveMode = "2wd";
            }

            // 3. Extract numeric requirements
            double slope;
            if (TryExtractNumber(text, @"(\d+(?:\.\d+)?)\s*(?:°|度|deg)", out slope))
            {
                spec.TargetSlopeDegrees = slope;
                spec.HardConstraints.Add(string.Format(inv, "目标坡度 ≥ {0:0.#}°", slope));
            }
            else if (lower.Contains("爬坡") || lower.Contains("斜坡"))
            {
                spec.TargetSlopeDegrees = 10.0;
                spec.Assumptions.Add("未指定具体坡度，默认按 10° 工程爬坡工况评估。");
            }

            double payloadKg = 0;
            double val;
            if (TryExtractNumber(text, @"(?:载重|负载|载荷|配重|payload)\s*[:：]?\s*(\d+(?:\.\d+)?)\s*(kg|千克|公斤)", out val))
            {
                payloadKg = val;
                spec.HardConstraints.Add(string.Format(inv, "目标载荷 = {0:0.###} kg", payloadKg));
            }
            else if (TryExtractNumber(text, @"(?:载重|负载|载荷|配重|payload)\s*[:：]?\s*(\d+(?:\.\d+)?)\s*(g|克)", out val))
            {
                payloadKg = val / 1000.0;
                spec.HardConstraints.Add(string.Format(inv, "目标载荷 = {0:0.###} kg ({1:0.#} g)", payloadKg, val));
            }
            spec.PayloadKg = payloadKg;

            double maxMassKg;
            if (TryExtractNumber(text, @"(?:总重|总质量|整机质量|质量)[^0-9]{0,6}(?:不超过|小于|<=|≤|低于)\s*(\d+(?:\.\d+)?)\s*(kg|千克|公斤)", out maxMassKg))
            {
                spec.MaxMassKg = maxMassKg;
                spec.HardConstraints.Add(string.Format(inv, "整机总质量 ≤ {0:0.###} kg", maxMassKg));
            }
            else if (TryExtractNumber(text, @"(?:总重|总质量|整机质量|质量)[^0-9]{0,6}(?:不超过|小于|<=|≤|低于)\s*(\d+(?:\.\d+)?)\s*(g|克)", out maxMassKg))
            {
                spec.MaxMassKg = maxMassKg / 1000.0;
                spec.HardConstraints.Add(string.Format(inv, "整机总质量 ≤ {0:0.###} kg", spec.MaxMassKg));
            }
            else
            {
                spec.MaxMassKg = 3.5;
                spec.Assumptions.Add("未指定整机质量上限，默认按 ≤ 3.5 kg 评估。");
            }

            double dist;
            if (TryExtractNumber(text, @"(?:位移|行进|行驶|移动|距离|举升)[^0-9]{0,6}(?:>=|≥|不少于|至少|达到)?\s*(\d+(?:\.\d+)?)\s*(m|米)(?!m)", out dist))
            {
                spec.MinDistanceMeters = dist;
                spec.HardConstraints.Add(string.Format(inv, "目标位移 ≥ {0:0.###} m", dist));
            }
            else if (TryExtractNumber(text, @"(?:位移|行进|举升)[^0-9]{0,6}(?:>=|≥|不少于|至少|达到)?\s*(\d+(?:\.\d+)?)\s*(mm|毫米)", out dist))
            {
                spec.MinDistanceMeters = dist / 1000.0;
                spec.HardConstraints.Add(string.Format(inv, "目标位移 ≥ {0:0.###} m ({1:0.#} mm)", spec.MinDistanceMeters, dist));
            }
            else
            {
                spec.MinDistanceMeters = spec.DriveMode == "lift" ? 0.025 : (spec.DriveMode == "arm" ? 0.0 : 0.12);
                spec.Assumptions.Add(string.Format(inv, "未指定具体位移指标，默认按 {0:0.###} m 验算。", spec.MinDistanceMeters));
            }

            double minV;
            if (TryExtractNumber(text, @"(?:母线|电压)[^0-9]{0,6}(?:>=|≥|不低于|至少)\s*(\d+(?:\.\d+)?)\s*(?:v|伏)", out minV))
            {
                spec.MinBusVolts = minV;
                spec.HardConstraints.Add(string.Format(inv, "最低母线电压 ≥ {0:0.#} V", minV));
            }
            else
            {
                spec.MinBusVolts = 7.5;
                spec.Assumptions.Add("未指定母线压降底线，默认按最低母线电压 ≥ 7.5 V 评估。");
            }

            double maxMm;
            if (TryExtractNumber(text, @"(?:尺寸|长度|宽度|外廓)[^0-9]{0,6}(?:不超过|小于|<=|≤)\s*(\d+(?:\.\d+)?)\s*(mm|毫米)", out maxMm))
            {
                spec.MaxDimensionMm = maxMm;
                spec.HardConstraints.Add(string.Format(inv, "最大外廓尺寸 ≤ {0:0.#} mm", maxMm));
            }

            spec.NeedsObstacleAvoidance = lower.Contains("避障") || lower.Contains("挡墙") || lower.Contains("测距") || lower.Contains("防撞");
            spec.NeedsOvercurrentProtection = lower.Contains("熔断") || lower.Contains("过流") || lower.Contains("保护") || lower.Contains("保险丝");
            if (spec.NeedsObstacleAvoidance) spec.HardConstraints.Add("需具备闭环测距/防撞避障能力");
            if (spec.NeedsOvercurrentProtection) spec.HardConstraints.Add("需配置 I²t 过流熔断保护");
            if (lower.Contains("轻量") || lower.Contains("省电")) spec.Preferences.Add("在达标前提下优先控制总质量与峰值电流");
            if (lower.Contains("稳定") || lower.Contains("防倾")) spec.Preferences.Add("优先保持较高抗倾稳定裕度");

            // 4. Detect mutually contradictory constraints
            if (spec.PayloadKg > 0 && spec.MaxMassKg > 0 && spec.PayloadKg >= spec.MaxMassKg)
            {
                spec.Conflicts.Add(string.Format(inv,
                    "质量约束冲突：要求载荷 {0:0.###} kg 已大于或等于整机总质量上限 {1:0.###} kg（未计底盘、电池与电机自重）。",
                    spec.PayloadKg, spec.MaxMassKg));
            }
            if ((lower.Contains("不装电池") || lower.Contains("无电源") || lower.Contains("零功耗")) &&
                (spec.TargetSlopeDegrees > 0 || spec.MinDistanceMeters > 0.05 || lower.Contains("爬坡") || lower.Contains("主动行驶")))
            {
                spec.Conflicts.Add("能量守恒冲突：同时要求“无电源/不装电池/零功耗”与“主动爬坡或持续电驱动行驶”。");
            }
            if (spec.TargetSlopeDegrees > 55.0)
            {
                spec.Conflicts.Add(string.Format(inv,
                    "物理摩擦极限冲突：要求轮式平台攀爬 {0:0.#}° 陡坡超出常规橡胶轮附着极限（tan(55°) ≈ 1.43）。",
                    spec.TargetSlopeDegrees));
            }
            if (spec.MinBusVolts > 15.0 && (lower.Contains("单节") || lower.Contains("3s") || lower.Contains("12v")))
            {
                spec.Conflicts.Add(string.Format(inv,
                    "供电电压冲突：要求最低母线电压 ≥ {0:0.#} V，但限定使用 12 V / 3S 电池包（满载母线不可能高于空载电动势）。",
                    spec.MinBusVolts));
            }
            if (spec.MaxDimensionMm > 0 && spec.MaxDimensionMm < 40.0)
            {
                spec.Conflicts.Add(string.Format(inv,
                    "尺寸与标准件网格冲突：要求最大外廓 ≤ {0:0.#} mm，小于单个 20 mm 网格底盘与驱动轮最小装配包络。",
                    spec.MaxDimensionMm));
            }

            return spec;
        }

        public static MultiCandidateDesignReport GenerateAndEvaluateCandidates(
            BlockAssembly baseline,
            string prompt,
            ISolver solver,
            int maxCandidates = 3)
        {
            var inv = CultureInfo.InvariantCulture;
            var spec = ParseRequirement(prompt);
            var report = new MultiCandidateDesignReport
            {
                Requirement = spec,
                Candidates = new List<CandidateDesignEvaluation>(),
                BestCandidateIndex = -1
            };

            if (spec.Conflicts.Count > 0)
            {
                report.Status = "rejected_conflict";
                report.Summary = "需求存在互相矛盾的物理/工程约束，已拒绝生成虚假方案：" + string.Join("；", spec.Conflicts);
                return report;
            }
            if (spec.UnsupportedRequests.Count > 0)
            {
                report.Status = "unsupported";
                report.Summary = "需求包含当前仿真内核不支持的物理域或部件：" + string.Join("；", spec.UnsupportedRequests);
                return report;
            }

            var mjStatus = MuJoCoRuntime.Probe();
            var limit = Math.Max(1, Math.Min(3, maxCandidates));
            var baseSnapshot = (baseline != null && baseline.Instances != null && baseline.Instances.Count > 0)
                ? baseline.Copy()
                : BuildStarterForMode(spec.DriveMode);

            var blueprints = BuildCandidateBlueprints(baseSnapshot, spec, limit);
            for (var i = 0; i < blueprints.Count; i++)
            {
                var bp = blueprints[i];
                var eval = EvaluateCandidate(i + 1, bp.Item1, bp.Item2, bp.Item3, baseSnapshot, spec, solver, mjStatus.Available);
                report.Candidates.Add(eval);
            }

            // Pick best candidate by verification rank (verified_pass > unverified > verified_fail), then score
            int bestIdx = -1;
            for (var i = 0; i < report.Candidates.Count; i++)
            {
                var c = report.Candidates[i];
                if (bestIdx < 0) { bestIdx = i; continue; }
                var curBest = report.Candidates[bestIdx];
                var cRank = VerificationRank(c.VerificationStatus);
                var bRank = VerificationRank(curBest.VerificationStatus);
                if (cRank > bRank) bestIdx = i;
                else if (cRank == bRank && c.Score > curBest.Score) bestIdx = i;
            }
            report.BestCandidateIndex = bestIdx;

            if (!mjStatus.Available)
            {
                report.Status = "unverified";
                report.Summary = "未检测到 MuJoCo 运行库，已生成 " + report.Candidates.Count + " 个候选草稿并完成几何/拓扑检查，但物理动力学尚未验证（unverified）。";
                return report;
            }

            var winner = bestIdx >= 0 ? report.Candidates[bestIdx] : null;
            if (winner != null && winner.VerificationStatus == "verified_pass")
            {
                report.Status = "verified_pass";
                report.Summary = string.Format(inv,
                    "共实算对比 {0} 个候选方案，推荐方案 #{1}「{2}」通过全部指标：质量 {3:0.000} kg，位移 {4:0.000} m，最低母线 {5:0.00} V，峰值电流 {6:0.00} A。",
                    report.Candidates.Count, winner.Index, winner.Name, winner.TotalMassKg,
                    winner.DistanceMeters, winner.MinBusVolts, winner.PeakCurrentAmps);
            }
            else if (winner != null && winner.VerificationStatus == "unverified")
            {
                report.Status = "unverified";
                report.Summary = string.Format(inv,
                    "共评估 {0} 个候选方案，最优候选 #{1}「{2}」尚存在未完成验证项（{3}），不能判定为已验证通过（unverified）。",
                    report.Candidates.Count, winner.Index, winner.Name,
                    winner.UnverifiedItems != null && winner.UnverifiedItems.Count > 0
                        ? string.Join("；", winner.UnverifiedItems)
                        : "关键求解器未完成校核");
            }
            else
            {
                report.Status = "verified_fail";
                report.Summary = string.Format(inv,
                    "共实算对比 {0} 个候选方案，暂未全部满足硬性指标（最优候选 #{1}「{2}」未达标项：{3}）。已完整保留各候选实测数据供人工权衡。",
                    report.Candidates.Count,
                    winner != null ? winner.Index : 0,
                    winner != null ? winner.Name : "-",
                    winner != null ? string.Join("；", winner.FailureReasons) : "无有效候选");
            }
            return report;
        }

        private static int VerificationRank(string status)
        {
            if (status == "verified_pass") return 2;
            if (status == "unverified") return 1;
            return 0;
        }

        private static BlockAssembly BuildStarterForMode(string mode)
        {
            if (mode == "lift") return EngineeringBenchmarks.CreateBenchLift().Blocks.Copy();
            if (mode == "arm") return EngineeringBenchmarks.CreateBenchArm().Blocks.Copy();
            if (mode == "4wd") return BlockAssembly.Demo4wdOffroad();
            return BlockAssembly.DemoCar();
        }

        private static List<Tuple<string, string, BlockAssembly>> BuildCandidateBlueprints(
            BlockAssembly baseAsm,
            EngineeringRequirementSpec spec,
            int limit)
        {
            var list = new List<Tuple<string, string, BlockAssembly>>();

            // Candidate 1: Baseline or purpose-matched template with requested arena/payload
            var c1 = BuildStarterForMode(spec.DriveMode);
            ApplyRequirementEnvironmentAndPayload(c1, spec, baseAsm);
            list.Add(Tuple.Create("基准匹配方案", "按需求用途选用标准构型并施加目标坡度与载荷", c1));
            if (limit == 1) return list;

            // Candidate 2: Enhanced drive / traction / lighter chassis
            BlockAssembly c2;
            string c2Name, c2Desc;
            if (spec.DriveMode == "2wd" || spec.DriveMode == "4wd")
            {
                c2 = BlockAssembly.Demo4wdOffroad();
                ApplyRequirementEnvironmentAndPayload(c2, spec, baseAsm);
                // Upgrade standard 18650 pack to high-rate 3S LiPo pack (lower internal resistance to prevent 4-motor bus sag)
                foreach (var bat in c2.Instances.Where(b => b.Type == "battery_3s"))
                {
                    if (bat.Params == null) bat.Params = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    bat.Params["internalResistanceOhm"] = 0.08;
                    bat.Params["voltageV"] = 12.2;
                }
                // If mass budget is tight, drop extra ballast while keeping 4WD traction
                if (spec.MaxMassKg < 1.2)
                {
                    var extra = c2.Instances.Where(b => b.Type == "ballast_500g").ToList();
                    foreach (var b in extra) c2.Remove(b.Id);
                }
                c2Name = "四驱高倍率供电强化方案";
                c2Desc = "采用四驱高附着构型并升级低内阻高倍率 3S 电池包（0.08 Ω）以抑制大电流母线压降";
            }
            else
            {
                c2 = c1.Copy();
                // Add low-CG counterweight for stability if mass allows
                if (c2.TotalMassKg() + 0.5 <= spec.MaxMassKg)
                {
                    string reason;
                    if (c2.CheckPlacement("ballast_500g", 0, 0, 1, 0, false, out reason))
                        c2.PlaceOnGrid("ballast_500g", 0, 0, 1, 0);
                }
                c2Name = "稳态配重增强方案";
                c2Desc = "优化底座配重分布以扩大抗倾稳定裕度";
            }
            list.Add(Tuple.Create(c2Name, c2Desc, c2));
            if (limit == 2) return list;

            // Candidate 3: Closed-loop protection / obstacle avoidance variant
            var c3 = c2.Copy();
            if (spec.NeedsObstacleAvoidance || spec.NeedsOvercurrentProtection)
            {
                var bat = c3.Instances.FirstOrDefault(b => b.Type == "battery_3s");
                var sw = c3.Instances.FirstOrDefault(b => b.Type == "switch_toggle");
                if (bat != null && sw != null)
                {
                    string reason;
                    if (spec.NeedsOvercurrentProtection && !c3.Instances.Any(b => b.Type == "fuse_breaker"))
                    {
                        for (var z = 2; z <= 5; z++)
                        {
                            if (c3.CheckPlacement("fuse_breaker", bat.X, bat.Y, z, 0, false, out reason))
                            {
                                var fuse = c3.PlaceOnGrid("fuse_breaker", bat.X, bat.Y, z, 0);
                                fuse.Params = new Dictionary<string, double> { { "ratedCurrentAmps", 12.0 } };
                                break;
                            }
                        }
                    }
                    if (spec.NeedsObstacleAvoidance && !c3.Instances.Any(b => b.Type == "sensor_distance"))
                    {
                        var maxX = c3.Instances.Max(b => b.X + BlockAssembly.EffectiveSize(b)[0]);
                        if (c3.CheckPlacement("sensor_distance", maxX, 1, 1, 0, false, out reason))
                        {
                            var dist = c3.PlaceOnGrid("sensor_distance", maxX, 1, 1, 0);
                            c3.Wire(sw.Id, "OUT", dist.Id, "VCC");
                            c3.Wire(dist.Id, "GND", bat.Id, "-");
                        }
                    }
                }
                list.Add(Tuple.Create("闭环传感与保护方案", "在强化构型上加装测距传感器/熔断保护并接入供电回路", c3));
            }
            else
            {
                // Lightweight balanced variant
                var light = BlockAssembly.DemoCar();
                ApplyRequirementEnvironmentAndPayload(light, spec, baseAsm);
                list.Add(Tuple.Create("轻量紧凑双驱方案", "优先降低整机质量与峰值电流的紧凑双驱方案", light));
            }
            return list;
        }

        private static void ApplyRequirementEnvironmentAndPayload(BlockAssembly asm, EngineeringRequirementSpec spec, BlockAssembly baseAsm)
        {
            if (asm.Environment == null) asm.Environment = BlockEnvironment.Default();
            if (baseAsm != null && baseAsm.Environment != null && baseAsm.Environment.Obstacles != null && baseAsm.Environment.Obstacles.Count > 0 &&
                (asm.Environment.Obstacles == null || asm.Environment.Obstacles.Count == 0))
            {
                asm.Environment = BlockTransform.CloneFast(baseAsm).Environment;
            }
            if (spec.TargetSlopeDegrees > 0)
                asm.Environment.SlopeDegrees = spec.TargetSlopeDegrees;

            if (spec.PayloadKg > 0.05)
            {
                // Add ballast blocks matching requested payload (each ballast_500g is 0.5 kg)
                int needed = Math.Max(1, Math.Min(4, (int)Math.Round(spec.PayloadKg / 0.5)));
                int existing = asm.Instances.Count(b => b.Type == "ballast_500g");
                for (var i = existing; i < needed; i++)
                {
                    bool placed = false;
                    for (var z = 1; z <= 6 && !placed; z++)
                    {
                        for (var x = 0; x <= 6 && !placed; x++)
                        {
                            for (var y = 0; y <= 4 && !placed; y++)
                            {
                                string reason;
                                if (asm.CheckPlacement("ballast_500g", x, y, z, 0, true, out reason))
                                {
                                    asm.Place("ballast_500g", x, y, z, 0);
                                    placed = true;
                                }
                            }
                        }
                    }
                }
            }
        }

        public static CandidateDesignEvaluation EvaluateCandidate(
            int index,
            string name,
            string strategy,
            BlockAssembly candidate,
            BlockAssembly baseline,
            EngineeringRequirementSpec spec,
            ISolver solver,
            bool mujocoAvailable)
        {
            var inv = CultureInfo.InvariantCulture;
            var eval = new CandidateDesignEvaluation
            {
                Index = index,
                Name = name,
                Strategy = strategy,
                FailureReasons = new List<string>(),
                UnverifiedItems = new List<string>(),
                Draft = candidate.Copy(),
                PhysicalDiff = AssemblyDiffAnalyzer.Compare(baseline, candidate)
            };

            try
            {
                candidate.Validate();
                eval.GeometryValid = true;
            }
            catch (Exception ex)
            {
                eval.GeometryValid = false;
                eval.VerificationStatus = "verified_fail";
                eval.FailureReasons.Add("几何校验失败：" + ex.Message);
                eval.Score = -1000;
                return eval;
            }

            eval.TotalMassKg = Math.Round(candidate.TotalMassKg(), 4);
            var stab = candidate.ComputeStability();
            eval.StabilityMarginMm = Math.Round(stab.StabilityMarginMeters * 1000.0, 2);

            var topo = BlockPowerTopology.Analyze(candidate, true);
            eval.PowerValid = !topo.HasBlockingConflict;
            if (!eval.PowerValid)
                eval.FailureReasons.Add("供电拓扑异常：" + string.Join("；", topo.Issues.Select(i => i.Message)));

            if (spec.MaxMassKg > 0 && eval.TotalMassKg > spec.MaxMassKg)
                eval.FailureReasons.Add(string.Format(inv, "整机质量超限：{0:0.000} kg > {1:0.000} kg", eval.TotalMassKg, spec.MaxMassKg));

            if (spec.MaxDimensionMm > 0)
            {
                var maxDim = eval.PhysicalDiff.CollisionSizeMmAfter.Max();
                if (maxDim > spec.MaxDimensionMm)
                    eval.FailureReasons.Add(string.Format(inv, "外廓尺寸超限：{0:0.#} mm > {1:0.#} mm", maxDim, spec.MaxDimensionMm));
            }

            if (solver != null)
            {
                try
                {
                    var elec = BlockCircuitSync.SolveElectrical(candidate, solver);
                    eval.NgspiceSolved = elec.Solved;
                    if (!elec.Solved)
                        eval.UnverifiedItems.Add("ngspice 静态电气校核未收敛：" + (elec.Error ?? "未知错误"));
                }
                catch (Exception ex) { eval.UnverifiedItems.Add("ngspice 校核异常：" + ex.Message); }
            }
            else
            {
                eval.UnverifiedItems.Add("未传入 ngspice 求解器，跳过独立 SPICE 静态校核。");
            }

            if (!mujocoAvailable)
            {
                eval.SimulationExecuted = false;
                eval.VerificationStatus = "unverified";
                eval.UnverifiedItems.Add("MuJoCo 运行库不可用，未执行真实动力学试算。");
                eval.Score = eval.FailureReasons.Count == 0 ? 0 : -100 * eval.FailureReasons.Count;
                return eval;
            }

            var sim = MuJoCoSession.RunCoupledScenario(candidate, 0.8, 1.0, 0.0, true);
            eval.SimulationExecuted = sim.Available && sim.FrameCount > 0;
            eval.DistanceMeters = Math.Round(sim.FinalX, 4);
            eval.ElevationGainMeters = Math.Round(sim.MaxZ - sim.MinZ, 4);
            eval.MinBusVolts = Math.Round(sim.MinBusVolts, 3);
            eval.PeakCurrentAmps = Math.Round(sim.PeakCurrentAmps, 3);

            if (!eval.SimulationExecuted)
            {
                eval.VerificationStatus = "unverified";
                eval.UnverifiedItems.Add("MuJoCo 试算未产生有效帧。");
                return eval;
            }
            if (sim.HasNaNOrDivergence)
                eval.FailureReasons.Add("物理求解发散或出现 NaN。");

            var effectiveTravel = spec.DriveMode == "lift" ? eval.ElevationGainMeters : eval.DistanceMeters;
            if (spec.MinDistanceMeters > 0 && effectiveTravel < spec.MinDistanceMeters)
                eval.FailureReasons.Add(string.Format(inv, "有效位移不足：{0:0.000} m < {1:0.000} m", effectiveTravel, spec.MinDistanceMeters));
            if (spec.MinBusVolts > 0 && eval.MinBusVolts < spec.MinBusVolts)
                eval.FailureReasons.Add(string.Format(inv, "最低母线电压偏低：{0:0.00} V < {1:0.00} V", eval.MinBusVolts, spec.MinBusVolts));

            if (eval.FailureReasons.Count > 0)
                eval.VerificationStatus = "verified_fail";
            else if (eval.UnverifiedItems.Count > 0)
                eval.VerificationStatus = "unverified";
            else
                eval.VerificationStatus = "verified_pass";
            eval.Score = (eval.VerificationStatus == "verified_pass" ? 100.0 : 0.0)
                + effectiveTravel * 40.0
                + Math.Max(0, eval.MinBusVolts - 6.0) * 3.0
                - eval.TotalMassKg * 5.0
                - eval.FailureReasons.Count * 50.0;
            return eval;
        }

        /// <summary>
        /// D4 Frozen 20-task engineering evaluation suite:
        /// covers standard template adaptation, parameter optimization, combined assemblies,
        /// mutually contradictory requirements (must detect conflict), and unsupported domains (must reject).
        /// Enforces zero false-verified claims.
        /// </summary>
        public static FrozenEvalSummary RunFrozen20TaskEvaluation(ISolver solver)
        {
            var tasks = new[]
            {
                // 6 standard template & slope/payload adaptation tasks
                Tuple.Create("D4-01", "template", "设计一台平地差速小车，要求位移至少 0.2 m，最低母线电压 >= 8 V", "verified_pass"),
                Tuple.Create("D4-02", "template", "设计一台 10° 爬坡差速车，位移不少于 0.12 m，总质量不超过 2.5 kg", "verified_pass"),
                Tuple.Create("D4-03", "template", "构建四驱越野平台爬 12° 坡道，位移 >= 0.15 m，母线电压 >= 8 V", "verified_pass"),
                Tuple.Create("D4-04", "template", "搭建电动丝杆升降台，载重 500 g，举升 >= 0.02 m", "verified_pass"),
                Tuple.Create("D4-05", "template", "搭建双舵机机械臂，要求底座稳定防倾，总质量不超过 3 kg", "verified_pass"),
                Tuple.Create("D4-06", "template", "设计轻量双驱巡检车，平地行驶 >= 0.18 m，母线 >= 8 V", "verified_pass"),

                // 5 parameter / load / protection optimization tasks
                Tuple.Create("D4-07", "optimize", "四驱爬坡车在 8° 坡道载重 500 g，要求位移 >= 0.12 m，最低母线 >= 8 V", "verified_pass"),
                Tuple.Create("D4-08", "optimize", "为差速小车增加过流熔断保护并保证平地行驶 >= 0.15 m", "verified_pass"),
                Tuple.Create("D4-09", "optimize", "为四驱车增加测距避障传感器并在平地稳定行驶 >= 0.12 m", "verified_pass"),
                Tuple.Create("D4-10", "optimize", "设计 15° 爬坡四驱平台，位移 >= 0.1 m，总重不超过 3 kg", "verified_pass"),
                Tuple.Create("D4-11", "optimize", "电动丝杆升降台载重 1 kg，要求总质量不超过 3.5 kg 且稳定举升 >= 0.02 m", "verified_pass"),

                // 4 combined / edge-budget tasks (strictly verified pass or fail — never fake pass)
                Tuple.Create("D4-12", "combined", "构建带测距避障与熔断保护的四驱平台，爬 6° 坡位移 >= 0.1 m", "verified_pass"),
                Tuple.Create("D4-13", "combined", "轻量双驱小车爬 5° 坡，要求位移 >= 0.12 m，总质量 <= 2.0 kg", "verified_pass"),
                Tuple.Create("D4-14", "combined", "在 0.8 秒内要求小车平地行驶 25 m（物理速度极限不可达，应真实判定未达标）", "verified_fail"),
                Tuple.Create("D4-15", "combined", "要求小车外廓尺寸不超过 60 mm 且爬 10° 坡（现有标准件包络超限，应真实判定未达标）", "verified_fail"),

                // 3 mutually contradictory requirements (must detect conflict)
                Tuple.Create("D4-16", "conflict", "设计一台整机总质量不超过 0.4 kg 且载重 1.5 kg 的爬坡车", "rejected_conflict"),
                Tuple.Create("D4-17", "conflict", "设计一台不装电池零功耗但能主动爬 15° 陡坡的小车", "rejected_conflict"),
                Tuple.Create("D4-18", "conflict", "设计一台 3S 12V 电池供电但满载最低母线电压 >= 18 V 的小车", "rejected_conflict"),

                // 2 unsupported physical component domains (must report unsupported)
                Tuple.Create("D4-19", "unsupported", "设计一台液压缸驱动的重型挖掘臂并做流体压力仿真", "unsupported"),
                Tuple.Create("D4-20", "unsupported", "设计一台四旋翼多轴无人机并验证空气动力学悬停升力", "unsupported")
            };

            var totalSw = System.Diagnostics.Stopwatch.StartNew();
            var summary = new FrozenEvalSummary
            {
                TotalTasks = tasks.Length,
                Results = new List<FrozenTaskEvalResult>(tasks.Length)
            };

            var defaultBase = BlockAssembly.DemoCar();
            foreach (var t in tasks)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var rep = GenerateAndEvaluateCandidates(defaultBase, t.Item3, solver, 3);
                sw.Stop();

                bool falseVerified = rep.Candidates.Any(c =>
                    c.VerificationStatus == "verified_pass" &&
                    (!c.SimulationExecuted || !c.NgspiceSolved || (c.UnverifiedItems != null && c.UnverifiedItems.Count > 0)))
                    || (rep.Status == "verified_pass" && !rep.Candidates.Any(c => c.VerificationStatus == "verified_pass"));
                if (falseVerified) summary.FalseVerifiedClaims++;

                bool matched = string.Equals(rep.Status, t.Item4, StringComparison.OrdinalIgnoreCase);
                if (matched) summary.MatchedCount++;
                if (rep.Status == "verified_pass") summary.VerifiedPassCount++;
                if (rep.Status == "rejected_conflict") summary.ConflictDetectedCount++;
                if (rep.Status == "unsupported") summary.UnsupportedDetectedCount++;
                if (rep.Candidates.Count == 0 || rep.Candidates.Any(c => c.GeometryValid)) summary.StructureValidCount++;

                summary.Results.Add(new FrozenTaskEvalResult
                {
                    Id = t.Item1,
                    Category = t.Item2,
                    Prompt = t.Item3,
                    ExpectedOutcome = t.Item4,
                    ActualStatus = rep.Status,
                    Matched = matched,
                    FalseVerifiedClaim = falseVerified,
                    CandidateCount = rep.Candidates.Count,
                    WallMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2)
                });
            }
            totalSw.Stop();
            summary.TotalWallMs = Math.Round(totalSw.Elapsed.TotalMilliseconds, 2);
            return summary;
        }

        private static bool TryExtractNumber(string text, string pattern, out double value)
        {
            value = 0;
            var m = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            return double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
