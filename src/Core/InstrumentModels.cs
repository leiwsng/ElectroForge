using System;
using System.Collections.Generic;
using System.Linq;

namespace ElectroForge.Core
{
    public sealed class WattmeterReading
    {
        public double ActivePowerWatts { get; internal set; }
        public double ApparentPowerVA { get; internal set; }
        public double ReactivePowerVar { get; internal set; }
        public double PowerFactor { get; internal set; }
        public double Voltage { get; internal set; }
        public double Current { get; internal set; }
        public bool IsAc { get; internal set; }
    }

    public sealed class BodeReading
    {
        public List<double> FrequencyHz { get; internal set; }
        public Signal MagnitudeDb { get; internal set; }
        public Signal PhaseDegrees { get; internal set; }
        public double PeakGainDb { get; internal set; }
        public double CutoffFrequencyHz { get; internal set; }
        public double LowFrequencyGainDb { get; internal set; }
    }

    /// <summary>
    /// Electrical model of virtual instruments appended directly to the real ngspice deck.
    /// Voltmeters and DMM voltage mode use 10 MΩ parallel loads; ammeters, DMM current mode
    /// and wattmeter current channels use 100 mΩ shunts; DMM ohm mode injects a 1 mA DC test
    /// current with 10 MΩ guard; function generators inject real SPICE voltage sources.
    /// </summary>
    public static class InstrumentModels
    {
        public const double VoltmeterInputOhms = 1e7;
        public const double AmmeterShuntOhms = 0.1;
        public const double OhmTestCurrentAmps = 0.001;
        public const string VoltmeterLabel = "10 MΩ";
        public const string AmmeterLabel = "100 mΩ";

        public static double ShuntOhms(string kind)
        {
            return kind == SchematicInstrument.Ammeter ? AmmeterShuntOhms : VoltmeterInputOhms;
        }

        private static string UniqueDesignator(Project project, string prefix, SchematicInstrument instrument)
        {
            var instruments = project.Oscilloscopes ?? new List<SchematicInstrument>();
            var index = instruments.Where(item => item.EffectiveKind == instrument.EffectiveKind)
                .TakeWhile(item => !string.Equals(item.Id, instrument.Id, StringComparison.OrdinalIgnoreCase)).Count() + 1;
            var name = prefix + index;
            while (project.Parts.Any(part => string.Equals(part.Designator, name, StringComparison.OrdinalIgnoreCase)))
                name += "_";
            return name;
        }

        /// <summary>Stable SPICE designator of the instrument's parasitic element.</summary>
        public static string ShuntDesignator(Project project, SchematicInstrument instrument)
        {
            var kind = instrument.EffectiveKind;
            var prefix = kind == SchematicInstrument.Ammeter ? "RAM" :
                kind == SchematicInstrument.Multimeter ? "RDMM" :
                kind == SchematicInstrument.Wattmeter ? "RWI" : "RVM";
            return UniqueDesignator(project, prefix, instrument);
        }

        public static string GeneratorDesignator(Project project, SchematicInstrument instrument)
        {
            return UniqueDesignator(project, "VFG", instrument);
        }

        public static string OhmSourceDesignator(Project project, SchematicInstrument instrument)
        {
            return UniqueDesignator(project, "IDMM", instrument);
        }

        public static string WattmeterVoltageDesignator(Project project, SchematicInstrument instrument)
        {
            return UniqueDesignator(project, "RWV", instrument);
        }

