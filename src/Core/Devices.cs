using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class Conditions
    {
        [DataMember(Name = "lux", IsRequired = true)] public double Lux { get; set; }
        [DataMember(Name = "tempC", IsRequired = true)] public double TempC { get; set; }
        public static Conditions Default() { return new Conditions { Lux = 300, TempC = 27 }; }
        public Conditions Copy() { return new Conditions { Lux = Lux, TempC = TempC }; }
        public void Validate()
        {
            if (!Circuit.Finite(Lux) || Lux < 0 || Lux > 1e7 || !Circuit.Finite(TempC) || TempC < -100 || TempC > 250)
                throw new InvalidDataException("环境输入超出模型范围。光照 0–10,000,000 lx，温度 −100–250 °C。");
        }
    }

    [DataContract]
    public sealed class AssetReference
    {
        [DataMember(Name = "kind")] public string Kind { get; set; }
        [DataMember(Name = "uri")] public string Uri { get; set; }
        internal static void ValidateAll(List<AssetReference> assets)
        {
            if (assets == null) return;
            if (assets.Count > 32 || assets.Any(item => item == null || !new[] { "photo", "model3d", "firmware", "measurement" }.Contains(item.Kind) ||
                string.IsNullOrWhiteSpace(item.Uri) || item.Uri.Length > 1024 || item.Uri.Any(char.IsControl)))
                throw new InvalidDataException("工程资料引用无效。");
        }
    }

    [DataContract]
    public sealed class DeviceDefinition
    {
        [DataMember(Name = "version")] public int Version { get; set; }
        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "ports")] public List<string> Ports { get; set; }
        [DataMember(Name = "parts")] public List<Part> Parts { get; set; }
        [DataMember(Name = "references", EmitDefaultValue = false)] public List<AssetReference> References { get; set; }
        [DataMember(Name = "environment", EmitDefaultValue = false)] public Conditions Environment { get; set; }
    }

    [DataContract]
    public sealed class DeviceParameter
    {
        [DataMember(Name = "partId")] public string PartId { get; set; }
        [DataMember(Name = "valueSI")] public double Value { get; set; }
    }

    [DataContract]
    public sealed class DeviceInstance
    {
        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "definition")] public DeviceDefinition Definition { get; set; }
        [DataMember(Name = "nets")] public List<string> Nets { get; set; }
        [DataMember(Name = "overrides", EmitDefaultValue = false)] public List<DeviceParameter> Overrides { get; set; }
        [DataMember(Name = "x", EmitDefaultValue = false)] public double? X { get; set; }
        [DataMember(Name = "y", EmitDefaultValue = false)] public double? Y { get; set; }
    }

    public static class Devices
    {
        internal const string FanSupplyId = "c01f0337-9731-470f-b13b-c2b23a49eb2d";
        internal const string FanSwitchId = "343e012a-48d5-4818-b3b3-374048b5fde3";
        internal const string FanLoadId = "862b0536-cf18-42f0-9ff9-ea819ed9be6d";
        internal const string MotorSupplyId = "beee1971-e314-44b7-8a16-13f299bc2aca";
        internal const string MotorFanId = "ba34e400-5e78-43ec-ba29-6165c74aa0f6";
        internal const string ConveyorId = "1e25e0b4-de55-46b5-81f9-8d902c4b7b6a";
        internal const string HoistId = "3b4222b9-065b-4d22-bc90-bea0a1ea922c";
        internal const string FanModelNote = "风扇使用等效电阻负载，本次验证供电状态。转速、扭矩和机械运动需由独立模型提供。";

        internal static IEnumerable<DeviceDefinition> BuiltInModules()
        {
            var fan = Samples.Create(Samples.Fan);
            yield return FanModule(fan.Parts[0], FanSupplyId, "直流电源 12 V", "out", "gnd", "gnd", "out");
            yield return FanModule(fan.Parts[1], FanSwitchId, "温控开关 30 °C", "in", "out", "in", "out");
            yield return FanModule(fan.Parts[2], FanLoadId, "风扇等效负载 20 Ω", "pwr", "gnd", "pwr", "gnd");
            yield return FanModule(new Part { Kind = Circuit.Pulse, Designator = "V1", Value = 12 }, MotorSupplyId,
                "阶跃电源 12 V", "out", "gnd", "gnd", "out");
            yield return FanModule(new Part { Kind = Circuit.DcMotor, Designator = "X1", Value = MotorModel.DefaultDamping },
                MotorFanId, "直流电机与风扇负载", "pwr", "gnd", "pwr", "gnd");
            yield return FanModule(new Part { Kind = Circuit.Conveyor, Designator = "X1", Value = Circuit.DefaultValue(Circuit.Conveyor) },
                ConveyorId, "减速输送带", "pwr", "gnd", "pwr", "gnd");
            yield return FanModule(new Part { Kind = Circuit.Hoist, Designator = "X1", Value = Circuit.DefaultValue(Circuit.Hoist) },
                HoistId, "卷扬升降机", "pwr", "gnd", "pwr", "gnd");
        }

        private static DeviceDefinition FanModule(Part part, string id, string name, string positive, string negative,
            params string[] ports)
        {
            part = part.Copy();
            part.Id = id;
            part.Positive = positive;
            part.Negative = negative;
            return new DeviceDefinition { Version = 1, Id = id, Name = name, Ports = ports.ToList(),
                Parts = new List<Part> { part } };
        }

        internal static string UnconnectedNet() { return "n_" + Guid.NewGuid().ToString("N").Substring(0, 24); }

        public static DeviceDefinition Pack(Project project, IEnumerable<string> ports)
        {
            Circuit.Validate(project, false);
            var definition = new DeviceDefinition { Version = 1, Id = project.Id, Name = project.Name,
                Ports = ports.Select(Circuit.Net).ToList(), Parts = Expand(project),
                References = project.References == null ? null : project.References.Select(asset =>
                    new AssetReference { Kind = asset.Kind, Uri = asset.Uri }).ToList(),
                Environment = project.Environment == null ? null : project.Environment.Copy() };
            Validate(definition);
            return definition;
        }

        public static DeviceDefinition Load(string file)
        {
            using (var input = File.OpenRead(file))
            {
                if (input.Length > 1024 * 1024) throw new InvalidDataException("设备文件超过 1 MiB。");
                var definition = (DeviceDefinition)Json.Read(typeof(DeviceDefinition), input);
                Validate(definition);
                return definition;
            }
        }

        public static void Save(string file, DeviceDefinition definition)
        {
            Validate(definition);
            Json.Save(file, definition);
        }

        public static void Validate(DeviceDefinition device)
        {
            Guid id;
            if (device == null || device.Version != 1 || !Guid.TryParse(device.Id, out id) ||
                string.IsNullOrWhiteSpace(device.Name) || device.Name.Length > 100 ||
                device.Parts == null || device.Parts.Count == 0 || device.Parts.Count > 100 ||
                device.Ports == null || device.Ports.Count == 0 || device.Ports.Count > 32)
                throw new InvalidDataException("设备封装无效。");
            Circuit.ValidateParts(device.Parts, false);
            var nets = new HashSet<string>(device.Parts.SelectMany(p => new[] { Circuit.Net(p.Positive), Circuit.Net(p.Negative) }));
            if (device.Ports.Select(Circuit.Net).Distinct().Count() != device.Ports.Count ||
                device.Ports.Any(port => !nets.Contains(Circuit.Net(port))))
                throw new InvalidDataException("设备端口须唯一，且对应封装内已有的网络。");
            AssetReference.ValidateAll(device.References);
            if (device.Environment != null) device.Environment.Validate();
        }

        public static DeviceInstance Instantiate(Project project, DeviceDefinition definition, IEnumerable<string> nets)
        {
            Validate(definition);
            var next = 1;
            if (project.Devices == null) project.Devices = new List<DeviceInstance>();
            while (project.Devices.Any(item => string.Equals(item.Name, "U" + next, StringComparison.OrdinalIgnoreCase))) next++;
            var instance = new DeviceInstance { Id = Guid.NewGuid().ToString("D"), Name = "U" + next,
                Definition = Json.FromString<DeviceDefinition>(Json.ToString(definition)),
                Nets = nets == null ? definition.Ports.Select(port => UnconnectedNet()).ToList() : nets.Select(Circuit.Net).ToList() };
            project.Devices.Add(instance);
            try { Circuit.Validate(project, false); }
            catch { project.Devices.Remove(instance); throw; }
            return instance;
        }

        public static List<Part> Expand(Project project)
        {
            var result = (project.Parts ?? new List<Part>()).Select(p => p == null ? null : p.Copy()).ToList();
            Circuit.ValidateParts(result, false);
            var devices = project.Devices ?? new List<DeviceInstance>();
            if (devices.Count > 32) throw new InvalidDataException("工程最多支持 32 个设备实例。");
            var references = new HashSet<string>(result.Select(p => p.Designator), StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<Guid>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var device in devices)
            {
                Guid id;
                if (device == null || !Guid.TryParse(device.Id, out id) || !ids.Add(id) ||
                    device.Name == null || device.Name.Length > 12 || device.Name == "0" || !Circuit.IsNet(device.Name) || !names.Add(device.Name))
                    throw new InvalidDataException("设备实例 ID 或名称无效或重复。");
                Validate(device.Definition);
                if (device.Nets == null || device.Nets.Count != device.Definition.Ports.Count || device.Nets.Any(net => !Circuit.IsNet(net)))
                    throw new InvalidDataException(device.Name + " 的外部端口绑定无效。");
                if (device.X.HasValue != device.Y.HasValue || (device.X.HasValue &&
                    !Circuit.ValidPosition(device.X.Value, device.Y.Value)))
                    throw new InvalidDataException(device.Name + " 的位置无效。");
            }
            if ((project.Wires == null || project.Wires.Count == 0) && (project.Grounds == null || project.Grounds.Count == 0) &&
                (project.Junctions == null || project.Junctions.Count == 0))
            {
                if (devices.Count == 0) return result;
            }
            var resolved = SchematicConnections.Resolve(project);
            foreach (var part in result)
            {
                part.Positive = resolved[new SchematicTerminal(part.Id, 0)];
                part.Negative = resolved[new SchematicTerminal(part.Id, 1)];
            }
            var nets = new HashSet<string>(resolved.Values);
            foreach (var device in devices)
            {
                if (result.Count + device.Definition.Parts.Count > 100)
                    throw new InvalidDataException("展开后的工程支持最多 100 个元件。");
                var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in device.Overrides ?? new List<DeviceParameter>())
                {
                    if (item == null || string.IsNullOrEmpty(item.PartId) || values.ContainsKey(item.PartId) ||
                        !device.Definition.Parts.Any(part => string.Equals(part.Id, item.PartId, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException(device.Name + " 的参数覆盖无效。");
                    values.Add(item.PartId, item.Value);
                }
                var bindings = new Dictionary<string, string>();
                for (var index = 0; index < device.Nets.Count; index++)
                    bindings.Add(Circuit.Net(device.Definition.Ports[index]), resolved[new SchematicTerminal(device.Id, index)]);

                var number = 0;
                Func<string, string> map = original =>
                {
                    original = Circuit.Net(original);
                    string mapped;
                    if (!bindings.TryGetValue(original, out mapped))
                    {
                        mapped = Unique("ef_" + device.Name.ToLowerInvariant() + "_" + (++number), nets);
                        bindings.Add(original, mapped);
                    }
                    return mapped;
                };
                using (var sha = SHA256.Create())
                {
                    for (var index = 0; index < device.Definition.Parts.Count; index++)
                    {
                        var part = device.Definition.Parts[index].Copy();
                        double overrideValue;
                        if (values.TryGetValue(part.Id, out overrideValue)) part.Value = overrideValue;
                        part.Id = ExpandedId(sha, device.Id, part.Id);
                        part.Designator = Unique(Circuit.Prefix(part.Kind) + "_" + device.Name + "_" + (index + 1), references);
                        part.Positive = map(part.Positive);
                        part.Negative = map(part.Negative);
                        part.X = part.Y = null;
                        result.Add(part);
                    }
                }
            }
            return result;
        }

        private static string ExpandedId(SHA256 sha, string deviceId, string partId)
        {
            var digest = sha.ComputeHash(Encoding.UTF8.GetBytes(deviceId + "/" + partId));
            return new Guid(digest.Take(16).ToArray()).ToString("D");
        }

        public static void SetExpandedValue(Project project, string expandedId, double value)
        {
            var direct = project.Parts.Find(part => part.Id == expandedId);
            if (direct != null) { direct.Value = value; return; }
            using (var sha = SHA256.Create())
                foreach (var device in project.Devices ?? new List<DeviceInstance>())
                    foreach (var part in device.Definition.Parts)
                    {
                        if (ExpandedId(sha, device.Id, part.Id) != expandedId) continue;
                        if (device.Overrides == null) device.Overrides = new List<DeviceParameter>();
                        device.Overrides.RemoveAll(item => string.Equals(item.PartId, part.Id, StringComparison.OrdinalIgnoreCase));
                        device.Overrides.Add(new DeviceParameter { PartId = part.Id, Value = value });
                        return;
                    }
            throw new InvalidDataException("找不到元件或模块参数。");
        }

        private static string Unique(string proposed, HashSet<string> existing)
        {
            var name = proposed;
            for (var i = 2; !existing.Add(name); i++) name = proposed + "_" + i;
            return name;
        }

        public static Project Join(Project source, string first, string second)
        {
            first = Circuit.Net(first);
            second = Circuit.Net(second);
            if (!Circuit.IsNet(first) || !Circuit.IsNet(second)) throw new ArgumentException("端子网络名无效。");
            if (first == "0") { first = second; second = "0"; }
            var edit = ProjectStore.Copy(source);
            if (first == second) return edit;
            foreach (var part in edit.Parts)
            {
                if (Circuit.Net(part.Positive) == first) part.Positive = second;
                if (Circuit.Net(part.Negative) == first) part.Negative = second;
            }
            foreach (var device in edit.Devices ?? new List<DeviceInstance>())
                for (var index = 0; index < device.Nets.Count; index++)
                    if (Circuit.Net(device.Nets[index]) == first) device.Nets[index] = second;
            Circuit.Validate(edit, false);
            return edit;
        }

        public static Project Disconnect(Project source, string id, int terminal)
        {
            return SchematicConnections.Disconnect(source, new SchematicTerminal(id, terminal));
        }
    }
}
