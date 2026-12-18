using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class Signal
    {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "unit")] public string Unit { get; set; }
        [DataMember(Name = "values")] public List<double> Values { get; set; }
        [DataMember(Name = "real", EmitDefaultValue = false)] public List<double> Real { get; set; }
        [DataMember(Name = "imaginary", EmitDefaultValue = false)] public List<double> Imaginary { get; set; }

        internal void AddPhasor(double real, double imaginary)
        {
            if (!Circuit.Finite(real) || !Circuit.Finite(imaginary)) throw new InvalidDataException("交流信号超出数值范围。");
            var scale = Math.Max(Math.Abs(real), Math.Abs(imaginary));
            var magnitude = scale == 0 ? 0 : scale * Math.Sqrt(Math.Pow(real / scale, 2) + Math.Pow(imaginary / scale, 2));
            if (!Circuit.Finite(magnitude)) throw new InvalidDataException("交流信号超出数值范围。");
            Real.Add(real);
            Imaginary.Add(imaginary);
            Values.Add(magnitude);
        }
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
        [DataMember(Name = "frequencyHz", EmitDefaultValue = false)] public List<double> FrequencyHz { get; set; }
        [DataMember(Name = "acSpacing", EmitDefaultValue = false)] public string AcSpacing { get; set; }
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
            if (!Circuit.Finite(Start) || !Circuit.Finite(Stop) || Math.Abs(Start) > 10000 || Math.Abs(Stop) > 10000)
                throw new InvalidDataException("直流扫描的起始与终止电压须在 ±10 kV 内。");
            if (Stop <= Start) throw new InvalidDataException("终止电压须大于起始电压。");
            if (!Circuit.Finite(Step) || Step <= 0 || Step > Stop - Start)
                throw new InvalidDataException("电压步长须大于零，且不能超过起止电压差。");
            if ((Stop - Start) / Step > 2000)
                throw new InvalidDataException("直流扫描最多 2,001 个采样点。请增大步长或缩小范围。");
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
        private readonly bool preferInProcessDll;
        public SpiceSolver(string binary, bool preferInProcessDll = true)
        {
            this.binary = binary;
            this.preferInProcessDll = preferInProcessDll;
        }

        public bool IsInProcessAvailable
        {
            get
            {
                if (!preferInProcessDll || string.IsNullOrEmpty(binary)) return false;
                if (binary.EndsWith("ngspice.dll", StringComparison.OrdinalIgnoreCase) && File.Exists(binary)) return true;
                return NativeNgspiceRuntime.FindDll(binary) != null;
            }
        }

        private static readonly string ConfigFile = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "ElectroForge", "ngspice.txt");

        private static string ResolveBinary(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var trimmed = path.Trim().Trim('"');
            if (!Path.IsPathRooted(trimmed) || trimmed.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            var full = Path.GetFullPath(trimmed);
            if (File.Exists(full) && string.Equals(Path.GetFileName(full), "ngspice_con.exe", StringComparison.OrdinalIgnoreCase))
                return full;
            if (Directory.Exists(full))
            {
                var direct = Path.Combine(full, "ngspice_con.exe");
                if (File.Exists(direct)) return Path.GetFullPath(direct);
                var nested = Path.Combine(full, "bin", "ngspice_con.exe");
                if (File.Exists(nested)) return Path.GetFullPath(nested);
            }
            return null;
        }

        public static void Configure(string path)
        {
            var resolved = ResolveBinary(path);
            if (resolved == null)
                throw new FileNotFoundException("请选择有效的 ngspice_con.exe 或 Spice64 目录（需使用完整绝对路径）。");
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigFile));
            File.WriteAllText(ConfigFile, resolved);
        }

        public static void ClearConfiguration()
        {
            if (File.Exists(ConfigFile)) File.Delete(ConfigFile);
        }

        public static string Find()
        {
            string source;
            return FindWithSource(out source);
        }

        public static string FindWithSource(out string source)
        {
            var configured = Environment.GetEnvironmentVariable("ELECTROFORGE_NGSPICE");
            if (!string.IsNullOrWhiteSpace(configured))
            {
                var resolved = ResolveBinary(configured);
                if (resolved != null) { source = "env"; return resolved; }
                if (File.Exists(configured)) { source = "env"; return Path.GetFullPath(configured); }
            }
            if (File.Exists(ConfigFile))
            {
                try
                {
                    var saved = ResolveBinary(File.ReadAllText(ConfigFile));
                    if (saved != null) { source = "config"; return saved; }
                }
                catch { }
            }
            var app = AppDomain.CurrentDomain.BaseDirectory;
            foreach (var folder in new[] { app, Path.GetFullPath(Path.Combine(app, "..")) })
            {
                var relative = Path.Combine(folder, "solver", "bin", "ngspice_con.exe");
                if (File.Exists(relative)) { source = "bundled"; return relative; }
            }
            foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(folder)) continue;
                var candidate = Path.Combine(folder, "ngspice_con.exe");
                if (File.Exists(candidate)) { source = "path"; return candidate; }
            }
            source = "none";
            return null;
        }

        public static string CreateNetlist(Project project, string analysis)
        {
            string[] saveCurrents;
            var body = CreateNetlistBody(project, analysis, out saveCurrents);
            var builder = new StringBuilder(body);
            builder.Append(".control\nset filetype=ascii\nset numdgt=15\n");
            if (analysis != "ac" && saveCurrents.Length > 0) builder.AppendLine("save all " + string.Join(" ", saveCurrents));
            builder.Append("run\nwrite result.raw\nquit\n.endc\n.end\n");
            return builder.ToString();
        }

        private static string CreateNetlistBody(Project project, string analysis, out string[] saveCurrents)
        {
            if (analysis != "op" && analysis != "tran" && analysis != "dc" && analysis != "ac")
                throw new ArgumentException("支持 op、tran、dc 和 ac 分析。");
            Circuit.Validate(project, true);
            var builder = new StringBuilder("ElectroForge\n");
            var environment = project.Environment ?? Conditions.Default();
            // Virtual meters and function generators are real SPICE elements in the deck.
            var instrumentParts = InstrumentModels.Electrical(project);
            var parts = Devices.Expand(project).Concat(instrumentParts).ToList();
            var generators = (project.Oscilloscopes ?? new List<SchematicInstrument>())
                .Where(item => item.EffectiveKind == SchematicInstrument.FunctionGenerator)
                .ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
            var motors = parts.Where(part => MotorModel.IsMotor(part.Kind)).ToList();
            if (motors.Count > 0) MotorModel.WriteDefinition(builder);
            var groundAlias = GroundAlias(parts);
            var ac = analysis == "ac" ? project.AcSweep ?? AcSweep.Default() : null;
            Part excitation = null;
            if (ac != null)
            {
                excitation = parts.FirstOrDefault(part => Circuit.Prefix(part.Kind) == "V" &&
                    (string.IsNullOrEmpty(ac.Source) || string.Equals(ac.Source, part.Designator, StringComparison.OrdinalIgnoreCase)));
                if (excitation == null) throw new InvalidDataException("交流扫描需要选择一个独立电压源。");
            }
            foreach (var part in parts)
            {
                var value = Circuit.Number(part.Value);
                if (part.Kind == Circuit.Vcvs)
                {
                    var outP = SpiceNode(part.Positive, groundAlias);
                    var outN = SpiceNode(part.Negative, groundAlias);
                    var ctrlP = SpiceNode(part.ControlPositive, groundAlias);
                    var ctrlN = SpiceNode(part.ControlNegative, groundAlias);
                    builder.AppendLine(string.Join(" ", part.Designator, outP, outN, ctrlP, ctrlN, value));
                    builder.AppendLine("Rin_" + part.Designator + " " + ctrlP + " " + ctrlN + " 1e9");
                    continue;
                }
                if (part.Kind == Circuit.Vccs)
                {
                    var outP = SpiceNode(part.Positive, groundAlias);
                    var outN = SpiceNode(part.Negative, groundAlias);
                    var ctrlP = SpiceNode(part.ControlPositive, groundAlias);
                    var ctrlN = SpiceNode(part.ControlNegative, groundAlias);
                    builder.AppendLine(string.Join(" ", part.Designator, outP, outN, ctrlP, ctrlN, value));
                    builder.AppendLine("Rin_" + part.Designator + " " + ctrlP + " " + ctrlN + " 1e9");
                    continue;
                }
                if (part.Kind == Circuit.OpAmp)
                {
                    var inP = SpiceNode(part.Positive, groundAlias);
                    var inN = SpiceNode(part.Negative, groundAlias);
                    var output = SpiceNode(part.ControlPositive, groundAlias);
                    builder.AppendLine(string.Join(" ", part.Designator, output, "0", inP, inN, value));
                    builder.AppendLine("Rin_" + part.Designator + " " + inP + " " + inN + " 1e7");
                    continue;
                }
                if (part.Kind == Circuit.BjtNpn)
                {
                    var nc = SpiceNode(part.Positive, groundAlias);
                    var nb = SpiceNode(part.Negative, groundAlias);
                    var ne = SpiceNode(part.ControlPositive, groundAlias);
                    var model = "ef_npn_" + part.Designator;
                    builder.AppendLine(".model " + model + " NPN(IS=1e-14 BF=" + value + " VAF=100)");
                    builder.AppendLine(string.Join(" ", part.Designator, nc, nb, ne, model));
                    continue;
                }
                if (part.Kind == Circuit.Transformer)
                {
                    var pp = SpiceNode(part.Positive, groundAlias);
                    var pn = SpiceNode(part.Negative, groundAlias);
                    var sp = SpiceNode(part.ControlPositive, groundAlias);
                    var sn = SpiceNode(part.ControlNegative, groundAlias);
                    var ratio = part.Value;
                    var lp = 10.0;
                    var ls = lp * ratio * ratio;
                    var pInt = "ef_xf_" + part.Designator.ToLowerInvariant() + "_p";
                    builder.AppendLine("Rp_" + part.Designator + " " + pp + " " + pInt + " 0.01");
                    builder.AppendLine("Lp_" + part.Designator + " " + pInt + " " + pn + " " + Circuit.Number(lp));
                    builder.AppendLine("Ls_" + part.Designator + " " + sp + " " + sn + " " + Circuit.Number(ls));
                    builder.AppendLine("K_" + part.Designator + " Lp_" + part.Designator + " Ls_" + part.Designator + " 0.9999");
                    continue;
                }
                if (part.Kind == Circuit.LogicInverter)
                {
                    var input = SpiceNode(part.Positive, groundAlias);
                    var output = SpiceNode(part.Negative, groundAlias);
                    var inputVoltage = input == "0" ? "0" : "v(" + input + ")";
                    builder.AppendLine(part.Designator + " " + output + " 0 V={" + Circuit.Number(part.Value / 2) +
                        "*(1-tanh((" + inputVoltage + "-" + Circuit.Number(part.Value / 2) + ")/" +
                        Circuit.Number(part.Value / 50) + "))}");
                    continue;
                }
                SchematicInstrument generator;
                if (generators.TryGetValue(part.Id, out generator))
                {
                    value = InstrumentModels.FormatGeneratorExpression(generator, analysis);
                    if (part == excitation && analysis == "ac")
                        value = "DC " + Circuit.Number(generator.OffsetVolts) + " AC 1";
                    builder.AppendLine(string.Join(" ", part.Designator, SpiceNode(part.Positive, groundAlias),
                        SpiceNode(part.Negative, groundAlias), value));
                    continue;
                }
                if (MotorModel.IsMotor(part.Kind)) value = MotorModel.InstanceValue(part);
                else if (part.Kind == Circuit.Pulse)
                {
                    var rise = Circuit.Number(Math.Min(project.Step / 50, 1e-9));
                    value = "PULSE(0 " + value + " 0 " + rise + " " + rise + " " +
                        Circuit.Number(project.Stop * 2) + " " + Circuit.Number(project.Stop * 4) + ")";
                }
                else if (part.Kind == Circuit.Sine)
                    value = "SIN(0 " + value + " " + Circuit.Number(part.EffectiveFrequencyHz) + " 0 0 " + Circuit.Number(part.PhaseDegrees) + ")";
                else if (Circuit.IsDiode(part.Kind))
                {
                    var model = "ef_diode_" + part.Designator;
                    builder.AppendLine(".model " + model + " D(" + DiodeModels.Parameters(part) + ")");
                    value = part.Kind == Circuit.Led ? model : model + " area=" + value;
                }
                else if (part.Kind == Circuit.ManualSwitch) value = part.Value == 0 ? "1e9" : "0.01";
                else if (Circuit.IsTemperatureSensor(part.Kind))
                {
                    var resistance = Circuit.TemperatureResistance(part, environment.TempC);
                    if (!Circuit.Finite(resistance) || resistance <= 0)
                        throw new InvalidDataException(part.Designator + " 在当前温度下的等效电阻超出求解范围。");
                    value = Circuit.Number(resistance);
                }
                else if (part.Kind == Circuit.PhotoSwitch || part.Kind == Circuit.ThermalSwitch)
                {
                    var closed = part.Kind == Circuit.PhotoSwitch ? environment.Lux < part.Value : environment.TempC >= part.Value;
                    value = closed ? "0.25" : "1e9";
                }
                if (part == excitation) value += " AC 1";
                builder.AppendLine(string.Join(" ", part.Designator, SpiceNode(part.Positive, groundAlias),
                    SpiceNode(part.Negative, groundAlias), value));
            }
            if (analysis == "tran")
                foreach (var hoist in motors.Where(part => part.Kind == Circuit.Hoist))
                    builder.AppendLine(".ic v(" + hoist.Designator.ToLowerInvariant() + ".speed)=0");
            builder.AppendLine(".temp " + Circuit.Number(environment.TempC));
            if (analysis == "dc")
            {
                var sweep = project.Sweep;
                var source = parts.FirstOrDefault(part => Circuit.IsDcVoltage(part.Kind) && (sweep == null ||
                    string.Equals(sweep.Source, part.Designator, StringComparison.OrdinalIgnoreCase)));
                if (source == null) throw new InvalidDataException("直流扫描需要选择一个独立直流电压源，可在工具菜单设置。");
                if (sweep == null) sweep = DcSweep.Default(source);
                builder.AppendLine(string.Join(" ", ".dc", source.Designator, Circuit.Number(sweep.Start), Circuit.Number(sweep.Stop), Circuit.Number(sweep.Step)));
            }
            else if (ac != null)
                builder.AppendLine(string.Join(" ", ".ac", ac.Spacing, ac.Points.ToString(CultureInfo.InvariantCulture),
                    Circuit.Number(ac.StartHz), Circuit.Number(ac.StopHz)));
            else builder.AppendLine(analysis == "op" ? ".op" :
                    ".tran " + Circuit.Number(project.Step) + " " + Circuit.Number(project.Stop) + " 0 " + Circuit.Number(project.Step));
            saveCurrents = parts.Where(part => Circuit.Prefix(part.Kind) != "V" && part.Kind != Circuit.Inductor &&
                part.Kind != Circuit.LogicInverter && !MotorModel.IsMotor(part.Kind) && !Circuit.IsMultiTerminal(part.Kind))
                .Select(part => "@" + part.Designator + (Circuit.IsDiode(part.Kind) ? "[id]" :
                     part.Kind == Circuit.CurrentSource ? "[current]" : "[i]")).ToArray();
            return builder.ToString();
        }

        private static string GroundAlias(IEnumerable<Part> parts)
        {
            var names = new HashSet<string>(parts.SelectMany(part => Enumerable.Range(0, Circuit.PinCount(part.Kind))
                .Select(pin => Circuit.Net(part.GetNet(pin)))));
            if (!names.Contains("gnd")) return null;
            var alias = "ef_net_gnd";
            for (var index = 2; names.Contains(alias); index++) alias = "ef_net_gnd" + index;
            return alias;
        }

        private static string SpiceNode(string node, string groundAlias)
        {
            node = Circuit.Net(node);
            return node == "gnd" ? groundAlias : node;
        }

        public Simulation Run(Project project, string analysis)
        {
            return Run(project, analysis, CancellationToken.None);
        }

        public Simulation Run(Project project, string analysis, CancellationToken cancellation)
        {
            string[] saveCurrents;
            var deckBody = CreateNetlistBody(project, analysis, out saveCurrents);
            if (string.IsNullOrEmpty(binary) || !File.Exists(binary))
                throw new FileNotFoundException("未找到 ngspice 求解器。请保留软件旁的 solver 文件夹，或运行 scripts/setup-deps.ps1 拉取运行库。");

            // Fast path: in-process libngspice (ngspice.dll) eliminates subprocess startup & temp file I/O (~20x-50x faster)
            if (preferInProcessDll)
            {
                var dllPath = binary.EndsWith("ngspice.dll", StringComparison.OrdinalIgnoreCase)
                    ? binary
                    : NativeNgspiceRuntime.FindDll(binary);
                if (!string.IsNullOrEmpty(dllPath))
                {
                    var dllResult = NativeNgspiceRuntime.TryRun(dllPath, deckBody, saveCurrents, project, analysis, cancellation);
                    if (dllResult != null)
                    {
                        PostProcessResult(project, analysis, dllResult);
                        return dllResult;
                    }
                }
            }

            // Subprocess fallback: ngspice_con.exe
            if (binary.EndsWith("ngspice.dll", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("ngspice.dll 初始化失败且未配置 ngspice_con.exe 回退路径。");

            var netlistBuilder = new StringBuilder(deckBody);
            netlistBuilder.Append(".control\nset filetype=ascii\nset numdgt=15\n");
            if (analysis != "ac" && saveCurrents.Length > 0) netlistBuilder.AppendLine("save all " + string.Join(" ", saveCurrents));
            netlistBuilder.Append("run\nwrite result.raw\nquit\n.endc\n.end\n");
            var netlist = netlistBuilder.ToString();

            var watch = Stopwatch.StartNew();
            var dir = Path.Combine(Path.GetTempPath(), "electroforge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                cancellation.ThrowIfCancellationRequested();
                File.WriteAllText(Path.Combine(dir, "circuit.cir"), netlist, Encoding.ASCII);
                using (var process = new Process())
                {
                    process.StartInfo = new ProcessStartInfo(binary, "-n -b circuit.cir") {
                        WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true };
                    process.Start();
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    var stderr = process.StandardError.ReadToEndAsync();
                    while (!process.WaitForExit(50))
                    {
                        if (cancellation.IsCancellationRequested)
                        {
                            try { process.Kill(); } catch (InvalidOperationException) { }
                            try { process.WaitForExit(1000); } catch (InvalidOperationException) { }
                            throw new OperationCanceledException("仿真已停止。", cancellation);
                        }
                        if (watch.ElapsedMilliseconds > 20000)
                        {
                            try { process.Kill(); } catch (InvalidOperationException) { }
                            process.WaitForExit();
                            throw new TimeoutException("ngspice 在 20 秒内未完成。");
                        }
                    }
                    Task.WaitAll(stdout, stderr);
                    var log = (stdout.Result + "\n" + stderr.Result).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    var failures = log.Select(line => line.Trim()).Where(line =>
                        line.StartsWith("Error", StringComparison.OrdinalIgnoreCase) ||
                        line.IndexOf("timestep too small", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        line.IndexOf("simulation(s) aborted", StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
                    var raw = new FileInfo(Path.Combine(dir, "result.raw"));
                    if (process.ExitCode != 0 || !raw.Exists || failures.Length > 0)
                        throw new InvalidOperationException(NativeNgspiceRuntime.BuildFriendlyFailureMessage(failures.Length > 0 ? failures : log, "求解失败。"));
                    if (raw.Length > 48 * 1024 * 1024) throw new InvalidDataException("仿真数据超过 48 MiB。");
                    var result = ReadRaw(raw.FullName, analysis);
                    PostProcessResult(project, analysis, result);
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

        private static void PostProcessResult(Project project, string analysis, Simulation result)
        {
            if (analysis == "ac") result.AcSpacing = (project.AcSweep ?? AcSweep.Default()).Spacing;
            var parts = Devices.Expand(project);
            var groundAlias = GroundAlias(parts);
            if (groundAlias != null)
            {
                var groundNamedSignal = result.Signals.Find(signal => signal.Name == "v(" + groundAlias + ")");
                if (groundNamedSignal != null) groundNamedSignal.Name = "v(gnd)";
            }
            if (analysis == "ac")
                foreach (var part in parts.Where(part => part.Kind == Circuit.Resistor || Circuit.IsCapacitor(part.Kind) ||
                    Circuit.IsTemperatureSensor(part.Kind)))
                {
                    var equivalent = Circuit.IsTemperatureSensor(part.Kind) ? new Part { Kind = Circuit.Resistor,
                        Designator = part.Designator, Positive = part.Positive, Negative = part.Negative,
                        Value = Circuit.TemperatureResistance(part, (project.Environment ?? Conditions.Default()).TempC) } : part;
                    var current = SimulationProbes.Current(result, equivalent);
                    if (current != null) result.Signals.Add(current);
                }
            var kinds = parts.Select(p => p.Kind).Distinct().ToArray();
            result.ModelNotes = new List<string>();
            foreach (var motor in parts.Where(part => MotorModel.IsMotor(part.Kind))) MotorModel.ReadSignals(result, motor);
            if (kinds.Any(MotorModel.IsMotor)) result.ModelNotes.Add(MotorModel.Note);
            if (kinds.Any(MotorModel.HasLinearMotion)) result.ModelNotes.Add(MotorModel.DriveNote);
            if (kinds.Contains(Circuit.OpAmp))
                result.ModelNotes.Add("理想运算放大器采用高开环增益受控源模型（输入阻抗 10 MΩ），未模拟电源轨饱和与压摆率。");
            if (kinds.Contains(Circuit.BjtNpn))
                result.ModelNotes.Add("NPN 三极管采用通用 Gummel–Poon 直流模型（IS=1e-14 A，VAF=100 V，可调 β），未模拟高频结电容。");
            if (kinds.Contains(Circuit.Transformer))
                result.ModelNotes.Add("理想变压器采用高耦合度双绕组电感模型（k=0.9999，原边微阻 10 mΩ，Lp=10 H），适用于交流与暂态变压。");
            if (kinds.Contains(Circuit.LogicInverter))
                result.ModelNotes.Add("反相器为接地参考的行为模型，阈值为高电平的一半。未建模电源引脚、传播延时及数字事件。");
            if (kinds.Contains(Circuit.Led)) result.ModelNotes.Add("LED 使用通用 SPICE 二极管模型，未做实物校准。");
            if (kinds.Any(kind => Circuit.IsDiode(kind) && kind != Circuit.Led)) result.ModelNotes.Add(DiodeModels.Note);
            if (kinds.Contains(Circuit.PhotoSwitch) || kinds.Contains(Circuit.ThermalSwitch))
                result.ModelNotes.Add("环境开关按阈值选择 0.25 Ω 或 1 GΩ，环境在单次仿真中保持恒定。");
            if (kinds.Any(Circuit.IsTemperatureSensor))
                result.ModelNotes.Add("温度传感器按工程环境温度计算电阻（NTC：B = 3950 K，铂电阻：Callendar–Van Dusen），未模拟自热。");
            if (kinds.Contains(Circuit.PolarizedCapacitor))
                result.ModelNotes.Add("有极性电容使用理想电容模型，未模拟反接失效、漏电或 ESR。");
            if (project.Name == Samples.Fan || (project.Devices ?? new List<DeviceInstance>()).Any(device =>
                string.Equals(device.Definition.Id, Devices.FanLoadId, StringComparison.OrdinalIgnoreCase)))
                result.ModelNotes.Add(Devices.FanModelNote);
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
                bool values = false;
                var ac = analysis == "ac";
                string flags = null;
                string plot = null, line;
                while ((line = input.ReadLine()) != null)
                {
                    if (line.StartsWith("Plotname:")) plot = line.Substring(9).Trim();
                    else if (line.StartsWith("Flags:")) flags = line;
                    else if (line.StartsWith("No. Variables:")) int.TryParse(line.Substring(14).Trim(), out count);
                    else if (line.StartsWith("No. Points:")) int.TryParse(line.Substring(11).Trim(), out points);
                    else if (line.Trim() == "Variables:")
                    {
                        if (count <= 0 || count > 1200) throw new InvalidDataException("求解结果的变量数无效。");
                        for (var i = 0; i < count; i++)
                        {
                            var fields = Tokens(ReadNonEmpty(input));
                            if (fields.Length < 3) throw new InvalidDataException("求解器变量定义无效。");
                            var unit = fields[2] == "voltage" ? "V" : fields[2] == "current" ? "A" :
                                fields[2] == "time" ? "s" : fields[2] == "frequency" ? "Hz" : "";
                            var signalName = fields[1];
                            if (unit == "A" && signalName.StartsWith("i(@", StringComparison.Ordinal))
                            {
                                var attribute = signalName.IndexOf('[', 3);
                                if (attribute > 3) signalName = "i(" + signalName.Substring(3, attribute - 3) + ")";
                            }
                            result.Signals.Add(new Signal { Name = signalName, Unit = unit, Values = new List<double>(),
                                Real = ac ? new List<double>() : null, Imaginary = ac ? new List<double>() : null });
                        }
                    }
                    else if (line.Trim() == "Values:") { values = true; break; }
                }

                var expectedPlot = analysis == "op" ? "Operating Point" : analysis == "dc" ? "DC transfer characteristic" :
                    ac ? "AC Analysis" : "Transient Analysis";
                if (!values || flags == null || !Tokens(flags).Contains(ac ? "complex" : "real") ||
                    !string.Equals(plot, expectedPlot, StringComparison.OrdinalIgnoreCase) ||
                    points <= 0 || points > 100000 || result.Signals.Count != count)
                    throw new InvalidDataException("求解器返回了无效或不匹配的分析结果。");
                for (var point = 0; point < points; point++)
                    for (var variable = 0; variable < count; variable++)
                    {
                        var fields = Tokens(ReadNonEmpty(input));
                        var expected = variable == 0 ? 2 : 1;
                        if (fields.Length != expected)
                            throw new InvalidDataException("求解器返回了无效的采样值。");
                        var sample = fields[expected - 1];
                        var signal = result.Signals[variable];
                        if (ac)
                        {
                            var pair = sample.Split(',');
                            if (pair.Length != 2) throw new InvalidDataException("求解器返回了无效的复数采样值。");
                            signal.AddPhasor(ReadSample(pair[0]), ReadSample(pair[1]));
                        }
                        else signal.Values.Add(ReadSample(sample));
                    }
                if (analysis != "op")
                {
                    if (analysis == "tran")
                    {
                        if (result.Signals[0].Unit != "s") throw new InvalidDataException("瞬态结果缺少时间坐标。");
                        result.Time = result.Signals[0].Values;
                    }
                    else if (ac)
                    {
                        var frequency = result.Signals[0];
                        if (frequency.Unit != "Hz" || frequency.Real[0] <= 0 ||
                            frequency.Real.Zip(frequency.Real.Skip(1), (left, right) => left < right).Any(ascending => !ascending))
                            throw new InvalidDataException("交流结果缺少递增的频率坐标。");
                        result.FrequencyHz = frequency.Real;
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

        private static double ReadSample(string text)
        {
            double value;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !Circuit.Finite(value))
                throw new InvalidDataException("求解器返回了无效的采样值。");
            return value;
        }
    }
}