        /// <summary>Shunt part for one voltmeter/ammeter/multimeter/wattmeter current channel.</summary>
        public static Part Shunt(Project project, SchematicInstrument instrument)
        {
            if (instrument == null) return null;
            var kind = instrument.EffectiveKind;
            if (kind == SchematicInstrument.Voltmeter || kind == SchematicInstrument.Ammeter)
            {
                string positive, negative;
                if (!SchematicConnections.TryGetTerminalPair(project, instrument.Id, 0, 1, false, out positive, out negative) ||
                    positive == negative) return null;
                return new Part { Id = instrument.Id, Kind = Circuit.Resistor, Designator = ShuntDesignator(project, instrument),
                    Positive = positive, Negative = negative, Value = ShuntOhms(kind) };
            }
            if (kind == SchematicInstrument.Multimeter)
            {
                string positive, negative;
                if (!SchematicConnections.TryGetTerminalPair(project, instrument.Id, 0, 1, false, out positive, out negative) ||
                    positive == negative) return null;
                var mode = instrument.EffectiveMeterMode;
                var ohms = mode == SchematicInstrument.ModeDcI || mode == SchematicInstrument.ModeAcI
                    ? AmmeterShuntOhms : VoltmeterInputOhms;
                return new Part { Id = instrument.Id, Kind = Circuit.Resistor, Designator = ShuntDesignator(project, instrument),
                    Positive = positive, Negative = negative, Value = ohms };
            }
            if (kind == SchematicInstrument.Wattmeter)
            {
                string ip, ineg;
                if (!SchematicConnections.TryGetTerminalPair(project, instrument.Id, 2, 3, false, out ip, out ineg) ||
                    ip == ineg) return null;
                return new Part { Id = instrument.Id, Kind = Circuit.Resistor, Designator = ShuntDesignator(project, instrument),
                    Positive = ip, Negative = ineg, Value = AmmeterShuntOhms };
            }
            return null;
        }

        /// <summary>Function generator voltage source part, or null if not wired to distinct nets.</summary>
        public static Part GeneratorSource(Project project, SchematicInstrument instrument)
        {
            if (instrument == null || instrument.EffectiveKind != SchematicInstrument.FunctionGenerator) return null;
            string positive, negative;
            if (!SchematicConnections.TryGetTerminalPair(project, instrument.Id, 0, 1, true, out positive, out negative) ||
                positive == negative) return null;
            return new Part
            {
                Id = instrument.Id,
                Kind = Circuit.Sine,
                Designator = GeneratorDesignator(project, instrument),
                Positive = positive,
                Negative = negative,
                Value = instrument.EffectiveAmplitude,
                FrequencyHz = instrument.EffectiveFrequencyHz
            };
        }

        /// <summary>Formats the SPICE value expression for a function generator source.</summary>
        public static string FormatGeneratorExpression(SchematicInstrument instrument, string analysis)
        {
            var amp = instrument.EffectiveAmplitude;
            var freq = instrument.EffectiveFrequencyHz;
            var offset = instrument.OffsetVolts;
            var duty = instrument.EffectiveDutyPercent / 100.0;
            if (analysis == "op" || analysis == "ac") return "DC " + Circuit.Number(offset);
            var wave = instrument.EffectiveWaveform;
            if (wave == SchematicInstrument.WaveSine)
                return "SIN(" + Circuit.Number(offset) + " " + Circuit.Number(amp) + " " + Circuit.Number(freq) + " 0 0 0)";
            var period = 1.0 / freq;
            var low = offset - amp;
            var high = offset + amp;
            if (wave == SchematicInstrument.WaveSquare)
            {
                var edge = Math.Max(1e-12, period * 0.005);
                var pw = Math.Max(1e-12, period * duty - edge);
                return "PULSE(" + Circuit.Number(low) + " " + Circuit.Number(high) + " 0 " +
                    Circuit.Number(edge) + " " + Circuit.Number(edge) + " " +
                    Circuit.Number(pw) + " " + Circuit.Number(period) + ")";
            }
            var tr = Math.Max(1e-12, period * duty);
            var tf = Math.Max(1e-12, period - tr);
            return "PULSE(" + Circuit.Number(low) + " " + Circuit.Number(high) + " 0 " +
                Circuit.Number(tr) + " " + Circuit.Number(tf) + " 1e-12 " + Circuit.Number(period) + ")";
        }

