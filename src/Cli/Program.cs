using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using ElectroForge.Core;

namespace ElectroForge.Cli
{
    internal static class Program
    {
        private static readonly Dictionary<string, string> SamplesByKey = new Dictionary<string, string> {
            { "divider", Samples.Divider }, { "rc", Samples.Rc }, { "rl", Samples.Rl },
            { "light", Samples.Lamp }, { "fan", Samples.Fan }, { "fault", Samples.Fault }, { "rectifier", Samples.Rectifier },
            { "three-phase", Samples.ThreePhase }
        };

        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            var solver = new SpiceSolver(SpiceSolver.Find());
            try
            {
                var command = args.Length > 0 ? args[0] : "";
                switch (command)
                {
                    case "sample":
                        Require(args, 3);
                        string name;
                        if (!SamplesByKey.TryGetValue(args[1], out name)) throw new ArgumentException("未知示例。");
                        ProjectStore.Save(args[2], Samples.Create(name));
                        break;
                    case "simulate":
                        Require(args, 3);
                        Emit(solver.Run(ProjectStore.Load(args[1]), args[2]));
                        break;
                    case "logic-capture":
                        Require(args, 4);
                        Emit(LogicCapture.FromTransient(solver.Run(ProjectStore.Load(args[1]), "tran"),
                            args[2].Split(','), ParseNumber(args[3])));
                        break;
                    case "monte-carlo":
                        Require(args, 6);
                        Emit(MonteCarlo.Run(solver, ProjectStore.Load(args[1]), args[2],
                            int.Parse(args[3], CultureInfo.InvariantCulture), int.Parse(args[4], CultureInfo.InvariantCulture),
                            ParseNumber(args[5])));
                        break;
                    case "sweep-parameter":
                        Require(args, 7);
                        Emit(SimulationSweeps.Parameter(solver, ProjectStore.Load(args[1]), args[2], args[3],
                            ParseNumber(args[4]), ParseNumber(args[5]), ParseNumber(args[6])));
                        break;
                    case "sweep-temperature":
                        Require(args, 6);
                        Emit(SimulationSweeps.Temperature(solver, ProjectStore.Load(args[1]), args[2],
                            ParseNumber(args[3]), ParseNumber(args[4]), ParseNumber(args[5])));
                        break;
                    case "validate":
                        Require(args, 2);
                        Circuit.Validate(ProjectStore.Load(args[1]), true);
                        Console.WriteLine("工程已通过校验。");
                        break;
                    case "erc":
                        Require(args, 2);
                        var issues = ElectricalRules.Check(ProjectStore.Load(args[1]));
                        Emit(issues);
                        return issues.Any(issue => issue.Severity == "error") ? 1 : 0;
                    case "power":
                        Require(args, 2);
                        Emit(PowerReport.Calculate(ProjectStore.Load(args[1]), solver));
                        break;
                    case "ac-power":
                        Require(args, 2);
                        Emit(PowerReport.CalculateAc(ProjectStore.Load(args[1]), solver));
                        break;
                    case "course-list":
                        Emit(CourseCases.All);
                        break;
                    case "course-export":
                        Require(args, 3);
                        ProjectStore.Save(args[2], CourseCases.Create(args[1]));
                        break;
                    case "course-verify":
                        Require(args, 2);
                        if (string.Equals(args[1], "all", StringComparison.OrdinalIgnoreCase))
                        {
                            var allReports = CourseCases.VerifyAll(solver);
                            Emit(allReports);
                            return allReports.All(r => r.Passed) ? 0 : 1;
                        }
                        var singleReport = CourseCases.Verify(args[1], solver);
                        Emit(singleReport);
                        return singleReport.Passed ? 0 : 1;
                    case "report":
                        if (args.Length < 2 || args.Length > 3) throw new ArgumentException("用法：report <工程> [分析模式]");
                        Emit(LabReport.Generate(ProjectStore.Load(args[1]), solver, args.Length == 3 ? args[2] : null));
                        break;
                    case "export-report":
                        if (args.Length < 3 || args.Length > 4) throw new ArgumentException("用法：export-report <工程> <输出.md> [分析模式]");
                        var mdReport = LabReport.Generate(ProjectStore.Load(args[1]), solver, args.Length == 4 ? args[3] : null);
                        File.WriteAllText(args[2], mdReport.Markdown, new UTF8Encoding(true));
                        break;
                    case "assemble-car":
                    {
                        if (args.Length < 2 || args.Length > 5) throw new ArgumentException("用法：assemble-car <输出.efproj> [电压V] [底盘质量kg] [坡度deg]");
                        var volts = args.Length >= 3 ? ParseNumber(args[2]) : 12.0;
                        var mass = args.Length >= 4 ? ParseNumber(args[3]) : 1.8;
                        var slope = args.Length >= 5 ? ParseNumber(args[4]) : 0.0;
                        var car = MechanicalBuilder.AssembleDualMotorCar("双电机差速电动小车", volts, mass, slope);
                        ProjectStore.Save(args[1], car);
                        Emit(car);
                        break;
                    }
                    case "set-mechanical":
                    {
                        Require(args, 5);
                        var mechProj = ProjectStore.Load(args[1]);
                        if (mechProj.Mechanical == null) throw new InvalidDataException("工程未包含机械装配定义。");
                        var field = args[3].ToLowerInvariant();
                        var val = ParseNumber(args[4]);
                        if (field == "slope") mechProj.Mechanical.Environment.SlopeDegrees = val;
                        else if (field == "friction") mechProj.Mechanical.Environment.GroundFriction = val;
                        else if (field == "mass")
                        {
                            var chassis = mechProj.Mechanical.Bodies.FirstOrDefault(b => b.Role == "chassis") ?? mechProj.Mechanical.Bodies.First();
                            chassis.MassKg = val;
                        }
                        else if (field == "block-left" || field == "block-right")
                        {
                            var side = field == "block-left" ? "left" : "right";
                            var link = mechProj.Mechanical.MotorLinks.First(l => string.Equals(l.Side, side, StringComparison.OrdinalIgnoreCase));
                            var joint = mechProj.Mechanical.Joints.First(j => string.Equals(j.Id, link.JointId, StringComparison.OrdinalIgnoreCase));
                            joint.Blocked = val != 0;
                        }
                        else throw new ArgumentException("支持 slope、friction、mass、block-left、block-right。");
                        ProjectStore.Save(args[2], mechProj);
                        Emit(mechProj);
                        break;
                    }
                    case "sim-mechanical":
                        Require(args, 2);
                        Emit(ElectromechanicalSim.Run(ProjectStore.Load(args[1]), SpiceSolver.Find()));
                        break;
                    case "blocks-demo":
                    {
                        Require(args, 2);
                        var demoProj = Project.Create("Forge3D 积木示例小车");
                        demoProj.Blocks = BlockAssembly.DemoCar();
                        ProjectStore.Save(args[1], demoProj);
                        Emit(demoProj.Blocks.Summarize());
                        break;
                    }
                    case "blocks-summary":
                    {
                        Require(args, 2);
                        var bProj = ProjectStore.Load(args[1]);
                        if (bProj.Blocks == null) throw new InvalidDataException("工程未包含积木装配（blocks）。");
                        Emit(bProj.Blocks.Summarize());
                        break;
                    }
                    case "export-mjcf":
                    {
                        Require(args, 3);
                        var bProj = ProjectStore.Load(args[1]);
                        if (bProj.Blocks == null) throw new InvalidDataException("工程未包含积木装配（blocks）。");
                        var xml = bProj.Blocks.ToMjcf(bProj.Name);
                        File.WriteAllText(args[2], xml, new UTF8Encoding(false));
                        Emit(bProj.Blocks.Summarize());
                        break;
                    }
                    case "blocks-catalog":
                        Emit(BlockCatalog.All.ToArray());
                        break;
                    case "blocks-presets":
                        Emit(BlockEnvironment.AllPresets());
                        break;
                    case "blocks-visuals":
                    {
                        if (args.Length == 1) Emit(BlockVisualCatalog.DescribeAll());
                        else if (args.Length == 2 || args.Length == 3)
                            Emit(BlockVisualCatalog.Describe(args[1], args.Length == 3 ? ParseNumber(args[2]) : 0.0));
                        else throw new ArgumentException("用法：blocks-visuals [积木类型] [活动状态值]");
                        break;
                    }
                    case "blocks-stability":
                    {
                        Require(args, 2);
                        var stProj = ProjectStore.Load(args[1]);
                        if (stProj.Blocks == null) throw new InvalidDataException("工程未包含积木装配（blocks）。");
                        Emit(stProj.Blocks.ComputeStability());
                        break;
                    }
                    case "blocks-env":
                    {
                        if (args.Length < 4 || args.Length > 7)
                            throw new ArgumentException("用法：blocks-env <工程> <输出> <preset|custom> [坡度deg] [摩擦系数] [重力m/s2]");
                        var ep = ProjectStore.Load(args[1]);
                        if (ep.Blocks == null) throw new InvalidDataException("工程未包含积木装配（blocks）。");
                        BlockEnvironment env;
                        if (string.Equals(args[3], "custom", StringComparison.OrdinalIgnoreCase))
                        {
                            env = ep.Blocks.Environment ?? BlockEnvironment.Default();
                            env.Preset = "custom";
                        }
                        else
                        {
                            env = BlockEnvironment.FromPreset(args[3]);
                        }
                        if (args.Length >= 5 && args[4] != "-") env.SlopeDegrees = ParseNumber(args[4]);
                        if (args.Length >= 6 && args[5] != "-") env.GroundFriction = ParseNumber(args[5]);
                        if (args.Length >= 7 && args[6] != "-") env.GravityMps2 = ParseNumber(args[6]);
                        ep.Blocks.Environment = env;
                        ep.Blocks.Validate();
                        ProjectStore.Save(args[2], ep);
                        Emit(env);
                        break;
                    }
                    case "blocks-run":
                    {
                        if (args.Length < 2 || args.Length > 6)
                            throw new ArgumentException("用法：blocks-run <工程> [时长秒] [油门] [转向] [输出.csv]");
                        var rp = ProjectStore.Load(args[1]);
                        if (rp.Blocks == null) throw new InvalidDataException("工程未包含积木装配（blocks）。");
                        var dur = args.Length >= 3 ? ParseNumber(args[2]) : 1.2;
                        var thr = args.Length >= 4 ? ParseNumber(args[3]) : 1.0;
                        var str = args.Length >= 5 ? ParseNumber(args[4]) : 0.0;
                        var csv = args.Length >= 6 ? args[5] : null;
                        Emit(MuJoCoSession.RunCoupledScenario(rp.Blocks, dur, thr, str, true, csv));
                        break;
                    }
                    case "blocks-place":
                    {
                        if (args.Length < 7 || args.Length > 8)
                            throw new ArgumentException("用法：blocks-place <工程> <输出> <类型> <x> <y> <z> [朝向0-23]");
                        var bp = ProjectStore.Load(args[1]);
                        if (bp.Blocks == null) bp.Blocks = BlockAssembly.Create();
                        var orient = args.Length == 8 ? int.Parse(args[7], CultureInfo.InvariantCulture) : 0;
                        var placed = bp.Blocks.Place(args[3],
                            int.Parse(args[4], CultureInfo.InvariantCulture),
                            int.Parse(args[5], CultureInfo.InvariantCulture),
                            int.Parse(args[6], CultureInfo.InvariantCulture), orient);
                        ProjectStore.Save(args[2], bp);
                        Emit(placed);
                        break;
                    }
                    case "blocks-wire":
                    {
                        Require(args, 7);
                        var bw = ProjectStore.Load(args[1]);
                        if (bw.Blocks == null) throw new InvalidDataException("工程未包含积木装配（blocks）。");
                        var wire = bw.Blocks.Wire(args[3], args[4], args[5], args[6]);
                        ProjectStore.Save(args[2], bw);
                        Emit(wire);
                        break;
                    }
                    case "blocks-sync":
                    {
                        Require(args, 3);
                        var sp = ProjectStore.Load(args[1]);
                        if (sp.Blocks == null) throw new InvalidDataException("工程未包含积木装配（blocks）。");
                        int syncNets;
                        BlockCircuitSync.SyncToProject(sp.Blocks, sp, out syncNets);
                        ProjectStore.Save(args[2], sp);
                        Emit(BlockCircuitSync.SolveElectrical(sp.Blocks, solver));
                        break;
                    }
                    case "mujoco-probe":
                        Emit(MuJoCoRuntime.Probe());
                        break;
                    case "mujoco-step":
                    {
                        if (args.Length < 2 || args.Length > 3)
                            throw new ArgumentException("用法：mujoco-step <工程> [时长秒]");
                        var mp = ProjectStore.Load(args[1]);
                        if (mp.Blocks == null) throw new InvalidDataException("工程未包含积木装配（blocks）。");
                        var secs = args.Length == 3 ? ParseNumber(args[2]) : 1.0;
                        Emit(MuJoCoRuntime.StepMjcf(mp.Blocks.ToMjcf(mp.Name), secs));
                        break;
                    }
                    case "ai-build-blocks":
                    {
                        if (args.Length < 7 || args.Length > 9)
                            throw new ArgumentException("用法：ai-build-blocks <工程> <输出> <openai|gemini|claude> <endpoint> <model> <goal> [apiKeyEnv|-] [photo.png]");
                        var ap = ProjectStore.Load(args[1]);
                        var key = args.Length >= 8 && args[7] != "-" ? Environment.GetEnvironmentVariable(args[7]) : null;
                        string photoPng = null;
                        if (args.Length == 9 && !string.IsNullOrWhiteSpace(args[8]) && args[8] != "-")
                        {
                            var bytes = File.ReadAllBytes(args[8]);
                            if (bytes.Length < 8 || bytes[0] != 0x89 || bytes[1] != 0x50 || bytes[2] != 0x4E || bytes[3] != 0x47)
                                throw new InvalidDataException("CLI 照片参数目前仅支持 PNG 文件。");
                            photoPng = Convert.ToBase64String(bytes);
                        }
                        var provider = ModelProviderFactory.Create(args[3], args[4], args[5], key, 2048);
                        var run = BlockAgent.Run(ap.Blocks, args[6], provider, 16, null, System.Threading.CancellationToken.None, photoPng);
                        ap.Blocks = run.Draft;
                        ProjectStore.Save(args[2], ap);
                        Emit(run);
                        break;
                    }
                    case "blocks-verify-coupled":
                    {
                        Require(args, 2);
                        var vp = ProjectStore.Load(args[1]);
                        if (vp.Blocks == null) throw new InvalidDataException("工程未包含积木装配（blocks）。");
                        Emit(MuJoCoSession.VerifyWithNgspice(vp.Blocks, solver));
                        break;
                    }
                    case "blocks-optimize":
                    {
                        if (args.Length < 3 || args.Length > 5)
                            throw new ArgumentException("用法：blocks-optimize <工程> <输出> [坡度deg] [目标位移m]");
                        var op = ProjectStore.Load(args[1]);
                        if (op.Blocks == null) throw new InvalidDataException("工程未包含积木装配（blocks）。");
                        var req = MachineRequirement.DefaultClimb();
                        if (args.Length >= 4) req.TargetSlopeDegrees = ParseNumber(args[3]);
                        if (args.Length >= 5) req.MinDistanceMeters = ParseNumber(args[4]);
                        var optRep = BlockAgent.OptimizeForRequirement(op.Blocks, req, solver);
                        op.Blocks = optRep.BestDraft;
                        ProjectStore.Save(args[2], op);
                        Emit(optRep);
                        break;
                    }
                    case "blocks-optimize-arena":
                    {
                        if (args.Length < 3 || args.Length > 5)
                            throw new ArgumentException("用法：blocks-optimize-arena <工程> <输出> [需求描述] [最大轮数]");
                        var op = ProjectStore.Load(args[1]);
                        var goal = args.Length >= 4 ? args[3] : "场地自适应过障与参数优化";
                        var maxIter = args.Length >= 5 ? int.Parse(args[4], CultureInfo.InvariantCulture) : 6;
                        var optRep = SandboxOptimizer.OptimizeForArena(op.Blocks, goal, solver, maxIter);
                        op.Blocks = optRep.BestDraft;
                        ProjectStore.Save(args[2], op);
                        Emit(optRep);
                        break;
                    }
                    case "blocks-predict-trajectory":
                    {
                        if (args.Length < 2 || args.Length > 5)
                            throw new ArgumentException("用法：blocks-predict-trajectory <工程> [时长s] [油门] [转向]");
                        var tp = ProjectStore.Load(args[1]);
                        if (tp.Blocks == null) throw new InvalidDataException("工程未包含积木装配（blocks）。");
                        var dur = args.Length >= 3 ? ParseNumber(args[2]) : 2.0;
                        var thr = args.Length >= 4 ? ParseNumber(args[3]) : 1.0;
                        var str = args.Length >= 5 ? ParseNumber(args[4]) : 0.0;
                        Emit(TrajectoryPredictor.Predict(tp.Blocks, dur, thr, str, true));
                        break;
                    }
                    case "blocks-bind-channel":
                    {
                        if (args.Length < 5 || args.Length > 6)
                            throw new ArgumentException("用法：blocks-bind-channel <工程> <输出> <blockId> <channelName> [reversed]");
                        var cp = ProjectStore.Load(args[1]);
                        if (cp.Blocks == null) throw new InvalidDataException("工程未包含积木装配（blocks）。");
                        var rev = args.Length >= 6 && (args[5] == "1" || string.Equals(args[5], "true", StringComparison.OrdinalIgnoreCase));
                        DriveController.SetChannel(cp.Blocks, args[3], args[4], rev);
                        ProjectStore.Save(args[2], cp);
                        Emit(new { blockId = args[3], channel = args[4], reversed = rev, channels = DriveController.ListChannels(cp.Blocks) });
                        break;
                    }
                    case "benchmark-cosim":
                    {
                        var steps = args.Length >= 2 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 500;
                        Emit(CoSimBenchmark.Run(solver, steps));
                        break;
                    }
                    case "ai-visual-review":
                    {
                        if (args.Length < 6 || args.Length > 7)
                            throw new ArgumentException("用法：ai-visual-review <工程> <截图.png> <openai|gemini|claude> <endpoint> <model> [apiKeyEnv]");
                        var vrProj = ProjectStore.Load(args[1]);
                        if (vrProj.Blocks == null) throw new InvalidDataException("工程未包含积木装配（blocks）。");
                        var pngBytes = File.ReadAllBytes(args[2]);
                        var vKey = args.Length == 7 ? Environment.GetEnvironmentVariable(args[6]) : null;
                        var vProv = ModelProviderFactory.Create(args[3], args[4], args[5], vKey, 1024);
                        Emit(BlockAgent.VisualSelfReview(vrProj.Blocks, pngBytes, vProv, solver));
                        break;
                    }
                    case "blocks-set-param":
                    {
                        Require(args, 6);
                        var bp = ProjectStore.Load(args[1]);
                        if (bp.Blocks == null) throw new InvalidDataException("工程未包含 3D 装配（blocks）。");
                        var updated = bp.Blocks.SetBlockParam(args[3], args[4], ParseNumber(args[5]));
                        ProjectStore.Save(args[2], bp);
                        Emit(updated);
                        break;
                    }
                    case "blocks-set-material":
                    {
                        Require(args, 5);
                        var bp = ProjectStore.Load(args[1]);
                        if (bp.Blocks == null) throw new InvalidDataException("工程未包含 3D 装配（blocks）。");
                        var updated = bp.Blocks.SetBlockMaterial(args[3], args[4]);
                        ProjectStore.Save(args[2], bp);
                        Emit(updated);
                        break;
                    }
                    case "blocks-add-constraint":
                    {
                        if (args.Length < 6 || args.Length > 16)
                            throw new ArgumentException("用法：blocks-add-constraint <工程> <输出> <kind> <parentId> <childId> [ax] [ay] [az] [damping] [stiffness] [gearRatio] [hasLimits] [lowerLimit] [upperLimit] [enabled]");
                        var bp = ProjectStore.Load(args[1]);
                        if (bp.Blocks == null) throw new InvalidDataException("工程未包含 3D 装配（blocks）。");
                        var ax = args.Length > 6 ? ParseNumber(args[6]) : 0.0;
                        var ay = args.Length > 7 ? ParseNumber(args[7]) : 1.0;
                        var az = args.Length > 8 ? ParseNumber(args[8]) : 0.0;
                        var damp = args.Length > 9 ? ParseNumber(args[9]) : 0.015;
                        var stiff = args.Length > 10 ? ParseNumber(args[10]) : 0.0;
                        var gr = args.Length > 11 ? ParseNumber(args[11]) : 0.0;
                        var hasLim = args.Length > 12 && ParseBoolArg(args[12]);
                        var loLim = args.Length > 13 ? ParseNumber(args[13]) : 0.0;
                        var hiLim = args.Length > 14 ? ParseNumber(args[14]) : 0.0;
                        var enabled = args.Length <= 15 || ParseBoolArg(args[15]);
                        var cst = bp.Blocks.AddConstraint(args[3], args[4], args[5], ax, ay, az,
                            hasLimits: hasLim, lowerLimit: loLim, upperLimit: hiLim,
                            damping: damp, stiffness: stiff, gearRatio: gr, enabled: enabled);
                        ProjectStore.Save(args[2], bp);
                        Emit(cst);
                        break;
                    }
                    case "blocks-update-constraint":
                    {
                        if (args.Length < 14 || args.Length > 15)
                            throw new ArgumentException("用法：blocks-update-constraint <工程> <输出> <constraintId> <kind|-> <ax|-> <ay|-> <az|-> <hasLimits|-> <lowerLimit|-> <upperLimit|-> <damping|-> <stiffness|-> <enabled|-> [reverseAxis]");
                        var bp = ProjectStore.Load(args[1]);
                        if (bp.Blocks == null) throw new InvalidDataException("工程未包含 3D 装配（blocks）。");
                        var cid = args[3];
                        var kind = args[4] == "-" ? null : args[4];
                        double? ax = args[5] == "-" ? (double?)null : ParseNumber(args[5]);
                        double? ay = args[6] == "-" ? (double?)null : ParseNumber(args[6]);
                        double? az = args[7] == "-" ? (double?)null : ParseNumber(args[7]);
                        bool? hasLim = args[8] == "-" ? (bool?)null : ParseBoolArg(args[8]);
                        double? loLim = args[9] == "-" ? (double?)null : ParseNumber(args[9]);
                        double? hiLim = args[10] == "-" ? (double?)null : ParseNumber(args[10]);
                        double? damp = args[11] == "-" ? (double?)null : ParseNumber(args[11]);
                        double? stiff = args[12] == "-" ? (double?)null : ParseNumber(args[12]);
                        bool? enabled = args[13] == "-" ? (bool?)null : ParseBoolArg(args[13]);
                        var reverse = args.Length > 14 && args[14] != "-" && ParseBoolArg(args[14]);
                        var updated = bp.Blocks.UpdateConstraint(cid, kind: kind, axisX: ax, axisY: ay, axisZ: az,
                            hasLimits: hasLim, lowerLimit: loLim, upperLimit: hiLim,
                            damping: damp, stiffness: stiff, enabled: enabled);
                        if (reverse) updated = bp.Blocks.ReverseConstraintAxis(cid);
                        ProjectStore.Save(args[2], bp);
                        Emit(updated);
                        break;
                    }
                    case "blocks-set-constraint-enabled":
                    {
                        Require(args, 5);
                        var bp = ProjectStore.Load(args[1]);
                        if (bp.Blocks == null) throw new InvalidDataException("工程未包含 3D 装配（blocks）。");
                        var updated = bp.Blocks.SetConstraintEnabled(args[3], ParseBoolArg(args[4]));
                        ProjectStore.Save(args[2], bp);
                        Emit(updated);
                        break;
                    }
                    case "blocks-remove-constraint":
                    {
                        Require(args, 4);
                        var bp = ProjectStore.Load(args[1]);
                        if (bp.Blocks == null) throw new InvalidDataException("工程未包含 3D 装配（blocks）。");
                        if (!bp.Blocks.RemoveConstraint(args[3]))
                            throw new InvalidDataException("未找到指定机械约束：" + args[3]);
                        ProjectStore.Save(args[2], bp);
                        Emit(new BlockConstraintRemoveOutput
                        {
                            RemovedConstraintId = args[3],
                            RemainingConstraintCount = bp.Blocks.Constraints == null ? 0 : bp.Blocks.Constraints.Count
                        });
                        break;
                    }
                    case "blocks-presim-inspect":
                    {
                        if (args.Length < 2 || args.Length > 3)
                            throw new ArgumentException("用法：blocks-presim-inspect <工程> [powerOn:true|false]");
                        var bp = ProjectStore.Load(args[1]);
                        if (bp.Blocks == null) throw new InvalidDataException("工程未包含 3D 装配（blocks）。");
                        var powerOn = args.Length <= 2 || ParseBoolArg(args[2]);
                        Emit(bp.Blocks.InspectPreSimulation(powerOn));
                        break;
                    }
                    case "blocks-auto-constraints":
                    {
                        Require(args, 3);
                        var bp = ProjectStore.Load(args[1]);
                        if (bp.Blocks == null) throw new InvalidDataException("工程未包含 3D 装配（blocks）。");
                        var added = bp.Blocks.AutoGenerateConstraints();
                        ProjectStore.Save(args[2], bp);
                        Emit(bp.Blocks.Constraints);
                        break;
                    }
                    case "blocks-inspect":
                    {
                        Require(args, 2);
                        var bp = ProjectStore.Load(args[1]);
                        if (bp.Blocks == null) throw new InvalidDataException("工程未包含 3D 装配（blocks）。");
                        var summary = bp.Blocks.Summarize();
                        var mates = bp.Blocks.DetectCandidateMates();
                        Emit(new BlockInspectionOutput
                        {
                            Summary = summary,
                            Instances = bp.Blocks.Instances,
                            Constraints = bp.Blocks.Constraints ?? new List<BlockConstraint>(),
                            CandidateMates = mates,
                            Wires = bp.Blocks.Wires ?? new List<BlockWire>(),
                            PowerTopology = BlockPowerTopology.Analyze(bp.Blocks, true),
                            PreSimulationInspection = bp.Blocks.InspectPreSimulation(true)
                        });
                        break;
                    }
                    case "blocks-demo-modular-car":
                    {
                        Require(args, 2);
                        var carProj = Project.Create("模块化电动小车（阶段一验收）");
                        carProj.Blocks = BlockAssembly.DemoModularCar();
                        int netCount;
                        BlockCircuitSync.SyncToProject(carProj.Blocks, carProj, out netCount);
                        ProjectStore.Save(args[1], carProj);
                        Emit(carProj.Blocks.Summarize());
                        break;
                    }
                    case "blocks-create-benchmark":
                    {
                        Require(args, 3);
                        var key = (args[1] ?? "").Trim().ToLowerInvariant();
                        Project benchProj;
                        if (key == EngineeringBenchmarks.ClimberKey) benchProj = EngineeringBenchmarks.CreateBenchClimber();
                        else if (key == EngineeringBenchmarks.LiftKey) benchProj = EngineeringBenchmarks.CreateBenchLift();
                        else if (key == EngineeringBenchmarks.ArmKey) benchProj = EngineeringBenchmarks.CreateBenchArm();
                        else throw new ArgumentException("未知工程基准：" + args[1] + "（支持 bench-climber、bench-lift、bench-arm）。");
                        ProjectStore.Save(args[2], benchProj);
                        Emit(benchProj.Blocks.InspectPreSimulation(true));
                        break;
                    }
                    case "blocks-export-component":
                    {
                        if (args.Length < 4 || args.Length > 5)
                            throw new ArgumentException("用法：blocks-export-component <工程> <blockIds逗号分隔> <输出.efproj> [组件名]");
                        var srcProj = ProjectStore.Load(args[1]);
                        if (srcProj.Blocks == null) throw new InvalidDataException("工程未包含 3D 装配（blocks）。");
                        var ids = args[2].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToArray();
                        var comp = BlockTransform.ExportSelection(srcProj.Blocks, ids, args.Length == 5 ? args[4] : null);
                        ProjectStore.Save(args[3], comp);
                        Emit(BlockTransform.InspectImport(null, comp));
                        break;
                    }
                    case "blocks-import-component":
                    {
                        Require(args, 7);
                        var targetProj = ProjectStore.Load(args[1]);
                        if (targetProj.Blocks == null) targetProj.Blocks = BlockAssembly.Create();
                        var compProj = ProjectStore.Load(args[2]);
                        var summary = BlockTransform.InspectImport(targetProj.Blocks, compProj);
                        string[] importedIds;
                        targetProj.Blocks = BlockTransform.ImportInto(targetProj.Blocks, compProj,
                            int.Parse(args[4], CultureInfo.InvariantCulture),
                            int.Parse(args[5], CultureInfo.InvariantCulture),
                            int.Parse(args[6], CultureInfo.InvariantCulture), out importedIds);
                        ProjectStore.Save(args[3], targetProj);
                        Emit(new BlockComponentImportOutput { Summary = summary, ImportedIds = importedIds });
                        break;
                    }
                    case "blocks-export-obj":
                    {
                        Require(args, 3);
                        var srcProj = ProjectStore.Load(args[1]);
                        if (srcProj.Blocks == null) throw new InvalidDataException("工程未包含 3D 装配（blocks）。");
                        BlenderPlugin.ExportAssemblyObjToFile(srcProj.Blocks, args[2]);
                        Console.WriteLine("{\"file\":" + Json.ToString(args[2]) + ",\"blocks\":" + srcProj.Blocks.Instances.Count + "}");
                        break;
                    }
                    case "export-package":
                    {
                        Require(args, 3);
                        var srcProj = ProjectStore.Load(args[1]);
                        var previewPath = args.Length > 3 ? args[3] : null;
                        var manifest = EngineeringPackageExporter.ExportZip(srcProj, args[2], null, previewPath);
                        Console.WriteLine(Json.ToString(manifest));
                        break;
                    }
                    case "blocks-diff":
                    {
                        Require(args, 3);
                        var beforeProj = ProjectStore.Load(args[1]);
                        var afterProj = ProjectStore.Load(args[2]);
                        var diff = AssemblyDiffAnalyzer.Compare(beforeProj.Blocks, afterProj.Blocks);
                        Console.WriteLine(Json.ToString(diff));
                        break;
                    }
                    case "design-parse":
                    {
                        Require(args, 2);
                        var spec = EngineeringDesignAssistant.ParseRequirement(args[1]);
                        Console.WriteLine(Json.ToString(spec));
                        break;
                    }
                    case "design-candidates":
                    {
                        Require(args, 3);
                        var baseProj = ProjectStore.Load(args[1]);
                        var ng = SpiceSolver.Find();
                        var designSolver = ng != null ? new SpiceSolver(ng) : null;
                        var rep = EngineeringDesignAssistant.GenerateAndEvaluateCandidates(baseProj.Blocks, args[2], designSolver, 3);
                        Console.WriteLine(Json.ToString(rep));
                        break;
                    }
                    case "design-eval-20":
                    {
                        var ng = SpiceSolver.Find();
                        var designSolver = ng != null ? new SpiceSolver(ng) : null;
                        var summary = EngineeringDesignAssistant.RunFrozen20TaskEvaluation(designSolver);
                        Console.WriteLine(Json.ToString(summary));
                        break;
                    }
                    case "photo-reconcile":
                    {
                        Require(args, 3);
                        var srcProj = ProjectStore.Load(args[1]);
                        var doc = Json.FromString<PhotoAnnotationDocument>(File.ReadAllText(args[2], Encoding.UTF8));
                        var rep = WiringReconciliationEngine.Reconcile(srcProj.Blocks, doc);
                        Console.WriteLine(Json.ToString(rep));
                        break;
                    }
                    case "diagnose-eval-20":
                    {
                        var summary = EmDiagnosisBenchmark.Run20SampleEvaluation();
                        Console.WriteLine(Json.ToString(summary));
                        break;
                    }
                    case "blender-status":
                        Emit(BlenderPlugin.GetStatus());
                        break;
                    case "blender-config":
                    {
                        Require(args, 2);
                        if (args[1] == "--clear") BlenderPlugin.ClearConfiguration();
                        else BlenderPlugin.Configure(args[1]);
                        Emit(BlenderPlugin.GetStatus());
                        break;
                    }
                    case "blender-render":
                    {
                        if (args.Length < 3 || args.Length > 4)
                            throw new ArgumentException("用法：blender-render <parts.json> <输出目录> [triView:true|false]");
                        var solids = Json.FromString<Solid[]>(File.ReadAllText(args[1]));
                        var tri = args.Length > 3 && ParseBoolArg(args[3]);
                        var folder = BlenderPlugin.Render(solids, args[2], System.Threading.CancellationToken.None, tri);
                        Console.WriteLine("{\"directory\":" + Json.ToString(Path.GetFileName(folder)) + ",\"triView\":" + (tri ? "true" : "false") + "}");
                        break;
                    }
                    case "blender-model":
                    {
                        if (args.Length < 5 || args.Length > 6)
                            throw new ArgumentException("用法：blender-model <工程> <blockId> <parts.json> <输出目录> [triView:true|false]");
                        var sourceProject = ProjectStore.Load(args[1]);
                        var solids = Json.FromString<Solid[]>(File.ReadAllText(args[3]));
                        var tri = args.Length > 5 && ParseBoolArg(args[5]);
                        var folder = BlenderPlugin.Model(sourceProject.Blocks, args[2], solids, args[4], System.Threading.CancellationToken.None, tri);
                        ProjectStore.Save(Path.Combine(folder, "model.efproj"), sourceProject);
                        Console.WriteLine("{\"directory\":" + Json.ToString(Path.GetFileName(folder)) + ",\"triView\":" + (tri ? "true" : "false") + "}");
                        break;
                    }
                    case "photo-match":
                    {
                        Require(args, 4);
                        var obsList = Json.FromString<List<PhotoPartObservation>>(File.ReadAllText(args[2], System.Text.Encoding.UTF8));
                        var draft = PhotoIntakeWorkflow.CreateFromObservations(args[1], obsList, "cli-or-agent-observation");
                        File.WriteAllText(args[3], Json.ToString(draft), new System.Text.UTF8Encoding(false));
                        Emit(draft);
                        break;
                    }
                    case "photo-confirm-assemble":
                    {
                        Require(args, 3);
                        var draft = Json.FromString<PhotoIntakeDraft>(File.ReadAllText(args[1], System.Text.Encoding.UTF8));
                        if (!draft.HumanConfirmed) PhotoIntakeWorkflow.ConfirmAllMatched(draft);
                        var asm = PhotoIntakeWorkflow.BuildAssemblyFromConfirmedDraft(draft);
                        var outProj = Project.Create("照片识别确认装配设备");
                        outProj.Blocks = asm;
                        if (outProj.References == null) outProj.References = new List<AssetReference>();
                        outProj.References.Add(new AssetReference
                        {
                            Kind = "photo",
                            Uri = draft.PhotoPath
                        });
                        int nc;
                        BlockCircuitSync.SyncToProject(asm, outProj, out nc);
                        ProjectStore.Save(args[2], outProj);
                        Emit(asm.Summarize());
                        break;
                    }
                    case "em-diagnose":
                    {
                        if (args.Length < 3 || args.Length > 5)
                            throw new ArgumentException("用法：em-diagnose <工程.efproj> <测量CSV> [报告.md] [照片草稿.json]");
                        var diagProj = ProjectStore.Load(args[1]);
                        if (diagProj.Blocks == null) throw new InvalidDataException("工程未包含 3D 机电装配（blocks）。");
                        var samples = ElectromechanicalDiagnosis.LoadMeasurementsCsv(args[2]);
                        var diagRep = ElectromechanicalDiagnosis.Evaluate(diagProj.Blocks, samples, diagProj.Name, Path.GetFileName(args[2]));
                        if (args.Length >= 4 && !string.IsNullOrWhiteSpace(args[3]) && args[3] != "-")
                        {
                            PhotoIntakeDraft pd = null;
                            if (args.Length == 5 && File.Exists(args[4]))
                                pd = Json.FromString<PhotoIntakeDraft>(File.ReadAllText(args[4], System.Text.Encoding.UTF8));
                            var md = ElectromechanicalDiagnosis.FormatMarkdownReport(diagRep, pd, diagProj.Blocks);
                            File.WriteAllText(args[3], md, new System.Text.UTF8Encoding(false));
                        }
                        Emit(diagRep);
                        break;
                    }
                    case "list-kicad-symbols":
                        Require(args, 2);
                        Emit(KiCadLibrary.Read(args[1]));
                        break;
                    case "place-kicad-symbol":
                        if (args.Length != 5 && args.Length != 6)
                            throw new ArgumentException("用法：place-kicad-symbol <工程> <库> <符号 ID> <输出> [双端模型]");
                        var libraryProject = ProjectStore.Load(args[1]);
                        var selectedSymbol = KiCadLibrary.Read(args[2]).Find(symbol => symbol.Id == args[3]);
                        if (selectedSymbol == null) throw new InvalidDataException("找不到 KiCad 符号：" + args[3]);
                        if (args.Length == 6) selectedSymbol = selectedSymbol.WithModel(args[5]);
                        selectedSymbol.Place(libraryProject);
                        ProjectStore.Save(args[4], libraryProject);
                        break;
                    case "create":
                        Require(args, 3);
                        var created = Project.Create(args[1]);
                        ProjectStore.Save(args[2], created);
                        Emit(created);
                        break;
                    case "read":
                        Require(args, 2);
                        Emit(ProjectStore.Load(args[1]));
                        break;
                    case "edit":
                        if (args.Length != 4 && args.Length != 5) throw new ArgumentException("用法：edit <工程> <请求> <输出> [设备定义]");
                        var session = new EngineeringSession(ProjectStore.Load(args[1]), solver,
                            args.Length == 5 ? new[] { Devices.Load(args[4]) } : null);
                        session.Apply(Json.FromString<EngineeringEdit>(File.ReadAllText(args[2])));
                        session.Export(args[3]);
                        break;
                    case "batch-edit":
                        if (args.Length != 4 && args.Length != 5) throw new ArgumentException("用法：batch-edit <工程> <批量请求> <输出> [设备定义]");
                        var batchSession = new EngineeringSession(ProjectStore.Load(args[1]), solver,
                            args.Length == 5 ? new[] { Devices.Load(args[4]) } : null);
                        var batchReq = Json.FromString<BatchEditRequest>(File.ReadAllText(args[2]));
                        var batchResult = batchSession.ApplyBatch(batchReq == null ? null : batchReq.Operations);
                        batchSession.Export(args[3]);
                        Emit(new BatchEditResult { Project = batchResult, Audit = SchematicLayout.Audit(batchResult) });
                        break;
                    case "list-modules":
                        if (args.Length != 2 && args.Length != 3) throw new ArgumentException("用法：list-modules <工程> [设备定义]");
                        Emit(new EngineeringSession(ProjectStore.Load(args[1]), solver,
                            args.Length == 3 ? new[] { Devices.Load(args[2]) } : null).AvailableModules());
                        break;
                    case "resolve-nets":
                        Require(args, 2);
                        Emit(SchematicConnections.Resolve(ProjectStore.Load(args[1])).Select(item => new TerminalNet
                            { Terminal = item.Key, Net = item.Value }).ToArray());
                        break;
                    case "audit-layout":
                        Require(args, 2);
                        Emit(SchematicLayout.Audit(ProjectStore.Load(args[1])));
                        break;
                    case "auto-route":
                        Require(args, 3);
                        var routed = SchematicLayout.AutoRoute(ProjectStore.Load(args[1]));
                        ProjectStore.Save(args[2], routed);
                        Emit(SchematicLayout.Audit(routed));
                        break;
                    case "tidy-layout":
                        Require(args, 3);
                        var tidied = SchematicLayout.TidyLayout(ProjectStore.Load(args[1]), true);
                        ProjectStore.Save(args[2], tidied);
                        Emit(SchematicLayout.Audit(tidied));
                        break;
                    case "render-schematic":
                        if (args.Length != 3 && args.Length != 5) throw new ArgumentException("用法：render-schematic <工程> <输出PNG> [宽 高]");
                        var renderProj = ProjectStore.Load(args[1]);
                        var renderW = args.Length == 5 ? Math.Max(400, Math.Min(3600, int.Parse(args[3], CultureInfo.InvariantCulture))) : 1600;
                        var renderH = args.Length == 5 ? Math.Max(300, Math.Min(2400, int.Parse(args[4], CultureInfo.InvariantCulture))) : 1000;
                        ElectroForge.Desktop.GbSchematicExport.SavePng(renderProj, args[2], renderW, renderH);
                        Emit(new RenderSchematicResult { File = args[2], Width = renderW, Height = renderH, Audit = SchematicLayout.Audit(renderProj) });
                        break;
                    case "search-kicad":
                        if (args.Length != 2 && args.Length != 3) throw new ArgumentException("用法：search-kicad <关键词> [数量上限]");
                        var limit = args.Length == 3 ? Math.Max(1, Math.Min(50, int.Parse(args[2], CultureInfo.InvariantCulture))) : 15;
                        Emit(SearchBundledKiCad(args[1], limit));
                        break;
                    case "measure":
                        Require(args, 3);
                        var source = ProjectStore.Load(args[1]);
                        var request = Json.FromString<InstrumentRequest>(File.ReadAllText(args[2]));
                        Emit(request.Measure(source, solver));
                        break;
                    case "assemble-fan":
                        Require(args, 3);
                        var fan = ProjectAgent.AssembleFan(ProjectStore.Load(args[1]), solver, null, System.Threading.CancellationToken.None);
                        ProjectStore.Save(args[2], fan.Draft);
                        Emit(fan.Measurements);
                        break;
                    case "assemble-motor-fan":
                        Require(args, 3);
                        var motorFan = ProjectAgent.AssembleMotorFan(ProjectStore.Load(args[1]), solver, null, System.Threading.CancellationToken.None);
                        ProjectStore.Save(args[2], motorFan.Draft);
                        Emit(motorFan.Measurements);
                        break;
                    case "assemble-drive":
                        Require(args, 4);
                        var drive = ProjectAgent.AssembleLinearDrive(ProjectStore.Load(args[1]), solver, args[3], null, System.Threading.CancellationToken.None);
                        ProjectStore.Save(args[2], drive.Draft);
                        Emit(drive.Measurements);
                        break;
                    case "diagnose":
                        if (args.Length < 3 || args.Length > 4) throw new ArgumentException("用法：diagnose <工程> <测量 CSV> [位号]");
                        Emit(Measurements.Evaluate(solver, ProjectStore.Load(args[1]), Measurements.Load(args[2]), args.Length == 4 ? args[3] : null));
                        break;
                    case "design-light":
                        Require(args, 2);
                        var report = DesignAgent.Light(solver, 4);
                        Emit(report);
                        if (!report.Passed) return 1;
                        ProjectStore.Save(args[1], report.Project);
                        break;
                    case "import-spice":
                        Require(args, 3);
                        ProjectStore.Save(args[2], new SpiceFormat().Open(args[1]));
                        break;
                    case "export-spice":
                        Require(args, 3);
                        new SpiceFormat().Save(args[2], ProjectStore.Load(args[1]));
                        break;
                    case "export-multisim":
                        Require(args, 3);
                        new SpiceFormat().SaveForMultisim(args[2], ProjectStore.Load(args[1]));
                        break;
                    case "export-kicad":
                        Require(args, 3);
                        new KiCadFormat().Save(args[2], ProjectStore.Load(args[1]));
                        break;
                    case "pack":
                        Require(args, 4);
                        Devices.Save(args[3], Devices.Pack(ProjectStore.Load(args[1]), args[2].Split(',')));
                        break;
                    case "instantiate":
                        Require(args, 5);
                        var project = ProjectStore.Load(args[1]);
                        Devices.Instantiate(project, Devices.Load(args[2]), args[3].Split(','));
                        ProjectStore.Save(args[4], project);
                        break;
                    case "plugin":
                        Require(args, 3);
                        var registry = new PluginRegistry();
                        registry.Load(args[1]);
                        Emit(registry.Names(args[2]));
                        break;
                    case "plugin-index":
                        Require(args, 5);
                        Emit(PluginCatalog.Read(args[1], args[2], args[3], args[4]));
                        break;
                    case "plugin-device":
                        Require(args, 7);
                        var catalog = PluginCatalog.Read(args[1], args[2], args[3], args[4]);
                        var package = catalog.Entries.Find(entry => entry.Id == args[5]);
                        if (package == null) throw new InvalidDataException("索引中找不到指定插件。");
                        Emit(PluginCatalog.LoadDevice(package, args[6]));
                        break;
                    default:
                        Console.Error.WriteLine("用法：sample | simulate | logic-capture | monte-carlo | sweep-parameter | sweep-temperature | measure | power | ac-power | course-list | course-export | course-verify | report | export-report | validate | erc | read | resolve-nets | edit | list-modules | list-kicad-symbols | place-kicad-symbol | assemble-fan | assemble-motor-fan | assemble-drive | diagnose | design-light | import-spice | export-spice | export-multisim | export-kicad | pack | instantiate | plugin | plugin-index | plugin-device");
                        return 2;
                }
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                return 1;
            }
        }

