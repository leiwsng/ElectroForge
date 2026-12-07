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
            var fanRun = ProjectAgent.WithModel(baseline, solver, null, "组装并测量温控风扇",
                planner, 15, Console.WriteLine, System.Threading.CancellationToken.None);
            VerifyFanRun(fanRun, solver, "Mock model modular fan");
            return 0;
        }
        var project = Samples.Create(Samples.Divider);
        var dc = solver.Run(project, "op");
        Near(Signal(dc, "v(out)").Values[0], 2.5, 1e-6, "Divider output (V)");
        Near(-Signal(dc, "i(v1)").Values[0], 0.0025, 1e-8, "Divider current (A)");
        Near(SimulationProbes.Voltage(dc, "VIN").Values[0], 5, 1e-7, "Node voltage probe (V)");
        Near(SimulationProbes.Difference(dc, "out", "vin").Values[0], -2.5, 1e-6, "Differential probe polarity (V)");
        Near(SimulationProbes.Voltage(dc, "0").Values[0], 0, 0, "Ground probe (V)");
        Near(SimulationProbes.Current(dc, project.Parts[1]).Values[0], 0.0025, 1e-8, "Resistor current probe (A)");
        var directCurrent = SimulationProbes.Current(dc, project.Parts[1]);
        if (!dc.Signals.Remove(directCurrent)) throw new Exception("The probe must prefer ngspice's resistor current.");
        Near(SimulationProbes.Current(dc, project.Parts[1]).Values[0], 0.0025, 1e-8, "Resistor voltage-drop fallback (A)");
        VerifyTemperatureComponents(solver);
        VerifyMultisimExport(solver, project);
        var sweep = solver.Run(project, "dc");
        if (sweep.SweepVolts.Count != 21 || sweep.Time.Count != 0) throw new Exception("Invalid sweep axis.");
        Near(sweep.SweepVolts.Last(), 5, 1e-6, "DC sweep source (V)");
        Near(Signal(sweep, "v(out)").Values[10], 1.25, 1e-6, "DC sweep output at 2.5 V");
        var sweptCurrent = SimulationProbes.Current(sweep, project.Parts[2]);
        if (sweptCurrent.Values.Count != sweep.SweepVolts.Count) throw new Exception("Probe curve must cover the sweep axis.");
        Near(sweptCurrent.Values[10], 0.00125, 1e-8, "Resistor current on sweep (A)");
        var rc = solver.Run(Samples.Create(Samples.Rc), "tran");
        Near(Sample(rc, "v(out)", 0.001), 5 * (1 - Math.Exp(-1)), 0.004, "RC at 1 ms (V)");
        Near(Sample(rc, "i(c1)", 0.001), 0.005 * Math.Exp(-1), 0.00001, "RC capacitor current at 1 ms (A)");
        Near(SimulationProbes.ReadValue(rc, SimulationProbes.Voltage(rc, "vin"), 0.001), 5, 1e-8, "Scope channel A at 1 ms (V)");
        Near(SimulationProbes.ReadValue(rc, SimulationProbes.Difference(rc, "out", "vin"), 0.001),
            -1.83939961, 0.00001, "Scope channel B differential at 1 ms (V)");
        ExpectInvalid(() => SimulationProbes.ReadValue(rc, SimulationProbes.Voltage(rc, "out"), 1), "Scope cursor out of bounds");
        var rl = solver.Run(Samples.Create(Samples.Rl), "tran");
        Near(Sample(rl, "i(l1)", 0.001), 0.05 * (1 - Math.Exp(-1)), 0.00004, "RL at 1 ms (A)");
        VerifyAdvancedAnalyses(solver);
        VerifyInstruments(solver);
        VerifyWiredAmmeter(solver);
        VerifyLibraryCatalog(solver, args.Length > 0 ? args[0] : null);
        VerifyMotorFan(solver);
        VerifyLinearDrives(solver);
        VerifyComponentLibrary(solver);
        VerifyLogicAndPower(solver);
        VerifyCanvasModel(solver);
        VerifyStatisticalAndDigital(solver);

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
        VerifyTopology(solver);
        return 0;
    }

    private static void VerifyStatisticalAndDigital(ISolver solver)
    {
        var project = Samples.Create(Samples.Divider);
        var first = MonteCarlo.Run(solver, project, "out", 6, 31, 5);
        var second = MonteCarlo.Run(solver, project, "out", 6, 31, 5);
        if (!first.Mean.HasValue || first.Samples.Any(sample => !sample.Volts.HasValue) ||
            !first.Samples.Select(sample => sample.Volts).SequenceEqual(second.Samples.Select(sample => sample.Volts)) ||
            first.Minimum < 2.375 || first.Maximum > 2.625 || first.Maximum <= first.Minimum ||
            project.Parts[1].Value != 1000)
            throw new Exception("Monte Carlo limit, seed repeatability, or source isolation failed.");
        var capture = LogicCapture.FromTransient(solver.Run(Samples.Create(Samples.Rc), "tran"), new[] { "vin", "out" }, 2.5);
        var sourceEdge = capture.Channels[0].States.FindIndex(value => value == 1);
        var outputEdge = capture.Channels[1].States.FindIndex(value => value == 1);
        if (sourceEdge < 0 || outputEdge <= sourceEdge || capture.Time[outputEdge] < 0.00068 || capture.Time[outputEdge] > 0.00071)
            throw new Exception("Logic capture lost the RC threshold crossing.");
        Console.WriteLine("Monte Carlo and logic threshold capture: OK");
    }

    private static void VerifyCanvasModel(ISolver solver)
    {
        var project = Samples.CreateWired(Samples.Divider);
        var wire = project.Wires[0];
        var routed = SchematicConnections.SetRoute(project, wire.Id, new System.Collections.Generic.List<RoutePoint> {
            new RoutePoint { X = -19200, Y = 18200 }, new RoutePoint { X = -19200, Y = 20000 }
        });
        var reloaded = ProjectStore.Copy(routed);
        if (project.Wires[0].Route != null || reloaded.Wires[0].Route[0].X != -19200)
            throw new Exception("Manual wire waypoints should persist independently of their source snapshot.");
        Near(Signal(solver.Run(reloaded, "op"), "v(out)").Values[0], 2.5, 1e-6, "Manual route preserves topology (V)");
        var original = reloaded.Parts[0];
        var copyId = SchematicConnections.DuplicateItem(reloaded, original.Id, -24000, 64000);
        var duplicate = reloaded.Parts.Single(part => part.Id == copyId);
        Circuit.Validate(reloaded, false);
        if (duplicate.Designator == original.Designator || duplicate.X != -24000 ||
            !duplicate.Positive.StartsWith("n_") || !duplicate.Negative.StartsWith("n_") ||
            duplicate.Positive == duplicate.Negative || reloaded.Wires.Count != project.Wires.Count)
            throw new Exception("Copy lost layout or added an electrical connection.");
        var baseProject = Samples.Create(Samples.Divider);
        var definition = Devices.Pack(baseProject, new[] { "vin", "out", "0" });
        var modules = Project.Create("Bus");
        var first = Devices.Instantiate(modules, definition, null);
        var second = Devices.Instantiate(modules, definition, null);
        var left = new[] { new SchematicTerminal(first.Id, 0), new SchematicTerminal(first.Id, 1) };
        var right = new[] { new SchematicTerminal(second.Id, 0), new SchematicTerminal(second.Id, 1) };
        var bundled = ProjectStore.Copy(SchematicConnections.ConnectBus(modules, left, right));
        var nets = SchematicConnections.Resolve(bundled);
        if (bundled.Wires.Count != 2 || bundled.Wires[0].Bus == null || bundled.Wires[0].Bus != bundled.Wires[1].Bus ||
            nets[left[0]] != nets[right[0]] || nets[left[1]] != nets[right[1]] || nets[left[0]] == nets[left[1]])
            throw new Exception("Bus must connect corresponding lanes without shorting them.");
        ExpectInvalid(() => SchematicConnections.ConnectBus(modules, left, new[] { right[0], right[0] }), "Duplicate bus terminal");
    }

    private static void VerifyLogicAndPower(ISolver solver)
    {
        var power = PowerReport.Calculate(Samples.Create(Samples.Divider), solver);
        if (!power.Complete || power.Branches.Count != 3) throw new Exception("Power report is incomplete.");
        Near(power.AbsorbedWatts, 0.0125, 1e-8, "Divider absorbed power (W)");
        Near(power.SuppliedWatts, 0.0125, 1e-8, "Divider supplied power (W)");
        Near(power.Branches.Single(branch => branch.Part == "V1").Watts.Value, -0.0125, 1e-8, "Supply sign (W)");
        var logic = Project.Create("Logic inverter");
        logic.Add(Circuit.Pulse, "vin", "0", 5);
        logic.Add(Circuit.LogicInverter, "vin", "out", 5);
        logic.Add(Circuit.Resistor, "out", "0", 1000);
        var result = solver.Run(logic, "tran");
        Near(Signal(result, "v(out)").Values.First(), 5, 1e-6, "Logic low input (V)");
        Near(Signal(result, "v(out)").Values.Last(), 0, 1e-6, "Logic high input (V)");
        if (PowerReport.Calculate(logic, solver).Complete) throw new Exception("Behavioral logic supply power is unknown.");
        logic.Parts[1].Negative = "0";
        if (!ElectricalRules.Check(logic).Any(issue => issue.Code == "logic_output_short"))
            throw new Exception("ERC missed shorted logic output.");
        var phases = ProjectStore.Copy(Samples.Create(Samples.ThreePhase));
        var threePhase = solver.Run(phases, "tran");
        var a = Signal(threePhase, "v(phase_a)").Values;
        var b = Signal(threePhase, "v(phase_b)").Values;
        var c = Signal(threePhase, "v(phase_c)").Values;
        if (a.Select((value, index) => Math.Abs(value + b[index] + c[index])).Max() > 0.000001)
            throw new Exception("The three phase voltages must sum to zero.");
        Near(a.Zip(b, (left, right) => left - right).Max(), 12 * Math.Sqrt(3), 0.01, "Three-phase line peak (V)");
    }

    private static void VerifyComponentLibrary(ISolver solver)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ef-library-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "Diode.kicad_sym");
            File.WriteAllText(file, "(kicad_symbol_lib (version 20241209) (generator test)" +
                " (symbol \"Base\" (symbol \"Base_0_1\" (polyline (pts (xy -1 0) (xy 1 0)))) " +
                "(symbol \"Base_1_1\" (pin passive line (at -3 0 0) (length 2) (name \"K\") (number \"1\")) " +
                "(pin passive line (at 3 0 180) (length 2) (name \"A\") (number \"2\"))))" +
                " (symbol \"1N4148\" (extends \"Base\") (property \"Description\" \"Switch (fast)\"))" +
                " (symbol \"Unsupported\" (property \"Description\" \"\\\"example\\\"\")))");
            var library = KiCadLibrary.Read(file);
            var imported = library.Single(entry => entry.Id == "Diode:1N4148");
            var customFile = Path.Combine(folder, "ThirdParty.kicad_sym");
            File.Copy(file, customFile);
            var external = KiCadLibrary.Read(customFile).Single(entry => entry.Id == "ThirdParty:1N4148");
            if (external.Kind != null || external.WithModel(Circuit.SwitchingDiode).Drawing.PinNumbers[0] != "2")
                throw new Exception("Unknown third-party libraries should require explicit mapping and preserve pins.");
            if (library.Count != 3 || imported.Kind != Circuit.SwitchingDiode || imported.Description != "Switch (fast)" ||
                imported.Drawing == null || !imported.Drawing.PinNumbers.SequenceEqual(new[] { "2", "1" }) ||
                library[2].Kind != null || library[2].Description != "\"example\"")
                throw new Exception("KiCad library parser lost an entry, escape, or component mapping.");
            var project = Project.Create("Library rectifier");
            project.Stop = 0.025;
            project.Step = 0.00005;
            project.Add(Circuit.Sine, "vin", "0", 5);
            var diode = imported.Place(project);
            diode.Positive = "vin";
            diode.Negative = "out";
            project.Add(Circuit.Resistor, "out", "0", 1000);
            var loaded = ProjectStore.Copy(project);
            if (loaded.Parts[1].LibrarySymbol != "Diode:1N4148" || loaded.Parts[1].ImportedSymbol.Strokes.Count != 3)
                throw new Exception("KiCad library identity must survive project serialization.");
            var result = solver.Run(loaded, "tran");
            var output = Signal(result, "v(out)");
            if (output.Values.Max() < 3.8 || output.Values.Min() < -0.01)
                throw new Exception("The library diode must conduct from its anode to its cathode.");
            if (Signal(result, "i(d1)").Values.Max() < 0.0038)
                throw new Exception("Diode branch current is missing or has inverted polarity.");
            var regulator = Project.Create("Zener");
            regulator.Add(Circuit.Voltage, "vin", "0", 10);
            regulator.Add(Circuit.Resistor, "vin", "out", 1000);
            regulator.Add(Circuit.ZenerDiode, "0", "out", 1);
            Near(Signal(solver.Run(regulator, "op"), "v(out)").Values[0], 5.1, 0.15, "Reverse zener clamp (V)");
            regulator.Parts[2].Kind = Circuit.SchottkyDiode;
            regulator.Parts[2].Positive = "out";
            regulator.Parts[2].Negative = "0";
            Near(Signal(solver.Run(regulator, "op"), "v(out)").Values[0], 0.244, 0.08, "Schottky forward drop (V)");
            var switched = Samples.Create(Samples.Divider);
            var toggle = switched.Add(Circuit.ManualSwitch, "out", "0", 0);
            Near(Signal(solver.Run(switched, "op"), "v(out)").Values[0], 2.5, 1e-5, "Switch open (V)");
            toggle.Value = 1;
            Near(Signal(solver.Run(switched, "op"), "v(out)").Values[0], 0, 0.001, "Switch closed (V)");
            var invalid = Project.Create("ERC example");
            invalid.AddUnconnected(Circuit.Resistor, 1000);
            var issues = ElectricalRules.Check(invalid);
            if (!issues.Any(issue => issue.Code == "missing_ground") ||
                issues.Count(issue => issue.Code == "unconnected_pin") != 2)
                throw new Exception("ERC must return individual missing ground and terminal findings.");
            File.AppendAllText(file, ")");
            ExpectInvalid(() => KiCadLibrary.Read(file), "Malformed KiCad library");
        }
        finally
        {
            File.Delete(Path.Combine(folder, "Diode.kicad_sym"));
            File.Delete(Path.Combine(folder, "ThirdParty.kicad_sym"));
            Directory.Delete(folder);
        }
    }

    private static void VerifyTemperatureComponents(ISolver solver)
    {
        var project = Project.Create("Temperature sensors");
        project.Add(Circuit.Voltage, "vin", "0", 1);
        var ntc = project.Add(Circuit.NtcThermistor, "vin", "0", Circuit.DefaultValue(Circuit.NtcThermistor));
        var rtd = project.Add(Circuit.PlatinumRtd, "vin", "0", Circuit.DefaultValue(Circuit.PlatinumRtd));
        project = ProjectStore.Copy(project);
        project.Environment.TempC = 25;
        var ambient = solver.Run(project, "op");
        Near(SimulationProbes.Current(ambient, ntc).Values[0], 0.0001, 1e-10, "10 kΩ NTC at 25 °C (A)");
        project.Environment.TempC = 100;
        var hot = solver.Run(project, "op");
        Near(SimulationProbes.Current(hot, rtd).Values[0], 1 / 138.5055, 1e-9, "Pt100 at 100 °C (A)");
        var hotNtc = SimulationProbes.Current(hot, ntc).Values[0];
        if (hotNtc <= 0.0001) throw new Exception("NTC current must increase as ambient temperature rises.");
        Near(SimulationProbes.Current(solver.Run(project, "ac"), ntc).Values[0], hotNtc, 1e-9, "NTC small-signal current (A)");

        var rc = Samples.Create(Samples.Rc);
        var capacitor = rc.Parts.Single(part => part.Kind == Circuit.Capacitor);
        capacitor.Kind = Circuit.PolarizedCapacitor;
        Near(Sample(solver.Run(ProjectStore.Copy(rc), "tran"), "v(out)", 0.001), 3.1606, 1e-4, "Polarized RC at 1 ms (V)");
        var floating = Project.Create("Capacitor blocks DC");
        floating.Add(Circuit.Voltage, "vin", "0", 1);
        floating.Add(Circuit.PolarizedCapacitor, "vin", "floating", 1e-6);
        if (!ElectricalRules.Check(floating).Any(issue => issue.Code == "floating_net" && issue.Net == "floating"))
            throw new Exception("A polarized capacitor must not be treated as a DC path.");
    }

    private static void VerifyLinearDrives(ISolver solver)
    {
        var source = Samples.Create(Samples.Divider);
        var conveyor = ProjectAgent.AssembleLinearDrive(source, solver, Circuit.Conveyor, null, System.Threading.CancellationToken.None);
        var hoist = ProjectAgent.AssembleLinearDrive(source, solver, Circuit.Hoist, null, System.Threading.CancellationToken.None);
        const string velocity = "velocity(x_u2_1)", travel = "travel(x_u2_1)", current = "i(x_u2_1)";
        Near(Signal(conveyor.Simulation, travel).Values.Last(), 1.37026, 0.001, "Conveyor travel (m)");
        Near(Signal(hoist.Simulation, travel).Values.Last(), 0.56759, 0.001, "Hoist travel (m)");
        Near(Signal(hoist.Simulation, velocity).Values.First(), 0, 1e-8, "Hoist starts from rest (m/s)");
        var conveyorSession = new EngineeringSession(conveyor.Draft, solver);
        conveyorSession.Apply(new EngineeringEdit { Operation = "set_parameter", Target = "X_U2_1", Value = 12 });
        var heavyConveyor = conveyorSession.Simulate("tran");
        if (Signal(heavyConveyor, travel).Values.Last() >= Signal(conveyor.Simulation, travel).Values.Last())
            throw new Exception("Reflected conveyor mass must slow the startup.");
        var hoistSession = new EngineeringSession(hoist.Draft, solver);
        var overload = hoistSession.Apply(new EngineeringEdit { Operation = "set_parameter", Target = "X_U2_1", Value = 8 });
        var overloaded = solver.Run(ProjectStore.Copy(overload), "tran");
        if (Signal(overloaded, travel).Values.Last() >= 0 ||
            Signal(overloaded, current).Values.Last() <= Signal(hoist.Simulation, current).Values.Last())
            throw new Exception("A hoist load above stall must descend and draw more current.");
        Near(Devices.Expand(hoist.Draft).Last().Value, 1.5, 0, "Original hoist load (kg)");
        if (source.Parts.Count != 3 || source.Devices.Count != 0) throw new Exception("Assembly must preserve its source project.");
    }

    private static void VerifyMotorFan(ISolver solver)
    {
        var source = Samples.Create(Samples.Divider);
        var run = ProjectAgent.AssembleMotorFan(source, solver, null, System.Threading.CancellationToken.None);
        if (source.Parts.Count != 3 || source.Devices.Count != 0 || run.Draft.PreferredAnalysis != "tran" ||
            run.Draft.Devices.Count != 3 || run.Draft.Environment.TempC != 40)
            throw new Exception("Motor assembly must produce a separate wired draft with transient settings.");
        const string motor = "X_U3_1";
        var speed = MotorModel.SignalName("speed", motor);
        var current = MotorModel.SignalName("current", motor);
        var torque = MotorModel.SignalName("torque", motor);
        Near(Signal(run.ColdStart, speed).Values.Last(), 0, 0.001, "Motor at 20 C (rpm)");
        Near(Signal(run.Simulation, speed).Values.First(), 0, 0.001, "Motor starts from rest (rpm)");
        var k = MotorModel.TorqueConstant;
        var b = MotorModel.DefaultDamping;
        var steadySpeed = k * 12 / (b * (MotorModel.WindingResistance + 0.25) + k * k);
        Near(Signal(run.Simulation, speed).Values.Last(), steadySpeed * 60 / (2 * Math.PI), 0.02, "Motor at 40 C (rpm)");
        Near(Signal(run.Simulation, torque).Values.Last(), b * steadySpeed, 1e-6, "Motor torque at 40 C (N m)");
        var amps = Signal(run.Simulation, current);
        if (amps.Values.Max() < amps.Values.Last() * 2)
            throw new Exception("The trajectory should show high starting current before back EMF reduces it.");
        var loaded = ProjectStore.Copy(run.Draft);
        var device = loaded.Devices.Last();
        device.Overrides = new System.Collections.Generic.List<DeviceParameter> {
            new DeviceParameter { PartId = device.Definition.Parts[0].Id, Value = 2 * b }
        };
        var loadedRun = solver.Run(loaded, "tran");
        if (Signal(loadedRun, speed).Values.Last() >= Signal(run.Simulation, speed).Values.Last() ||
            Signal(loadedRun, current).Values.Last() <= amps.Values.Last())
            throw new Exception("Loading the motor must reduce steady speed and raise winding current.");
        var reverse = Project.Create("Reverse motor");
        reverse.Add(Circuit.Voltage, "in", "0", -12);
        reverse.Add(Circuit.DcMotor, "in", "0", b);
        var reverseRun = solver.Run(reverse, "op");
        if (Signal(reverseRun, "rpm(x1)").Values[0] >= 0 || Signal(reverseRun, "torque(x1)").Values[0] >= 0)
            throw new Exception("Reversed supply must reverse speed and torque.");
    }

    private static void VerifyAdvancedAnalyses(ISolver solver)
    {
        var project = Samples.Create(Samples.Rc);
        var cutoff = 1 / (2 * Math.PI * 1000 * 1e-6);
        project.AcSweep = new AcSweep { Source = "V1", Spacing = "lin", Points = 3, StartHz = cutoff / 2, StopHz = cutoff * 1.5 };
        project.PreferredAnalysis = "ac";
        var ac = solver.Run(ProjectStore.Copy(project), "ac");
        if (ac.FrequencyHz.Count != 3 || ac.Time.Count != 0 || ac.AcSpacing != "lin")
            throw new Exception("Invalid frequency axis.");
        Near(ac.FrequencyHz[1], cutoff, 1e-8, "RC cutoff frequency (Hz)");
        var output = Signal(ac, "v(out)");
        Near(20 * Math.Log10(output.Values[1]), -3.0102999566, 1e-7, "RC cutoff magnitude (dBV)");
        Near(Math.Atan2(output.Imaginary[1], output.Real[1]) * 180 / Math.PI, -45, 1e-7, "RC cutoff phase (degrees)");
        Near(SimulationProbes.Difference(ac, "vin", "out").Values[1], 1 / Math.Sqrt(2), 1e-8, "AC differential voltage (V)");
        Near(Signal(ac, "i(c1)").Values[1], 0.001 / Math.Sqrt(2), 1e-10, "AC capacitor current (A)");
        project.AcSweep.Source = "Vmissing";
        ExpectInvalid(() => solver.Run(project, "ac"), "Missing AC excitation");

        var file = Path.Combine(Path.GetTempPath(), "electroforge-ac-" + Guid.NewGuid().ToString("N") + ".cir");
        try
        {
            File.WriteAllText(file, "RC small signal\nV1 vin 0 DC 5 AC 1\nR1 vin out 1k\nC1 out 0 1u\n.ac dec 20 10 10k\n.end\n");
            var format = new SpiceFormat();
            var imported = format.Open(file);
            if (imported.AcSweep.Source != "V1" || imported.AcSweep.Spacing != "dec" || imported.PreferredAnalysis != "ac")
                throw new Exception("The AC netlist did not keep its excitation or sweep settings.");
            format.Save(file, imported);
            var roundTrip = format.Open(file);
            var logSweep = solver.Run(roundTrip, "ac");
            if (logSweep.FrequencyHz.Count != 61) throw new Exception("Expected three decades with 20 intervals each.");
            Near(logSweep.FrequencyHz.Last(), 10000, 1e-7, "AC netlist round-trip sweep end (Hz)");
        }
        finally { File.Delete(file); }

        var divider = Samples.Create(Samples.Divider);
        var parameter = SimulationSweeps.Parameter(solver, divider, "op", "R2", 0, 2000, 1000);
        if (parameter.Points.Count != 3 || parameter.Points[0].Error == null || divider.Parts[2].Value != 1000)
            throw new Exception("A failed parameter sample must leave the original and later samples intact.");
        Near(Signal(parameter.Points[2].Simulation, "v(out)").Values[0], 10.0 / 3, 1e-7, "2 kΩ parameter sweep output (V)");
        var fan = Samples.Create(Samples.Fan);
        var temperatures = SimulationSweeps.Temperature(solver, fan, "op", 40, 20, -20);
        Near(Signal(temperatures.Points[0].Simulation, "v(fan)").Values[0], 11.85185185, 1e-6, "40 °C fan sweep output (V)");
        Near(Signal(temperatures.Points[1].Simulation, "v(fan)").Values[0], 0, 1e-6, "20 °C fan sweep output (V)");
    }

    private static void VerifyTopology(ISolver solver)
    {
        var blank = Project.Create("Independent terminals");
        foreach (var kind in Circuit.Kinds) blank.AddUnconnected(kind, Circuit.DefaultValue(kind));
        var pinCount = blank.Parts.Count * 2;
        var names = SchematicConnections.Resolve(blank).Values.ToArray();
        if (names.Length != pinCount || names.Distinct().Count() != pinCount || names.Contains("0"))
            throw new Exception("Every newly placed part must have independent floating terminals.");
        SchematicConnections.PlaceGround(blank, 100, 100);
        ExpectInvalid(() => solver.Run(blank, "op"), "An unwired GND does not reference the circuit");

        var stack = Project.Create("Series and split rails");
        var high = stack.AddUnconnected(Circuit.Voltage, 5);
        var low = stack.AddUnconnected(Circuit.Battery, 12);
        var load = stack.AddUnconnected(Circuit.Resistor, 1000);
        var ground = SchematicConnections.PlaceGround(stack, 120, 190);
        stack = Wire(stack, high, 1, low, 0);
        stack = Wire(stack, high, 0, load, 0);
        stack = Wire(stack, low, 1, load, 1);
        ExpectInvalid(() => solver.Run(stack, "op"), "A floating series loop remains unreferenced");
        stack = SchematicConnections.Connect(stack, new SchematicTerminal(low.Id, 1), new SchematicTerminal(ground.Id, 0));
        Near(BranchVoltage(solver, stack, load), 17, 1e-8, "Series sources under load (V)");
        var lostReference = SchematicConnections.RemoveWire(stack, stack.Wires.Last().Id);
        ExpectInvalid(() => solver.Run(lostReference, "op"), "Removing the ground wire removes the reference");
        var split = SchematicConnections.Connect(lostReference, new SchematicTerminal(high.Id, 1), new SchematicTerminal(ground.Id, 0));
        var splitNets = SchematicConnections.Resolve(split);
        var splitResult = solver.Run(split, "op");
        Near(SimulationProbes.Voltage(splitResult, splitNets[new SchematicTerminal(high.Id, 0)]).Values[0], 5, 1e-8, "Split positive rail (V)");
        Near(SimulationProbes.Voltage(splitResult, splitNets[new SchematicTerminal(low.Id, 1)]).Values[0], -12, 1e-8, "Split negative rail (V)");
        var disconnected = Devices.Disconnect(split, load.Id, 1);
        ExpectInvalid(() => solver.Run(disconnected, "op"), "Disconnect isolates one component terminal");
        if (SchematicConnections.RemoveItem(split, ground.Id).Wires.Count != split.Wires.Count - 1)
            throw new Exception("Ground deletion must remove only its attached wires.");

        var bridge = Project.Create("Wheatstone bridge");
        bridge.Add(Circuit.Voltage, "vin", "0", 10);
        bridge.Add(Circuit.Resistor, "vin", "leftmid", 1000);
        bridge.Add(Circuit.Resistor, "leftmid", "0", 1000);
        bridge.Add(Circuit.Resistor, "vin", "rightmid", 2000);
        bridge.Add(Circuit.Resistor, "rightmid", "0", 2000);
        var bridgeLeg = bridge.Add(Circuit.Resistor, "leftmid", "rightmid", 1000);
        Near(BranchVoltage(solver, bridge, bridgeLeg), 0, 1e-8, "Balanced bridge (V)");
        bridge.Parts[4].Value = 1000;
        Near(BranchVoltage(solver, bridge, bridgeLeg), 10d / 13, 1e-8, "Unbalanced bridge (V)");

        var parallel = Project.Create("Parallel supplies with series resistance");
        parallel.Add(Circuit.Voltage, "supply_a", "0", 5);
        parallel.Add(Circuit.Battery, "supply_b", "0", 5);
        parallel.Add(Circuit.Resistor, "supply_a", "out", 100);
        parallel.Add(Circuit.Resistor, "supply_b", "out", 100);
        parallel.Add(Circuit.Resistor, "out", "0", 100);
        Near(SimulationProbes.Voltage(solver.Run(parallel, "op"), "out").Values[0], 10d / 3, 1e-8, "Parallel sources (V)");
        parallel.Parts[1].Positive = "supply_a";
        ExpectInvalid(() => solver.Run(parallel, "op"), "Parallel ideal sources have an underdetermined branch current");

        var floating = Samples.Create(Samples.Divider);
        var floatingSource = floating.Add(Circuit.Voltage, "island_a", "island_b", 3);
        floating.Add(Circuit.Resistor, "island_a", "island_b", 1000);
        ExpectInvalid(() => solver.Run(floating, "op"), "Floating source island in a grounded project");
        floating.Add(Circuit.Capacitor, "island_a", "out", 1e-6);
        ExpectInvalid(() => solver.Run(floating, "tran"), "Capacitive link supplies no DC reference");
        floating.Add(Circuit.Resistor, "island_b", "out", 10000);
        Near(BranchVoltage(solver, floating, floatingSource), 3, 1e-8, "Floating source with a DC reference path (V)");

        var current = Project.Create("Current source and named gnd");
        current.Add(Circuit.CurrentSource, "0", "gnd", 0.0025);
        current.Add(Circuit.Resistor, "gnd", "0", 1000);
        var currentResult = solver.Run(current, "op");
        Near(SimulationProbes.Voltage(currentResult, "gnd").Values[0], 2.5, 1e-8, "Named gnd kept separate from node 0 (V)");
        Near(SimulationProbes.Current(currentResult, current.Parts[0]).Values[0], 0.0025, 1e-9, "Current source branch (A)");

        var wiredDivider = Samples.CreateWired(Samples.Divider);
        Near(SimulationProbes.Voltage(solver.Run(wiredDivider, "op"), "out").Values[0], 2.5, 1e-8, "Visible divider loop (V)");
        var wiredRc = Samples.CreateWired(Samples.Rc);
        Near(Sample(solver.Run(wiredRc, "tran"), "v(out)", 0.001), 3.16060039, 1e-6, "Visible RC loop at 1 ms (V)");
        var scope = SchematicConnections.PlaceOscilloscope(wiredRc, 480, 320);
        string positive, reference;
        if (SchematicConnections.TryGetScopeChannel(wiredRc, scope.Id, 0, out positive, out reference))
            throw new Exception("An unwired oscilloscope must not read ground or a different input by default.");
        var scopeNets = SchematicConnections.Resolve(wiredRc);
        var probeOut = scopeNets.First(item => item.Value == "out").Key;
        var probeGround = scopeNets.First(item => item.Value == "0").Key;
        var probeInput = scopeNets.First(item => item.Value == "vin").Key;
        var measuredRc = SchematicConnections.Connect(wiredRc, new SchematicTerminal(scope.Id, 0), probeOut);
        measuredRc = SchematicConnections.Connect(measuredRc, new SchematicTerminal(scope.Id, 1), probeGround);
        measuredRc = SchematicConnections.Connect(measuredRc, new SchematicTerminal(scope.Id, 2), probeOut);
        measuredRc = SchematicConnections.Connect(measuredRc, new SchematicTerminal(scope.Id, 3), probeInput);
        var instrumentFile = Path.Combine(Path.GetTempPath(), "electroforge-scope-" + Guid.NewGuid().ToString("N") + ".efproj");
        try
        {
            ProjectStore.Save(instrumentFile, measuredRc);
            measuredRc = ProjectStore.Load(instrumentFile);
        }
        finally { File.Delete(instrumentFile); }
        if (!SchematicConnections.TryGetScopeChannel(measuredRc, scope.Id, 0, out positive, out reference) ||
            positive != "out" || reference != "0")
            throw new Exception("The project round trip lost the wired oscilloscope channel.");
        var measuredResult = solver.Run(measuredRc, "tran");
        Near(Sample(measuredResult, "v(" + positive + ")", 0.001), 3.16060039, 1e-6,
            "Wired oscilloscope leaves RC output unchanged (V)");
        if (!SchematicConnections.TryGetScopeChannel(measuredRc, scope.Id, 1, out positive, out reference) ||
            positive != "out" || reference != "vin")
            throw new Exception("The project round trip lost the differential channel.");
        Near(SimulationProbes.ReadValue(measuredResult, SimulationProbes.Difference(measuredResult, positive, reference), 0.001),
            -1.83939961, 1e-6, "Wired oscilloscope channel B differential (V)");
        var withoutScope = SchematicConnections.RemoveItem(measuredRc, scope.Id);
        if (withoutScope.Oscilloscopes.Count != 0 || withoutScope.Wires.Count != measuredRc.Wires.Count - 4)
            throw new Exception("Removing the oscilloscope must remove only its four leads.");
        var shunt = wiredDivider.AddUnconnected(Circuit.Resistor, 1000);
        var branched = SchematicConnections.Branch(wiredDivider, wiredDivider.Wires[1].Id, 340, 62,
            new SchematicTerminal(shunt.Id, 0));
        branched = SchematicConnections.Connect(branched, new SchematicTerminal(shunt.Id, 1),
            new SchematicTerminal(branched.Grounds[0].Id, 0));
        Near(SimulationProbes.Voltage(solver.Run(branched, "op"), "out").Values[0], 5d / 3, 1e-8, "Mid-wire junction with load (V)");
        var shuntEnd = new SchematicTerminal(shunt.Id, 0);
        branched = SchematicConnections.RemoveWire(branched, branched.Wires.Single(item => item.From.Equals(shuntEnd)).Id);
        var branchNets = SchematicConnections.Resolve(branched);
        if (branchNets[shuntEnd] == "out" || branchNets[new SchematicTerminal(wiredDivider.Parts[2].Id, 0)] != "out")
            throw new Exception("Removing a branch wire must keep the original path connected.");

        var alternate = Wire(stack, high, 0, load, 0);
        if (alternate.Wires.Count != stack.Wires.Count) throw new Exception("Repeated wiring should be idempotent.");
        var before = SchematicConnections.Resolve(alternate);
        var reopenedFile = Path.Combine(Path.GetTempPath(), "electroforge-topology-" + Guid.NewGuid().ToString("N") + ".efproj");
        try
        {
            ProjectStore.Save(reopenedFile, alternate);
            var reopened = ProjectStore.Load(reopenedFile);
            if (!SchematicConnections.Resolve(reopened).All(pin => before[pin.Key] == pin.Value) ||
                reopened.Wires.Count != alternate.Wires.Count)
                throw new Exception("Saved wires and stable net names must survive a round-trip.");
            var severed = SchematicConnections.RemoveWire(reopened, reopened.Wires[1].Id);
            var nets = SchematicConnections.Resolve(severed);
            if (nets[new SchematicTerminal(high.Id, 0)] == nets[new SchematicTerminal(load.Id, 0)])
                throw new Exception("Deleting a bridge wire must split the electrical node.");
        }
        finally { File.Delete(reopenedFile); }
    }

    private static Project Wire(Project project, Part from, int fromPin, Part to, int toPin)
    {
        return SchematicConnections.Connect(project, new SchematicTerminal(from.Id, fromPin), new SchematicTerminal(to.Id, toPin));
    }

    private static double BranchVoltage(ISolver solver, Project project, Part part)
    {
        var nets = SchematicConnections.Resolve(project);
        var result = solver.Run(project, "op");
        return SimulationProbes.Difference(result, nets[new SchematicTerminal(part.Id, 0)],
            nets[new SchematicTerminal(part.Id, 1)]).Values[0];
    }

    private static void VerifyLibraryCatalog(ISolver solver, string examples)
    {
        var folder = examples == null ? null : Path.Combine(Path.GetDirectoryName(examples), "kicad-symbols-9.0.0");
        if (folder == null || !Directory.Exists(folder)) { Console.WriteLine("Library catalog: skipped (no bundled symbols)"); return; }
        var device = KiCadLibrary.Read(Path.Combine(folder, "Device.kicad_sym"));
        if (device.Count < 100) throw new Exception("The bundled Device library should expose many symbols.");
        if (device.Any(symbol => symbol.Preview == null || symbol.Preview.Strokes.Count == 0))
            throw new Exception("Every bundled symbol must produce a preview.");
        var resistor = device.Single(symbol => symbol.Id == "Device:R");
        if (LibraryCatalog.CategoryOf(resistor.Id, resistor.Kind) != "无源元件")
            throw new Exception("Device:R must be categorised as 无源元件.");
        if (LibraryCatalog.ModelStatus(resistor) != "可仿真 · 电阻")
            throw new Exception("Device:R must report a resistor model: " + LibraryCatalog.ModelStatus(resistor));
        var multiPin = device.FirstOrDefault(symbol => symbol.Drawing == null && symbol.PinCount > 2);
        if (multiPin == null) throw new Exception("The Device library should contain multi-pin symbols.");
        if (LibraryCatalog.ModelStatus(multiPin) != "无仿真模型")
            throw new Exception("A multi-pin symbol must report 无仿真模型: " + LibraryCatalog.ModelStatus(multiPin));
        if (LibraryCatalog.CategoryOf("Amplifier_Operational:LM358", null) != "运放与模拟")
            throw new Exception("Library name must drive the category for non-mapped symbols.");
        if (LibraryCatalog.CategoryOf("Vendor_Unknown:XYZ", null) != LibraryCatalog.Uncategorised)
            throw new Exception("Unknown libraries must fall into 未分类.");

        // Keyword search must reach Chinese aliases, model names and descriptions.
        var byAlias = LibraryCatalog.Search(device, "电阻");
        if (byAlias.Count == 0 || byAlias[0].Id != "Device:R")
            throw new Exception("Searching 电阻 must rank Device:R first.");
        var byKeyword = LibraryCatalog.Search(device, "thermistor");
        if (byKeyword.Count == 0) throw new Exception("Searching thermistor must find NTC symbols.");
        var diodes = KiCadLibrary.Read(Path.Combine(folder, "Diode.kicad_sym"));
        var hit = LibraryCatalog.Search(diodes, "1N4148").FirstOrDefault();
        if (hit == null || !hit.Id.EndsWith(":1N4148", StringComparison.Ordinal))
            throw new Exception("Exact model search must find Diode:1N4148.");
        if (LibraryCatalog.Rank(hit, "1n4148") != 0)
            throw new Exception("Model search must be case-insensitive and exact.");

        // Full search → place → simulate path with a real imported symbol.
        var circuit = Project.Create("Library placement");
        circuit.Add(Circuit.Voltage, "vin", "0", 5);
        var load = circuit.Add(Circuit.Resistor, "vin", "out", 1000);
        var diode = hit.Place(circuit);
        diode.Positive = "out";
        diode.Negative = "0";
        if (diode.LibrarySymbol != hit.Id || diode.ImportedSymbol == null)
            throw new Exception("Placing a library symbol must keep its id and drawing.");
        var op = solver.Run(circuit, "op");
        var drop = SimulationProbes.Voltage(op, "out").Values[0];
        if (!(drop > 0.4 && drop < 1.0)) throw new Exception("Placed 1N4148 forward drop must be 0.4–1.0 V, got " + drop);
        Console.WriteLine("Library 1N4148 forward drop (V): " + drop.ToString("G6", CultureInfo.InvariantCulture));
        if (load.Value != 1000) throw new Exception("Placement must not alter existing parts.");

        // Favourites, recents and import history are user state, not project data.
        var statePath = Path.Combine(Path.GetTempPath(), "electroforge-library-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var state = new LibraryState { Favorites = new System.Collections.Generic.List<string>(),
                Recent = new System.Collections.Generic.List<string>(), Imports = new System.Collections.Generic.List<LibraryImportRecord>() };
            state.ToggleFavorite("Device:R");
            state.Touch("Device:C");
            state.Touch("Device:R");
            state.AddImport(new LibraryImportRecord { File = "Device.kicad_sym", ImportedAt = LibraryState.Now(),
                Symbols = 3, Added = 2, Duplicates = 1, WithoutModel = 1 });
            state.Save(statePath);
            var loaded = LibraryState.Load(statePath);
            if (loaded.LoadError != null || loaded.Favorites.Count != 1 || loaded.Favorites[0] != "Device:R" ||
                loaded.Recent[0] != "Device:R" || loaded.Imports.Count != 1 || loaded.Imports[0].Duplicates != 1)
                throw new Exception("Library state must round-trip favourites, recents and import records.");
        }
        finally { File.Delete(statePath); }
    }

    private static void VerifyWiredAmmeter(ISolver solver)
    {
        var project = Samples.CreateWired(Samples.Divider);
        var source = project.Parts[0];
        var upper = project.Parts[1];
        var bridge = project.Wires.FirstOrDefault(wire =>
            (wire.From.Id == source.Id && wire.To.Id == upper.Id) || (wire.From.Id == upper.Id && wire.To.Id == source.Id));
        if (bridge == null) throw new Exception("Wired divider must contain a source-to-upper wire.");
        project = SchematicConnections.RemoveWire(project, bridge.Id);
        project.Parts[1].Positive = "in";
        var ammeter = SchematicConnections.PlaceInstrument(project, SchematicInstrument.Ammeter, 300, 240);
        project = SchematicConnections.Connect(project, new SchematicTerminal(ammeter.Id, 0), new SchematicTerminal(project.Parts[0].Id, 0));
        project = SchematicConnections.Connect(project, new SchematicTerminal(ammeter.Id, 1), new SchematicTerminal(project.Parts[1].Id, 0));
        Console.WriteLine(SpiceSolver.CreateNetlist(project, "op"));
        var result = solver.Run(project, "op");
        foreach (var signal in result.Signals.Where(item => item.Unit == "A")) Console.WriteLine("signal " + signal.Name + " = " + signal.Values[0]);
        Signal reading;
        string target, note;
        if (!InstrumentModels.TryRead(project, result, ammeter, out reading, out target, out note))
            throw new Exception("Wired ammeter in a wired divider must read: " + target);
        Console.WriteLine("wired ammeter target=" + target + " value=" + SimulationProbes.ReadValue(result, reading) + " note=" + note);
        Near(SimulationProbes.ReadValue(result, reading), 5 / 2000.1, 1e-9, "Wired ammeter series current (A)");
    }

    private static void VerifyInstruments(ISolver solver)
    {
        // Voltmeter: 10 MΩ in parallel with the lower divider leg. The reading must show
        // the loading instead of the ideal 2.5 V.
        var divider = Samples.Create(Samples.Divider);
        var voltmeter = SchematicConnections.PlaceInstrument(divider, SchematicInstrument.Voltmeter, 700, 200);
        divider = SchematicConnections.Connect(divider, new SchematicTerminal(voltmeter.Id, 0),
            new SchematicTerminal(divider.Parts[2].Id, 0));
        divider = SchematicConnections.Connect(divider, new SchematicTerminal(voltmeter.Id, 1),
            new SchematicTerminal(divider.Parts[2].Id, 1));
        var op = solver.Run(divider, "op");
        Signal voltage;
        string target, note;
        if (!InstrumentModels.TryRead(divider, op, voltmeter, out voltage, out target, out note))
            throw new Exception("A wired voltmeter must produce a reading: " + target);
        var loaded = 5 * (1000 * 1e7 / (1000 + 1e7)) / (1000 + 1000 * 1e7 / (1000 + 1e7));
        Near(SimulationProbes.ReadValue(op, voltage), loaded, 1e-6, "Voltmeter reads loaded divider (V)");
        if (Math.Abs(SimulationProbes.ReadValue(op, voltage) - 2.5) < 1e-9)
            throw new Exception("The voltmeter must load the circuit through its 10 MΩ input.");
        if (!string.Equals(note, "并联 10 MΩ · 正端 V+ 相对 V−", StringComparison.Ordinal))
            throw new Exception("Unexpected voltmeter note: " + note);

        // Ammeter: 100 mΩ inserted between the source and the upper resistor.
        var series = Samples.Create(Samples.Divider);
        series.Parts[1].Positive = "in";
        var ammeter = SchematicConnections.PlaceInstrument(series, SchematicInstrument.Ammeter, 700, 200);
        series = SchematicConnections.Connect(series, new SchematicTerminal(ammeter.Id, 0),
            new SchematicTerminal(series.Parts[0].Id, 0));
        series = SchematicConnections.Connect(series, new SchematicTerminal(ammeter.Id, 1),
            new SchematicTerminal(series.Parts[1].Id, 0));
        var seriesOp = solver.Run(series, "op");
        if (!InstrumentModels.TryRead(series, seriesOp, ammeter, out voltage, out target, out note))
            throw new Exception("A wired ammeter must produce a reading: " + target);
        var expected = 5 / 2000.1;
        Near(SimulationProbes.ReadValue(seriesOp, voltage), expected, 1e-9, "Ammeter reads series current (A)");
        Near(SimulationProbes.Voltage(seriesOp, "out").Values[0], 5 * 1000 / 2000.1, 1e-6, "Ammeter circuit keeps divider (V)");

        // Reversing the ammeter leads must reverse the sign, not the magnitude.
        var reversed = SchematicConnections.RemoveItem(series, ammeter.Id);
        var backMeter = SchematicConnections.PlaceInstrument(reversed, SchematicInstrument.Ammeter, 700, 260);
        reversed = SchematicConnections.Connect(reversed, new SchematicTerminal(backMeter.Id, 0),
            new SchematicTerminal(reversed.Parts[1].Id, 0));
        reversed = SchematicConnections.Connect(reversed, new SchematicTerminal(backMeter.Id, 1),
            new SchematicTerminal(reversed.Parts[0].Id, 0));
        var backwardOp = solver.Run(reversed, "op");
        if (!InstrumentModels.TryRead(reversed, backwardOp, backMeter, out voltage, out target, out note))
            throw new Exception("The reversed ammeter must still read: " + target);
        Near(SimulationProbes.ReadValue(backwardOp, voltage), -expected, 1e-9, "Reversed ammeter polarity (A)");

        // Two scopes must read their own channels only.
        var two = Samples.Create(Samples.Divider);
        var scopeA = SchematicConnections.PlaceInstrument(two, SchematicInstrument.Scope, 700, 200);
        var scopeB = SchematicConnections.PlaceInstrument(two, SchematicInstrument.Scope, 700, 320);
        two = SchematicConnections.Connect(two, new SchematicTerminal(scopeA.Id, 0), new SchematicTerminal(two.Parts[2].Id, 0));
        two = SchematicConnections.Connect(two, new SchematicTerminal(scopeA.Id, 1), new SchematicTerminal(two.Parts[2].Id, 1));
        two = SchematicConnections.Connect(two, new SchematicTerminal(scopeB.Id, 0), new SchematicTerminal(two.Parts[0].Id, 0));
        two = SchematicConnections.Connect(two, new SchematicTerminal(scopeB.Id, 1), new SchematicTerminal(two.Parts[0].Id, 1));
        var twoOp = solver.Run(two, "op");
        string positive, reference;
        if (!SchematicConnections.TryGetScopeChannel(two, scopeA.Id, 0, out positive, out reference))
            throw new Exception("Scope A must keep its own channel.");
        Near(SimulationProbes.Difference(twoOp, positive, reference).Values[0], 2.5, 1e-6, "Scope A reads divider output (V)");
        if (!SchematicConnections.TryGetScopeChannel(two, scopeB.Id, 0, out positive, out reference))
            throw new Exception("Scope B must keep its own channel.");
        Near(SimulationProbes.Difference(twoOp, positive, reference).Values[0], 5, 1e-6, "Scope B reads source (V)");
        if (SchematicConnections.TryGetScopeChannel(two, scopeA.Id, 1, out positive, out reference))
            throw new Exception("An unused scope channel must stay unwired.");

        // Settings and kind survive save/reopen.
        var liveScope = two.Oscilloscopes.Single(item => item.Id == scopeA.Id);
        liveScope.TimebaseMsPerDiv = 2;
        liveScope.RangeA = 0.5;
        liveScope.CursorSeconds = 0.001;
        liveScope.Cursor2Seconds = 0.0005;
        var file = Path.Combine(Path.GetTempPath(), "electroforge-instruments-" + Guid.NewGuid().ToString("N") + ".efproj");
        Project reopened;
        try
        {
            ProjectStore.Save(file, two);
            reopened = ProjectStore.Load(file);
        }
        finally { File.Delete(file); }
        var loadedScope = reopened.Oscilloscopes.Single(item => item.Id == scopeA.Id);
        if (loadedScope.EffectiveKind != SchematicInstrument.Scope || loadedScope.TimebaseMsPerDiv != 2 ||
            loadedScope.RangeA != 0.5 || loadedScope.CursorSeconds != 0.001 || loadedScope.Cursor2Seconds != 0.0005)
            throw new Exception("Instrument kind and settings must survive a round trip.");
        if (reopened.Oscilloscopes.Count != 2 || reopened.Oscilloscopes[1].EffectiveKind != SchematicInstrument.Scope)
            throw new Exception("Both scopes must survive a round trip.");

        // Same-net ammeter is reported instead of silently reading zero as a valid result.
        var shorted = Samples.Create(Samples.Divider);
        var shortMeter = SchematicConnections.PlaceInstrument(shorted, SchematicInstrument.Ammeter, 700, 200);
        shorted = SchematicConnections.Connect(shorted, new SchematicTerminal(shortMeter.Id, 0),
            new SchematicTerminal(shorted.Parts[2].Id, 0));
        shorted = SchematicConnections.Connect(shorted, new SchematicTerminal(shortMeter.Id, 1),
            new SchematicTerminal(shorted.Parts[2].Id, 0));
        if (InstrumentModels.TryRead(shorted, solver.Run(shorted, "op"), shortMeter, out voltage, out target, out note) ||
            note == null)
            throw new Exception("A shorted ammeter must be reported as invalid wiring.");

        // RMS and frequency are computed from real transient samples.
        var ac = Project.Create("AC meter definition");
        ac.Stop = 0.04;
        ac.Step = 0.00005;
        ac.PreferredAnalysis = "tran";
        ac.Add(Circuit.Sine, "vin", "0", 5);
        ac.Add(Circuit.Resistor, "vin", "0", 1000);
        var tran = solver.Run(ac, "tran");
        var stats = SignalMetrics.AnalyzeLastPeriods(tran.Time, SimulationProbes.Voltage(tran, "vin"));
        Near(stats.Rms, 5 / Math.Sqrt(2), 0.01, "AC RMS of 5 Vpk sine (V)");
        Near(stats.FrequencyHz, 50, 0.05, "AC frequency of 50 Hz sine (Hz)");
        Near(stats.PeakToPeak, 10, 0.02, "AC peak-to-peak of 5 Vpk sine (V)");
        Near(stats.Mean, 0, 0.01, "AC mean of symmetric sine (V)");
        var phasor = SignalMetrics.FromPhasor(new Signal { Name = "v(vin)", Unit = "V", Values = new System.Collections.Generic.List<double> { 5 } });
        Near(phasor.Rms, 5 / Math.Sqrt(2), 1e-12, "Phasor RMS of 5 V amplitude (V)");
    }

    private static void VerifyMultisimExport(ISolver solver, Project project)
    {
        var file = Path.Combine(Path.GetTempPath(), "electroforge-multisim-" + Guid.NewGuid().ToString("N") + ".cir");
        var format = new SpiceFormat();
        try
        {
            project.PreferredAnalysis = "dc";
            format.SaveForMultisim(file, project);
            var deck = File.ReadAllText(file);
            var imported = format.Open(file);
            if (imported.PreferredAnalysis != null || imported.Parts.Count != project.Parts.Count ||
                !imported.Parts.Zip(project.Parts, (actual, expected) => actual.Kind == expected.Kind &&
                    actual.Designator == expected.Designator && actual.Positive == expected.Positive &&
                    actual.Negative == expected.Negative && actual.Value == expected.Value).All(match => match))
                throw new Exception("Multisim export must preserve the parts and connections without analysis commands.");
            var unsupported = Samples.Create(Samples.Rc);
            ExpectInvalid(() => format.SaveForMultisim(file, unsupported), "Multisim unsupported source");
            if (File.ReadAllText(file) != deck)
                throw new Exception("An unsupported circuit must leave an existing Multisim export intact.");
            Near(Signal(solver.Run(imported, "op"), "v(out)").Values[0], 2.5, 1e-6, "Multisim netlist round-trip output (V)");
        }
        finally
        {
            project.PreferredAnalysis = null;
            File.Delete(file);
        }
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
        var original = Samples.Create(Samples.Divider);
        var agent = ProjectAgent.AssembleFan(original, solver, null, System.Threading.CancellationToken.None);
        VerifyFanRun(agent, solver, "Offline modular fan");
        if (original.Parts.Count != 3 || original.Devices.Count != 0)
            throw new Exception("Fan assembly must preserve the original project until apply.");
        var session = new EngineeringSession(original, solver, new[] { device });
        ExpectInvalid(() => session.Apply(new EngineeringEdit { Operation = "place_module", Kind = Guid.NewGuid().ToString() }),
            "Unregistered module");
        var placed = session.Apply(new EngineeringEdit { Operation = "place_module", Kind = device.Id, X = 100, Y = 110 });
        ExpectInvalid(() => session.Validate(), "Unbound module port");
        ExpectInvalid(() => session.Apply(new EngineeringEdit { Revision = session.Revision, Operation = "bind_port",
            Target = placed.Devices.Last().Name, Port = "missing", Net = "0" }), "Unknown module port");

        var monitoring = ProjectStore.Load(Path.Combine(examples, "fault.efproj"));
        var observed = Measurements.Load(Path.Combine(examples, monitoring.References.Single(item => item.Kind == "measurement").Uri));
        var fault = Measurements.Evaluate(solver, monitoring, observed);
        if (fault.Candidates.Count != 8 || !fault.Candidates[0].Score.HasValue || !fault.Interpretation.Contains("不能区分"))
            throw new Exception("Fault ranking must report indistinguishable candidates");
        Near(fault.Candidates[0].Score.Value, 0.35355339, 1e-6, "Best fault residual score");
        if (!workshop.Remove(plugin) || workshop.Installed().Length != 0) throw new Exception("Plugin removal failed");
        Console.WriteLine("Device round-trip, schematic, agent, plugin, environment and diagnosis: OK");
    }

    private static void VerifyFanRun(AgentRun run, ISolver solver, string label)
    {
        if (!run.Finished || run.Draft == null || run.Draft.Parts.Count != 0 || run.Draft.Devices.Count != 3 ||
            run.Draft.Devices.Any(item => !item.X.HasValue || !item.Y.HasValue) || run.Measurements.Count != 2)
            throw new Exception("Fan assembly must place, connect, and verify three reusable modules.");
        for (var index = 0; index < run.Measurements.Count; index++)
        {
            var measurement = run.Measurements[index];
            if (measurement.Environment.TempC != (index == 0 ? 20 : 40) || measurement.Analysis != "op" ||
                measurement.Signal.Name != "v(fan) − v(0)" || measurement.Signal.Unit != "V")
                throw new Exception("Fan measurement must record the target, environment, analysis and unit.");
            Near(measurement.Signal.Values.Single(), index == 0 ? 12 * 20 / (1e9 + 20) : 12 * 20 / 20.25,
                1e-6, label + " at " + measurement.Environment.TempC + " C (V)");
        }
        var reopened = ProjectStore.Copy(run.Draft);
        var result = solver.Run(reopened, "op");
        Near(SimulationProbes.Difference(result, "fan", "0").Values.Single(), 12 * 20 / 20.25, 1e-6,
            label + " after project round-trip (V)");
        if (!result.ModelNotes.Any(note => note.Contains("等效电阻负载")))
            throw new Exception("The modular fan must report its electrical model scope.");
    }
}
