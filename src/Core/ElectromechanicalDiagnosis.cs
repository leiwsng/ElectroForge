using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace ElectroForge.Core
{
    /// <summary>
    /// Single physical measurement observation imported from CSV for electromechanical diagnosis.
    /// Supported signals: vbus_v (V), current_a (A), speed_m_s (m/s), wheel_rad_s (rad/s),
    /// torque_nm (N*m), elec_power_w (W), x_m (m).
    /// </summary>
    [DataContract]
    public sealed class EmMeasurementSample
    {
        [DataMember(Name = "signal", Order = 1)] public string Signal { get; set; }
        [DataMember(Name = "timeSeconds", EmitDefaultValue = false, Order = 2)] public double? TimeSeconds { get; set; }
        [DataMember(Name = "value", Order = 3)] public double Value { get; set; }
        [DataMember(Name = "unit", Order = 4)] public string Unit { get; set; }
        [DataMember(Name = "tolerance", Order = 5)] public double Tolerance { get; set; }
    }

    [DataContract]
    public sealed class EmSignalResidual
    {
        [DataMember(Name = "signal", Order = 1)] public string Signal { get; set; }
        [DataMember(Name = "timeSeconds", EmitDefaultValue = false, Order = 2)] public double? TimeSeconds { get; set; }
        [DataMember(Name = "measured", Order = 3)] public double Measured { get; set; }
        [DataMember(Name = "simulated", Order = 4)] public double Simulated { get; set; }
        [DataMember(Name = "unit", Order = 5)] public string Unit { get; set; }
        [DataMember(Name = "tolerance", Order = 6)] public double Tolerance { get; set; }
        [DataMember(Name = "normalizedError", Order = 7)] public double NormalizedError { get; set; }
    }

    [DataContract]
    public sealed class EmFaultCandidateResult
    {
        [DataMember(Name = "faultId", Order = 1)] public string FaultId { get; set; }
        [DataMember(Name = "label", Order = 2)] public string Label { get; set; }
        [DataMember(Name = "description", Order = 3)] public string Description { get; set; }
        [DataMember(Name = "score", Order = 4)] public double Score { get; set; }
        [DataMember(Name = "simulatedFinalX", Order = 5)] public double SimulatedFinalX { get; set; }
        [DataMember(Name = "simulatedFinalSpeedMps", Order = 6)] public double SimulatedFinalSpeedMps { get; set; }
        [DataMember(Name = "simulatedFinalCurrentAmps", Order = 7)] public double SimulatedFinalCurrentAmps { get; set; }
        [DataMember(Name = "simulatedBusVolts", Order = 8)] public double SimulatedBusVolts { get; set; }
        [DataMember(Name = "residuals", Order = 9)] public List<EmSignalResidual> Residuals { get; set; }
        [DataMember(Name = "fieldCheckSteps", Order = 10)] public List<string> FieldCheckSteps { get; set; }
        [DataMember(Name = "error", EmitDefaultValue = false, Order = 11)] public string Error { get; set; }
    }

    [DataContract]
    public sealed class EmDiagnosisReport
    {
        [DataMember(Name = "deviceName", Order = 1)] public string DeviceName { get; set; }
        [DataMember(Name = "solverInfo", Order = 2)] public string SolverInfo { get; set; }
        [DataMember(Name = "measurementSource", Order = 3)] public string MeasurementSource { get; set; }
        [DataMember(Name = "durationSeconds", Order = 4)] public double DurationSeconds { get; set; }
        [DataMember(Name = "sampleCount", Order = 5)] public int SampleCount { get; set; }
        [DataMember(Name = "distinctSignals", Order = 6)] public List<string> DistinctSignals { get; set; }
        [DataMember(Name = "baseline", Order = 7)] public EmFaultCandidateResult Baseline { get; set; }
        [DataMember(Name = "candidates", Order = 8)] public List<EmFaultCandidateResult> Candidates { get; set; }
        [DataMember(Name = "topFaultId", EmitDefaultValue = false, Order = 9)] public string TopFaultId { get; set; }
        [DataMember(Name = "isAmbiguous", Order = 10)] public bool IsAmbiguous { get; set; }
        [DataMember(Name = "isInsufficientData", Order = 11)] public bool IsInsufficientData { get; set; }
        [DataMember(Name = "interpretation", Order = 12)] public string Interpretation { get; set; }
        [DataMember(Name = "limitations", Order = 13)] public List<string> Limitations { get; set; }
    }

    /// <summary>
    /// Physics-verified electromechanical fault diagnosis engine:
    /// Measurement CSV -> Fault Hypothesis Templates -> Real MuJoCo + Bidirectional Electrical Co-Simulation
    /// -> Normalized Residual Ranking -> Traceable Engineering Diagnosis Report.
    /// Never fabricates simulation outputs or hardcodes verdicts.
    /// </summary>
    public static class ElectromechanicalDiagnosis
    {
        private sealed class FaultTemplate
        {
            public string Id;
            public string Label;
            public string Description;
            public Func<BlockAssembly, BlockAssembly> Mutate;
            public bool PowerOn = true;
            public string[] FieldChecks;
        }

        private static readonly Dictionary<string, string> SignalUnits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "vbus_v", "V" },
            { "current_a", "A" },
            { "speed_m_s", "m/s" },
            { "wheel_rad_s", "rad/s" },
            { "torque_nm", "N*m" },
            { "elec_power_w", "W" },
            { "x_m", "m" }
        };

        /// <summary>
        /// Loads electromechanical measurements from either:
        /// 1) Explicit signal table CSV: signal,time_s,value,unit,tolerance
        /// 2) ElectroForge telemetry CSV (SimTelemetryCsv format): extracts key checkpoints automatically.
        /// </summary>
        public static List<EmMeasurementSample> LoadMeasurementsCsv(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0 || info.Length > 5 * 1024 * 1024)
                throw new IOException("机电测量 CSV 文件不存在、为空或超过 5 MiB。");

            var text = File.ReadAllText(path, Encoding.UTF8);
            var firstLine = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (firstLine.TrimStart().StartsWith("time_s,", StringComparison.OrdinalIgnoreCase))
            {
                return ExtractFromTelemetryCsv(text);
            }

            var samples = new List<EmMeasurementSample>();
            using (var csv = new TextFieldParser(path, Encoding.UTF8))
            {
                csv.SetDelimiters(",");
                csv.HasFieldsEnclosedInQuotes = true;
                var header = csv.ReadFields();
                if (header == null || !header.SequenceEqual(new[] { "signal", "time_s", "value", "unit", "tolerance" }))
                    throw new InvalidDataException("测量 CSV 表头须为 signal,time_s,value,unit,tolerance 或标准遥测表头 time_s,power_on,...。");

                var inv = CultureInfo.InvariantCulture;
                while (!csv.EndOfData)
                {
                    var lineNo = csv.LineNumber;
                    var row = csv.ReadFields();
                    if (row == null || row.Length != 5)
                        throw new InvalidDataException("测量 CSV 第 " + lineNo + "行列数错误（需 5 列）。");
                    var sig = (row[0] ?? "").Trim().ToLowerInvariant();
                    string expectedUnit;
                    if (!SignalUnits.TryGetValue(sig, out expectedUnit))
                        throw new InvalidDataException("第 " + lineNo + " 行包含不支持的机电测量信号：" + row[0]);

                    double val, tol, t = 0;
                    if (!double.TryParse(row[2], NumberStyles.Float, inv, out val) || !Circuit.Finite(val) ||
                        !double.TryParse(row[4], NumberStyles.Float, inv, out tol) || !Circuit.Finite(tol) || tol <= 0)
                        throw new InvalidDataException("第 " + lineNo + " 行数值或容差无效。");

                    double? stamp = null;
                    if (!string.IsNullOrWhiteSpace(row[1]))
                    {
                        if (!double.TryParse(row[1], NumberStyles.Float, inv, out t) || !Circuit.Finite(t) || t < 0)
                            throw new InvalidDataException("第 " + lineNo + " 行时间戳无效。");
                        stamp = t;
                    }

                    var rawUnit = (row[3] ?? "").Trim();
                    var scale = 1.0;
                    if (rawUnit == "mV" && expectedUnit == "V") scale = 0.001;
                    else if (rawUnit == "mA" && expectedUnit == "A") scale = 0.001;
                    else if (rawUnit == "mm" && expectedUnit == "m") scale = 0.001;
                    else if (!string.Equals(rawUnit, expectedUnit, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("第 " + lineNo + " 行单位不匹配：信号 " + sig + " 应为 " + expectedUnit + "，实为 " + rawUnit);

                    samples.Add(new EmMeasurementSample
                    {
                        Signal = sig,
                        TimeSeconds = stamp,
                        Value = val * scale,
                        Unit = expectedUnit,
                        Tolerance = tol * scale
                    });
                }
            }
            if (samples.Count == 0)
                throw new InvalidDataException("测量 CSV 中不包含有效采样行。");
            return samples;
        }

        private static List<EmMeasurementSample> ExtractFromTelemetryCsv(string csvText)
        {
            var rows = SimTelemetryCsv.Parse(csvText);
            if (rows.Count == 0) throw new InvalidDataException("遥测 CSV 不包含数据行。");
            var indices = new HashSet<int> { Math.Max(0, rows.Count / 2), rows.Count - 1 };
            var samples = new List<EmMeasurementSample>();
            foreach (var idx in indices.OrderBy(i => i))
            {
                var r = rows[idx];
                samples.Add(new EmMeasurementSample { Signal = "vbus_v", TimeSeconds = r.TimeSeconds, Value = r.BusVolts, Unit = "V", Tolerance = 0.35 });
                samples.Add(new EmMeasurementSample { Signal = "current_a", TimeSeconds = r.TimeSeconds, Value = r.TotalCurrentAmps, Unit = "A", Tolerance = 0.15 });
                samples.Add(new EmMeasurementSample { Signal = "speed_m_s", TimeSeconds = r.TimeSeconds, Value = r.SpeedMps, Unit = "m/s", Tolerance = 0.04 });
                samples.Add(new EmMeasurementSample { Signal = "x_m", TimeSeconds = r.TimeSeconds, Value = r.X, Unit = "m", Tolerance = 0.03 });
            }
            return samples;
        }

        /// <summary>
        /// Runs real MuJoCo + bidirectional electrical co-simulation across healthy baseline and all fault templates,
        /// computes normalized residuals against imported measurements, and ranks fault hypotheses.
        /// </summary>
        public static EmDiagnosisReport Evaluate(BlockAssembly baselineAssembly, IList<EmMeasurementSample> measurements,
            string deviceName = null, string measurementSource = null, double throttle = 1.0, double steer = 0.0, double? durationSeconds = null)
        {
            if (baselineAssembly == null) throw new ArgumentNullException("baselineAssembly");
            if (measurements == null || measurements.Count == 0)
                throw new InvalidDataException("必须先导入至少一条机电实测数据。");
            baselineAssembly.Validate();

            var maxTime = measurements.Where(m => m.TimeSeconds.HasValue).Select(m => m.TimeSeconds.Value).DefaultIfEmpty(1.2).Max();
            var simDuration = durationSeconds ?? Math.Max(1.0, Math.Min(10.0, maxTime + 0.1));
            // RecordedFrames stores at most 3600 frames of eight 2 ms steps.
            if (!Circuit.Finite(simDuration) || simDuration <= 0 || simDuration > 57.6)
                throw new InvalidDataException("仿真时长须大于 0 且不超过 57.6 s。");
            if (measurements.Any(m => m.TimeSeconds.HasValue && (!Circuit.Finite(m.TimeSeconds.Value) ||
                m.TimeSeconds.Value < 0 || m.TimeSeconds.Value > simDuration + 1e-9)))
                throw new InvalidDataException("测量时间须在 0 至仿真时长 " + simDuration.ToString("G", CultureInfo.InvariantCulture) + " s 内，请裁剪数据或调整仿真时长。");
            simDuration = Math.Max(1, Math.Ceiling(simDuration / 0.002 - 1e-9)) * 0.002;

            var mj = MuJoCoRuntime.Probe();
            if (!mj.Available)
                throw new InvalidOperationException("机电联合仿真诊断需要 MuJoCo 4.1.0：" + mj.Message);

            var baselineResult = SimulateAndScore("baseline", "正常健康基线", "未注入任何故障的标称机电模型",
                baselineAssembly, true, simDuration, throttle, steer, measurements,
                new[] { "复核测量仪器校准与接线接触是否正常。" });

            var templates = BuildFaultTemplates();
            var candidateResults = new List<EmFaultCandidateResult>();
            foreach (var tpl in templates)
            {
                try
                {
                    var mutated = tpl.Mutate(baselineAssembly.Copy());
                    var res = SimulateAndScore(tpl.Id, tpl.Label, tpl.Description,
                        mutated, tpl.PowerOn, simDuration, throttle, steer, measurements, tpl.FieldChecks);
                    candidateResults.Add(res);
                }
                catch (Exception ex)
                {
                    candidateResults.Add(new EmFaultCandidateResult
                    {
                        FaultId = tpl.Id,
                        Label = tpl.Label,
                        Description = tpl.Description,
                        Score = double.PositiveInfinity,
                        Residuals = new List<EmSignalResidual>(),
                        FieldCheckSteps = tpl.FieldChecks != null ? tpl.FieldChecks.ToList() : new List<string>(),
                        Error = ex.Message
                    });
                }
            }

            var ranked = candidateResults.OrderBy(c => c.Score).ToList();
            var distinctSignals = measurements.Select(m => m.Signal).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToList();
            var best = ranked.FirstOrDefault(c => Circuit.Finite(c.Score));
            var runnerUp = ranked.Skip(1).FirstOrDefault(c => Circuit.Finite(c.Score));

            var insufficient = distinctSignals.Count < 2;
            var ambiguous = best != null && runnerUp != null && Math.Abs(runnerUp.Score - best.Score) <= 0.35;
            var baselineBest = best == null || baselineResult.Score <= best.Score;

            string interp;
            if (baselineBest)
            {
                interp = "正常健康基线与实测数据拟合最好（归一化残差 " + baselineResult.Score.ToString("0.00", CultureInfo.InvariantCulture) +
                    "），当前 6 类故障模板均无更优解释。请核查是否为正常工况或未覆盖的故障类型。";
            }
            else if (insufficient)
            {
                interp = "实测数据仅包含 " + distinctSignals.Count + " 路信号（" + string.Join(", ", distinctSignals) +
                    "），观测维度不足以唯一区分电气与机械故障。当前最接近候选为「" + best.Label + "」（残差 " +
                    best.Score.ToString("0.00", CultureInfo.InvariantCulture) + "），建议补充母线电压、电流与车速/转速联合测量。";
            }
            else if (ambiguous)
            {
                interp = "最接近故障候选为「" + best.Label + "」（残差 " + best.Score.ToString("0.00", CultureInfo.InvariantCulture) +
                    "），但与次优候选「" + runnerUp.Label + "」（残差 " + runnerUp.Score.ToString("0.00", CultureInfo.InvariantCulture) +
                    "）在容差范围内难以区分，需按现场复核步骤进一步排查。";
            }
            else
            {
                interp = "基于真实 MuJoCo + 双向电路耦合仿真比对，最符合实测数据的故障假设为「" + best.Label +
                    "」（归一化残差 " + best.Score.ToString("0.00", CultureInfo.InvariantCulture) +
                    "，显著优于正常基线 " + baselineResult.Score.ToString("0.00", CultureInfo.InvariantCulture) + "）。请按现场复核步骤人工确认。";
            }

            return new EmDiagnosisReport
            {
                DeviceName = string.IsNullOrWhiteSpace(deviceName) ? "低压电机传动设备" : deviceName,
                SolverInfo = "MuJoCo " + mj.VersionString + " + " + MechanicalPluginRegistry.DefaultCoupler.Name,
                MeasurementSource = string.IsNullOrWhiteSpace(measurementSource) ? "in-memory" : measurementSource,
                DurationSeconds = simDuration,
                SampleCount = measurements.Count,
                DistinctSignals = distinctSignals,
                Baseline = baselineResult,
                Candidates = ranked,
                TopFaultId = baselineBest ? "baseline" : best.FaultId,
                IsAmbiguous = ambiguous,
                IsInsufficientData = insufficient,
                Interpretation = interp,
                Limitations = new List<string>
                {
                    "本诊断属于基于参数化物理模型的辅助工程分析，结果不可替代现场实测与安全验收。",
                    "当前内置 6 类单故障模板，暂未覆盖多故障并发、热失控或控制板固件逻辑异常。",
                    "未测信号与装配几何误差可能引入额外残差，建议结合万用表、转速表与手感检查复核。"
                }
            };
        }

        private static List<FaultTemplate> BuildFaultTemplates()
        {
            return new List<FaultTemplate>
            {
                new FaultTemplate
                {
                    Id = "battery_undervoltage",
                    Label = "电池欠压 / 电量严重不足",
                    Description = "电池包开路电压跌落至标称值的 60%（如 3S 11.1V 跌至 ~6.7V）",
                    Mutate = asm =>
                    {
                        var bat = asm.Instances.FirstOrDefault(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
                        if (bat != null)
                        {
                            double v, r;
                            MechanicalPhysicsCalculator.ResolveBatteryParams(asm, out v, out r);
                            asm.SetBlockParam(bat.Id, "voltageV", Math.Max(3.0, v * 0.60));
                        }
                        return asm;
                    },
                    FieldChecks = new[]
                    {
                        "使用万用表直流电压档测量电池包空载与带载端电压。",
                        "检查锂电池各单体电芯是否过放或保护板触发限压。"
                    }
                },
                new FaultTemplate
                {
                    Id = "battery_high_internal_r",
                    Label = "电池老化 / 供电接触电阻过大",
                    Description = "供电回路串联内阻升高至 1.8 Ω（电池老化、虚焊或插头氧化）",
                    Mutate = asm =>
                    {
                        var bat = asm.Instances.FirstOrDefault(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
                        if (bat != null) asm.SetBlockParam(bat.Id, "internalResistanceOhm", 1.8);
                        return asm;
                    },
                    FieldChecks = new[]
                    {
                        "对比空载电压与满油门瞬间母线压降 ΔV。",
                        "检查 XT60/杜邦接头、保险丝座与拨动开关触点是否发热氧化。"
                    }
                },
                new FaultTemplate
                {
                    Id = "motor_winding_degraded",
                    Label = "电机电枢 / 碳刷接触电阻增大",
                    Description = "驱动电机绕组等效电阻增大至标称值的 2.5 倍",
                    Mutate = asm =>
                    {
                        foreach (var m in asm.Instances.Where(b => b.Type == "dc_motor_tt" || b.Type == "wheel_65" || b.Type == "wheel_90"))
                        {
                            double ra, ke, kt, g, eff, load, maxT;
                            MechanicalPhysicsCalculator.ResolveMotorParams(m, out ra, out ke, out kt, out g, out eff, out load, out maxT);
                            asm.SetBlockParam(m.Id, "armatureResistanceOhm", ra * 2.5);
                        }
                        return asm;
                    },
                    FieldChecks = new[]
                    {
                        "断电后用万用表测量电机两端子静止阻值，对比正常标称值。",
                        "检查电机碳刷磨损、换向器积碳及引线焊点。"
                    }
                },
                new FaultTemplate
                {
                    Id = "bearing_high_friction",
                    Label = "轴承 / 传动轴卡滞（机械阻力增大）",
                    Description = "驱动轮/轴承座施加 0.045 N·m 异常机械阻力转矩（轴承缺油、轴偏心或轮毂摩擦）",
                    Mutate = asm =>
                    {
                        foreach (var w in asm.Instances.Where(b => b.Type == "wheel_hub_65" || b.Type == "wheel_65" || b.Type == "wheel_90"))
                            asm.SetBlockParam(w.Id, "loadTorqueNm", 0.045);
                        return asm;
                    },
                    FieldChecks = new[]
                    {
                        "断电后用手拨动车轮，检查轴承是否卡顿、异响或同轴度偏差。",
                        "检查轮胎是否擦碰底盘支架或减速箱齿轮是否缺脂。"
                    }
                },
                new FaultTemplate
                {
                    Id = "chassis_overload",
                    Label = "机构超载 / 异常配重",
                    Description = "底盘承载质量异常增加 +2.5 kg，导致起步加速明显变慢",
                    Mutate = asm =>
                    {
                        var beam = asm.Instances.FirstOrDefault(b => b.Type == "beam_2020" || b.Type == "plate_100");
                        if (beam != null) asm.SetBlockParam(beam.Id, "massKg", 2.55);
                        return asm;
                    },
                    FieldChecks = new[]
                    {
                        "称量整机实际总质量，核对是否超出电机额定牵引负载。",
                        "检查测试地面坡度或额外拖曳载荷是否与模型一致。"
                    }
                },
                new FaultTemplate
                {
                    Id = "power_open_circuit",
                    Label = "供电回路断路 / 主开关未闭合",
                    Description = "主开关断开或供电干路断线，母线电压与电机电流均为 0",
                    Mutate = asm => asm,
                    PowerOn = false,
                    FieldChecks = new[]
                    {
                        "确认主电源开关处于闭合状态并用蜂鸣档测通断。",
                        "逐段检查电池正负极至电机端子的导线连通性。"
                    }
                }
            };
        }

        private static EmFaultCandidateResult SimulateAndScore(string id, string label, string desc,
            BlockAssembly assembly, bool powerOn, double durationSeconds, double throttle, double steer,
            IList<EmMeasurementSample> measurements, IEnumerable<string> checks)
        {
            var plan = assembly.CompilePlan("diag_" + id);
            List<SimFrame> frames;
            using (var session = MuJoCoRuntime.CreateSession(plan))
            {
                const int substeps = 8;
                var totalSteps = Math.Max(1, (int)Math.Round(durationSeconds / 0.002));
                for (var k = 0; k < totalSteps; k += substeps)
                    session.StepCoupled(assembly, throttle, steer, powerOn, Math.Min(substeps, totalSteps - k), true);
                frames = session.RecordedFrames.ToList();
            }

            var residuals = new List<EmSignalResidual>();
            double sumSq = 0;
            foreach (var m in measurements)
            {
                var simVal = SampleSignal(frames, m.Signal, m.TimeSeconds);
                var normErr = (simVal - m.Value) / Math.Max(1e-9, m.Tolerance);
                sumSq += normErr * normErr;
                residuals.Add(new EmSignalResidual
                {
                    Signal = m.Signal,
                    TimeSeconds = m.TimeSeconds,
                    Measured = m.Value,
                    Simulated = simVal,
                    Unit = m.Unit,
                    Tolerance = m.Tolerance,
                    NormalizedError = normErr
                });
            }

            var last = frames.LastOrDefault();
            var finalX = (last != null && last.Poses != null && last.Poses.Length > 0) ? last.Poses[0].X : 0.0;
            return new EmFaultCandidateResult
            {
                FaultId = id,
                Label = label,
                Description = desc,
                Score = Math.Sqrt(sumSq / Math.Max(1, residuals.Count)),
                SimulatedFinalX = finalX,
                SimulatedFinalSpeedMps = last != null ? last.SpeedMps : 0.0,
                SimulatedFinalCurrentAmps = last != null ? last.TotalCurrentAmps : 0.0,
                SimulatedBusVolts = last != null ? last.BusVolts : 0.0,
                Residuals = residuals,
                FieldCheckSteps = checks != null ? checks.ToList() : new List<string>()
            };
        }

        private static double SampleSignal(List<SimFrame> frames, string signal, double? timeSeconds)
        {
            if (frames == null || frames.Count == 0) return 0.0;
            if (!timeSeconds.HasValue) return ReadFrameSignal(frames[frames.Count - 1], signal);
            var t = timeSeconds.Value;
            if (t <= frames[0].TimeSeconds) return ReadFrameSignal(frames[0], signal);
            if (t >= frames[frames.Count - 1].TimeSeconds) return ReadFrameSignal(frames[frames.Count - 1], signal);

            for (var i = 1; i < frames.Count; i++)
            {
                if (frames[i].TimeSeconds >= t)
                {
                    var f0 = frames[i - 1];
                    var f1 = frames[i];
                    var dt = f1.TimeSeconds - f0.TimeSeconds;
                    var alpha = dt > 1e-9 ? (t - f0.TimeSeconds) / dt : 0.0;
                    return ReadFrameSignal(f0, signal) * (1.0 - alpha) + ReadFrameSignal(f1, signal) * alpha;
                }
            }
            return ReadFrameSignal(frames[frames.Count - 1], signal);
        }

        private static double ReadFrameSignal(SimFrame f, string signal)
        {
            switch ((signal ?? "").ToLowerInvariant())
            {
                case "vbus_v": return f.BusVolts;
                case "current_a": return f.TotalCurrentAmps;
                case "speed_m_s": return f.SpeedMps;
                case "wheel_rad_s": return f.MeanWheelRadPerSec;
                case "torque_nm": return f.TotalTorqueNm;
                case "elec_power_w": return f.ElectricalPowerWatts;
                case "x_m": return (f.Poses != null && f.Poses.Length > 0) ? f.Poses[0].X : 0.0;
                default: return 0.0;
            }
        }

        public static string FormatMarkdownReport(EmDiagnosisReport report, PhotoIntakeDraft photoDraft = null, BlockAssembly assembly = null)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("# ElectroForge 机电联合仿真辅助故障诊断报告");
            sb.AppendLine();
            sb.AppendLine("- **设备名称**：" + report.DeviceName);
            sb.AppendLine("- **求解器与耦合器**：" + report.SolverInfo);
            sb.AppendLine("- **实测数据来源**：`" + report.MeasurementSource + "`（" + report.SampleCount + " 个采样点，通道：" + string.Join(", ", report.DistinctSignals) + "）");
            sb.AppendLine("- **仿真时长**：" + report.DurationSeconds.ToString("0.00", inv) + " s");
            if (photoDraft != null)
            {
                sb.AppendLine("- **实物照片来源**：`" + Path.GetFileName(photoDraft.PhotoPath) + "`（SHA-256: `" +
                    (photoDraft.PhotoSha256 ?? "").Substring(0, Math.Min(12, (photoDraft.PhotoSha256 ?? "").Length)) + "…`，识别来源：" + photoDraft.RecognitionSource + "，人工确认：" + (photoDraft.HumanConfirmed ? "已确认" : "未确认") + "）");
            }
            if (assembly != null)
            {
                var sum = assembly.Summarize();
                sb.AppendLine("- **装配与电路概况**：" + sum.BlockCount + " 零件，" + sum.TotalMassKg.ToString("0.000", inv) +
                    " kg，" + (assembly.Constraints == null ? 0 : assembly.Constraints.Count) + " 个机械约束，" + sum.WireCount + " 根导线");
            }
            sb.AppendLine();
            sb.AppendLine("## 1. 诊断结论摘要");
            sb.AppendLine();
            sb.AppendLine("> " + report.Interpretation);
            sb.AppendLine();
            sb.AppendLine("## 2. 故障假设联合仿真残差排名");
            sb.AppendLine();
            sb.AppendLine("| 排名 | 假设模型 | 归一化残差 (越低越吻合) | 末态位移 (m) | 末态车速 (m/s) | 末态电流 (A) | 母线电压 (V) |");
            sb.AppendLine("| --- | --- | ---: | ---: | ---: | ---: | ---: |");
            sb.AppendLine("| 基准 | " + report.Baseline.Label + " | " + report.Baseline.Score.ToString("0.000", inv) + " | " +
                report.Baseline.SimulatedFinalX.ToString("0.000", inv) + " | " +
                report.Baseline.SimulatedFinalSpeedMps.ToString("0.000", inv) + " | " +
                report.Baseline.SimulatedFinalCurrentAmps.ToString("0.00", inv) + " | " +
                report.Baseline.SimulatedBusVolts.ToString("0.00", inv) + " |");
            for (var i = 0; i < report.Candidates.Count; i++)
            {
                var c = report.Candidates[i];
                sb.AppendLine("| #" + (i + 1) + " | " + c.Label + " | " +
                    (Circuit.Finite(c.Score) ? c.Score.ToString("0.000", inv) : "失败") + " | " +
                    c.SimulatedFinalX.ToString("0.000", inv) + " | " +
                    c.SimulatedFinalSpeedMps.ToString("0.000", inv) + " | " +
                    c.SimulatedFinalCurrentAmps.ToString("0.00", inv) + " | " +
                    c.SimulatedBusVolts.ToString("0.00", inv) + " |");
            }
            sb.AppendLine();

            var top = report.TopFaultId == "baseline" ? report.Baseline : report.Candidates.FirstOrDefault(c => c.FaultId == report.TopFaultId);
            if (top != null && top.Residuals != null && top.Residuals.Count > 0)
            {
                sb.AppendLine("## 3. 最优候选逐信号误差明细（" + top.Label + "）");
                sb.AppendLine();
                sb.AppendLine("误差以容差倍数表示，计算方式为（仿真值 − 实测值）÷ 容差。绝对值大于 1 表示超差。");
                sb.AppendLine();
                sb.AppendLine("| 信号 | 时间 (s) | 实测值 | 基线值 | 仿真值 | 容差 | 容差倍数 |");
                sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: |");
                for (var i = 0; i < top.Residuals.Count; i++)
                {
                    var r = top.Residuals[i];
                    sb.AppendLine("| `" + r.Signal + "` | " +
                        (r.TimeSeconds.HasValue ? r.TimeSeconds.Value.ToString("G6", inv) : "末帧") + " | " +
                        r.Measured.ToString("G6", inv) + " " + r.Unit + " | " +
                        report.Baseline.Residuals[i].Simulated.ToString("G6", inv) + " " + r.Unit + " | " +
                        r.Simulated.ToString("G6", inv) + " " + r.Unit + " | ±" +
                        r.Tolerance.ToString("G6", inv) + " | " +
                        r.NormalizedError.ToString("+0.00;-0.00;0.00", inv) + "× |");
                }
                sb.AppendLine();
                if (top.FieldCheckSteps != null && top.FieldCheckSteps.Count > 0)
                {
                    sb.AppendLine("## 4. 建议现场人工复核步骤");
                    sb.AppendLine();
                    foreach (var step in top.FieldCheckSteps) sb.AppendLine("- " + step);
                    sb.AppendLine();
                }
            }

            sb.AppendLine("## 5. 模型边界与工程声明");
            sb.AppendLine();
            foreach (var lim in report.Limitations) sb.AppendLine("- " + lim);
            return sb.ToString();
        }
    }
}
