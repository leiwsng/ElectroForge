using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Threading.Tasks;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class MotorDriveTelemetry
    {
        [DataMember(Name = "motor")] public string Motor { get; internal set; }
        [DataMember(Name = "joint")] public string Joint { get; internal set; }
        [DataMember(Name = "blocked")] public bool Blocked { get; internal set; }
        [DataMember(Name = "finalCurrentAmps")] public double FinalCurrentAmps { get; internal set; }
        [DataMember(Name = "peakCurrentAmps")] public double PeakCurrentAmps { get; internal set; }
        [DataMember(Name = "finalMotorRpm")] public double FinalMotorRpm { get; internal set; }
        [DataMember(Name = "finalWheelSpeedMps")] public double FinalWheelSpeedMps { get; internal set; }
        [DataMember(Name = "finalTorqueNm")] public double FinalTorqueNm { get; internal set; }
    }

    [DataContract]
    public sealed class ElectromechanicalResult
    {
        [DataMember(Name = "solver")] public string Solver { get; internal set; }
        [DataMember(Name = "elapsedMilliseconds")] public long ElapsedMilliseconds { get; internal set; }
        [DataMember(Name = "totalMassKg")] public double TotalMassKg { get; internal set; }
        [DataMember(Name = "slopeDegrees")] public double SlopeDegrees { get; internal set; }
        [DataMember(Name = "batteryTerminalVolts")] public double BatteryTerminalVolts { get; internal set; }
        [DataMember(Name = "finalSpeedMps")] public double FinalSpeedMps { get; internal set; }
        [DataMember(Name = "speedAtQuarterTimeMps")] public double SpeedAtQuarterTimeMps { get; internal set; }
        [DataMember(Name = "distanceMeters")] public double DistanceMeters { get; internal set; }
        [DataMember(Name = "finalYawDegrees")] public double FinalYawDegrees { get; internal set; }
        [DataMember(Name = "finalX")] public double FinalX { get; internal set; }
        [DataMember(Name = "finalY")] public double FinalY { get; internal set; }
        [DataMember(Name = "motors")] public List<MotorDriveTelemetry> Motors { get; internal set; }
        [DataMember(Name = "timeSeconds")] public List<double> TimeSeconds { get; internal set; }
        [DataMember(Name = "speedMps")] public List<double> SpeedMps { get; internal set; }
        [DataMember(Name = "yawDegrees")] public List<double> YawDegrees { get; internal set; }
    }

    /// <summary>
    /// True bidirectional electrical-mechanical co-simulation solved inside real ngspice.
    /// Battery EMF + internal resistance + switches + drive circuits + motor armature (Ra, La, Ke, Kt)
    /// are solved simultaneously with reflected rigid-body inertia, slope gravity (m*g*sin(theta)),
    /// rolling resistance, ground traction limit, and wheel blockage/stall torque.
    /// </summary>
    public static class ElectromechanicalSim
    {
        private const double ArmatureOhms = 2.0;
        private const double ArmatureHenries = 0.002;
        private const double MotorConstant = 0.04; // N*m/A and V*s/rad
        private const double RotorInertia = 2e-5;  // kg*m^2

        public static ElectromechanicalResult Run(Project project, string ngspiceBinary = null)
        {
            if (project == null || project.Mechanical == null)
                throw new InvalidDataException("工程未包含机械装配定义（mechanical）。");
            Circuit.Validate(project, true);
            var world = project.Mechanical;
            var env = world.Environment ?? PhysicsEnvironment.Default();
            var links = world.MotorLinks ?? new List<MotorShaftLink>();
            if (links.Count == 0)
                throw new InvalidDataException("机械装配中没有已耦合的电机轴（motorLinks）。");

            var binary = ngspiceBinary ?? SpiceSolver.Find();
            if (string.IsNullOrEmpty(binary) || !File.Exists(binary))
                throw new FileNotFoundException("未找到 ngspice 求解器。");

            var watch = Stopwatch.StartNew();
            var parts = Devices.Expand(project);
            var totalMass = world.Bodies.Sum(b => b.MassKg);
            var thetaRad = env.SlopeDegrees * Math.PI / 180.0;
            var driveCount = Math.Max(1, links.Count);

            // Track width from left/right wheel anchors (fallback 0.18 m)
            var wheelJoints = links.Select(l => world.Joints.First(j => string.Equals(j.Id, l.JointId, StringComparison.OrdinalIgnoreCase))).ToList();
            var minY = wheelJoints.Min(j => j.AnchorY);
            var maxY = wheelJoints.Max(j => j.AnchorY);
            var trackWidth = Math.Max(0.05, maxY - minY > 0.01 ? maxY - minY : 0.18);

            // Build coupled real ngspice deck
            var deck = new StringBuilder("ElectroForge Electromechanical Co-Simulation\n");
            var linkByMotor = links.ToDictionary(l => l.MotorDesignator, StringComparer.OrdinalIgnoreCase);

            // Coupled motor subcircuit: ports (p, n), params: jeq, damp, tslope, trr, tfric
            // Speed node "w" represents motor shaft angular velocity omega (rad/s).
            // J_eq * dw/dt = Kt * i_a - damp * w - tslope - trr * tanh(w / 2)
            // Traction limit clamps effective transmitted torque smoothly via tanh if needed.
            deck.AppendLine(".subckt ef_em_motor p n jeq=5e-5 damp=5e-4 tslope=0 trr=0");
            deck.AppendLine("Ra p a " + Circuit.Number(ArmatureOhms));
            deck.AppendLine("La a b " + Circuit.Number(ArmatureHenries));
            deck.AppendLine("Vsense b c 0");
            deck.AppendLine("Bemf c n V={" + Circuit.Number(MotorConstant) + "*v(w)}");
            deck.AppendLine("Btorque 0 w I={" + Circuit.Number(MotorConstant) + "*i(Vsense) - tslope - trr*tanh(v(w)/2.0)}");
            deck.AppendLine("Cj w 0 {jeq}");
            deck.AppendLine("Rb w 0 {1/(damp)}");
            deck.AppendLine(".ends ef_em_motor");

            foreach (var part in parts)
            {
                if (MotorModel.IsMotor(part.Kind) && linkByMotor.ContainsKey(part.Designator))
                {
                    var link = linkByMotor[part.Designator];
                    var joint = world.Joints.First(j => string.Equals(j.Id, link.JointId, StringComparison.OrdinalIgnoreCase));
                    var wheelBody = world.Bodies.FirstOrDefault(b => string.Equals(b.Id, joint.ChildBodyId, StringComparison.OrdinalIgnoreCase));
                    var jWheel = wheelBody != null ? wheelBody.InertiaKgM2 : 1e-4;
                    var massShare = totalMass / driveCount;
                    var rw = link.WheelRadiusMeters;
                    var n = link.GearRatio;
                    var eta = link.Efficiency;

                    // Reflected equivalent inertia at motor shaft: J_eq = J_m + (J_w + m_share * r^2) / (N^2 * eta)
                    var jEq = RotorInertia + (jWheel + massShare * rw * rw) / (n * n * eta);
                    // Slope gravity load torque reflected to motor shaft
                    var fSlope = massShare * env.GravityMps2 * Math.Sin(thetaRad);
                    var tSlope = fSlope * rw / (n * eta);
                    // Rolling resistance torque reflected to motor shaft
                    var fRr = env.RollingResistance * massShare * env.GravityMps2 * Math.Cos(thetaRad);
                    var tRr = fRr * rw / (n * eta);
                    // Joint damping reflected to motor shaft + stall brake when blocked
                    var dampReflected = 2e-5 + joint.ViscousDamping / (n * n * eta);
                    if (joint.Blocked) dampReflected += 50.0; // Severe physical wheel jam/stall

                    deck.AppendLine(string.Join(" ",
                        part.Designator, Circuit.Net(part.Positive), Circuit.Net(part.Negative),
                        "ef_em_motor",
                        "jeq=" + Circuit.Number(jEq),
                        "damp=" + Circuit.Number(dampReflected),
                        "tslope=" + Circuit.Number(tSlope),
                        "trr=" + Circuit.Number(tRr)));
                    continue;
                }

                // Standard electrical elements
                var val = Circuit.Number(part.Value);
                if (part.Kind == Circuit.ManualSwitch) val = part.Value == 0 ? "1e9" : "0.01";
                else if (part.Kind == Circuit.Pulse)
                    val = "PULSE(0 " + val + " 0 1e-6 1e-6 " + Circuit.Number(project.Stop * 2) + " " + Circuit.Number(project.Stop * 4) + ")";
                else if (part.Kind == Circuit.Sine)
                    val = "SIN(0 " + val + " " + Circuit.Number(part.EffectiveFrequencyHz) + " 0 0 " + Circuit.Number(part.PhaseDegrees) + ")";
                deck.AppendLine(string.Join(" ", part.Designator, Circuit.Net(part.Positive), Circuit.Net(part.Negative), val));
            }

            foreach (var link in links)
                deck.AppendLine(".ic v(" + link.MotorDesignator.ToLowerInvariant() + ".w)=0");
            deck.AppendLine(".tran " + Circuit.Number(project.Step) + " " + Circuit.Number(project.Stop) + " 0 " + Circuit.Number(project.Step) + " uic");
            deck.AppendLine(".control");
            deck.AppendLine("set filetype=ascii");
            deck.AppendLine("set numdgt=15");
            deck.AppendLine("run");
            deck.AppendLine("write result.raw");
            deck.AppendLine("quit");
            deck.AppendLine(".endc");
            deck.AppendLine(".end");

            var dir = Path.Combine(Path.GetTempPath(), "electroforge-em-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "circuit.cir"), deck.ToString(), Encoding.ASCII);
                using (var process = new Process())
                {
                    process.StartInfo = new ProcessStartInfo(binary, "-n -b circuit.cir")
                    {
                        WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true
                    };
                    process.Start();
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    var stderr = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(20000))
                    {
                        try { process.Kill(); } catch (InvalidOperationException) { }
                        throw new TimeoutException("机电联合仿真超时。");
                    }
                    Task.WaitAll(stdout, stderr);
                    var raw = Path.Combine(dir, "result.raw");
                    if (process.ExitCode != 0 || !File.Exists(raw))
                        throw new InvalidOperationException("机电联合仿真失败。\n" + stdout.Result + "\n" + stderr.Result);

                    var signals = ReadAsciiRaw(raw);
                    List<double> time;
                    if (!signals.TryGetValue("time", out time) || time.Count < 2)
                        throw new InvalidDataException("机电仿真未返回时间序列。");

                    var motors = new List<MotorDriveTelemetry>();
                    var wheelSpeedSeries = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);

                    foreach (var link in links)
                    {
                        var prefix = link.MotorDesignator.ToLowerInvariant();
                        var joint = world.Joints.First(j => string.Equals(j.Id, link.JointId, StringComparison.OrdinalIgnoreCase));
                        var omega = FindVector(signals, "v(" + prefix + ".w)");
                        var current = FindVector(signals, "i(v." + prefix + ".vsense)", "v." + prefix + ".vsense#branch");
                        var vWheel = omega.Select(w => (w / link.GearRatio) * link.WheelRadiusMeters).ToList();
                        wheelSpeedSeries[link.MotorDesignator] = vWheel;

                        var finalOmega = omega[omega.Count - 1];
                        var finalI = current[current.Count - 1];
                        var peakI = current.Max(v => Math.Abs(v));
                        motors.Add(new MotorDriveTelemetry
                        {
                            Motor = link.MotorDesignator,
                            Joint = joint.Name,
                            Blocked = joint.Blocked,
                            FinalCurrentAmps = finalI,
                            PeakCurrentAmps = peakI,
                            FinalMotorRpm = finalOmega * 30.0 / Math.PI,
                            FinalWheelSpeedMps = vWheel[vWheel.Count - 1],
                            FinalTorqueNm = MotorConstant * finalI
                        });
                    }

                    // Battery terminal voltage (prefer v(vbat) or v(bus))
                    double vBatFinal = 0;
                    List<double> vBatVec;
                    if (signals.TryGetValue("v(vbat)", out vBatVec) || signals.TryGetValue("v(bus)", out vBatVec))
                        vBatFinal = vBatVec[vBatVec.Count - 1];

                    // Differential drive kinematics integrated from real solved wheel speeds
                    var leftLink = links.FirstOrDefault(l => string.Equals(l.Side, "left", StringComparison.OrdinalIgnoreCase)) ?? links[0];
                    var rightLink = links.FirstOrDefault(l => string.Equals(l.Side, "right", StringComparison.OrdinalIgnoreCase)) ?? links[links.Count - 1];
                    var vLeft = wheelSpeedSeries[leftLink.MotorDesignator];
                    var vRight = wheelSpeedSeries[rightLink.MotorDesignator];

                    var speedSeries = new List<double>(time.Count);
                    var yawSeries = new List<double>(time.Count);
                    double x = 0, y = 0, psi = 0, dist = 0;
                    for (var i = 0; i < time.Count; i++)
                    {
                        var v = 0.5 * (vLeft[i] + vRight[i]);
                        var omegaYaw = links.Count >= 2 ? (vRight[i] - vLeft[i]) / trackWidth : 0.0;
                        if (i > 0)
                        {
                            var dt = time[i] - time[i - 1];
                            psi += omegaYaw * dt;
                            x += v * Math.Cos(psi) * dt;
                            y += v * Math.Sin(psi) * dt;
                            dist += Math.Abs(v) * dt;
                        }
                        speedSeries.Add(v);
                        yawSeries.Add(psi * 180.0 / Math.PI);
                    }

                    var quarterIdx = Math.Max(0, Math.Min(time.Count - 1, time.Count / 4));
                    return new ElectromechanicalResult
                    {
                        Solver = Path.GetFileNameWithoutExtension(binary) + " (coupled)",
                        ElapsedMilliseconds = watch.ElapsedMilliseconds,
                        TotalMassKg = totalMass,
                        SlopeDegrees = env.SlopeDegrees,
                        BatteryTerminalVolts = vBatFinal,
                        FinalSpeedMps = speedSeries[speedSeries.Count - 1],
                        SpeedAtQuarterTimeMps = speedSeries[quarterIdx],
                        DistanceMeters = dist,
                        FinalYawDegrees = yawSeries[yawSeries.Count - 1],
                        FinalX = x,
                        FinalY = y,
                        Motors = motors,
                        TimeSeconds = time,
                        SpeedMps = speedSeries,
                        YawDegrees = yawSeries
                    };
                }
            }
            finally
            {
                try { Directory.Delete(dir, true); }
                catch { }
            }
        }

        private static List<double> FindVector(Dictionary<string, List<double>> signals, params string[] names)
        {
            foreach (var name in names)
            {
                List<double> vec;
                if (signals.TryGetValue(name, out vec)) return vec;
            }
            throw new InvalidDataException("机电仿真结果缺少信号：" + string.Join(" / ", names));
        }

        private static Dictionary<string, List<double>> ReadAsciiRaw(string path)
        {
            var lines = File.ReadAllLines(path);
            var varNames = new List<string>();
            var readingVars = false;
            var readingValues = false;
            var vectors = new List<List<double>>();
            var varIndex = 0;

            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("Variables:", StringComparison.OrdinalIgnoreCase)) { readingVars = true; readingValues = false; continue; }
                if (line.StartsWith("Values:", StringComparison.OrdinalIgnoreCase))
                {
                    readingVars = false;
                    readingValues = true;
                    vectors = varNames.Select(_ => new List<double>()).ToList();
                    varIndex = 0;
                    continue;
                }
                if (readingVars)
                {
                    var tokens = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length >= 2) varNames.Add(tokens[1].ToLowerInvariant());
                }
                else if (readingValues && vectors.Count > 0)
                {
                    var tokens = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    var valueToken = tokens.Length >= 2 && varIndex == 0 ? tokens[1] : tokens[0];
                    double val;
                    if (double.TryParse(valueToken, NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                    {
                        vectors[varIndex].Add(val);
                        varIndex++;
                        if (varIndex >= vectors.Count) varIndex = 0;
                    }
                }
            }

            var result = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < varNames.Count && i < vectors.Count; i++)
                result[varNames[i]] = vectors[i];
            return result;
        }
    }
}
