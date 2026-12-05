using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ElectroForge.Core;

namespace ElectroForge.Cli
{
    internal static class Program
    {
        private static readonly Dictionary<string, string> SamplesByKey = new Dictionary<string, string> {
            { "divider", Samples.Divider }, { "rc", Samples.Rc }, { "rl", Samples.Rl },
            { "light", Samples.Lamp }, { "fan", Samples.Fan }, { "fault", Samples.Fault }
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
                    case "validate":
                        Require(args, 2);
                        Circuit.Validate(ProjectStore.Load(args[1]), true);
                        Console.WriteLine("工程已通过校验。");
                        break;
                    case "read":
                        Require(args, 2);
                        Emit(ProjectStore.Load(args[1]));
                        break;
                    case "edit":
                        Require(args, 4);
                        var session = new EngineeringSession(ProjectStore.Load(args[1]), solver);
                        session.Apply(Json.FromString<EngineeringEdit>(File.ReadAllText(args[2])));
                        session.Export(args[3]);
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
                    default:
                        Console.Error.WriteLine("用法：sample | simulate | validate | read | edit | diagnose | design-light | import-spice | export-spice | pack | instantiate | plugin");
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
    }
}