        private static void Require(string[] args, int length)
        {
            if (args.Length != length) throw new ArgumentException("命令参数数量有误：" + args[0]);
        }
        private static void Emit(object value) { Console.WriteLine(Json.ToString(value)); }
        private static double ParseNumber(string value) { return double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture); }

        private static List<KiCadSearchHit> SearchBundledKiCad(string query, int limit)
        {
            var q = (query ?? "").Trim();
            var dir = FindBundledKiCadDirectory();
            if (dir == null) throw new DirectoryNotFoundException("未找到内置 kicad-symbols-9.0.0 符号库目录。");
            var hits = new List<KiCadSearchHit>();
            foreach (var file in Directory.GetFiles(dir, "*.kicad_sym").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var sym in KiCadLibrary.Read(file))
                {
                    if (!string.IsNullOrEmpty(q) &&
                        sym.Id.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                        (sym.Description == null || sym.Description.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0))
                        continue;
                    hits.Add(new KiCadSearchHit
                    {
                        Id = sym.Id,
                        Kind = sym.Kind,
                        Description = sym.Description,
                        PinCount = sym.PinCount,
                        HasSimulationModel = sym.HasSimulationModel
                    });
                }
            }
            return hits
                .OrderByDescending(h => h.HasSimulationModel)
                .ThenBy(h => h.Id.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1)
                .ThenBy(h => h.Id.Length)
                .Take(limit)
                .ToList();
        }

        private static string FindBundledKiCadDirectory()
        {
            var baseDir = (AppDomain.CurrentDomain.BaseDirectory ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var candidates = new List<string>
            {
                Path.Combine(baseDir, "kicad-symbols-9.0.0"),
                Path.Combine(baseDir, "..", "kicad-symbols-9.0.0")
            };
            var cur = baseDir;
            for (var i = 0; i < 6 && !string.IsNullOrEmpty(cur); i++)
            {
                candidates.Add(Path.Combine(cur, "third_party", "kicad-symbols-9.0.0"));
                candidates.Add(Path.Combine(cur, "kicad-symbols-9.0.0"));
                cur = Path.GetDirectoryName(cur);
            }
            foreach (var c in candidates)
                if (!string.IsNullOrEmpty(c) && Directory.Exists(c)) return Path.GetFullPath(c);
            return null;
        }

        [DataContract]
        private sealed class BatchEditRequest
        {
            [DataMember(Name = "operations")] public List<EngineeringEdit> Operations { get; set; }
        }

        [DataContract]
        private sealed class BatchEditResult
        {
            [DataMember(Name = "project")] public Project Project { get; set; }
            [DataMember(Name = "audit")] public SchematicLayoutReport Audit { get; set; }
        }

        [DataContract]
        private sealed class RenderSchematicResult
        {
            [DataMember(Name = "file")] public string File { get; set; }
            [DataMember(Name = "width")] public int Width { get; set; }
            [DataMember(Name = "height")] public int Height { get; set; }
            [DataMember(Name = "audit")] public SchematicLayoutReport Audit { get; set; }
        }

        [DataContract]
        private sealed class KiCadSearchHit
        {
            [DataMember(Name = "id")] public string Id { get; set; }
            [DataMember(Name = "kind", EmitDefaultValue = false)] public string Kind { get; set; }
            [DataMember(Name = "description", EmitDefaultValue = false)] public string Description { get; set; }
            [DataMember(Name = "pinCount")] public int PinCount { get; set; }
            [DataMember(Name = "hasSimulationModel")] public bool HasSimulationModel { get; set; }
        }

        [DataContract]
        private sealed class TerminalNet
        {
            [DataMember(Name = "terminal")] public SchematicTerminal Terminal;
            [DataMember(Name = "net")] public string Net;
        }

        [DataContract]
        private sealed class InstrumentRequest
        {
            [DataMember(Name = "analysis")] public string Analysis { get; set; }
            [DataMember(Name = "timeSeconds")] public double? Time { get; set; }
            [DataMember(Name = "tempC")] public double? Temperature { get; set; }
            [DataMember(Name = "lux")] public double? Lux { get; set; }
            [DataMember(Name = "channels")] public List<InstrumentChannel> Channels { get; set; }
            [DataMember(Name = "includeWaveforms")] public bool IncludeWaveforms { get; set; }

            internal InstrumentReading Measure(Project project, ISolver solver)
            {
                if ((Analysis != "op" && Analysis != "tran") || Channels == null || Channels.Count < 1 || Channels.Count > 2)
                    throw new InvalidDataException("仪器请求需要 1–2 路测量及 op 或 tran 分析。");
                if (Time.HasValue && Analysis != "tran") throw new InvalidDataException("时间游标仅用于瞬态分析。");
                if (Analysis == "tran" && !Time.HasValue && !IncludeWaveforms)
                    throw new InvalidDataException("瞬态测量需要指定时间游标或请求波形。");
                var environment = (project.Environment ?? Conditions.Default()).Copy();
                if (Temperature.HasValue) environment.TempC = Temperature.Value;
                if (Lux.HasValue) environment.Lux = Lux.Value;
                var simulation = new EngineeringSession(project, solver).Simulate(Analysis, environment);
                return new InstrumentReading { Analysis = Analysis, Environment = environment, Solver = simulation.Solver,
                    Cursor = Time, Time = IncludeWaveforms && Analysis == "tran" ? simulation.Time : null,
                    Warnings = simulation.Warnings, ModelNotes = simulation.ModelNotes,
                    Channels = Channels.Select(channel =>
                    {
                        var signal = SimulationProbes.Measure(project, simulation, channel.Kind, channel.Positive, channel.Negative, channel.Target);
                        if (signal == null || signal.Values.Count == 0) throw new InvalidDataException("未得到 " + channel.Label + " 的测量信号。");
                        return new ChannelReading { Label = channel.Label, Signal = signal.Name, Unit = signal.Unit,
                            Value = Analysis == "op" || Time.HasValue ? (double?)SimulationProbes.ReadValue(simulation, signal, Time) : null,
                            Values = IncludeWaveforms && Analysis == "tran" ? signal.Values : null };
                    }).ToList() };
            }
        }

        [DataContract]
        private sealed class InstrumentChannel
        {
            [DataMember(Name = "label")] public string Label { get; set; }
            [DataMember(Name = "kind")] public string Kind { get; set; }
            [DataMember(Name = "positive")] public string Positive { get; set; }
            [DataMember(Name = "negative")] public string Negative { get; set; }
            [DataMember(Name = "target")] public string Target { get; set; }
        }

        [DataContract]
        private sealed class InstrumentReading
        {
            [DataMember(Name = "analysis")] public string Analysis;
            [DataMember(Name = "solver")] public string Solver;
            [DataMember(Name = "environment")] public Conditions Environment;
            [DataMember(Name = "cursorSeconds", EmitDefaultValue = false)] public double? Cursor;
            [DataMember(Name = "timeSeconds", EmitDefaultValue = false)] public List<double> Time;
            [DataMember(Name = "channels")] public List<ChannelReading> Channels;
            [DataMember(Name = "warnings")] public List<string> Warnings;
            [DataMember(Name = "modelNotes")] public List<string> ModelNotes;
        }

        [DataContract]
        private sealed class ChannelReading
        {
            [DataMember(Name = "label")] public string Label;
            [DataMember(Name = "signal")] public string Signal;
            [DataMember(Name = "unit")] public string Unit;
            [DataMember(Name = "value", EmitDefaultValue = false)] public double? Value;
            [DataMember(Name = "values", EmitDefaultValue = false)] public List<double> Values;
        }

        private static bool ParseBoolArg(string text)
        {
            var s = (text ?? "").Trim().ToLowerInvariant();
            if (s == "true" || s == "1" || s == "yes" || s == "on") return true;
            if (s == "false" || s == "0" || s == "no" || s == "off") return false;
            throw new ArgumentException("无效的布尔参数：" + text);
        }

        [DataContract]
        private sealed class BlockInspectionOutput
        {
            [DataMember(Name = "summary", Order = 1)] public BlockCompileSummary Summary;
            [DataMember(Name = "instances", Order = 2)] public List<BlockInstance> Instances;
            [DataMember(Name = "constraints", Order = 3)] public List<BlockConstraint> Constraints;
            [DataMember(Name = "candidateMates", Order = 4)] public List<MateCandidate> CandidateMates;
            [DataMember(Name = "wires", Order = 5)] public List<BlockWire> Wires;
            [DataMember(Name = "powerTopology", EmitDefaultValue = false, Order = 6)] public PowerTopologyReport PowerTopology;
            [DataMember(Name = "preSimulationInspection", EmitDefaultValue = false, Order = 7)] public AssemblyInspectionReport PreSimulationInspection;
        }

        [DataContract]
        private sealed class BlockConstraintRemoveOutput
        {
            [DataMember(Name = "removedConstraintId", Order = 1)] public string RemovedConstraintId;
            [DataMember(Name = "remainingConstraintCount", Order = 2)] public int RemainingConstraintCount;
        }

        [DataContract]
        private sealed class BlockComponentImportOutput
        {
            [DataMember(Name = "summary", Order = 1)] public BlockComponentSummary Summary;
            [DataMember(Name = "importedIds", Order = 2)] public string[] ImportedIds;
        }
    }
}
