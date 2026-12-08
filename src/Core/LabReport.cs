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
    public sealed class SignalSummaryRow
    {
        [DataMember(Name = "name")] public string Name { get; internal set; }
        [DataMember(Name = "unit")] public string Unit { get; internal set; }
        [DataMember(Name = "value")] public double? Value { get; internal set; }
        [DataMember(Name = "rms", EmitDefaultValue = false)] public double? Rms { get; internal set; }
        [DataMember(Name = "peakToPeak", EmitDefaultValue = false)] public double? PeakToPeak { get; internal set; }
        [DataMember(Name = "mean", EmitDefaultValue = false)] public double? Mean { get; internal set; }
        [DataMember(Name = "frequencyHz", EmitDefaultValue = false)] public double? FrequencyHz { get; internal set; }
        [DataMember(Name = "min", EmitDefaultValue = false)] public double? Min { get; internal set; }
        [DataMember(Name = "max", EmitDefaultValue = false)] public double? Max { get; internal set; }
    }

    [DataContract]
    public sealed class TransientSampleRow
    {
        [DataMember(Name = "timeSeconds")] public double TimeSeconds { get; internal set; }
        [DataMember(Name = "values")] public Dictionary<string, double> Values { get; internal set; }
    }

    [DataContract]
    public sealed class LabReportData
    {
        [DataMember(Name = "projectName")] public string ProjectName { get; internal set; }
        [DataMember(Name = "projectId")] public string ProjectId { get; internal set; }
        [DataMember(Name = "analysis")] public string Analysis { get; internal set; }
        [DataMember(Name = "solver")] public string Solver { get; internal set; }
        [DataMember(Name = "elapsedMilliseconds")] public long ElapsedMilliseconds { get; internal set; }
        [DataMember(Name = "generatedUtc")] public string GeneratedUtc { get; internal set; }
        [DataMember(Name = "partCount")] public int PartCount { get; internal set; }
        [DataMember(Name = "ercIssues")] public List<ElectricalIssue> ErcIssues { get; internal set; }
        [DataMember(Name = "signals")] public List<SignalSummaryRow> Signals { get; internal set; }
        [DataMember(Name = "transientSamples", EmitDefaultValue = false)] public List<TransientSampleRow> TransientSamples { get; internal set; }
        [DataMember(Name = "dcPower", EmitDefaultValue = false)] public PowerReport DcPower { get; internal set; }
        [DataMember(Name = "acPower", EmitDefaultValue = false)] public AcPowerReport AcPower { get; internal set; }
        [DataMember(Name = "courseVerification", EmitDefaultValue = false)] public CourseVerificationReport CourseVerification { get; internal set; }
        [DataMember(Name = "modelNotes")] public List<string> ModelNotes { get; internal set; }
        [DataMember(Name = "warnings")] public List<string> Warnings { get; internal set; }
        [DataMember(Name = "markdown")] public string Markdown { get; internal set; }
    }

    /// <summary>
    /// Generates a structured, real-solver-backed Chinese engineering lab report (Markdown + JSON)
    /// containing schematic BOM, simulation settings, ERC status, signal statistics, transient key-point
    /// sampling, DC/AC power, theoretical-vs-simulated error comparison, and Multisim export guidance.
    /// </summary>
    public static class LabReport
    {
        public static LabReportData Generate(Project project, ISolver solver, string analysis = null, string courseKey = null)
        {
            Circuit.Validate(project, true);
            var parts = Devices.Expand(project);
            var mode = analysis ?? project.PreferredAnalysis ??
                (parts.Any(part => Circuit.IsTimeSource(part.Kind)) ? "tran" : "op");
            var sim = solver.Run(project, mode);
            var erc = ElectricalRules.Check(project);

            PowerReport dcPower = null;
            AcPowerReport acPower = null;
            if (mode == "op") dcPower = PowerReport.Calculate(project, solver);
            else if (mode == "tran" && parts.Any(part => part.Kind == Circuit.Sine))
                acPower = PowerReport.CalculateAc(project, solver);

            var rows = new List<SignalSummaryRow>();
            foreach (var signal in sim.Signals ?? new List<Signal>())
            {
                if (signal == null || signal.Values == null || signal.Values.Count == 0) continue;
                if (mode == "op")
                {
                    rows.Add(new SignalSummaryRow { Name = signal.Name, Unit = signal.Unit, Value = signal.Values[0] });
                }
                else if (mode == "tran" && sim.Time != null && sim.Time.Count == signal.Values.Count)
                {
                    var stats = acPower != null
                        ? SignalMetrics.Analyze(sim.Time, signal, acPower.WindowStartSeconds, acPower.WindowEndSeconds)
                        : SignalMetrics.AnalyzeLastPeriods(sim.Time, signal);
                    rows.Add(new SignalSummaryRow
                    {
                        Name = signal.Name,
                        Unit = signal.Unit,
                        Value = signal.Values[signal.Values.Count - 1],
                        Rms = FiniteOrNull(stats.Rms),
                        PeakToPeak = FiniteOrNull(stats.PeakToPeak),
                        Mean = FiniteOrNull(stats.Mean),
                        FrequencyHz = FiniteOrNull(stats.FrequencyHz),
                        Min = FiniteOrNull(stats.Minimum),
                        Max = FiniteOrNull(stats.Maximum)
                    });
                }
                else
                {
                    rows.Add(new SignalSummaryRow
                    {
                        Name = signal.Name,
                        Unit = signal.Unit,
                        Value = signal.Values[0],
                        Min = FiniteOrNull(signal.Values.Min()),
                        Max = FiniteOrNull(signal.Values.Max())
                    });
                }
            }

            List<TransientSampleRow> transientSamples = null;
            if (mode == "tran" && acPower == null && sim.Time != null && sim.Time.Count >= 2 && sim.Signals != null && sim.Signals.Count > 0)
            {
                transientSamples = new List<TransientSampleRow>();
                var tStart = sim.Time[0];
                var tEnd = sim.Time[sim.Time.Count - 1];
                var fractions = new[] { 0.0, 0.1, 0.2, 0.4, 0.6, 0.8, 1.0 };
                foreach (var fraction in fractions)
                {
                    var t = tStart + (tEnd - tStart) * fraction;
                    var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    foreach (var signal in sim.Signals)
                    {
                        if (signal == null || signal.Values == null || signal.Values.Count != sim.Time.Count) continue;
                        var val = SimulationProbes.ReadValue(sim, signal, t);
                        if (Circuit.Finite(val)) map[signal.Name] = val;
                    }
                    transientSamples.Add(new TransientSampleRow { TimeSeconds = t, Values = map });
                }
            }

            CourseCaseInfo matchedCourse = !string.IsNullOrWhiteSpace(courseKey)
                ? CourseCases.Find(courseKey)
                : CourseCases.All.FirstOrDefault(item => string.Equals(item.Title, project.Name, StringComparison.Ordinal));
            CourseVerificationReport course = matchedCourse != null ? CourseCases.Verify(matchedCourse.Key, solver) : null;

            var report = new LabReportData
            {
                ProjectName = project.Name,
                ProjectId = project.Id,
                Analysis = mode,
                Solver = sim.Solver,
                ElapsedMilliseconds = sim.ElapsedMilliseconds,
                GeneratedUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                PartCount = parts.Count,
                ErcIssues = erc,
                Signals = rows,
                TransientSamples = transientSamples,
                DcPower = dcPower,
                AcPower = acPower,
                CourseVerification = course,
                ModelNotes = sim.ModelNotes ?? new List<string>(),
                Warnings = sim.Warnings ?? new List<string>()
            };
            report.Markdown = FormatMarkdown(project, parts, report, matchedCourse);
            return report;
        }

        private static string FormatMarkdown(Project project, List<Part> parts, LabReportData report, CourseCaseInfo courseInfo)
        {
            var sb = new StringBuilder();
            var env = project.Environment ?? Conditions.Default();
            var section = 1;
            sb.AppendLine("# ElectroForge 电路仿真实验报告：" + project.Name);
            sb.AppendLine();

            if (courseInfo != null)
            {
                sb.AppendLine("## " + (section++) + ". 实验目的与理论原理");
                sb.AppendLine();
                sb.AppendLine("- **理论基准**：" + courseInfo.TheorySummary);
                sb.AppendLine("- **实验步骤**：" + courseInfo.Instructions);
                sb.AppendLine();
            }

            sb.AppendLine("## " + (section++) + ". 仿真参数与环境记录");
            sb.AppendLine();
            sb.AppendLine("| 项目 | 数值 |");
            sb.AppendLine("| --- | --- |");
            sb.AppendLine("| 工程 ID | `" + project.Id + "` |");
            sb.AppendLine("| 分析模式 | `" + report.Analysis + "` |");
            sb.AppendLine("| 真实求解器 | `" + report.Solver + "`（耗时 " + report.ElapsedMilliseconds + " ms） |");
            sb.AppendLine("| 环境条件 | 温度 " + Num(env.TempC) + " °C，光照 " + Num(env.Lux) + " lx |");
            if (report.Analysis == "tran")
                sb.AppendLine("| 瞬态参数 | 时长 " + Num(project.Stop * 1000) + " ms，步长 " + Num(project.Step * 1000) + " ms |");
            else if (report.Analysis == "ac" && project.AcSweep != null)
                sb.AppendLine("| 交流扫描 | " + project.AcSweep.Spacing + "，" + project.AcSweep.Points + " 点，" + Num(project.AcSweep.StartHz) + " Hz – " + Num(project.AcSweep.StopHz) + " Hz |");
            sb.AppendLine("| 电气规则检查 (ERC) | " + (report.ErcIssues.Count == 0 ? "通过（0 项异常）" : report.ErcIssues.Count + " 项提示") + " |");
            sb.AppendLine("| 生成时间 (UTC) | " + report.GeneratedUtc + " |");
            sb.AppendLine();

            sb.AppendLine("## " + (section++) + ". 元件参数与连接表");
            sb.AppendLine();
            sb.AppendLine("| 位号 | 元件类型 | 参数值 | 正端网络 | 负端网络 |");
            sb.AppendLine("| --- | --- | --- | --- | --- |");
            foreach (var part in parts)
            {
                var param = Num(part.Value) + " " + Circuit.Unit(part.Kind);
                if (part.Kind == Circuit.Sine)
                    param += "（" + Num(part.EffectiveFrequencyHz) + " Hz，∠" + Num(part.PhaseDegrees) + "°，" + Num(Math.Abs(part.Value) / Math.Sqrt(2)) + " Vrms）";
                sb.AppendLine("| " + part.Designator + " | " + Circuit.Label(part.Kind) + " | " + param + " | `" + part.Positive + "` | `" + part.Negative + "` |");
            }
            sb.AppendLine();

            sb.AppendLine("## " + (section++) + ". 真实求解测量数据");
            sb.AppendLine();
            if (report.Analysis == "op")
            {
                sb.AppendLine("| 信号 | 直流稳态值 | 单位 |");
                sb.AppendLine("| --- | --- | --- |");
                foreach (var s in report.Signals)
                    sb.AppendLine("| `" + s.Name + "` | " + Num(s.Value) + " | " + s.Unit + " |");
            }
            else if (report.Analysis == "tran")
            {
                if (report.AcPower != null)
                {
                    sb.AppendLine("稳态统计窗口：" + Num(report.AcPower.WindowStartSeconds * 1000) + " ms – " +
                        Num(report.AcPower.WindowEndSeconds * 1000) + " ms（与交流相量/功率表保持一致）。");
                    sb.AppendLine();
                }
                sb.AppendLine("| 信号 | 单位 | 有效值 (RMS) | 峰峰值 | 平均值 | 频率 (Hz) | 终值 |");
                sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- |");
                foreach (var s in report.Signals)
                    sb.AppendLine("| `" + s.Name + "` | " + s.Unit + " | " + Num(s.Rms) + " | " + Num(s.PeakToPeak) + " | " + Num(s.Mean) + " | " + Num(s.FrequencyHz) + " | " + Num(s.Value) + " |");

                if (report.TransientSamples != null && report.TransientSamples.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("### 瞬态关键时刻采样表");
                    sb.AppendLine();
                    var header = new StringBuilder("| 时刻 t (ms) |");
                    var sep = new StringBuilder("| --- |");
                    foreach (var s in report.Signals)
                    {
                        header.Append(" `" + s.Name + "` (" + s.Unit + ") |");
                        sep.Append(" --- |");
                    }
                    sb.AppendLine(header.ToString());
                    sb.AppendLine(sep.ToString());
                    foreach (var sample in report.TransientSamples)
                    {
                        var row = new StringBuilder("| " + Num(sample.TimeSeconds * 1000) + " |");
                        foreach (var s in report.Signals)
                        {
                            double val;
                            row.Append(" " + (sample.Values.TryGetValue(s.Name, out val) ? Num(val) : "—") + " |");
                        }
                        sb.AppendLine(row.ToString());
                    }
                }
            }
            else
            {
                sb.AppendLine("| 信号 | 单位 | 最小值 | 最大值 |");
                sb.AppendLine("| --- | --- | --- | --- |");
                foreach (var s in report.Signals)
                    sb.AppendLine("| `" + s.Name + "` | " + s.Unit + " | " + Num(s.Min) + " | " + Num(s.Max) + " |");
            }
            sb.AppendLine();

            if (report.DcPower != null)
            {
                sb.AppendLine("## " + (section++) + ". 直流功率分析");
                sb.AppendLine();
                sb.AppendLine("总吸收功率：" + Num(report.DcPower.AbsorbedWatts) + " W；总输出功率：" + Num(report.DcPower.SuppliedWatts) + " W。");
                sb.AppendLine();
                sb.AppendLine("| 位号 | 压差 (V) | 支路电流 (A) | 功率 (W) |");
                sb.AppendLine("| --- | --- | --- | --- |");
                foreach (var b in report.DcPower.Branches)
                    sb.AppendLine("| " + b.Part + " | " + Num(b.Volts) + " | " + Num(b.Amps) + " | " + Num(b.Watts) + " |");
                sb.AppendLine();
            }

            if (report.AcPower != null)
            {
                sb.AppendLine("## " + (section++) + ". 交流稳态功率、功率因数与相量");
                sb.AppendLine();
                sb.AppendLine("基波频率：" + Num(report.AcPower.FrequencyHz) + " Hz；统计窗：" +
                    Num(report.AcPower.WindowStartSeconds * 1000) + "–" + Num(report.AcPower.WindowEndSeconds * 1000) +
                    " ms；总吸收有功功率：" + Num(report.AcPower.AbsorbedActiveWatts) +
                    " W；电源输出有功功率：" + Num(report.AcPower.SuppliedActiveWatts) + " W。");
                sb.AppendLine();
                sb.AppendLine("| 位号 | Urms (V) | ∠U (°) | Irms (A) | ∠I (°) | P (W) | Q (var) | S (VA) | 功率因数 | φ (°) | 性质 |");
                sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
                foreach (var b in report.AcPower.Branches)
                    sb.AppendLine("| " + b.Part + " | " + Num(b.VoltageRms) + " | " + Num(b.VoltagePhaseDegrees) + " | " +
                        Num(b.CurrentRms) + " | " + Num(b.CurrentPhaseDegrees) + " | " +
                        Num(b.ActiveWatts) + " | " + Num(b.ReactiveVar) + " | " + Num(b.ApparentVA) + " | " +
                        Num(b.PowerFactor) + " | " + Num(b.PhaseDegrees) + " | " + (b.Nature ?? "—") + " |");
                sb.AppendLine();
            }

            if (report.CourseVerification != null)
            {
                sb.AppendLine("## " + (section++) + ". 理论计算与真实仿真误差对照");
                sb.AppendLine();
                sb.AppendLine("| 验收指标 | 理论公式 | 理论值 | 实测值 | 相对误差 | 结论 |");
                sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
                foreach (var c in report.CourseVerification.Checks)
                {
                    var unit = string.IsNullOrEmpty(c.Unit) ? "" : " " + c.Unit;
                    var err = c.RelativeErrorPercent.HasValue
                        ? c.RelativeErrorPercent.Value.ToString("0.000", CultureInfo.InvariantCulture) + "%"
                        : "Δ=" + Num(c.AbsoluteError);
                    sb.AppendLine("| " + c.Metric + " | `" + c.Formula + "` | " + Num(c.Expected) + unit + " | " + Num(c.Actual) + unit + " | " + err + " | " + (c.Passed ? "通过" : "超差") + " |");
                }
                sb.AppendLine();
            }

            sb.AppendLine("## " + (section++) + ". 实验结论与复现说明");
            sb.AppendLine();
            if (report.CourseVerification != null)
            {
                var passed = report.CourseVerification.Checks.Count(c => c.Passed);
                var total = report.CourseVerification.Checks.Count;
                var relErrors = report.CourseVerification.Checks.Where(c => c.RelativeErrorPercent.HasValue)
                    .Select(c => c.RelativeErrorPercent.Value).ToList();
                var maxRel = relErrors.Count > 0 ? relErrors.Max().ToString("0.000", CultureInfo.InvariantCulture) + "%" : "—";
                sb.AppendLine("- **验证结论**：共 " + total + " 项理论验收指标，通过 " + passed + "/" + total + " 项（" +
                    (report.CourseVerification.Passed ? "全部合格" : "存在超差项") + "），最大相对误差 " + maxRel + "。");
            }
            else
            {
                sb.AppendLine("- **仿真状态**：已完成真实 `" + report.Solver + "` 求解，ERC " +
                    (report.ErcIssues.Count == 0 ? "无异常" : "提示 " + report.ErcIssues.Count + " 项") + "。");
            }
            sb.AppendLine("- **误差与模型边界**：微小数值偏差主要来源于瞬态时间步长离散化与积分截断误差；所有无源元件与电源均采用理想 SPICE 模型，未计入实际元件寄生参数与器件公差，仿真结果不等同于实物安全认证。");
            if (report.Analysis == "tran")
                sb.AppendLine("- **Multisim 导入复现**：可通过「导出到 Multisim…」或 CLI `export-multisim` 生成纯 ASCII 标准 `.cir` 网表；在 NI Multisim 中使用 `File > Open`（或 Arbitrary SPICE Block）导入后，运行 Transient Analysis（Stop = `" + Num(project.Stop * 1000) + " ms`，Max Time Step = `" + Num(project.Step * 1000) + " ms`）即可复现波形。");
            else
                sb.AppendLine("- **Multisim 导入复现**：可通过「导出到 Multisim…」或 CLI `export-multisim` 生成纯 ASCII 标准 `.cir` 网表；在 NI Multisim 中使用 `File > Open`（或 Arbitrary SPICE Block）导入后，运行 DC Operating Point 分析即可复现直流节点电压与支路电流。");
            sb.AppendLine();

            if (report.ModelNotes.Count > 0 || report.Warnings.Count > 0)
            {
                sb.AppendLine("## " + (section++) + ". 模型边界与求解器提示");
                sb.AppendLine();
                foreach (var note in report.ModelNotes) sb.AppendLine("- " + note);
                foreach (var warn in report.Warnings) sb.AppendLine("- [ngspice] " + warn);
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private static double? FiniteOrNull(double value)
        {
            return Circuit.Finite(value) ? (double?)value : null;
        }

        private static string Num(double? value)
        {
            return value.HasValue && Circuit.Finite(value.Value) ? value.Value.ToString("G6", CultureInfo.InvariantCulture) : "—";
        }
    }
}
