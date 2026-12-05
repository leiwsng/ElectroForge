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

        public static Project Create(string name)
        {
            return new Project { Version = 2, Id = Guid.NewGuid().ToString("D"), Name = name,
                Parts = new List<Part>(), Stop = 0.005, Step = 0.00001, Environment = Conditions.Default(),
                Devices = new List<DeviceInstance>(), References = new List<AssetReference>() };
        }

        public Part Add(string kind, string positive, string negative, double value)
        {
            var prefix = Circuit.Prefix(kind);
            var next = 1;
            while (Parts.Any(p => string.Equals(p.Designator, prefix + next, StringComparison.OrdinalIgnoreCase))) next++;
            var part = new Part { Id = Guid.NewGuid().ToString("D"), Kind = kind, Designator = prefix + next,
                Positive = positive, Negative = negative, Value = value };
            Parts.Add(part);
            return part;
        }
    }

    public static class Circuit
    {
        public const string Voltage = "voltage";
        public const string Pulse = "pulse";
        public const string Resistor = "resistor";
        public const string Capacitor = "capacitor";
        public const string Inductor = "inductor";
        public const string Led = "led";
        public const string PhotoSwitch = "photo_switch";
        public const string ThermalSwitch = "thermal_switch";
        public static readonly string[] Kinds = { Voltage, Pulse, Resistor, Capacitor, Inductor, Led, PhotoSwitch, ThermalSwitch };
        private static readonly Regex NetPattern = new Regex(@"^(?:0|[A-Za-z][A-Za-z0-9_]{0,30})\z");
        private static readonly Regex ReferencePattern = new Regex(@"^[A-Za-z][A-Za-z0-9_]{0,30}\z");

        public static string Label(string kind)
        {
            switch (kind)
            {
                case Voltage: return "直流电压源";
                case Pulse: return "阶跃电压源";
                case Resistor: return "电阻";
                case Capacitor: return "电容";
                case Inductor: return "电感";
                case Led: return "发光二极管";
                case PhotoSwitch: return "光控开关";
                case ThermalSwitch: return "温控开关";
                default: throw new ArgumentException("未知元件类型");
            }
        }

        public static string Prefix(string kind)
        {
            switch (kind)
            {
                case Voltage:
                case Pulse: return "V";
                case Resistor: return "R";
                case Capacitor: return "C";
                case Inductor: return "L";
                case Led: return "D";
                case PhotoSwitch:
                case ThermalSwitch: return "R";
                default: throw new ArgumentException("未知元件类型");
            }
        }

        public static string Unit(string kind)
        {
            switch (kind)
            {
                case Voltage:
                case Pulse: return "V";
                case Resistor: return "Ω";
                case Capacitor: return "F";
                case Inductor: return "H";
                case Led: return "A (Is)";
                case PhotoSwitch: return "lx";
                case ThermalSwitch: return "°C";
                default: throw new ArgumentException("未知元件类型");
            }
        }

        public static bool Finite(double n) { return !double.IsNaN(n) && !double.IsInfinity(n); }
        public static string Number(double n) { return n.ToString("G17", CultureInfo.InvariantCulture); }
        public static string Net(string name) { return (name ?? "").Trim().ToLowerInvariant(); }
        public static bool IsNet(string name) { return NetPattern.IsMatch(Net(name)); }
        public static double DefaultValue(string kind)
        {
            switch (kind)
            {
                case Resistor: return 1000;
                case Capacitor: return 1e-6;
                case Inductor: return 0.1;
                case Led: return 1e-20;
                case PhotoSwitch: return 100;
                case ThermalSwitch: return 30;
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

            if (!Finite(project.Step) || !Finite(project.Stop) || project.Step < 1e-9 ||
                project.Stop <= project.Step || project.Stop / project.Step > 20000 || project.Stop > 1000)
                throw new InvalidDataException("瞬态参数需满足 1 ns ≤ 步长 < 时长 ≤ 1000 秒，采样间隔最多 20,000 个。");

            (project.Environment ?? Conditions.Default()).Validate();
            if (project.Sweep != null) project.Sweep.Validate();
            if (project.PreferredAnalysis != null && project.PreferredAnalysis != "op" &&
                project.PreferredAnalysis != "tran" && project.PreferredAnalysis != "dc")
                throw new InvalidDataException("工程包含未知分析方式。");
            AssetReference.ValidateAll(project.References);
            var parts = Devices.Expand(project);
            if (parts.Count > 100) throw new InvalidDataException("展开后的工程支持最多 100 个元件。");
            ValidateParts(parts, forSimulation);
        }

        internal static void ValidateParts(IEnumerable<Part> parts, bool forSimulation)
        {
            var ids = new HashSet<Guid>();
            var refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var neighbors = new Dictionary<string, HashSet<string>>();
            foreach (var part in parts)
            {
                Guid id;
                if (part == null || !Guid.TryParse(part.Id, out id) || !ids.Add(id) || !Kinds.Contains(part.Kind))
                    throw new InvalidDataException("元件 ID 重复或类型不受支持。");
                if (!ReferencePattern.IsMatch(part.Designator ?? "") || !refs.Add(part.Designator) ||
                    !part.Designator.StartsWith(Prefix(part.Kind), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("位号须唯一，并以元件类型前缀 " + Prefix(part.Kind) + " 开头。");

                var a = Net(part.Positive);
                var b = Net(part.Negative);
                if (!NetPattern.IsMatch(a) || !NetPattern.IsMatch(b) || a == b)
                    throw new InvalidDataException(part.Designator + " 的两端需要接到不同网络。网络名使用英文字母、数字或下划线，0 表示地。");
                if (!Finite(part.Value) || (part.Kind == ThermalSwitch && (part.Value < -100 || part.Value > 250)) ||
                    (Prefix(part.Kind) != "V" && part.Kind != ThermalSwitch && part.Value <= 0))
                    throw new InvalidDataException(part.Designator + " 的数值无效。无源元件数值须大于零。");
                if (part.X.HasValue != part.Y.HasValue || (part.X.HasValue &&
                    (!Finite(part.X.Value) || !Finite(part.Y.Value) || part.X < 0 || part.Y < 0 || part.X > 12000 || part.Y > 12000)))
                    throw new InvalidDataException(part.Designator + " 的原理图位置无效。");
                if (!neighbors.ContainsKey(a)) neighbors[a] = new HashSet<string>();
                if (!neighbors.ContainsKey(b)) neighbors[b] = new HashSet<string>();
                neighbors[a].Add(b);
                neighbors[b].Add(a);
            }

            if (!forSimulation) return;
            if (!parts.Any(p => Prefix(p.Kind) == "V") || !neighbors.ContainsKey("0"))
                throw new InvalidDataException("仿真需要至少一个电压源和参考地（网络 0）。");
            var visited = new HashSet<string> { "0" };
            var pending = new Queue<string>();
            pending.Enqueue("0");
            while (pending.Count > 0)
                foreach (var adjacent in neighbors[pending.Dequeue()])
                    if (visited.Add(adjacent)) pending.Enqueue(adjacent);
            if (visited.Count != neighbors.Count)
                throw new InvalidDataException("以下网络所在的电路与地断开：" + string.Join("、", neighbors.Keys.Except(visited).OrderBy(net => net)));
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
        public static readonly string[] Names = { Divider, Rc, Rl, Lamp, Fan, Fault };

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
    }
}
