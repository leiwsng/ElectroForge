using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ElectroForge.Core
{
    public static class SimulationProbes
    {
        public static Signal Measure(Project project, Simulation result, string kind, string positive, string negative, string target)
        {
            switch (kind)
            {
                case "voltage": return Voltage(result, positive);
                case "difference": return Difference(result, positive, negative);
                case "speed":
                case "torque":
                case "travel":
                case "velocity":
                    if (string.IsNullOrWhiteSpace(target)) throw new InvalidDataException("请指定展开后的电机位号。");
                    return result.Signals.Find(signal => signal.Name == MotorModel.SignalName(kind, target));
                case "current":
                    var part = Devices.Expand(project).Find(item =>
                        string.Equals(item.Designator, target, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(item.Id, target, StringComparison.OrdinalIgnoreCase));
                    if (part == null) throw new InvalidDataException("找不到测量元件：" + target);
                    return Current(result, part);
                default: throw new InvalidDataException("未知测量类型：" + kind);
            }
        }

        public static double ReadValue(Simulation result, Signal signal, double? timeSeconds = null)
        {
            if (signal == null || signal.Values == null || signal.Values.Count == 0)
                throw new InvalidDataException("仿真结果缺少可读的探针信号。");
            if (result.Analysis == "op" && !timeSeconds.HasValue) return signal.Values[0];
            var time = result.Time;
            if (result.Analysis != "tran" || !timeSeconds.HasValue || !Circuit.Finite(timeSeconds.Value) ||
                time == null || time.Count == 0 || time.Count != signal.Values.Count ||
                timeSeconds.Value < time[0] || timeSeconds.Value > time[time.Count - 1])
                throw new InvalidDataException("测量时间超出瞬态结果的采样范围：" + signal.Name);
            var index = time.BinarySearch(timeSeconds.Value);
            if (index >= 0) return signal.Values[index];
            var next = ~index;
            var fraction = (timeSeconds.Value - time[next - 1]) / (time[next] - time[next - 1]);
            return signal.Values[next - 1] + fraction * (signal.Values[next] - signal.Values[next - 1]);
        }

        public static Signal Voltage(Simulation result, string node)
        {
            node = Circuit.Net(node);
            var name = "v(" + node + ")";
            if (node != "0") return Find(result, name, "V");
            var sample = result.Signals.FirstOrDefault();
            if (sample == null) return null;
            var zero = Enumerable.Repeat(0d, sample.Values.Count).ToList();
            return new Signal { Name = name, Unit = "V", Values = zero,
                Real = sample.Real == null ? null : new List<double>(zero),
                Imaginary = sample.Imaginary == null ? null : new List<double>(zero) };
        }

        public static Signal Difference(Simulation result, string positive, string negative)
        {
            var a = Voltage(result, positive);
            var b = Voltage(result, negative);
            if (a == null || b == null || a.Values.Count != b.Values.Count) return null;
            if (result.Analysis == "ac")
            {
                if (a.Real == null || b.Real == null) return null;
                var difference = Phasor(a.Name + " − " + b.Name, "V");
                for (var i = 0; i < a.Values.Count; i++)
                    difference.AddPhasor(a.Real[i] - b.Real[i], a.Imaginary[i] - b.Imaginary[i]);
                return difference;
            }
            return new Signal { Name = a.Name + " − " + b.Name, Unit = "V",
                Values = a.Values.Zip(b.Values, (high, low) => high - low).ToList() };
        }

        public static Signal Current(Simulation result, Part part)
        {
            var name = "i(" + part.Designator + ")";
            var measured = Find(result, name, "A");
            if (result.Analysis == "ac" && measured == null) return AcCurrent(result, part, name);
            if (measured != null || part.Kind != Circuit.Resistor) return measured;
            var drop = Difference(result, part.Positive, part.Negative);
            if (drop == null) return null;
            return new Signal { Name = name, Unit = "A", Values = drop.Values.Select(value => value / part.Value).ToList() };
        }

        private static Signal AcCurrent(Simulation result, Part part, string name)
        {
            if (part.Kind != Circuit.Resistor && !Circuit.IsCapacitor(part.Kind) && part.Kind != Circuit.Inductor) return null;
            var drop = Difference(result, part.Positive, part.Negative);
            if (drop == null) return null;
            var current = Phasor(name.ToLowerInvariant(), "A");
            for (var i = 0; i < drop.Values.Count; i++)
            {
                var omega = 2 * Math.PI * result.FrequencyHz[i];
                if (part.Kind == Circuit.Resistor)
                    current.AddPhasor(drop.Real[i] / part.Value, drop.Imaginary[i] / part.Value);
                else
                {
                    var susceptance = Circuit.IsCapacitor(part.Kind) ? omega * part.Value : -1 / (omega * part.Value);
                    current.AddPhasor(-drop.Imaginary[i] * susceptance, drop.Real[i] * susceptance);
                }
            }
            return current;
        }

        private static Signal Phasor(string name, string unit)
        {
            return new Signal { Name = name, Unit = unit, Values = new List<double>(),
                Real = new List<double>(), Imaginary = new List<double>() };
        }

        private static Signal Find(Simulation result, string name, string unit)
        {
            return result.Signals.Find(item => item.Unit == unit &&
                string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }
}
