using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using ElectroForge.Core;

namespace ElectroForge.Cli
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                if (args.Length == 3 && args[0] == "sample")
                {
                    var names = new System.Collections.Generic.Dictionary<string, string> {
                        { "divider", Samples.Divider }, { "rc", Samples.Rc }, { "rl", Samples.Rl }
                    };
                    string name;
                    if (!names.TryGetValue(args[1], out name)) throw new ArgumentException("示例需为 divider、rc 或 rl。");
                    ProjectStore.Save(args[2], Samples.Create(name));
                    return 0;
                }
                if (args.Length == 3 && args[0] == "simulate")
                {
                    var project = ProjectStore.Load(args[1]);
                    var result = new SpiceSolver(SpiceSolver.Find()).Run(project, args[2]);
                    new DataContractJsonSerializer(typeof(Simulation)).WriteObject(Console.OpenStandardOutput(), result);
                    return 0;
                }
                if (args.Length == 2 && args[0] == "validate")
                {
                    Circuit.Validate(ProjectStore.Load(args[1]), true);
                    Console.WriteLine("工程已通过校验。");
                    return 0;
                }
                Console.Error.WriteLine("用法: ElectroForge.Cli sample divider|rc|rl <工程> | validate <工程> | simulate <工程> op|tran");
                return 2;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                return 1;
            }
        }
    }
}
