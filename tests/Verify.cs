using System;
using System.Globalization;
using System.IO;
using System.Linq;
using ElectroForge.Core;

internal static class Verify
{
    private static Signal Signal(Simulation simulation, string name)
    {
        return simulation.Signals.Single(signal => string.Equals(signal.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static void Near(double actual, double expected, double tolerance, string name)
    {
        if (!Circuit.Finite(actual) || Math.Abs(actual - expected) > tolerance)
            throw new Exception(name + ": " + actual + " vs " + expected + " ± " + tolerance);
        Console.WriteLine(name + ": " + actual.ToString("G9", CultureInfo.InvariantCulture));
    }

    private static double Sample(Simulation simulation, string name, double time)
    {
        var signal = Signal(simulation, name);
        var after = simulation.Time.FindIndex(t => t >= time);
        if (after < 1) throw new Exception("The waveform does not bracket " + time + " s");
        var fraction = (time - simulation.Time[after - 1]) / (simulation.Time[after] - simulation.Time[after - 1]);
        return signal.Values[after - 1] + fraction * (signal.Values[after] - signal.Values[after - 1]);
    }

    private static void ExpectInvalid(Action action, string subject)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception(subject + " should fail validation");
    }

    public static int Main()
    {
        var solver = new SpiceSolver(SpiceSolver.Find());
        var project = Samples.Create(Samples.Divider);
        var dc = solver.Run(project, "op");
        Near(Signal(dc, "v(out)").Values[0], 2.5, 1e-6, "Divider output (V)");
        Near(-Signal(dc, "i(v1)").Values[0], 0.0025, 1e-8, "Divider current (A)");
        var rc = solver.Run(Samples.Create(Samples.Rc), "tran");
        Near(Sample(rc, "v(out)", 0.001), 5 * (1 - Math.Exp(-1)), 0.004, "RC at 1 ms (V)");
        var rl = solver.Run(Samples.Create(Samples.Rl), "tran");
        Near(Sample(rl, "i(l1)", 0.001), 0.05 * (1 - Math.Exp(-1)), 0.00004, "RL at 1 ms (A)");

        var file = Path.Combine(Path.GetTempPath(), "electroforge-" + Guid.NewGuid().ToString("N") + ".efproj");
        try
        {
            ProjectStore.Save(file, project);
            project.Parts[2].Value = 2000;
            ProjectStore.Save(file, project);
            var reopened = ProjectStore.Load(file);
            if (reopened.Id != project.Id || reopened.Parts[2].Id != project.Parts[2].Id)
                throw new Exception("Project and part IDs must survive save/reopen");
            var output = solver.Run(reopened, "op");
            Near(Signal(output, "v(out)").Values[0], 10.0 / 3, 1e-6, "Reopened divider (V)");
        }
        finally { if (File.Exists(file)) File.Delete(file); }

        project.Parts[2].Id = project.Parts[1].Id;
        ExpectInvalid(() => Circuit.Validate(project, false), "Duplicate part ID");
        project = Samples.Create(Samples.Divider);
        project.Parts[0].Positive = "vin\n.control";
        ExpectInvalid(() => SpiceSolver.CreateNetlist(project, "op"), "Invalid node syntax");
        project = Samples.Create(Samples.Divider);
        project.Add(Circuit.Resistor, "n2", "n3", 1000);
        ExpectInvalid(() => solver.Run(project, "op"), "Floating network");
        try { new SpiceSolver(null).Run(Samples.Create(Samples.Divider), "op"); }
        catch (FileNotFoundException) { Console.WriteLine("Validation, missing solver, atomic save/reopen: OK"); return 0; }
        throw new Exception("Missing solver should fail explicitly");
    }
}
