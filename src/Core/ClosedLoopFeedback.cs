using System;
using System.Collections.Generic;
using System.Linq;

namespace ElectroForge.Core
{
    /// <summary>
    /// Real-time 3D physical feedback &amp; power-stage protection engine executing at every 2 ms MuJoCo substep:
    ///   3D physics state (contacts, obstacle distances, joint/body travel, light occlusion)
    ///   -&gt; 2D electrical response (MOSFET gate switching, 4-state H-bridge reverse/brake/coast,
    ///      bumper/limit NC cutouts, I^2*t thermal fuse tripping, Rds_on voltage sag)
    ///   -&gt; updated actuator torques fed back into MuJoCo.
    /// </summary>
    public static class ClosedLoopFeedback
    {
        public static bool IsFeedbackBlock(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return false;
            return string.Equals(type, "sensor_bumper", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "sensor_limit", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "sensor_distance", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "sensor_photo", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "power_mosfet", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "driver_hbridge", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "fuse_breaker", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(type, "stepper_motor", StringComparison.OrdinalIgnoreCase) ||
                   LogicControlEngine.IsLogicBlock(type);
        }

        internal static SensorLiveReading[] EvaluateBeforeCoupling(BlockAssembly assembly, CompiledMachinePlan plan,
            MuJoCoSession session, CouplingStepContext ctx, double[] qvel)
        {
            if (assembly == null || assembly.Instances == null || plan == null || session == null || ctx == null)
                return null;

            bool hasAnyFeedback = false;
            for (var i = 0; i < assembly.Instances.Count; i++)
            {
                if (IsFeedbackBlock(assembly.Instances[i].Type))
                {
                    hasAnyFeedback = true;
                    break;
                }
            }
            if (!hasAnyFeedback) return null;

            int ncon;
            var poses = session.ReadLivePoses(out ncon);
            var env = assembly.Environment ?? BlockEnvironment.Default();
            var obstacles = env.Obstacles ?? new List<TerrainObstacle>();
            var g = assembly.GridMeters > 0 ? assembly.GridMeters : BlockAssembly.DefaultGrid;
            var slopeRad = plan.SlopeDegrees * Math.PI / 180.0;

            // Map each blockId -> owning body index & live pose
            var blockToBodyIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (plan.Bodies != null)
            {
                for (var bi = 0; bi < plan.Bodies.Count; bi++)
                {
                    var body = plan.Bodies[bi];
                    if (body == null || body.Blocks == null) continue;
                    foreach (var blk in body.Blocks)
                        if (blk != null && !string.IsNullOrEmpty(blk.Id))
                            blockToBodyIdx[blk.Id] = bi;
                }
            }

            var sensorReadings = new List<SensorLiveReading>();
            var sensorByBlockId = new Dictionary<string, SensorLiveReading>(StringComparer.OrdinalIgnoreCase);

            // 1. Evaluate all 3D physical trigger sensors from live MuJoCo poses & arena obstacles
            foreach (var b in assembly.Instances)
            {
                if (b == null) continue;
                var t = (b.Type ?? "").ToLowerInvariant();
                if (t != "sensor_bumper" && t != "sensor_limit" && t != "sensor_distance" && t != "sensor_photo")
                    continue;

                double wx, wy, wz, fx, fy, fz;
                ComputeBlockWorldPose(b, g, plan, poses, blockToBodyIdx, out wx, out wy, out wz, out fx, out fy, out fz);
                var label = !string.IsNullOrWhiteSpace(b.Label) ? b.Label : BlockCatalog.Get(b.Type).Name;

                if (t == "sensor_bumper")
                {
                    var triggerDist = Math.Max(0.004, MechanicalPhysicsCalculator.GetParam(b, "triggerDistanceM", 0.025));
                    var minDist = ComputeMinDistanceToObstacles(wx, wy, wz, obstacles, slopeRad);
                    // Also detect contact with other independent chassis bodies
                    var bodyDist = ComputeMinDistanceToOtherBodies(b.Id, wx, wy, wz, plan, poses, blockToBodyIdx, g);
                    if (bodyDist < minDist) minDist = bodyDist;

                    var invert = MechanicalPhysicsCalculator.GetParam(b, "invert", 0.0) > 0.5;
                    var triggered = minDist <= triggerDist;
                    if (invert) triggered = !triggered;

                    var r = new SensorLiveReading
                    {
                        BlockId = b.Id,
                        BlockType = b.Type,
                        Label = label,
                        Triggered = triggered,
                        MeasuredValue = double.IsInfinity(minDist) ? 9.99 : minDist,
                        Unit = "m",
                        OutputVolts = triggered ? 5.0 : 0.0
                    };
                    sensorReadings.Add(r);
                    sensorByBlockId[b.Id] = r;
                }
                else if (t == "sensor_limit")
                {
                    var axis = (int)Math.Round(MechanicalPhysicsCalculator.GetParam(b, "axis", 0.0)); // 0=X, 1=Y, 2=Z
                    var threshold = MechanicalPhysicsCalculator.GetParam(b, "triggerThresholdM", 0.20);
                    var triggerBelow = MechanicalPhysicsCalculator.GetParam(b, "triggerBelow", threshold < 0 ? 1.0 : 0.0) > 0.5;
                    var val = axis == 1 ? wy : (axis == 2 ? wz : wx);
                    var triggered = triggerBelow ? val <= threshold : val >= threshold;
                    var r = new SensorLiveReading
                    {
                        BlockId = b.Id,
                        BlockType = b.Type,
                        Label = label,
                        Triggered = triggered,
                        MeasuredValue = val,
                        Unit = "m",
                        OutputVolts = triggered ? 5.0 : 0.0
                    };
                    sensorReadings.Add(r);
                    sensorByBlockId[b.Id] = r;
                }
                else if (t == "sensor_distance")
                {
                    var range = Math.Max(0.05, MechanicalPhysicsCalculator.GetParam(b, "rangeMeters", 0.45));
                    var trig = Math.Max(0.01, MechanicalPhysicsCalculator.GetParam(b, "triggerDistanceM", 0.16));
                    var hyst = Math.Max(0.0, MechanicalPhysicsCalculator.GetParam(b, "hysteresisMeters", 0.04));
                    var hitDist = RaycastObstaclesAndBodies(b.Id, wx, wy, wz, fx, fy, fz, range, obstacles, slopeRad, plan, poses, blockToBodyIdx, g);
                    bool prevTrig;
                    session.SensorLatchStates.TryGetValue(b.Id, out prevTrig);
                    var triggered = prevTrig ? (hitDist <= trig + hyst) : (hitDist <= trig);
                    session.SensorLatchStates[b.Id] = triggered;
                    var analogLow = Math.Max(0.0, Math.Min(1.2, 1.2 * (1.0 - Math.Min(hitDist, range) / range)));
                    var r = new SensorLiveReading
                    {
                        BlockId = b.Id,
                        BlockType = b.Type,
                        Label = label,
                        Triggered = triggered,
                        MeasuredValue = hitDist,
                        Unit = "m",
                        OutputVolts = triggered ? 5.0 : analogLow
                    };
                    sensorReadings.Add(r);
                    sensorByBlockId[b.Id] = r;
                }
                else if (t == "sensor_photo")
                {
                    var ambient = env.AmbientLux > 0 ? env.AmbientLux : 300.0;
                    // Attenuate illumination if an obstacle overhangs or sits directly in front/above the photo sensor
                    var effLux = ambient;
                    foreach (var obs in obstacles)
                    {
                        if (obs == null) continue;
                        var baseZ = Math.Abs(slopeRad) > 1e-6 ? obs.X * Math.Tan(slopeRad) : 0.0;
                        if (Math.Abs(wx - obs.X) <= obs.LengthX * 0.65 + 0.03 &&
                            Math.Abs(wy - obs.Y) <= obs.WidthY * 0.65 + 0.03 &&
                            baseZ + obs.HeightZ >= wz + 0.01)
                        {
                            effLux *= 0.10;
                            break;
                        }
                    }
                    var thresh = Math.Max(1.0, MechanicalPhysicsCalculator.GetParam(b, "thresholdLux", 100.0));
                    var activeOnBright = MechanicalPhysicsCalculator.GetParam(b, "activeHighLight", 0.0) > 0.5;
                    var triggered = activeOnBright ? effLux >= thresh : effLux < thresh;
                    var r = new SensorLiveReading
                    {
                        BlockId = b.Id,
                        BlockType = b.Type,
                        Label = label,
                        Triggered = triggered,
                        MeasuredValue = effLux,
                        Unit = "lx",
                        OutputVolts = triggered ? 5.0 : 0.2
                    };
                    sensorReadings.Add(r);
                    sensorByBlockId[b.Id] = r;
                }
            }

            // Build wire net map (pure wires only) to trace signal wires (sensor OUT -> logic blocks -> MOSFET G / H-bridge IN1,IN2)
            // and series power-path cutouts (tripped fuse, open MOSFET, triggered bumper/limit NC).
            var wireMap = BlockCircuitSync.BuildWireNetMap(assembly);
            var topo = plan.GetOrUpdateTopology(assembly, session.PowerOn);

            // Seed wire net voltages from physical sensors, then evaluate acyclic composable logic & control blocks
            var netVoltages = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var netDutyCycles = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            Action<string, string, double> driveNet = (blockId, term, volts) =>
            {
                var net = wireMap.FindTerminal(blockId, term);
                if (string.IsNullOrEmpty(net)) return;
                double existing;
                if (!netVoltages.TryGetValue(net, out existing) || volts > existing)
                    netVoltages[net] = volts;
            };
            foreach (var kv in sensorByBlockId)
            {
                var sBlock = assembly.FindBlock(kv.Key);
                if (sBlock == null) continue;
                var sType = (sBlock.Type ?? "").ToLowerInvariant();
                if (sType == "sensor_distance" || sType == "sensor_photo")
                {
                    driveNet(kv.Key, "OUT", kv.Value.OutputVolts);
                }
                else if (sType == "sensor_bumper" || sType == "sensor_limit")
                {
                    driveNet(kv.Key, "NO", kv.Value.Triggered ? 5.0 : 0.0);
                    driveNet(kv.Key, "NC", kv.Value.Triggered ? 0.0 : 5.0);
                }
            }

            LogicControlEngine.EvaluateStep(assembly, wireMap, session.LogicState,
                ctx.StepDtSeconds > 0 ? ctx.StepDtSeconds : 0.002, netVoltages, netDutyCycles);

            // Helper: read live voltage on a wire net driven by any wired sensor or logic/control block output
            Func<string, string, double> readSignalVolts = (blockId, term) =>
            {
                var net = wireMap.FindTerminal(blockId, term);
                double v;
                return !string.IsNullOrEmpty(net) && netVoltages.TryGetValue(net, out v) ? v : -1.0;
            };
            Func<string, string, double?> readDutyCycle = (blockId, term) =>
            {
                var net = wireMap.FindTerminal(blockId, term);
                double d;
                return !string.IsNullOrEmpty(net) && netDutyCycles.TryGetValue(net, out d) ? (double?)d : null;
            };

            // 2. Apply series power cutouts: tripped fuses, triggered bumper/limit NC switches, and OFF MOSFETs
            var openSeriesBlocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fuseId in session.TrippedFuses)
                openSeriesBlocks.Add(fuseId);

            foreach (var b in assembly.Instances)
            {
                if (b == null) continue;
                var t = (b.Type ?? "").ToLowerInvariant();
                if (t == "sensor_bumper" || t == "sensor_limit")
                {
                    SensorLiveReading sr;
                    if (sensorByBlockId.TryGetValue(b.Id, out sr) && sr.Triggered)
                    {
                        // COM-NC opens when physically triggered!
                        if (HasWireOnTerminal(assembly, b.Id, "COM") && HasWireOnTerminal(assembly, b.Id, "NC"))
                            openSeriesBlocks.Add(b.Id);
                    }
                }
                else if (t == "power_mosfet")
                {
                    var vth = Math.Max(0.2, MechanicalPhysicsCalculator.GetParam(b, "vgsThresholdV", 2.0));
                    var invertGate = MechanicalPhysicsCalculator.GetParam(b, "invertGate", 0.0) > 0.5;
                    var rdsOn = Math.Max(0.01, MechanicalPhysicsCalculator.GetParam(b, "rdsOnOhm", 0.08));
                    var gateDuty = readDutyCycle(b.Id, "G");
                    var gateV = readSignalVolts(b.Id, "G");
                    bool gateDriven = gateV >= 0.0 || gateDuty.HasValue;
                    if (!gateDriven)
                    {
                        bool rev;
                        var ch = DriveController.ChannelFor(assembly, b.Id, out rev);
                        if (!string.IsNullOrEmpty(ch) && ctx.ControlChannels != null)
                        {
                            double cv;
                            if (ctx.ControlChannels.TryGetValue(ch, out cv))
                            {
                                gateV = (rev ? -cv : cv) * 5.0;
                                gateDriven = true;
                            }
                        }
                    }
                    bool conducting = true;
                    if (MechanicalPhysicsCalculator.GetParam(b, "forcedOff", 0.0) > 0.5)
                        conducting = false;
                    else if (gateDuty.HasValue)
                    {
                        var effDuty = invertGate ? (1.0 - Math.Max(0.0, Math.Min(1.0, gateDuty.Value))) : Math.Max(0.0, Math.Min(1.0, gateDuty.Value));
                        if (effDuty <= 0.01)
                            conducting = false;
                        else
                            ApplyDutyToConnectedMotors(assembly, plan, b.Id, effDuty, ctx);
                    }
                    else if (gateDriven)
                    {
                        conducting = gateV >= vth;
                        if (invertGate) conducting = !conducting;
                    }
                    if (!conducting)
                    {
                        openSeriesBlocks.Add(b.Id);
                    }
                    else
                    {
                        AddSeriesResistanceToConnectedMotors(assembly, plan, b.Id, rdsOn, ctx);
                    }
                }
                else if (t == "fuse_breaker")
                {
                    var rFuse = Math.Max(0.01, MechanicalPhysicsCalculator.GetParam(b, "resistanceOhm", 0.05));
                    if (!session.TrippedFuses.Contains(b.Id))
                        AddSeriesResistanceToConnectedMotors(assembly, plan, b.Id, rFuse, ctx);
                }
            }

            if (openSeriesBlocks.Count > 0)
            {
                // Re-check which motors still have an intact path to their supply domain when openSeriesBlocks are removed!
                var liveUF = BlockCircuitSync.BuildWireNetMap(assembly);
                foreach (var b in assembly.Instances)
                {
                    if (b == null || openSeriesBlocks.Contains(b.Id)) continue;
                    var t = (b.Type ?? "").ToLowerInvariant();
                    if (t == "switch_toggle" && session.PowerOn && MechanicalPhysicsCalculator.GetParam(b, "closed", 1.0) > 0.5)
                        liveUF.Union(BlockCircuitSync.TermKey(b.Id, "IN"), BlockCircuitSync.TermKey(b.Id, "OUT"));
                    else if (t == "fuse_breaker" && MechanicalPhysicsCalculator.GetParam(b, "tripped", 0.0) < 0.5)
                        liveUF.Union(BlockCircuitSync.TermKey(b.Id, "IN"), BlockCircuitSync.TermKey(b.Id, "OUT"));
                    else if (t == "power_mosfet" && MechanicalPhysicsCalculator.GetParam(b, "forcedOff", 0.0) < 0.5)
                        liveUF.Union(BlockCircuitSync.TermKey(b.Id, "D"), BlockCircuitSync.TermKey(b.Id, "S"));
                    else if (t == "sensor_bumper" || t == "sensor_limit")
                        liveUF.Union(BlockCircuitSync.TermKey(b.Id, "COM"), BlockCircuitSync.TermKey(b.Id, "NC"));
                }

                if (ctx.DynamicBranchCutoffs == null)
                    ctx.DynamicBranchCutoffs = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

                foreach (var act in plan.Actuators)
                {
                    if (act.PowerStatus != PowerConnectionStatus.Closed || string.IsNullOrEmpty(act.PowerSourceBlockId))
                        continue;
                    var elecId = !string.IsNullOrEmpty(act.ElectricalBlockId) ? act.ElectricalBlockId : act.BlockId;
                    var srcPos = liveUF.FindTerminal(act.PowerSourceBlockId, "+");
                    var srcNeg = liveUF.FindTerminal(act.PowerSourceBlockId, "-");

                    bool intact;
                    if (!string.IsNullOrEmpty(act.PowerDriverBlockId))
                    {
                        var drvVm = liveUF.FindTerminal(act.PowerDriverBlockId, "VM");
                        var drvGnd = liveUF.FindTerminal(act.PowerDriverBlockId, "GND");
                        intact = string.Equals(drvVm, srcPos, StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(drvGnd, srcNeg, StringComparison.OrdinalIgnoreCase);
                    }
                    else if (act.Kind == "hinge" || act.Kind == "stepper")
                    {
                        var vcc = liveUF.FindTerminal(elecId, "VCC");
                        var gnd = liveUF.FindTerminal(elecId, "GND");
                        intact = string.Equals(vcc, srcPos, StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(gnd, srcNeg, StringComparison.OrdinalIgnoreCase);
                    }
                    else
                    {
                        var mp = liveUF.FindTerminal(elecId, "M+");
                        var mm = liveUF.FindTerminal(elecId, "M-");
                        intact = (string.Equals(mp, srcPos, StringComparison.OrdinalIgnoreCase) && string.Equals(mm, srcNeg, StringComparison.OrdinalIgnoreCase)) ||
                                 (string.Equals(mp, srcNeg, StringComparison.OrdinalIgnoreCase) && string.Equals(mm, srcPos, StringComparison.OrdinalIgnoreCase));
                    }
                    if (!intact)
                        ctx.DynamicBranchCutoffs[elecId] = true;
                }
            }

            // 3. Apply 4-state H-bridge logic (driver_hbridge: IN1/IN2 driven by sensors or control channels)
            foreach (var hb in assembly.Instances.Where(b => b != null && string.Equals(b.Type, "driver_hbridge", StringComparison.OrdinalIgnoreCase)))
            {
                var rds = Math.Max(0.02, MechanicalPhysicsCalculator.GetParam(hb, "rdsOnOhm", 0.15));
                var vIn1 = readSignalVolts(hb.Id, "IN1");
                var vIn2 = readSignalVolts(hb.Id, "IN2");
                var dIn1 = readDutyCycle(hb.Id, "IN1");
                var dIn2 = readDutyCycle(hb.Id, "IN2");
                var hasSensorIn1 = vIn1 >= 0.0;
                var hasSensorIn2 = vIn2 >= 0.0;

                // Determine driven motors on this H-bridge
                var hbMotors = plan.Actuators.Where(a => string.Equals(a.PowerDriverBlockId, hb.Id, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hbMotors.Count == 0) continue;

                if (ctx.DynamicExtraSeriesResistanceOhm == null)
                    ctx.DynamicExtraSeriesResistanceOhm = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var act in hbMotors)
                {
                    var eid = !string.IsNullOrEmpty(act.ElectricalBlockId) ? act.ElectricalBlockId : act.BlockId;
                    double curR;
                    ctx.DynamicExtraSeriesResistanceOhm.TryGetValue(eid, out curR);
                    ctx.DynamicExtraSeriesResistanceOhm[eid] = curR + rds * 2.0; // High-side + Low-side FET Rds_on
                }

                // Continuous PWM / PID duty-cycle modulation when IN1 or IN2 is driven by ctrl_pwm / ctrl_pid / analog ctrl_script
                if (dIn1.HasValue || dIn2.HasValue)
                {
                    var cmd = (dIn1.HasValue ? dIn1.Value : 0.0) - (dIn2.HasValue ? dIn2.Value : 0.0);
                    cmd = Math.Max(-1.0, Math.Min(1.0, cmd));
                    if (ctx.BranchCommandOverrides == null)
                        ctx.BranchCommandOverrides = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    foreach (var act in hbMotors)
                    {
                        var eid = !string.IsNullOrEmpty(act.ElectricalBlockId) ? act.ElectricalBlockId : act.BlockId;
                        ctx.BranchCommandOverrides[eid] = cmd;
                    }
                    continue;
                }

                if (!hasSensorIn1 && !hasSensorIn2) continue;

                // 4-state H-bridge truth table:
                //   IN1=H, IN2=L -> Forward (+1)
                //   IN1=L, IN2=H -> Reverse (-1)
                //   IN1=H, IN2=H -> Active dynamic brake
                //   IN1=L, IN2=L -> Coast (cutoff)
                // When only one input (IN2) is wired to a feedback sensor while IN1 is unwired,
                // default IN1=HIGH when running forward so sensor trigger on IN2 enters Brake (H,H) or Reverse (param mode=1).
                var mode = (int)Math.Round(MechanicalPhysicsCalculator.GetParam(hb, "triggerMode", 1.0)); // 0=brake, 1=reverse, 2=stop
                var in1High = hasSensorIn1 ? (vIn1 >= 2.0) : (mode == 1 ? !(vIn2 >= 2.0) : (mode == 0));
                var in2High = hasSensorIn2 ? (vIn2 >= 2.0) : false;

                if (in1High && in2High)
                {
                    if (ctx.DynamicActiveBrake == null) ctx.DynamicActiveBrake = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                    foreach (var act in hbMotors)
                    {
                        var eid = !string.IsNullOrEmpty(act.ElectricalBlockId) ? act.ElectricalBlockId : act.BlockId;
                        ctx.DynamicActiveBrake[eid] = true;
                    }
                }
                else if (!in1High && !in2High)
                {
                    if (ctx.DynamicBranchCutoffs == null) ctx.DynamicBranchCutoffs = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                    foreach (var act in hbMotors)
                    {
                        var eid = !string.IsNullOrEmpty(act.ElectricalBlockId) ? act.ElectricalBlockId : act.BlockId;
                        ctx.DynamicBranchCutoffs[eid] = true;
                    }
                }
                else if (!in1High && in2High)
                {
                    if (ctx.DynamicPolarityOverrides == null) ctx.DynamicPolarityOverrides = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var act in hbMotors)
                    {
                        var eid = !string.IsNullOrEmpty(act.ElectricalBlockId) ? act.ElectricalBlockId : act.BlockId;
                        ctx.DynamicPolarityOverrides[eid] = -1;
                    }
                }
            }

            // 4. Couple hinge_servo SIG terminal & stepper_motor STEP/DIR/EN pulses from closed-loop control blocks
            foreach (var b in assembly.Instances)
            {
                if (b == null) continue;
                var t = (b.Type ?? "").ToLowerInvariant();
                if (t == "hinge_servo")
                {
                    var sigDuty = readDutyCycle(b.Id, "SIG");
                    var sigV = readSignalVolts(b.Id, "SIG");
                    if (sigDuty.HasValue || sigV >= 0.0)
                    {
                        var cmd = sigDuty.HasValue
                            ? (sigDuty.Value < 0.0 ? Math.Max(-1.0, Math.Min(1.0, sigDuty.Value)) : Math.Max(-1.0, Math.Min(1.0, sigDuty.Value * 2.0 - 1.0)))
                            : Math.Max(-1.0, Math.Min(1.0, (sigV / 5.0) * 2.0 - 1.0));
                        if (ctx.BranchCommandOverrides == null)
                            ctx.BranchCommandOverrides = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                        ctx.BranchCommandOverrides[b.Id] = cmd;
                    }
                }
                else if (t == "stepper_motor")
                {
                    var vStep = readSignalVolts(b.Id, "STEP");
                    var vDir = readSignalVolts(b.Id, "DIR");
                    var vEn = readSignalVolts(b.Id, "EN");
                    var enActive = vEn < 0.0 || vEn >= 2.5;
                    var stepDeg = Math.Max(0.05, Math.Min(90.0, MechanicalPhysicsCalculator.GetParam(b, "stepAngleDeg", 1.8)));
                    var gear = Math.Max(0.1, MechanicalPhysicsCalculator.GetParam(b, "gearRatio", 1.0));
                    var invertDir = MechanicalPhysicsCalculator.GetParam(b, "invertDir", 0.0) > 0.5;
                    double curAngle;
                    session.StepperAngleRad.TryGetValue(b.Id, out curAngle);
                    if (vStep >= 0.0)
                    {
                        var stepHigh = vStep >= 2.5;
                        bool prevHigh;
                        session.StepperPrevStepHigh.TryGetValue(b.Id, out prevHigh);
                        session.StepperPrevStepHigh[b.Id] = stepHigh;
                        if (enActive && stepHigh && !prevHigh)
                        {
                            var dir = (vDir >= 2.5) ? -1.0 : 1.0;
                            if (invertDir) dir = -dir;
                            curAngle += dir * (stepDeg * Math.PI / 180.0 / gear);
                            session.StepperAngleRad[b.Id] = curAngle;
                        }
                        if (ctx.StepperTargetAnglesRad == null)
                            ctx.StepperTargetAnglesRad = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                        ctx.StepperTargetAnglesRad[b.Id] = curAngle;
                    }
                }
            }

            return sensorReadings.Count > 0 ? sensorReadings.ToArray() : null;
        }

        internal static void UpdateProtectionAfterCoupling(BlockAssembly assembly, CompiledMachinePlan plan,
            MuJoCoSession session, ActuatorBranchReading[] branches, DomainBusReading[] domains, double dt)
        {
            if (assembly == null || assembly.Instances == null || session == null || domains == null) return;
            var fuses = assembly.Instances.Where(b => b != null && string.Equals(b.Type, "fuse_breaker", StringComparison.OrdinalIgnoreCase)).ToList();
            if (fuses.Count == 0) return;

            var wireMap = BlockCircuitSync.BuildWireNetMap(assembly);
            // Build conductive map with switches & fuses closed to associate each fuse with its domain(s)
            var condUF = BlockCircuitSync.BuildWireNetMap(assembly);
            foreach (var b in assembly.Instances)
            {
                if (b == null) continue;
                var t = (b.Type ?? "").ToLowerInvariant();
                if (t == "switch_toggle") condUF.Union(BlockCircuitSync.TermKey(b.Id, "IN"), BlockCircuitSync.TermKey(b.Id, "OUT"));
                else if (t == "fuse_breaker") condUF.Union(BlockCircuitSync.TermKey(b.Id, "IN"), BlockCircuitSync.TermKey(b.Id, "OUT"));
                else if (t == "power_mosfet") condUF.Union(BlockCircuitSync.TermKey(b.Id, "D"), BlockCircuitSync.TermKey(b.Id, "S"));
                else if (t == "sensor_bumper" || t == "sensor_limit") condUF.Union(BlockCircuitSync.TermKey(b.Id, "COM"), BlockCircuitSync.TermKey(b.Id, "NC"));
            }

            foreach (var fuse in fuses)
            {
                var rated = Math.Max(0.1, MechanicalPhysicsCalculator.GetParam(fuse, "ratedCurrentAmps", 5.0));
                var tripTime = Math.Max(0.002, MechanicalPhysicsCalculator.GetParam(fuse, "tripTimeSeconds", 0.04));
                var autoReset = MechanicalPhysicsCalculator.GetParam(fuse, "autoReset", 0.0) > 0.5;
                var fuseNet = condUF.FindTerminal(fuse.Id, "IN");

                // Sum current of the domain(s) sharing this fuse's rail
                double fuseCurrent = 0.0;
                DomainBusReading matchedDomain = null;
                foreach (var dom in domains)
                {
                    if (dom == null || string.IsNullOrEmpty(dom.SourceBlockId)) continue;
                    var srcPos = condUF.FindTerminal(dom.SourceBlockId, "+");
                    var srcNeg = condUF.FindTerminal(dom.SourceBlockId, "-");
                    if (string.Equals(fuseNet, srcPos, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(fuseNet, srcNeg, StringComparison.OrdinalIgnoreCase))
                    {
                        fuseCurrent += Math.Abs(dom.TotalCurrentAmps);
                        matchedDomain = dom;
                    }
                }

                // If fuse is on a single branch downstream of a driver, check matching branch currents
                if (fuseCurrent <= 1e-9 && branches != null)
                {
                    var fIn = wireMap.FindTerminal(fuse.Id, "IN");
                    var fOut = wireMap.FindTerminal(fuse.Id, "OUT");
                    foreach (var br in branches)
                    {
                        if (br == null || string.IsNullOrEmpty(br.ElectricalBlockId)) continue;
                        var mp = wireMap.FindTerminal(br.ElectricalBlockId, "M+");
                        var mm = wireMap.FindTerminal(br.ElectricalBlockId, "M-");
                        if (string.Equals(mp, fIn, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(mp, fOut, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(mm, fIn, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(mm, fOut, StringComparison.OrdinalIgnoreCase))
                        {
                            fuseCurrent += Math.Abs(br.ArmatureCurrentAmps);
                        }
                    }
                }

                double accum;
                session.FuseThermalAccumSeconds.TryGetValue(fuse.Id, out accum);
                if (session.TrippedFuses.Contains(fuse.Id))
                {
                    if (matchedDomain != null) matchedDomain.OvercurrentTripped = true;
                    if (autoReset)
                    {
                        accum = Math.Max(0.0, accum - dt * 0.5);
                        session.FuseThermalAccumSeconds[fuse.Id] = accum;
                        if (accum <= 0.0) session.TrippedFuses.Remove(fuse.Id);
                    }
                    continue;
                }

                if (fuseCurrent > rated)
                {
                    var ratio = fuseCurrent / rated;
                    accum += dt * ratio * ratio;
                    if (accum >= tripTime)
                    {
                        session.TrippedFuses.Add(fuse.Id);
                        if (matchedDomain != null) matchedDomain.OvercurrentTripped = true;
                    }
                }
                else
                {
                    accum = Math.Max(0.0, accum - dt * 0.5);
                }
                session.FuseThermalAccumSeconds[fuse.Id] = accum;
            }
        }

        private static bool HasWireOnTerminal(BlockAssembly assembly, string blockId, string terminal)
        {
            if (assembly.Wires == null) return false;
            foreach (var w in assembly.Wires)
            {
                if (w == null) continue;
                if ((string.Equals(w.FromBlockId, blockId, StringComparison.OrdinalIgnoreCase) && string.Equals(w.FromTerminal, terminal, StringComparison.OrdinalIgnoreCase)) ||
                    (string.Equals(w.ToBlockId, blockId, StringComparison.OrdinalIgnoreCase) && string.Equals(w.ToTerminal, terminal, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            return false;
        }

        private static void ApplyDutyToConnectedMotors(BlockAssembly assembly, CompiledMachinePlan plan,
            string partId, double duty, CouplingStepContext ctx)
        {
            if (plan == null || plan.Actuators == null) return;
            var wireMap = BlockCircuitSync.BuildWireNetMap(assembly);
            var def = BlockCatalog.Get(assembly.FindBlock(partId).Type);
            if (def.Terminals == null) return;
            var partNets = new HashSet<string>(def.Terminals.Select(t => wireMap.FindTerminal(partId, t)), StringComparer.OrdinalIgnoreCase);

            if (ctx.BranchCommandOverrides == null)
                ctx.BranchCommandOverrides = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

            var clamped = Math.Max(0.0, Math.Min(1.0, duty));
            foreach (var act in plan.Actuators)
            {
                var eid = !string.IsNullOrEmpty(act.ElectricalBlockId) ? act.ElectricalBlockId : act.BlockId;
                var mp = wireMap.FindTerminal(eid, "M+");
                var mm = wireMap.FindTerminal(eid, "M-");
                if (partNets.Contains(mp) || partNets.Contains(mm))
                    ctx.BranchCommandOverrides[eid] = clamped;
            }
        }

        private static void AddSeriesResistanceToConnectedMotors(BlockAssembly assembly, CompiledMachinePlan plan,
            string partId, double extraOhms, CouplingStepContext ctx)
        {
            if (extraOhms <= 0 || plan == null || plan.Actuators == null) return;
            var wireMap = BlockCircuitSync.BuildWireNetMap(assembly);
            var def = BlockCatalog.Get(assembly.FindBlock(partId).Type);
            if (def.Terminals == null) return;
            var partNets = new HashSet<string>(def.Terminals.Select(t => wireMap.FindTerminal(partId, t)), StringComparer.OrdinalIgnoreCase);

            if (ctx.DynamicExtraSeriesResistanceOhm == null)
                ctx.DynamicExtraSeriesResistanceOhm = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

            foreach (var act in plan.Actuators)
            {
                var eid = !string.IsNullOrEmpty(act.ElectricalBlockId) ? act.ElectricalBlockId : act.BlockId;
                var mp = wireMap.FindTerminal(eid, "M+");
                var mm = wireMap.FindTerminal(eid, "M-");
                if (partNets.Contains(mp) || partNets.Contains(mm))
                {
                    double cur;
                    ctx.DynamicExtraSeriesResistanceOhm.TryGetValue(eid, out cur);
                    ctx.DynamicExtraSeriesResistanceOhm[eid] = cur + extraOhms;
                }
            }
        }

        private static void ComputeBlockWorldPose(BlockInstance b, double g, CompiledMachinePlan plan, BodyPose[] poses,
            Dictionary<string, int> blockToBodyIdx, out double wx, out double wy, out double wz, out double fx, out double fy, out double fz)
        {
            var sz = BlockAssembly.EffectiveSize(b);
            var lx = (b.X + sz[0] * 0.5) * g;
            var ly = (b.Y + sz[1] * 0.5) * g;
            var lz = (b.Z + sz[2] * 0.5) * g;
            var localFwd = BlockOrientation.RotateVector(b.Orient, 1, 0, 0);

            int bi;
            if (blockToBodyIdx.TryGetValue(b.Id, out bi) && bi >= 0 && bi < poses.Length)
            {
                var body = plan.Bodies[bi];
                var p = poses[bi];
                var rx = lx - body.LocalOriginX;
                var ry = ly - body.LocalOriginY;
                var rz = lz - body.LocalOriginZ;
                RotateByQuat(p.Qw, p.Qx, p.Qy, p.Qz, rx, ry, rz, out wx, out wy, out wz);
                wx += p.X; wy += p.Y; wz += p.Z;
                RotateByQuat(p.Qw, p.Qx, p.Qy, p.Qz, localFwd[0], localFwd[1], localFwd[2], out fx, out fy, out fz);
            }
            else
            {
                wx = lx; wy = ly; wz = lz;
                fx = localFwd[0]; fy = localFwd[1]; fz = localFwd[2];
            }
            var fl = Math.Sqrt(fx * fx + fy * fy + fz * fz);
            if (fl > 1e-9) { fx /= fl; fy /= fl; fz /= fl; } else { fx = 1; fy = 0; fz = 0; }
        }

        internal static void RotateByQuat(double qw, double qx, double qy, double qz,
            double vx, double vy, double vz, out double rx, out double ry, out double rz)
        {
            // q * v * q^-1
            var tx = 2.0 * (qy * vz - qz * vy);
            var ty = 2.0 * (qz * vx - qx * vz);
            var tz = 2.0 * (qx * vy - qy * vx);
            rx = vx + qw * tx + (qy * tz - qz * ty);
            ry = vy + qw * ty + (qz * tx - qx * tz);
            rz = vz + qw * tz + (qx * ty - qy * tx);
        }

        private static double ComputeMinDistanceToObstacles(double wx, double wy, double wz, List<TerrainObstacle> obstacles, double slopeRad)
        {
            var best = double.PositiveInfinity;
            var hasSlope = Math.Abs(slopeRad) > 1e-6;
            var slopeTan = hasSlope ? Math.Tan(slopeRad) : 0.0;
            foreach (var obs in obstacles)
            {
                if (obs == null) continue;
                var baseZ = hasSlope ? obs.X * slopeTan : 0.0;
                var yaw = -obs.YawDegrees * Math.PI / 180.0;
                var dx = wx - obs.X;
                var dy = wy - obs.Y;
                var lx = dx * Math.Cos(yaw) - dy * Math.Sin(yaw);
                var ly = dx * Math.Sin(yaw) + dy * Math.Cos(yaw);
                var lz = wz - (baseZ + obs.HeightZ * 0.5);
                var qx = Math.Max(0.0, Math.Abs(lx) - obs.LengthX * 0.5);
                var qy = Math.Max(0.0, Math.Abs(ly) - obs.WidthY * 0.5);
                var qz = Math.Max(0.0, Math.Abs(lz) - obs.HeightZ * 0.5);
                var dist = Math.Sqrt(qx * qx + qy * qy + qz * qz);
                if (dist < best) best = dist;
            }
            return best;
        }

        private static double ComputeMinDistanceToOtherBodies(string selfBlockId, double wx, double wy, double wz,
            CompiledMachinePlan plan, BodyPose[] poses, Dictionary<string, int> blockToBodyIdx, double g)
        {
            int selfBody = -1;
            blockToBodyIdx.TryGetValue(selfBlockId, out selfBody);
            var best = double.PositiveInfinity;
            for (var bi = 0; bi < plan.Bodies.Count && bi < poses.Length; bi++)
            {
                if (bi == selfBody) continue;
                var body = plan.Bodies[bi];
                if (body == null || body.Blocks == null || body.Blocks.Count == 0) continue;
                if (body.BodyName == null || !body.BodyName.StartsWith("chassis_", StringComparison.OrdinalIgnoreCase)) continue;
                var p = poses[bi];
                // Approximate other chassis AABB in its local frame
                double minX = double.MaxValue, maxX = double.MinValue;
                double minY = double.MaxValue, maxY = double.MinValue;
                double minZ = double.MaxValue, maxZ = double.MinValue;
                foreach (var blk in body.Blocks)
                {
                    var sz = BlockAssembly.EffectiveSize(blk);
                    minX = Math.Min(minX, blk.X * g - body.LocalOriginX);
                    maxX = Math.Max(maxX, (blk.X + sz[0]) * g - body.LocalOriginX);
                    minY = Math.Min(minY, blk.Y * g - body.LocalOriginY);
                    maxY = Math.Max(maxY, (blk.Y + sz[1]) * g - body.LocalOriginY);
                    minZ = Math.Min(minZ, blk.Z * g - body.LocalOriginZ);
                    maxZ = Math.Max(maxZ, (blk.Z + sz[2]) * g - body.LocalOriginZ);
                }
                double lx, ly, lz;
                RotateByQuat(p.Qw, -p.Qx, -p.Qy, -p.Qz, wx - p.X, wy - p.Y, wz - p.Z, out lx, out ly, out lz);
                var qx = Math.Max(0.0, Math.Max(minX - lx, lx - maxX));
                var qy = Math.Max(0.0, Math.Max(minY - ly, ly - maxY));
                var qz = Math.Max(0.0, Math.Max(minZ - lz, lz - maxZ));
                var dist = Math.Sqrt(qx * qx + qy * qy + qz * qz);
                if (dist < best) best = dist;
            }
            return best;
        }

        private static double RaycastObstaclesAndBodies(string selfBlockId, double ox, double oy, double oz,
            double dx, double dy, double dz, double maxRange, List<TerrainObstacle> obstacles, double slopeRad,
            CompiledMachinePlan plan, BodyPose[] poses, Dictionary<string, int> blockToBodyIdx, double g)
        {
            var best = maxRange;
            var hasSlope = Math.Abs(slopeRad) > 1e-6;
            var slopeTan = hasSlope ? Math.Tan(slopeRad) : 0.0;

            foreach (var obs in obstacles)
            {
                if (obs == null) continue;
                var baseZ = hasSlope ? obs.X * slopeTan : 0.0;
                var yaw = -obs.YawDegrees * Math.PI / 180.0;
                var c = Math.Cos(yaw);
                var s = Math.Sin(yaw);

                var rx = ox - obs.X;
                var ry = oy - obs.Y;
                var rz = oz - (baseZ + obs.HeightZ * 0.5);
                var loX = rx * c - ry * s;
                var loY = rx * s + ry * c;
                var loZ = rz;
                var ldX = dx * c - dy * s;
                var ldY = dx * s + dy * c;
                var ldZ = dz;

                double tHit;
                if (RayIntersectsAabb(loX, loY, loZ, ldX, ldY, ldZ,
                    -obs.LengthX * 0.5, obs.LengthX * 0.5,
                    -obs.WidthY * 0.5, obs.WidthY * 0.5,
                    -obs.HeightZ * 0.5, obs.HeightZ * 0.5, best, out tHit))
                {
                    if (tHit < best) best = tHit;
                }
            }

            // Also raycast against other chassis bodies
            int selfBody = -1;
            blockToBodyIdx.TryGetValue(selfBlockId, out selfBody);
            for (var bi = 0; bi < plan.Bodies.Count && bi < poses.Length; bi++)
            {
                if (bi == selfBody) continue;
                var body = plan.Bodies[bi];
                if (body == null || body.Blocks == null || body.Blocks.Count == 0) continue;
                if (body.BodyName == null || !body.BodyName.StartsWith("chassis_", StringComparison.OrdinalIgnoreCase)) continue;
                var p = poses[bi];
                double minX = double.MaxValue, maxX = double.MinValue;
                double minY = double.MaxValue, maxY = double.MinValue;
                double minZ = double.MaxValue, maxZ = double.MinValue;
                foreach (var blk in body.Blocks)
                {
                    var sz = BlockAssembly.EffectiveSize(blk);
                    minX = Math.Min(minX, blk.X * g - body.LocalOriginX);
                    maxX = Math.Max(maxX, (blk.X + sz[0]) * g - body.LocalOriginX);
                    minY = Math.Min(minY, blk.Y * g - body.LocalOriginY);
                    maxY = Math.Max(maxY, (blk.Y + sz[1]) * g - body.LocalOriginY);
                    minZ = Math.Min(minZ, blk.Z * g - body.LocalOriginZ);
                    maxZ = Math.Max(maxZ, (blk.Z + sz[2]) * g - body.LocalOriginZ);
                }
                double loX, loY, loZ, ldX, ldY, ldZ;
                RotateByQuat(p.Qw, -p.Qx, -p.Qy, -p.Qz, ox - p.X, oy - p.Y, oz - p.Z, out loX, out loY, out loZ);
                RotateByQuat(p.Qw, -p.Qx, -p.Qy, -p.Qz, dx, dy, dz, out ldX, out ldY, out ldZ);
                double tHit;
                if (RayIntersectsAabb(loX, loY, loZ, ldX, ldY, ldZ, minX, maxX, minY, maxY, minZ, maxZ, best, out tHit))
                {
                    if (tHit < best) best = tHit;
                }
            }
            return best;
        }

        private static bool RayIntersectsAabb(double ox, double oy, double oz, double dx, double dy, double dz,
            double minX, double maxX, double minY, double maxY, double minZ, double maxZ, double maxT, out double hitT)
        {
            hitT = maxT;
            double tMin = 0.0;
            double tMax = maxT;
            if (!Slab(ox, dx, minX, maxX, ref tMin, ref tMax)) return false;
            if (!Slab(oy, dy, minY, maxY, ref tMin, ref tMax)) return false;
            if (!Slab(oz, dz, minZ, maxZ, ref tMin, ref tMax)) return false;
            hitT = tMin;
            return tMin >= 0.0 && tMin <= maxT;
        }

        private static bool Slab(double o, double d, double minB, double maxB, ref double tMin, ref double tMax)
        {
            if (Math.Abs(d) < 1e-12) return o >= minB && o <= maxB;
            var invD = 1.0 / d;
            var t0 = (minB - o) * invD;
            var t1 = (maxB - o) * invD;
            if (t0 > t1) { var tmp = t0; t0 = t1; t1 = tmp; }
            if (t0 > tMin) tMin = t0;
            if (t1 < tMax) tMax = t1;
            return tMin <= tMax;
        }
    }
}
