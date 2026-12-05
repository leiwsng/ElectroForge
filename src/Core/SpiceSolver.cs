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
            if (analysis != "op" && analysis != "tran") throw new ArgumentException("支持 op 和 tran 两种分析。");
            Circuit.Validate(project, true);
            var builder = new StringBuilder("ElectroForge\n");
            foreach (var part in project.Parts)
            {
                var value = Circuit.Number(part.Value);
                if (part.Kind == Circuit.Pulse)
                {
                    var rise = Circuit.Number(Math.Min(project.Step / 50, 1e-9));
                    value = "PULSE(0 " + value + " 0 " + rise + " " + rise + " " +
                        Circuit.Number(project.Stop * 2) + " " + Circuit.Number(project.Stop * 4) + ")";
                }
                builder.AppendLine(string.Join(" ", part.Designator, Circuit.Net(part.Positive), Circuit.Net(part.Negative), value));
            }
            builder.AppendLine(analysis == "op" ? ".op" :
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

                var expectedPlot = analysis == "op" ? "Operating Point" : "Transient Analysis";
                if (!values || !real || plot != expectedPlot || points <= 0 || points > 100000 || result.Signals.Count != count)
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
                if (analysis == "tran")
                {
                    if (result.Signals[0].Unit != "s") throw new InvalidDataException("瞬态结果缺少时间坐标。");
                    result.Time = result.Signals[0].Values;
                    result.Signals.RemoveAt(0);
                }
                return result;
            }
        }
    }
}
