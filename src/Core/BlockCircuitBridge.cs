using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ElectroForge.Core
{
    public static partial class BlockCircuitSync
    {
        private static string BlockType(string kind)
        {
            switch (kind)
            {
                case Circuit.Voltage:
                case Circuit.Battery: return "bench_source";
                case Circuit.Resistor: return "bench_resistor";
                case Circuit.Capacitor: return "bench_capacitor";
                case Circuit.Inductor: return "bench_inductor";
                case Circuit.ManualSwitch: return "switch_toggle";
                case Circuit.DcMotor: return "bench_motor";
                case Circuit.SwitchingDiode: return "bench_diode";
                default: return "schematic_" + kind;
            }
        }

        public static string ElectricalParameter(string type)
        {
            switch (type)
            {
                case "battery_2s": case "battery_3s": case "bench_source": return "voltageV";
                case "bench_resistor": return "resistanceOhm";
                case "bench_capacitor": return "capacitanceF";
                case "bench_inductor": return "inductanceH";
                case "switch_toggle": return "closed";
                case "bench_motor": return "damping";
                default: return type.StartsWith("schematic_", StringComparison.Ordinal) ? "valueSI" : null;
            }
        }

        // The part order is the order emitted by CompileAssembly. Null denotes an
        // internal node, never a physical socket on the block.
        private static string[] Sockets(BlockInstance b, int count)
        {
            switch (b.Type)
            {
                case "battery_2s": case "battery_3s": case "bench_source":
                    return count == 2 ? new[] { null, "-", null, "+" } : new[] { "+", "-" };
                case "driver_hbridge": return new[] { "VM", "OUT1", "OUT2", "GND" };
                case "driver_tb6612": return new[] { "VM", "A1", "A2", "GND", "VM", "B1", "B2", "GND" };
                case "power_mosfet": return new[] { "D", "S" };
                case "sensor_bumper": case "sensor_limit": return new[] { "COM", "NC" };
            }
            var pins = BlockCatalog.Get(b.Type).Terminals;
            return pins.Contains("VCC") && pins.Contains("GND") ? new[] { "VCC", "GND" } : pins;
        }

        private static Dictionary<SchematicTerminal, Tuple<string,string>> Pins(Project p, BlockAssembly a)
        {
            var parts = p.Parts.ToDictionary(x => x.Id);
            var result = new Dictionary<SchematicTerminal, Tuple<string,string>>();
            foreach (var b in a.Instances)
            {
                string[] ids;
                if (!a.CircuitLinks.TryGetValue(b.Id, out ids)) continue;
                var pins = Sockets(b, ids.Length);
                int index = 0;
                foreach (var id in ids)
                {
                    Part part;
                    if (!parts.TryGetValue(id, out part)) throw new InvalidDataException("电路关联已失效：" + b.Label);
                    for (int k = 0; k < Circuit.PinCount(part.Kind); k++, index++)
                    {
                        if (index >= pins.Length) throw new InvalidDataException("端子数不匹配：" + part.Designator);
                        if (pins[index] != null) result.Add(new SchematicTerminal(id, k), Tuple.Create(b.Id, pins[index]));
                    }
                }
            }
            return result;
        }

        private static bool SetParameter(BlockAssembly a, BlockInstance b, string key, double value)
        {
            if (key == null || MechanicalPhysicsCalculator.GetParam(b, key, double.NaN) == value) return false;
            a.SetBlockParam(b.Id, key, value);
            return true;
        }

        public static bool SyncParametersFromProject(Project project, BlockAssembly assembly)
        {
            if (project == null || assembly == null || project.Parts == null || assembly.Instances == null) return false;
            bool changed = false;
            foreach (var b in assembly.Instances)
            {
                string[] ids = null;
                if (assembly.CircuitLinks != null) assembly.CircuitLinks.TryGetValue(b.Id, out ids);
                var part = ids != null ? project.Parts.Find(x => x.Id == ids[0]) :
                    project.Parts.Find(x => string.Equals(x.Designator, b.Designator, StringComparison.OrdinalIgnoreCase));
                if (part == null || !Circuit.Finite(part.Value)) continue;
                var key = ElectricalParameter(b.Type);
                if (ids == null && BlockType(part.Kind) != b.Type &&
                    !(b.Type.StartsWith("battery_") && BlockType(part.Kind) == "bench_source")) continue;
                changed |= SetParameter(assembly, b, key, part.Value);
                if (key == "voltageV" && ids != null && ids.Length == 2)
                {
                    var series = project.Parts.Find(x => x.Id == ids[1] && x.Kind == Circuit.Resistor);
                    if (series != null) changed |= SetParameter(assembly, b, "internalResistanceOhm", series.Value);
                }
                if (key == "valueSI")
                {
                    changed |= SetParameter(assembly, b, "phaseDegrees", part.PhaseDegrees);
                    changed |= SetParameter(assembly, b, "frequencyHz", part.FrequencyHz);
                }
                if (b.Designator != part.Designator)
                {
                    b.Designator = part.Designator;
                    changed = true;
                }
                if (b.Type.StartsWith("bench_") || b.Type.StartsWith("schematic_"))
                {
                    var label = part.Designator + " (" + Circuit.Label(part.Kind) + ")";
                    if (string.IsNullOrEmpty(b.Label) || b.Label.EndsWith(" (" + Circuit.Label(part.Kind) + ")"))
                        b.Label = label;
                }
            }
            return changed;
        }

        public static BlockAssembly SyncFromProject(Project project)
        {
            if (project == null || project.Parts == null) return BlockAssembly.Create();
            var a = project.Blocks == null ? BlockAssembly.Create() : project.Blocks.Copy();
            if (a.Wires == null) a.Wires = new List<BlockWire>();
            if (a.CircuitLinks == null)
            {
                a.CircuitLinks = new Dictionary<string, string[]>();
                // Migrate legacy benches once. Never use the closest resistor as a battery parameter.
                foreach (var b in a.Instances.ToArray())
                {
                    var match = project.Parts.Find(p => string.Equals(p.Designator, b.Designator, StringComparison.OrdinalIgnoreCase));
                    if (match == null || a.CircuitLinks.Values.Any(ids => ids.Contains(match.Id))) continue;
                    if (BlockPowerTopology.IsPowerSource(b.Type) && BlockType(match.Kind) == "bench_source")
                    {
                        // Old generated batteries named their private EMF node explicitly.
                        var series = project.Parts.Where(p => p.Kind == Circuit.Resistor && p.Positive == match.Positive &&
                            (p.Positive.StartsWith("vbat_emf_") || p.Positive.StartsWith("vsrc_emf_"))).ToList();
                        a.CircuitLinks.Add(b.Id, series.Count == 1 ? new[] { match.Id, series[0].Id } : new[] { match.Id });
                    }
                    else if (BlockType(match.Kind) == b.Type || (match.Kind == Circuit.DcMotor && BlockPowerTopology.IsMotorLoad(b.Type)))
                        a.CircuitLinks.Add(b.Id, new[] { match.Id });
                    else if (b.Type.StartsWith("bench_") && b.Label == match.Designator + " (" + Circuit.Label(match.Kind) + ")")
                    {
                        // Correct a legacy substitute symbol without discarding the user's placement.
                        var replacement = BlockType(match.Kind);
                        string reason;
                        var index = a.Instances.IndexOf(b);
                        a.Instances.RemoveAt(index);
                        var fits = a.CanPlaceOnGrid(replacement, b.X, b.Y, b.Z, b.Orient, out reason);
                        a.Instances.Insert(index, b);
                        if (!fits) throw new InvalidDataException(match.Designator + " 无法替换旧模型：" + reason);
                        b.Type = replacement;
                        a.Wires.RemoveAll(w => w.FromBlockId == b.Id || w.ToBlockId == b.Id);
                        a.CircuitLinks.Add(b.Id, new[] { match.Id });
                    }
                }
            }
            foreach (var link in a.CircuitLinks.ToArray())
            {
                if (link.Value.All(id => project.Parts.Any(p => p.Id == id)) && a.FindBlock(link.Key) != null) continue;
                if (link.Value.Length > 1 && link.Value.Any(id => project.Parts.Any(p => p.Id == id)))
                    throw new InvalidDataException("请在 3D 属性中修改电源内阻或复合模块，不能单独删除其内部元件。");
                a.Remove(link.Key);
                a.CircuitLinks.Remove(link.Key);
            }
            var linked = new HashSet<string>(a.CircuitLinks.Values.SelectMany(ids => ids));
            var cols = Math.Max(2, Math.Min(4, (int)Math.Ceiling(Math.Sqrt(project.Parts.Count))));
            var rows = (project.Parts.Count + cols - 1) / cols;
            if (a.Instances.Count == 0 && rows > 0)
                for (int x = 0; x < cols * 3; x += 5)
                    for (int y = 0; y < rows * 3; y += 5) a.Place("plate_100", x, y, 0);

            int slot = 0;
            foreach (var part in project.Parts.Where(p => !linked.Contains(p.Id)))
            {
                var type = BlockType(part.Kind);
                string reason;
                int x, y;
                do
                {
                    if (a.Instances.Count >= 2048 || slot > 2048)
                        throw new InvalidDataException("3D 空间不足，无法完整放置 " + part.Designator);
                    x = (slot % cols) * 3;
                    y = (slot / cols) * 3;
                    slot++;
                } while (!a.CanPlaceOnGrid(type, x, y, 1, 0, out reason));
                var b = a.PlaceOnGrid(type, x, y, 1);
                b.Label = part.Designator + " (" + Circuit.Label(part.Kind) + ")";
                a.CircuitLinks.Add(b.Id, new[] { part.Id });
                if (type == "bench_source") a.SetBlockParam(b.Id, "internalResistanceOhm", 0);
            }
            SyncParametersFromProject(project, a);
            var nets = SchematicConnections.Resolve(project);
            var pins = Pins(project, a);
            var bySocket = pins.GroupBy(x => TermKey(x.Value.Item1, x.Value.Item2))
                .ToDictionary(g => g.Key, g => nets[g.First().Key]);
            // Keep physical wire IDs and routes where the endpoints still share a net.
            a.Wires.RemoveAll(w => {
                string left, right;
                return bySocket.TryGetValue(TermKey(w.FromBlockId, w.FromTerminal), out left) &&
                    bySocket.TryGetValue(TermKey(w.ToBlockId, w.ToTerminal), out right) && left != right;
            });
            var wires = BuildWireNetMap(a);
            foreach (var group in pins.GroupBy(pair => nets[pair.Key]))
            {
                var previous = group.First().Value;
                foreach (var pair in group.Skip(1))
                {
                    var next = pair.Value;
                    var from = TermKey(previous.Item1, previous.Item2);
                    var to = TermKey(next.Item1, next.Item2);
                    if (wires.Find(from) != wires.Find(to))
                    {
                        a.Wire(previous.Item1, previous.Item2, next.Item1, next.Item2);
                        wires.Union(from, to);
                    }
                    previous = next;
                }
            }
            a.Validate();
            return a;
        }

        private static Dictionary<string,string> LinkedDesignators(BlockAssembly a, Project p, out int nets)
        {
            nets = SchematicConnections.Resolve(p).Values.Distinct().Count();
            var result = new Dictionary<string,string>();
            foreach (var pair in a.CircuitLinks)
            {
                var part = p.Parts.FirstOrDefault(x => x.Id == pair.Value[0]);
                if (part != null) result[pair.Key] = part.Designator;
            }
            return result;
        }

        private static void RemovePart(Project p, string id)
        {
            p.Parts.RemoveAll(x => x.Id == id);
            if (p.Wires != null) p.Wires.RemoveAll(w => w.From.Id == id || w.To.Id == id);
        }

        private static void MoveEndpoint(Project p, SchematicTerminal from, SchematicTerminal to)
        {
            foreach (var w in p.Wires ?? new List<SchematicWire>())
            {
                if (w.From.Equals(from)) w.From = to;
                if (w.To.Equals(from)) w.To = to;
            }
        }

        private static void UpdateSource(Project p, BlockAssembly a, BlockInstance b, Part source, string[] ids)
        {
            var fallback = b.Type == "battery_3s" ? 0.3 : b.Type == "battery_2s" ? 0.25 : 0;
            var resistance = MechanicalPhysicsCalculator.GetParam(b, "internalResistanceOhm", fallback);
            if (resistance < 0) throw new InvalidDataException("电源内阻不能为负数。");
            if (ids.Length == 1 && resistance > 0)
            {
                var series = p.Add(Circuit.Resistor, Devices.UnconnectedNet(), source.Positive, resistance);
                series.X = (source.X ?? 112) + 160;
                series.Y = (source.Y ?? 160) - 48;
                while (p.Parts.Any(x => x != series && x.X.HasValue && x.Y.HasValue &&
                    Math.Abs(x.X.Value - series.X.Value) < 128 && Math.Abs(x.Y.Value - series.Y.Value) < 112))
                    series.X += 160;
                source.Positive = Devices.UnconnectedNet();
                MoveEndpoint(p, new SchematicTerminal(source.Id, 0), new SchematicTerminal(series.Id, 1));
                SchematicConnections.AddWire(p, new SchematicTerminal(source.Id, 0), new SchematicTerminal(series.Id, 0));
                a.CircuitLinks[b.Id] = new[] { source.Id, series.Id };
            }
            else if (ids.Length == 2)
            {
                var series = p.Parts.Find(x => x.Id == ids[1] && x.Kind == Circuit.Resistor);
                if (series == null) throw new InvalidDataException("电源 " + source.Designator + " 的串联内阻关联已失效。");
                if (resistance > 0) series.Value = resistance;
                else
                {
                    source.Positive = series.Negative;
                    MoveEndpoint(p, new SchematicTerminal(series.Id, 1), new SchematicTerminal(source.Id, 0));
                    RemovePart(p, series.Id);
                    a.CircuitLinks[b.Id] = new[] { source.Id };
                }
            }
        }

        private static Dictionary<string,string> UpdateSchematic(BlockAssembly a, Project p, out int nets)
        {
            // Reject stale links before removing anything from the current schematic.
            var partsById = p.Parts.ToDictionary(x => x.Id);
            foreach (var block in a.Instances)
            {
                string[] linked;
                if (!a.CircuitLinks.TryGetValue(block.Id, out linked)) continue;
                if (linked.Any(id => !partsById.ContainsKey(id)) ||
                    (BlockPowerTopology.IsPowerSource(block.Type) && linked.Length == 2 &&
                     partsById[linked[1]].Kind != Circuit.Resistor))
                    throw new InvalidDataException("元件 " + (block.Designator ?? block.Label ?? block.Type) +
                        " 的 3D 关联与当前原理图不一致，请重新载入对应工程。");
            }
            var oldLinks = p.Blocks == null ? null : p.Blocks.CircuitLinks;
            var previous = oldLinks ?? a.CircuitLinks;
            foreach (var key in previous.Keys.Where(id => a.FindBlock(id) == null).ToList())
            {
                foreach (var id in previous[key]) RemovePart(p, id);
                a.CircuitLinks.Remove(key);
            }

            // Generate equivalents only for newly placed modules. Existing symbols, instruments,
            // wire waypoints, named nodes and junctions remain owned by the schematic.
            var added = BlockAssembly.Create();
            added.Instances.AddRange(a.Instances.Where(b => !a.CircuitLinks.ContainsKey(b.Id) &&
                BlockCatalog.Get(b.Type).Terminals != null));
            if (added.Instances.Count > 0)
            {
                int ignored;
                var draft = Project.Create("新增模块");
                var links = new Dictionary<string,string[]>();
                CompileAssembly(added, draft, links, out ignored);
                var startX = p.Parts.Select(x => x.X ?? 0).DefaultIfEmpty(0).Max();
                foreach (var link in links)
                {
                    var ids = new List<string>();
                    var internalNets = new Dictionary<string,string>();
                    foreach (var id in link.Value)
                    {
                        var template = draft.Parts.Find(x => x.Id == id);
                        if (template == null) throw new InvalidDataException("新增模块的电路模型不完整。");
                        var part = p.AddUnconnected(template.Kind, template.Value);
                        part.X = startX + template.X; part.Y = template.Y; part.Rotation = template.Rotation;
                        ids.Add(part.Id);
                        for (int pin = 0; pin < 2; pin++)
                        {
                            var net = template.GetNet(pin);
                            if (net == "0") part.SetNet(pin, "0");
                            else if (link.Value.Length > 1 && net.Contains("_emf_"))
                            {
                                if (!internalNets.ContainsKey(net)) internalNets[net] = Devices.UnconnectedNet();
                                part.SetNet(pin, internalNets[net]);
                            }
                        }
                    }
                    a.CircuitLinks[link.Key] = ids.ToArray();
                }
            }
            foreach (var b in a.Instances)
            {
                string[] ids;
                if (!a.CircuitLinks.TryGetValue(b.Id, out ids)) continue;
                var part = p.Parts.Find(x => x.Id == ids[0]);
                if (part == null) throw new InvalidDataException("找不到 3D 模块对应的原理图元件。");
                b.Designator = part.Designator;
                var key = ElectricalParameter(b.Type);
                if (key != null) part.Value = MechanicalPhysicsCalculator.GetParam(b, key, part.Value);
                if (key == "voltageV") UpdateSource(p, a, b, part, ids);
            }
            var pins = Pins(p, a);
            var map = BuildWireNetMap(a);
            var roots = pins.ToDictionary(x => x.Key, x => map.FindTerminal(x.Value.Item1, x.Value.Item2));
            var before = SchematicConnections.Resolve(p);
            // On a split keep the original label/ground on one component only. Detach the
            // other endpoints, including implicit named connections, before adding new wires.
            foreach (var net in pins.Keys.GroupBy(t => before[t]))
            {
                var anchor = net.OrderByDescending(t => p.Parts.First(x => x.Id == t.Id).GetNet(t.Pin) == net.Key)
                    .ThenByDescending(t => pins[t].Item2 == "-").First();
                foreach (var t in net.Where(t => roots[t] != roots[anchor]))
                {
                    p.Parts.First(x => x.Id == t.Id).SetNet(t.Pin, Devices.UnconnectedNet());
                    if (p.Wires != null) p.Wires.RemoveAll(w => w.From.Equals(t) || w.To.Equals(t));
                }
            }
            var remaining = SchematicConnections.Resolve(p);
            foreach (var group in pins.Keys.GroupBy(t => roots[t]))
            {
                var first = group.First();
                foreach (var other in group.GroupBy(t => remaining[t]).Skip(1))
                    SchematicConnections.AddWire(p, first, other.First());
            }
            EnsureVisibleGroundSymbol(p, pins);
            p.Blocks = a;
            Circuit.Validate(p, false);
            return LinkedDesignators(a, p, out nets);
        }

        /// <summary>
        /// UX-08: When 3D sync implicitly maps a terminal to SPICE reference net "0",
        /// attach a visible GroundSymbol to that net if none is shown yet, without changing topology.
        /// </summary>
        private static void EnsureVisibleGroundSymbol(Project p, Dictionary<SchematicTerminal, Tuple<string, string>> pins)
        {
            if (p == null || p.Parts == null) return;
            var resolved = SchematicConnections.Resolve(p);
            if (p.Grounds != null && p.Grounds.Count > 0) return;
            SchematicTerminal groundPin = null;
            Part groundPart = null;
            foreach (var kv in resolved)
            {
                if (!string.Equals(kv.Value, "0", StringComparison.OrdinalIgnoreCase)) continue;
                var part = p.Parts.Find(x => x.Id == kv.Key.Id);
                if (part == null) continue;
                // Prefer power source "-" pin as the visible ground anchor
                var isSourceMinus = (part.Kind == Circuit.Voltage || part.Kind == Circuit.Battery) && kv.Key.Pin == 1;
                if (groundPin == null || isSourceMinus)
                {
                    groundPin = kv.Key;
                    groundPart = part;
                    if (isSourceMinus) break;
                }
            }
            if (groundPin == null || groundPart == null) return;
            if (p.Grounds == null) p.Grounds = new List<GroundSymbol>();
            var gx = (groundPart.X ?? 160.0) + (groundPin.Pin == 1 ? 0.0 : 32.0);
            var gy = (groundPart.Y ?? 160.0) + 64.0;
            var gnd = new GroundSymbol { Id = Guid.NewGuid().ToString("D"), X = gx, Y = gy };
            p.Grounds.Add(gnd);
            SchematicConnections.AddWire(p, groundPin, new SchematicTerminal(gnd.Id, 0));
        }

        /// <summary>
        /// UX-07: Translates 2D schematic pin names and drag-wire instructions into 3D terminal labels and click gestures.
        /// </summary>
        public static string FormatErrorFor3D(BlockAssembly assembly, Project schematic, string rawError, out string focusBlockId)
        {
            focusBlockId = null;
            if (string.IsNullOrWhiteSpace(rawError)) return rawError;
            var msg = rawError.Replace("请拖动导线吸附至该引脚圆点", "请按 W 进入三维接线模式，依次点击两个端子球连线");
            if (assembly == null || schematic == null || schematic.Parts == null || assembly.CircuitLinks == null)
                return msg;
            try
            {
                var pinMap = Pins(schematic, assembly);
                foreach (var kv in pinMap)
                {
                    var part = schematic.Parts.Find(x => x.Id == kv.Key.Id);
                    if (part == null || string.IsNullOrWhiteSpace(part.Designator)) continue;
                    var pinNames = Circuit.PinNames(part.Kind);
                    var pin2d = pinNames != null && kv.Key.Pin >= 0 && kv.Key.Pin < pinNames.Length ? pinNames[kv.Key.Pin] : null;
                    if (string.IsNullOrEmpty(pin2d)) continue;
                    var target2d = part.Designator + " 的 " + pin2d + " 端子";
                    if (msg.IndexOf(target2d, StringComparison.Ordinal) >= 0)
                    {
                        var term3d = kv.Value.Item2;
                        msg = msg.Replace(target2d, part.Designator + " 的 " + term3d + " 号端子");
                        focusBlockId = kv.Value.Item1;
                    }
                }
            }
            catch (Exception)
            {
                // Keep translated gesture even if link map is partial.
            }
            return msg;
        }
    }
}
