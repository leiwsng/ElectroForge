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
        [DataMember(Name = "rotation", EmitDefaultValue = false)] public int? Rotation { get; set; }
        [DataMember(Name = "route", EmitDefaultValue = false)] public List<RoutePoint> Route { get; set; }
        [DataMember(Name = "id", EmitDefaultValue = false)] public string Id { get; set; }
        [DataMember(Name = "librarySymbol", EmitDefaultValue = false)] public string LibrarySymbol { get; set; }
        [DataMember(Name = "waveform", EmitDefaultValue = false)] public string Waveform { get; set; }
        [DataMember(Name = "amplitude", EmitDefaultValue = false)] public double? Amplitude { get; set; }
        [DataMember(Name = "frequencyHz", EmitDefaultValue = false)] public double? FrequencyHz { get; set; }
        [DataMember(Name = "phaseDegrees", EmitDefaultValue = false)] public double? PhaseDegrees { get; set; }
        [DataMember(Name = "offsetVolts", EmitDefaultValue = false)] public double? OffsetVolts { get; set; }
        [DataMember(Name = "dutyPercent", EmitDefaultValue = false)] public double? DutyPercent { get; set; }
        [DataMember(Name = "meterMode", EmitDefaultValue = false)] public string MeterMode { get; set; }
        [DataMember(Name = "acMode", EmitDefaultValue = false)] public bool? AcMode { get; set; }
        [DataMember(Name = "timebaseMsPerDiv", EmitDefaultValue = false)] public double? TimebaseMsPerDiv { get; set; }
        [DataMember(Name = "timeOffsetSeconds", EmitDefaultValue = false)] public double? TimeOffsetSeconds { get; set; }
        [DataMember(Name = "rangeA", EmitDefaultValue = false)] public double? RangeA { get; set; }
        [DataMember(Name = "rangeB", EmitDefaultValue = false)] public double? RangeB { get; set; }
        [DataMember(Name = "thresholdVolts", EmitDefaultValue = false)] public double? ThresholdVolts { get; set; }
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

        public Project ApplyBatch(IEnumerable<EngineeringEdit> edits)
        {
            if (edits == null) throw new ArgumentNullException("edits");
            var list = edits.ToList();
            if (list.Count == 0) return Read();
            if (list.Count > 128) throw new InvalidDataException("单次批量编辑最多支持 128 条操作。");
            var savedProject = ProjectStore.Copy(current);
            var savedRevision = Revision;
            var savedUnbound = new HashSet<string>(unboundNets, StringComparer.Ordinal);
            var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Func<string, string> resolveAlias = key =>
            {
                if (string.IsNullOrWhiteSpace(key)) return key;
                string mapped;
                return aliases.TryGetValue(key.Trim(), out mapped) ? mapped : key;
            };
            try
            {
                Project latest = null;
                foreach (var rawEdit in list)
                {
                    if (rawEdit == null) throw new InvalidDataException("批量编辑包含空操作。");
                    var edit = Json.FromString<EngineeringEdit>(Json.ToString(rawEdit));
                    edit.Revision = Revision;
                    var isCreator = edit.Operation == "add_part" || edit.Operation == "place_instrument" || edit.Operation == "place_ground";
                    string aliasKey = null;
                    if (isCreator && !string.IsNullOrWhiteSpace(edit.Id))
                    {
                        Guid parsed;
                        if (!Guid.TryParse(edit.Id.Trim(), out parsed))
                        {
                            aliasKey = edit.Id.Trim();
                            edit.Id = Guid.NewGuid().ToString("D");
                            aliases[aliasKey] = edit.Id;
                        }
                    }
                    else if (!isCreator && !string.IsNullOrWhiteSpace(edit.Target))
                    {
                        edit.Target = resolveAlias(edit.Target);
                    }
                    if (edit.From != null && !string.IsNullOrWhiteSpace(edit.From.Id))
                        edit.From = new SchematicTerminal(resolveAlias(edit.From.Id), edit.From.Pin);
                    if (edit.To != null && !string.IsNullOrWhiteSpace(edit.To.Id))
                        edit.To = new SchematicTerminal(resolveAlias(edit.To.Id), edit.To.Pin);
                    latest = Apply(edit);
                }
                return latest ?? Read();
            }
            catch
            {
                current = savedProject;
                Revision = savedRevision;
                unboundNets.Clear();
                unboundNets.UnionWith(savedUnbound);
                LastResult = null;
                throw;
            }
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
                    if (!string.IsNullOrWhiteSpace(edit.Id)) target.Id = edit.Id.Trim();
                    if (edit.Nets != null && edit.Nets.Count > 0)
                    {
                        var pinCount = Circuit.PinCount(edit.Kind);
                        for (var p = 0; p < Math.Min(pinCount, edit.Nets.Count); p++)
                            if (!string.IsNullOrWhiteSpace(edit.Nets[p])) target.SetNet(p, edit.Nets[p]);
                    }
                    if (edit.X != 0 || edit.Y != 0)
                    {
                        if (!Circuit.ValidPosition(edit.X, edit.Y)) throw new InvalidDataException("元件坐标无效。");
                        target.X = edit.X;
                        target.Y = edit.Y;
                    }
                    if (edit.Rotation.HasValue) target.Rotation = ((edit.Rotation.Value % 4) + 4) % 4;
                    if (edit.FrequencyHz.HasValue) target.FrequencyHz = edit.FrequencyHz.Value;
                    if (edit.PhaseDegrees.HasValue) target.PhaseDegrees = edit.PhaseDegrees.Value;
                    if (!string.IsNullOrWhiteSpace(edit.LibrarySymbol)) target.LibrarySymbol = edit.LibrarySymbol.Trim();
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
                    var placedGnd = SchematicConnections.PlaceGround(next, edit.X, edit.Y);
                    if (!string.IsNullOrWhiteSpace(edit.Id)) placedGnd.Id = edit.Id.Trim();
                    else if (!string.IsNullOrWhiteSpace(edit.Target)) placedGnd.Id = edit.Target.Trim();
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
                case "place_instrument":
                    var placedInst = SchematicConnections.PlaceInstrument(next, edit.Kind, edit.X, edit.Y);
                    if (!string.IsNullOrWhiteSpace(edit.Id)) placedInst.Id = edit.Id.Trim();
                    else if (!string.IsNullOrWhiteSpace(edit.Target)) placedInst.Id = edit.Target.Trim();
                    break;
                case "configure_instrument":
                    ConfigureInstrument(next, edit);
                    break;
                case "move_item":
                    MoveAnyItem(next, edit.Target, edit.X, edit.Y);
                    break;
                case "rotate_item":
                    RotateAnyItem(next, edit.Target, edit.Rotation);
                    break;
                case "mirror_item":
                    target = FindPart(next, edit.Target);
                    target.Mirrored = !(target.Mirrored ?? (target.Rotation == 0 && Circuit.Prefix(target.Kind) == "V" && Circuit.Net(target.Negative) == "0"));
                    break;
                case "set_wire_route":
                    next = SchematicConnections.SetRoute(next, edit.Target, edit.Route ?? new List<RoutePoint>());
                    break;
                case "auto_route":
                    next = SchematicLayout.AutoRoute(next);
                    break;
                case "tidy_layout":
                    next = SchematicLayout.TidyLayout(next, true);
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
                case "set_ac_sweep":
                    var spacing = string.IsNullOrWhiteSpace(edit.Kind) ? "dec" : edit.Kind.Trim().ToLowerInvariant();
                    if (spacing != "lin" && spacing != "dec" && spacing != "oct")
                        throw new InvalidDataException("交流扫频间隔仅支持 lin、dec 或 oct。");
                    var pts = (int)Math.Round(edit.Value);
                    if (pts < 2 || pts > 2000) throw new InvalidDataException("交流扫频采样点数须在 2–2000 之间。");
                    if (!Circuit.Finite(edit.X) || !Circuit.Finite(edit.Y) || edit.X <= 0 || edit.Y <= edit.X)
                        throw new InvalidDataException("交流扫频起止频率须满足 0 < startHz < stopHz。");
                    next.AcSweep = new AcSweep
                    {
                        Source = string.IsNullOrWhiteSpace(edit.Target) ? null : edit.Target.Trim(),
                        Spacing = spacing,
                        Points = pts,
                        StartHz = edit.X,
                        StopHz = edit.Y
                    };
                    next.PreferredAnalysis = "ac";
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

        private static void ConfigureInstrument(Project project, EngineeringEdit edit)
        {
            var inst = (project.Oscilloscopes ?? new List<SchematicInstrument>())
                .FirstOrDefault(i => string.Equals(i.Id, edit.Target, StringComparison.OrdinalIgnoreCase));
            if (inst == null) throw new InvalidDataException("找不到目标虚拟仪器：" + edit.Target);
            if (!string.IsNullOrWhiteSpace(edit.Waveform))
            {
                var w = edit.Waveform.Trim().ToLowerInvariant();
                if (w != SchematicInstrument.WaveSine && w != SchematicInstrument.WaveSquare && w != SchematicInstrument.WaveTriangle)
                    throw new InvalidDataException("波形类型仅支持 sine、square、triangle。");
                inst.Waveform = w;
            }
            if (edit.Amplitude.HasValue)
            {
                if (!Circuit.Finite(edit.Amplitude.Value) || edit.Amplitude.Value <= 0 || edit.Amplitude.Value > 10000)
                    throw new InvalidDataException("幅值须在 (0, 10000] V 内。");
                inst.Amplitude = edit.Amplitude.Value;
            }
            if (edit.FrequencyHz.HasValue)
            {
                if (!Circuit.Finite(edit.FrequencyHz.Value) || edit.FrequencyHz.Value <= 0 || edit.FrequencyHz.Value > 1e9)
                    throw new InvalidDataException("频率须在 (0, 1e9] Hz 内。");
                inst.FrequencyHz = edit.FrequencyHz.Value;
            }
            if (edit.OffsetVolts.HasValue)
            {
                if (!Circuit.Finite(edit.OffsetVolts.Value) || Math.Abs(edit.OffsetVolts.Value) > 10000)
                    throw new InvalidDataException("直流偏置须在 ±10000 V 内。");
                inst.OffsetVolts = edit.OffsetVolts.Value;
            }
            if (edit.DutyPercent.HasValue)
            {
                if (!Circuit.Finite(edit.DutyPercent.Value) || edit.DutyPercent.Value < 5 || edit.DutyPercent.Value > 95)
                    throw new InvalidDataException("占空比须在 5%–95% 之间。");
                inst.DutyPercent = edit.DutyPercent.Value;
            }
            if (!string.IsNullOrWhiteSpace(edit.MeterMode))
            {
                var m = edit.MeterMode.Trim().ToLowerInvariant();
                if (m != SchematicInstrument.ModeDcV && m != SchematicInstrument.ModeAcV &&
                    m != SchematicInstrument.ModeDcI && m != SchematicInstrument.ModeAcI && m != SchematicInstrument.ModeOhm)
                    throw new InvalidDataException("万用表档位仅支持 dcv、acv、dci、aci、ohm。");
                inst.MeterMode = m;
            }
            if (edit.AcMode.HasValue) inst.AcMode = edit.AcMode.Value;
            if (edit.TimebaseMsPerDiv.HasValue)
            {
                if (!Circuit.Finite(edit.TimebaseMsPerDiv.Value) || edit.TimebaseMsPerDiv.Value < 0)
                    throw new InvalidDataException("示波器时基须 >= 0（0 表示全程）。");
                inst.TimebaseMsPerDiv = edit.TimebaseMsPerDiv.Value;
            }
            if (edit.TimeOffsetSeconds.HasValue)
            {
                if (!Circuit.Finite(edit.TimeOffsetSeconds.Value) || edit.TimeOffsetSeconds.Value < 0)
                    throw new InvalidDataException("示波器时间起点须 >= 0。");
                inst.TimeOffsetSeconds = edit.TimeOffsetSeconds.Value;
            }
            if (edit.RangeA.HasValue)
            {
                if (!Circuit.Finite(edit.RangeA.Value) || edit.RangeA.Value < 0) throw new InvalidDataException("A 通道量程须 >= 0。");
                inst.RangeA = edit.RangeA.Value;
            }
            if (edit.RangeB.HasValue)
            {
                if (!Circuit.Finite(edit.RangeB.Value) || edit.RangeB.Value < 0) throw new InvalidDataException("B 通道量程须 >= 0。");
                inst.RangeB = edit.RangeB.Value;
            }
            if (edit.ThresholdVolts.HasValue)
            {
                if (!Circuit.Finite(edit.ThresholdVolts.Value) || edit.ThresholdVolts.Value <= 0 || edit.ThresholdVolts.Value > 1000)
                    throw new InvalidDataException("逻辑阈值须在 (0, 1000] V 内。");
                inst.ThresholdVolts = edit.ThresholdVolts.Value;
            }
        }

        private static void MoveAnyItem(Project project, string key, double x, double y)
        {
            if (!Circuit.ValidPosition(x, y)) throw new InvalidDataException("坐标无效。");
            var part = project.Parts.FirstOrDefault(p => string.Equals(p.Designator, key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase));
            if (part != null) { part.X = x; part.Y = y; return; }
            var inst = (project.Oscilloscopes ?? new List<SchematicInstrument>())
                .FirstOrDefault(i => string.Equals(i.Id, key, StringComparison.OrdinalIgnoreCase));
            if (inst != null) { inst.X = x; inst.Y = y; return; }
            var dev = (project.Devices ?? new List<DeviceInstance>())
                .FirstOrDefault(d => string.Equals(d.Id, key, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(d.Name, key, StringComparison.OrdinalIgnoreCase));
            if (dev != null) { dev.X = x; dev.Y = y; return; }
            var gnd = (project.Grounds ?? new List<GroundSymbol>())
                .FirstOrDefault(g => string.Equals(g.Id, key, StringComparison.OrdinalIgnoreCase));
            if (gnd != null) { gnd.X = x; gnd.Y = y; return; }
            var junc = (project.Junctions ?? new List<WireJunction>())
                .FirstOrDefault(j => string.Equals(j.Id, key, StringComparison.OrdinalIgnoreCase));
            if (junc != null) { junc.X = x; junc.Y = y; return; }
            throw new InvalidDataException("找不到目标原理图对象：" + key);
        }

        private static void RotateAnyItem(Project project, string key, int? rotation)
        {
            var part = project.Parts.FirstOrDefault(p => string.Equals(p.Designator, key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase));
            if (part != null)
            {
                part.Rotation = rotation.HasValue ? ((rotation.Value % 4) + 4) % 4 : (part.Rotation + 1) % 4;
                return;
            }
            var inst = (project.Oscilloscopes ?? new List<SchematicInstrument>())
                .FirstOrDefault(i => string.Equals(i.Id, key, StringComparison.OrdinalIgnoreCase));
            if (inst != null)
            {
                inst.Rotation = rotation.HasValue ? ((rotation.Value % 4) + 4) % 4 : (inst.Rotation + 1) % 4;
                return;
            }
            throw new InvalidDataException("找不到可旋转的原理图对象：" + key);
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