        /// <summary>All instrument electrical elements (shunts, DMM ohm source, wattmeter sense, function generators) appended to ngspice.</summary>
        public static List<Part> Electrical(Project project)
        {
            var parts = new List<Part>();
            foreach (var instrument in project.Oscilloscopes ?? new List<SchematicInstrument>())
            {
                var kind = instrument.EffectiveKind;
                if (kind == SchematicInstrument.FunctionGenerator)
                {
                    var gen = GeneratorSource(project, instrument);
                    if (gen != null) parts.Add(gen);
                    continue;
                }
                var shunt = Shunt(project, instrument);
                if (shunt != null) parts.Add(shunt);
                if (kind == SchematicInstrument.Multimeter && instrument.EffectiveMeterMode == SchematicInstrument.ModeOhm && shunt != null)
                {
                    // Inject 1 mA from − to + internally so current leaves + into the DUT and returns to −.
                    parts.Add(new Part
                    {
                        Id = instrument.Id,
                        Kind = Circuit.CurrentSource,
                        Designator = OhmSourceDesignator(project, instrument),
                        Positive = shunt.Negative,
                        Negative = shunt.Positive,
                        Value = OhmTestCurrentAmps
                    });
                }
                if (kind == SchematicInstrument.Wattmeter)
                {
                    string vp, vn;
                    if (SchematicConnections.TryGetTerminalPair(project, instrument.Id, 0, 1, true, out vp, out vn) && vp != vn)
                        parts.Add(new Part
                        {
                            Id = instrument.Id,
                            Kind = Circuit.Resistor,
                            Designator = WattmeterVoltageDesignator(project, instrument),
                            Positive = vp,
                            Negative = vn,
                            Value = VoltmeterInputOhms
                        });
                }
            }
            return parts;
        }

