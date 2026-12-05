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
                Definition = Json.FromString<DeviceDefinition>(Json.ToString(definition)), Nets = nets.Select(Circuit.Net).ToList() };
            project.Devices.Add(instance);
            try { Circuit.Validate(project, false); }
            catch { project.Devices.Remove(instance); throw; }
            return instance;
        }

        public static List<Part> Expand(Project project)
        {
            var result = (project.Parts ?? new List<Part>()).Select(p => p == null ? null : p.Copy()).ToList();
            Circuit.ValidateParts(result, false);
            if (project.Devices == null || project.Devices.Count == 0) return result;
            if (project.Devices.Count > 32) throw new InvalidDataException("工程最多支持 32 个设备实例。");
            var nets = new HashSet<string>(result.SelectMany(p => new[] { Circuit.Net(p.Positive), Circuit.Net(p.Negative) }));
            var references = new HashSet<string>(result.Select(p => p.Designator), StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<Guid>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var device in project.Devices)
            {
                Guid id;
                if (device == null || !Guid.TryParse(device.Id, out id) || !ids.Add(id) ||
                    device.Name == null || device.Name.Length > 12 || device.Name == "0" || !Circuit.IsNet(device.Name) || !names.Add(device.Name))
                    throw new InvalidDataException("设备实例 ID 或名称无效或重复。");
                Validate(device.Definition);
                if (device.Nets == null || device.Nets.Count != device.Definition.Ports.Count || device.Nets.Any(net => !Circuit.IsNet(net)))
                    throw new InvalidDataException(device.Name + " 的外部端口绑定无效。");
                if (device.X.HasValue != device.Y.HasValue || (device.X.HasValue &&
                    (!Circuit.Finite(device.X.Value) || !Circuit.Finite(device.Y.Value) || device.X < 0 || device.Y < 0 || device.X > 12000 || device.Y > 12000)))
                    throw new InvalidDataException(device.Name + " 的位置无效。");
                nets.UnionWith(device.Nets.Select(Circuit.Net));
            }
            foreach (var device in project.Devices)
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
                    bindings.Add(Circuit.Net(device.Definition.Ports[index]), Circuit.Net(device.Nets[index]));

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
                        var digest = sha.ComputeHash(Encoding.UTF8.GetBytes(device.Id + "/" + part.Id));
                        part.Id = new Guid(digest.Take(16).ToArray()).ToString("D");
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
            var edit = ProjectStore.Copy(source);
            var isolated = "n_" + Guid.NewGuid().ToString("N").Substring(0, 24);
            var part = edit.Parts.Find(item => item.Id == id);
            if (part != null)
            {
                if (terminal == 0) part.Positive = isolated;
                else if (terminal == 1) part.Negative = isolated;
                else throw new ArgumentOutOfRangeException("terminal");
            }
            else
            {
                var device = (edit.Devices ?? new List<DeviceInstance>()).Find(item => item.Id == id);
                if (device == null) throw new ArgumentException("找不到端子所属的元件或设备。");
                device.Nets[terminal] = isolated;
            }
            Circuit.Validate(edit, false);
            return edit;
        }
    }
}
