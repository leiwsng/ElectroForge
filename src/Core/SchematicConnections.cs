using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class SchematicTerminal : IEquatable<SchematicTerminal>
    {
        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "pin")] public int Pin { get; set; }

        public SchematicTerminal() { }
        public SchematicTerminal(string id, int pin) { Id = id; Pin = pin; }
        public bool Equals(SchematicTerminal other)
        {
            return other != null && Pin == other.Pin && StringComparer.OrdinalIgnoreCase.Equals(Id, other.Id);
        }
        public override bool Equals(object other) { return Equals(other as SchematicTerminal); }
        public override int GetHashCode() { return (Id == null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(Id)) ^ Pin; }
    }

    [DataContract]
    public sealed class RoutePoint
    {
        [DataMember(Name = "x")] public double X { get; set; }
        [DataMember(Name = "y")] public double Y { get; set; }
    }

    [DataContract]
    public sealed class SchematicWire
    {
        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "from")] public SchematicTerminal From { get; set; }
        [DataMember(Name = "to")] public SchematicTerminal To { get; set; }
        [DataMember(Name = "route", EmitDefaultValue = false)] public List<RoutePoint> Route { get; set; }
        [DataMember(Name = "bus", EmitDefaultValue = false)] public string Bus { get; set; }
    }

    [DataContract]
    public sealed class GroundSymbol
    {
        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "x")] public double X { get; set; }
        [DataMember(Name = "y")] public double Y { get; set; }
    }

    [DataContract]
    public sealed class WireJunction
    {
        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "x")] public double X { get; set; }
        [DataMember(Name = "y")] public double Y { get; set; }
    }

    public static class SchematicConnections
    {
        public static SchematicInstrument PlaceInstrument(Project project, string kind, double x, double y)
        {
            if (Array.IndexOf(SchematicInstrument.Kinds, kind) < 0) throw new InvalidDataException("未知虚拟仪器类型。");
            if (!Circuit.ValidPosition(x, y)) throw new InvalidDataException("仪器位置无效。");
            if (project.Oscilloscopes == null) project.Oscilloscopes = new List<SchematicInstrument>();
            if (project.Oscilloscopes.Count >= 32) throw new InvalidDataException("工程最多支持 32 台虚拟仪器。");
            var instrument = new SchematicInstrument { Id = Guid.NewGuid().ToString("D"), Kind = kind, X = x, Y = y };
            project.Oscilloscopes.Add(instrument);
            return instrument;
        }

        public static SchematicInstrument PlaceOscilloscope(Project project, double x, double y)
        {
            return PlaceInstrument(project, SchematicInstrument.Scope, x, y);
        }

        /// <summary>Nets that are actually part of the circuit: a part, device or ground pin.
        /// Instrument and junction pins alone do not make a net measurable.</summary>
        public static HashSet<string> CircuitNets(Project project)
        {
            var resolved = Resolve(project);
            var nets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in project.Parts)
                for (var pin = 0; pin < Circuit.PinCount(part.Kind); pin++)
                    nets.Add(resolved[new SchematicTerminal(part.Id, pin)]);
            foreach (var device in project.Devices ?? new List<DeviceInstance>())
                for (var pin = 0; pin < device.Nets.Count; pin++)
                    nets.Add(resolved[new SchematicTerminal(device.Id, pin)]);
            foreach (var ground in project.Grounds ?? new List<GroundSymbol>())
                nets.Add(resolved[new SchematicTerminal(ground.Id, 0)]);
            nets.Remove(null);
            return nets;
        }

        public static bool TryGetInstrumentNets(Project project, string id, out string[] nets)
        {
            var instrument = (project.Oscilloscopes ?? new List<SchematicInstrument>())
                .FirstOrDefault(item => SameId(item.Id, id));
            nets = null;
            if (instrument == null) return false;
            var resolved = Resolve(project);
            var circuit = CircuitNets(project);
            nets = new string[instrument.PinCount];
            var wired = true;
            for (var pin = 0; pin < nets.Length; pin++)
            {
                var net = resolved[new SchematicTerminal(instrument.Id, pin)];
                nets[pin] = circuit.Contains(net) ? net : null;
                if (nets[pin] == null) wired = false;
            }
            return wired;
        }

        public static bool TryGetTerminalPair(Project project, string id, int positivePin, int referencePin,
            bool allowGroundFallback, out string positive, out string reference)
        {
            positive = reference = null;
            var instrument = (project.Oscilloscopes ?? new List<SchematicInstrument>())
                .FirstOrDefault(item => SameId(item.Id, id));
            if (instrument == null || positivePin < 0 || referencePin < 0 ||
                positivePin >= instrument.PinCount || referencePin >= instrument.PinCount) return false;
            var nets = Resolve(project);
            var circuit = CircuitNets(project);
            positive = nets[new SchematicTerminal(id, positivePin)];
            reference = nets[new SchematicTerminal(id, referencePin)];
            if (!circuit.Contains(positive)) return false;
            if (circuit.Contains(reference)) return true;
            if (allowGroundFallback && circuit.Contains("0"))
            {
                reference = "0";
                return true;
            }
            return false;
        }

        public static bool TryGetScopeChannel(Project project, string id, int channel, out string positive, out string reference)
        {
            positive = reference = null;
            var instrument = (project.Oscilloscopes ?? new List<SchematicInstrument>())
                .FirstOrDefault(item => SameId(item.Id, id));
            if (instrument == null || !instrument.IsScope || channel < 0 || channel > 1) return false;
            return TryGetTerminalPair(project, id, channel * 2, channel * 2 + 1, true, out positive, out reference);
        }

        public static string DuplicateItem(Project draft, string itemId, double x, double y)
        {
            if (!Circuit.ValidPosition(x, y)) throw new InvalidDataException("复制位置无效。");
            var original = draft.Parts.Find(part => SameId(part.Id, itemId));
            if (original != null)
            {
                var copy = draft.AddUnconnected(original.Kind, original.Value);
                copy.X = x;
                copy.Y = y;
                copy.Mirrored = original.Mirrored ?? (Circuit.Prefix(original.Kind) == "V" && Circuit.Net(original.Negative) == "0");
                copy.Rotation = original.Rotation;
                copy.LibrarySymbol = original.LibrarySymbol;
                copy.ImportedSymbol = original.ImportedSymbol;
                copy.PhaseDegrees = original.PhaseDegrees;
                copy.FrequencyHz = original.FrequencyHz;
                return copy.Id;
            }
            var device = (draft.Devices ?? new List<DeviceInstance>()).Find(item => SameId(item.Id, itemId));
            if (device != null)
            {
                var copy = Devices.Instantiate(draft, device.Definition, null);
                copy.X = x;
                copy.Y = y;
                if (device.Overrides != null)
                    copy.Overrides = device.Overrides.Select(item => new DeviceParameter { PartId = item.PartId, Value = item.Value }).ToList();
                return copy.Id;
            }
            if ((draft.Grounds ?? new List<GroundSymbol>()).Any(item => SameId(item.Id, itemId)))
                return PlaceGround(draft, x, y).Id;
            var source = (draft.Oscilloscopes ?? new List<SchematicInstrument>()).Find(item => SameId(item.Id, itemId));
            if (source != null)
            {
                var copy = PlaceInstrument(draft, source.EffectiveKind, x, y);
                copy.CopySettingsFrom(source);
                return copy.Id;
            }
            throw new InvalidDataException("请选择元件、设备、接地符号或虚拟仪器。");
        }

        public static Dictionary<SchematicTerminal, string> Resolve(Project project)
        {
            var raw = new Dictionary<SchematicTerminal, string>();
            var items = new HashSet<Guid>();
            foreach (var part in project.Parts)
            {
                AddItem(items, part.Id);
                for (var pin = 0; pin < Circuit.PinCount(part.Kind); pin++)
                    raw.Add(new SchematicTerminal(part.Id, pin), Circuit.Net(part.GetNet(pin)));
            }
            foreach (var device in project.Devices ?? new List<DeviceInstance>())
            {
                AddItem(items, device.Id);
                for (var pin = 0; pin < device.Nets.Count; pin++)
                    raw.Add(new SchematicTerminal(device.Id, pin), Circuit.Net(device.Nets[pin]));
            }
            var grounds = project.Grounds ?? new List<GroundSymbol>();
            var scopes = project.Oscilloscopes ?? new List<SchematicInstrument>();
            if (scopes.Count > 32) throw new InvalidDataException("工程最多支持 32 台虚拟仪器。");
            foreach (var scope in scopes)
            {
                if (scope == null || !Circuit.ValidPosition(scope.X, scope.Y)) throw new InvalidDataException("仪器位置无效。");
                if (Array.IndexOf(SchematicInstrument.Kinds, scope.EffectiveKind) < 0 ||
                    scope.Rotation < 0 || scope.Rotation > 3)
                    throw new InvalidDataException("虚拟仪器类型或方向无效。");
                if (!Circuit.Finite(scope.TimebaseMsPerDiv) || scope.TimebaseMsPerDiv < 0 ||
                    !Circuit.Finite(scope.RangeA) || scope.RangeA < 0 ||
                    !Circuit.Finite(scope.RangeB) || scope.RangeB < 0 ||
                    !Circuit.Finite(scope.Amplitude) || scope.Amplitude < 0 || scope.Amplitude > 10000 ||
                    !Circuit.Finite(scope.FrequencyHz) || scope.FrequencyHz < 0 || scope.FrequencyHz > 1e9 ||
                    !Circuit.Finite(scope.OffsetVolts) || Math.Abs(scope.OffsetVolts) > 10000 ||
                    !Circuit.Finite(scope.DutyPercent) || scope.DutyPercent < 0 || scope.DutyPercent > 100 ||
                    !Circuit.Finite(scope.ThresholdVolts) || scope.ThresholdVolts < 0 || scope.ThresholdVolts > 1000)
                    throw new InvalidDataException("仪器量程、时基或信号参数无效。");
                AddItem(items, scope.Id);
                for (var pin = 0; pin < scope.PinCount; pin++)
                    raw.Add(new SchematicTerminal(scope.Id, pin), null);
            }
            var junctions = project.Junctions ?? new List<WireJunction>();
            var wires = project.Wires ?? new List<SchematicWire>();
            if (grounds.Count > 100 || junctions.Count > 500 || wires.Count > 2000)
                throw new InvalidDataException("工程最多支持 100 个接地符号、500 个接点与 2,000 条导线。");
            foreach (var ground in grounds)
            {
                if (ground == null || !Circuit.ValidPosition(ground.X, ground.Y)) throw new InvalidDataException("接地符号位置无效。");
                AddItem(items, ground.Id);
                raw.Add(new SchematicTerminal(ground.Id, 0), "0");
            }
            foreach (var junction in junctions)
            {
                if (junction == null || !Circuit.ValidPosition(junction.X, junction.Y)) throw new InvalidDataException("导线接点位置无效。");
                AddItem(items, junction.Id);
                raw.Add(new SchematicTerminal(junction.Id, 0), null);
            }

            var graph = raw.Keys.ToDictionary(terminal => terminal, terminal => new List<SchematicTerminal>());
            foreach (var net in raw.Where(binding => binding.Value != null).GroupBy(binding => binding.Value))
            {
                var first = net.First().Key;
                foreach (var terminal in net.Skip(1)) Link(graph, first, terminal.Key);
            }
            var wireIds = new HashSet<Guid>();
            foreach (var wire in wires)
            {
                Guid id;
                if (wire == null || !Guid.TryParse(wire.Id, out id) || !wireIds.Add(id) ||
                    wire.From == null || wire.To == null || wire.From.Equals(wire.To) ||
                    !graph.ContainsKey(wire.From) || !graph.ContainsKey(wire.To))
                    throw new InvalidDataException("导线 ID 重复、端子无效或端点已经移除。");
                if (wire.Route != null && (wire.Route.Count > 64 ||
                    wire.Route.Any(point => point == null || !Circuit.ValidPosition(point.X, point.Y))))
                    throw new InvalidDataException("导线最多允许 64 个有效路径点。");
                Guid bus;
                if (wire.Bus != null && !Guid.TryParse(wire.Bus, out bus)) throw new InvalidDataException("总线标识无效。");
                Link(graph, wire.From, wire.To);
            }

            var resolved = new Dictionary<SchematicTerminal, string>();
            foreach (var terminal in graph.Keys)
            {
                if (resolved.ContainsKey(terminal)) continue;
                var connected = new List<SchematicTerminal>();
                var pending = new Queue<SchematicTerminal>();
                pending.Enqueue(terminal);
                resolved.Add(terminal, null);
                while (pending.Count > 0)
                {
                    var item = pending.Dequeue();
                    connected.Add(item);
                    foreach (var adjacent in graph[item])
                    {
                        if (resolved.ContainsKey(adjacent)) continue;
                        resolved.Add(adjacent, null);
                        pending.Enqueue(adjacent);
                    }
                }
                var name = connected.Select(item => raw[item]).Where(net => net != null).OrderBy(NetPriority)
                    .ThenBy(net => net, StringComparer.Ordinal).FirstOrDefault();
                if (name == null)
                {
                    var first = connected.OrderBy(item => item.Id, StringComparer.Ordinal).ThenBy(item => item.Pin).First();
                    name = "n_" + Guid.Parse(first.Id).ToString("N").Substring(0, 24);
                    if (first.Pin != 0) name += "_" + first.Pin;
                }
                foreach (var item in connected) resolved[item] = name;
            }
            return resolved;
        }

        private static int NetPriority(string net)
        {
            return net == "0" ? 0 : net.StartsWith("n_", StringComparison.Ordinal) ? 2 : 1;
        }

        private static void AddItem(HashSet<Guid> items, string id)
        {
            Guid guid;
            if (!Guid.TryParse(id, out guid) || !items.Add(guid))
                throw new InvalidDataException("原理图元件、设备和接地符号的 ID 须唯一。");
        }

        private static void Link(Dictionary<SchematicTerminal, List<SchematicTerminal>> graph, SchematicTerminal from, SchematicTerminal to)
        {
            graph[from].Add(to);
            graph[to].Add(from);
        }

        public static GroundSymbol PlaceGround(Project project, double x, double y)
        {
            if (!Circuit.ValidPosition(x, y)) throw new InvalidDataException("接地符号位置无效。");
            if (project.Grounds == null) project.Grounds = new List<GroundSymbol>();
            if (project.Grounds.Count >= 100) throw new InvalidDataException("工程最多支持 100 个接地符号。");
            var ground = new GroundSymbol { Id = Guid.NewGuid().ToString("D"), X = x, Y = y };
            project.Grounds.Add(ground);
            return ground;
        }

        public static Project Connect(Project source, SchematicTerminal from, SchematicTerminal to)
        {
            var next = ProjectStore.Copy(source);
            AddWire(next, from, to);
            Circuit.Validate(next, false);
            return next;
        }

        public static Project ConnectBus(Project source, IList<SchematicTerminal> from, IList<SchematicTerminal> to)
        {
            if (from == null || to == null || from.Count != to.Count || from.Count < 2 || from.Count > 32 ||
                from.Concat(to).Any(terminal => terminal == null) || from.Concat(to).Distinct().Count() != from.Count * 2)
                throw new InvalidDataException("总线须包含 2–32 对不同的端子。");
            var next = ProjectStore.Copy(source);
            var originalNets = Resolve(next);
            var bus = Guid.NewGuid().ToString("D");
            var prior = next.Wires == null ? 0 : next.Wires.Count;
            for (var index = 0; index < from.Count; index++)
                AddWire(next, from[index], to[index]);
            var wires = next.Wires.Skip(prior).ToList();
            if (wires.Count != from.Count) throw new InvalidDataException("总线中含有已经绘制的端子对。");
            Circuit.Validate(next, false);
            var resolved = Resolve(next);
            if (from.Select(terminal => resolved[terminal]).Distinct().Count() != from.Count ||
                from.Zip(to, (a, b) => originalNets[a] == "0" ^ originalNets[b] == "0").Any(shortToGround => shortToGround))
                throw new InvalidDataException("总线会把信号互相短接或把信号接地，请分别检查端口。");
            foreach (var wire in wires) wire.Bus = bus;
            return next;
        }

        internal static void AddWire(Project next, SchematicTerminal from, SchematicTerminal to)
        {
            if (next.Wires == null) next.Wires = new List<SchematicWire>();
            if (from == null || to == null) throw new InvalidDataException("请选择导线的两个端子。");
            if (next.Wires.Any(wire => (wire.From.Equals(from) && wire.To.Equals(to)) ||
                (wire.From.Equals(to) && wire.To.Equals(from)))) return;
            next.Wires.Add(new SchematicWire { Id = Guid.NewGuid().ToString("D"),
                From = new SchematicTerminal(from.Id, from.Pin), To = new SchematicTerminal(to.Id, to.Pin) });
        }

        public static Project Branch(Project source, string wireId, double x, double y, SchematicTerminal from = null)
        {
            var next = ProjectStore.Copy(source);
            var original = next.Wires == null ? null : next.Wires.Find(wire => SameId(wire.Id, wireId));
            if (original == null) throw new InvalidDataException("找不到要分支的导线。");
            var junction = AddJunction(next, x, y);
            var tap = new SchematicTerminal(junction.Id, 0);
            var to = original.To;
            original.To = tap;
            original.Route = null;
            AddWire(next, tap, to);
            next.Wires.Last().Bus = original.Bus;
            if (from != null) AddWire(next, from, tap);
            Circuit.Validate(next, false);
            return next;
        }

        public static Project SetRoute(Project source, string wireId, List<RoutePoint> points)
        {
            var next = ProjectStore.Copy(source);
            var wire = next.Wires == null ? null : next.Wires.Find(item => SameId(item.Id, wireId));
            if (wire == null) throw new InvalidDataException("找不到要编辑的导线。");
            wire.Route = points == null || points.Count == 0 ? null :
                points.Select(point => point == null ? null : new RoutePoint { X = point.X, Y = point.Y }).ToList();
            Circuit.Validate(next, false);
            return next;
        }

        internal static WireJunction AddJunction(Project project, double x, double y)
        {
            if (!Circuit.ValidPosition(x, y)) throw new InvalidDataException("导线接点位置无效。");
            if (project.Junctions == null) project.Junctions = new List<WireJunction>();
            var junction = new WireJunction { Id = Guid.NewGuid().ToString("D"), X = x, Y = y };
            project.Junctions.Add(junction);
            return junction;
        }

        public static Project RemoveWire(Project source, string id)
        {
            var next = ProjectStore.Copy(source);
            if (next.Wires == null || next.Wires.RemoveAll(wire => SameId(wire.Id, id)) == 0)
                throw new InvalidDataException("找不到要删除的导线。");
            return next;
        }

        public static Project Disconnect(Project source, SchematicTerminal terminal)
        {
            var next = ProjectStore.Copy(source);
            if (terminal == null || !Resolve(next).ContainsKey(terminal)) throw new InvalidDataException("找不到要断开的端子。");
            var part = next.Parts.Find(item => SameId(item.Id, terminal.Id));
            var device = (next.Devices ?? new List<DeviceInstance>()).Find(item => SameId(item.Id, terminal.Id));
            if (part != null)
                part.SetNet(terminal.Pin, Devices.UnconnectedNet());
            else if (device != null) device.Nets[terminal.Pin] = Devices.UnconnectedNet();
            if (next.Wires != null) next.Wires.RemoveAll(wire => wire.From.Equals(terminal) || wire.To.Equals(terminal));
            return next;
        }

        public static Project RemoveItem(Project source, string id)
        {
            var next = ProjectStore.Copy(source);
            var count = next.Parts.RemoveAll(item => SameId(item.Id, id));
            if (next.Devices != null) count += next.Devices.RemoveAll(item => SameId(item.Id, id));
            if (next.Grounds != null) count += next.Grounds.RemoveAll(item => SameId(item.Id, id));
            if (next.Junctions != null) count += next.Junctions.RemoveAll(item => SameId(item.Id, id));
            if (next.Oscilloscopes != null) count += next.Oscilloscopes.RemoveAll(item => SameId(item.Id, id));
            if (count == 0) throw new InvalidDataException("找不到要删除的原理图元件。");
            if (next.Wires != null) next.Wires.RemoveAll(wire => SameId(wire.From.Id, id) || SameId(wire.To.Id, id));
            return next;
        }

        private static bool SameId(string left, string right) { return StringComparer.OrdinalIgnoreCase.Equals(left, right); }
    }
}
