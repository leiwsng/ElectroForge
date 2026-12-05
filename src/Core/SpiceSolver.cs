using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Threading.Tasks;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class Signal
    {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "unit")] public string Unit { get; set; }
        [DataMember(Name = "values")] public List<double> Values { get; set; }
    }

    [DataContract]
    public sealed class Simulation
    {
        [DataMember(Name = "analysis")] public string Analysis { get; set; }
        [DataMember(Name = "solver")] public string Solver { get; set; }
        [DataMember(Name = "elapsedMilliseconds")] public long ElapsedMilliseconds { get; set; }
        [DataMember(Name = "timeSeconds")] public List<double> Time { get; set; }
        [DataMember(Name = "signals")] public List<Signal> Signals { get; set; }
        [DataMember(Name = "warnings")] public List<string> Warnings { get; set; }
        [DataMember(Name = "modelNotes")] public List<string> ModelNotes { get; set; }
        [DataMember(Name = "sweepVolts", EmitDefaultValue = false)] public List<double> SweepVolts { get; set; }
    }

    [DataContract]
    public sealed class DcSweep
    {
        [DataMember(Name = "source")] public string Source { get; set; }
        [DataMember(Name = "start")] public double Start { get; set; }
        [DataMember(Name = "stop")] public double Stop { get; set; }
        [DataMember(Name = "step")] public double Step { get; set; }

        public void Validate()
        {
            if (!Circuit.Finite(Start) || !Circuit.Finite(Stop) || !Circuit.Finite(Step) || Math.Abs(Start) > 10000 ||
                Math.Abs(Stop) > 10000 || Step <= 0 || Stop - Start < Step || (Stop - Start) / Step > 2000)
                throw new InvalidDataException("直流扫描需从低到高，以正步长计算 2–2,001 个采样点，范围为 ±10 kV。");
        }

        public static DcSweep Default(Part source)
        {
            var end = source.Value == 0 ? 5 : Math.Max(-10000, Math.Min(10000, source.Value));
            return new DcSweep { Source = source.Designator, Start = Math.Min(0, end), Stop = Math.Max(0, end), Step = Math.Abs(end) / 20 };
        }
    }

    public interface ISolver
    {
        Simulation Run(Project project, string analysis);
    }

    public sealed class SpiceSolver : ISolver
    {
        private readonly string binary;
        public SpiceSolver(string binary) { this.binary = binary; }

        public static string Find()
        {
            var configured = Environment.GetEnvironmentVariable("ELECTROFORGE_NGSPICE");
            if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return Path.GetFullPath(configured);
            var app = AppDomain.CurrentDomain.BaseDirectory;
            foreach (var folder in new[] { app, Path.GetFullPath(Path.Combine(app, "..")) })
            {
                var relative = Path.Combine(folder, "solver", "bin", "ngspice_con.exe");
                if (File.Exists(relative)) return relative;
            }
            foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(folder)) continue;
                var candidate = Path.Combine(folder, "ngspice_con.exe");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        public static string CreateNetlist(Project project, string analysis)
        {
            if (analysis != "op" && analysis != "tran" && analysis != "dc") throw new ArgumentException("支持 op、tran 和 dc 分析。");
            Circuit.Validate(project, true);
            var builder = new StringBuilder("ElectroForge\n");
            var environment = project.Environment ?? Conditions.Default();
            var parts = Devices.Expand(project);
            foreach (var part in parts)
            {
                var value = Circuit.Number(part.Value);
                if (part.Kind == Circuit.Pulse)
                {
                    var rise = Circuit.Number(Math.Min(project.Step / 50, 1e-9));
                    value = "PULSE(0 " + value + " 0 " + rise + " " + rise + " " +
                        Circuit.Number(project.Stop * 2) + " " + Circuit.Number(project.Stop * 4) + ")";
                }
                else if (part.Kind == Circuit.Led)
                {
                    var model = "efled_" + part.Designator;
                    builder.AppendLine(".model " + model + " D(Is=" + value + " N=2 Rs=2)");
                    value = model;
                }
                else if (part.Kind == Circuit.PhotoSwitch || part.Kind == Circuit.ThermalSwitch)
                {
                    var closed = part.Kind == Circuit.PhotoSwitch ? environment.Lux < part.Value : environment.TempC >= part.Value;
                    value = closed ? "0.25" : "1e9";
                }
                builder.AppendLine(string.Join(" ", part.Designator, Circuit.Net(part.Positive), Circuit.Net(part.Negative), value));
            }
            builder.AppendLine(".temp " + Circuit.Number(environment.TempC));
            if (analysis == "dc")
            {
                var sweep = project.Sweep;
                var source = parts.FirstOrDefault(part => part.Kind == Circuit.Voltage && (sweep == null ||
                    string.Equals(sweep.Source, part.Designator, StringComparison.OrdinalIgnoreCase)));
                if (source == null) throw new InvalidDataException("直流扫描需要选择一个独立直流电压源，可在工具菜单设置。");
                if (sweep == null) sweep = DcSweep.Default(source);
                builder.AppendLine(string.Join(" ", ".dc", source.Designator, Circuit.Number(sweep.Start), Circuit.Number(sweep.Stop), Circuit.Number(sweep.Step)));
            }
            else builder.AppendLine(analysis == "op" ? ".op" :
                    ".tran " + Circuit.Number(project.Step) + " " + Circuit.Number(project.Stop) + " 0 " + Circuit.Number(project.Step));
            builder.Append(".control\nset filetype=ascii\nset numdgt=15\nrun\nwrite result.raw\nquit\n.endc\n.end\n");
            return builder.ToString();
        }

        public Simulation Run(Project project, string analysis)
        {
            var netlist = CreateNetlist(project, analysis);
            if (string.IsNullOrEmpty(binary) || !File.Exists(binary)) throw new FileNotFoundException("未找到 ngspice 求解器。请保留软件旁的 solver 文件夹。");
            var watch = Stopwatch.StartNew();
            var dir = Path.Combine(Path.GetTempPath(), "electroforge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "circuit.cir"), netlist, Encoding.ASCII);
                using (var process = new Process())
                {
                    process.StartInfo = new ProcessStartInfo(binary, "-n -b circuit.cir") {
                        WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true };
                    process.Start();
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    var stderr = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(20000))
                    {
                        try { process.Kill(); } catch (InvalidOperationException) { }
                        process.WaitForExit();
                        throw new TimeoutException("ngspice 在 20 秒内未完成。");
                    }
                    Task.WaitAll(stdout, stderr);
                    var log = (stdout.Result + "\n" + stderr.Result).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    var failures = log.Select(line => line.Trim()).Where(line =>
                        line.StartsWith("Error", StringComparison.OrdinalIgnoreCase) ||
                        line.IndexOf("timestep too small", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        line.IndexOf("simulation(s) aborted", StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
                    var raw = new FileInfo(Path.Combine(dir, "result.raw"));
                    if (process.ExitCode != 0 || !raw.Exists || failures.Length > 0)
                        throw new InvalidOperationException("求解失败。\n" + string.Join("\n", (failures.Length > 0 ? failures : log).Take(8)));
                    if (raw.Length > 48 * 1024 * 1024) throw new InvalidDataException("仿真数据超过 48 MiB。");
                    var result = ReadRaw(raw.FullName, analysis);
                    var kinds = Devices.Expand(project).Select(p => p.Kind).Distinct().ToArray();
                    result.ModelNotes = new List<string>();
                    if (kinds.Contains(Circuit.Led)) result.ModelNotes.Add("LED 使用通用 SPICE 二极管模型，未做实物校准。");
                    if (kinds.Contains(Circuit.PhotoSwitch) || kinds.Contains(Circuit.ThermalSwitch))
                        result.ModelNotes.Add("环境开关按阈值选择 0.25 Ω 或 1 GΩ，环境在单次仿真中保持恒定。");
                    if (project.Name == Samples.Fan)
                        result.ModelNotes.Add("风扇为等效电阻负载，结果表示电气开关状态。");
                    result.Solver = Path.GetFileNameWithoutExtension(binary);
                    result.ElapsedMilliseconds = watch.ElapsedMilliseconds;
                    result.Warnings = log.Where(line => line.IndexOf("warning", StringComparison.OrdinalIgnoreCase) >= 0)
                        .Select(line => line.Trim()).Distinct().Take(20).ToList();
                    return result;
                }
            }
            finally
            {
                try { Directory.Delete(dir, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static string[] Tokens(string line)
        {
            return line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        }

        private static string ReadNonEmpty(StreamReader input)
        {
            string line;
            while ((line = input.ReadLine()) != null)
                if (!string.IsNullOrWhiteSpace(line)) return line;
            throw new InvalidDataException("ngspice 结果提前结束。");
        }

        private static Simulation ReadRaw(string path, string analysis)
        {
            using (var input = new StreamReader(path))
            {
                var result = new Simulation { Analysis = analysis, Time = new List<double>(), Signals = new List<Signal>() };
                int count = 0, points = 0;
                bool values = false, real = false;
                string plot = null, line;
                while ((line = input.ReadLine()) != null)
                {
                    if (line.StartsWith("Plotname:")) plot = line.Substring(9).Trim();
                    else if (line.StartsWith("Flags:")) real = Tokens(line).Contains("real");
                    else if (line.StartsWith("No. Variables:")) int.TryParse(line.Substring(14).Trim(), out count);
                    else if (line.StartsWith("No. Points:")) int.TryParse(line.Substring(11).Trim(), out points);
                    else if (line.Trim() == "Variables:")
                    {
                        if (count <= 0 || count > 500) throw new InvalidDataException("求解结果的变量数无效。");
                        for (var i = 0; i < count; i++)
                        {
                            var fields = Tokens(ReadNonEmpty(input));
                            if (fields.Length != 3) throw new InvalidDataException("求解器变量定义无效。");
                            var unit = fields[2] == "voltage" ? "V" : fields[2] == "current" ? "A" : fields[2] == "time" ? "s" : "";
                            result.Signals.Add(new Signal { Name = fields[1], Unit = unit, Values = new List<double>() });
                        }
                    }
                    else if (line.Trim() == "Values:") { values = true; break; }
                }

                var expectedPlot = analysis == "op" ? "Operating Point" : analysis == "dc" ? "DC transfer characteristic" : "Transient Analysis";
                if (!values || !real || !string.Equals(plot, expectedPlot, StringComparison.OrdinalIgnoreCase) ||
                    points <= 0 || points > 100000 || result.Signals.Count != count)
                    throw new InvalidDataException("求解器返回了无效或不匹配的分析结果。");
                for (var point = 0; point < points; point++)
                    for (var variable = 0; variable < count; variable++)
                    {
                        var fields = Tokens(ReadNonEmpty(input));
                        var expected = variable == 0 ? 2 : 1;
                        double number;
                        if (fields.Length != expected || !double.TryParse(fields[expected - 1], NumberStyles.Float,
                            CultureInfo.InvariantCulture, out number) || !Circuit.Finite(number))
                            throw new InvalidDataException("求解器返回了无效的采样值。");
                        result.Signals[variable].Values.Add(number);
                    }
                if (analysis != "op")
                {
                    if (analysis == "tran")
                    {
                        if (result.Signals[0].Unit != "s") throw new InvalidDataException("瞬态结果缺少时间坐标。");
                        result.Time = result.Signals[0].Values;
                    }
                    else
                    {
                        if (result.Signals[0].Unit != "V") throw new InvalidDataException("扫描结果缺少电压坐标。");
                        result.SweepVolts = result.Signals[0].Values;
                    }
                    result.Signals.RemoveAt(0);
                }
                return result;
            }
        }
    }
}
