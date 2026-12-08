using System;
using System.IO;
using System.Linq;
using System.Text;

namespace ElectroForge.Core
{
    public static class MotorModel
    {
        public const double DefaultDamping = 0.0001;
        public const double WindingResistance = 4;
        public const double WindingInductance = 0.005;
        public const double RotorInertia = 0.00002;
        public const double TorqueConstant = 0.025;
        public const string Note = "通用有刷直流电机：4 Ω、5 mH、2×10⁻⁵ kg·m²、0.025 N·m/A 与 0.025 V·s/rad。";
        public const string DriveNote = "线性传动采用理想减速器和固定半径滚筒，负载质量参与动力学。卷扬机包含重力；无制动、限位或碰撞模型。";

        public static bool HasLinearMotion(string kind) { return kind == Circuit.Conveyor || kind == Circuit.Hoist; }
        public static bool IsMotor(string kind) { return kind == Circuit.DcMotor || HasLinearMotion(kind); }
        public static int GearRatio(string kind) { return kind == Circuit.Hoist ? 25 : 12; }
        public static double DrumRadius(string kind) { return kind == Circuit.Hoist ? 0.035 : 0.030; }
        private static double TravelPerRadian(string kind) { return DrumRadius(kind) / GearRatio(kind); }

        internal static string InstanceValue(Part motor)
        {
            var linear = HasLinearMotion(motor.Kind);
            var lever = linear ? TravelPerRadian(motor.Kind) : 0;
            var inertia = RotorInertia + (linear ? motor.Value * lever * lever : 0);
            var gravity = motor.Kind == Circuit.Hoist ? motor.Value * 9.80665 * lever : 0;
            return "ef_dc_motor damping=" + Circuit.Number(linear ? DefaultDamping : motor.Value) +
                " inertia=" + Circuit.Number(inertia) + " loadtorque=" + Circuit.Number(gravity);
        }

        internal static void WriteDefinition(StringBuilder deck)
        {
            var k = Circuit.Number(TorqueConstant);
            deck.AppendLine(".subckt ef_dc_motor p n params: damping=0.0001 inertia=0.00002 loadtorque=0");
            deck.AppendLine("Vsense p winding 0");
            deck.AppendLine("Rw winding coil " + Circuit.Number(WindingResistance));
            deck.AppendLine("Lw coil emf " + Circuit.Number(WindingInductance));
            deck.AppendLine("Eback emf n speed 0 " + k);
            deck.AppendLine("Fdrive 0 speed Vsense " + k);
            deck.AppendLine("Crotor speed 0 {inertia}");
            deck.AppendLine("Rdamping speed 0 {1/damping}");
            deck.AppendLine("Iload speed 0 DC {loadtorque}");
            deck.AppendLine("Fread 0 amps Vsense 1");
            deck.AppendLine("Rread amps 0 1");
            deck.AppendLine(".ends ef_dc_motor");
        }

        public static string SignalName(string quantity, string designator)
        {
            switch (quantity)
            {
                case "speed": return "rpm(" + designator.ToLowerInvariant() + ")";
                case "torque": return "torque(" + designator.ToLowerInvariant() + ")";
                case "current": return "i(" + designator.ToLowerInvariant() + ")";
                case "travel": return "travel(" + designator.ToLowerInvariant() + ")";
                case "velocity": return "velocity(" + designator.ToLowerInvariant() + ")";
                default: throw new ArgumentException("未知的机电测量。");
            }
        }

        internal static void ReadSignals(Simulation simulation, Part motor)
        {
            var instance = motor.Designator.ToLowerInvariant();
            var speed = simulation.Signals.Find(signal => signal.Name == "v(" + instance + ".speed)");
            var amps = simulation.Signals.Find(signal => signal.Name == "v(" + instance + ".amps)");
            if (speed == null || amps == null) throw new InvalidDataException("求解结果缺少电机状态：" + motor.Designator);
            simulation.Signals.Remove(speed);
            simulation.Signals.Remove(amps);
            foreach (var suffix in new[] { ".winding", ".coil", ".emf" })
                simulation.Signals.RemoveAll(signal => signal.Name == "v(" + instance + suffix + ")");
            simulation.Signals.RemoveAll(signal => signal.Name == "i(v." + instance + ".vsense)" ||
                signal.Name == "i(e." + instance + ".eback)" || signal.Name == "i(l." + instance + ".lw)");
            simulation.Signals.Add(Scale(speed, SignalName("speed", instance), "rpm", 60 / (2 * Math.PI)));
            simulation.Signals.Add(Scale(amps, SignalName("current", instance), "A", 1));
            simulation.Signals.Add(Scale(amps, SignalName("torque", instance), "N·m", TorqueConstant));
            if (!HasLinearMotion(motor.Kind)) return;
            var velocity = Scale(speed, SignalName("velocity", instance), "m/s", TravelPerRadian(motor.Kind));
            simulation.Signals.Add(velocity);
            if (simulation.Analysis == "tran")
            {
                var travel = new Signal { Name = SignalName("travel", instance), Unit = "m",
                    Values = Integrate(simulation.Time, velocity.Values) };
                simulation.Signals.Add(travel);
            }
        }

        private static System.Collections.Generic.List<double> Integrate(System.Collections.Generic.List<double> time,
            System.Collections.Generic.List<double> velocity)
        {
            var result = new System.Collections.Generic.List<double>(time.Count) { 0 };
            for (var i = 1; i < time.Count; i++)
                result.Add(result[i - 1] + (velocity[i - 1] + velocity[i]) * (time[i] - time[i - 1]) / 2);
            return result;
        }

        private static Signal Scale(Signal source, string name, string unit, double multiplier)
        {
            return new Signal { Name = name, Unit = unit, Values = source.Values.Select(value => value * multiplier).ToList(),
                Real = source.Real == null ? null : source.Real.Select(value => value * multiplier).ToList(),
                Imaginary = source.Imaginary == null ? null : source.Imaginary.Select(value => value * multiplier).ToList() };
        }
    }
}
