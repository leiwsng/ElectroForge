using System;
using System.Collections.Generic;

namespace ElectroForge.Core
{
    public sealed class WaveformStatistics
    {
        public double Minimum, Maximum, Mean, Rms, PeakToPeak, FrequencyHz;
        public int Samples;
        public string Note;
    }

    /// <summary>
    /// Measurement definitions used by the scope and meter panels. Values are computed from
    /// solved samples only; DC phasor results use magnitude/√2 for RMS and never invent a
    /// frequency. Frequency is counted between the first and last rising crossing of the mean.
    /// </summary>
    public static class SignalMetrics
    {
        public static WaveformStatistics Analyze(IList<double> time, Signal signal, double? fromSeconds = null, double? toSeconds = null)
        {
            var stats = new WaveformStatistics();
            if (time == null || signal == null || signal.Values == null || time.Count < 2 ||
                signal.Values.Count != time.Count)
            {
                stats.Note = "没有可统计的采样";
                return stats;
            }
            var start = Math.Max(time[0], fromSeconds ?? time[0]);
            var end = Math.Min(time[time.Count - 1], toSeconds ?? time[time.Count - 1]);
            if (end <= start) { stats.Note = "统计区间为空"; return stats; }
            var first = LowerBound(time, start);
            var last = LowerBound(time, end);
            if (last >= time.Count) last = time.Count - 1;
            var segStart = Math.Max(1, first);
            if (last < first && first == 0) { stats.Note = "统计区间采样不足"; return stats; }

            var sum = 0.0;
            var square = 0.0;
            var duration = 0.0;
            var count = 0;
            stats.Minimum = double.PositiveInfinity;
            stats.Maximum = double.NegativeInfinity;

            for (var index = segStart; index <= last; index++)
            {
                var t0 = time[index - 1];
                var t1 = time[index];
                if (t1 <= start) continue;
                if (t0 >= end) break;
                var v0 = signal.Values[index - 1];
                var v1 = signal.Values[index];
                if (!Circuit.Finite(v0) || !Circuit.Finite(v1)) { stats.Note = "采样含非有限值"; return stats; }
                var a = Math.Max(t0, start);
                var b = Math.Min(t1, end);
                var dt = b - a;
                if (dt <= 0) continue;
                var va = Lerp(t0, v0, t1, v1, a);
                var vb = Lerp(t0, v0, t1, v1, b);
                if (count == 0)
                {
                    stats.Minimum = Math.Min(stats.Minimum, va);
                    stats.Maximum = Math.Max(stats.Maximum, va);
                    count = 1;
                }
                stats.Minimum = Math.Min(stats.Minimum, vb);
                stats.Maximum = Math.Max(stats.Maximum, vb);
                count++;
                sum += (va + vb) * 0.5 * dt;
                square += (va * va + va * vb + vb * vb) * (dt / 3.0);
                duration += dt;
            }
            if (count < 2 || duration <= 0) { stats.Note = "统计区间采样不足"; return stats; }
            stats.Samples = count;
            stats.Mean = sum / duration;
            stats.Rms = Math.Sqrt(Math.Max(0, square / duration));
            stats.PeakToPeak = stats.Maximum - stats.Minimum;
            stats.FrequencyHz = Frequency(time, signal.Values, Math.Max(0, segStart - 1), last, stats.Mean);
            return stats;
        }

        /// <summary>RMS of the final N periods, used by the AC meter mode.</summary>
        public static WaveformStatistics AnalyzeLastPeriods(IList<double> time, Signal signal, int periods = 2)
        {
            var whole = Analyze(time, signal);
            if (!Circuit.Finite(whole.FrequencyHz) || whole.FrequencyHz <= 0 || time == null || time.Count < 4)
                return whole;
            var window = periods / whole.FrequencyHz;
            var end = time[time.Count - 1];
            var start = Math.Max(time[0], end - window);
            if (end - start < 0.5 / whole.FrequencyHz) return whole;
            return Analyze(time, signal, start, end);
        }

