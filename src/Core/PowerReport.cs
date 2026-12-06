using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class BranchPower
    {
        [DataMember(Name = "part")] public string Part { get; internal set; }
        [DataMember(Name = "kind")] public string Kind { get; internal set; }
        [DataMember(Name = "volts")] public double? Volts { get; internal set; }
        [DataMember(Name = "amps")] public double? Amps { get; internal set; }
        [DataMember(Name = "watts")] public double? Watts { get; internal set; }
    }

    [DataContract]
    public sealed class PowerReport
    {
        [DataMember(Name = "branches")] public List<BranchPower> Branches { get; internal set; }
        [DataMember(Name = "absorbedWatts")] public double AbsorbedWatts { get; internal set; }
        [DataMember(Name = "suppliedWatts")] public double SuppliedWatts { get; internal set; }
        [DataMember(Name = "complete")] public bool Complete { get; internal set; }
        [DataMember(Name = "solver")] public string Solver { get; internal set; }

        public static PowerReport Calculate(Project project, ISolver solver)
        {
            Circuit.Validate(project, true);
            var result = solver.Run(project, "op");
            if (result == null || result.Analysis != "op") throw new InvalidDataException("功率报告需要直流工作点结果。");
            var branches = new List<BranchPower>();
            foreach (var part in Devices.Expand(project))
            {
                var voltage = part.Kind == Circuit.LogicInverter ? (double?)null :
                    First(SimulationProbes.Difference(result, part.Positive, part.Negative));
                var current = part.Kind == Circuit.LogicInverter ? (double?)null : First(SimulationProbes.Current(result, part));
                var power = voltage * current;
                branches.Add(new BranchPower { Part = part.Designator, Kind = part.Kind, Volts = voltage, Amps = current,
                    Watts = power.HasValue && Circuit.Finite(power.Value) ? power : null });
            }
            return new PowerReport { Branches = branches, Solver = result.Solver,
                AbsorbedWatts = branches.Where(row => row.Watts > 0).Sum(row => row.Watts.Value),
                SuppliedWatts = -branches.Where(row => row.Watts < 0).Sum(row => row.Watts.Value),
                Complete = branches.All(row => row.Watts.HasValue) };
        }

        private static double? First(Signal signal)
        {
            return signal == null || signal.Values == null || signal.Values.Count == 0 || !Circuit.Finite(signal.Values[0])
                ? (double?)null : signal.Values[0];
        }
    }
}
