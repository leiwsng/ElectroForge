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
    public sealed class AcBranchPower
    {
        [DataMember(Name = "part")] public string Part { get; internal set; }
        [DataMember(Name = "kind")] public string Kind { get; internal set; }
        [DataMember(Name = "voltageRms")] public double? VoltageRms { get; internal set; }
        [DataMember(Name = "voltagePhaseDegrees", EmitDefaultValue = false)] public double? VoltagePhaseDegrees { get; internal set; }
        [DataMember(Name = "currentRms")] public double? CurrentRms { get; internal set; }
        [DataMember(Name = "currentPhaseDegrees", EmitDefaultValue = false)] public double? CurrentPhaseDegrees { get; internal set; }
        [DataMember(Name = "activeWatts")] public double? ActiveWatts { get; internal set; }
        [DataMember(Name = "reactiveVar")] public double? ReactiveVar { get; internal set; }
        [DataMember(Name = "apparentVA")] public double? ApparentVA { get; internal set; }
        [DataMember(Name = "powerFactor")] public double? PowerFactor { get; internal set; }
        [DataMember(Name = "phaseDegrees")] public double? PhaseDegrees { get; internal set; }
        [DataMember(Name = "nature")] public string Nature { get; internal set; }
    }

    [DataContract]
    public sealed class AcPowerReport
    {
        [DataMember(Name = "branches")] public List<AcBranchPower> Branches { get; internal set; }
        [DataMember(Name = "frequencyHz")] public double? FrequencyHz { get; internal set; }
        [DataMember(Name = "windowStartSeconds")] public double WindowStartSeconds { get; internal set; }
        [DataMember(Name = "windowEndSeconds")] public double WindowEndSeconds { get; internal set; }
        [DataMember(Name = "absorbedActiveWatts")] public double AbsorbedActiveWatts { get; internal set; }
        [DataMember(Name = "suppliedActiveWatts")] public double SuppliedActiveWatts { get; internal set; }
        [DataMember(Name = "complete")] public bool Complete { get; internal set; }
        [DataMember(Name = "solver")] public string Solver { get; internal set; }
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
                var skip = part.Kind == Circuit.LogicInverter || Circuit.IsMultiTerminal(part.Kind);
                var voltage = skip ? (double?)null :
                    First(SimulationProbes.Difference(result, part.Positive, part.Negative));
                var current = skip ? (double?)null : First(SimulationProbes.Current(result, part));
                var power = voltage * current;
                branches.Add(new BranchPower { Part = part.Designator, Kind = part.Kind, Volts = voltage, Amps = current,
                    Watts = power.HasValue && Circuit.Finite(power.Value) ? power : null });
            }
            return new PowerReport { Branches = branches, Solver = result.Solver,
                AbsorbedWatts = branches.Where(row => row.Watts > 0).Sum(row => row.Watts.Value),
                SuppliedWatts = -branches.Where(row => row.Watts < 0).Sum(row => row.Watts.Value),
                Complete = branches.All(row => row.Watts.HasValue) };
        }

        /// <summary>
        /// Calculates steady-state AC RMS voltage/current, active power (P), reactive power (Q),
        /// apparent power (S), power factor (cos phi) and voltage-minus-current phase angle (phi)
        /// from a real ngspice transient simulation over complete steady-state cycles.
        /// </summary>
        public static AcPowerReport CalculateAc(Project project, ISolver solver)
        {
            Circuit.Validate(project, true);
            var result = solver.Run(project, "tran");
            if (result == null || result.Analysis != "tran" || result.Time == null || result.Time.Count < 4)
                throw new InvalidDataException("交流功率分析需要有效的瞬态仿真结果。");
            var parts = Devices.Expand(project);
            var sineSource = parts.FirstOrDefault(part => part.Kind == Circuit.Sine);
            double? freq = sineSource != null ? (double?)sineSource.EffectiveFrequencyHz : null;

            var end = result.Time[result.Time.Count - 1];
            var start = result.Time[0];
            if (!freq.HasValue)
            {
                foreach (var part in parts)
                {
                    var probe = SimulationProbes.Difference(result, part.Positive, part.Negative);
                    var stats = SignalMetrics.Analyze(result.Time, probe);
                    if (Circuit.Finite(stats.FrequencyHz) && stats.FrequencyHz > 0)
                    {
                        freq = stats.FrequencyHz;
                        break;
                    }
                }
            }
            var windowStart = start;
            if (freq.HasValue && freq.Value > 0)
            {
                var period = 1.0 / freq.Value;
                var totalSpan = end - start;
                var cycles = totalSpan >= 2.0 * period ? 2.0 : totalSpan >= period ? 1.0 : 0.0;
                if (cycles >= 1.0) windowStart = Math.Max(start, end - cycles * period);
            }
            else if (end > start)
            {
                windowStart = start + (end - start) * 0.5;
            }

            var referencePart = sineSource ?? parts.FirstOrDefault(part => Circuit.Prefix(part.Kind) == "V") ?? parts.FirstOrDefault();
            var referenceVoltage = referencePart == null || referencePart.Kind == Circuit.LogicInverter
                ? null
                : SimulationProbes.Difference(result, referencePart.Positive, referencePart.Negative);
            var referenceOffset = referencePart != null && referencePart.Kind == Circuit.Sine ? referencePart.PhaseDegrees : 0.0;

            var branches = new List<AcBranchPower>();
            foreach (var part in parts)
            {
                if (part.Kind == Circuit.LogicInverter || Circuit.IsMultiTerminal(part.Kind))
                {
                    branches.Add(new AcBranchPower { Part = part.Designator, Kind = part.Kind,
                        Nature = Circuit.IsMultiTerminal(part.Kind) ? "多端器件" : "行为模型" });
                    continue;
                }
                var voltage = SimulationProbes.Difference(result, part.Positive, part.Negative);
                var current = SimulationProbes.Current(result, part);
                var uStats = SignalMetrics.Analyze(result.Time, voltage, windowStart, end);
                var iStats = SignalMetrics.Analyze(result.Time, current, windowStart, end);
                var uRms = uStats.Samples > 0 && Circuit.Finite(uStats.Rms) ? (double?)uStats.Rms : null;
                var iRms = iStats.Samples > 0 && Circuit.Finite(iStats.Rms) ? (double?)iStats.Rms : null;
                var pVal = SignalMetrics.ActivePower(result.Time, voltage, current, windowStart, end);
                var active = Circuit.Finite(pVal) ? (double?)pVal : null;
                var apparent = uRms.HasValue && iRms.HasValue ? (double?)(uRms.Value * iRms.Value) : null;

                // Common-reference phasor angles (relative to reference voltage source's phase).
                double? uPhase = null;
                double? iPhase = null;
                if (referenceVoltage != null)
                {
                    var relU = part == referencePart ? 0.0
                        : SignalMetrics.PhaseDifferenceDegrees(result.Time, referenceVoltage, voltage, windowStart, end, freq);
                    if (Circuit.Finite(relU)) uPhase = WrapDegrees(relU + referenceOffset);
                    var relI = SignalMetrics.PhaseDifferenceDegrees(result.Time, referenceVoltage, current, windowStart, end, freq);
                    if (Circuit.Finite(relI)) iPhase = WrapDegrees(relI + referenceOffset);
                }

                // Convention: phi = phase(u) - phase(i). Positive phi => voltage leads current (inductive/lagging).
                var rawPhase = SignalMetrics.PhaseDifferenceDegrees(result.Time, current, voltage, windowStart, end, freq);
                var phase = Circuit.Finite(rawPhase) ? (double?)rawPhase : null;
                double? pf = null;
                double? reactive = null;
                var nature = "—";
                if (active.HasValue && apparent.HasValue && apparent.Value > 1e-15)
                {
                    pf = Math.Max(-1.0, Math.Min(1.0, active.Value / apparent.Value));
                    var qMag = Math.Sqrt(Math.Max(0.0, apparent.Value * apparent.Value - active.Value * active.Value));
                    if (phase.HasValue)
                    {
                        var sign = Math.Abs(phase.Value) < 0.5 ? 0.0 : Math.Sin(phase.Value * Math.PI / 180.0) >= 0 ? 1.0 : -1.0;
                        reactive = sign * qMag;
                    }
                    var isSource = Circuit.Prefix(part.Kind) == "V" || part.Kind == Circuit.CurrentSource;
                    if (active.Value < -Math.Max(1e-9, apparent.Value * 0.01) || (isSource && active.Value < -1e-9))
                        nature = "电源输出";
                    else if (!phase.HasValue || Math.Abs(phase.Value) < 1.0) nature = "纯阻性";
                    else nature = phase.Value > 0 ? "感性（电流滞后）" : "容性（电流超前）";
                }
                branches.Add(new AcBranchPower
                {
                    Part = part.Designator,
                    Kind = part.Kind,
                    VoltageRms = uRms,
                    VoltagePhaseDegrees = uPhase,
                    CurrentRms = iRms,
                    CurrentPhaseDegrees = iPhase,
                    ActiveWatts = active,
                    ReactiveVar = reactive,
                    ApparentVA = apparent,
                    PowerFactor = pf,
                    PhaseDegrees = phase,
                    Nature = nature
                });
            }

            return new AcPowerReport
            {
                Branches = branches,
                FrequencyHz = freq,
                WindowStartSeconds = windowStart,
                WindowEndSeconds = end,
                AbsorbedActiveWatts = branches.Where(row => row.ActiveWatts > 0).Sum(row => row.ActiveWatts.Value),
                SuppliedActiveWatts = -branches.Where(row => row.ActiveWatts < 0).Sum(row => row.ActiveWatts.Value),
                Complete = branches.All(row => row.ActiveWatts.HasValue),
                Solver = result.Solver
            };
        }

        private static double WrapDegrees(double degrees)
        {
            while (degrees <= -180.0) degrees += 360.0;
            while (degrees > 180.0) degrees -= 360.0;
            return degrees;
        }

        private static double? First(Signal signal)
        {
            return signal == null || signal.Values == null || signal.Values.Count == 0 || !Circuit.Finite(signal.Values[0])
                ? (double?)null : signal.Values[0];
        }
    }
}