        public static WaveformStatistics FromPhasor(Signal signal)
        {
            var stats = new WaveformStatistics();
            if (signal == null || signal.Values == null || signal.Values.Count == 0) { stats.Note = "没有相量数据"; return stats; }
            var magnitude = signal.Values[0];
            stats.Rms = magnitude / Math.Sqrt(2);
            stats.Mean = 0;
            stats.Minimum = -magnitude;
            stats.Maximum = magnitude;
            stats.PeakToPeak = 2 * magnitude;
            stats.Samples = signal.Values.Count;
            stats.Note = "相量幅值 " + magnitude.ToString("G6") + " · 有效值 = 幅值/√2";
            return stats;
        }

        /// <summary>Rising crossings of the mean (falling back to falling crossings when boundary-aligned)
        /// give the fundamental period. Returns NaN when fewer than two crossings are present.</summary>
        private static double Frequency(IList<double> time, IList<double> values, int first, int last, double mean)
        {
            var rising = new List<double>();
            var falling = new List<double>();
            for (var index = first + 1; index <= last; index++)
            {
                var previous = values[index - 1] - mean;
                var current = values[index] - mean;
                if (previous <= 0 && current > 0)
                {
                    var span = current - previous;
                    rising.Add(span <= 0 ? time[index] : time[index - 1] + (time[index] - time[index - 1]) * (-previous / span));
                }
                else if (previous >= 0 && current < 0)
                {
                    var span = previous - current;
                    falling.Add(span <= 0 ? time[index] : time[index - 1] + (time[index] - time[index - 1]) * (previous / span));
                }
            }
            var crossings = rising.Count >= 2 ? rising : falling;
            if (crossings.Count < 2) return double.NaN;
            var period = (crossings[crossings.Count - 1] - crossings[0]) / (crossings.Count - 1);
            return period > 0 ? 1 / period : double.NaN;
        }

        /// <summary>
        /// Fundamental-frequency phase difference (target phase minus reference phase) in (-180°, +180°].
        /// Positive means target leads reference (超前); negative means target lags reference (滞后).
        /// Uses quadrature projection over complete fundamental cycles in the selected window.
        /// </summary>
        public static double PhaseDifferenceDegrees(IList<double> time, Signal reference, Signal target,
            double? fromSeconds = null, double? toSeconds = null, double? knownFrequencyHz = null)
        {
            if (time == null || reference == null || target == null ||
                reference.Values == null || target.Values == null ||
                time.Count < 4 || reference.Values.Count != time.Count || target.Values.Count != time.Count)
                return double.NaN;

            var start = fromSeconds ?? time[0];
            var end = toSeconds ?? time[time.Count - 1];
            if (end <= start) return double.NaN;

            var frequency = knownFrequencyHz.HasValue && Circuit.Finite(knownFrequencyHz.Value) && knownFrequencyHz.Value > 0
                ? knownFrequencyHz.Value
                : Analyze(time, reference, start, end).FrequencyHz;
            if (!Circuit.Finite(frequency) || frequency <= 0)
                frequency = Analyze(time, target, start, end).FrequencyHz;
            if (!Circuit.Finite(frequency) || frequency <= 0) return double.NaN;

            var period = 1.0 / frequency;
            var available = end - start;
            var cycles = Math.Floor(available / period);
            if (cycles < 1) return double.NaN;
            var windowStart = Math.Max(start, end - cycles * period);
            var first = LowerBound(time, windowStart);
            var last = LowerBound(time, end);
            if (last >= time.Count) last = time.Count - 1;
            if (last - first < 4) return double.NaN;

            var refMean = Analyze(time, reference, windowStart, end).Mean;
            var tgtMean = Analyze(time, target, windowStart, end).Mean;
            var omega = 2 * Math.PI * frequency;
            double refCos = 0, refSin = 0, tgtCos = 0, tgtSin = 0, duration = 0;

            for (var index = Math.Max(1, first); index <= last; index++)
            {
                var t0 = time[index - 1];
                var t1 = time[index];
                if (t1 <= windowStart) continue;
                if (t0 >= end) break;
                var a = Math.Max(t0, windowStart);
                var b = Math.Min(t1, end);
                var dt = b - a;
                if (dt <= 0) continue;
                var r0 = Lerp(t0, reference.Values[index - 1], t1, reference.Values[index], a) - refMean;
                var r1 = Lerp(t0, reference.Values[index - 1], t1, reference.Values[index], b) - refMean;
                var g0 = Lerp(t0, target.Values[index - 1], t1, target.Values[index], a) - tgtMean;
                var g1 = Lerp(t0, target.Values[index - 1], t1, target.Values[index], b) - tgtMean;
                if (!Circuit.Finite(r0) || !Circuit.Finite(r1) || !Circuit.Finite(g0) || !Circuit.Finite(g1))
                    return double.NaN;
                var c0 = Math.Cos(omega * a);
                var s0 = Math.Sin(omega * a);
                var c1 = Math.Cos(omega * b);
                var s1 = Math.Sin(omega * b);
                refCos += (r0 * c0 + r1 * c1) * 0.5 * dt;
                refSin += (r0 * s0 + r1 * s1) * 0.5 * dt;
                tgtCos += (g0 * c0 + g1 * c1) * 0.5 * dt;
                tgtSin += (g0 * s0 + g1 * s1) * 0.5 * dt;
                duration += dt;
            }
            if (duration <= 0) return double.NaN;
            var refAmp = Math.Sqrt(refCos * refCos + refSin * refSin) * 2 / duration;
            var tgtAmp = Math.Sqrt(tgtCos * tgtCos + tgtSin * tgtSin) * 2 / duration;
            if (refAmp <= 1e-12 || tgtAmp <= 1e-12) return double.NaN;

            var refPhase = Math.Atan2(refCos, refSin);
            var tgtPhase = Math.Atan2(tgtCos, tgtSin);
            var degrees = (tgtPhase - refPhase) * (180.0 / Math.PI);
            while (degrees <= -180.0) degrees += 360.0;
            while (degrees > 180.0) degrees -= 360.0;
            return degrees;
        }

