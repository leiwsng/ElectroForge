using System;
using System.Globalization;
using ElectroForge.Core;

internal static class ExternalHost
{
    public static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Usage: Simulate.exe <project.efproj> <ngspice_con.exe>");
            return 2;
        }
        try
        {
            var session = new EngineeringSession(ProjectStore.Load(args[0]), new SpiceSolver(args[1]));
            session.Validate();
            var result = session.Simulate("op");
            foreach (var signal in result.Signals)
                Console.WriteLine("{0} {1} {2}", signal.Name, signal.Values[0].ToString("G8", CultureInfo.InvariantCulture), signal.Unit);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
