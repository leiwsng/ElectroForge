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

    public static int Main(string[] args)
    {
        var solver = new SpiceSolver(SpiceSolver.Find());
        if (args.Length == 2 && args[0] == "--mock-model")
        {
            var planner = new ModelPlanner(args[1], "electroforge-local-test", null, 128);
            var design = DesignAgent.Light(solver, 1, planner.Suggest);
            if (!design.Passed || design.Trials.Count != 2 || design.Trials[1].Ohms != 220)
                throw new Exception("The loopback reply must be applied and verified by ngspice.");
            Near(design.Trials[1].DarkAmps, 0.01279, 0.0001, "Mock model design current (A)");
            var baseline = Samples.Create(Samples.Divider);
            var run = ProjectAgent.WithModel(baseline, solver, null, "在输出处并一个电阻，验证修改前后电压",
                planner, 12, Console.WriteLine, System.Threading.CancellationToken.None);
            if (!run.Finished || run.Draft == null || baseline.Parts.Count != 3 ||
                run.Draft.Parts.Last().Value != 2000 || run.Draft.Parts.Last().Positive != "out" ||
                run.Draft.Parts.Last().X != 296)
                throw new Exception("The general agent must edit an active project draft and preserve the source.");
            Near(Signal(run.Simulation, "v(out)").Values[0], 2, 1e-6, "Project agent verified output (V)");
            return 0;
        }
        var project = Samples.Create(Samples.Divider);
        var dc = solver.Run(project, "op");
        Near(Signal(dc, "v(out)").Values[0], 2.5, 1e-6, "Divider output (V)");
        Near(-Signal(dc, "i(v1)").Values[0], 0.0025, 1e-8, "Divider current (A)");
        var sweep = solver.Run(project, "dc");
        if (sweep.SweepVolts.Count != 21 || sweep.Time.Count != 0) throw new Exception("Invalid sweep axis.");
        Near(sweep.SweepVolts.Last(), 5, 1e-6, "DC sweep source (V)");
        Near(Signal(sweep, "v(out)").Values[10], 1.25, 1e-6, "DC sweep output at 2.5 V");
        var rc = solver.Run(Samples.Create(Samples.Rc), "tran");
        Near(Sample(rc, "v(out)", 0.001), 5 * (1 - Math.Exp(-1)), 0.004, "RC at 1 ms (V)");
        var rl = solver.Run(Samples.Create(Samples.Rl), "tran");
        Near(Sample(rl, "i(l1)", 0.001), 0.05 * (1 - Math.Exp(-1)), 0.00004, "RL at 1 ms (A)");

        var file = Path.Combine(Path.GetTempPath(), "electroforge-" + Guid.NewGuid().ToString("N") + ".efproj");
        try
        {
            ProjectStore.Save(file, project, true);
            project.Parts[2].Value = 2000;
            ProjectStore.Save(file, project, true);
            var reopened = ProjectStore.Load(file);
            if (reopened.Id != project.Id || reopened.Parts[2].Id != project.Parts[2].Id)
                throw new Exception("Project and part IDs must survive save/reopen");
            var output = solver.Run(reopened, "op");
            Near(Signal(output, "v(out)").Values[0], 10.0 / 3, 1e-6, "Reopened divider (V)");
            var backup = ProjectStore.RecoveryPath(file);
            Near(Signal(solver.Run(ProjectStore.Load(backup), "op"), "v(out)").Values[0], 2.5, 1e-6, "Recovered divider (V)");
            project.Parts[2].Value = 3000;
            ProjectStore.Save(file, project, true);
            Near(ProjectStore.Load(backup).Parts[2].Value, 2000, 0, "Rotated backup (ohms)");
            project.Version = 1;
            project.Environment = null;
            ProjectStore.Save(file, project);
            if (ProjectStore.Load(file).Version != 2) throw new Exception("A version 1 project must migrate on load.");
        }
        finally { File.Delete(file); File.Delete(ProjectStore.RecoveryPath(file)); }

        project.Parts[2].Id = project.Parts[1].Id;
        ExpectInvalid(() => Circuit.Validate(project, false), "Duplicate part ID");
        project = Samples.Create(Samples.Divider);
        project.Parts[0].Positive = "vin\n.control";
        ExpectInvalid(() => SpiceSolver.CreateNetlist(project, "op"), "Invalid node syntax");
        project = Samples.Create(Samples.Divider);
        project.Add(Circuit.Resistor, "n2", "n3", 1000);
        ExpectInvalid(() => solver.Run(project, "op"), "Floating network");
        var missing = false;
        try { new SpiceSolver(null).Run(Samples.Create(Samples.Divider), "op"); }
        catch (FileNotFoundException) { missing = true; }
        if (!missing) throw new Exception("Missing solver should fail explicitly");
        Console.WriteLine("Validation, missing solver, atomic save/reopen: OK");
        VerifyFirstVersion(solver, args[0]);
        return 0;
    }

    private static void VerifyFirstVersion(ISolver solver, string examples)
    {
        var workshop = new PluginRegistry();
        var plugin = workshop.Load(Path.Combine(examples, "ElectroForge.Workshop.dll"));
        if (plugin != "workshop" || new[] { "solver", "environment", "device", "agent", "format", "view" }.Any(kind => workshop.Names(kind).Length != 1))
            throw new Exception("Independent DLL must register all six extension types");
        var externalSolver = workshop.Resolve<Func<ISolver>>("solver", "workshop:ngspice")();
        var imported = workshop.Resolve<IProjectFormat>("format", "workshop:spice").Open(Path.Combine(examples, "divider.cir"));
        Near(Measurements.Read(externalSolver.Run(imported, "op"), "v(out)", null, "V"), 2.5, 1e-6, "Imported SPICE using plugin solver (V)");
        var tool = workshop.Resolve<Func<Project, string, string>>("agent", "workshop:count-parts");
        var view = workshop.Resolve<Func<Project, PluginView>>("view", "workshop:bom")(imported);
        if (tool(imported, "{}") != "3" || view.Rows.Count != 3 || view.Y.Count != 2)
            throw new Exception("Plugin tools and view must report the actual project");

        var device = workshop.Resolve<Func<DeviceDefinition>>("device", "workshop:divider")();
        var composite = Project.Create("Plug-in assembly");
        var supply = composite.Add(Circuit.Voltage, "vin", "0", 5);
        supply.X = 125;
        supply.Y = 105;
        var first = Devices.Instantiate(composite, device, new[] { "vin", "out", "0" });
        var second = Devices.Instantiate(composite, device, new[] { "vin", "secondary", "0" });
        second.Overrides = new System.Collections.Generic.List<DeviceParameter> {
            new DeviceParameter { PartId = device.Parts[1].Id, Value = 2000 }
        };
        var draft = ProjectStore.Copy(composite);
        if (draft.Parts[0].X != 125 || draft.Devices[0].Id != first.Id || draft.Devices[1].Definition.Id != device.Id)
            throw new Exception("Layout, instance and definition IDs must remain stable");
        var reopened = externalSolver.Run(draft, "op");
        Near(Measurements.Read(reopened, "v(out)", null, "V"), 2.5, 1e-6, "First device (V)");
        Near(Measurements.Read(reopened, "v(secondary)", null, "V"), 10.0 / 3, 1e-6, "Device-specific override (V)");
        draft.Parts[0].Positive = "source";
        var wired = Devices.Join(draft, "source", "vin");
        Near(Measurements.Read(solver.Run(wired, "op"), "v(out)", null, "V"), 2.5, 1e-6, "Schematic join (V)");
        var detached = Devices.Disconnect(wired, first.Id, 0);
        if (detached.Devices[0].Nets[0] == "vin" || detached.Devices[1].Nets[0] != "vin")
            throw new Exception("Disconnect must isolate only the selected pin.");

        var plan = DesignAgent.Light(solver, 4);
        if (!plan.Passed || plan.Trials.Count < 2 || plan.Trials[0].Passed || !plan.Trials.Last().Passed)
            throw new Exception("Light agent must modify an initially failing circuit");
        Near(plan.Trials.Last().DarkAmps, 0.01279, 0.0001, "Light after autonomous edit (A)");
        var packagedLight = ProjectStore.Load(Path.Combine(examples, "light.efproj"));
        if (packagedLight.Parts.Single(part => part.Designator == "R1").Value != plan.Trials.Last().Ohms)
            throw new Exception("The bundled light must reflect the accepted offline design.");
        Near(Measurements.Read(solver.Run(packagedLight, "op"), "v(led)", null, "V"),
            5 - plan.Trials.Last().DarkAmps * plan.Trials.Last().Ohms, 1e-6, "Bundled light output (V)");
        var fan = ProjectStore.Load(Path.Combine(examples, "fan.efproj"));
        var convert = workshop.Resolve<Func<Conditions, Conditions>>("environment", "workshop:thermometer");
        fan.Environment = convert(new Conditions { Lux = 300, TempC = 18.5 });
        Near(Measurements.Read(solver.Run(fan, "op"), "v(fan)", null, "V"), 0, 0.001, "Fan at 20 C (V)");
        fan.Environment = convert(new Conditions { Lux = 300, TempC = 38.5 });
        Near(Measurements.Read(solver.Run(fan, "op"), "v(fan)", null, "V"), 12 * 20 / 20.25, 1e-6, "Fan at 40 C (V)");

        var monitoring = ProjectStore.Load(Path.Combine(examples, "fault.efproj"));
        var observed = Measurements.Load(Path.Combine(examples, monitoring.References.Single(item => item.Kind == "measurement").Uri));
        var fault = Measurements.Evaluate(solver, monitoring, observed);
        if (fault.Candidates.Count != 8 || !fault.Candidates[0].Score.HasValue || !fault.Interpretation.Contains("不能区分"))
            throw new Exception("Fault ranking must report indistinguishable candidates");
        Near(fault.Candidates[0].Score.Value, 0.35355339, 1e-6, "Best fault residual score");
        if (!workshop.Remove(plugin) || workshop.Installed().Length != 0) throw new Exception("Plugin removal failed");
        Console.WriteLine("Device round-trip, schematic, agent, plugin, environment and diagnosis: OK");
    }
}
