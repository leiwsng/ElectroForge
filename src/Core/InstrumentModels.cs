using System;
using System.Collections.Generic;
using System.Linq;

namespace ElectroForge.Core
{
    /// <summary>
    /// Electrical model of the virtual meters. A voltmeter is a 10 MΩ resistor placed in
    /// parallel with the circuit; an ammeter is a 100 mΩ shunt placed in series. Both are
    /// appended to the real ngspice deck, so readings include their own loading and are
    /// resolved by the same solver as the circuit.
    /// </summary>
    public static class InstrumentModels
    {
        public const double VoltmeterInputOhms = 1e7;
        public const double AmmeterShuntOhms = 0.1;
        public const string VoltmeterLabel = "10 MΩ";
        public const string AmmeterLabel = "100 mΩ";

        public static double ShuntOhms(string kind)
        {
            return kind == SchematicInstrument.Ammeter ? AmmeterShuntOhms : VoltmeterInputOhms;
        }

        /// <summary>Stable SPICE designator of the instrument's parasitic element.</summary>
        public static string ShuntDesignator(Project project, SchematicInstrument instrument)
        {
            var instruments = project.Oscilloscopes ?? new List<SchematicInstrument>();
            var index = instruments.Where(item => item.EffectiveKind == instrument.EffectiveKind)
                .TakeWhile(item => !string.Equals(item.Id, instrument.Id, StringComparison.OrdinalIgnoreCase)).Count() + 1;
            var prefix = instrument.EffectiveKind == SchematicInstrument.Ammeter ? "RAM" : "RVM";
            var name = prefix + index;
            while (project.Parts.Any(part => string.Equals(part.Designator, name, StringComparison.OrdinalIgnoreCase)))
                name += "_";
            return name;
        }

        /// <summary>Shunt part for one instrument, or null for scopes and unwired meters.</summary>
        public static Part Shunt(Project project, SchematicInstrument instrument)
        {
            if (instrument == null || instrument.IsScope) return null;
            var nets = SchematicConnections.Resolve(project);
            var positive = nets[new SchematicTerminal(instrument.Id, 0)];
            var negative = nets[new SchematicTerminal(instrument.Id, 1)];
            var circuit = SchematicConnections.CircuitNets(project);
            if (!circuit.Contains(positive) || !circuit.Contains(negative) || positive == negative) return null;
            return new Part { Id = instrument.Id, Kind = Circuit.Resistor, Designator = ShuntDesignator(project, instrument),
                Positive = positive, Negative = negative, Value = ShuntOhms(instrument.EffectiveKind) };
        }

        /// <summary>All meter shunts that must be appended to the ngspice deck.</summary>
        public static List<Part> Electrical(Project project)
        {
            var parts = new List<Part>();
            foreach (var instrument in project.Oscilloscopes ?? new List<SchematicInstrument>())
            {
                var shunt = Shunt(project, instrument);
                if (shunt != null) parts.Add(shunt);
            }
            return parts;
        }

        /// <summary>
        /// Reads a meter. Positive direction: V+ → V− for the voltmeter and I+ → I− for the
        /// ammeter, i.e. the current that flows into I+ and leaves I− through the instrument.
        /// </summary>
        public static bool TryRead(Project project, Simulation result, SchematicInstrument instrument,
            out Signal signal, out string target, out string note)
        {
            signal = null;
            note = null;
            if (instrument == null || instrument.IsScope)
            {
                target = "该仪器不是表计";
                return false;
            }
            var nets = SchematicConnections.Resolve(project);
            var positive = nets[new SchematicTerminal(instrument.Id, 0)];
            var negative = nets[new SchematicTerminal(instrument.Id, 1)];
            var circuit = SchematicConnections.CircuitNets(project);
            var wired = circuit.Contains(positive) && circuit.Contains(negative);
            if (!wired)
            {
                target = (instrument.EffectiveKind == SchematicInstrument.Ammeter ? "I+ 与 I−" : "V+ 与 V−") + " 未接到电路";
                return false;
            }
            if (positive == negative)
            {
                target = "V(" + positive + ") · 两端同网";
                note = instrument.EffectiveKind == SchematicInstrument.Ammeter
                    ? "电流表两端接在同一网络，相当于短接表计，读数按 0 处理。"
                    : "电压表两端接在同一网络，测得 0 V。";
                return false;
            }
            if (instrument.EffectiveKind == SchematicInstrument.Voltmeter)
            {
                target = "V(" + positive + ") − V(" + negative + ")";
                if (result != null) signal = SimulationProbes.Difference(result, positive, negative);
                note = "并联 10 MΩ · 正端 V+ 相对 V−";
                return signal != null;
            }
            target = "I(" + positive + " → " + negative + ")";
            var shunt = Shunt(project, instrument);
            if (shunt != null && result != null) signal = SimulationProbes.Current(result, shunt);
            note = "串联 100 mΩ 采样 · 正方向 I+ → I−";
            return signal != null;
        }
    }
}
