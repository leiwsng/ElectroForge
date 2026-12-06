using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class EngineeringEdit
    {
        [DataMember(Name = "expectedRevision")] public int Revision { get; set; }
        [DataMember(Name = "operation")] public string Operation { get; set; }
        [DataMember(Name = "target")] public string Target { get; set; }
        [DataMember(Name = "kind")] public string Kind { get; set; }
        [DataMember(Name = "positive")] public string Positive { get; set; }
        [DataMember(Name = "negative")] public string Negative { get; set; }
        [DataMember(Name = "value")] public double Value { get; set; }
        [DataMember(Name = "x")] public double X { get; set; }
        [DataMember(Name = "y")] public double Y { get; set; }
        [DataMember(Name = "port")] public string Port { get; set; }
        [DataMember(Name = "net")] public string Net { get; set; }
        [DataMember(Name = "nets")] public List<string> Nets { get; set; }
        [DataMember(Name = "from")] public SchematicTerminal From { get; set; }
        [DataMember(Name = "to")] public SchematicTerminal To { get; set; }
    }

    public sealed class EngineeringSession
    {
        private Project current;
        private readonly ISolver solver;
        private readonly Dictionary<Guid, DeviceDefinition> modules = new Dictionary<Guid, DeviceDefinition>();
        private readonly HashSet<string> unboundNets = new HashSet<string>();
        public int Revision { get; private set; }
        public Simulation LastResult { get; private set; }

        public EngineeringSession(Project project, ISolver solver) : this(project, solver, null) { }

        public EngineeringSession(Project project, ISolver solver, IEnumerable<DeviceDefinition> loadedModules)
        {
            Circuit.Validate(project, false);
            current = ProjectStore.Copy(project);
            if (solver == null) throw new ArgumentNullException("solver");
            this.solver = solver;
            var registered = Devices.BuiltInModules().Concat(loadedModules ?? Enumerable.Empty<DeviceDefinition>())
                .Concat((project.Devices ?? new List<DeviceInstance>()).Select(device => device.Definition));
            foreach (var definition in registered)
            {
                Devices.Validate(definition);
                var id = Guid.Parse(definition.Id);
                if (!modules.ContainsKey(id)) modules.Add(id, Json.FromString<DeviceDefinition>(Json.ToString(definition)));
            }
        }

        public Project Read() { return ProjectStore.Copy(current); }
        public List<DeviceDefinition> AvailableModules()
        {
            return modules.Values.Select(definition => Json.FromString<DeviceDefinition>(Json.ToString(definition))).ToList();
        }

        public Project Apply(EngineeringEdit edit)
        {
            if (edit == null || edit.Revision != Revision) throw new InvalidOperationException("工程版本已改变。");
            var next = Read();
            List<string> newUnboundNets = null;
            Part target;
            switch (edit.Operation)
            {
                case "add_part":
                    target = next.Add(edit.Kind, edit.Positive ?? Devices.UnconnectedNet(),
                        edit.Negative ?? Devices.UnconnectedNet(), edit.Value);
                    if (!string.IsNullOrWhiteSpace(edit.Target)) target.Designator = edit.Target;
                    break;
                case "connect":
                    target = FindPart(next, edit.Target);
                    next = SchematicConnections.Disconnect(next, new SchematicTerminal(target.Id, 0));
                    next = SchematicConnections.Disconnect(next, new SchematicTerminal(target.Id, 1));
                    target = FindPart(next, edit.Target);
                    target.Positive = edit.Positive;
                    target.Negative = edit.Negative;
                    break;
                case "set_parameter":
                    var adjustable = Devices.Expand(next).FirstOrDefault(part =>
                        string.Equals(part.Id, edit.Target, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(part.Designator, edit.Target, StringComparison.OrdinalIgnoreCase));
                    if (adjustable == null) throw new InvalidDataException("找不到目标元件：" + edit.Target);
                    Devices.SetExpandedValue(next, adjustable.Id, edit.Value);
                    break;
                case "remove_part":
                    next = SchematicConnections.RemoveItem(next, FindPart(next, edit.Target).Id);
                    break;
                case "place_ground":
                    SchematicConnections.PlaceGround(next, edit.X, edit.Y);
                    break;
                case "connect_wire":
                    next = SchematicConnections.Connect(next, edit.From, edit.To);
                    break;
                case "remove_wire":
                    next = SchematicConnections.RemoveWire(next, edit.Target);
                    break;
                case "branch_wire":
                    next = SchematicConnections.Branch(next, edit.Target, edit.X, edit.Y, edit.From);
                    break;
                case "disconnect_terminal":
                    next = SchematicConnections.Disconnect(next, edit.From);
                    break;
                case "remove_item":
                    next = SchematicConnections.RemoveItem(next, edit.Target);
                    break;
                case "clear_circuit":
                    next.Parts.Clear();
                    if (next.Devices != null) next.Devices.Clear();
                    next.Grounds = null;
                    next.Junctions = null;
                    next.Wires = null;
                    next.Sweep = null;
                    next.AcSweep = null;
                    break;
                case "place_module":
                    Guid definitionId;
                    DeviceDefinition definition;
                    if (!Guid.TryParse(edit.Kind, out definitionId) || !modules.TryGetValue(definitionId, out definition))
                        throw new InvalidDataException("模块定义未注册或加载。请从可用模块列表选择定义 ID。");
                    if (edit.Nets != null && edit.Nets.Any(net => !Circuit.IsNet(net)))
                        throw new InvalidDataException("请填写有效的端口网络名，0 表示地。");
                    if (edit.Nets == null) newUnboundNets = definition.Ports.Select(port => Devices.UnconnectedNet()).ToList();
                    var device = Devices.Instantiate(next, definition, edit.Nets ?? newUnboundNets);
                    device.X = edit.X;
                    device.Y = edit.Y;
                    break;
                case "bind_port":
                    var instance = (next.Devices ?? new List<DeviceInstance>()).Find(item =>
                        string.Equals(item.Id, edit.Target, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(item.Name, edit.Target, StringComparison.OrdinalIgnoreCase));
                    if (instance == null) throw new InvalidDataException("找不到模块实例：" + edit.Target);
                    var portIndex = instance.Definition.Ports.FindIndex(port =>
                        string.Equals(port, edit.Port, StringComparison.OrdinalIgnoreCase));
                    if (portIndex < 0) throw new InvalidDataException(instance.Name + " 没有端口 " + edit.Port + "。");
                    if (!Circuit.IsNet(edit.Net)) throw new InvalidDataException("请填写有效的端口网络名，0 表示地。");
                    if (next.Wires != null)
                    {
                        var terminal = new SchematicTerminal(instance.Id, portIndex);
                        next.Wires.RemoveAll(wire => wire.From.Equals(terminal) || wire.To.Equals(terminal));
                    }
                    instance.Nets[portIndex] = Circuit.Net(edit.Net);
                    break;
                case "move_part":
                    target = FindPart(next, edit.Target);
                    target.X = edit.X;
                    target.Y = edit.Y;
                    break;
                case "set_environment":
                    next.Environment = new Conditions { Lux = edit.X, TempC = edit.Y };
                    break;
                case "set_dc_sweep":
                    next.Sweep = new DcSweep { Source = edit.Target, Start = edit.X, Stop = edit.Y, Step = edit.Value };
                    next.PreferredAnalysis = "dc";
                    break;
                case "set_transient":
                    next.Stop = edit.X;
                    next.Step = edit.Y;
                    next.PreferredAnalysis = "tran";
                    break;
                case "inject_fault":
                    next = Measurements.Inject(next, edit.Target, edit.Kind);
                    break;
                default: throw new ArgumentException("未知工程操作。");
            }
            Circuit.Validate(next, false);
            if (edit.Operation == "clear_circuit") unboundNets.Clear();
            if (newUnboundNets != null) unboundNets.UnionWith(newUnboundNets);
            current = next;
            Revision++;
            LastResult = null;
            return Read();
        }

        private static Part FindPart(Project project, string key)
        {
            var part = project.Parts.FirstOrDefault(p => string.Equals(p.Designator, key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase));
            if (part == null) throw new InvalidDataException("找不到目标元件：" + key);
            return part;
        }

        public Simulation Simulate(string analysis, Conditions conditions = null)
        {
            LastResult = null;
            Validate();
            var snapshot = Read();
            if (conditions != null) snapshot.Environment = conditions.Copy();
            (snapshot.Environment ?? Conditions.Default()).Validate();
            LastResult = solver.Run(snapshot, analysis);
            return LastResult;
        }

        public void Validate()
        {
            var wired = new HashSet<SchematicTerminal>((current.Wires ?? new List<SchematicWire>())
                .SelectMany(wire => new[] { wire.From, wire.To }));
            foreach (var device in current.Devices ?? new List<DeviceInstance>())
                for (var index = 0; index < device.Nets.Count; index++)
                    if (unboundNets.Contains(device.Nets[index]) && !wired.Contains(new SchematicTerminal(device.Id, index)))
                        throw new InvalidDataException(device.Name + " 的端口 " + device.Definition.Ports[index] + " 尚未绑定。");
            Circuit.Validate(current, true);
        }
        public void Export(string path) { ProjectStore.Save(path, current); }
    }
}