        /// <summary>
        /// Average (active) power P = (1/T) * integral(u(t) * i(t) dt) over the given window.
        /// </summary>
        public static double ActivePower(IList<double> time, Signal voltage, Signal current,
            double? fromSeconds = null, double? toSeconds = null)
        {
            if (time == null || voltage == null || current == null ||
                voltage.Values == null || current.Values == null ||
                time.Count < 2 || voltage.Values.Count != time.Count || current.Values.Count != time.Count)
                return double.NaN;
            var start = Math.Max(time[0], fromSeconds ?? time[0]);
            var end = Math.Min(time[time.Count - 1], toSeconds ?? time[time.Count - 1]);
            if (end <= start) return double.NaN;
            var first = LowerBound(time, start);
            var last = LowerBound(time, end);
            if (last >= time.Count) last = time.Count - 1;

            double energy = 0, duration = 0;
            for (var index = Math.Max(1, first); index <= last; index++)
            {
                var t0 = time[index - 1];
                var t1 = time[index];
                if (t1 <= start) continue;
                if (t0 >= end) break;
                var a = Math.Max(t0, start);
                var b = Math.Min(t1, end);
                var dt = b - a;
                if (dt <= 0) continue;
                var ua = Lerp(t0, voltage.Values[index - 1], t1, voltage.Values[index], a);
                var ub = Lerp(t0, voltage.Values[index - 1], t1, voltage.Values[index], b);
                var ia = Lerp(t0, current.Values[index - 1], t1, current.Values[index], a);
                var ib = Lerp(t0, current.Values[index - 1], t1, current.Values[index], b);
                if (!Circuit.Finite(ua) || !Circuit.Finite(ub) || !Circuit.Finite(ia) || !Circuit.Finite(ib))
                    return double.NaN;
                energy += (ua * ia + 0.5 * (ua * ib + ub * ia) + ub * ib) * (dt / 3.0);
                duration += dt;
            }
            return duration > 0 ? energy / duration : double.NaN;
        }

        private static double Lerp(double t0, double v0, double t1, double v1, double t)
        {
            if (t <= t0 || t1 <= t0) return v0;
            if (t >= t1) return v1;
            return v0 + (v1 - v0) * ((t - t0) / (t1 - t0));
        }

        private static int LowerBound(IList<double> time, double value)
        {
            var low = 0;
            var high = time.Count - 1;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (time[middle] < value) low = middle + 1;
                else high = middle;
            }
            return low;
        }
    }
}
