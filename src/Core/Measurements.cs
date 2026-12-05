using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using Microsoft.VisualBasic.FileIO;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class Measurement
    {
        [DataMember(Name = "signal")] public string Signal { get; set; }
        [DataMember(Name = "timeSeconds")] public double? Time { get; set; }
        [DataMember(Name = "value")] public double Value { get; set; }
        [DataMember(Name = "unit")] public string Unit { get; set; }
        [DataMember(Name = "tolerance")] public double Tolerance { get; set; }
    }

    [DataContract]
    public sealed class Residual
    {
        [DataMember(Name = "measurement")] public Measurement Measurement { get; set; }
        [DataMember(Name = "simulated")] public double Simulated { get; set; }
        [DataMember(Name = "normalizedError")] public double Error { get; set; }
    }

    [DataContract]
    public sealed class FaultResult
    {
        [DataMember(Name = "candidate")] public string Candidate { get; set; }
        [DataMember(Name = "score")] public double? Score { get; set; }
        [DataMember(Name = "residuals")] public List<Residual> Residuals { get; set; }
        [DataMember(Name = "error", EmitDefaultValue = false)] public string Error { get; set; }
        [DataMember(Name = "warnings", EmitDefaultValue = false)] public List<string> Warnings { get; set; }
    }

    [DataContract]
    public sealed class Diagnosis
    {
        [DataMember(Name = "deviceId")] public string DeviceId { get; set; }
        [DataMember(Name = "baseline")] public FaultResult Baseline { get; set; }
        [DataMember(Name = "candidates")] public List<FaultResult> Candidates { get; set; }
        [DataMember(Name = "interpretation")] public string Interpretation { get; set; }
    }

    public static class Measurements
    {
        public static List<Measurement> Load(string path)
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 2 * 1024 * 1024)
                throw new IOException("测量文件不存在或超过 2 MiB。");
            var data = new List<Measurement>();
            var keys = new HashSet<Tuple<string, double?>>();
            using (var csv = new TextFieldParser(path))
            {
                csv.SetDelimiters(",");
                csv.HasFieldsEnclosedInQuotes = true;
                var header = csv.ReadFields();
                if (header == null || !header.SequenceEqual(new[] { "signal", "time_s", "value", "unit", "tolerance" }))
                    throw new InvalidDataException("测量 CSV 表头须为 signal,time_s,value,unit,tolerance。直流数据留空 time_s。");
                while (!csv.EndOfData)
                {
                    var line = csv.LineNumber;
                    var row = csv.ReadFields();
                    double value, tolerance, time = 0;
                    if (row == null || row.Length != 5 || string.IsNullOrWhiteSpace(row[0]) || row[0].Length > 80 ||
                        !double.TryParse(row[2], NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                        !double.TryParse(row[4], NumberStyles.Float, CultureInfo.InvariantCulture, out tolerance) ||
                        !Circuit.Finite(tolerance) || tolerance < 1e-15 || !Circuit.Finite(value) || Math.Abs(value) > 1e9 ||
                        (row[1].Length > 0 && (!double.TryParse(row[1], NumberStyles.Float, CultureInfo.InvariantCulture, out time) ||
                                              !Circuit.Finite(time) || time < 0)))
                        throw new InvalidDataException("测量 CSV 第 " + line + " 行数据无效。");
                    var scale = row[3] == "mV" || row[3] == "mA" ? 0.001 : 1.0;
                    var unit = scale < 1 ? row[3].Substring(1) : row[3];
                    var stamp = row[1].Length == 0 ? (double?)null : time;
                    if ((unit != "V" && unit != "A") || !keys.Add(Tuple.Create(row[0].ToLowerInvariant(), stamp)) ||
                        (data.Count > 0 && data[0].Time.HasValue != stamp.HasValue) || data.Count >= 10000)
                        throw new InvalidDataException("第 " + line + " 行单位、采样类型或测量标识无效。");
                    data.Add(new Measurement { Signal = row[0], Time = stamp, Value = value * scale,
                        Unit = unit, Tolerance = tolerance * scale });
                }
            }
            if (data.Count == 0) throw new InvalidDataException("测量文件中没有数据。");
            return data;
        }

        public static double Read(Simulation result, string signalName, double? time, string unit)
        {
            var signal = result.Signals.FirstOrDefault(item => string.Equals(item.Name, signalName, StringComparison.OrdinalIgnoreCase));
            if (signal == null || signal.Unit != unit) throw new InvalidDataException("仿真结果缺少信号或单位不匹配：" + signalName);
            if (!time.HasValue && result.Analysis == "op") return signal.Values[0];
            if (!time.HasValue || result.Analysis != "tran" || result.Time.Count == 0 ||
                time.Value < result.Time[0] || time.Value > result.Time[result.Time.Count - 1])
                throw new InvalidDataException("测量时间超出仿真范围：" + signalName);
            var at = result.Time.BinarySearch(time.Value);
            if (at >= 0) return signal.Values[at];
            var next = ~at;
            var fraction = (time.Value - result.Time[next - 1]) / (result.Time[next] - result.Time[next - 1]);
            return signal.Values[next - 1] + fraction * (signal.Values[next] - signal.Values[next - 1]);
        }

        public static Project Inject(Project source, string partId, string fault)
        {
            var next = ProjectStore.Copy(source);
            var part = next.Parts.SingleOrDefault(item => string.Equals(item.Id, partId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Designator, partId, StringComparison.OrdinalIgnoreCase));
            if (part == null || part.Kind != Circuit.Resistor)
                throw new InvalidDataException("故障注入支持工程中的电阻，请选择已有位号。");
            switch (fault)
            {
                case "open": part.Value = 1e9; break;
                case "short": part.Value = 0.01; break;
                case "high": part.Value *= 4; break;
                case "low": part.Value /= 4; break;
                default: throw new ArgumentException("未知故障类型。");
            }
            Circuit.Validate(next, false);
            return next;
        }

        public static Diagnosis Evaluate(ISolver solver, Project source, List<Measurement> data, string partId = null)
        {
            if (data == null || data.Count == 0) throw new InvalidDataException("需要先导入测量数据。");
            var mode = data[0].Time.HasValue ? "tran" : "op";
            var baseline = Compare("正常基准", solver.Run(source, mode), data);
            var selected = source.Parts.Where(part => part.Kind == Circuit.Resistor &&
                (string.IsNullOrEmpty(partId) || part.Id == partId || string.Equals(part.Designator, partId, StringComparison.OrdinalIgnoreCase))).ToList();
            if (selected.Count < 1 || selected.Count > 12) throw new InvalidDataException("请选择 1–12 个待比较的电阻，或指定一个位号。");
            var candidates = new List<FaultResult>();
            foreach (var part in selected)
                foreach (var type in new[] { "open", "short", "high", "low" })
                {
                    var caseName = part.Designator + " " + Name(type);
                    try { candidates.Add(Compare(caseName, solver.Run(Inject(source, part.Id, type), mode), data)); }
                    catch (InvalidDataException error) { candidates.Add(new FaultResult { Candidate = caseName, Error = error.Message }); }
                    catch (InvalidOperationException error) { candidates.Add(new FaultResult { Candidate = caseName, Error = error.Message }); }
                    catch (TimeoutException error) { candidates.Add(new FaultResult { Candidate = caseName, Error = error.Message }); }
                }

            var ranked = candidates.OrderBy(item => item.Score ?? double.PositiveInfinity).ToList();
            var best = ranked.FirstOrDefault(item => item.Score.HasValue);
            var interpretation = best == null ? "所有候选均未得到可比较结果。" :
                best.Score.Value >= baseline.Score.Value ? "正常基准与测量更接近，当前候选缺少优势。" :
                "排名表示对已测信号的拟合程度。" +
                (ranked.Count(item => item.Score.HasValue && Math.Abs(item.Score.Value - best.Score.Value) <= 0.25) > 1
                    ? "多个候选在测量容差内得分接近，现有观测不能区分。"
                    : "被测信号之外的故障与模型误差仍需通过现场测量确认。");
            return new Diagnosis { DeviceId = source.Id, Baseline = baseline, Candidates = ranked, Interpretation = interpretation };
        }

        private static string Name(string type)
        {
            switch (type)
            {
                case "open": return "开路近似（1 GΩ）";
                case "short": return "短路近似（0.01 Ω）";
                case "high": return "阻值升高（×4）";
                default: return "阻值下降（×0.25）";
            }
        }

        private static FaultResult Compare(string id, Simulation result, List<Measurement> data)
        {
            var residuals = data.Select(row =>
            {
                var value = Read(result, row.Signal, row.Time, row.Unit);
                return new Residual { Measurement = row, Simulated = value, Error = (value - row.Value) / row.Tolerance };
            }).ToList();
            var score = Math.Sqrt(residuals.Average(row => row.Error * row.Error));
            if (!Circuit.Finite(score)) throw new InvalidDataException("候选残差超出可比较范围。");
            return new FaultResult { Candidate = id, Score = score, Residuals = residuals, Warnings = result.Warnings };
        }
    }
}
