using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class LogicChannel
    {
        [DataMember(Name = "node")] public string Node { get; internal set; }
        [DataMember(Name = "states")] public List<int> States { get; internal set; }
    }

    [DataContract]
    public sealed class LogicCapture
    {
        [DataMember(Name = "timeSeconds")] public List<double> Time { get; internal set; }
        [DataMember(Name = "thresholdVolts")] public double Threshold { get; internal set; }
        [DataMember(Name = "channels")] public List<LogicChannel> Channels { get; internal set; }

        public static LogicCapture FromTransient(Simulation simulation, IEnumerable<string> nodes, double threshold)
        {
            if (simulation == null || simulation.Analysis != "tran" || simulation.Time == null ||
                simulation.Time.Count < 2 || !Circuit.Finite(threshold) || nodes == null)
                throw new InvalidDataException("逻辑分析需要有效的瞬态结果和电压阈值。");
            var names = nodes.Select(Circuit.Net).ToArray();
            if (names.Length < 1 || names.Length > 8 || names.Distinct().Count() != names.Length || names.Any(name => !Circuit.IsNet(name)))
                throw new InvalidDataException("请选择 1–8 个不同的有效节点。");
            var result = new LogicCapture { Time = simulation.Time.ToList(), Threshold = threshold, Channels = new List<LogicChannel>() };
            foreach (var name in names)
            {
                var signal = SimulationProbes.Voltage(simulation, name);
                if (signal == null || signal.Values.Count != simulation.Time.Count)
                    throw new InvalidDataException("瞬态结果中没有可用节点：" + name);
                result.Channels.Add(new LogicChannel { Node = name, States = signal.Values.Select(value => value >= threshold ? 1 : 0).ToList() });
            }
            return result;
        }
    }
}
