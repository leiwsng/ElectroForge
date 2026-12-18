using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ElectroForge.Core
{
    public sealed class MeasurementExportMetadata
    {
        public Project Project { get; set; }
        public string SourceLabel { get; set; }
        public string ReferenceSummary { get; set; }
        public List<string> ExtraNotes { get; set; }
    }

    public static class MeasurementExport
    {
        public static string SidecarPath(string csvPath)
        {
            if (string.IsNullOrWhiteSpace(csvPath)) throw new ArgumentException("CSV path is required.", "csvPath");
            var dir = Path.GetDirectoryName(csvPath) ?? "";
            var stem = Path.GetFileNameWithoutExtension(csvPath);
            return Path.Combine(dir, stem + ".notes.txt");
        }

        public static Simulation SliceTransient(Simulation result, IList<Signal> signals,
            double fromSeconds, double toSeconds, out List<Signal> slicedSignals)
        {
            slicedSignals = new List<Signal>();
            if (result == null || result.Analysis != "tran" || result.Time == null || result.Time.Count < 2 || signals == null)
            {
                if (signals != null) slicedSignals.AddRange(signals.Where(s => s != null));
                return result;
            }

            var time = result.Time;
            var totalStart = time[0];
            var totalEnd = time[time.Count - 1];
            var start = Math.Max(totalStart, Math.Min(totalEnd, fromSeconds));
            var end = Math.Max(start, Math.Min(totalEnd, toSeconds));
            if (end <= start || (start <= totalStart + 1e-12 && end >= totalEnd - 1e-12))
            {
                slicedSignals.AddRange(signals.Where(s => s != null));
                return result;
            }

            var validSignals = signals.Where(s => s != null && s.Values != null && s.Values.Count == time.Count).ToList();
            if (validSignals.Count == 0)
            {
                slicedSignals.AddRange(signals.Where(s => s != null));
                return result;
            }

            var slicedTime = new List<double>();
            var buffers = validSignals.Select(s => new List<double>()).ToList();
            Action<double> addPoint = t =>
            {
                if (slicedTime.Count > 0 && Math.Abs(t - slicedTime[slicedTime.Count - 1]) <= 1e-15) return;
                slicedTime.Add(t);
                for (var s = 0; s < validSignals.Count; s++)
                    buffers[s].Add(InterpolateAt(time, validSignals[s].Values, t));
            };

            addPoint(start);
            var firstIndex = time.BinarySearch(start);
            if (firstIndex < 0) firstIndex = ~firstIndex;
            for (var i = firstIndex; i < time.Count; i++)
            {
                var t = time[i];
                if (t <= start + 1e-15) continue;
                if (t >= end - 1e-15) break;
                slicedTime.Add(t);
                for (var s = 0; s < validSignals.Count; s++)
                    buffers[s].Add(validSignals[s].Values[i]);
            }
            addPoint(end);

            for (var s = 0; s < validSignals.Count; s++)
            {
                slicedSignals.Add(new Signal
                {
                    Name = validSignals[s].Name,
                    Unit = validSignals[s].Unit,
                    Values = buffers[s]
                });
            }

            return new Simulation
            {
                Analysis = result.Analysis,
                Solver = result.Solver,
                ElapsedMilliseconds = result.ElapsedMilliseconds,
                Time = slicedTime,
                Signals = slicedSignals.ToList(),
                Warnings = result.Warnings != null ? new List<string>(result.Warnings) : null,
                ModelNotes = result.ModelNotes != null ? new List<string>(result.ModelNotes) : null
            };
        }

        private static double InterpolateAt(IList<double> time, IList<double> values, double target)
        {
            if (target <= time[0]) return values[0];
            var last = time.Count - 1;
            if (target >= time[last]) return values[last];
            var lo = 0;
            var hi = last;
            while (lo + 1 < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (time[mid] <= target) lo = mid;
                else hi = mid;
            }
            var dt = time[hi] - time[lo];
            if (dt <= 0) return values[lo];
            var alpha = (target - time[lo]) / dt;
            return values[lo] + (values[hi] - values[lo]) * alpha;
        }

        public static string WriteCsvWithNotes(string csvPath, Simulation result, IList<Signal> signals,
            MeasurementExportMetadata metadata = null)
        {
            if (result == null) throw new ArgumentNullException("result");
            if (signals == null || signals.Count == 0) throw new InvalidOperationException("没有可导出的仿真信号。");
            var dir = Path.GetDirectoryName(csvPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            var columns = ResolveCsvColumns(result, signals);
            WriteCsvFile(csvPath, result, columns);

            var notesPath = SidecarPath(csvPath);
            var notes = BuildNotesText(csvPath, result, signals, columns, metadata);
            File.WriteAllText(notesPath, notes, new UTF8Encoding(true));
            return notesPath;
        }

        public static string BuildNotesText(string csvPath, Simulation result, IList<Signal> signals,
            IList<Signal> exportedColumns = null, MeasurementExportMetadata metadata = null)
        {
            if (result == null) throw new ArgumentNullException("result");
            var project = metadata != null ? metadata.Project : null;
            var columns = exportedColumns ?? ResolveCsvColumns(result, signals ?? new List<Signal>());
            var sb = new StringBuilder();
            sb.AppendLine("ElectroForge 测量说明");
            sb.AppendLine("====================");
            sb.AppendLine("数据文件: " + (string.IsNullOrWhiteSpace(csvPath) ? "(memory)" : Path.GetFileName(csvPath)));
            sb.AppendLine("导出时间 (UTC): " + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            if (metadata != null && !string.IsNullOrWhiteSpace(metadata.SourceLabel))
                sb.AppendLine("导出入口: " + metadata.SourceLabel);
            sb.AppendLine();

            sb.AppendLine("[求解器与工程]");
            sb.AppendLine("求解器版本: " + (string.IsNullOrWhiteSpace(result.Solver) ? "未知" : result.Solver));
            sb.AppendLine("分析类型: " + AnalysisLabel(result.Analysis));
            sb.AppendLine("求解耗时: " + result.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms");
            if (project != null)
            {
                sb.AppendLine("工程名称: " + (string.IsNullOrWhiteSpace(project.Name) ? "未命名工程" : project.Name));
                if (!string.IsNullOrWhiteSpace(project.Id))
                    sb.AppendLine("工程标识: " + project.Id);
                sb.AppendLine("工程格式版本: schemaVersion=" + project.Version.ToString(CultureInfo.InvariantCulture));
                if (project.Environment != null && Circuit.Finite(project.Environment.TempC))
                    sb.AppendLine("环境温度: " + Circuit.Number(project.Environment.TempC) + " °C");
            }
            else
            {
                sb.AppendLine("工程格式版本: 未提供工程上下文");
            }
            AppendAnalysisParameters(sb, project, result);
            sb.AppendLine();

            sb.AppendLine("[激励源]");
            AppendSources(sb, project);
            sb.AppendLine();

            sb.AppendLine("[参考端与电压方向]");
            AppendReferenceInfo(sb, project, metadata);
            sb.AppendLine();

            sb.AppendLine("[导出信号与核对摘要]");
            AppendSignalSummary(sb, result, columns);
            sb.AppendLine();

            sb.AppendLine("[警告与模型说明]");
            var hasAny = false;
            if (result.Warnings != null && result.Warnings.Count > 0)
            {
                foreach (var warning in result.Warnings)
                {
                    if (string.IsNullOrWhiteSpace(warning)) continue;
                    sb.AppendLine("警告: " + warning.Trim());
                    hasAny = true;
                }
            }
            if (result.ModelNotes != null && result.ModelNotes.Count > 0)
            {
                foreach (var note in result.ModelNotes)
                {
                    if (string.IsNullOrWhiteSpace(note)) continue;
                    sb.AppendLine("模型: " + note.Trim());
                    hasAny = true;
                }
            }
            if (metadata != null && metadata.ExtraNotes != null)
            {
                foreach (var extra in metadata.ExtraNotes)
                {
                    if (string.IsNullOrWhiteSpace(extra)) continue;
                    sb.AppendLine("附加: " + extra.Trim());
                    hasAny = true;
                }
            }
            if (!hasAny) sb.AppendLine("无");

            return sb.ToString();
        }

        private static List<Signal> ResolveCsvColumns(Simulation result, IList<Signal> signals)
        {
            if (result.Analysis != "ac") return signals.Where(s => s != null).ToList();
            var columns = new List<Signal>();
            foreach (var signal in signals)
            {
                if (signal == null) continue;
                if (signal.Real != null && signal.Imaginary != null &&
                    signal.Real.Count == signal.Values.Count && signal.Imaginary.Count == signal.Values.Count)
                {
                    columns.Add(signal);
                    columns.Add(AcTrace(signal, false));
                    columns.Add(AcTrace(signal, true));
                }
                else
                {
                    columns.Add(signal);
                }
            }
            return columns;
        }

        private static Signal AcTrace(Signal signal, bool phase)
        {
            return new Signal
            {
                Name = signal.Name,
                Unit = phase ? "°" : "dB" + signal.Unit,
                Values = phase
                    ? signal.Real.Zip(signal.Imaginary, (real, imaginary) => Math.Atan2(imaginary, real) * 180.0 / Math.PI).ToList()
                    : signal.Values.Select(value => 20.0 * Math.Log10(Math.Max(value, 1e-30))).ToList()
            };
        }

        private static void WriteCsvFile(string csvPath, Simulation result, List<Signal> columns)
        {
            using (var output = new StreamWriter(csvPath, false, new UTF8Encoding(true)))
            {
                if (result.Analysis == "op")
                {
                    output.WriteLine("signal,value,unit");
                    foreach (var signal in columns)
                    {
                        var val = signal.Values != null && signal.Values.Count > 0 ? Circuit.Number(signal.Values[0]) : "";
                        output.WriteLine(signal.Name + "," + val + "," + signal.Unit);
                    }
                    return;
                }

                var ac = result.Analysis == "ac";
                var axis = ac ? result.FrequencyHz : result.Analysis == "dc" ? result.SweepVolts : result.Time;
                var axisHeader = ac ? "frequency_Hz," : result.Analysis == "dc" ? "sweep_V," : "time_s,";
                output.WriteLine(axisHeader + string.Join(",", columns.Select(s => s.Name + "_" + (s.Unit == "°" ? "deg" : s.Unit))));
                var count = axis != null ? axis.Count : 0;
                for (var n = 0; n < count; n++)
                {
                    output.WriteLine(Circuit.Number(axis[n]) + "," + string.Join(",", columns.Select(s =>
                        s.Values != null && n < s.Values.Count ? Circuit.Number(s.Values[n]) : "")));
                }
            }
        }

        private static void AppendAnalysisParameters(StringBuilder sb, Project project, Simulation result)
        {
            if (result.Analysis == "tran")
            {
                var count = result.Time != null ? result.Time.Count : 0;
                sb.AppendLine("采样点数: " + count.ToString(CultureInfo.InvariantCulture));
                if (count >= 2)
                    sb.AppendLine("时间范围: " + Circuit.Number(result.Time[0]) + " s .. " + Circuit.Number(result.Time[count - 1]) + " s");
                if (project != null)
                    sb.AppendLine("瞬态设置: stop=" + Circuit.Number(project.Stop) + " s, step=" + Circuit.Number(project.Step) + " s");
            }
            else if (result.Analysis == "ac")
            {
                var count = result.FrequencyHz != null ? result.FrequencyHz.Count : 0;
                sb.AppendLine("采样点数: " + count.ToString(CultureInfo.InvariantCulture));
                if (count >= 2)
                    sb.AppendLine("频率范围: " + Circuit.Number(result.FrequencyHz[0]) + " Hz .. " + Circuit.Number(result.FrequencyHz[count - 1]) + " Hz (" + (result.AcSpacing ?? "dec") + ")");
                if (project != null && project.AcSweep != null)
                    sb.AppendLine("扫频设置: source=" + (string.IsNullOrWhiteSpace(project.AcSweep.Source) ? "(auto)" : project.AcSweep.Source) +
                        ", " + Circuit.Number(project.AcSweep.StartHz) + " Hz .. " + Circuit.Number(project.AcSweep.StopHz) +
                        " Hz, points=" + project.AcSweep.Points.ToString(CultureInfo.InvariantCulture) + ", spacing=" + (project.AcSweep.Spacing ?? "dec"));
            }
            else if (result.Analysis == "dc")
            {
                var count = result.SweepVolts != null ? result.SweepVolts.Count : 0;
                sb.AppendLine("采样点数: " + count.ToString(CultureInfo.InvariantCulture));
                if (project != null && project.Sweep != null)
                    sb.AppendLine("直流扫描: source=" + project.Sweep.Source + ", " + Circuit.Number(project.Sweep.Start) + " V .. " +
                        Circuit.Number(project.Sweep.Stop) + " V, step=" + Circuit.Number(project.Sweep.Step) + " V");
            }
            else
            {
                sb.AppendLine("采样点数: 1 (直流工作点)");
            }
        }

        private static void AppendSources(StringBuilder sb, Project project)
        {
            if (project == null || project.Parts == null)
            {
                sb.AppendLine("未提供工程元件清单");
                return;
            }
            var sources = project.Parts.Where(p => p != null && IsExcitationPart(p.Kind)).ToList();
            var generators = project.Oscilloscopes != null
                ? project.Oscilloscopes.Where(i => i != null && i.EffectiveKind == SchematicInstrument.FunctionGenerator).ToList()
                : new List<SchematicInstrument>();
            if (sources.Count == 0 && generators.Count == 0)
            {
                sb.AppendLine("无独立电源/激励源");
                return;
            }
            foreach (var part in sources)
            {
                var pos = Circuit.Net(part.Positive);
                var neg = Circuit.Net(part.Negative);
                var unit = Circuit.Unit(part.Kind);
                var details = new List<string>
                {
                    part.Designator + " (" + part.Kind + ")",
                    "正端=" + pos + ", 负端=" + neg,
                    "幅值=" + Circuit.Number(part.Value) + " " + unit
                };
                if (part.Kind == Circuit.Sine)
                {
                    if (part.EffectiveFrequencyHz > 0) details.Add("频率=" + Circuit.Number(part.EffectiveFrequencyHz) + " Hz");
                    if (Math.Abs(part.PhaseDegrees) > 0) details.Add("初相=" + Circuit.Number(part.PhaseDegrees) + "°");
                }
                else if (part.Kind == Circuit.Pulse)
                {
                    if (part.EffectiveFrequencyHz > 0) details.Add("频率=" + Circuit.Number(part.EffectiveFrequencyHz) + " Hz");
                }
                sb.AppendLine("- " + string.Join(" | ", details));
            }
            foreach (var gen in generators)
            {
                var details = new List<string>
                {
                    "函数发生器 " + (string.IsNullOrWhiteSpace(gen.Id) ? "(unnamed)" : gen.Id),
                    "波形=" + gen.EffectiveWaveform,
                    "幅值=" + Circuit.Number(gen.EffectiveAmplitude) + " V",
                    "频率=" + Circuit.Number(gen.EffectiveFrequencyHz) + " Hz"
                };
                if (Math.Abs(gen.OffsetVolts) > 0) details.Add("偏置=" + Circuit.Number(gen.OffsetVolts) + " V");
                if (gen.EffectiveWaveform != SchematicInstrument.WaveSine)
                    details.Add("占空比=" + Circuit.Number(gen.EffectiveDutyPercent) + "%");
                sb.AppendLine("- " + string.Join(" | ", details));
            }
        }

        private static void AppendReferenceInfo(StringBuilder sb, Project project, MeasurementExportMetadata metadata)
        {
            sb.AppendLine("电路参考地: 0 (GND)");
            sb.AppendLine("电压正方向约定: 节点电压 v(node) 均相对参考地 0；差分电压 v(A) − v(B) 为正表示 A 端电位高于 B 端。");
            if (metadata != null && !string.IsNullOrWhiteSpace(metadata.ReferenceSummary))
                sb.AppendLine("当前仪器/探针连接: " + metadata.ReferenceSummary.Trim());
            if (project != null && project.Oscilloscopes != null && project.Oscilloscopes.Count > 0)
            {
                foreach (var inst in project.Oscilloscopes)
                {
                    if (inst == null) continue;
                    var desc = SchematicInstrument.Label(inst.EffectiveKind) + " (" + (inst.Id ?? inst.EffectiveKind) + ")";
                    if (inst.IsScope && inst.TimebaseMsPerDiv > 0)
                        desc += " 时基=" + Circuit.Number(inst.TimebaseMsPerDiv) + " ms/div";
                    sb.AppendLine("已放置仪器: " + desc);
                }
            }
        }

        private static void AppendSignalSummary(StringBuilder sb, Simulation result, IList<Signal> columns)
        {
            foreach (var col in columns)
            {
                if (col == null || col.Values == null || col.Values.Count == 0) continue;
                var finite = col.Values.Where(Circuit.Finite).ToList();
                if (finite.Count == 0) continue;
                if (result.Analysis == "op" || finite.Count == 1)
                {
                    sb.AppendLine("- " + col.Name + ": " + Circuit.Number(finite[0]) + " " + col.Unit);
                }
                else
                {
                    var min = finite.Min();
                    var max = finite.Max();
                    var absPeak = Math.Max(Math.Abs(min), Math.Abs(max));
                    sb.AppendLine("- " + col.Name + " (" + col.Unit + "): min=" + Circuit.Number(min) +
                        ", max=" + Circuit.Number(max) + ", peakAbs=" + Circuit.Number(absPeak));
                }
            }
        }

        private static bool IsExcitationPart(string kind)
        {
            return kind == Circuit.Voltage || kind == Circuit.Battery || kind == Circuit.Sine ||
                kind == Circuit.Pulse || kind == Circuit.CurrentSource;
        }

        private static string AnalysisLabel(string analysis)
        {
            if (analysis == "op") return "op (直流工作点)";
            if (analysis == "tran") return "tran (瞬态分析)";
            if (analysis == "dc") return "dc (直流扫描)";
            if (analysis == "ac") return "ac (交流扫频)";
            return analysis ?? "unknown";
        }
    }
}
