using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class BenchmarkScenarioResult
    {
        [DataMember(Name = "name", Order = 1)] public string Name { get; set; }
        [DataMember(Name = "blockCount", Order = 2)] public int BlockCount { get; set; }
        [DataMember(Name = "steps", Order = 3)] public int Steps { get; set; }
        [DataMember(Name = "timestepSeconds", Order = 4)] public double TimestepSeconds { get; set; }
        [DataMember(Name = "totalWallMs", Order = 5)] public double TotalWallMs { get; set; }
        [DataMember(Name = "meanStepMs", Order = 6)] public double MeanStepMs { get; set; }
        [DataMember(Name = "p50StepMs", Order = 7)] public double P50StepMs { get; set; }
        [DataMember(Name = "p95StepMs", Order = 8)] public double P95StepMs { get; set; }
        [DataMember(Name = "p99StepMs", Order = 9)] public double P99StepMs { get; set; }
        [DataMember(Name = "physicsStepsPerSec", Order = 10)] public double PhysicsStepsPerSec { get; set; }
        [DataMember(Name = "realtimeMultiplier", Order = 11)] public double RealtimeMultiplier { get; set; }
        [DataMember(Name = "achievable60FpsHeadroomPct", Order = 12)] public double Achievable60FpsHeadroomPct { get; set; }
    }

    [DataContract]
    public sealed class CoSimBenchmarkReport
    {
        [DataMember(Name = "timestampUtc", Order = 1)] public string TimestampUtc { get; set; }
        [DataMember(Name = "mujocoVersion", Order = 2)] public string MuJoCoVersion { get; set; }
        [DataMember(Name = "processorCount", Order = 3)] public int ProcessorCount { get; set; }
        [DataMember(Name = "scenarios", Order = 4)] public List<BenchmarkScenarioResult> Scenarios { get; set; }
        [DataMember(Name = "ngspiceDcMeanMs", Order = 5)] public double NgspiceDcMeanMs { get; set; }
        [DataMember(Name = "ngspiceTranMeanMs", Order = 6)] public double NgspiceTranMeanMs { get; set; }
        [DataMember(Name = "ngspiceSyncMaxHz", Order = 7)] public double NgspiceSyncMaxHz { get; set; }
        [DataMember(Name = "workingSetMb", Order = 8)] public double WorkingSetMb { get; set; }
    }

    /// <summary>
    /// Measures real wall-clock stepping boundaries for MuJoCo 4.1.0 (2 ms step),
    /// real-time bidirectional electrical-mechanical + 3D sensor coupling, and ngspice 47 co-stepping.
    /// </summary>
    public static class CoSimBenchmark
    {
        public static CoSimBenchmarkReport Run(ISolver solver, int stepsPerScenario = 500)
        {
            var steps = Math.Max(50, Math.Min(5000, stepsPerScenario));
            var mj = MuJoCoRuntime.Probe();
            var report = new CoSimBenchmarkReport
            {
                TimestampUtc = DateTime.UtcNow.ToString("o"),
                MuJoCoVersion = mj.Available ? mj.VersionString : "UNAVAILABLE",
                ProcessorCount = Environment.ProcessorCount,
                Scenarios = new List<BenchmarkScenarioResult>()
            };

            if (mj.Available)
            {
                // 1. Standard 10-block DemoCar (coupled 2ms)
                var car = BlockAssembly.DemoCar();
                report.Scenarios.Add(MeasureCoupled("demo_car_10blk_coupled", car, steps));

                // 2. Closed-loop H-bridge + distance sensor + fuse + wall obstacle
                var cl = BuildClosedLoopBenchCar();
                report.Scenarios.Add(MeasureCoupled("closed_loop_sensor_hbridge_fuse", cl, steps));

                // 3. Multi-assembly: 2 independent vehicles with separate electrical domains & channels
                var dual = BuildDualCarBench();
                report.Scenarios.Add(MeasureCoupled("dual_independent_assemblies_20blk", dual, steps));

                // 4. Heavy structural assembly (~120 blocks)
                var heavy = BuildHeavyBench(120);
                report.Scenarios.Add(MeasureCoupled("heavy_assembly_120blk_coupled", heavy, Math.Min(steps, 300)));
            }

            if (solver != null)
            {
                var div = Samples.Create(Samples.Divider);
                var rc = Samples.Create(Samples.Rc);
                // Warm up 1 run
                solver.Run(div, "op");
                var dcTimes = new List<double>();
                for (var i = 0; i < 10; i++)
                {
                    var sw = Stopwatch.StartNew();
                    solver.Run(div, "op");
                    sw.Stop();
                    dcTimes.Add(sw.Elapsed.TotalMilliseconds);
                }
                var tranTimes = new List<double>();
                for (var i = 0; i < 6; i++)
                {
                    var sw = Stopwatch.StartNew();
                    solver.Run(rc, "tran");
                    sw.Stop();
                    tranTimes.Add(sw.Elapsed.TotalMilliseconds);
                }
                report.NgspiceDcMeanMs = dcTimes.Average();
                report.NgspiceTranMeanMs = tranTimes.Average();
                report.NgspiceSyncMaxHz = report.NgspiceDcMeanMs > 1e-6 ? 1000.0 / report.NgspiceDcMeanMs : 0.0;
            }

            report.WorkingSetMb = Math.Round(Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0), 2);
            return report;
        }

        private static BenchmarkScenarioResult MeasureCoupled(string name, BlockAssembly asm, int steps)
        {
            var plan = asm.CompilePlan("bench_" + name);
            var perStepMs = new double[steps];
            double totalMs;
            using (var sess = MuJoCoRuntime.CreateSession(plan))
            {
                // Warmup
                for (var w = 0; w < 10; w++) sess.StepCoupled(asm, 1.0, 0.0, true, 1, false);
                var totalSw = Stopwatch.StartNew();
                for (var i = 0; i < steps; i++)
                {
                    var sw = Stopwatch.StartNew();
                    sess.StepCoupled(asm, 1.0, 0.0, true, 1, false);
                    sw.Stop();
                    perStepMs[i] = sw.Elapsed.TotalMilliseconds;
                }
                totalSw.Stop();
                totalMs = totalSw.Elapsed.TotalMilliseconds;
            }
            Array.Sort(perStepMs);
            var meanMs = totalMs / steps;
            var p50 = perStepMs[(int)(steps * 0.50)];
            var p95 = perStepMs[Math.Min(steps - 1, (int)(steps * 0.95))];
            var p99 = perStepMs[Math.Min(steps - 1, (int)(steps * 0.99))];
            var stepsPerSec = totalMs > 1e-6 ? (steps * 1000.0 / totalMs) : 0.0;
            var rtMult = stepsPerSec * 0.002;
            // At 60 FPS (16.67 ms budget) with 8 x 2 ms substeps per rendered frame:
            var frameSimMs = meanMs * 8.0;
            var headroom = Math.Max(-100.0, (1.0 - frameSimMs / 16.6667) * 100.0);

            return new BenchmarkScenarioResult
            {
                Name = name,
                BlockCount = asm.Instances.Count,
                Steps = steps,
                TimestepSeconds = 0.002,
                TotalWallMs = Math.Round(totalMs, 3),
                MeanStepMs = Math.Round(meanMs, 4),
                P50StepMs = Math.Round(p50, 4),
                P95StepMs = Math.Round(p95, 4),
                P99StepMs = Math.Round(p99, 4),
                PhysicsStepsPerSec = Math.Round(stepsPerSec, 1),
                RealtimeMultiplier = Math.Round(rtMult, 2),
                Achievable60FpsHeadroomPct = Math.Round(headroom, 1)
            };
        }

        private static BlockAssembly BuildClosedLoopBenchCar()
        {
            var a = BlockAssembly.DemoCar();
            a.Wires.Clear();
            var bat = a.Instances.First(b => b.Type == "battery_3s");
            var sw = a.Instances.First(b => b.Type == "switch_toggle");
            var wheels = a.Instances.Where(b => b.Type == "wheel_65").ToList();
            var fuse = a.Place("fuse_breaker", 4, 2, 2);
            fuse.Params = new Dictionary<string, double> { { "ratedCurrentAmps", 8.0 } };
            var hb = a.Place("driver_hbridge", 1, 1, 3);
            var dist = a.Place("sensor_distance", 5, 1, 1);
            a.Wire(bat.Id, "+", sw.Id, "IN");
            a.Wire(sw.Id, "OUT", fuse.Id, "IN");
            a.Wire(fuse.Id, "OUT", hb.Id, "VM");
            a.Wire(hb.Id, "GND", bat.Id, "-");
            a.Wire(fuse.Id, "OUT", dist.Id, "VCC");
            a.Wire(dist.Id, "GND", bat.Id, "-");
            a.Wire(dist.Id, "OUT", hb.Id, "IN2");
            foreach (var w in wheels) { a.Wire(hb.Id, "OUT1", w.Id, "M+"); a.Wire(hb.Id, "OUT2", w.Id, "M-"); }
            a.Environment = BlockEnvironment.Default();
            a.Environment.Obstacles.Add(new TerrainObstacle { Id = "bench_wall", Kind = "box", X = 0.55, Y = 0.04, LengthX = 0.04, WidthY = 0.5, HeightZ = 0.20 });
            return a;
        }

        private static BlockAssembly BuildDualCarBench()
        {
            var a = BlockAssembly.DemoCar();
            var b2 = BlockAssembly.DemoCar();
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var inst in b2.Instances)
                map[inst.Id] = a.PlaceOnGrid(inst.Type, inst.X, inst.Y + 30, inst.Z, inst.Orient).Id;
            foreach (var w in b2.Wires)
                a.Wire(map[w.FromBlockId], w.FromTerminal, map[w.ToBlockId], w.ToTerminal);
            return a;
        }

        private static BlockAssembly BuildHeavyBench(int targetBlocks)
        {
            var a = BlockAssembly.Demo4wdOffroad();
            var z = 3;
            while (a.Instances.Count < targetBlocks)
            {
                for (var x = 0; x < 10 && a.Instances.Count < targetBlocks; x++)
                {
                    for (var y = 0; y < 5 && a.Instances.Count < targetBlocks; y++)
                    {
                        string reason;
                        if (a.CheckPlacement("cube_alu", x, y, z, 0, true, out reason))
                            a.Place("cube_alu", x, y, z);
                    }
                }
                z++;
                if (z > 15) break;
            }
            return a;
        }
    }
}
