using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class Part
    {
        [DataMember(Name = "id", Order = 1)] public string Id { get; set; }
        [DataMember(Name = "kind", Order = 2)] public string Kind { get; set; }
        [DataMember(Name = "designator", Order = 3)] public string Designator { get; set; }
        [DataMember(Name = "positiveNet", Order = 4)] public string Positive { get; set; }
        [DataMember(Name = "negativeNet", Order = 5)] public string Negative { get; set; }
        [DataMember(Name = "valueSI", Order = 6)] public double Value { get; set; }
        [DataMember(Name = "x", EmitDefaultValue = false, Order = 7)] public double? X { get; set; }
        [DataMember(Name = "y", EmitDefaultValue = false, Order = 8)] public double? Y { get; set; }
        [DataMember(Name = "mirrored", EmitDefaultValue = false, Order = 9)] public bool? Mirrored { get; set; }
        [DataMember(Name = "rotation", EmitDefaultValue = false, Order = 10)] public int Rotation { get; set; }
        [DataMember(Name = "librarySymbol", EmitDefaultValue = false, Order = 11)] public string LibrarySymbol { get; set; }
        [DataMember(Name = "phaseDegrees", EmitDefaultValue = false, Order = 12)] public double PhaseDegrees { get; set; }
        [DataMember(Name = "importedSymbol", EmitDefaultValue = false, Order = 13)] public ImportedSymbol ImportedSymbol { get; set; }
        [DataMember(Name = "frequencyHz", EmitDefaultValue = false, Order = 14)] public double FrequencyHz { get; set; }
        [DataMember(Name = "controlPositiveNet", EmitDefaultValue = false, Order = 15)] public string ControlPositive { get; set; }
        [DataMember(Name = "controlNegativeNet", EmitDefaultValue = false, Order = 16)] public string ControlNegative { get; set; }

        [IgnoreDataMember] public double EffectiveFrequencyHz { get { return FrequencyHz > 0 ? FrequencyHz : 50; } }

        public string GetNet(int pin)
        {
            switch (pin)
            {
                case 0: return Positive;
                case 1: return Negative;
                case 2: return ControlPositive;
                case 3: return ControlNegative;
                default: throw new ArgumentOutOfRangeException("pin");
            }
        }

        public void SetNet(int pin, string net)
        {
            switch (pin)
            {
                case 0: Positive = net; break;
                case 1: Negative = net; break;
                case 2: ControlPositive = net; break;
                case 3: ControlNegative = net; break;
                default: throw new ArgumentOutOfRangeException("pin");
            }
        }

        public Part Copy() { return (Part)MemberwiseClone(); }
    }

    [DataContract]
    public sealed class Project
    {
        [DataMember(Name = "schemaVersion", Order = 1)] public int Version { get; set; }
        [DataMember(Name = "id", Order = 2)] public string Id { get; set; }
        [DataMember(Name = "name", Order = 3)] public string Name { get; set; }
        [DataMember(Name = "parts", Order = 4)] public List<Part> Parts { get; set; }
        [DataMember(Name = "transientStopSeconds", Order = 5)] public double Stop { get; set; }
        [DataMember(Name = "transientStepSeconds", Order = 6)] public double Step { get; set; }
        [DataMember(Name = "environment", EmitDefaultValue = false, Order = 7)] public Conditions Environment { get; set; }
        [DataMember(Name = "devices", EmitDefaultValue = false, Order = 8)] public List<DeviceInstance> Devices { get; set; }
        [DataMember(Name = "references", EmitDefaultValue = false, Order = 9)] public List<AssetReference> References { get; set; }
        [DataMember(Name = "dcSweep", EmitDefaultValue = false, Order = 10)] public DcSweep Sweep { get; set; }
        [DataMember(Name = "preferredAnalysis", EmitDefaultValue = false, Order = 11)] public string PreferredAnalysis { get; set; }
        [DataMember(Name = "wires", EmitDefaultValue = false, Order = 12)] public List<SchematicWire> Wires { get; set; }
        [DataMember(Name = "grounds", EmitDefaultValue = false, Order = 13)] public List<GroundSymbol> Grounds { get; set; }
        [DataMember(Name = "junctions", EmitDefaultValue = false, Order = 14)] public List<WireJunction> Junctions { get; set; }
        /// <summary>Placed instruments. The JSON member keeps the historical "oscilloscopes"
        /// name so projects written before meters existed still load; a missing kind is a scope.</summary>
        [DataMember(Name = "oscilloscopes", EmitDefaultValue = false, Order = 30)] public List<SchematicInstrument> Oscilloscopes { get; set; }
        [IgnoreDataMember] public List<SchematicInstrument> Instruments { get { return Oscilloscopes; } }
        [DataMember(Name = "acSweep", EmitDefaultValue = false, Order = 15)] public AcSweep AcSweep { get; set; }
        [DataMember(Name = "mechanical", EmitDefaultValue = false, Order = 16)] public MechanicalWorld Mechanical { get; set; }
        [DataMember(Name = "blocks", EmitDefaultValue = false, Order = 17)] public BlockAssembly Blocks { get; set; }
        [DataMember(Name = "benchmarkKey", EmitDefaultValue = false, Order = 31)] public string BenchmarkKey { get; set; }
        [DataMember(Name = "benchmarkRuleVersion", EmitDefaultValue = false, Order = 32)] public int BenchmarkRuleVersion { get; set; }

        public static Project Create(string name)
        {
            return new Project { Version = 2, Id = Guid.NewGuid().ToString("D"), Name = name,
                Parts = new List<Part>(), Stop = 0.005, Step = 0.00001, Environment = Conditions.Default(),
                Devices = new List<DeviceInstance>(), References = new List<AssetReference>() };
        }

        public Part Add(string kind, string positive, string negative, double value,
            string controlPositive = null, string controlNegative = null)
        {
            var prefix = Circuit.Prefix(kind);
            var next = 1;
            while (Parts.Any(p => string.Equals(p.Designator, prefix + next, StringComparison.OrdinalIgnoreCase))) next++;
            var pins = Circuit.PinCount(kind);
            var part = new Part { Id = Guid.NewGuid().ToString("D"), Kind = kind, Designator = prefix + next,
                Positive = positive, Negative = negative, Value = value,
                ControlPositive = pins >= 3 ? (controlPositive ?? global::ElectroForge.Core.Devices.UnconnectedNet()) : null,
                ControlNegative = pins >= 4 ? (controlNegative ?? global::ElectroForge.Core.Devices.UnconnectedNet()) : null };
            Parts.Add(part);
            return part;
        }

        public Part AddUnconnected(string kind, double value)
        {
            var pins = Circuit.PinCount(kind);
            return Add(kind, global::ElectroForge.Core.Devices.UnconnectedNet(), global::ElectroForge.Core.Devices.UnconnectedNet(), value,
                pins >= 3 ? global::ElectroForge.Core.Devices.UnconnectedNet() : null,
                pins >= 4 ? global::ElectroForge.Core.Devices.UnconnectedNet() : null);
        }
    }

    public static class Circuit
    {
        public const string Voltage = "voltage";
        public const string CurrentSource = "current_source";
        public const string Battery = "battery";
        public const string Pulse = "pulse";
        public const string Sine = "sine";
        public const string Resistor = "resistor";
        public const string Capacitor = "capacitor";
        public const string PolarizedCapacitor = "polarized_capacitor";
        public const string NtcThermistor = "ntc_thermistor";
        public const string PlatinumRtd = "platinum_rtd";
        public const string Inductor = "inductor";
        public const string Led = "led";
        public const string SwitchingDiode = "diode_1n4148";
        public const string RectifierDiode = "diode_1n4007";
        public const string SchottkyDiode = "diode_1n5819";
        public const string ZenerDiode = "diode_bzx55c5v1";
        public const string ManualSwitch = "manual_switch";
        public const string LogicInverter = "logic_inverter";
        public const string PhotoSwitch = "photo_switch";
        public const string ThermalSwitch = "thermal_switch";
        public const string DcMotor = "dc_motor";
        public const string Conveyor = "conveyor_drive";
        public const string Hoist = "hoist_drive";
        public const string Vcvs = "vcvs";
        public const string Vccs = "vccs";
        public const string OpAmp = "opamp";
        public const string BjtNpn = "bjt_npn";
        public const string Transformer = "transformer";
        public static readonly string[] Kinds = { Voltage, Pulse, Sine, Resistor, Capacitor, Inductor, Led, SwitchingDiode,
            RectifierDiode, SchottkyDiode, ZenerDiode, ManualSwitch, PhotoSwitch, ThermalSwitch, CurrentSource, Battery, DcMotor,
            Conveyor, Hoist, LogicInverter, PolarizedCapacitor, NtcThermistor, PlatinumRtd,
            Vcvs, Vccs, OpAmp, BjtNpn, Transformer };
        private static readonly Regex NetPattern = new Regex(@"^(?:0|[A-Za-z][A-Za-z0-9_]{0,30})\z");
        private static readonly Regex ReferencePattern = new Regex(@"^[A-Za-z][A-Za-z0-9_]{0,30}\z");

        /// <summary>
        /// UX-09: Parses decimal, scientific notation, or engineering-unit strings (e.g. "2.2k", "10u", "100m", "1M", "4.7n", "1kΩ").
        /// </summary>
        public static bool TryParseEngineeringValue(string raw, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var s = raw.Trim().Replace(" ", "");
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                return Finite(value);

            // Strip common trailing electrical unit symbols
            string[] unitSuffixes = { "ohm", "ohms", "hz", "Ω", "ω", "v", "a", "f", "h", "w" };
            foreach (var unit in unitSuffixes)
            {
                if (s.Length > unit.Length && s.EndsWith(unit, StringComparison.OrdinalIgnoreCase))
                {
                    // Avoid stripping 'f' or 'a' if it would leave nothing numeric, or 'm'/'M' prefix
                    var candidate = s.Substring(0, s.Length - unit.Length);
                    if (candidate.Length > 0 && (char.IsDigit(candidate[candidate.Length - 1]) ||
                        "kKmMuµμnNpPgG".IndexOf(candidate[candidate.Length - 1]) >= 0 ||
                        candidate.EndsWith("meg", StringComparison.OrdinalIgnoreCase)))
                    {
                        s = candidate;
                        break;
                    }
                }
            }

            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                return Finite(value);

            double multiplier = 1.0;
            string numPart = s;
            if (s.EndsWith("Meg", StringComparison.OrdinalIgnoreCase) && s.Length > 3)
            {
                multiplier = 1e6;
                numPart = s.Substring(0, s.Length - 3);
            }
            else if (s.Length > 1)
            {
                var last = s[s.Length - 1];
                if (last == 'G' || last == 'g') { multiplier = 1e9; numPart = s.Substring(0, s.Length - 1); }
                else if (last == 'M') { multiplier = 1e6; numPart = s.Substring(0, s.Length - 1); }
                else if (last == 'k' || last == 'K') { multiplier = 1e3; numPart = s.Substring(0, s.Length - 1); }
                else if (last == 'm') { multiplier = 1e-3; numPart = s.Substring(0, s.Length - 1); }
                else if (last == 'u' || last == 'U' || last == 'µ' || last == 'μ') { multiplier = 1e-6; numPart = s.Substring(0, s.Length - 1); }
                else if (last == 'n' || last == 'N') { multiplier = 1e-9; numPart = s.Substring(0, s.Length - 1); }
                else if (last == 'p' || last == 'P') { multiplier = 1e-12; numPart = s.Substring(0, s.Length - 1); }
                else return false;
            }
            else return false;

            double baseVal;
            if (!double.TryParse(numPart, NumberStyles.Float, CultureInfo.InvariantCulture, out baseVal))
                return false;
            value = baseVal * multiplier;
            return Finite(value);
        }

        /// <summary>
        /// UX-11: Builds deterministic short display aliases (N1, N2, ...) and endpoint summaries for auto-generated internal nets (n_...).
        /// </summary>
        public static Dictionary<string, Tuple<string, string>> BuildReadableNetAliases(Project project)
        {
            var result = new Dictionary<string, Tuple<string, string>>(StringComparer.OrdinalIgnoreCase);
            if (project == null || project.Parts == null) return result;
            var nets = SchematicConnections.Resolve(project);
            var byNet = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in project.Parts)
            {
                if (part == null) continue;
                var pinCount = PinCount(part.Kind);
                for (int pin = 0; pin < pinCount; pin++)
                {
                    string resolved;
                    if (!nets.TryGetValue(new SchematicTerminal(part.Id, pin), out resolved)) continue;
                    if (string.IsNullOrEmpty(resolved) || !resolved.StartsWith("n_", StringComparison.OrdinalIgnoreCase) || resolved.Length <= 6)
                        continue;
                    List<string> endpoints;
                    if (!byNet.TryGetValue(resolved, out endpoints)) byNet[resolved] = endpoints = new List<string>();
                    var pinNames = PinNames(part.Kind);
                    var pinLabel = pinNames != null && pin >= 0 && pin < pinNames.Length ? pinNames[pin] : (pin + 1).ToString(CultureInfo.InvariantCulture);
                    endpoints.Add(part.Designator + "." + pinLabel);
                }
            }
            var idx = 1;
            foreach (var kv in byNet.OrderBy(k => k.Value.FirstOrDefault() ?? k.Key, StringComparer.OrdinalIgnoreCase))
            {
                var summary = string.Join(" — ", kv.Value.Take(3));
                if (kv.Value.Count > 3) summary += " 等";
                result[kv.Key] = Tuple.Create("N" + (idx++), summary);
            }
            return result;
        }

        public static string Label(string kind)
        {
            switch (kind)
            {
                case Voltage: return "直流电压源";
                case CurrentSource: return "直流电流源";
                case Battery: return "电池";
                case Pulse: return "阶跃电压源";
                case Sine: return "正弦交流电压源";
                case Resistor: return "电阻";
                case Capacitor: return "电容";
                case PolarizedCapacitor: return "有极性电容";
                case NtcThermistor: return "NTC 热敏电阻";
                case PlatinumRtd: return "铂热电阻";
                case Inductor: return "电感";
                case Led: return "发光二极管";
                case SwitchingDiode: return "1N4148 开关二极管";
                case RectifierDiode: return "1N4007 整流二极管";
                case SchottkyDiode: return "1N5819 肖特基二极管";
                case ZenerDiode: return "BZX55C5V1 稳压二极管";
                case ManualSwitch: return "手动开关";
                case LogicInverter: return "逻辑反相器";
                case PhotoSwitch: return "光控开关";
                case ThermalSwitch: return "温控开关";
                case DcMotor: return "有刷直流电机";
                case Conveyor: return "减速输送带";
                case Hoist: return "卷扬升降机";
                case Vcvs: return "压控电压源 (VCVS)";
                case Vccs: return "压控电流源 (VCCS)";
                case OpAmp: return "理想运算放大器";
                case BjtNpn: return "NPN 三极管";
                case Transformer: return "理想变压器";
                default: throw new ArgumentException("未知元件类型");
            }
        }

        public static string Prefix(string kind)
        {
            switch (kind)
            {
                case Voltage:
                case Battery:
                case Sine:
                case Pulse: return "V";
                case CurrentSource: return "I";
                case Resistor:
                case NtcThermistor:
                case PlatinumRtd: return "R";
                case Capacitor:
                case PolarizedCapacitor: return "C";
                case Inductor: return "L";
                case Led:
                case SwitchingDiode:
                case RectifierDiode:
                case SchottkyDiode:
                case ZenerDiode: return "D";
                case PhotoSwitch:
                case ManualSwitch:
                case ThermalSwitch: return "R";
                case DcMotor:
                case Conveyor:
                case Hoist:
                case Transformer: return "X";
                case Vcvs:
                case OpAmp: return "E";
                case Vccs: return "G";
                case BjtNpn: return "Q";
                case LogicInverter: return "B";
                default: throw new ArgumentException("未知元件类型");
            }
        }

        public static string Unit(string kind)
        {
            switch (kind)
            {
                case Voltage:
                case Battery:
                case Pulse: return "V";
                case Sine: return "Vpk";
                case CurrentSource: return "A";
                case Resistor: return "Ω";
                case Capacitor:
                case PolarizedCapacitor: return "F";
                case NtcThermistor: return "Ω @ 25 °C";
                case PlatinumRtd: return "Ω @ 0 °C";
                case Inductor: return "H";
                case Led: return "A (Is)";
                case SwitchingDiode:
                case RectifierDiode:
                case SchottkyDiode:
                case ZenerDiode: return "area";
                case ManualSwitch: return "0/1";
                case LogicInverter: return "V";
                case PhotoSwitch: return "lx";
                case ThermalSwitch: return "°C";
                case DcMotor: return "N·m·s/rad";
                case Conveyor:
                case Hoist: return "kg";
                case Vcvs:
                case OpAmp: return "V/V";
                case Vccs: return "S";
                case BjtNpn: return "β";
                case Transformer: return "N2/N1";
                default: throw new ArgumentException("未知元件类型");
            }
        }

        public static int PinCount(string kind)
        {
            switch (kind)
            {
                case OpAmp:
                case BjtNpn: return 3;
                case Vcvs:
                case Vccs:
                case Transformer: return 4;
                default: return 2;
            }
        }

        public static bool IsMultiTerminal(string kind) { return PinCount(kind) > 2; }

        public static string[] PinNames(string kind)
        {
            switch (kind)
            {
                case OpAmp: return new[] { "+", "−", "out" };
                case BjtNpn: return new[] { "C", "B", "E" };
                case Vcvs:
                case Vccs: return new[] { "out+", "out−", "ctrl+", "ctrl−" };
                case Transformer: return new[] { "P+", "P−", "S+", "S−" };
                default: return new[] { "+", "−" };
            }
        }

        public static bool Finite(double n) { return !double.IsNaN(n) && !double.IsInfinity(n); }
        internal static bool ValidPosition(double x, double y)
        {
            return Finite(x) && Finite(y) && Math.Abs(x) <= 10000000 && Math.Abs(y) <= 10000000;
        }
        public static bool IsDcVoltage(string kind) { return kind == Voltage || kind == Battery; }
        public static bool IsCapacitor(string kind) { return kind == Capacitor || kind == PolarizedCapacitor; }
        internal static bool IsTemperatureSensor(string kind) { return kind == NtcThermistor || kind == PlatinumRtd; }

        internal static double TemperatureResistance(Part part, double celsius)
        {
            if (part.Kind == NtcThermistor)
                return part.Value * Math.Exp(3950 * (1 / (celsius + 273.15) - 1 / 298.15));
            var square = celsius * celsius;
            var ratio = 1 + 3.9083e-3 * celsius - 5.775e-7 * square;
            if (celsius < 0) ratio -= 4.183e-12 * square * celsius * (celsius - 100);
            return part.Value * ratio;
        }
        public static bool IsDiode(string kind) { return kind == Led || kind == SwitchingDiode || kind == RectifierDiode || kind == SchottkyDiode || kind == ZenerDiode; }
        public static bool IsTimeSource(string kind) { return kind == Pulse || kind == Sine; }
        public static string Number(double n) { return n.ToString("G17", CultureInfo.InvariantCulture); }

        public static string FormatValue(double value, string kind)
        {
            var unit = Unit(kind);
            var mag = Math.Abs(value);
            if (!Finite(value)) return "—";
            if (mag >= 1e9) return (value / 1e9).ToString("G4", CultureInfo.InvariantCulture) + " G" + unit;
            if (mag >= 1e6) return (value / 1e6).ToString("G4", CultureInfo.InvariantCulture) + " M" + unit;
            if (mag >= 1e3) return (value / 1e3).ToString("G4", CultureInfo.InvariantCulture) + " k" + unit;
            if (mag >= 1.0 || mag == 0.0) return value.ToString("G4", CultureInfo.InvariantCulture) + (string.IsNullOrEmpty(unit) ? "" : " " + unit);
            if (mag >= 1e-3) return (value * 1e3).ToString("G4", CultureInfo.InvariantCulture) + " m" + unit;
            if (mag >= 1e-6) return (value * 1e6).ToString("G4", CultureInfo.InvariantCulture) + " µ" + unit;
            if (mag >= 1e-9) return (value * 1e9).ToString("G4", CultureInfo.InvariantCulture) + " n" + unit;
            return (value * 1e12).ToString("G4", CultureInfo.InvariantCulture) + " p" + unit;
        }
        public static string Net(string name) { return (name ?? "").Trim().ToLowerInvariant(); }
        public static bool IsNet(string name) { return NetPattern.IsMatch(Net(name)); }
        public static double DefaultValue(string kind)
        {
            switch (kind)
            {
                case Resistor: return 1000;
                case Capacitor: return 1e-6;
                case PolarizedCapacitor: return 100e-6;
                case NtcThermistor: return 10000;
                case PlatinumRtd: return 100;
                case Inductor: return 0.1;
                case Led: return 1e-20;
                case SwitchingDiode:
                case RectifierDiode:
                case SchottkyDiode:
                case ZenerDiode: return 1;
                case ManualSwitch: return 0;
                case LogicInverter: return 5;
                case PhotoSwitch: return 100;
                case ThermalSwitch: return 30;
                case CurrentSource: return 0.001;
                case DcMotor: return MotorModel.DefaultDamping;
                case Conveyor: return 2;
                case Hoist: return 1.5;
                case Vcvs: return 2;
                case Vccs: return 0.01;
                case OpAmp: return 1e5;
                case BjtNpn: return 100;
                case Transformer: return 2;
                default: return 5;
            }
        }

        public static void Validate(Project project, bool forSimulation)
        {
            Guid unused;
            if (project == null || (project.Version != 1 && project.Version != 2) || !Guid.TryParse(project.Id, out unused) ||
                string.IsNullOrWhiteSpace(project.Name) || project.Name.Length > 100 ||
                project.Parts == null || project.Parts.Count > 100)
                throw new InvalidDataException("工程文件不符合 ElectroForge 工程格式 v1/v2。");

            if (!Finite(project.Step) || project.Step < 1e-9)
                throw new InvalidDataException("瞬态采样步长至少为 1 ns（0.000001 ms）。");
            if (!Finite(project.Stop) || project.Stop <= 0 || project.Stop > 1000)
                throw new InvalidDataException("瞬态时长须大于零且不超过 1000 秒。");
            if (project.Stop <= project.Step)
                throw new InvalidDataException("瞬态时长须大于采样步长。");
            if (project.Stop / project.Step > 20000)
                throw new InvalidDataException("瞬态采样间隔最多 20,000 个。请增大步长或缩短时长。");

            (project.Environment ?? Conditions.Default()).Validate();
            if (project.Sweep != null) project.Sweep.Validate();
            if (project.AcSweep != null) project.AcSweep.Validate();
            if (project.Mechanical != null) project.Mechanical.Validate();
            if (project.Blocks != null) project.Blocks.Validate();
            if (project.PreferredAnalysis != null && project.PreferredAnalysis != "op" &&
                project.PreferredAnalysis != "tran" && project.PreferredAnalysis != "dc" && project.PreferredAnalysis != "ac")
                throw new InvalidDataException("工程包含未知分析方式。");
            AssetReference.ValidateAll(project.References);
            var parts = Devices.Expand(project);
            if (parts.Count > 100) throw new InvalidDataException("展开后的工程支持最多 100 个元件。");
            ValidateParts(parts, false);
            if (forSimulation)
            {
                var first = ElectricalRules.Evaluate(parts.Concat(InstrumentModels.Electrical(project)), false).FirstOrDefault();
                if (first != null) throw new InvalidDataException(first.Message);
            }
        }

        internal static void ValidateParts(IEnumerable<Part> parts, bool forSimulation)
        {
            var ids = new HashSet<Guid>();
            var refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in parts)
            {
                Guid id;
                if (part == null || !Guid.TryParse(part.Id, out id) || !ids.Add(id) || !Kinds.Contains(part.Kind))
                    throw new InvalidDataException("元件 ID 重复或类型不受支持。");
                if (!ReferencePattern.IsMatch(part.Designator ?? "") || !refs.Add(part.Designator) ||
                    !part.Designator.StartsWith(Prefix(part.Kind), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("位号须唯一，并以元件类型前缀 " + Prefix(part.Kind) + " 开头。");

                var pinCount = PinCount(part.Kind);
                for (var pin = 0; pin < pinCount; pin++)
                {
                    var net = Net(part.GetNet(pin));
                    if (!NetPattern.IsMatch(net))
                        throw new InvalidDataException(part.Designator + " 的网络名无效。网络名使用英文字母、数字或下划线，0 表示参考地。");
                }
                if (!Finite(part.Value) || (part.Kind == ThermalSwitch && (part.Value < -100 || part.Value > 250)) ||
                    (part.Kind == ManualSwitch && part.Value != 0 && part.Value != 1) ||
                    (Prefix(part.Kind) != "V" && part.Kind != CurrentSource && part.Kind != ThermalSwitch &&
                     part.Kind != ManualSwitch && part.Kind != Vcvs && part.Kind != Vccs && part.Value <= 0))
                    throw new InvalidDataException(part.Designator + " 的数值无效。无源元件数值须大于零。");
                if (part.Kind == OpAmp && (part.Value < 10 || part.Value > 1e9))
                    throw new InvalidDataException(part.Designator + " 的开环增益须在 10 至 1e9 之间。");
                if (part.Kind == BjtNpn && (part.Value < 1 || part.Value > 10000))
                    throw new InvalidDataException(part.Designator + " 的电流放大系数 β 须在 1 至 10,000 之间。");
                if (part.Kind == Transformer && (part.Value < 1e-3 || part.Value > 1e3))
                    throw new InvalidDataException(part.Designator + " 的变比 N2/N1 须在 0.001 至 1,000 之间。");
                if (part.Kind == DcMotor && (part.Value < 1e-7 || part.Value > 1))
                    throw new InvalidDataException(part.Designator + " 的总黏性阻尼须在 1e-7 至 1 N·m·s/rad 内。");
                if (part.Kind == LogicInverter && (part.Value < 0.1 || part.Value > 24))
                    throw new InvalidDataException(part.Designator + " 的逻辑高电平须在 0.1 至 24 V 内。");
                if (MotorModel.HasLinearMotion(part.Kind) && (part.Value < 0.001 || part.Value > 20))
                    throw new InvalidDataException(part.Designator + " 的负载质量须在 0.001 至 20 kg 内。");
                if (part.X.HasValue != part.Y.HasValue || (part.X.HasValue &&
                    !ValidPosition(part.X.Value, part.Y.Value)) || part.Rotation < 0 || part.Rotation > 3)
                    throw new InvalidDataException(part.Designator + " 的原理图位置无效。");
                if (part.LibrarySymbol != null && (part.LibrarySymbol.Length > 240 || part.LibrarySymbol.Any(char.IsControl)))
                    throw new InvalidDataException(part.Designator + " 的库符号标识无效。");
                if (part.ImportedSymbol != null) part.ImportedSymbol.Validate();
                if (!Finite(part.PhaseDegrees) || Math.Abs(part.PhaseDegrees) > 360 ||
                    (part.Kind != Sine && part.PhaseDegrees != 0))
                    throw new InvalidDataException(part.Designator + " 的正弦相位须在 ±360° 内。");
                if (!Finite(part.FrequencyHz) || (part.Kind != Sine && part.FrequencyHz != 0) ||
                    (part.Kind == Sine && part.FrequencyHz != 0 && (part.FrequencyHz < 1e-3 || part.FrequencyHz > 1e9)))
                    throw new InvalidDataException(part.Designator + " 的正弦频率须在 1 mHz 至 1 GHz 内（0 表示默认 50 Hz）。");
            }
            if (!forSimulation) return;
            var first = ElectricalRules.Evaluate(parts, false).FirstOrDefault();
            if (first != null) throw new InvalidDataException(first.Message);
        }
    }

    public static class ProjectStore
    {
        public static Project Load(string file)
        {
            using (var input = File.OpenRead(file))
            {
                if (input.Length > 1024 * 1024) throw new InvalidDataException("工程文件超过 1 MiB。");
                var project = (Project)Json.Read(typeof(Project), input);
                Circuit.Validate(project, false);
                project.Version = 2;
                return project;
            }
        }

        public static void Save(string file, Project project, bool keepPrevious = false)
        {
            Circuit.Validate(project, false);
            Json.Save(file, project, keepPrevious ? RecoveryPath(file) : null);
        }

        public static string RecoveryPath(string file) { return Path.GetFullPath(file) + ".bak"; }

        public static Project Copy(Project project)
        {
            return Json.FromString<Project>(Json.ToString(project));
        }
    }

    public static class Json
    {
        public static object Read(Type type, Stream input) { return new DataContractJsonSerializer(type).ReadObject(input); }
        public static T FromString<T>(string json)
        {
            using (var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))
                return (T)Read(typeof(T), input);
        }
        public static string ToString(object value)
        {
            using (var output = new MemoryStream())
            {
                new DataContractJsonSerializer(value.GetType()).WriteObject(output, value);
                return System.Text.Encoding.UTF8.GetString(output.ToArray());
            }
        }
        public static void Save(string file, object value, string backup = null)
        {
            var target = Path.GetFullPath(file);
            var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                {
                    new DataContractJsonSerializer(value.GetType()).WriteObject(output, value);
                    output.Flush(true);
                }
                if (File.Exists(target)) File.Replace(temp, target, backup);
                else File.Move(temp, target);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    public static class Samples
    {
        public const string Divider = "5 V 电阻分压";
        public const string Rc = "RC 电容充电";
        public const string Rl = "RL 电感电流";
        public const string Lamp = "感光灯自动设计";
        public const string Fan = "温控风扇";
        public const string Fault = "分压器故障诊断";
        public const string Rectifier = "1N4148 半波整流";
        public const string ThreePhase = "低压三相星形负载";
        public static readonly string[] Names = { Divider, Rc, Rl, Lamp, Fan, Fault, Rectifier, ThreePhase };

        public static Project Create(string example)
        {
            var project = Project.Create(example);
            if (example == Divider || example == Fault)
            {
                project.Add(Circuit.Voltage, "vin", "0", 5);
                project.Add(Circuit.Resistor, "vin", "out", 1000);
                project.Add(Circuit.Resistor, "out", "0", 1000);
            }
            else if (example == Rc)
            {
                project.Add(Circuit.Pulse, "vin", "0", 5);
                project.Add(Circuit.Resistor, "vin", "out", 1000);
                project.Add(Circuit.Capacitor, "out", "0", 0.000001);
            }
            else if (example == Rl)
            {
                project.Add(Circuit.Pulse, "vin", "0", 5);
                project.Add(Circuit.Resistor, "vin", "out", 100);
                project.Add(Circuit.Inductor, "out", "0", 0.1);
            }
            else if (example == Rectifier)
            {
                project.Stop = 0.04;
                project.Step = 0.00005;
                project.PreferredAnalysis = "tran";
                project.Add(Circuit.Sine, "vin", "0", 5);
                project.Add(Circuit.SwitchingDiode, "vin", "out", 1);
                project.Add(Circuit.Resistor, "out", "0", 1000);
            }
            else if (example == ThreePhase)
            {
                project.Stop = 0.04;
                project.Step = 0.00005;
                project.PreferredAnalysis = "tran";
                var nets = new[] { "phase_a", "phase_b", "phase_c" };
                var phases = new[] { 0, -120, 120 };
                for (var index = 0; index < nets.Length; index++)
                {
                    project.Add(Circuit.Sine, nets[index], "0", 12).PhaseDegrees = phases[index];
                    project.Add(Circuit.Resistor, nets[index], "0", 100);
                }
            }
            else if (example == Lamp)
            {
                project.Environment.Lux = 5;
                project.Add(Circuit.Voltage, "vin", "0", 5);
                project.Add(Circuit.Resistor, "vin", "led", 47);
                project.Add(Circuit.Led, "led", "return", 1e-20);
                project.Add(Circuit.PhotoSwitch, "return", "0", 100);
            }
            else if (example == Fan)
            {
                project.Environment.TempC = 35;
                project.Add(Circuit.Voltage, "vin", "0", 12);
                project.Add(Circuit.ThermalSwitch, "vin", "fan", 30);
                project.Add(Circuit.Resistor, "fan", "0", 20);
            }
            else throw new ArgumentException("未知示例");
            return project;
        }

        public static Project CreateWired(string example)
        {
            var project = Create(example);
            if (example != Divider && example != Rc && example != Rectifier) return project;
            var source = project.Parts[0];
            var first = project.Parts[1];
            var load = project.Parts[2];
            source.X = 104; first.X = 260; load.X = 412;
            source.Y = load.Y = 110;
            first.Y = 62;
            source.Mirrored = false;
            source.Rotation = 1;
            load.Rotation = 1;

            var ground = SchematicConnections.PlaceGround(project, 260, 173);
            var groundPin = new SchematicTerminal(ground.Id, 0);
            var returnPoint = new SchematicTerminal(SchematicConnections.AddJunction(project, 260, 158).Id, 0);
            source.Negative = Devices.UnconnectedNet();
            first.Positive = Devices.UnconnectedNet();
            load.Positive = Devices.UnconnectedNet();
            load.Negative = Devices.UnconnectedNet();
            SchematicConnections.AddWire(project, new SchematicTerminal(source.Id, 0), new SchematicTerminal(first.Id, 0));
            SchematicConnections.AddWire(project, new SchematicTerminal(first.Id, 1), new SchematicTerminal(load.Id, 0));
            SchematicConnections.AddWire(project, new SchematicTerminal(source.Id, 1), returnPoint);
            SchematicConnections.AddWire(project, new SchematicTerminal(load.Id, 1), returnPoint);
            SchematicConnections.AddWire(project, returnPoint, groundPin);
            return project;
        }
    }
}
