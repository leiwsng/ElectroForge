using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class ElectricalIssue
    {
        [DataMember(Name = "code")] public string Code { get; internal set; }
        [DataMember(Name = "severity")] public string Severity { get; internal set; }
        [DataMember(Name = "message")] public string Message { get; internal set; }
        [DataMember(Name = "net", EmitDefaultValue = false)] public string Net { get; internal set; }
        [DataMember(Name = "part", EmitDefaultValue = false)] public string Part { get; internal set; }
        [DataMember(Name = "itemId", EmitDefaultValue = false)] public string ItemId { get; internal set; }
    }

    public static class ElectricalRules
    {
        public static List<ElectricalIssue> Check(Project project)
        {
            try { Circuit.Validate(project, false); }
            catch (InvalidDataException error)
            {
                return new List<ElectricalIssue> { Issue("project_invalid", "error", error.Message) };
            }
            return Evaluate(Devices.Expand(project).Concat(InstrumentModels.Electrical(project)), true);
        }

        internal static List<ElectricalIssue> Evaluate(IEnumerable<Part> parts, bool includeWarnings)
        {
            var issues = new List<ElectricalIssue>();
            var pins = new Dictionary<string, List<Tuple<Part, string>>>();
            var dc = new Dictionary<string, List<string>>();
            var ideal = new Dictionary<string, List<string>>();
            foreach (var part in parts)
            {
                var pinCount = Circuit.PinCount(part.Kind);
                var pinNames = Circuit.PinNames(part.Kind);
                for (var pin = 0; pin < pinCount; pin++)
                    Add(pins, Circuit.Net(part.GetNet(pin)), Tuple.Create(part, pinNames[pin]));
                var a = Circuit.Net(part.Positive);
                var b = Circuit.Net(part.Negative);
                if (Circuit.IsMultiTerminal(part.Kind))
                {
                    if (part.Kind == Circuit.OpAmp)
                    {
                        var output = Circuit.Net(part.ControlPositive);
                        Add(dc, a, b); Add(dc, b, a);
                        Add(dc, output, "0"); Add(dc, "0", output);
                    }
                    else if (part.Kind == Circuit.BjtNpn)
                    {
                        var emitter = Circuit.Net(part.ControlPositive);
                        Add(dc, a, emitter); Add(dc, emitter, a);
                        Add(dc, b, emitter); Add(dc, emitter, b);
                    }
                    else if (part.Kind == Circuit.Vcvs || part.Kind == Circuit.Vccs)
                    {
                        var cp = Circuit.Net(part.ControlPositive);
                        var cn = Circuit.Net(part.ControlNegative);
                        Add(dc, a, b); Add(dc, b, a);
                        Add(dc, cp, cn); Add(dc, cn, cp);
                    }
                    else if (part.Kind == Circuit.Transformer)
                    {
                        var sp = Circuit.Net(part.ControlPositive);
                        var sn = Circuit.Net(part.ControlNegative);
                        Add(dc, a, b); Add(dc, b, a);
                        Add(dc, sp, sn); Add(dc, sn, sp);
                    }
                    continue;
                }
                if (part.Kind == Circuit.LogicInverter)
                {
                    Add(dc, b, "0");
                    Add(dc, "0", b);
                    if (a == b || b == "0")
                        issues.Add(Issue("logic_output_short", "error", part.Designator + " 的输出与输入或参考地短接。", b, part));
                }
                else if (!Circuit.IsCapacitor(part.Kind) && part.Kind != Circuit.CurrentSource)
                {
                    Add(dc, a, b);
                    Add(dc, b, a);
                }
                if (Circuit.Prefix(part.Kind) == "V" || part.Kind == Circuit.Inductor || part.Kind == Circuit.LogicInverter)
                {
                    var reference = part.Kind == Circuit.LogicInverter ? "0" : a;
                    if (Connected(ideal, reference).Contains(b) && (part.Kind != Circuit.LogicInverter || b != "0"))
                        issues.Add(Issue("ideal_loop", "error", part.Designator +
                            " 形成理想电压源或电感闭环。请检查短接、并联电源及串联内阻。", a, part));
                    Add(ideal, reference, b);
                    Add(ideal, b, reference);
                }
                else if (includeWarnings && a == b)
                    issues.Add(Issue("shorted_part", "warning", part.Designator + " 两端接在同一网络。", a, part));
            }
            if (pins.Count == 0)
            {
                issues.Add(Issue("empty_circuit", "error", "电路没有可求解的元件。"));
                return issues;
            }
            if (!pins.ContainsKey("0"))
                issues.Add(Issue("missing_ground", "error", "电路缺少参考地 (GND)。请放置并连接 GND 符号，或将电源负极连到参考网络 0。"));
            var reachable = Connected(dc, "0");
            foreach (var entry in pins.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                var net = entry.Key;
                var first = entry.Value[0];
                var detached = entry.Value.Count == 1 && net.StartsWith("n_", StringComparison.Ordinal);
                if (detached)
                    issues.Add(Issue("unconnected_pin", "error", first.Item1.Designator + " 的 " + first.Item2 + " 端子未连接（请拖动导线吸附至该引脚圆点）。", net, first.Item1));
                else if (pins.ContainsKey("0") && !reachable.Contains(net))
                    issues.Add(Issue("floating_net", "error", "网络 " + net + " 没有到参考地 (GND) 的直流通路（请检查导线是否断开，或在纯电容/变压器副边节点并联 1 MΩ 对地电阻）。", net, first.Item1));
                else if (includeWarnings && net != "0" && entry.Value.Count == 1)
                    issues.Add(Issue("single_pin_net", "warning", "网络 " + net + " 只有一个器件端子。", net, first.Item1));
            }
            return issues;
        }

        private static ElectricalIssue Issue(string code, string severity, string message, string net = null, Part part = null)
        {
            return new ElectricalIssue { Code = code, Severity = severity, Message = message, Net = net,
                Part = part == null ? null : part.Designator, ItemId = part == null ? null : part.Id };
        }

        private static void Add<T>(Dictionary<string, List<T>> graph, string node, T value)
        {
            List<T> items;
            if (!graph.TryGetValue(node, out items)) graph.Add(node, items = new List<T>());
            items.Add(value);
        }

        private static HashSet<string> Connected(Dictionary<string, List<string>> graph, string start)
        {
            var visited = new HashSet<string> { start };
            var pending = new Queue<string>();
            pending.Enqueue(start);
            while (pending.Count > 0)
            {
                List<string> neighbors;
                if (!graph.TryGetValue(pending.Dequeue(), out neighbors)) continue;
                foreach (var next in neighbors)
                    if (visited.Add(next)) pending.Enqueue(next);
            }
            return visited;
        }
    }
}