        /// <summary>
        /// Reads a voltmeter or ammeter. Positive direction: V+ → V− for the voltmeter and I+ → I− for the
        /// ammeter, i.e. the current that flows into I+ and leaves I− through the instrument.
        /// </summary>
        public static bool TryRead(Project project, Simulation result, SchematicInstrument instrument,
            out Signal signal, out string target, out string note)
        {
            signal = null;
            note = null;
            if (instrument == null || (instrument.EffectiveKind != SchematicInstrument.Voltmeter &&
                instrument.EffectiveKind != SchematicInstrument.Ammeter))
            {
                target = "该仪器不是单功能表计";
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

        public static bool TryReadMultimeter(Project project, Simulation result, SchematicInstrument instrument,
            out double reading, out string unit, out string target, out string note, out WaveformStatistics stats)
        {
            reading = double.NaN;
            unit = "V";
            note = null;
            stats = null;
            if (instrument == null || instrument.EffectiveKind != SchematicInstrument.Multimeter)
            {
                target = "该仪器不是数字万用表";
                return false;
            }
            var mode = instrument.EffectiveMeterMode;
            string positive, negative;
            if (!SchematicConnections.TryGetTerminalPair(project, instrument.Id, 0, 1, false, out positive, out negative))
            {
                target = "+ 与 − 端子未接到电路";
                return false;
            }
            if (positive == negative)
            {
                target = "两端同网 (" + positive + ")";
                reading = 0;
                unit = mode == SchematicInstrument.ModeOhm ? "Ω" :
                    (mode == SchematicInstrument.ModeDcI || mode == SchematicInstrument.ModeAcI ? "A" : "V");
                note = "两表笔短接在同一网络";
                return result != null;
            }
            if (mode == SchematicInstrument.ModeDcV || mode == SchematicInstrument.ModeAcV)
            {
                unit = "V";
                target = "V(" + positive + ") − V(" + negative + ")";
                note = mode == SchematicInstrument.ModeAcV ? "交流电压有效值 · 并联 10 MΩ" : "直流电压 · 并联 10 MΩ";
                if (result == null) return false;
                var sig = SimulationProbes.Difference(result, positive, negative);
                if (sig == null) return false;
                if (mode == SchematicInstrument.ModeAcV && result.Analysis == "tran")
                {
                    stats = SignalMetrics.AnalyzeLastPeriods(result.Time, sig);
                    reading = stats.Rms;
                }
                else reading = SimulationProbes.ReadValue(result, sig);
                return Circuit.Finite(reading);
            }
            if (mode == SchematicInstrument.ModeDcI || mode == SchematicInstrument.ModeAcI)
            {
                unit = "A";
                target = "I(" + positive + " → " + negative + ")";
                note = mode == SchematicInstrument.ModeAcI ? "交流电流有效值 · 串联 100 mΩ" : "直流电流 · 串联 100 mΩ";
                if (result == null) return false;
                var shunt = Shunt(project, instrument);
                var sig = shunt == null ? null : SimulationProbes.Current(result, shunt);
                if (sig == null) return false;
                if (mode == SchematicInstrument.ModeAcI && result.Analysis == "tran")
                {
                    stats = SignalMetrics.AnalyzeLastPeriods(result.Time, sig);
                    reading = stats.Rms;
                }
                else reading = SimulationProbes.ReadValue(result, sig);
                return Circuit.Finite(reading);
            }
            unit = "Ω";
            target = "R(" + positive + " ↔ " + negative + ")";
            note = "1 mA 恒流测试（测电阻时请断电/无独立电源）";
            if (result == null) return false;
            var voltage = SimulationProbes.Difference(result, positive, negative);
            if (voltage == null) return false;
            var v = SimulationProbes.ReadValue(result, voltage);
            var rTotal = v / OhmTestCurrentAmps;
            if (!Circuit.Finite(rTotal) || rTotal < -1e-3)
            {
                note = "检测到有源电路干扰（电压为负），测电阻请先关闭被测回路电源";
                return false;
            }
            if (rTotal >= VoltmeterInputOhms * 0.99)
            {
                reading = double.PositiveInfinity;
                note = "开路或阻值超过 10 MΩ (OL)";
                return true;
            }
            var invDut = 1.0 / Math.Max(1e-12, rTotal) - 1.0 / VoltmeterInputOhms;
            reading = invDut <= 1e-12 ? double.PositiveInfinity : 1.0 / invDut;
            return true;
        }

        public static bool TryReadWattmeter(Project project, Simulation result, SchematicInstrument instrument,
            out WattmeterReading reading, out string target, out string note)
        {
            reading = null;
            note = null;
            if (instrument == null || instrument.EffectiveKind != SchematicInstrument.Wattmeter)
            {
                target = "该仪器不是功率表";
                return false;
            }
            string vp, vn, ip, ineg;
            var hasV = SchematicConnections.TryGetTerminalPair(project, instrument.Id, 0, 1, true, out vp, out vn);
            var hasI = SchematicConnections.TryGetTerminalPair(project, instrument.Id, 2, 3, false, out ip, out ineg);
            if (!hasV || !hasI)
            {
                target = (!hasV ? "电压端 V+/V− 未接" : "") + (!hasV && !hasI ? " · " : "") + (!hasI ? "电流端 I+/I− 未串接" : "");
                return false;
            }
            target = "V(" + vp + (vn == "0" ? ") − GND" : ") − V(" + vn + ")") + " × I(" + ip + " → " + ineg + ")";
            note = instrument.AcMode ? "交流有功/视在/无功功率（稳态周期积分）" : "直流功率 P = V · I（并联 10 MΩ / 串联 100 mΩ）";
            if (result == null) return false;
            if (ip == ineg)
            {
                reading = new WattmeterReading { IsAc = instrument.AcMode };
                note = "电流端 I+ 与 I− 短接在同一网络，电流与功率为 0";
                return true;
            }
            var shunt = Shunt(project, instrument);
            var vSig = SimulationProbes.Difference(result, vp, vn);
            var iSig = shunt == null ? null : SimulationProbes.Current(result, shunt);
            if (vSig == null || iSig == null) return false;
            if (!instrument.AcMode || result.Analysis != "tran")
            {
                var v = SimulationProbes.ReadValue(result, vSig);
                var i = SimulationProbes.ReadValue(result, iSig);
                var p = v * i;
                reading = new WattmeterReading
                {
                    Voltage = v,
                    Current = i,
                    ActivePowerWatts = p,
                    ApparentPowerVA = Math.Abs(p),
                    ReactivePowerVar = 0,
                    PowerFactor = Math.Abs(p) > 1e-18 ? Math.Sign(p) : 0,
                    IsAc = false
                };
                return true;
            }
            var time = result.Time;
            if (time == null || time.Count < 3 || vSig.Values.Count != time.Count || iSig.Values.Count != time.Count) return false;
            var vStats = SignalMetrics.AnalyzeLastPeriods(time, vSig);
            var iStats = SignalMetrics.AnalyzeLastPeriods(time, iSig);
            var start = time[0];
            if (Circuit.Finite(vStats.FrequencyHz) && vStats.FrequencyHz > 0)
            {
                var period = 1.0 / vStats.FrequencyHz;
                var total = time[time.Count - 1] - time[0];
                var cycles = Math.Floor(total / period);
                if (cycles >= 2) start = time[time.Count - 1] - Math.Min(cycles - 1, 4) * period;
            }
            double sumP = 0, sumV2 = 0, sumI2 = 0, span = 0;
            for (var k = 1; k < time.Count; k++)
            {
                if (time[k] <= start) continue;
                var dt = time[k] - Math.Max(time[k - 1], start);
                if (dt <= 0) continue;
                var p0 = vSig.Values[k - 1] * iSig.Values[k - 1];
                var p1 = vSig.Values[k] * iSig.Values[k];
                sumP += 0.5 * (p0 + p1) * dt;
                sumV2 += 0.5 * (vSig.Values[k - 1] * vSig.Values[k - 1] + vSig.Values[k] * vSig.Values[k]) * dt;
                sumI2 += 0.5 * (iSig.Values[k - 1] * iSig.Values[k - 1] + iSig.Values[k] * iSig.Values[k]) * dt;
                span += dt;
            }
            if (span <= 0) return false;
            var active = sumP / span;
            var vRms = Math.Sqrt(Math.Max(0, sumV2 / span));
            var iRms = Math.Sqrt(Math.Max(0, sumI2 / span));
            var apparent = vRms * iRms;
            var pf = apparent > 1e-18 ? Math.Max(-1, Math.Min(1, active / apparent)) : 0;
            var phase = SignalMetrics.PhaseDifferenceDegrees(time, vSig, iSig, start, null);
            var qMag = Math.Sqrt(Math.Max(0, apparent * apparent - active * active));
            var reactive = Circuit.Finite(phase) && phase > 0 ? -qMag : qMag;
            reading = new WattmeterReading
            {
                Voltage = vRms,
                Current = iRms,
                ActivePowerWatts = active,
                ApparentPowerVA = apparent,
                ReactivePowerVar = reactive,
                PowerFactor = pf,
                IsAc = true
            };
            return true;
        }

        public static bool TryReadBode(Project project, Simulation result, SchematicInstrument instrument,
            out BodeReading reading, out string target, out string note)
        {
            reading = null;
            note = null;
            if (instrument == null || instrument.EffectiveKind != SchematicInstrument.BodePlotter)
            {
                target = "该仪器不是波特图仪";
                return false;
            }
            string inP, inN, outP, outN;
            var hasIn = SchematicConnections.TryGetTerminalPair(project, instrument.Id, 0, 1, true, out inP, out inN);
            var hasOut = SchematicConnections.TryGetTerminalPair(project, instrument.Id, 2, 3, true, out outP, out outN);
            if (!hasIn || !hasOut)
            {
                target = (!hasIn ? "输入端 IN+ 未接" : "") + (!hasIn && !hasOut ? " · " : "") + (!hasOut ? "输出端 OUT+ 未接" : "");
                return false;
            }
            target = "H(f) = V(" + outP + (outN == "0" ? ")" : "−" + outN + ")") + " / V(" + inP + (inN == "0" ? ")" : "−" + inN + ")");
            note = "交流小信号扫频 · 传递函数增益 (dB) 与相位 (°)";
            if (result == null || result.Analysis != "ac" || result.FrequencyHz == null || result.FrequencyHz.Count < 2) return false;
            var vIn = SimulationProbes.Difference(result, inP, inN);
            var vOut = SimulationProbes.Difference(result, outP, outN);
            if (vIn == null || vOut == null || vIn.Real == null || vIn.Imaginary == null ||
                vOut.Real == null || vOut.Imaginary == null) return false;
            var count = result.FrequencyHz.Count;
            var db = new List<double>(count);
            var deg = new List<double>(count);
            var prevPhase = 0.0;
            for (var i = 0; i < count; i++)
            {
                var ar = vOut.Real[i]; var ai = vOut.Imaginary[i];
                var br = vIn.Real[i]; var bi = vIn.Imaginary[i];
                var denom = br * br + bi * bi;
                if (denom < 1e-30) { db.Add(-200); deg.Add(prevPhase); continue; }
                var hr = (ar * br + ai * bi) / denom;
                var hi = (ai * br - ar * bi) / denom;
                var mag = Math.Sqrt(hr * hr + hi * hi);
                db.Add(20.0 * Math.Log10(Math.Max(mag, 1e-10)));
                var ph = Math.Atan2(hi, hr) * 180.0 / Math.PI;
                if (i > 0)
                {
                    while (ph - prevPhase > 180) ph -= 360;
                    while (ph - prevPhase < -180) ph += 360;
                }
                prevPhase = ph;
                deg.Add(ph);
            }
            var peak = db.Max();
            var threshold = peak - 3.0;
            var cutoff = double.NaN;
            for (var i = 1; i < count; i++)
            {
                var a = db[i - 1] - threshold;
                var b = db[i] - threshold;
                if ((a >= 0 && b <= 0) || (a <= 0 && b >= 0))
                {
                    var f0 = result.FrequencyHz[i - 1];
                    var f1 = result.FrequencyHz[i];
                    var frac = Math.Abs(db[i] - db[i - 1]) < 1e-12 ? 0.5 : (threshold - db[i - 1]) / (db[i] - db[i - 1]);
                    cutoff = f0 * Math.Pow(f1 / f0, Math.Max(0, Math.Min(1, frac)));
                    break;
                }
            }
            reading = new BodeReading
            {
                FrequencyHz = result.FrequencyHz.ToList(),
                MagnitudeDb = new Signal { Name = "|H(f)|", Unit = "dB", Values = db },
                PhaseDegrees = new Signal { Name = "∠H(f)", Unit = "°", Values = deg },
                PeakGainDb = peak,
                LowFrequencyGainDb = db[0],
                CutoffFrequencyHz = cutoff
            };
            return true;
        }

        public static bool TryReadLogic(Project project, Simulation result, SchematicInstrument instrument,
            out LogicCapture capture, out string target, out string note)
        {
            capture = null;
            note = null;
            if (instrument == null || instrument.EffectiveKind != SchematicInstrument.LogicAnalyzer)
            {
                target = "该仪器不是逻辑分析仪";
                return false;
            }
            var nets = SchematicConnections.Resolve(project);
            var circuit = SchematicConnections.CircuitNets(project);
            var wired = new List<string>();
            var labels = new List<string>();
            for (var pin = 0; pin < 4; pin++)
            {
                var net = nets[new SchematicTerminal(instrument.Id, pin)];
                if (!circuit.Contains(net)) continue;
                labels.Add("D" + pin + "=" + net);
                if (!wired.Contains(net)) wired.Add(net);
            }
            if (wired.Count == 0)
            {
                target = "D0–D3 未接到电路";
                return false;
            }
            target = string.Join(" · ", labels);
            var vth = instrument.EffectiveThresholdVolts;
            note = "阈值 Vth = " + Circuit.Number(vth) + " V（高于阈值判为高电平 1，否则为 0）";
            if (result == null || result.Analysis != "tran") return false;
            capture = LogicCapture.FromTransient(result, wired, vth);
            return true;
        }
    }
}
