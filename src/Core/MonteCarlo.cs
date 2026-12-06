using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class MonteCarloResult
    {
        [DataMember(Name = "seed")] public int Seed { get; internal set; }
        [DataMember(Name = "tolerancePercent")] public double TolerancePercent { get; internal set; }
        [DataMember(Name = "targets")] public string[] Targets { get; internal set; }
        [DataMember(Name = "signal")] public string Signal { get; internal set; }
        [DataMember(Name = "minimum")] public double? Minimum { get; internal set; }
        [DataMember(Name = "maximum")] public double? Maximum { get; internal set; }
        [DataMember(Name = "mean")] public double? Mean { get; internal set; }
        [DataMember(Name = "samples")] public List<MonteCarloSample> Samples { get; internal set; }
    }

    [DataContract]
    public sealed class MonteCarloSample
    {
        [DataMember(Name = "parametersSI")] public double[] Parameters { get; internal set; }
        [DataMember(Name = "volts", EmitDefaultValue = false)] public double? Volts { get; internal set; }
        [DataMember(Name = "error", EmitDefaultValue = false)] public string Error { get; internal set; }
    }

    public static class MonteCarlo
    {
        public static MonteCarloResult Run(ISolver solver, Project project, string node, int trials, int seed, double percent)
        {
            if (solver == null) throw new ArgumentNullException("solver");
            if (!Circuit.IsNet(node) || trials < 2 || trials > 200 || !Circuit.Finite(percent) || percent <= 0 || percent >= 100)
                throw new InvalidDataException("输入有效节点、2–200 次试验和 0–100% 之间的容差。");
            Circuit.Validate(project, true);
            var parts = Devices.Expand(project);
            if (!parts.Any(part => part.Positive == Circuit.Net(node) || part.Negative == Circuit.Net(node)))
                throw new InvalidDataException("采样节点不存在。");
            var resistors = parts.Where(part => part.Kind == Circuit.Resistor)
                .OrderBy(part => part.Designator, StringComparer.OrdinalIgnoreCase).ToArray();
            if (resistors.Length == 0) throw new InvalidDataException("工程中没有可抽样的电阻。");
            var data = new MonteCarloResult { Seed = seed, TolerancePercent = percent, Signal = "v(" + Circuit.Net(node) + ")",
                Targets = resistors.Select(part => part.Designator).ToArray(), Samples = new List<MonteCarloSample>() };
            var random = new Random(seed);
            for (var index = 0; index < trials; index++)
            {
                var draft = ProjectStore.Copy(project);
                var sample = new MonteCarloSample { Parameters = resistors.Select(part =>
                    part.Value * (1 + (2 * random.NextDouble() - 1) * percent / 100)).ToArray() };
                data.Samples.Add(sample);
                try
                {
                    for (var target = 0; target < resistors.Length; target++)
                        Devices.SetExpandedValue(draft, resistors[target].Id, sample.Parameters[target]);
                    var simulation = solver.Run(draft, "op");
                    sample.Volts = SimulationProbes.ReadValue(simulation, SimulationProbes.Voltage(simulation, node));
                }
                catch (Exception error)
                {
                    if (!(error is InvalidDataException || error is InvalidOperationException || error is TimeoutException)) throw;
                    sample.Error = error.Message;
                }
            }
            var readings = data.Samples.Where(sample => sample.Volts.HasValue).Select(sample => sample.Volts.Value).ToList();
            if (readings.Count != 0)
            {
                data.Minimum = readings.Min();
                data.Maximum = readings.Max();
                data.Mean = readings.Average();
            }
            return data;
        }
    }
}
