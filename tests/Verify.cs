using System;
using System.Collections.Generic;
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
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        try
        {
            return RunMain(args);
        }
        catch (Exception ex)
        {
            Console.WriteLine("VERIFY_ERROR: " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    private static int RunMain(string[] args)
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
        VerifyAcFrequencyAndPower(solver);
        VerifyLibraryCatalog(solver, args.Length > 0 ? args[0] : null);
        VerifyMotorFan(solver);
        VerifyLinearDrives(solver);
        VerifyComponentLibrary(solver);
        VerifyLogicAndPower(solver);
        VerifyCircuitBridge(solver);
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
        VerifyBlenderBackend();
        VerifyPhaseB1ReusableComponents();
        VerifyPhaseB2Slice1();
        VerifyPhaseB2Slice2(args.Length > 0 ? args[0] : null);
        VerifyDeliverabilityAndBenchmarks(solver, args.Length > 0 ? args[0] : null);
        VerifyP0SandboxAndClosedLoop(solver);
        VerifyScopeRangeExport(solver);
        VerifySchematicAutoLayoutAndRouting(solver);
        VerifyPhaseCClosedLoopControl();
        VerifySlice3HudBenchmarkAndBackends();
        VerifyEngineeringPackageAndVisualDiff();
        VerifyPhaseDEngineeringAssistant(solver);
        VerifyPhaseEPhotoTwinAndDiagnosis();
        VerifyLibNgspiceAndControlLayer(solver);
        VerifyUx01StabilityMarginFormatting();
        VerifyUsabilityImprovements(solver);
        return 0;
    }

    private static void VerifyUsabilityImprovements(ISolver solver)
    {
        // UX-02: Pure resistor bench (no motor load) must report Applicability = no_motor_load, not 0.00% match
        var bench = BlockAssembly.Create();
        var vSrc = bench.PlaceOnGrid("bench_source", 0, 0, 0);
        var rLoad = bench.PlaceOnGrid("bench_resistor", 3, 0, 0);
        bench.SetBlockParam(vSrc.Id, "voltageV", 5.0);
        bench.SetBlockParam(vSrc.Id, "internalResistanceOhm", 0.0);
        bench.SetBlockParam(rLoad.Id, "resistanceOhm", 2200.0);
        bench.Wire(vSrc.Id, "+", rLoad.Id, "1");
        bench.Wire(vSrc.Id, "-", rLoad.Id, "2");
        var pureReport = MuJoCoSession.VerifyWithNgspice(bench, solver);
        if (pureReport.NgspiceSolved || pureReport.HasMotorLoad ||
            !string.Equals(pureReport.Applicability, "no_motor_load", StringComparison.Ordinal))
            throw new Exception("UX-02 pure resistor circuit must report no_motor_load instead of NgspiceSolved=true.");

        // UX-03: Modular car summary ActuatorCount must match InspectPreSimulation (2)
        var modCar = BlockAssembly.DemoModularCar();
        var modSum = modCar.Summarize();
        var modInsp = modCar.InspectPreSimulation(true);
        if (modSum.ActuatorCount != 2 || modSum.ActuatorCount != modInsp.ActuatorCount)
            throw new Exception("UX-03 DemoModularCar ActuatorCount mismatch: summary=" + modSum.ActuatorCount + ", inspect=" + modInsp.ActuatorCount);

        // UX-06: Single wire must NOT mark wire3d Done; split schematicSynced vs electricalSynced
        var partialBench = BlockAssembly.Create();
        var pv = partialBench.PlaceOnGrid("bench_source", 0, 0, 0);
        var pr = partialBench.PlaceOnGrid("bench_resistor", 3, 0, 0);
        partialBench.Wire(pv.Id, "+", pr.Id, "1");
        var wfPartial = WorkflowGuide.Evaluate3D(partialBench, false, true, false, 0, true, false, true, "R1 的 2 号端子未连接");
        var wireStep = wfPartial.Steps.First(s => s.Id == "wire3d");
        var syncStep = wfPartial.Steps.First(s => s.Id == "sync2d");
        if (wireStep.Status == WorkflowStepStatus.Done || !wireStep.Detail.Contains("未闭合"))
            throw new Exception("UX-06 single-wire bench must not be marked Done: " + wireStep.Status + " / " + wireStep.Detail);
        if (!syncStep.Detail.Contains("已同步") || !syncStep.Detail.Contains("未通过"))
            throw new Exception("UX-06 synced-but-failed state must distinguish sync from solve: " + syncStep.Detail);

        // UX-07 & UX-08: 3D error translation & visible ground symbol on 3D->2D sync
        var syncedProj = Project.Create("UX08 Bench");
        int nets;
        BlockCircuitSync.SyncToProject(bench, syncedProj, out nets);
        if (syncedProj.Grounds == null || syncedProj.Grounds.Count == 0)
            throw new Exception("UX-08 3D->2D sync must emit a visible GroundSymbol on reference net 0.");
        string focusBlock;
        var err3d = BlockCircuitSync.FormatErrorFor3D(bench, syncedProj, "R1 的 − 端子未连接（请拖动导线吸附至该引脚圆点）。", out focusBlock);
        if (!err3d.Contains("2 号端子") || !err3d.Contains("按 W") || focusBlock != rLoad.Id)
            throw new Exception("UX-07 3D error translation failed: " + err3d + " focus=" + focusBlock);

        // UX-09: Engineering unit parser
        double parsed;
        if (!Circuit.TryParseEngineeringValue("2.2k", out parsed) || Math.Abs(parsed - 2200.0) > 1e-9)
            throw new Exception("UX-09 failed to parse '2.2k'");
        if (!Circuit.TryParseEngineeringValue("10u", out parsed) || Math.Abs(parsed - 1e-5) > 1e-12)
            throw new Exception("UX-09 failed to parse '10u'");
        if (!Circuit.TryParseEngineeringValue("1M", out parsed) || Math.Abs(parsed - 1e6) > 1e-6)
            throw new Exception("UX-09 failed to parse '1M'");
        if (!Circuit.TryParseEngineeringValue("100m", out parsed) || Math.Abs(parsed - 0.1) > 1e-12)
            throw new Exception("UX-09 failed to parse '100m'");
        if (Circuit.TryParseEngineeringValue("abc", out parsed) || Circuit.TryParseEngineeringValue("", out parsed))
            throw new Exception("UX-09 must reject invalid values");

        // UX-11: Readable net aliases for internal n_... nets
        var autoProj = Project.Create("UX11 AutoNet");
        autoProj.Add(Circuit.Voltage, "n_888dcdfd5aaf1234", "0", 5.0);
        autoProj.Add(Circuit.Resistor, "n_888dcdfd5aaf1234", "0", 1000.0);
        var aliases = Circuit.BuildReadableNetAliases(autoProj);
        if (!aliases.ContainsKey("n_888dcdfd5aaf1234") || aliases["n_888dcdfd5aaf1234"].Item1 != "N1")
            throw new Exception("UX-11 readable net alias missing for auto-generated net.");

        Console.WriteLine("UX-02/03/06/07/08/09/11 Core Usability Regressions: OK");
    }

    private static void VerifyUx01StabilityMarginFormatting()
    {
        var car = BlockAssembly.DemoModularCar();
        var carStab = car.ComputeStability();
        var carInsp = car.InspectPreSimulation(true);
        var carText = StabilitySummary.FormatMarginMm(carStab.StabilityMarginMeters, includePositiveSign: true);
        if (carText != "+29.5 mm")
            throw new Exception("UX-01 DemoModularCar margin mismatch: expected '+29.5 mm', got '" + carText + "'");
        var carInspText = StabilitySummary.FormatMarginMm(carInsp.StabilityMarginMeters, includePositiveSign: true);
        if (carInspText != carText)
            throw new Exception("UX-01 DemoCar summary vs inspection margin mismatch: " + carText + " vs " + carInspText);

        var plate = BlockAssembly.Create();
        plate.Place("plate_100", 0, 0, 0);
        var plateStab = plate.ComputeStability();
        var plateText = StabilitySummary.FormatMarginMm(plateStab.StabilityMarginMeters, includePositiveSign: true);
        if (plateText != "+50.0 mm")
            throw new Exception("UX-01 single plate_100 margin mismatch: expected '+50.0 mm', got '" + plateText + "'");

        if (StabilitySummary.FormatMarginMm(0.0, true) != "0.0 mm")
            throw new Exception("UX-01 zero margin must format as '0.0 mm'");
        if (StabilitySummary.FormatMarginMm(-0.00001, true) != "0.0 mm")
            throw new Exception("UX-01 tiny negative margin rounding to zero must format as '0.0 mm'");
        if (StabilitySummary.FormatMarginMm(-0.01234, true) != "-12.3 mm")
            throw new Exception("UX-01 negative margin mismatch: " + StabilitySummary.FormatMarginMm(-0.01234, true));
        if (StabilitySummary.FormatMillimeters(29.47, true) != "+29.5 mm")
            throw new Exception("UX-01 DraftReview mm formatting mismatch");

        var prevCulture = System.Threading.Thread.CurrentThread.CurrentCulture;
        try
        {
            System.Threading.Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            if (StabilitySummary.FormatMarginMm(carStab.StabilityMarginMeters, true) != "+29.5 mm" ||
                StabilitySummary.FormatMarginMm(plateStab.StabilityMarginMeters, true) != "+50.0 mm" ||
                StabilitySummary.FormatMarginMm(-0.01234, true) != "-12.3 mm" ||
                StabilitySummary.FormatMarginMm(0.0, true) != "0.0 mm")
                throw new Exception("UX-01 stability margin formatting must remain invariant under de-DE culture.");
        }
        finally
        {
            System.Threading.Thread.CurrentThread.CurrentCulture = prevCulture;
        }

        Console.WriteLine("UX-01 Stability Margin Formatting (car=+29.5 mm, plate_100=+50.0 mm, zero/neg/de-DE): OK");
    }

    private static void VerifyPhaseEPhotoTwinAndDiagnosis()
    {
        // 1. E1 offline-by-default boundary + E3 wiring reconciliation (consistent / discrepancy / occluded_insufficient)
        var car = BlockAssembly.DemoCar();
        var doc = PhotoAnnotationDocument.Create("local_bench.jpg", "abc123def456");
        if (doc.AllowExternalUpload)
            throw new Exception("E1 PhotoAnnotationDocument must default to AllowExternalUpload = false (offline by default).");
        doc.Pins.Add(new PhotoPinAnnotation { Number = 1, NormX = 0.25, NormY = 0.5, Label = "电池正极" });
        doc.Occlusions.Add(new PhotoOcclusionRegion { Id = "occ1", NormX = 0.4, NormY = 0.4, NormW = 0.2, NormH = 0.2, Reason = "底盘盖板遮挡" });

        // Observe 1 matching wire, 1 unexpected extra wire (discrepancy), leave remaining schematic wires unseen (must be occluded_insufficient, NEVER open-circuit)
        var firstWire = car.Wires[0];
        doc.VisibleConnections.Add(new PhotoVisibleConnection
        {
            Id = "obs1",
            FromBlockId = firstWire.FromBlockId,
            FromTerminal = firstWire.FromTerminal,
            ToBlockId = firstWire.ToBlockId,
            ToTerminal = firstWire.ToTerminal
        });
        var wheels = car.Instances.Where(b => b.Type == "wheel_65").ToList();
        doc.VisibleConnections.Add(new PhotoVisibleConnection
        {
            Id = "obs2",
            FromBlockId = wheels[0].Id,
            FromTerminal = "M+",
            ToBlockId = wheels[1].Id,
            ToTerminal = "M-"
        });

        var rec = WiringReconciliationEngine.Reconcile(car, doc);
        if (rec.ConsistentCount != 1 || rec.DiscrepancyCount != 1 || rec.OccludedInsufficientCount != car.Wires.Count - 1)
            throw new Exception(string.Format(CultureInfo.InvariantCulture,
                "E3 reconciliation mismatch: consistent={0}, discrepancy={1}, occluded={2}",
                rec.ConsistentCount, rec.DiscrepancyCount, rec.OccludedInsufficientCount));

        var provReport = WiringReconciliationEngine.FormatProvenanceReport(doc, null, rec, null, null);
        if (!provReport.Contains("人工观察") || !provReport.Contains("模型推测") ||
            !provReport.Contains("实测读数") || !provReport.Contains("仿真结果"))
            throw new Exception("E3 provenance report must explicitly separate all 4 evidence sections.");

        // 2. E4 20-sample synthetic diagnosis benchmark (synthetic_clean vs synthetic_jittered split)
        var eval = EmDiagnosisBenchmark.Run20SampleEvaluation();
        if (eval.TotalSamples != 20 || eval.SyntheticCleanCount != 10 || eval.SyntheticJitteredCount != 10)
            throw new Exception("E4 benchmark must evaluate 20 samples (10 synthetic_clean + 10 synthetic_jittered).");
        if (!string.Equals(eval.DataOrigin, "synthetic_simulation_only", StringComparison.Ordinal))
            throw new Exception("E4 benchmark must explicitly declare DataOrigin = synthetic_simulation_only.");
        if (eval.Results.Any(r => r.Split != "synthetic_clean" && r.Split != "synthetic_jittered"))
            throw new Exception("E4 benchmark sample splits must only use synthetic_clean or synthetic_jittered.");
        if (eval.FalsePositiveRate > 0.0)
            throw new Exception("E4 healthy baseline false positive rate must be 0, got " + eval.FalsePositiveRate);
        if (eval.FalseNegativeRate > 0.1)
            throw new Exception("E4 fault false negative rate too high: " + eval.FalseNegativeRate);
        if (eval.AmbiguousPromptRate < 1.0)
            throw new Exception("E4 must flag all single-signal/ambiguous cases, got rate " + eval.AmbiguousPromptRate);
        if (eval.FaultTop1Accuracy < 0.85)
            throw new Exception("E4 fault top-1 accuracy below 85%: " + eval.FaultTop1Accuracy);

        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "Phase E PhotoTwin & 20-Sample Synthetic Diagnosis (E1/E3 reconcile 1/1/{0} + E4 20 synthetic samples: clean={1:P0}, jittered={2:P0}, FPR={3:P0}, FNR={4:P0}, ambigPrompt={5:P0}, top1={6:P0}, {7:0.#} ms): OK",
            rec.OccludedInsufficientCount, eval.SyntheticCleanAccuracy, eval.SyntheticJitteredAccuracy,
            eval.FalsePositiveRate, eval.FalseNegativeRate, eval.AmbiguousPromptRate, eval.FaultTop1Accuracy, eval.TotalWallMs));
    }

    private sealed class FailingSolver : ISolver
    {
        public Simulation Run(Project project, string analysis)
        {
            throw new InvalidOperationException("simulated ngspice solver failure");
        }
    }

    private static void VerifyPhaseDEngineeringAssistant(ISolver solver)
    {
        var eval = EngineeringDesignAssistant.RunFrozen20TaskEvaluation(solver);
        if (eval.TotalTasks != 20)
            throw new Exception("D4 frozen benchmark must contain exactly 20 tasks, got " + eval.TotalTasks);
        if (eval.FalseVerifiedClaims != 0)
            throw new Exception("BLOCKER: D4 detected " + eval.FalseVerifiedClaims + " false-verified claim(s) without executed simulation.");
        if (eval.ConflictDetectedCount != 3)
            throw new Exception("D1/D4 must detect all 3 mutually contradictory requirements, got " + eval.ConflictDetectedCount);
        if (eval.UnsupportedDetectedCount != 2)
            throw new Exception("D1/D4 must detect both unsupported physical domains, got " + eval.UnsupportedDetectedCount);
        if (eval.MatchedCount < 20)
        {
            var missed = eval.Results.Where(r => !r.Matched)
                .Select(r => r.Id + "(exp=" + r.ExpectedOutcome + ",got=" + r.ActualStatus + ")");
            throw new Exception("D4 frozen 20-task suite had mismatches: " + string.Join(", ", missed));
        }

        // Regression 1: Missing or failing SPICE solver must yield "unverified" (never "verified_pass")
        var car = BlockAssembly.DemoCar();
        var prompt = "设计一台平地差速小车，要求位移至少 0.2 m，最低母线电压 >= 8 V";
        var noSolverRep = EngineeringDesignAssistant.GenerateAndEvaluateCandidates(car, prompt, null, 2);
        if (noSolverRep.Status != "unverified" || noSolverRep.Candidates.Any(c => c.VerificationStatus == "verified_pass"))
            throw new Exception("Missing solver must produce unverified status (never verified_pass), got: " + noSolverRep.Status);
        if (noSolverRep.Candidates.All(c => c.UnverifiedItems == null || c.UnverifiedItems.Count == 0))
            throw new Exception("Missing solver must record explicit UnverifiedItems.");

        var failSolverRep = EngineeringDesignAssistant.GenerateAndEvaluateCandidates(car, prompt, new FailingSolver(), 2);
        if (failSolverRep.Status != "unverified" || failSolverRep.Candidates.Any(c => c.VerificationStatus == "verified_pass"))
            throw new Exception("Failing ngspice solver must produce unverified status (never verified_pass), got: " + failSolverRep.Status);
        if (failSolverRep.Candidates.Any(c => c.NgspiceSolved))
            throw new Exception("Failing ngspice solver must keep NgspiceSolved = false.");

        // Regression 2: Zero bus voltage (0 V / open power circuit) must fail MinBusVolts check
        var deadBusCar = BlockAssembly.DemoCar();
        deadBusCar.Wires.Clear(); // open circuit -> 0 V bus
        var spec = EngineeringDesignAssistant.ParseRequirement("设计一台平地差速小车，最低母线电压 >= 8 V");
        spec.MinDistanceMeters = 0.0; // isolate bus voltage check
        var zeroBusEval = EngineeringDesignAssistant.EvaluateCandidate(
            1, "零母线反例", "断开供电导线验证 0 V 母线拦截", deadBusCar, car, spec, solver, MuJoCoRuntime.Probe().Available);
        if (zeroBusEval.MinBusVolts > 0.1)
            throw new Exception("Zero-bus regression setup expected MinBusVolts <= 0.1 V, got " + zeroBusEval.MinBusVolts);
        if (zeroBusEval.VerificationStatus != "verified_fail")
            throw new Exception("Zero bus voltage must be marked verified_fail, got: " + zeroBusEval.VerificationStatus);
        if (zeroBusEval.FailureReasons == null || !zeroBusEval.FailureReasons.Any(r => r.Contains("最低母线电压偏低")))
            throw new Exception("Zero bus voltage must record explicit minimum bus voltage failure, got: " +
                string.Join("；", zeroBusEval.FailureReasons ?? new List<string>()));

        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "Phase D AI Design Assistant (D1 parse + D2 multi-candidate + D4 20/20 frozen tasks + solver-fail/zero-bus regressions, pass={0}, conflict={1}, unsupported={2}, falseVerified=0, {3:0.#} ms): OK",
            eval.VerifiedPassCount, eval.ConflictDetectedCount, eval.UnsupportedDetectedCount, eval.TotalWallMs));
    }

    private static void VerifyEngineeringPackageAndVisualDiff()
    {
        // 1. B3.2 Self-contained engineering package (.zip) export + round-trip verification
        var climber = EngineeringBenchmarks.CreateBenchClimber();
        var plan = climber.Blocks.CompilePlan("pkg_climber");
        List<SimFrame> frames;
        using (var sess = MuJoCoRuntime.CreateSession(plan))
        {
            for (var i = 0; i < 15; i++) sess.StepCoupled(climber.Blocks, 1.0, 0.0, true, 4, true);
            frames = new List<SimFrame>(sess.RecordedFrames);
        }
        var zipPath = Path.Combine(Path.GetTempPath(), "ef_pkg_" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            var manifest = EngineeringPackageExporter.ExportZip(climber, zipPath, frames);
            if (!File.Exists(zipPath) || !manifest.HasObj || !manifest.HasTelemetry || manifest.Entries.Count < 6)
                throw new Exception("Engineering package export missing expected artifacts.");
            using (var zip = System.IO.Compression.ZipFile.OpenRead(zipPath))
            {
                var names = new HashSet<string>(zip.Entries.Select(e => e.FullName), StringComparer.OrdinalIgnoreCase);
                foreach (var req in new[] { "project.efproj", "BOM.csv", "assembly.obj", "telemetry.csv", "SUMMARY.md", "manifest.json" })
                    if (!names.Contains(req))
                        throw new Exception("Engineering package zip missing required entry: " + req);
                using (var sr = new StreamReader(zip.GetEntry("project.efproj").Open(), System.Text.Encoding.UTF8))
                {
                    var reloaded = Json.FromString<Project>(sr.ReadToEnd());
                    if (reloaded.Blocks == null || reloaded.Blocks.Instances.Count != climber.Blocks.Instances.Count ||
                        !string.Equals(reloaded.BenchmarkKey, climber.BenchmarkKey, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("Reloaded project.efproj from engineering package lost fidelity.");
                }
            }

            // Atomic overwrite: overwriting an existing zip succeeds, and a locked destination must not lose original data
            var overwriteManifest = EngineeringPackageExporter.ExportZip(climber, zipPath, frames);
            if (!File.Exists(zipPath) || overwriteManifest.Entries.Count < 6)
                throw new Exception("Engineering package overwrite failed.");
            var originalBytes = File.ReadAllBytes(zipPath);
            bool lockRejected = false;
            using (var lockStream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { EngineeringPackageExporter.ExportZip(climber, zipPath, frames); }
                catch (IOException) { lockRejected = true; }
                catch (UnauthorizedAccessException) { lockRejected = true; }
            }
            if (!lockRejected)
                throw new Exception("ExportZip should fail when destination archive is exclusively locked.");
            if (!File.Exists(zipPath) || !File.ReadAllBytes(zipPath).SequenceEqual(originalBytes))
                throw new Exception("Failed overwrite must preserve original engineering package intact without data loss.");
            var leftoverTmp = Directory.GetFiles(Path.GetDirectoryName(zipPath), Path.GetFileName(zipPath) + ".tmp.*");
            if (leftoverTmp.Length != 0)
                throw new Exception("Failed overwrite must clean up temporary package files.");
        }
        finally { if (File.Exists(zipPath)) File.Delete(zipPath); }

        // 2. P1 Visual-only VisualMesh replacement: side-by-side diff + real MuJoCo dynamics invariance
        var baseCar = BlockAssembly.DemoCar();
        var visCar = baseCar.Copy();
        var targetBlock = visCar.Instances.First(b => b.Type == "battery_3s");
        targetBlock.VisualMesh = new BlenderMesh
        {
            Vertices = new[]
            {
                -0.02, -0.02, -0.01,
                 0.02, -0.02, -0.01,
                 0.00,  0.02,  0.02
            },
            Indices = new[] { 0, 1, 2 },
            Parts = new[] { new Solid { Shape = "box", Size = new[] { 0.04, 0.04, 0.03 }, Center = new[] { 0.0, 0.0, 0.0 } } }
        };

        var diff = AssemblyDiffAnalyzer.Compare(baseCar, visCar);
        if (!diff.VisualOnlyChange || diff.PhysicalChanged || diff.VisualChangedBlocks != 1)
            throw new Exception("AssemblyDiffAnalyzer must classify VisualMesh-only edit as VisualOnlyChange without physical change.");
        if (Math.Abs(diff.TotalMassKgBefore - diff.TotalMassKgAfter) > 1e-12 ||
            Math.Abs(diff.InertiaDiagBefore[0] - diff.InertiaDiagAfter[0]) > 1e-12)
            throw new Exception("VisualMesh-only edit must keep mass and inertia identical.");
        var diffText = diff.FormatComparisonText();
        if (!diffText.Contains("仅替换视觉外观") || !diffText.Contains("转动惯量"))
            throw new Exception("Visual diff text must explicitly warn that visual outline does not calibrate physics.");

        var repBase = MuJoCoSession.RunCoupledScenario(baseCar, 0.5, 1.0, 0.0, true);
        var repVis = MuJoCoSession.RunCoupledScenario(visCar, 0.5, 1.0, 0.0, true);
        if (Math.Abs(repBase.FinalX - repVis.FinalX) > 1e-12 ||
            Math.Abs(repBase.PeakCurrentAmps - repVis.PeakCurrentAmps) > 1e-12 ||
            Math.Abs(repBase.MinBusVolts - repVis.MinBusVolts) > 1e-12)
            throw new Exception("VisualMesh-only edit altered real MuJoCo/electrical dynamics!");

        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "B3.2 EngineeringPackage (.zip round-trip) + P1 Visual-Only Diff & MuJoCo Invariance (dX={0:E2} m, dI={1:E2} A): OK",
            Math.Abs(repBase.FinalX - repVis.FinalX), Math.Abs(repBase.PeakCurrentAmps - repVis.PeakCurrentAmps)));
    }

    private static void VerifySlice3HudBenchmarkAndBackends()
    {
        // 1. B1.2 Conflict name reporting in BlockTransform
        var car = BlockAssembly.DemoCar();
        var bat = car.Instances.First(b => b.Type == "battery_3s");
        bat.Label = "主锂电池";
        var sw = car.Instances.First(b => b.Type == "switch_toggle");
        sw.Label = "总电源开关";
        var tx = new BlockTransform(car, new[] { sw.Id }, false);
        tx.MoveTo(bat.X, bat.Y, bat.Z);
        if (!tx.Overlaps)
            throw new Exception("BlockTransform must detect overlap with battery.");
        var conflicts = tx.GetConflictNames(4);
        if (conflicts.Length == 0 || !conflicts.Any(c => c.Contains("主锂电池")))
            throw new Exception("BlockTransform.GetConflictNames must report conflicting part label, got: " + string.Join(", ", conflicts));
        tx.MoveTo(bat.X + 20, bat.Y + 20, bat.Z);
        if (tx.Overlaps || tx.GetConflictNames(4).Length != 0)
            throw new Exception("BlockTransform must report zero conflicts at clear grid coordinates.");

        // 2. Fast-clone fidelity check
        var cloned = car.Copy();
        if (cloned.Instances.Count != car.Instances.Count || cloned.Wires.Count != car.Wires.Count)
            throw new Exception("BlockAssembly.Copy fast clone count mismatch.");
        cloned.Instances[0].Label = "MUTATED_CLONE";
        if (car.Instances[0].Label == "MUTATED_CLONE")
            throw new Exception("BlockAssembly.Copy must isolate instances from original.");

        // 3. B2.5 50 / 200 / 500 block drag performance benchmark (hard gate: 200-block drag P95 < 100 ms)
        var dragResults = CoSimBenchmark.RunDragBenchmarks(100);
        if (dragResults.Count != 3)
            throw new Exception("Expected 3 drag benchmark tiers (50/200/500).");
        var b200 = dragResults.First(r => r.BlockCount == 200);
        if (b200.MoveP95Ms >= 100.0 || b200.StartMs >= 100.0)
            throw new Exception("200-block drag latency exceeded 100 ms gate: start=" + b200.StartMs + " ms, moveP95=" + b200.MoveP95Ms + " ms.");

        // 4. F2 Three-backend status inspection must not trigger eager MuJoCo LoadLibrary probe
        var probesBefore = MuJoCoRuntime.ProbeCount;
        string ngSrc, mjSrc;
        var ngPath = SpiceSolver.FindWithSource(out ngSrc);
        var mjPath = MuJoCoRuntime.FindDllWithSource(out mjSrc);
        var blStatus = BlenderPlugin.GetStatus();
        if (MuJoCoRuntime.ProbeCount != probesBefore)
            throw new Exception("MuJoCoRuntime.FindDllWithSource must not increment ProbeCount.");
        if (string.IsNullOrEmpty(ngSrc) || string.IsNullOrEmpty(mjSrc) || blStatus == null)
            throw new Exception("Backend status sources must be populated.");

        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "Slice3 (B1.2 HUD conflicts + B2.5 drag 50/200/500blk P95={0:0.###}/{1:0.###}/{2:0.###} ms, start200={3:0.##} ms, commit200={4:0.##} ms + F2 backends ng={5}/mj={6}/bl={7}): OK",
            dragResults[0].MoveP95Ms, dragResults[1].MoveP95Ms, dragResults[2].MoveP95Ms,
            b200.StartMs, b200.CommitMs, ngSrc, mjSrc, blStatus.Source));
    }

    private static void VerifyPhaseCClosedLoopControl()
    {
        // 1. Algebraic loop detection: pure combinational cycle (NOT A -> NOT B -> NOT A) must be rejected
        var cyclic = BlockAssembly.Create();
        var gA = cyclic.PlaceOnGrid("logic_gate", 0, 0, 1);
        gA.Params = new Dictionary<string, double> { { "gateOp", 2.0 } }; // NOT
        var gB = cyclic.PlaceOnGrid("logic_gate", 1, 0, 1);
        gB.Params = new Dictionary<string, double> { { "gateOp", 2.0 } }; // NOT
        cyclic.Wire(gA.Id, "OUT", gB.Id, "IN1");
        cyclic.Wire(gB.Id, "OUT", gA.Id, "IN1");
        var cycCheck = LogicControlEngine.ValidateAcyclic(cyclic);
        if (cycCheck.Valid || cycCheck.CycleBlockIds.Count != 2)
            throw new Exception("PhaseC algebraic loop detector failed to reject combinational cycle.");

        // Inserting a stateful logic_delay breaks the algebraic loop
        var acyclic = BlockAssembly.Create();
        var ga2 = acyclic.PlaceOnGrid("logic_gate", 0, 0, 1);
        ga2.Params = new Dictionary<string, double> { { "gateOp", 2.0 } };
        var dly = acyclic.PlaceOnGrid("logic_delay", 1, 0, 1);
        dly.Params = new Dictionary<string, double> { { "delaySeconds", 0.01 } };
        acyclic.Wire(ga2.Id, "OUT", dly.Id, "IN");
        acyclic.Wire(dly.Id, "OUT", ga2.Id, "IN1");
        if (!LogicControlEngine.ValidateAcyclic(acyclic).Valid)
            throw new Exception("PhaseC stateful logic_delay must break combinational loop.");

        var mjStatus = MuJoCoRuntime.Probe();
        if (!mjStatus.Available)
        {
            Console.WriteLine("Phase C closed-loop regressions: SKIPPED physics (MuJoCo unavailable)");
            return;
        }

        // 2. Reciprocating stage (往返滑台): upper/lower limit switches -> SR latch -> H-bridge IN1/IN2
        var stage = BlockAssembly.DemoCar();
        stage.Wires.Clear();
        var sBat = stage.Instances.First(b => b.Type == "battery_3s");
        var sSw = stage.Instances.First(b => b.Type == "switch_toggle");
        var sWheels = stage.Instances.Where(b => b.Type == "wheel_65").ToList();
        var sHb = stage.Place("driver_hbridge", 1, 1, 3);
        sHb.Params = new Dictionary<string, double> { { "rdsOnOhm", 0.10 } };
        var limHigh = stage.Place("sensor_limit", 5, 1, 1);
        limHigh.Params = new Dictionary<string, double> { { "axis", 0.0 }, { "triggerThresholdM", 0.24 }, { "triggerBelow", 0.0 } };
        var limLow = stage.Place("sensor_limit", 0, 1, 3);
        limLow.Params = new Dictionary<string, double> { { "axis", 0.0 }, { "triggerThresholdM", 0.02 }, { "triggerBelow", 1.0 } };
        var latch = stage.Place("logic_sr_latch", 3, 1, 3);
        latch.Params = new Dictionary<string, double> { { "initialQ", 0.0 }, { "resetDominant", 1.0 } };
        stage.Wire(sBat.Id, "+", sSw.Id, "IN");
        stage.Wire(sSw.Id, "OUT", sHb.Id, "VM");
        stage.Wire(sHb.Id, "GND", sBat.Id, "-");
        foreach (var w in sWheels)
        {
            stage.Wire(sHb.Id, "OUT1", w.Id, "M+");
            stage.Wire(sHb.Id, "OUT2", w.Id, "M-");
        }
        stage.Wire(limHigh.Id, "NO", latch.Id, "S");
        stage.Wire(limLow.Id, "NO", latch.Id, "R");
        stage.Wire(latch.Id, "QN", sHb.Id, "IN1");
        stage.Wire(latch.Id, "Q", sHb.Id, "IN2");

        var sPlan = stage.CompilePlan("phase_c_reciprocating_stage");
        bool hitUpper = false, returnedLower = false, advancedAgain = false;
        double sMaxX = double.MinValue, sMinAfterUpper = double.MaxValue;
        using (var sess = MuJoCoRuntime.CreateSession(sPlan))
        {
            for (var k = 0; k < 240; k++)
            {
                var fr = sess.StepCoupled(stage, 1.0, 0.0, true, 8, false);
                var x = fr.Poses[0].X;
                if (x > sMaxX) sMaxX = x;
                if (!hitUpper && x >= 0.14) hitUpper = true;
                if (hitUpper)
                {
                    if (x < sMinAfterUpper) sMinAfterUpper = x;
                    if (!returnedLower && x <= 0.06) returnedLower = true;
                    if (returnedLower && x >= 0.10) advancedAgain = true;
                }
            }
        }
        if (!hitUpper || !returnedLower || !advancedAgain)
            throw new Exception("PhaseC reciprocating stage failed: hitUpper=" + hitUpper +
                " returnedLower=" + returnedLower + " advancedAgain=" + advancedAgain +
                " maxX=" + sMaxX.ToString("F3", CultureInfo.InvariantCulture) +
                " minAfterUpper=" + sMinAfterUpper.ToString("F3", CultureInfo.InvariantCulture));

        // 3. Closed-loop differential steering (闭环差速转向): front distance sensor -> H-bridge reverses left wheel while right wheel stays forward
        var steerCar = BlockAssembly.DemoCar();
        steerCar.Wires.Clear();
        var dBat = steerCar.Instances.First(b => b.Type == "battery_3s");
        var dSw = steerCar.Instances.First(b => b.Type == "switch_toggle");
        var dWheels = steerCar.Instances.Where(b => b.Type == "wheel_65").OrderBy(w => w.Y).ToList();
        var hbLeft = steerCar.Place("driver_hbridge", 1, 1, 3);
        hbLeft.Params = new Dictionary<string, double> { { "rdsOnOhm", 0.12 }, { "triggerMode", 1.0 } }; // reverse left wheel on obstacle
        var dSensor = steerCar.Place("sensor_distance", 5, 1, 1);
        dSensor.Params = new Dictionary<string, double> { { "rangeMeters", 0.55 }, { "triggerDistanceM", 0.28 } };
        var dGate = steerCar.Place("logic_gate", 3, 1, 3);
        dGate.Params = new Dictionary<string, double> { { "gateOp", 1.0 } }; // OR pass-through
        steerCar.Wire(dBat.Id, "+", dSw.Id, "IN");
        steerCar.Wire(dSw.Id, "OUT", hbLeft.Id, "VM");
        steerCar.Wire(hbLeft.Id, "GND", dBat.Id, "-");
        steerCar.Wire(dSw.Id, "OUT", dSensor.Id, "VCC");
        steerCar.Wire(dSensor.Id, "GND", dBat.Id, "-");
        steerCar.Wire(dSensor.Id, "OUT", dGate.Id, "IN1");
        steerCar.Wire(dGate.Id, "OUT", hbLeft.Id, "IN2");
        // Left wheel via H-bridge, right wheel directly forward
        steerCar.Wire(hbLeft.Id, "OUT1", dWheels[0].Id, "M+");
        steerCar.Wire(hbLeft.Id, "OUT2", dWheels[0].Id, "M-");
        steerCar.Wire(dSw.Id, "OUT", dWheels[1].Id, "M+");
        steerCar.Wire(dWheels[1].Id, "M-", dBat.Id, "-");
        steerCar.Environment = BlockEnvironment.Default();
        steerCar.Environment.Obstacles.Add(new TerrainObstacle
        {
            Id = "steer_wall", Kind = "box", X = 0.36, Y = 0.04, LengthX = 0.04, WidthY = 0.80, HeightZ = 0.25
        });
        var dPlan = steerCar.CompilePlan("phase_c_diff_steer");
        double maxAbsYawDeg = 0;
        using (var sess = MuJoCoRuntime.CreateSession(dPlan))
        {
            for (var k = 0; k < 140; k++)
            {
                var fr = sess.StepCoupled(steerCar, 1.0, 0.0, true, 8, false);
                var p = fr.Poses[0];
                var yaw = Math.Atan2(2.0 * (p.Qw * p.Qz + p.Qx * p.Qy), 1.0 - 2.0 * (p.Qy * p.Qy + p.Qz * p.Qz)) * 180.0 / Math.PI;
                if (Math.Abs(yaw) > maxAbsYawDeg) maxAbsYawDeg = Math.Abs(yaw);
            }
        }
        if (maxAbsYawDeg < 15.0)
            throw new Exception("PhaseC closed-loop differential steering yaw too small: " + maxAbsYawDeg.ToString("F2", CultureInfo.InvariantCulture) + " deg");

        // 4. Contact stop (接触停机): front bumper -> SR latch (latched E-stop) -> MOSFET gate cutoff
        var stopCar = BlockAssembly.DemoCar();
        stopCar.Wires.Clear();
        var cBat = stopCar.Instances.First(b => b.Type == "battery_3s");
        var cSw = stopCar.Instances.First(b => b.Type == "switch_toggle");
        var cWheels = stopCar.Instances.Where(b => b.Type == "wheel_65").ToList();
        var bumper = stopCar.Place("sensor_bumper", 5, 1, 1);
        bumper.Params = new Dictionary<string, double> { { "triggerDistanceM", 0.05 } };
        var eStopLatch = stopCar.Place("logic_sr_latch", 3, 1, 3);
        eStopLatch.Params = new Dictionary<string, double> { { "initialQ", 0.0 } };
        var cutMosfet = stopCar.Place("power_mosfet", 1, 1, 3);
        cutMosfet.Params = new Dictionary<string, double> { { "vgsThresholdV", 2.0 }, { "rdsOnOhm", 0.05 } };
        stopCar.Wire(cBat.Id, "+", cSw.Id, "IN");
        stopCar.Wire(cSw.Id, "OUT", cutMosfet.Id, "D");
        foreach (var w in cWheels)
        {
            stopCar.Wire(cutMosfet.Id, "S", w.Id, "M+");
            stopCar.Wire(w.Id, "M-", cBat.Id, "-");
        }
        stopCar.Wire(bumper.Id, "NO", eStopLatch.Id, "S");
        stopCar.Wire(eStopLatch.Id, "QN", cutMosfet.Id, "G");
        stopCar.Environment = BlockEnvironment.Default();
        stopCar.Environment.Obstacles.Add(new TerrainObstacle
        {
            Id = "stop_wall", Kind = "box", X = 0.28, Y = 0.04, LengthX = 0.04, WidthY = 0.60, HeightZ = 0.25
        });
        var cPlan = stopCar.CompilePlan("phase_c_contact_stop");
        bool bumperFired = false;
        double peakCurrentA = 0, finalCurrentA = 0;
        using (var sess = MuJoCoRuntime.CreateSession(cPlan))
        {
            for (var k = 0; k < 120; k++)
            {
                var fr = sess.StepCoupled(stopCar, 1.0, 0.0, true, 8, false);
                if (fr.TotalCurrentAmps > peakCurrentA) peakCurrentA = fr.TotalCurrentAmps;
                finalCurrentA = fr.TotalCurrentAmps;
                if (fr.Sensors != null && fr.Sensors.Any(s => s.BlockType == "sensor_bumper" && s.Triggered))
                    bumperFired = true;
            }
        }
        if (!bumperFired || peakCurrentA < 0.5 || finalCurrentA > 1e-3)
            throw new Exception("PhaseC contact stop failed: bumperFired=" + bumperFired +
                ", peakI=" + peakCurrentA.ToString("F3", CultureInfo.InvariantCulture) +
                " A, finalI=" + finalCurrentA.ToString("F4", CultureInfo.InvariantCulture) + " A");

        Console.WriteLine("Phase C Closed-Loop Control (acyclic logic blocks, reciprocating stage, diff-steer yaw=" +
            maxAbsYawDeg.ToString("F1", CultureInfo.InvariantCulture) + " deg, latched contact-stop finalI=" +
            finalCurrentA.ToString("F4", CultureInfo.InvariantCulture) + " A): OK");
    }

    private static void VerifySchematicAutoLayoutAndRouting(ISolver solver)
    {
        // Start from divider and deliberately pile instruments & parts on top of each other
        var messy = Samples.Create(Samples.Divider);
        foreach (var part in messy.Parts) { part.X = 200; part.Y = 200; }
        var scope = SchematicConnections.PlaceInstrument(messy, SchematicInstrument.Scope, 200, 200);
        var vm = SchematicConnections.PlaceInstrument(messy, SchematicInstrument.Voltmeter, 200, 200);
        messy = SchematicConnections.Connect(messy, new SchematicTerminal(scope.Id, 0), new SchematicTerminal(messy.Parts[2].Id, 0));
        messy = SchematicConnections.Connect(messy, new SchematicTerminal(scope.Id, 1), new SchematicTerminal(messy.Parts[2].Id, 1));
        messy = SchematicConnections.Connect(messy, new SchematicTerminal(vm.Id, 0), new SchematicTerminal(messy.Parts[2].Id, 0));
        messy = SchematicConnections.Connect(messy, new SchematicTerminal(vm.Id, 1), new SchematicTerminal(messy.Parts[2].Id, 1));

        var beforeOp = solver.Run(messy, "op");
        var beforeVout = Signal(beforeOp, "v(out)").Values[0];
        var beforeAudit = SchematicLayout.Audit(messy);
        if (beforeAudit.ItemOverlaps == 0)
            throw new Exception("Messy piled-up layout must report item overlaps.");

        var tidy = SchematicLayout.TidyLayout(messy, true);
        var afterAudit = SchematicLayout.Audit(tidy);
        if (afterAudit.ItemOverlaps != 0 || afterAudit.WireBodyCollisions != 0 || afterAudit.InstrumentDockingIssues != 0)
            throw new Exception("TidyLayout failed to eliminate overlaps/collisions/docking issues: " +
                "overlaps=" + afterAudit.ItemOverlaps + " bodyHits=" + afterAudit.WireBodyCollisions +
                " docking=" + afterAudit.InstrumentDockingIssues + " findings=" + string.Join("; ", afterAudit.Findings));
        if (afterAudit.Score < 90)
            throw new Exception("TidyLayout score too low: " + afterAudit.Score);

        var afterOp = solver.Run(tidy, "op");
        Near(Signal(afterOp, "v(out)").Values[0], beforeVout, 1e-9, "TidyLayout preserves exact electrical v(out) (V)");

        // Verify EngineeringSession agent tools: place_instrument, rotate_item, move_item, tidy_layout, auto_route
        var session = new EngineeringSession(Samples.Create(Samples.Divider), solver);
        var p1 = session.Apply(new EngineeringEdit { Revision = session.Revision, Operation = "place_instrument", Kind = SchematicInstrument.Scope, X = 180, Y = 180 });
        var instId = p1.Oscilloscopes.Last().Id;
        session.Apply(new EngineeringEdit { Revision = session.Revision, Operation = "move_item", Target = instId, X = 240, Y = 100 });
        session.Apply(new EngineeringEdit { Revision = session.Revision, Operation = "rotate_item", Target = "R2", Rotation = 1 });
        var pTidy = session.Apply(new EngineeringEdit { Revision = session.Revision, Operation = "tidy_layout" });
        var sessionAudit = SchematicLayout.Audit(pTidy);
        if (sessionAudit.ItemOverlaps != 0 || sessionAudit.WireBodyCollisions != 0)
            throw new Exception("EngineeringSession tidy_layout left overlaps/collisions.");
        Console.WriteLine("Schematic auto-layout, A* obstacle-avoiding router & audit (before=" + beforeAudit.Score +
            " -> after=" + afterAudit.Score + "): OK");
    }

    private static void VerifyScopeRangeExport(ISolver solver)
    {
        // Build a real ngspice delayed-edge circuit: 50 Hz square-wave function generator (flat +5 V for 0..10 ms, drops to 0 V at 10 ms) across 1 kΩ divider
        var proj = Project.Create("延迟阶跃验证");
        proj.Stop = 0.015;
        proj.Step = 0.0001;
        var r1 = proj.Add(Circuit.Resistor, "in", "out", 1000.0);
        var r2 = proj.Add(Circuit.Resistor, "out", "0", 1000.0);
        var fg = SchematicConnections.PlaceInstrument(proj, SchematicInstrument.FunctionGenerator, 80, 160);
        fg.Waveform = SchematicInstrument.WaveSquare;
        fg.Amplitude = 2.5;
        fg.OffsetVolts = 2.5;
        fg.FrequencyHz = 50.0;
        fg.DutyPercent = 50.0;
        proj = SchematicConnections.Connect(proj, new SchematicTerminal(fg.Id, 0), new SchematicTerminal(r1.Id, 0));
        proj = SchematicConnections.Connect(proj, new SchematicTerminal(fg.Id, 1), new SchematicTerminal(r2.Id, 1));
        var tran = solver.Run(proj, "tran");
        var vout = SimulationProbes.Voltage(tran, "out");

        // 0.5..2.5 ms is completely flat at +2.5 V (before the 10 ms edge)
        var flatStats = SignalMetrics.Analyze(tran.Time, vout, 0.0005, 0.0025);
        if (flatStats.PeakToPeak > 1e-3)
            throw new Exception("Flat window 0.5..2.5 ms before 10 ms edge must be flat, got p2p=" + flatStats.PeakToPeak);

        // 9.0..11.0 ms brackets the 10 ms transition from 2.5 V down to 0 V
        var stepStats = SignalMetrics.Analyze(tran.Time, vout, 0.009, 0.011);
        Near(stepStats.Maximum, 2.5, 0.05, "Delayed edge window max (V)");
        Near(stepStats.Minimum, 0.0, 0.05, "Delayed edge window min (V)");

        List<Signal> slicedSignals;
        var sliced = MeasurementExport.SliceTransient(tran, new[] { vout }, 0.009, 0.011, out slicedSignals);
        Near(sliced.Time.First(), 0.009, 1e-9, "Sliced export start (s)");
        Near(sliced.Time.Last(), 0.011, 1e-9, "Sliced export end (s)");
        Near(slicedSignals[0].Values.First(), 2.5, 0.05, "Sliced export start value (V)");
        Near(slicedSignals[0].Values.Last(), 0.0, 0.05, "Sliced export end value (V)");

        var tmpCsv = Path.Combine(Path.GetTempPath(), "ef-scope-slice-" + Guid.NewGuid().ToString("N") + ".csv");
        var tmpNotes = MeasurementExport.SidecarPath(tmpCsv);
        try
        {
            MeasurementExport.WriteCsvWithNotes(tmpCsv, sliced, slicedSignals, new MeasurementExportMetadata
            {
                Project = proj,
                SourceLabel = "虚拟示波器",
                ExtraNotes = new List<string> { "示波器显示窗口: 9 ms ～ 11 ms" }
            });
            var rows = File.ReadAllLines(tmpCsv);
            if (rows.Length < 10) throw new Exception("Sliced CSV has too few rows: " + rows.Length);
            var t0 = double.Parse(rows[1].Split(',')[0], CultureInfo.InvariantCulture);
            var t1 = double.Parse(rows[rows.Length - 1].Split(',')[0], CultureInfo.InvariantCulture);
            Near(t0, 0.009, 1e-9, "CSV first row time (s)");
            Near(t1, 0.011, 1e-9, "CSV last row time (s)");
            var notes = File.ReadAllText(tmpNotes);
            if (!notes.Contains("示波器显示窗口")) throw new Exception("Sidecar notes missing scope window annotation.");
        }
        finally
        {
            if (File.Exists(tmpCsv)) File.Delete(tmpCsv);
            if (File.Exists(tmpNotes)) File.Delete(tmpNotes);
        }
        Console.WriteLine("Scope delayed-step windowing and CSV range export: OK");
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

    private static void VerifyCircuitBridge(ISolver solver)
    {
        var p = Samples.CreateWired(Samples.Divider);
        var a = p.Blocks = BlockCircuitSync.SyncFromProject(p);
        var r = p.Parts.Single(x => x.Designator == "R1");
        var rb = a.Instances.Single(x => x.Designator == "R1");
        var identity = r.Id;
        var wires = Json.ToString(p.Wires);
        var original = Json.ToString(p);
        var foreign = EngineeringBenchmarks.CreateBenchClimber().Blocks;
        ExpectInvalid(() => {
            int ignored;
            BlockCircuitSync.SyncToProject(foreign, p, out ignored);
        }, "Foreign assembly links");
        if (Json.ToString(p) != original) throw new Exception("Foreign sync changed the original circuit before rejecting it");
        int n;
        a.SetBlockParam(rb.Id, "resistanceOhm", 2000);
        BlockCircuitSync.SyncToProject(a, p, out n);
        if (p.Parts.Count != 3 || !p.Parts.Any(x => x.Id == identity && x.Value == 2000 && x.X == 260) ||
            Json.ToString(p.Wires) != wires || p.Junctions.Count != 1)
            throw new Exception("3D edit must preserve the original divider, part IDs, layout, junctions and routes");
        Near(PowerReport.Calculate(p, solver).SuppliedWatts, 25.0 / 3000, 1e-8, "Bridge 3D to 2D divider W");
        var supply = a.Instances.Single(x => x.Designator == "V1");
        double volts, ohms;
        BlockPowerTopology.ResolveSourceParams(supply, out volts, out ohms);
        Near(ohms, 0, 0, "Bridge ideal supply resistance");
        a.SetBlockParam(supply.Id, "internalResistanceOhm", 10);
        BlockCircuitSync.SyncToProject(a, p, out n);
        if (p.Parts.Count != 4 || p.Parts.Single(x => x.Id == identity).Value != 2000)
            throw new Exception("Internal resistance must not replace a divider resistor");
        Near(PowerReport.Calculate(p, solver).SuppliedWatts, 25.0 / 3010, 1e-8, "Bridge series resistance W");
        p.Parts.Single(x => x.Id == a.CircuitLinks[supply.Id][1]).Value = 20;
        BlockCircuitSync.SyncParametersFromProject(p, a);
        Near(supply.Params["internalResistanceOhm"], 20, 0, "Bridge linked series resistance");
        a.SetBlockParam(supply.Id, "internalResistanceOhm", 0);
        BlockCircuitSync.SyncToProject(a, p, out n);
        if (Json.ToString(p.Wires) != wires || p.Parts.Count != 3) throw new Exception("Restoring ideal supply changed external wiring");
        var broken = SchematicConnections.Disconnect(p, new SchematicTerminal(identity, 0));
        if (BlockCircuitSync.SyncFromProject(broken).Wires.Count != 2) throw new Exception("2D disconnect left stale 3D wire");
        var removed = SchematicConnections.RemoveItem(p, identity);
        if (BlockCircuitSync.SyncFromProject(removed).Instances.Any(x => x.Id == rb.Id)) throw new Exception("Stale 3D resistor after 2D delete");
        var added = a.Copy();
        var extra = added.PlaceOnGrid("bench_resistor", 16, 0, 1);
        added.SetBlockParam(extra.Id, "resistanceOhm", 470);
        BlockCircuitSync.SyncToProject(added, p, out n);
        var extraPart = p.Parts.Single(x => x.Id == added.CircuitLinks[extra.Id][0]);
        Near(extraPart.Value, 470, 0, "Bridge unconnected 3D resistor");
        added.Wire(extra.Id, "1", rb.Id, "1");
        BlockCircuitSync.SyncToProject(added, p, out n);
        var joined = SchematicConnections.Resolve(p);
        if (joined[new SchematicTerminal(extraPart.Id, 0)] != joined[new SchematicTerminal(identity, 0)])
            throw new Exception("Missing 3D to 2D terminal connection");
        added.Remove(extra.Id);
        BlockCircuitSync.SyncToProject(added, p, out n);
        if (p.Parts.Count != 3 || Json.ToString(p.Wires) != wires) throw new Exception("3D delete corrupted the original graph");
        p = ProjectStore.Copy(p);
        r = p.Parts.Single(x => x.Id == identity);
        r.Designator = "R17"; r.Value = 3000;
        p.AddUnconnected(Circuit.Capacitor, 1e-9);
        var updated = p.Blocks = BlockCircuitSync.SyncFromProject(p);
        var kept = updated.Instances.Single(x => x.Id == rb.Id);
        if (kept.Designator != "R17" || kept.Params["resistanceOhm"] != 3000 ||
            !updated.Instances.Any(x => x.Designator == "C1") || updated.Wires.Count != 3)
            throw new Exception("2D edits must retain 3D identity and propagate added unconnected components");
        updated.Wires.Clear();
        BlockCircuitSync.SyncToProject(updated, p, out n);
        if (SchematicConnections.Resolve(p).Where(x => p.Parts.Any(y => y.Id == x.Key.Id))
            .Select(x => x.Value).Distinct().Count() != 8) throw new Exception("Last 3D disconnect left stale 2D nets");
        for (int i = 0; i < 26; i++) p.AddUnconnected(Circuit.Resistor, 100);
        if (BlockCircuitSync.SyncFromProject(p).Instances.Count(x => x.Designator != null) != p.Parts.Count)
            throw new Exception("2D projection silently truncated the circuit");
        var op = Project.Create("四端子");
        var gain = op.Add(Circuit.Vcvs, "out", "0", 2, "in", "0");
        op.Add(Circuit.Voltage, "in", "0", 3);
        op.Add(Circuit.Resistor, "out", "0", 1000);
        op.Blocks = BlockCircuitSync.SyncFromProject(op);
        var block = op.Blocks.Instances.Single(x => x.Designator == gain.Designator);
        if (BlockCatalog.Get(block.Type).Terminals.Length != 4 || op.Blocks.Wires.Count != 5)
            throw new Exception("Bridge lost control pins");
        BlockCircuitSync.SyncToProject(op.Blocks, op, out n);
        if (op.Parts[0].Kind != Circuit.Vcvs || op.Parts[0].ControlPositive != "in")
            throw new Exception("Controlled source was substituted");

        var drive = Project.Create("机电桥接");
        drive.Add(Circuit.Voltage, "vcc", "0", 5);
        var sw = drive.Add(Circuit.ManualSwitch, "vcc", "drive", 1);
        var motor = drive.Add(Circuit.DcMotor, "drive", "0", MotorModel.DefaultDamping);
        drive.Stop = 1; drive.Step = 0.001;
        drive.Blocks = BlockCircuitSync.SyncFromProject(drive);
        var plan = drive.Blocks.CompilePlan("bridge_drive");
        double bus, current, torque, electric, mechanical, speed;
        new LumpedBusCoupler().StepCoupling(drive.Blocks, plan, 1, 0, true, new double[64], new double[plan.Actuators.Count],
            out bus, out current, out torque, out electric, out mechanical, out speed);
        Near(bus, 5, 1e-8, "Bridge ideal motor bus V");
        Near(current, 5.0 / MotorModel.WindingResistance, 1e-8, "Bridge stalled winding A");
        if (!(current > 0) || !(torque > 0)) throw new Exception("Closed 2D switch did not power the motor");
        if (MuJoCoRuntime.Probe().Available)
        {
            var spin = MuJoCoSession.RunCoupledScenario(drive.Blocks, 1, 1, 0, true);
            var rpm = Signal(solver.Run(drive, "tran"), MotorModel.SignalName("speed", motor.Designator)).Values.Last();
            var speed2d = rpm * 2 * Math.PI / 60;
            // ngspice models the closed switch as 10 milliohms; the power graph uses an ideal contact.
            Near(speed2d, 0.025 * 5 / (0.0001 * 4.01 + 0.025 * 0.025), 0.01, "Bridge ngspice rotor rad/s");
            Near(spin.Branches.Single().FinalWheelRadPerSec, speed2d, 0.2, "Bridge MuJoCo rotor rad/s");
        }
        sw.Value = 0;
        drive.Blocks = BlockCircuitSync.SyncFromProject(drive);
        if (BlockPowerTopology.Analyze(drive.Blocks, true).Branches.Any(x => x.Status == PowerConnectionStatus.Closed))
            throw new Exception("Open 2D switch still powered the motor");
        var car = Project.Create("3D native");
        car.Blocks = BlockAssembly.DemoCar();
        BlockCircuitSync.SyncToProject(car.Blocks, car, out n);
        var carNets = SchematicConnections.Resolve(car);
        var carCopy = ProjectStore.Copy(car);
        carCopy.Blocks = BlockCircuitSync.SyncFromProject(carCopy);
        if (Json.ToString(carCopy.Blocks.Wires) != Json.ToString(car.Blocks.Wires))
            throw new Exception("Round trip must preserve native car wiring");
        var wire = car.Wires.First(w => carNets[w.From] != "0" && !carNets[w.From].Contains("_emf_"));
        var cut = SchematicConnections.Resolve(SchematicConnections.RemoveWire(car, wire.Id));
        if (cut[wire.From] == cut[wire.To]) throw new Exception("Removed native car wire is still connected");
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
        var pinCount = blank.Parts.Sum(part => Circuit.PinCount(part.Kind));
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

        // New virtual instruments: Function Generator, DMM (DCV + Ohm), Bode Plotter, Wattmeter, Logic Analyzer.
        var fgProj = Project.Create("Function Generator + Bode");
        fgProj.Stop = 0.004;
        fgProj.Step = 0.00001;
        fgProj.AcSweep = new AcSweep { StartHz = 10, StopHz = 10000, Points = 40, Spacing = "dec" };
        var fgR = fgProj.Add(Circuit.Resistor, "vin", "out", 1000);
        var fgC = fgProj.Add(Circuit.Capacitor, "out", "0", 1e-6);
        var fg = SchematicConnections.PlaceInstrument(fgProj, SchematicInstrument.FunctionGenerator, 100, 100);
        fg.Waveform = SchematicInstrument.WaveSine;
        fg.Amplitude = 5;
        fg.FrequencyHz = 1000;
        fgProj = SchematicConnections.Connect(fgProj, new SchematicTerminal(fg.Id, 0), new SchematicTerminal(fgR.Id, 0));
        fgProj = SchematicConnections.Connect(fgProj, new SchematicTerminal(fg.Id, 1), new SchematicTerminal(fgC.Id, 1));
        var bodeInst = SchematicConnections.PlaceInstrument(fgProj, SchematicInstrument.BodePlotter, 400, 100);
        fgProj = SchematicConnections.Connect(fgProj, new SchematicTerminal(bodeInst.Id, 0), new SchematicTerminal(fgR.Id, 0));
        fgProj = SchematicConnections.Connect(fgProj, new SchematicTerminal(bodeInst.Id, 2), new SchematicTerminal(fgC.Id, 0));
        var fgTran = solver.Run(fgProj, "tran");
        var fgInStats = SignalMetrics.AnalyzeLastPeriods(fgTran.Time, SimulationProbes.Voltage(fgTran, "vin"));
        Near(fgInStats.Rms, 5 / Math.Sqrt(2), 0.02, "Function generator 1 kHz 5 Vpk sine RMS (V)");
        Near(fgInStats.FrequencyHz, 1000, 5, "Function generator frequency (Hz)");
        var fgAc = solver.Run(fgProj, "ac");
        BodeReading bodeRead;
        string bodeTarget, bodeNote;
        if (!InstrumentModels.TryReadBode(fgProj, fgAc, bodeInst, out bodeRead, out bodeTarget, out bodeNote))
            throw new Exception("Bode plotter must resolve RC low-pass transfer function.");
        Near(bodeRead.LowFrequencyGainDb, 0, 0.05, "Bode RC low-frequency gain (dB)");
        Near(bodeRead.CutoffFrequencyHz, 159.155, 2.0, "Bode RC -3 dB cutoff (Hz)");

        // DMM Ohmmeter measures a passive 2.2 kOhm resistor accurately.
        var ohmProj = Project.Create("DMM Ohm test");
        var dutR = ohmProj.Add(Circuit.Resistor, "a", "0", 2200);
        var dmm = SchematicConnections.PlaceInstrument(ohmProj, SchematicInstrument.Multimeter, 300, 100);
        dmm.MeterMode = SchematicInstrument.ModeOhm;
        ohmProj = SchematicConnections.Connect(ohmProj, new SchematicTerminal(dmm.Id, 0), new SchematicTerminal(dutR.Id, 0));
        ohmProj = SchematicConnections.Connect(ohmProj, new SchematicTerminal(dmm.Id, 1), new SchematicTerminal(dutR.Id, 1));
        double dmmVal;
        string dmmUnit, dmmTarget, dmmNote;
        WaveformStatistics dmmStats;
        if (!InstrumentModels.TryReadMultimeter(ohmProj, solver.Run(ohmProj, "op"), dmm, out dmmVal, out dmmUnit, out dmmTarget, out dmmNote, out dmmStats))
            throw new Exception("DMM ohmmeter must read passive resistor.");
        Near(dmmVal, 2200, 0.2, "DMM Ohmmeter reading of 2.2 kOhm (Ohm)");

        // Wattmeter measures DC power accurately.
        var wattProj = Project.Create("Wattmeter DC test");
        var wV = wattProj.Add(Circuit.Voltage, "vin", "0", 10);
        var wR = wattProj.Add(Circuit.Resistor, "load", "0", 100);
        var watt = SchematicConnections.PlaceInstrument(wattProj, SchematicInstrument.Wattmeter, 320, 100);
        wattProj = SchematicConnections.Connect(wattProj, new SchematicTerminal(watt.Id, 0), new SchematicTerminal(wR.Id, 0));
        wattProj = SchematicConnections.Connect(wattProj, new SchematicTerminal(watt.Id, 2), new SchematicTerminal(wV.Id, 0));
        wattProj = SchematicConnections.Connect(wattProj, new SchematicTerminal(watt.Id, 3), new SchematicTerminal(wR.Id, 0));
        WattmeterReading wattRead;
        string wattTarget, wattNote;
        if (!InstrumentModels.TryReadWattmeter(wattProj, solver.Run(wattProj, "op"), watt, out wattRead, out wattTarget, out wattNote))
            throw new Exception("Wattmeter must read DC load power.");
        var expectedI = 10.0 / 100.1;
        Near(wattRead.ActivePowerWatts, expectedI * expectedI * 100.0, 1e-4, "Wattmeter DC active power (W)");

        // Logic analyzer captures square wave from function generator.
        var logicProj = Project.Create("Logic Analyzer test");
        logicProj.Stop = 0.003;
        logicProj.Step = 0.00001;
        var lR = logicProj.Add(Circuit.Resistor, "clk", "0", 1000);
        var lFg = SchematicConnections.PlaceInstrument(logicProj, SchematicInstrument.FunctionGenerator, 100, 100);
        lFg.Waveform = SchematicInstrument.WaveSquare;
        lFg.Amplitude = 2.5;
        lFg.OffsetVolts = 2.5;
        lFg.FrequencyHz = 1000;
        logicProj = SchematicConnections.Connect(logicProj, new SchematicTerminal(lFg.Id, 0), new SchematicTerminal(lR.Id, 0));
        var la = SchematicConnections.PlaceInstrument(logicProj, SchematicInstrument.LogicAnalyzer, 360, 100);
        la.ThresholdVolts = 2.5;
        logicProj = SchematicConnections.Connect(logicProj, new SchematicTerminal(la.Id, 0), new SchematicTerminal(lR.Id, 0));
        LogicCapture laCap;
        string laTarget, laNote;
        if (!InstrumentModels.TryReadLogic(logicProj, solver.Run(logicProj, "tran"), la, out laCap, out laTarget, out laNote) ||
            laCap.Channels.Count != 1 || !laCap.Channels[0].States.Contains(0) || !laCap.Channels[0].States.Contains(1))
            throw new Exception("Logic analyzer must capture both 0 and 1 states from square wave.");
        Console.WriteLine("Logic analyzer square wave capture: OK (" + laCap.Time.Count + " samples)");
    }

    private static void VerifyAcFrequencyAndPower(ISolver solver)
    {
        // 1. Custom-frequency sine source (1 kHz) and round-trip persistence.
        var custom = Project.Create("1 kHz sine");
        custom.Stop = 0.005;
        custom.Step = 5e-6;
        custom.PreferredAnalysis = "tran";
        var v1k = custom.Add(Circuit.Sine, "vin", "0", 10);
        v1k.FrequencyHz = 1000;
        custom.Add(Circuit.Resistor, "vin", "0", 1000);
        var copy = ProjectStore.Copy(custom);
        if (copy.Parts[0].FrequencyHz != 1000 || copy.Parts[0].EffectiveFrequencyHz != 1000)
            throw new Exception("Custom sine frequency must survive project serialization.");
        var badFreq = ProjectStore.Copy(custom);
        badFreq.Parts[0].FrequencyHz = -50;
        ExpectInvalid(() => Circuit.Validate(badFreq, false), "Negative sine frequency");
        var badPartFreq = ProjectStore.Copy(custom);
        badPartFreq.Parts[1].FrequencyHz = 100;
        ExpectInvalid(() => Circuit.Validate(badPartFreq, false), "Frequency on resistor");
        var tran1k = solver.Run(custom, "tran");
        var stats1k = SignalMetrics.AnalyzeLastPeriods(tran1k.Time, SimulationProbes.Voltage(tran1k, "vin"));
        Near(stats1k.FrequencyHz, 1000, 1.0, "Custom 1 kHz sine measured frequency (Hz)");
        Near(stats1k.Rms, 10 / Math.Sqrt(2), 0.02, "Custom 1 kHz sine RMS (V)");

        // 2. RLC series resonance at f0 = 1000 Hz: X_L == X_C, PF == 1, Q_L + Q_C == 0.
        var rlc = Project.Create("RLC series resonance");
        rlc.Stop = 0.010;
        rlc.Step = 5e-6;
        rlc.PreferredAnalysis = "tran";
        var vRes = rlc.Add(Circuit.Sine, "vin", "0", 10);
        vRes.FrequencyHz = 1000;
        rlc.Add(Circuit.Resistor, "vin", "n1", 100);
        rlc.Add(Circuit.Inductor, "n1", "n2", 0.01);
        rlc.Add(Circuit.Capacitor, "n2", "0", 1.0 / (4 * Math.PI * Math.PI * 1000 * 1000 * 0.01));
        var rlcPower = PowerReport.CalculateAc(rlc, solver);
        var rBranch = rlcPower.Branches.Single(b => b.Part == "R1");
        var lBranch = rlcPower.Branches.Single(b => b.Part == "L1");
        var cBranch = rlcPower.Branches.Single(b => b.Part == "C1");
        Near(rBranch.CurrentRms.Value, 10 / (Math.Sqrt(2) * 100), 5e-4, "RLC resonance current RMS (A)");
        Near(rBranch.ActiveWatts.Value, 0.5, 5e-3, "RLC resonance resistor active power (W)");
        Near(rBranch.PowerFactor.Value, 1.0, 5e-3, "RLC resonance resistor PF");
        Near(rlcPower.AbsorbedActiveWatts, rlcPower.SuppliedActiveWatts, 5e-3, "RLC resonance power balance (W)");
        var expectedQ = Math.Pow(10 / (Math.Sqrt(2) * 100), 2) * (2 * Math.PI * 1000 * 0.01);
        Near(lBranch.ReactiveVar.Value, expectedQ, 5e-3, "RLC resonance inductor Q (var)");
        Near(cBranch.ReactiveVar.Value, -expectedQ, 5e-3, "RLC resonance capacitor Q (var)");

        // 3. RL inductive AC steady-state at 50 Hz (X_L = R = 100 ohm => current lags voltage by 45 deg).
        var rl = Project.Create("RL AC 50 Hz");
        rl.Stop = 0.12;
        rl.Step = 5e-5;
        rl.PreferredAnalysis = "tran";
        rl.Add(Circuit.Sine, "vin", "0", 10);
        rl.Add(Circuit.Resistor, "vin", "mid", 100);
        rl.Add(Circuit.Inductor, "mid", "0", 100.0 / (2 * Math.PI * 50));
        var rlTran = solver.Run(rl, "tran");
        var rlPhase = SignalMetrics.PhaseDifferenceDegrees(rlTran.Time,
            SimulationProbes.Voltage(rlTran, "vin"), SimulationProbes.Current(rlTran, rl.Parts[1]), 0.08, 0.12, 50);
        Near(rlPhase, -45.0, 0.5, "RL inductive current-minus-voltage phase (deg)");
        var rlPower = PowerReport.CalculateAc(rl, solver);
        var rlR = rlPower.Branches.Single(b => b.Part == "R1");
        var rlL = rlPower.Branches.Single(b => b.Part == "L1");
        Near(rlR.CurrentRms.Value, 0.05, 5e-4, "RL AC current RMS (A)");
        Near(rlR.ActiveWatts.Value, 0.25, 3e-3, "RL AC active power (W)");
        Near(rlL.ReactiveVar.Value, 0.25, 3e-3, "RL AC inductive reactive power (var)");

        // 4. RC capacitive AC steady-state at 50 Hz (X_C = R = 100 ohm => current leads voltage by 45 deg).
        var rc = Project.Create("RC AC 50 Hz");
        rc.Stop = 0.12;
        rc.Step = 5e-5;
        rc.PreferredAnalysis = "tran";
        rc.Add(Circuit.Sine, "vin", "0", 10);
        rc.Add(Circuit.Resistor, "vin", "mid", 100);
        rc.Add(Circuit.Capacitor, "mid", "0", 1.0 / (2 * Math.PI * 50 * 100));
        var rcTran = solver.Run(rc, "tran");
        var rcPhase = SignalMetrics.PhaseDifferenceDegrees(rcTran.Time,
            SimulationProbes.Voltage(rcTran, "vin"), SimulationProbes.Current(rcTran, rc.Parts[1]), 0.08, 0.12, 50);
        Near(rcPhase, 45.0, 0.5, "RC capacitive current-minus-voltage phase (deg)");
        var rcPower = PowerReport.CalculateAc(rc, solver);
        var rcC = rcPower.Branches.Single(b => b.Part == "C1");
        Near(rcC.ReactiveVar.Value, -0.25, 3e-3, "RC AC capacitive reactive power (var)");

        // 5. Symmetric 3-phase Delta-connected resistive load (U_p_pk = 12 V => U_L_rms = 12*sqrt(3/2), P_total = 6.48 W).
        var delta = Project.Create("Three-phase Delta");
        delta.Stop = 0.06;
        delta.Step = 5e-5;
        delta.PreferredAnalysis = "tran";
        delta.Add(Circuit.Sine, "phase_a", "0", 12).PhaseDegrees = 0;
        delta.Add(Circuit.Sine, "phase_b", "0", 12).PhaseDegrees = -120;
        delta.Add(Circuit.Sine, "phase_c", "0", 12).PhaseDegrees = 120;
        delta.Add(Circuit.Resistor, "phase_a", "phase_b", 100);
        delta.Add(Circuit.Resistor, "phase_b", "phase_c", 100);
        delta.Add(Circuit.Resistor, "phase_c", "phase_a", 100);
        var deltaPower = PowerReport.CalculateAc(delta, solver);
        var rab = deltaPower.Branches.Single(b => b.Part == "R1");
        Near(rab.VoltageRms.Value, 12 * Math.Sqrt(1.5), 0.02, "3-phase Delta line voltage RMS (V)");
        Near(rab.ActiveWatts.Value, 2.16, 0.01, "3-phase Delta single-phase active power (W)");
        Near(deltaPower.AbsorbedActiveWatts, 6.48, 0.03, "3-phase Delta total active power (W)");
        Near(deltaPower.SuppliedActiveWatts, 6.48, 0.03, "3-phase Delta total supplied power (W)");

        // 6. All 10 university Circuits course acceptance cases pass real-ngspice verification.
        var courseReports = CourseCases.VerifyAll(solver);
        if (courseReports.Count != 10)
            throw new Exception("Expected 10 university course cases.");
        foreach (var report in courseReports)
        {
            if (!report.Passed)
            {
                var failed = report.Checks.First(c => !c.Passed);
                throw new Exception("Course case " + report.Key + " failed: " + failed.Metric +
                    " expected " + failed.Expected + " actual " + failed.Actual);
            }
            Console.WriteLine("Course " + report.Number + " (" + report.Key + "): PASS (" + report.Checks.Count + " checks)");
        }
        var theveninCheck = courseReports.Single(r => r.Key == CourseCases.Thevenin);
        if (!theveninCheck.Checks.Any(c => c.Metric.Contains("Uoc")) || !theveninCheck.Checks.Any(c => c.Metric.Contains("Req")))
            throw new Exception("Thevenin course verification must explicitly verify Uoc and Req.");
        var pfCourseCheck = courseReports.Single(r => r.Key == CourseCases.PowerFactor);
        if (!pfCourseCheck.Checks.Any(c => c.Metric.Contains("补偿前")))
            throw new Exception("Power-factor course verification must compare before vs after compensation.");
        var rlcAcPower = PowerReport.CalculateAc(CourseCases.Create(CourseCases.RlcResonance), solver);
        if (rlcAcPower.Branches.Single(b => b.Part == "L1").Nature != "感性（电流滞后）")
            throw new Exception("Pure inductor L1 must be classified as inductive, not power source: " + rlcAcPower.Branches.Single(b => b.Part == "L1").Nature);
        var pfAcPower = PowerReport.CalculateAc(CourseCases.Create(CourseCases.PowerFactor), solver);
        if (pfAcPower.Branches.Single(b => b.Part == "C1").Nature != "容性（电流超前）")
            throw new Exception("Pure capacitor C1 must be classified as capacitive, not power source: " + pfAcPower.Branches.Single(b => b.Part == "C1").Nature);

        // 7. Lab report generation produces real-solver-backed Markdown and structured data.
        var rlcReport = LabReport.Generate(CourseCases.Create(CourseCases.RlcResonance), solver, "tran");
        if (rlcReport.AcPower == null || rlcReport.CourseVerification == null || !rlcReport.CourseVerification.Passed ||
            !rlcReport.Markdown.Contains("交流稳态功率") || !rlcReport.Markdown.Contains("理论计算与真实仿真误差对照"))
            throw new Exception("Lab report must include AC power and course error comparison for RLC resonance.");
        var rlcR1Sig = rlcReport.Signals.Single(s => string.Equals(s.Name, "i(r1)", StringComparison.OrdinalIgnoreCase));
        if (!rlcR1Sig.FrequencyHz.HasValue || Math.Abs(rlcR1Sig.FrequencyHz.Value - 1000.0) > 2.0)
            throw new Exception("RLC resonance i(r1) frequency must be detected near 1000 Hz.");
        var rlcN1Sig = rlcReport.Signals.Single(s => string.Equals(s.Name, "v(n1)", StringComparison.OrdinalIgnoreCase));
        if (!rlcN1Sig.Rms.HasValue || rlcN1Sig.Rms.Value > 0.02)
            throw new Exception("RLC resonance steady-state v(n1) RMS must reflect steady state (~0 V), got " + rlcN1Sig.Rms);
        var rcReport = LabReport.Generate(CourseCases.Create(CourseCases.RcTransient), solver, "tran");
        if (!rcReport.Markdown.Contains("## 4.") || !rcReport.Markdown.Contains("瞬态关键时刻采样"))
            throw new Exception("Transient lab report must keep sequential section numbering and include key-timepoint sampling.");
        var dcReport = LabReport.Generate(CourseCases.Create(CourseCases.KclKvl), solver, "op");
        if (dcReport.DcPower == null || !dcReport.Markdown.Contains("直流功率分析"))
            throw new Exception("Lab report must include DC power analysis for operating point circuits.");
        Console.WriteLine("Lab report generation (DC + AC + transient + course error table): OK");

        // 8. Multi-terminal university course devices (VCVS, VCCS, Ideal OpAmp, NPN BJT, Ideal Transformer).
        VerifyMultiTerminalDevices(solver);
    }

    private static void VerifyMultiTerminalDevices(ISolver solver)
    {
        // VCVS: Vin = 2 V, gain = 3 => Vout = 6 V.
        var vcvs = Project.Create("VCVS test");
        vcvs.Add(Circuit.Voltage, "vin", "0", 2);
        vcvs.Add(Circuit.Vcvs, "vout", "0", 3, "vin", "0");
        vcvs.Add(Circuit.Resistor, "vout", "0", 1000);
        Near(SimulationProbes.Voltage(solver.Run(vcvs, "op"), "vout").Values[0], 6.0, 1e-6, "VCVS output voltage (V)");

        // VCCS: Vin = 2 V, gm = 0.01 S (current from 0 to vout => +20 mA into 500 ohm) => Vout = +10 V.
        var vccs = Project.Create("VCCS test");
        vccs.Add(Circuit.Voltage, "vin", "0", 2);
        vccs.Add(Circuit.Vccs, "0", "vout", 0.01, "vin", "0");
        vccs.Add(Circuit.Resistor, "vout", "0", 500);
        Near(SimulationProbes.Voltage(solver.Run(vccs, "op"), "vout").Values[0], 10.0, 1e-6, "VCCS output voltage (V)");

        // Ideal OpAmp inverting amplifier: Vin = 1 V, R1 = 1 kOhm, Rf = 4.7 kOhm => Vout = -4.7 V.
        var opamp = Project.Create("OpAmp inverting amplifier");
        opamp.Add(Circuit.Voltage, "vin", "0", 1);
        opamp.Add(Circuit.Resistor, "vin", "inv", 1000);
        opamp.Add(Circuit.Resistor, "inv", "vout", 4700);
        opamp.Add(Circuit.OpAmp, "0", "inv", 1e5, "vout");
        Near(SimulationProbes.Voltage(solver.Run(opamp, "op"), "vout").Values[0], -4.7, 1e-3, "OpAmp inverting gain output (V)");

        // NPN BJT common-emitter bias: Vcc = 12 V, Rb = 220 kOhm, Rc = 1 kOhm, beta = 100.
        var bjt = Project.Create("NPN BJT bias");
        bjt.Add(Circuit.Voltage, "vcc", "0", 12);
        var rb = bjt.Add(Circuit.Resistor, "vcc", "vb", 220000);
        var rc = bjt.Add(Circuit.Resistor, "vcc", "vc", 1000);
        bjt.Add(Circuit.BjtNpn, "vc", "vb", 100, "0");
        var bjtOp = solver.Run(bjt, "op");
        var ib = SimulationProbes.Current(bjtOp, rb).Values[0];
        var ic = SimulationProbes.Current(bjtOp, rc).Values[0];
        var vbe = SimulationProbes.Voltage(bjtOp, "vb").Values[0];
        var vce = SimulationProbes.Voltage(bjtOp, "vc").Values[0];
        if (vbe < 0.55 || vbe > 0.85 || vce < 4.0 || vce > 8.5)
            throw new Exception("BJT operating point out of active region: Vbe=" + vbe + ", Vce=" + vce);
        Near(ic / ib, 100.0, 10.0, "NPN BJT active current gain Ic/Ib");

        // 1:2 Step-up Ideal Transformer at 50 Hz: U1 = 10 Vpk (7.071 Vrms) => U2 = 14.142 Vrms.
        var xf = Project.Create("1:2 Step-up transformer");
        xf.Stop = 0.08;
        xf.Step = 5e-5;
        xf.PreferredAnalysis = "tran";
        xf.Add(Circuit.Sine, "pri", "0", 10);
        xf.Add(Circuit.Transformer, "pri", "0", 2.0, "sec", "0");
        xf.Add(Circuit.Resistor, "sec", "0", 1000);
        var xfTran = solver.Run(xf, "tran");
        var u2Rms = SignalMetrics.AnalyzeLastPeriods(xfTran.Time, SimulationProbes.Voltage(xfTran, "sec")).Rms;
        Near(u2Rms, 20.0 / Math.Sqrt(2), 0.15, "1:2 Transformer secondary voltage RMS (V)");

        // Phase 2: Dual-motor electric car bidirectional electromechanical co-simulation (all 9 acceptance checks).
        VerifyDualMotorCar();
        // Phase 3 Milestone 3.1: Forge3D grid-snapped block assembly, 24 orientations, MJCF compilation & persistence.
        VerifyForge3DBlocks();
        // End-to-end Usage Workflow Guide (2D Circuit + 3D Forge3D state machine).
        VerifyWorkflowGuide();
    }

    private static void VerifyWorkflowGuide()
    {
        var blank = Project.Create("空白测试");
        var sBlank = WorkflowGuide.Evaluate2D(blank, false, 0, 0, false, false);
        if (sBlank.Steps.Count != 5 || sBlank.Steps[0].Status != WorkflowStepStatus.Active ||
            sBlank.Steps[1].Status != WorkflowStepStatus.Pending)
            throw new Exception("WorkflowGuide blank 2D status mismatch.");

        var divider = Samples.Create(Samples.Divider);
        var sUnsolved = WorkflowGuide.Evaluate2D(divider, false, 0, 0, false, false);
        if (sUnsolved.Steps[0].Status != WorkflowStepStatus.Done ||
            sUnsolved.Steps[1].Status != WorkflowStepStatus.Done ||
            sUnsolved.Steps[2].Status != WorkflowStepStatus.Active)
            throw new Exception("WorkflowGuide unsolved divider status mismatch.");

        var sSolved = WorkflowGuide.Evaluate2D(divider, true, 12, 4, false, true);
        if (sSolved.Steps[2].Status != WorkflowStepStatus.Done ||
            sSolved.Steps[3].Status != WorkflowStepStatus.Done ||
            sSolved.Steps[4].Status != WorkflowStepStatus.Done)
            throw new Exception("WorkflowGuide solved+saved divider status mismatch.");

        var car = BlockAssembly.DemoCar();
        var s3dBuild = WorkflowGuide.Evaluate3D(car, false, true, false, 0, true, false);
        if (s3dBuild.Steps.Count != 5 ||
            s3dBuild.Steps[0].Status != WorkflowStepStatus.Done ||
            s3dBuild.Steps[1].Status != WorkflowStepStatus.Done ||
            s3dBuild.Steps[2].Status != WorkflowStepStatus.Active)
            throw new Exception("WorkflowGuide 3D pre-sync status mismatch.");

        var s3dRun = WorkflowGuide.Evaluate3D(car, true, true, false, 120, false, true);
        if (s3dRun.Steps[2].Status != WorkflowStepStatus.Done ||
            s3dRun.Steps[3].Status != WorkflowStepStatus.Done ||
            s3dRun.Steps[4].Status != WorkflowStepStatus.Done)
            throw new Exception("WorkflowGuide 3D completed status mismatch.");

        // AutoWire & multi-machine presets (4WD rover, lift platform, servo arm)
        var rover = BlockAssembly.Demo4wdOffroad();
        if (rover.Instances.Count != 10 || rover.Wires.Count < 11)
            throw new Exception("Demo4wdOffroad counts mismatch: blocks=" + rover.Instances.Count + ", wires=" + rover.Wires.Count);
        var roverMjcf = rover.ToMjcf("rover4wd");
        if (!roverMjcf.Contains("<actuator>"))
            throw new Exception("Demo4wdOffroad MJCF missing actuators.");
        string awMsg;
        if (rover.AutoWire(out awMsg) != 0)
            throw new Exception("Repeated AutoWire must be idempotent (0 added).");

        var lift = BlockAssembly.DemoLiftPlatform();
        var liftElec = BlockCircuitSync.SolveElectrical(lift, new SpiceSolver(SpiceSolver.Find()));
        if (!liftElec.Solved || lift.Wires.Count != 3)
            throw new Exception("DemoLiftPlatform AutoWire/ngspice check failed: " + liftElec.Error);

        var arm = BlockAssembly.DemoServoArm();
        if (arm.Instances.Count != 8 || arm.Wires.Count < 9 || !arm.ToMjcf("servo_arm").Contains("<actuator>"))
            throw new Exception("DemoServoArm assembly/wiring/MJCF check failed.");

        Console.WriteLine("WorkflowGuide + AutoWire + 3D machine templates (4WD/Lift/Arm): OK");
    }

    private static void VerifyForge3DBlocks()
    {
        var car = BlockAssembly.DemoCar();
        if (car.Instances.Count(b => b.Type == "caster_wheel") < 2)
            throw new Exception("M4.1 DemoCar must include front and rear caster_wheel anti-tipping support.");
        var summary = car.Summarize();
        if (summary.BlockCount != 10 || summary.WireCount != 5 || summary.ActuatorCount != 2 || summary.JointCount != 4)
            throw new Exception("Forge3D DemoCar counts mismatch.");
        if (summary.Warnings.Count != 0)
            throw new Exception("Forge3D DemoCar must have zero warnings: " + string.Join("; ", summary.Warnings));
        Near(summary.TotalMassKg, 0.548, 1e-6, "Forge3D DemoCar total mass (kg)");

        // Orientation group closure: 4x Yaw and 4x Pitch return to 0; beam_2020 (5x1x1) rotates to (1x5x1)
        var o = 0;
        for (var i = 0; i < 4; i++) o = BlockOrientation.RotateYaw(o);
        if (o != 0) throw new Exception("4x RotateYaw must return to orientation 0.");
        for (var i = 0; i < 4; i++) o = BlockOrientation.RotatePitch(o);
        if (o != 0) throw new Exception("4x RotatePitch must return to orientation 0.");
        var rotYaw = BlockOrientation.RotateYaw(0);
        var rotSz = BlockOrientation.RotatedSize(rotYaw, 5, 1, 1);
        if (rotSz[0] != 1 || rotSz[1] != 5 || rotSz[2] != 1)
            throw new Exception("Yaw-rotated 5x1x1 beam must occupy 1x5x1.");

        // Reject floating and overlapping placement
        ExpectInvalid(() => car.Place("cube_alu", 10, 10, 10), "Floating block placement");
        ExpectInvalid(() => car.Place("cube_alu", 0, 0, 1), "Overlapping block placement");

        var free = car.Copy();
        free.PlaceOnGrid("cube_alu", 15, 0, 6);
        ExpectInvalid(() => free.PlaceOnGrid("cube_alu", 15, 0, 6), "Free grid still rejects overlaps");
        if (free.Summarize().RigidBodyCount != summary.RigidBodyCount + 1 ||
            !free.ToMjcf("free_grid").Contains("chassis_1"))
            throw new Exception("Free placement must create its own rigid body.");

        var originalCar = Json.ToString(car);
        var cloneAll = new BlockTransform(car, car.Instances.Select(b => b.Id), true);
        ExpectInvalid(() => cloneAll.Commit(), "Overlapping selection copy");
        cloneAll.MoveTo(20, 0, 0);
        cloneAll.Rotate(false);
        var doubled = cloneAll.Commit();
        var copyIds = new System.Collections.Generic.HashSet<string>(cloneAll.Parts.Select(b => b.Id));
        if (doubled.Instances.Count != 20 || doubled.Wires.Count != 10 || doubled.Inputs.Count != 2 ||
            doubled.Wires.Count(wire => copyIds.Contains(wire.FromBlockId) && copyIds.Contains(wire.ToBlockId)) != 5)
            throw new Exception("Copy must preserve internal wires and controls without crossing the selection boundary.");
        var firstWire = car.Wires[0];
        var moved = new BlockTransform(car, new[] { firstWire.FromBlockId }, false);
        moved.MoveTo(-12, 0, 2);
        if (Json.ToString(moved.Commit().Wires) != Json.ToString(car.Wires))
            throw new Exception("Moving a wired block discarded attached wires.");
        var copyOne = new BlockTransform(car, new[] { firstWire.FromBlockId }, true);
        copyOne.MoveTo(-12, 0, 2);
        if (copyOne.Commit().Wires.Count != car.Wires.Count || Json.ToString(car) != originalCar)
            throw new Exception("Duplicate inherited external wires or changed the original.");
        var modularRig = BlockAssembly.DemoModularCar();
        var rotateAll = new BlockTransform(modularRig, modularRig.Instances.Select(b => b.Id), false);
        for (int turn = 0; turn < 8; turn++) rotateAll.Rotate(turn >= 4);
        if (Json.ToString(rotateAll.Commit()) != Json.ToString(modularRig))
            throw new Exception("Four group rotations must restore original geometry and joint axes.");
        Console.WriteLine("Free grid + selection moves, copies, yaw/pitch and wire isolation: OK");

        var routed = car.Copy();
        var drives = routed.CompilePlan("axes").Actuators;
        routed.Inputs.Add(new BlockInput { BlockId = drives[0].BlockId, Source = "axis:throttle", Action = "drive" });
        routed.Inputs.Add(new BlockInput { BlockId = drives[1].BlockId, Source = "axis:steer", Action = "drive_reverse" });
        var routedPlan = routed.CompilePlan("axes");
        var outputAxes = new double[2];
        double testBus, testCurrent, testTorque, testElectric, testMechanical, testRpm;
        new LumpedBusCoupler().StepCoupling(routed, routedPlan, .6, 0, true, new double[64], outputAxes,
            out testBus, out testCurrent, out testTorque, out testElectric, out testMechanical, out testRpm);
        if (outputAxes[0] <= 0 || Math.Abs(outputAxes[1]) > 1e-12)
            throw new Exception("An actuator bound only to steering must stay idle when throttle changes.");
        new LumpedBusCoupler().StepCoupling(routed, routedPlan, 0, .5, true, new double[64], outputAxes,
            out testBus, out testCurrent, out testTorque, out testElectric, out testMechanical, out testRpm);
        if (Math.Abs(outputAxes[0]) > 1e-12 || outputAxes[1] >= 0)
            throw new Exception("Reverse steering routing must only drive its own actuator in reverse.");

        // MJCF output: exact 65mm wheel radius (0.0325 m), contact exclusions, actuators
        var mjcf = car.ToMjcf("demo_car");
        if (!mjcf.Contains("<mujoco model=\"demo_car\">") || !mjcf.Contains("size=\"0.0325 0.01\"") ||
            !mjcf.Contains("<exclude ") || !mjcf.Contains("<actuator>"))
            throw new Exception("Forge3D MJCF compilation missing required elements.");

        // Remove cleans up attached wires and inputs
        var swId = car.Instances.Single(b => b.Type == "switch_toggle").Id;
        if (!car.Remove(swId) || car.Wires.Count != 2 || car.Inputs.Count != 0)
            throw new Exception("Removing switch must cascade-delete attached wires and inputs.");

        // Save/load round-trip inside .efproj
        var proj = Project.Create("Forge3D RoundTrip");
        proj.Blocks = BlockAssembly.DemoCar();
        var tmp = Path.Combine(Path.GetTempPath(), "ef_forge3d_" + Guid.NewGuid().ToString("N") + ".efproj");
        try
        {
            ProjectStore.Save(tmp, proj);
            var reloaded = ProjectStore.Load(tmp);
            if (reloaded.Blocks == null || reloaded.Blocks.Instances.Count != 10 || reloaded.Blocks.Wires.Count != 5)
                throw new Exception("Project save/reload lost Forge3D blocks or wires.");
            Near(reloaded.Blocks.TotalMassKg(), 0.548, 1e-6, "Reloaded Forge3D mass (kg)");
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
        // Drive requirement engineering estimate & real ngspice 3D->2D circuit sync
        var est = BlockAgent.EstimateDrive(2.0, 15.0, 0.0325, 48.0, 0.85, 0.02);
        var expectedForce = 2.0 * 9.81 * (Math.Sin(15.0 * Math.PI / 180.0) + 0.02 * Math.Cos(15.0 * Math.PI / 180.0));
        Near(est.RequiredForceNewtons, expectedForce, 1e-6, "Forge3D 15-deg climb force (N)");

        var syncCar = BlockAssembly.DemoCar();
        var elec = BlockCircuitSync.SolveElectrical(syncCar, new SpiceSolver(SpiceSolver.Find()));
        if (!elec.Solved || elec.PartCount != 5 || elec.SuppliedWatts <= 0.1 || elec.WireCurrentsAmps.Count != 5)
            throw new Exception("Forge3D 3D->2D ngspice sync failed: " + elec.Error);
        var bomMd = BlockCircuitSync.BuildBomMarkdown(syncCar, "DemoCar");
        if (!bomMd.Contains("wheel_65") || !bomMd.Contains("caster_wheel") || !bomMd.Contains("0.548"))
            throw new Exception("Forge3D BOM markdown missing expected rows.");

        var mjStatus = MuJoCoRuntime.Probe();
        if (mjStatus == null || string.IsNullOrWhiteSpace(mjStatus.Message))
            throw new Exception("MuJoCoRuntime.Probe must return structured status.");
        if (mjStatus.Available)
        {
            var stepRes = MuJoCoRuntime.StepMjcf(syncCar.ToMjcf("verify_car"), 0.5);
            if (!stepRes.ModelLoaded || stepRes.StepsExecuted != 250)
                throw new Exception("Real MuJoCo StepMjcf failed: " + stepRes.Error);
            Console.WriteLine("Real MuJoCo " + stepRes.VersionString + " stepped 250 steps (0.5 s) in " + stepRes.ElapsedMilliseconds + " ms");

            // Milestone 3.2: real-time MuJoCoSession live control (power-off vs forward drive vs differential steer)
            using (var session = MuJoCoRuntime.CreateSession(syncCar.CompilePlan("live_car")))
            {
                session.SetControls(1.0, 0.0, false);
                var offFrame = session.Step(100, true);
                if (Math.Abs(offFrame.Poses[0].X) > 0.03)
                    throw new Exception("Power-off MuJoCo car must stay stationary, got X=" + offFrame.Poses[0].X);

                session.Reset();
                session.SetControls(1.0, 0.0, true);
                SimFrame fwdFrame = null;
                for (var k = 0; k < 63; k++) fwdFrame = session.Step(8, true); // ~1.0 s at 60fps stride
                if (fwdFrame.Poses[0].X <= 0.08 || session.RecordedFrames.Count != 63)
                    throw new Exception("Forward-driven MuJoCo car must travel along +X, got X=" + fwdFrame.Poses[0].X);

                session.Reset();
                session.SetControls(0.6, 1.0, true);
                var turnFrame = session.Step(400, true);
                if (Math.Abs(turnFrame.Poses[0].Qz) < 0.05)
                    throw new Exception("Differential-steered MuJoCo car must yaw, got Qz=" + turnFrame.Poses[0].Qz);

                Console.WriteLine("Real MuJoCo live session: powerOff X=" + offFrame.Poses[0].X.ToString("0.000", CultureInfo.InvariantCulture) +
                    " m, forward 0.8s X=" + fwdFrame.Poses[0].X.ToString("0.000", CultureInfo.InvariantCulture) +
                    " m, diff-steer Qz=" + turnFrame.Poses[0].Qz.ToString("0.000", CultureInfo.InvariantCulture));

                // Milestone 3.3: Real-time coupled battery sag + back-EMF + ngspice cross-check
                session.Reset();
                var c0 = session.StepCoupled(syncCar, 1.0, 0.0, true, 1, false);
                SimFrame cLate = null;
                for (var k = 0; k < 40; k++) cLate = session.StepCoupled(syncCar, 1.0, 0.0, true, 8, false);
                if (c0.BusVolts >= 11.1 || c0.BusVolts < 8.0 || c0.TotalCurrentAmps <= 1.0 || cLate.TotalCurrentAmps >= c0.TotalCurrentAmps)
                    throw new Exception("Coupled MuJoCo+electrical must show battery sag and back-EMF current drop: I0=" +
                        c0.TotalCurrentAmps + ", ILate=" + cLate.TotalCurrentAmps + ", Vbus=" + c0.BusVolts);
                var cross = MuJoCoSession.VerifyWithNgspice(syncCar, new SpiceSolver(SpiceSolver.Find()));
                if (!cross.NgspiceSolved || cross.NgspiceBatteryCurrentAmps <= 0.5)
                    throw new Exception("ngspice cross-check failed: " + cross.Error);
                Console.WriteLine("Real-time coupled MuJoCo+electrical: Vbus=" + c0.BusVolts.ToString("0.00", CultureInfo.InvariantCulture) +
                    " V, I_start=" + c0.TotalCurrentAmps.ToString("0.00", CultureInfo.InvariantCulture) +
                    " A -> I_run=" + cLate.TotalCurrentAmps.ToString("0.00", CultureInfo.InvariantCulture) +
                    " A (ngspice DC=" + cross.NgspiceBatteryCurrentAmps.ToString("0.00", CultureInfo.InvariantCulture) + " A)");

                // Milestone 3.5: Requirement-driven auto-optimization (overloaded 2S car on 10-deg slope -> upgraded & passed)
                var weakCar = BlockAssembly.DemoCar();
                weakCar.Instances.First(b => b.Type == "battery_3s").Type = "battery_2s";
                weakCar.Place("ballast_500g", 4, 0, 2);
                var req = new MachineRequirement { TargetSlopeDegrees = 10.0, MinDistanceMeters = 0.06, MaxMassKg = 0.85, DurationSeconds = 0.8, MinBusVolts = 7.5 };
                var opt = BlockAgent.OptimizeForRequirement(weakCar, req, new SpiceSolver(SpiceSolver.Find()));
                if (opt.Baseline.Passed || !opt.Passed || opt.Candidates.Count < 2)
                    throw new Exception("Auto-optimization must turn a failing overloaded 2S car into a passing candidate: " + opt.Summary);
                Console.WriteLine("Requirement-driven optimization: " + opt.Summary);
            }
        }
        VerifyForge3DPhase4M1(mjStatus);
        VerifyPhaseAPowerCredibility(mjStatus, new SpiceSolver(SpiceSolver.Find()));
        Console.WriteLine("Forge3D BlockAssembly + 3D->2D ngspice sync (" + elec.SuppliedWatts.ToString("0.00", CultureInfo.InvariantCulture) +
            " W, MuJoCo=" + (mjStatus.Available ? mjStatus.VersionString : "not-installed") + "): OK");
    }

    private static bool WireConnectsTerminals(BlockWire wire, string blockA, string termA, string blockB, string termB)
    {
        return (string.Equals(wire.FromBlockId, blockA, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(wire.FromTerminal, termA, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(wire.ToBlockId, blockB, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(wire.ToTerminal, termB, StringComparison.OrdinalIgnoreCase)) ||
               (string.Equals(wire.FromBlockId, blockB, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(wire.FromTerminal, termB, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(wire.ToBlockId, blockA, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(wire.ToTerminal, termA, StringComparison.OrdinalIgnoreCase));
    }

    private static void VerifyPhaseAPowerCredibility(MuJoCoStatus mjStatus, ISolver solver)
    {
        if (mjStatus == null || !mjStatus.Available)
        {
            Console.WriteLine("Phase A power credibility: BLOCKED (mujoco.dll not installed)");
            return;
        }

        var inv = CultureInfo.InvariantCulture;
        Func<string, BlockAssembly, bool, BlockSimulationReport> runAndLog = (label, asm, powerOn) =>
        {
            if (asm.Environment == null)
                asm.Environment = BlockEnvironment.FromPreset(BlockEnvironment.PresetFlat);
            var rep = MuJoCoSession.RunCoupledScenario(asm, 2.0, 0.75, 0.0, powerOn);
            Console.WriteLine("PhaseA [" + label + "] init=(" +
                rep.InitialX.ToString("0.000000", inv) + "," + rep.InitialY.ToString("0.000000", inv) + "," + rep.InitialZ.ToString("0.000000", inv) +
                ") final=(" +
                rep.FinalX.ToString("0.000000", inv) + "," + rep.FinalY.ToString("0.000000", inv) + "," + rep.FinalZ.ToString("0.000000", inv) +
                ") peakI=" + rep.PeakCurrentAmps.ToString("0.000000", inv) + "A peakTau=" +
                rep.PeakTorqueNm.ToString("0.000000", inv) + "Nm diverged=" + rep.HasNaNOrDivergence);
            return rep;
        };

        // 1. Complete 5-wire DemoCar (normal control) + topology caching check across 1000 physics steps
        var fullCar = BlockAssembly.DemoCar();
        var fullRep = runAndLog("full_5wires", fullCar, true);
        if (!fullRep.Available || fullRep.HasNaNOrDivergence || fullRep.FinalX <= 0.50 ||
            !Circuit.Finite(fullRep.PeakCurrentAmps) || fullRep.PeakCurrentAmps <= 0.1 ||
            fullRep.Branches == null || fullRep.Branches.Count != 2 ||
            fullRep.Branches.Any(b => b.Status != "closed" || b.PeakSupplyCurrentAmps <= 0.5 || b.PeakAbsActiveTorqueNm <= 0.02))
            throw new Exception("Phase A full 5-wire baseline failed: X=" + fullRep.FinalX + ", peakI=" + fullRep.PeakCurrentAmps);

        var cachePlan = fullCar.CompilePlan("cache_check");
        using (var cacheSession = MuJoCoRuntime.CreateSession(cachePlan))
        {
            for (var step = 0; step < 125; step++)
                cacheSession.StepCoupled(fullCar, 0.75, 0.0, true, 8, false);
        }
        if (cachePlan.TopologyRebuildCount != 1)
            throw new Exception("Topology must be cached and NOT rebuilt per 2ms step: rebuildCount=" + cachePlan.TopologyRebuildCount);

        // 2. Zero-wire DemoCar (passive settling control)
        var noWireCar = BlockAssembly.DemoCar();
        noWireCar.Wires.Clear();
        var noWireRep = runAndLog("no_wires", noWireCar, true);
        if (!noWireRep.Available || noWireRep.HasNaNOrDivergence ||
            Math.Abs(noWireRep.PeakCurrentAmps) > 1e-6 || Math.Abs(noWireRep.PeakTorqueNm) > 1e-6 ||
            noWireRep.Branches.Any(b => b.PeakSupplyCurrentAmps > 1e-6 || b.PeakAbsActiveTorqueNm > 1e-6))
            throw new Exception("Phase A no-wire control must have <=1uA and <=1uNm: peakI=" + noWireRep.PeakCurrentAmps + ", peakTau=" + noWireRep.PeakTorqueNm);

        // 3. Switch-off DemoCar (powerOn=false)
        var swOffCar = BlockAssembly.DemoCar();
        var swOffRep = runAndLog("switch_off", swOffCar, false);
        if (!swOffRep.Available || swOffRep.HasNaNOrDivergence ||
            Math.Abs(swOffRep.PeakCurrentAmps) > 1e-6 || Math.Abs(swOffRep.PeakTorqueNm) > 1e-6 ||
            Math.Abs(swOffRep.FinalX - noWireRep.FinalX) > 0.005)
            throw new Exception("Phase A switch-off failed: X=" + swOffRep.FinalX + " vs noWire=" + noWireRep.FinalX +
                ", peakI=" + swOffRep.PeakCurrentAmps + ", peakTau=" + swOffRep.PeakTorqueNm);

        // 4. Single-wire DemoCar: keep ONLY battery(+) <-> switch(IN) selected by terminal identity
        var singleWireCar = BlockAssembly.DemoCar();
        var bat = singleWireCar.Instances.Single(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
        var sw = singleWireCar.Instances.Single(b => string.Equals(b.Type, "switch_toggle", StringComparison.OrdinalIgnoreCase));
        singleWireCar.Wires = singleWireCar.Wires
            .Where(w => WireConnectsTerminals(w, bat.Id, "+", sw.Id, "IN"))
            .ToList();
        if (singleWireCar.Wires.Count != 1)
            throw new Exception("Expected exactly 1 battery(+)->switch(IN) wire selected by terminal identity, found " + singleWireCar.Wires.Count);
        var singleWireRep = runAndLog("single_wire_bat_pos_to_sw_in", singleWireCar, true);
        if (!singleWireRep.Available || singleWireRep.HasNaNOrDivergence ||
            Math.Abs(singleWireRep.PeakCurrentAmps) > 1e-6 || Math.Abs(singleWireRep.PeakTorqueNm) > 1e-6 ||
            singleWireRep.Branches.Any(b => b.PeakSupplyCurrentAmps > 1e-6 || b.PeakAbsActiveTorqueNm > 1e-6) ||
            Math.Abs(singleWireRep.FinalX - noWireRep.FinalX) > 0.005)
            throw new Exception("Phase A single-wire open circuit MUST NOT drive motors: X=" + singleWireRep.FinalX +
                " vs noWire=" + noWireRep.FinalX + ", peakI=" + singleWireRep.PeakCurrentAmps +
                ", peakTau=" + singleWireRep.PeakTorqueNm);

        // 5. Only left motor disconnected (remove ONLY sw[OUT] <-> wL[M+] by terminal identity)
        var leftCutCar = BlockAssembly.DemoCar();
        var lcSw = leftCutCar.Instances.Single(b => string.Equals(b.Type, "switch_toggle", StringComparison.OrdinalIgnoreCase));
        var lcWheels = leftCutCar.Instances.Where(b => b.Type == "wheel_65").OrderBy(b => b.Y).ToList();
        var lcLeftWheel = lcWheels[0];
        var lcRightWheel = lcWheels[1];
        var removedLeft = leftCutCar.Wires.RemoveAll(w => WireConnectsTerminals(w, lcSw.Id, "OUT", lcLeftWheel.Id, "M+"));
        if (removedLeft != 1)
            throw new Exception("Expected to remove exactly 1 sw[OUT]<->wL[M+] wire, removed " + removedLeft);
        var leftCutRep = runAndLog("left_motor_disconnected", leftCutCar, true);
        var lcLeftBr = leftCutRep.Branches.Single(b => string.Equals(b.ElectricalBlockId, lcLeftWheel.Id, StringComparison.OrdinalIgnoreCase));
        var lcRightBr = leftCutRep.Branches.Single(b => string.Equals(b.ElectricalBlockId, lcRightWheel.Id, StringComparison.OrdinalIgnoreCase));
        if (lcLeftBr.Status != "open" || lcLeftBr.PeakSupplyCurrentAmps > 1e-6 || lcLeftBr.PeakAbsActiveTorqueNm > 1e-6)
            throw new Exception("Disconnected left motor branch must be open with <=1uA and <=1uNm: status=" + lcLeftBr.Status +
                ", I=" + lcLeftBr.PeakSupplyCurrentAmps + ", tau=" + lcLeftBr.PeakAbsActiveTorqueNm);
        if (lcRightBr.Status != "closed" || lcRightBr.PeakSupplyCurrentAmps <= 0.5 || lcRightBr.PeakAbsActiveTorqueNm <= 0.02)
            throw new Exception("Connected right motor branch must retain drive: status=" + lcRightBr.Status +
                ", I=" + lcRightBr.PeakSupplyCurrentAmps + ", tau=" + lcRightBr.PeakAbsActiveTorqueNm);

        // 6. Swap single motor polarity (reverse ONLY left motor M+/M- wires)
        var polCar = BlockAssembly.DemoCar();
        var pBat = polCar.Instances.Single(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
        var pSw = polCar.Instances.Single(b => string.Equals(b.Type, "switch_toggle", StringComparison.OrdinalIgnoreCase));
        var pWheels = polCar.Instances.Where(b => b.Type == "wheel_65").OrderBy(b => b.Y).ToList();
        var pLeft = pWheels[0];
        var pRight = pWheels[1];
        polCar.Wires.RemoveAll(w => w.FromBlockId == pLeft.Id || w.ToBlockId == pLeft.Id);
        polCar.Wire(pSw.Id, "OUT", pLeft.Id, "M-");
        polCar.Wire(pLeft.Id, "M+", pBat.Id, "-");
        var polRep = runAndLog("left_polarity_swapped", polCar, true);
        var pLeftBr = polRep.Branches.Single(b => string.Equals(b.ElectricalBlockId, pLeft.Id, StringComparison.OrdinalIgnoreCase));
        var pRightBr = polRep.Branches.Single(b => string.Equals(b.ElectricalBlockId, pRight.Id, StringComparison.OrdinalIgnoreCase));
        if (pLeftBr.Polarity != -1 || pLeftBr.InitialActiveTorqueNm >= -0.02 ||
            pRightBr.Polarity != 1 || pRightBr.InitialActiveTorqueNm <= 0.02)
            throw new Exception("Swapping left motor polarity must invert its active torque only: leftPol=" + pLeftBr.Polarity +
                " tau=" + pLeftBr.InitialActiveTorqueNm + ", rightPol=" + pRightBr.Polarity + " tau=" + pRightBr.InitialActiveTorqueNm);

        // 7. Two independent cars + list-order invariance
        var twoCarsBase = BlockAssembly.DemoCar();
        var carAIds = new System.Collections.Generic.HashSet<string>(twoCarsBase.Instances.Select(b => b.Id), StringComparer.OrdinalIgnoreCase);
        var cloneB = new BlockTransform(twoCarsBase, carAIds, true);
        cloneB.MoveTo(0, 15, 0);
        var twoCars = cloneB.Commit();
        var carBIds = new System.Collections.Generic.HashSet<string>(cloneB.Parts.Select(b => b.Id), StringComparer.OrdinalIgnoreCase);
        var batA = twoCars.Instances.Single(b => carAIds.Contains(b.Id) && b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
        var beamAId = twoCars.Instances.First(b => carAIds.Contains(b.Id) && b.Type == "beam_2020").Id;
        var beamBId = twoCars.Instances.First(b => carBIds.Contains(b.Id) && b.Type == "beam_2020").Id;
        var twoRepBefore = runAndLog("two_cars_both_powered", twoCars, true);
        var posABefore = twoRepBefore.BodyFinalPositions.Single(bp => bp.BlockIds.Contains(beamAId));
        var posBBefore = twoRepBefore.BodyFinalPositions.Single(bp => bp.BlockIds.Contains(beamBId));
        if ((posABefore.FinalX - posABefore.InitialX) <= 0.50 || (posBBefore.FinalX - posBBefore.InitialX) <= 0.50)
            throw new Exception("Both independent cars must drive forward: dXA=" + (posABefore.FinalX - posABefore.InitialX) +
                ", dXB=" + (posBBefore.FinalX - posBBefore.InitialX));

        var twoCarsCutA = twoCars.Copy();
        twoCarsCutA.Wires.RemoveAll(w => w.FromBlockId == batA.Id || w.ToBlockId == batA.Id);
        var twoRepCutA = runAndLog("two_cars_carA_disconnected", twoCarsCutA, true);
        var posACut = twoRepCutA.BodyFinalPositions.Single(bp => bp.BlockIds.Contains(beamAId));
        var posBCut = twoRepCutA.BodyFinalPositions.Single(bp => bp.BlockIds.Contains(beamBId));
        var branchesA = twoRepCutA.Branches.Where(b => carAIds.Contains(b.ElectricalBlockId)).ToList();
        var branchesB = twoRepCutA.Branches.Where(b => carBIds.Contains(b.ElectricalBlockId)).ToList();
        if (branchesA.Any(b => b.PeakSupplyCurrentAmps > 1e-6 || b.PeakAbsActiveTorqueNm > 1e-6) ||
            Math.Abs(posACut.FinalX - posACut.InitialX) > 0.01)
            throw new Exception("Disconnecting Car A battery must stop Car A completely.");
        if (branchesB.Any(b => b.Status != "closed" || b.PeakSupplyCurrentAmps <= 0.5) ||
            Math.Abs((posBCut.FinalX - posBCut.InitialX) - (posBBefore.FinalX - posBBefore.InitialX)) > 1e-3)
            throw new Exception("Disconnecting Car A must not affect Car B: dXB_cut=" + (posBCut.FinalX - posBCut.InitialX) +
                " vs dXB_before=" + (posBBefore.FinalX - posBBefore.InitialX));

        // Reverse Instances and Wires order (putting disconnected Car A battery first!)
        var reversedTwoCars = twoCarsCutA.Copy();
        reversedTwoCars.Instances.Reverse();
        reversedTwoCars.Wires.Reverse();
        var twoRepRev = runAndLog("two_cars_reversed_order", reversedTwoCars, true);
        var posBRev = twoRepRev.BodyFinalPositions.Single(bp => bp.BlockIds.Contains(beamBId));
        if (Math.Abs((posBRev.FinalX - posBRev.InitialX) - (posBCut.FinalX - posBCut.InitialX)) > 1e-9)
            throw new Exception("Swapping battery/part list order must yield identical results for Car B: " +
                (posBRev.FinalX - posBRev.InitialX) + " vs " + (posBCut.FinalX - posBCut.InitialX));

        // 8. Ideal short circuit & unsupported parallel supplies must halt solve and reject without borrowing battery 1
        var shortCar = BlockAssembly.DemoCar();
        var sBat = shortCar.Instances.Single(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
        shortCar.Wire(sBat.Id, "+", sBat.Id, "-");
        var shortRep = runAndLog("ideal_short_circuit", shortCar, true);
        if (!shortRep.HasPowerConflict || !shortRep.PowerIssues.Any(i => i.Code == "short_circuit") ||
            shortRep.PeakCurrentAmps > 1e-6 || shortRep.PeakTorqueNm > 1e-6 ||
            Math.Abs(shortRep.FinalX - noWireRep.FinalX) > 0.005)
            throw new Exception("Ideal short circuit must halt drive and report short_circuit conflict: conflict=" +
                shortRep.HasPowerConflict + ", I=" + shortRep.PeakCurrentAmps + ", X=" + shortRep.FinalX);
        var shortNg = MuJoCoSession.VerifyWithNgspice(shortCar, solver);
        if (shortNg.NgspiceSolved || !shortNg.HasPowerConflict)
            throw new Exception("VerifyWithNgspice must reject short circuit.");

        var parallelCar = BlockAssembly.DemoCar();
        var pBat1 = parallelCar.Instances.Single(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
        var pBat2 = parallelCar.PlaceOnGrid("battery_2s", 1, 2, 3);
        parallelCar.Wire(pBat2.Id, "+", pBat1.Id, "+");
        parallelCar.Wire(pBat2.Id, "-", pBat1.Id, "-");
        var parRep = runAndLog("unsupported_parallel_supplies", parallelCar, true);
        if (!parRep.HasPowerConflict || !parRep.PowerIssues.Any(i => i.Code == "unsupported_parallel_supply") ||
            parRep.PeakCurrentAmps > 1e-6 || parRep.PeakTorqueNm > 1e-6 ||
            Math.Abs(parRep.FinalX - noWireRep.FinalX) > 0.005)
            throw new Exception("Unsupported parallel supply must stop drive without borrowing battery 1: conflict=" +
                parRep.HasPowerConflict + ", I=" + parRep.PeakCurrentAmps + ", X=" + parRep.FinalX);
        var parNg = MuJoCoSession.VerifyWithNgspice(parallelCar, solver);
        if (parNg.NgspiceSolved || !parNg.HasPowerConflict)
            throw new Exception("VerifyWithNgspice must reject unsupported parallel supplies.");

        // 9. Free-coasting vs closed braking path + downhill gravity preservation
        var coastAsm = BlockAssembly.DemoCar();
        var brakeAsm = BlockAssembly.DemoCar();
        double coastCutX, coastEndX, coastEndV, brakeEndX, brakeEndV;
        double maxCoastBrakeTau = 0, maxClosedBrakeTau = 0;
        using (var sCoast = MuJoCoRuntime.CreateSession(coastAsm.CompilePlan("coast")))
        using (var sBrake = MuJoCoRuntime.CreateSession(brakeAsm.CompilePlan("brake")))
        {
            SimFrame fCut = null;
            for (var k = 0; k < 38; k++)
            {
                fCut = sCoast.StepCoupled(coastAsm, 1.0, 0.0, true, 8, false);
                sBrake.StepCoupled(brakeAsm, 1.0, 0.0, true, 8, false);
            }
            coastCutX = fCut.Poses[0].X;

            // Open circuit: cut all wires -> free coasting (velocity NOT zeroed!)
            coastAsm.Wires.Clear();
            // Closed braking loop: short M+ to M- on each motor directly
            brakeAsm.Wires.Clear();
            foreach (var w in brakeAsm.Instances.Where(b => b.Type == "wheel_65"))
                brakeAsm.Wire(w.Id, "M+", w.Id, "M-");

            SimFrame fEndA = null, fEndB = null;
            for (var k = 0; k < 50; k++)
            {
                fEndA = sCoast.StepCoupled(coastAsm, 1.0, 0.0, true, 8, false);
                fEndB = sBrake.StepCoupled(brakeAsm, 1.0, 0.0, true, 8, false);
                if (fEndA.Branches != null)
                    foreach (var br in fEndA.Branches)
                        if (Math.Abs(br.BrakingTorqueNm) > maxCoastBrakeTau) maxCoastBrakeTau = Math.Abs(br.BrakingTorqueNm);
                if (fEndB.Branches != null)
                    foreach (var br in fEndB.Branches)
                        if (Math.Abs(br.BrakingTorqueNm) > maxClosedBrakeTau) maxClosedBrakeTau = Math.Abs(br.BrakingTorqueNm);
            }
            coastEndX = fEndA.Poses[0].X;
            coastEndV = fEndA.SpeedMps;
            brakeEndX = fEndB.Poses[0].X;
            brakeEndV = fEndB.SpeedMps;
            if (fEndB.Branches == null || fEndB.Branches.Any(b => b.Status != "closed_brake" || b.SupplyCurrentAmps > 1e-6))
                throw new Exception("Shorted motor braking path must report closed_brake with zero supply current.");
        }
        if (coastEndX <= coastCutX + 0.05 || maxCoastBrakeTau > 1e-9 ||
            maxClosedBrakeTau <= 0.005 || brakeEndX >= coastEndX - 0.02 || brakeEndV >= coastEndV)
            throw new Exception("Open coasting vs closed braking distinction failed: cutX=" + coastCutX +
                ", coastEndX=" + coastEndX + " (v=" + coastEndV + ", brakeTau=" + maxCoastBrakeTau +
                "), brakeEndX=" + brakeEndX + " (v=" + brakeEndV + ", brakeTau=" + maxClosedBrakeTau + ")");

        var downhillCar = BlockAssembly.DemoCar();
        downhillCar.Wires.Clear();
        downhillCar.Environment = new BlockEnvironment { Preset = "custom", SlopeDegrees = -12.0, GroundFriction = 0.8, GravityMps2 = 9.81 };
        var downhillRep = runAndLog("unpowered_downhill_gravity", downhillCar, true);
        if (downhillRep.FinalX <= 0.05 || downhillRep.PeakCurrentAmps > 1e-6 || downhillRep.PeakTorqueNm > 1e-6)
            throw new Exception("Unpowered vehicle on -12 deg slope must roll forward under gravity: X=" + downhillRep.FinalX);

        // 10. Save/reopen .efproj + fixed-step deterministic replay logging solver version & delta
        var savePath = Path.Combine(Path.GetTempPath(), "ef_phase_a_" + Guid.NewGuid().ToString("N") + ".efproj");
        try
        {
            var saveProj = Project.Create("Phase A Save Reopen");
            saveProj.Blocks = polCar;
            ProjectStore.Save(savePath, saveProj);
            var reopened = ProjectStore.Load(savePath);
            if (reopened.Blocks.Wires.Count != polCar.Wires.Count)
                throw new Exception("Reopened .efproj lost wires.");
            System.Collections.Generic.List<SimFrame> recFrames;
            using (var recSess = MuJoCoRuntime.CreateSession(reopened.Blocks.CompilePlan("phase_a_replay")))
            {
                for (var i = 0; i < 25; i++) recSess.StepCoupled(reopened.Blocks, 0.75, 0.0, true, 8, true);
                for (var i = 0; i < 15; i++) recSess.StepCoupled(reopened.Blocks, 0.75, 0.0, false, 8, true);
                recFrames = recSess.RecordedFrames.ToList();
            }
            var repDelta = MuJoCoSession.VerifyDeterministicReplayMaxDelta(reopened.Blocks, recFrames, 8);
            if (repDelta > 1e-12)
                throw new Exception("Phase A save/reopen deterministic replay delta too high: " + repDelta);
            Console.WriteLine("PhaseA [save_reopen_replay] solver=MuJoCo-" + mjStatus.VersionString +
                " coupler=" + MechanicalPluginRegistry.DefaultCoupler.Name +
                " maxDelta=" + repDelta.ToString("E2", inv));
        }
        finally { if (File.Exists(savePath)) File.Delete(savePath); }

        // 11. Fixed-parameter real ngspice_con DC stall cross-check (complete, left-cut, polarity-swapped, 4WD)
        var ngFull = MuJoCoSession.VerifyWithNgspice(BlockAssembly.DemoCar(), solver);
        if (!ngFull.NgspiceSolved || ngFull.BranchComparisons.Count != 2 || ngFull.MaxBranchRelativeDiff >= 0.005 ||
            ngFull.BranchComparisons.Any(c => Math.Abs(c.NgspiceCurrentAmps - 1.91379) > 0.02))
            throw new Exception("ngspice stall cross-check failed for full DemoCar: diff=" + ngFull.MaxBranchRelativeDiff + ", err=" + ngFull.Error);

        var ngLeftCut = MuJoCoSession.VerifyWithNgspice(leftCutCar, solver);
        var ngLcLeft = ngLeftCut.BranchComparisons.Single(c => string.Equals(c.ElectricalBlockId, lcLeftWheel.Id, StringComparison.OrdinalIgnoreCase));
        var ngLcRight = ngLeftCut.BranchComparisons.Single(c => string.Equals(c.ElectricalBlockId, lcRightWheel.Id, StringComparison.OrdinalIgnoreCase));
        if (!ngLeftCut.NgspiceSolved || ngLeftCut.MaxBranchRelativeDiff >= 0.005 ||
            Math.Abs(ngLcLeft.NgspiceCurrentAmps) > 1e-6 || Math.Abs(ngLcLeft.RealtimeCurrentAmps) > 1e-6 ||
            Math.Abs(ngLcRight.NgspiceCurrentAmps - 2.01818) > 0.02)
            throw new Exception("ngspice stall cross-check failed for left-cut DemoCar: left=" + ngLcLeft.NgspiceCurrentAmps + ", right=" + ngLcRight.NgspiceCurrentAmps);

        var ngPol = MuJoCoSession.VerifyWithNgspice(polCar, solver);
        var ngPolLeft = ngPol.BranchComparisons.Single(c => string.Equals(c.ElectricalBlockId, pLeft.Id, StringComparison.OrdinalIgnoreCase));
        var ngPolRight = ngPol.BranchComparisons.Single(c => string.Equals(c.ElectricalBlockId, pRight.Id, StringComparison.OrdinalIgnoreCase));
        if (!ngPol.NgspiceSolved || ngPol.MaxBranchRelativeDiff >= 0.005 ||
            ngPolLeft.NgspiceCurrentAmps >= -1.8 || ngPolLeft.RealtimeCurrentAmps >= -1.8 ||
            ngPolRight.NgspiceCurrentAmps <= 1.8 || ngPolRight.RealtimeCurrentAmps <= 1.8)
            throw new Exception("ngspice stall cross-check failed for polarity-swapped DemoCar: left=" + ngPolLeft.NgspiceCurrentAmps + ", right=" + ngPolRight.NgspiceCurrentAmps);

        var ng4wd = MuJoCoSession.VerifyWithNgspice(BlockAssembly.Demo4wdOffroad(), solver);
        if (!ng4wd.NgspiceSolved || ng4wd.BranchComparisons.Count != 4 || ng4wd.MaxBranchRelativeDiff >= 0.005)
            throw new Exception("ngspice stall cross-check failed for Demo4wdOffroad: diff=" + ng4wd.MaxBranchRelativeDiff + ", err=" + ng4wd.Error);

        Console.WriteLine("PhaseA [ngspice_stall_parity] fullMaxRelDiff=" + ngFull.MaxBranchRelativeDiff.ToString("E2", inv) +
            " leftCutRelDiff=" + ngLeftCut.MaxBranchRelativeDiff.ToString("E2", inv) +
            " polSwapRelDiff=" + ngPol.MaxBranchRelativeDiff.ToString("E2", inv) +
            " 4wdRelDiff=" + ng4wd.MaxBranchRelativeDiff.ToString("E2", inv) + ": OK");
    }

    private static void VerifyForge3DPhase4M1(MuJoCoStatus mjStatus)
    {
        // 1. BlockVisualSpec composite renderer-agnostic visual descriptors for all catalog blocks (>= 24)
        var allVis = BlockVisualCatalog.DescribeAll();
        if (allVis.Count < 24 || allVis.Any(v => v.Primitives == null || v.Primitives.Count < 2))
            throw new Exception("BlockVisualCatalog must emit multi-primitive specs for all catalog blocks.");

        var w65Vis = BlockVisualCatalog.Describe("wheel_65");
        var w90Vis = BlockVisualCatalog.Describe("wheel_90");
        if (!w65Vis.HasAsymmetricSpinMarker || !w90Vis.HasAsymmetricSpinMarker ||
            !w65Vis.Primitives.Any(p => p.Role == "spoke_marker") ||
            !w65Vis.Primitives.Any(p => p.Role == "motor_housing" && p.MaterialHint == "plastic_yellow") ||
            !w90Vis.Primitives.Any(p => p.Role == "motor_housing" && p.MaterialHint == "brushed_metal"))
            throw new Exception("Wheel visual specs must include tire, hub, asymmetric spin marker, and TT/775 motor housing.");

        var batVis = BlockVisualCatalog.Describe("battery_3s");
        if (!batVis.Primitives.Any(p => p.Role == "terminal_pos") || !batVis.Primitives.Any(p => p.Role == "terminal_neg"))
            throw new Exception("Battery visual spec must expose red + and black - terminal posts.");

        var beamVis = BlockVisualCatalog.Describe("beam_2020");
        if (beamVis.Primitives.Count(p => p.Role == "slot_groove") != 4)
            throw new Exception("2020 aluminum extrusion visual spec must include 4 T-slot grooves.");

        var swOff = BlockVisualCatalog.Describe("switch_toggle", 0.0);
        var swOn = BlockVisualCatalog.Describe("switch_toggle", 1.0);
        var leverOff = swOff.Primitives.Single(p => p.Role == "switch_lever").PitchDegrees;
        var leverOn = swOn.Primitives.Single(p => p.Role == "switch_lever").PitchDegrees;
        if (leverOff >= 0 || leverOn <= 0)
            throw new Exception("Toggle switch lever must deflect between negative OFF and positive ON angles.");

        var servoHalf = BlockVisualCatalog.Describe("hinge_servo", 0.5);
        Near(servoHalf.Primitives.Single(p => p.Role == "servo_horn").PitchDegrees, 45.0, 1e-6, "Servo horn 50% deflection (deg)");
        var actZero = BlockVisualCatalog.Describe("linear_actuator", 0.0).Primitives.Single(p => p.Role == "actuator_rod");
        var actFull = BlockVisualCatalog.Describe("linear_actuator", 1.0).Primitives.Single(p => p.Role == "actuator_rod");
        Near(actFull.SizeMeters[1] - actZero.SizeMeters[1], 0.06, 1e-6, "Linear actuator full stroke extension (m)");

        // 2. Build assistance: snap-face quad highlight & CoM support-polygon stability check
        var demo = BlockAssembly.DemoCar();
        var firstBeam = demo.Instances.First(b => b.Type == "beam_2020");
        var snapTop = demo.DescribeSnapFace(firstBeam, 0.05, 0.01, 0.04);
        if (snapTop.FaceIndex != 4 || snapTop.Normal[2] != 1 || snapTop.CornersMeters.Length != 4)
            throw new Exception("DescribeSnapFace must identify +Z top face and return 4 quad corners.");

        var stable = demo.ComputeStability();
        if (!stable.IsComInsideSupport || stable.SupportPolygonXY.Count < 4 || stable.StabilityMarginMeters <= 0.01 ||
            !string.IsNullOrEmpty(stable.TipOverRiskWarning))
            throw new Exception("Upgraded DemoCar must have CoM well inside a 4+ vertex support polygon, got margin=" +
                stable.StabilityMarginMeters + " warning=" + stable.TipOverRiskWarning);

        var unstableTwoWheel = demo.Copy();
        foreach (var cid in unstableTwoWheel.Instances.Where(b => b.Type == "caster_wheel").Select(b => b.Id).ToList())
            unstableTwoWheel.Remove(cid);
        var unstable = unstableTwoWheel.ComputeStability();
        if (unstable.IsComInsideSupport || string.IsNullOrEmpty(unstable.TipOverRiskWarning))
            throw new Exception("Two-wheel car without casters must be flagged as unstable tip-over risk.");

        // 3. BlockEnvironment presets, validation bounds, MJCF obstacle compilation & .efproj persistence
        var presets = BlockEnvironment.AllPresets();
        if (presets.Count != 4) throw new Exception("Expected 4 built-in BlockEnvironment presets.");
        ExpectInvalid(() => BlockEnvironment.FromPreset("unknown_arena"), "Unknown terrain preset");
        ExpectInvalid(() => new BlockEnvironment { SlopeDegrees = 60, GroundFriction = 0.8, GravityMps2 = 9.81 }.Validate(), "Slope > 45 deg");
        ExpectInvalid(() => new BlockEnvironment { SlopeDegrees = 0, GroundFriction = 0.02, GravityMps2 = 9.81 }.Validate(), "Friction < 0.1");
        ExpectInvalid(() => new TerrainObstacle { Kind = "pyramid", LengthX = 0.1, WidthY = 0.1, HeightZ = 0.02 }.Validate(), "Unsupported obstacle kind");

        var arenaCar = BlockAssembly.DemoCar();
        arenaCar.Environment = BlockEnvironment.FromPreset(BlockEnvironment.PresetBumpsSteps);
        var arenaXml = arenaCar.ToMjcf("arena_bumps");
        if (!arenaXml.Contains("obs_ramp_mesh_") || !arenaXml.Contains("obs_box_") || !arenaXml.Contains("obs_step_"))
            throw new Exception("Bumps/steps arena MJCF must compile ramp mesh, box bump, and 2-tier step obstacles.");

        var envProj = Project.Create("Forge3D Env RoundTrip");
        envProj.Blocks = arenaCar;
        var envTmp = Path.Combine(Path.GetTempPath(), "ef_env_" + Guid.NewGuid().ToString("N") + ".efproj");
        try
        {
            ProjectStore.Save(envTmp, envProj);
            var envReloaded = ProjectStore.Load(envTmp);
            if (envReloaded.Blocks.Environment == null ||
                envReloaded.Blocks.Environment.Preset != BlockEnvironment.PresetBumpsSteps ||
                envReloaded.Blocks.Environment.Obstacles == null ||
                envReloaded.Blocks.Environment.Obstacles.Count != 3)
                throw new Exception("Saving/reloading .efproj must preserve BlockEnvironment and obstacles.");
        }
        finally { if (File.Exists(envTmp)) File.Delete(envTmp); }

        // 4. Real MuJoCo 4.1.0 terrain acceptance: 12-deg climb, speed-bumps/steps traversal, wet slip, CSV & replay parity
        if (mjStatus != null && mjStatus.Available)
        {
            // 4a. 12-deg continuous uphill climb without tipping, penetration, or divergence
            var sandboxProject = Project.Create("自由试验场");
            sandboxProject.Blocks = BlockAssembly.DemoCar();
            var robotKeys = new[] { "I", "K", "J", "L", "X", "Space", "P", "R" };
            DriveController.Bind(sandboxProject.Blocks, robotKeys);
            var duplicate = (string[])robotKeys.Clone();
            duplicate[2] = "I";
            bool rejectedDuplicate = false;
            try { DriveController.Bind(sandboxProject.Blocks, duplicate); }
            catch (InvalidDataException) { rejectedDuplicate = true; }
            if (!rejectedDuplicate || !DriveController.Read(sandboxProject.Blocks).SequenceEqual(robotKeys))
                throw new Exception("Conflicting keys must not mutate the drive controller.");
            var robotDraft = RobotWorkshop.Create(RobotWorkshop.Match("给我做一辆四驱越野机器人"), sandboxProject.Blocks);
            if (robotDraft.Summarize().ActuatorCount != 4 || !DriveController.Read(robotDraft).SequenceEqual(robotKeys) ||
                sandboxProject.Blocks.Instances.Count != 10)
                throw new Exception("Robot draft changed the source or lost controller bindings.");
            var draftCar = sandboxProject.Blocks.Copy();
            var sandbox = draftCar.Environment = BlockEnvironment.Default();
            sandbox.Preset = "custom";
            sandbox.GravityMps2 = 3.71;
            sandbox.GroundFriction = 0.5;
            sandbox.Obstacles.Add(new TerrainObstacle { Id = "corner", Kind = "box", X = 0.28, Y = 0.04,
                LengthX = 0.03, WidthY = 0.8, HeightZ = 0.3, YawDegrees = 5 });
            if (sandboxProject.Blocks.Environment != null && sandboxProject.Blocks.Environment.GravityMps2 == 3.71)
                throw new Exception("Arena draft changed the original assembly.");
            sandboxProject.Blocks = draftCar;
            var arenaPath = Path.Combine(Path.GetTempPath(), "ef_arena_" + Guid.NewGuid().ToString("N") + ".efproj");
            try
            {
                ProjectStore.Save(arenaPath, sandboxProject);
                var savedCar = ProjectStore.Load(arenaPath).Blocks;
                if (!DriveController.Read(savedCar).SequenceEqual(robotKeys) || !savedCar.Inputs.Any(b => b.Action == "toggle"))
                    throw new Exception("Drive bindings or part inputs missing on reopen.");
                var field = savedCar.Environment;
                if (field.Preset != "custom" || field.GravityMps2 != 3.71 || field.GroundFriction != 0.5 ||
                    field.Obstacles.Single().YawDegrees != 5 || field.Obstacles.Single().HeightZ != 0.3)
                    throw new Exception("Custom arena lost settings after save/reopen.");
                var blocked = MuJoCoSession.RunCoupledScenario(savedCar, 2, 0.75);
                field.Obstacles.Clear();
                var clear = MuJoCoSession.RunCoupledScenario(savedCar, 2, 0.75);
                if (!blocked.Available || !clear.Available || blocked.HasNaNOrDivergence || clear.HasNaNOrDivergence ||
                    blocked.FinalX >= 0.28 || clear.FinalX < 0.35)
                    throw new Exception("Arena collision test failed: wall=" + blocked.FinalX + " clear=" + clear.FinalX);
                Console.WriteLine("Sandbox save/reopen + real collision X (m): wall={0:F3}, clear={1:F3}", blocked.FinalX, clear.FinalX);
            }
            finally { if (File.Exists(arenaPath)) File.Delete(arenaPath); }

            var climbCar = BlockAssembly.DemoCar();
            climbCar.Environment = BlockEnvironment.FromPreset(BlockEnvironment.PresetClimb12);
            var climbMjcf = climbCar.ToMjcf("climb_native_check");
            if (!climbMjcf.Contains("gravity=\"0 0 -9.81\"") || !climbMjcf.Contains("name=\"slope_ground\""))
                throw new Exception("P0.1 Native slope must keep true vertical gravity (0 0 -9.81) and emit slope_ground static geom.");
            var climbRun = MuJoCoSession.RunCoupledScenario(climbCar, 1.5, 1.0, 0.0, true, null);
            var climbGainZ = climbRun.FinalZ - climbRun.InitialZ;
            if (climbRun.HasNaNOrDivergence || climbRun.FinalX <= 0.10 || climbGainZ <= 0.03 ||
                climbRun.MinZ < -0.01 || climbRun.MaxAbsPitchDeg > 28.0 || climbRun.MaxContactCount < 2)
                throw new Exception("M4.1 12-deg climb acceptance failed: finalX=" + climbRun.FinalX +
                    " m, gainZ=" + climbGainZ + " m, maxPitch=" + climbRun.MaxAbsPitchDeg + " deg, minZ=" + climbRun.MinZ +
                    ", diverged=" + climbRun.HasNaNOrDivergence);

            // P0.1 Free-fall vertical gravity check above a 12-deg native slope: dropped body must fall straight down (|dx| < 1e-3 m).
            var dropScene = BlockAssembly.Create();
            dropScene.Environment = BlockEnvironment.FromPreset(BlockEnvironment.PresetClimb12);
            dropScene.Place("cube_alu", 0, 0, 0);
            dropScene.PlaceOnGrid("ballast_500g", 5, 0, 20);
            var dropPlan = dropScene.CompilePlan("freefall_over_slope");
            using (var dropSess = MuJoCoRuntime.CreateSession(dropPlan))
            {
                var f0 = dropSess.Step(1, false);
                var f1 = dropSess.Step(50, false); // 0.10 s free fall (~0.049 m vertical drop)
                var dropDx = Math.Abs(f1.Poses[1].X - f0.Poses[1].X);
                var dropDz = f1.Poses[1].Z - f0.Poses[1].Z;
                if (dropDx > 1e-4 || dropDz > -0.04)
                    throw new Exception("P0.1 Free-fall above 12-deg slope drifted or failed: dx=" + dropDx + " m, dz=" + dropDz + " m.");
            }

            // 4b. Speed-bumps & 2-tier step obstacle course traversal + UTF-8 CSV telemetry export
            var bumpCar = BlockAssembly.DemoCar();
            bumpCar.Environment = BlockEnvironment.FromPreset(BlockEnvironment.PresetBumpsSteps);
            var csvTmp = Path.Combine(Path.GetTempPath(), "ef_telemetry_" + Guid.NewGuid().ToString("N") + ".csv");
            try
            {
                var bumpRun = MuJoCoSession.RunCoupledScenario(bumpCar, 2.8, 1.0, 0.0, true, csvTmp);
                if (bumpRun.HasNaNOrDivergence || bumpRun.FinalX <= 0.32 || bumpRun.MinZ < -0.01 ||
                    (bumpRun.MaxZ - bumpRun.MinZ) < 0.003 || bumpRun.MaxAbsPitchDeg < 0.8 || bumpRun.MaxAbsPitchDeg > 35.0)
                    throw new Exception("M4.1 speed-bump/step traversal acceptance failed: finalX=" + bumpRun.FinalX +
                        " m, zSpan=" + (bumpRun.MaxZ - bumpRun.MinZ) + " m, maxPitch=" + bumpRun.MaxAbsPitchDeg +
                        " deg, diverged=" + bumpRun.HasNaNOrDivergence);

                var csvRows = SimTelemetryCsv.Parse(File.ReadAllText(csvTmp, System.Text.Encoding.UTF8));
                if (csvRows.Count != bumpRun.FrameCount || csvRows.Count < 100)
                    throw new Exception("Exported telemetry CSV row count mismatch: expected " + bumpRun.FrameCount + ", got " + csvRows.Count);
                Near(csvRows[csvRows.Count - 1].X, bumpRun.FinalX, 1e-4, "Telemetry CSV final X parity (m)");
                Near(csvRows.Max(r => r.SpeedMps), bumpRun.MaxSpeedMps, 1e-4, "Telemetry CSV max speed parity (m/s)");

                Console.WriteLine("M4.1 MuJoCo terrain acceptance: 12-deg climb X=" +
                    climbRun.FinalX.ToString("0.000", CultureInfo.InvariantCulture) + " m (maxPitch=" +
                    climbRun.MaxAbsPitchDeg.ToString("0.0", CultureInfo.InvariantCulture) + " deg), bumps/steps X=" +
                    bumpRun.FinalX.ToString("0.000", CultureInfo.InvariantCulture) + " m (zLift=" +
                    ((bumpRun.MaxZ - bumpRun.MinZ) * 1000).ToString("0.1", CultureInfo.InvariantCulture) + " mm, contacts=" +
                    bumpRun.MaxContactCount + ")");
            }
            finally { if (File.Exists(csvTmp)) File.Delete(csvTmp); }

            // 4c. Wet low-friction surface (mu = 0.25) limits startup traction vs dry flat surface (mu = 0.80)
            var dryCar = BlockAssembly.DemoCar();
            dryCar.Environment = BlockEnvironment.FromPreset(BlockEnvironment.PresetFlat);
            var wetCar = BlockAssembly.DemoCar();
            wetCar.Environment = BlockEnvironment.FromPreset(BlockEnvironment.PresetWetLowFriction);
            var dryShort = MuJoCoSession.RunCoupledScenario(dryCar, 0.35, 1.0, 0.0, true, null);
            var wetShort = MuJoCoSession.RunCoupledScenario(wetCar, 0.35, 1.0, 0.0, true, null);
            if (wetShort.FinalX >= dryShort.FinalX * 0.96)
                throw new Exception("Wet low-friction ground (mu=0.25) must yield less startup traction/displacement than dry ground: wet=" +
                    wetShort.FinalX + " vs dry=" + dryShort.FinalX);

            // 4d. Deterministic replay parity across dynamic throttle/steer/power timeline
            var replayCar = BlockAssembly.DemoCar();
            replayCar.Environment = BlockEnvironment.FromPreset(BlockEnvironment.PresetBumpsSteps);
            System.Collections.Generic.List<SimFrame> recorded;
            using (var recSession = MuJoCoRuntime.CreateSession(replayCar.CompilePlan("rec_run")))
            {
                for (var i = 0; i < 25; i++) recSession.StepCoupled(replayCar, 1.0, 0.0, true, 8, true);
                for (var i = 0; i < 20; i++) recSession.StepCoupled(replayCar, 0.8, 0.6, true, 8, true);
                for (var i = 0; i < 15; i++) recSession.StepCoupled(replayCar, 0.0, 0.0, false, 8, true);
                recorded = recSession.RecordedFrames.ToList();
            }
            var replayMaxDelta = MuJoCoSession.VerifyDeterministicReplayMaxDelta(replayCar, recorded, 8);
            if (replayMaxDelta > 1e-12)
                throw new Exception("Deterministic replay trajectory/telemetry diverged from live run: maxDelta=" + replayMaxDelta);
            Console.WriteLine("M4.1 CSV telemetry + deterministic replay parity (maxDelta=" +
                replayMaxDelta.ToString("E2", CultureInfo.InvariantCulture) + "): OK");

            // Phase 1 Engineering Acceptance: Modular Electric Car (chassis + battery + switch + independent DC motors +
            // steel shafts + 608 bearings + independent 65mm wheels + explicit revolute constraints + real coupled physics)
            var modCar = BlockAssembly.DemoModularCar();
            if (modCar.Instances.Count < 14 || modCar.Constraints == null ||
                modCar.Constraints.Count(c => c.Kind == BlockConstraint.Revolute) < 2)
                throw new Exception("DemoModularCar must include separate drivetrain parts and explicit revolute constraints.");
            var modMates = modCar.DetectCandidateMates();
            if (modMates.Count < 4)
                throw new Exception("Auto-mate detection must recognize coaxial shaft/bearing/wheel interfaces.");

            // Verify analytical inertia tensor & material mass scaling
            var wheelInst = modCar.Instances.First(b => b.Type == "wheel_hub_65");
            var wProps = MechanicalPhysicsCalculator.ComputeProperties(wheelInst, modCar.GridMeters);
            if (wProps.Ixx <= 0 || wProps.Iyy <= 0 || wProps.Izz <= 0 || wProps.MassKg <= 0)
                throw new Exception("Part physical properties must yield positive SI mass and principal inertia.");

            // Verify 3D->2D schematic sync & real ngspice DC solve on independent dc_motor_tt circuit
            var modElec = BlockCircuitSync.SolveElectrical(modCar, new SpiceSolver(SpiceSolver.Find()));
            if (!modElec.Solved || modElec.SuppliedWatts <= 1.0)
                throw new Exception("Modular car 3D->2D ngspice DC solve failed: " + modElec.Error);

            // Verify 2D<->3D bidirectional correspondence (visible wires, GND, designator tags, 2D->3D voltage sync)
            var syncProj = Project.Create("2D-3D Sync Check");
            var syncAsm = BlockAssembly.DemoModularCar();
            int syncNets;
            BlockCircuitSync.SyncToProject(syncAsm, syncProj, out syncNets);
            if (syncProj.Wires == null || syncProj.Wires.Count == 0 || syncProj.Grounds == null || syncProj.Grounds.Count == 0)
                throw new Exception("3D->2D sync must generate visible 2D schematic wires and a GND symbol.");
            var syncedBat = syncAsm.Instances.First(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(syncedBat.Designator))
                throw new Exception("3D->2D sync must tag 3D blocks with their 2D schematic designators.");
            var armLayoutProj = EngineeringBenchmarks.CreateBenchArm();
            var armLoads = armLayoutProj.Parts.Where(p => p.Kind == Circuit.Resistor && Math.Abs(p.Value - 20.0) < 1e-6).ToList();
            if (armLoads.Count != 2 || armLoads[0].Y != armLoads[1].Y || Math.Abs((armLoads[1].X ?? 0) - (armLoads[0].X ?? 0)) < 120)
                throw new Exception("3D->2D sync must place parallel loads side-by-side horizontally without overlapping.");
            var armV1 = armLayoutProj.Parts.First(p => p.Kind == Circuit.Battery);
            var armSw = armLayoutProj.Parts.First(p => p.Kind == Circuit.ManualSwitch);
            if (Math.Abs(((armV1.Y ?? 0) - 48.0) - (armSw.Y ?? 0)) > 1e-6 ||
                Math.Abs(((armLoads[0].Y ?? 0) - 48.0) - (armSw.Y ?? 0)) > 1e-6)
                throw new Exception("3D->2D sync must align battery/load top pins with horizontal top power rail.");
            if (armLayoutProj.Grounds == null || armLayoutProj.Grounds.Count != 1 ||
                Math.Abs((armLayoutProj.Grounds[0].Y) - ((armV1.Y ?? 0) + 48.0 + 32.0)) > 1e-6)
                throw new Exception("3D->2D sync must place GND symbol neatly 32px below the bottom ground rail.");
            var offroadLayoutProj = Project.Create("4WD Layout Check");
            int offroadLayoutNets;
            BlockCircuitSync.SyncToProject(BlockAssembly.Demo4wdOffroad(), offroadLayoutProj, out offroadLayoutNets);
            var offroadMotors = offroadLayoutProj.Parts.Where(p => p.Kind == Circuit.DcMotor).ToList();
            if (offroadMotors.Count != 4 || offroadMotors.Any(m => m.Y != offroadMotors[0].Y))
                throw new Exception("4WD offroad synced motors must stay on one clean horizontal row.");
            var vPart2d = syncProj.Parts.First(p => string.Equals(p.Designator, syncedBat.Designator, StringComparison.OrdinalIgnoreCase));
            vPart2d.Value = 7.5;
            if (!BlockCircuitSync.SyncParametersFromProject(syncProj, syncAsm))
                throw new Exception("2D->3D SyncParametersFromProject must propagate edited battery voltage.");
            double syncedV, syncedR;
            MechanicalPhysicsCalculator.ResolveBatteryParams(syncAsm, out syncedV, out syncedR);
            if (Math.Abs(syncedV - 7.5) > 1e-6)
                throw new Exception("3D battery voltage failed to match edited 2D V1=7.5V, got " + syncedV);

            // Verify 2D->3D automatic bench synthesis for ANY 2D circuit (e.g., 5V divider -> 3D bench -> ngspice round-trip)
            var div2d = Project.Create("5 V 电阻分压");
            div2d.Add(Circuit.Voltage, "vin", "0", 5.0);
            div2d.Add(Circuit.Resistor, "vin", "out", 1000.0);
            div2d.Add(Circuit.Resistor, "out", "0", 1000.0);
            var div3d = BlockCircuitSync.SyncFromProject(div2d);
            if (div3d.Instances.Count(b => b.Designator == "V1") != 1 ||
                div3d.Instances.Count(b => b.Designator == "R1") != 1 ||
                div3d.Instances.Count(b => b.Designator == "R2") != 1 ||
                div3d.Wires.Count < 3)
                throw new Exception("2D->3D SyncFromProject must create matching V1/R1/R2 3D blocks and 3D wires for 5V divider.");
            var div3dElec = BlockCircuitSync.SolveElectrical(div3d, new SpiceSolver(SpiceSolver.Find()));
            if (!div3dElec.Solved || Math.Abs(div3dElec.SuppliedWatts - 0.0125) > 1e-4)
                throw new Exception("Synthesized 3D 5V divider must solve to exact 0.0125 W in ngspice, got " + div3dElec.SuppliedWatts);

            // 1. Power-off car stays stationary
            var modOff = MuJoCoSession.RunCoupledScenario(modCar, 0.5, 1.0, 0.0, false);
            if (Math.Abs(modOff.FinalX) > 0.02 || modOff.PeakCurrentAmps > 1e-6 || modOff.PeakTorqueNm > 1e-6)
                throw new Exception("Power-off modular car must not drive: X=" + modOff.FinalX + ", I=" + modOff.PeakCurrentAmps);

            // 2. Baseline powered drive (11.1V 3S battery) with telemetry CSV (speed, current, torque, power)
            var modCsvPath = Path.Combine(Path.GetTempPath(), "ef_phase1_modcar_" + Guid.NewGuid().ToString("N") + ".csv");
            BlockSimulationReport modBase;
            try
            {
                modBase = MuJoCoSession.RunCoupledScenario(modCar, 1.2, 1.0, 0.0, true, modCsvPath);
                if (!modBase.Available || modBase.HasNaNOrDivergence || modBase.FinalX < 0.12 ||
                    modBase.MaxSpeedMps < 0.12 || modBase.MaxContactCount <= 0 ||
                    modBase.PeakTorqueNm <= 0.05 || modBase.MeanElectricalPowerWatts <= 1.0 ||
                    modBase.MeanMechanicalPowerWatts <= 0.05 ||
                    modBase.MeanElectricalPowerWatts < modBase.MeanMechanicalPowerWatts)
                    throw new Exception("Phase 1 modular car baseline failed physical checks: X=" + modBase.FinalX +
                        ", vMax=" + modBase.MaxSpeedMps + ", tauPeak=" + modBase.PeakTorqueNm +
                        ", Pelec=" + modBase.MeanElectricalPowerWatts + ", Pmech=" + modBase.MeanMechanicalPowerWatts);
                var modRows = SimTelemetryCsv.Parse(File.ReadAllText(modCsvPath));
                if (modRows.Count != modBase.FrameCount || !modRows.Any(r => r.TotalTorqueNm > 0.05 && r.ElectricalPowerWatts > 1.0))
                    throw new Exception("Phase 1 CSV must contain valid speed, current, torque, and power curves.");
            }
            finally { if (File.Exists(modCsvPath)) File.Delete(modCsvPath); }

            // 3. Voltage sensitivity (11.1V -> 6.0V): lower steady speed, displacement, and electrical power
            var lowVoltCar = modCar.Copy();
            var batInst = lowVoltCar.Instances.First(b => b.Type == "battery_3s");
            lowVoltCar.SetBlockParam(batInst.Id, "voltageV", 6.0);
            var modLowV = MuJoCoSession.RunCoupledScenario(lowVoltCar, 1.2, 1.0, 0.0, true);
            if (modLowV.FinalX >= modBase.FinalX * 0.88 || modLowV.FinalSpeedMps >= modBase.FinalSpeedMps * 0.82 ||
                modLowV.MeanElectricalPowerWatts >= modBase.MeanElectricalPowerWatts * 0.55)
                throw new Exception("Lowering battery voltage (11.1V->6.0V) must reduce speed and power: baseX=" +
                    modBase.FinalX + ", lowVX=" + modLowV.FinalX + ", baseV=" + modBase.FinalSpeedMps + ", lowVV=" + modLowV.FinalSpeedMps +
                    ", baseP=" + modBase.MeanElectricalPowerWatts + ", lowVP=" + modLowV.MeanElectricalPowerWatts);

            // 4. Mass sensitivity (+2.5 kg chassis mass): slower acceleration / shorter displacement in 0.8s
            var baseShort = MuJoCoSession.RunCoupledScenario(modCar, 0.8, 1.0, 0.0, true);
            var heavyModCar = modCar.Copy();
            var chassisBeam = heavyModCar.Instances.First(b => b.Type == "beam_2020");
            heavyModCar.SetBlockParam(chassisBeam.Id, "massKg", 2.5);
            var heavyShort = MuJoCoSession.RunCoupledScenario(heavyModCar, 0.8, 1.0, 0.0, true);
            if (heavyShort.FinalX >= baseShort.FinalX * 0.92)
                throw new Exception("Increasing chassis mass must slow acceleration: lightX=" + baseShort.FinalX + ", heavyX=" + heavyShort.FinalX);

            // 5. External mechanical load torque sensitivity (+0.035 N*m on driven wheels): lower steady speed, higher current
            var loadedModCar = modCar.Copy();
            foreach (var w in loadedModCar.Instances.Where(b => b.Type == "wheel_hub_65"))
                loadedModCar.SetBlockParam(w.Id, "loadTorqueNm", 0.035);
            var modLoaded = MuJoCoSession.RunCoupledScenario(loadedModCar, 1.2, 1.0, 0.0, true);
            if (modLoaded.FinalSpeedMps >= modBase.FinalSpeedMps * 0.95 || modLoaded.FinalCurrentAmps <= modBase.FinalCurrentAmps)
                throw new Exception("Adding wheel load torque must lower steady speed and raise motor current: baseV=" +
                    modBase.FinalSpeedMps + " vs loadedV=" + modLoaded.FinalSpeedMps +
                    ", baseI=" + modBase.FinalCurrentAmps + " vs loadedI=" + modLoaded.FinalCurrentAmps);

            // 6. Save, reload .efproj, and verify exact parameter/constraint preservation + deterministic replay
            var modProjPath = Path.Combine(Path.GetTempPath(), "ef_phase1_modcar_" + Guid.NewGuid().ToString("N") + ".efproj");
            try
            {
                var saveProj = Project.Create("Phase1 Modular Car");
                saveProj.Blocks = loadedModCar;
                saveProj.Blocks.LastSimulation = modLoaded;
                ProjectStore.Save(modProjPath, saveProj);
                var reloadedProj = ProjectStore.Load(modProjPath);
                if (reloadedProj.Blocks == null || reloadedProj.Blocks.Constraints.Count != loadedModCar.Constraints.Count)
                    throw new Exception("Reloaded .efproj lost mechanical constraints.");
                var reloadedWheel = reloadedProj.Blocks.Instances.First(b => b.Type == "wheel_hub_65");
                if (Math.Abs(MechanicalPhysicsCalculator.GetParam(reloadedWheel, "loadTorqueNm", 0) - 0.035) > 1e-9)
                    throw new Exception("Reloaded .efproj lost instance parameter override.");
                var reloadedRun = MuJoCoSession.RunCoupledScenario(reloadedProj.Blocks, 1.2, 1.0, 0.0, true);
                if (Math.Abs(reloadedRun.FinalX - modLoaded.FinalX) > 1e-12 ||
                    Math.Abs(reloadedRun.FinalCurrentAmps - modLoaded.FinalCurrentAmps) > 1e-12)
                    throw new Exception("Reloaded project failed exact deterministic simulation reproduction.");
            }
            finally { if (File.Exists(modProjPath)) File.Delete(modProjPath); }

            Console.WriteLine("Phase 1 Modular Electric Car Acceptance: baseX=" + modBase.FinalX.ToString("0.000", CultureInfo.InvariantCulture) +
                "m (11.1V) -> lowVX=" + modLowV.FinalX.ToString("0.000", CultureInfo.InvariantCulture) +
                "m (6V), heavyX=" + heavyShort.FinalX.ToString("0.000", CultureInfo.InvariantCulture) +
                "m vs " + baseShort.FinalX.ToString("0.000", CultureInfo.InvariantCulture) +
                "m, loadedI=" + modLoaded.FinalCurrentAmps.ToString("0.00", CultureInfo.InvariantCulture) +
                "A > " + modBase.FinalCurrentAmps.ToString("0.00", CultureInfo.InvariantCulture) +
                "A, P=" + modBase.MeanElectricalPowerWatts.ToString("0.0", CultureInfo.InvariantCulture) + "W: OK");

            // 7. Full 11-step closed loop: Photo Import -> Recognition/Matching -> Human Confirmation Gate ->
            //    Assembly -> Wiring -> Co-Sim -> Measurement CSV Import -> Fault Hypothesis -> Sim Verification -> Diagnosis Report
            var fakePng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
            var photoTmp = Path.Combine(Path.GetTempPath(), "ef_device_photo_" + Guid.NewGuid().ToString("N") + ".png");
            var measCsvTmp = Path.Combine(Path.GetTempPath(), "ef_em_meas_" + Guid.NewGuid().ToString("N") + ".csv");
            var measVoltCsvTmp = Path.Combine(Path.GetTempPath(), "ef_em_volt_meas_" + Guid.NewGuid().ToString("N") + ".csv");
            try
            {
                File.WriteAllBytes(photoTmp, fakePng);
                var obs = new[]
                {
                    new PhotoPartObservation { RawName = "2020铝型材底盘", Quantity = 4, EvidenceNote = "主体框架" },
                    new PhotoPartObservation { RawName = "3S锂电池包", Quantity = 1, SpecText = "11.1V", EvidenceNote = "顶部蓝色热缩包" },
                    new PhotoPartObservation { RawName = "拨动开关", Quantity = 1, EvidenceNote = "前部红色开关" },
                    new PhotoPartObservation { RawName = "TT直流减速电机", Quantity = 2, EvidenceNote = "底盘两侧黄色电机" },
                    new PhotoPartObservation { RawName = "钢制传动轴", Quantity = 2, EvidenceNote = "连接电机与轮毂" },
                    new PhotoPartObservation { RawName = "608滚珠轴承", Quantity = 2, EvidenceNote = "两侧轴座" },
                    new PhotoPartObservation { RawName = "65mm独立车轮", Quantity = 2, EvidenceNote = "左右橡胶轮" },
                    new PhotoPartObservation { RawName = "无法辨识的黑色遮挡盒", Quantity = 1, EvidenceNote = "被线束遮挡" }
                };
                var photoDraft = PhotoIntakeWorkflow.CreateFromObservations(photoTmp, obs, "test-photo-observation");
                if (string.IsNullOrEmpty(photoDraft.PhotoSha256) || photoDraft.Items.Count != 8)
                    throw new Exception("Photo intake draft must record photo SHA-256 and all observations.");
                var unknownItem = photoDraft.Items.Single(i => i.RawName.Contains("无法辨识"));
                if (unknownItem.ConfirmationStatus != PhotoIntakeDraft.StatusUnknown || unknownItem.MatchedBlockType != null)
                    throw new Exception("Unmatched obscured item must remain unknown until human review.");

                // Must reject unconfirmed draft!
                var rejectedUnconfirmed = false;
                try { PhotoIntakeWorkflow.BuildAssemblyFromConfirmedDraft(photoDraft); }
                catch (InvalidDataException) { rejectedUnconfirmed = true; }
                if (!rejectedUnconfirmed)
                    throw new Exception("BuildAssemblyFromConfirmedDraft must reject unconfirmed drafts.");

                // Human confirms matched parts and ignores unknown occluded box
                PhotoIntakeWorkflow.ConfirmAllMatched(photoDraft);
                PhotoIntakeWorkflow.ConfirmItem(photoDraft, unknownItem.Id, null, 0, ignore: true);
                var confirmedAsm = PhotoIntakeWorkflow.BuildAssemblyFromConfirmedDraft(photoDraft);
                if (confirmedAsm.Constraints == null || confirmedAsm.Constraints.Count(c => c.Kind == BlockConstraint.Revolute) < 2)
                    throw new Exception("Confirmed photo assembly must include explicit revolute constraints.");

                // Generate genuine measured telemetry CSV from a real faulty machine (bearing high friction = 0.045 N*m)
                var faultyBearingCar = confirmedAsm.Copy();
                foreach (var w in faultyBearingCar.Instances.Where(b => b.Type == "wheel_hub_65"))
                    faultyBearingCar.SetBlockParam(w.Id, "loadTorqueNm", 0.045);
                MuJoCoSession.RunCoupledScenario(faultyBearingCar, 1.2, 1.0, 0.0, true, measCsvTmp);

                var loadedSamples = ElectromechanicalDiagnosis.LoadMeasurementsCsv(measCsvTmp);
                var bearingDiag = ElectromechanicalDiagnosis.Evaluate(confirmedAsm, loadedSamples, "照片装配小车", Path.GetFileName(measCsvTmp));
                if (bearingDiag.TopFaultId != "bearing_high_friction" || bearingDiag.Candidates[0].Score > 0.25 ||
                    bearingDiag.Baseline.Score <= bearingDiag.Candidates[0].Score * 3.0)
                    throw new Exception("Bearing friction fault diagnosis failed: top=" + bearingDiag.TopFaultId +
                        ", bestScore=" + bearingDiag.Candidates[0].Score + ", baseScore=" + bearingDiag.Baseline.Score);

                // Second fault check: battery undervoltage (6.66V)
                var faultyVoltCar = confirmedAsm.Copy();
                var fBat = faultyVoltCar.Instances.First(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
                faultyVoltCar.SetBlockParam(fBat.Id, "voltageV", 6.66);
                MuJoCoSession.RunCoupledScenario(faultyVoltCar, 1.2, 1.0, 0.0, true, measVoltCsvTmp);
                var voltDiag = ElectromechanicalDiagnosis.Evaluate(confirmedAsm, ElectromechanicalDiagnosis.LoadMeasurementsCsv(measVoltCsvTmp), "照片装配小车", Path.GetFileName(measVoltCsvTmp));
                if (voltDiag.TopFaultId != "battery_undervoltage" || voltDiag.Candidates[0].Score > 0.25)
                    throw new Exception("Battery undervoltage diagnosis failed: top=" + voltDiag.TopFaultId + ", score=" + voltDiag.Candidates[0].Score);

                // Insufficient single-channel data warning check
                var singleChan = loadedSamples.Where(s => s.Signal == "x_m").Take(1).ToList();
                var insuffDiag = ElectromechanicalDiagnosis.Evaluate(confirmedAsm, singleChan);
                if (!insuffDiag.IsInsufficientData)
                    throw new Exception("Single-channel measurement must set IsInsufficientData=true.");

                // Traceable Markdown report verification
                var outsideWindow = false;
                try
                {
                    ElectromechanicalDiagnosis.Evaluate(confirmedAsm, loadedSamples, durationSeconds: 0.3);
                }
                catch (InvalidDataException ex) { outsideWindow = ex.Message.Contains("仿真时长"); }
                if (!outsideWindow) throw new Exception("Late measurements silently compared against the final frame.");

                var mdReport = ElectromechanicalDiagnosis.FormatMarkdownReport(bearingDiag, photoDraft, confirmedAsm);
                if (mdReport.Contains("σ") || !mdReport.Contains("容差倍数") || !mdReport.Contains("基线值"))
                    throw new Exception("Residual evidence must include baseline values and tolerance multiples.");
                if (!mdReport.Contains(photoDraft.PhotoSha256.Substring(0, 12)) ||
                    !mdReport.Contains("轴承 / 传动轴卡滞") ||
                    !mdReport.Contains("建议现场人工复核步骤"))
                    throw new Exception("Diagnosis Markdown report missing required traceability or field check sections.");

                Console.WriteLine("11-Step Electromechanical Closed-Loop Acceptance (Photo->Match->Confirm->Assemble->CoSim->CSV->FaultDiag->Report): " +
                    "bearingFaultScore=" + bearingDiag.Candidates[0].Score.ToString("0.000", CultureInfo.InvariantCulture) +
                    " (vs baseline " + bearingDiag.Baseline.Score.ToString("0.00", CultureInfo.InvariantCulture) +
                    "), voltFaultScore=" + voltDiag.Candidates[0].Score.ToString("0.000", CultureInfo.InvariantCulture) + ": OK");
            }
            finally
            {
                if (File.Exists(photoTmp)) File.Delete(photoTmp);
                if (File.Exists(measCsvTmp)) File.Delete(measCsvTmp);
                if (File.Exists(measVoltCsvTmp)) File.Delete(measVoltCsvTmp);
            }
        }
    }

    private static void VerifyDualMotorCar()
    {
        var baseCar = MechanicalBuilder.AssembleDualMotorCar("电动小车基线", 12.0, 1.8, 0.0);
        baseCar.Stop = 0.4;
        baseCar.Step = 0.002;
        var flat = ElectromechanicalSim.Run(baseCar);
        if (flat.FinalSpeedMps < 0.8 || Math.Abs(flat.FinalYawDegrees) > 0.5)
            throw new Exception("Baseline flat-ground car must move forward straight: v=" + flat.FinalSpeedMps + ", yaw=" + flat.FinalYawDegrees);
        Console.WriteLine("Car flat 12V speed (m/s): " + flat.FinalSpeedMps.ToString("G5", CultureInfo.InvariantCulture));

        // 1. Disconnect power switch => car loses drive force.
        var noPower = ProjectStore.Copy(baseCar);
        noPower.Parts.Single(p => p.Kind == Circuit.ManualSwitch).Value = 0;
        var off = ElectromechanicalSim.Run(noPower);
        if (Math.Abs(off.FinalSpeedMps) > 1e-4 || Math.Abs(off.Motors[0].FinalCurrentAmps) > 1e-4)
            throw new Exception("Disconnected power must yield zero speed and zero current.");
        Console.WriteLine("Car power-off speed (m/s): " + off.FinalSpeedMps.ToString("G4", CultureInfo.InvariantCulture));

        // 2. Increase mass (1.8 kg -> 7.8 kg chassis) => slower acceleration during startup transient.
        var heavyCar = ProjectStore.Copy(baseCar);
        heavyCar.Stop = 0.25;
        heavyCar.Mechanical.Bodies.First(b => b.Role == "chassis").MassKg = 7.8;
        var lightShort = ProjectStore.Copy(baseCar);
        lightShort.Stop = 0.25;
        var lightRun = ElectromechanicalSim.Run(lightShort);
        var heavyRun = ElectromechanicalSim.Run(heavyCar);
        if (heavyRun.SpeedAtQuarterTimeMps >= lightRun.SpeedAtQuarterTimeMps * 0.85)
            throw new Exception("Heavier car must accelerate more slowly: light=" + lightRun.SpeedAtQuarterTimeMps + ", heavy=" + heavyRun.SpeedAtQuarterTimeMps);
        Console.WriteLine("Car mass accel check (m/s @ t/4): light=" + lightRun.SpeedAtQuarterTimeMps.ToString("G4", CultureInfo.InvariantCulture) +
            " vs heavy=" + heavyRun.SpeedAtQuarterTimeMps.ToString("G4", CultureInfo.InvariantCulture));

        // 3. Increase slope (0 -> 15 deg) => higher motor current, lower speed, greater battery sag.
        var slopeCar = ProjectStore.Copy(baseCar);
        slopeCar.Mechanical.Environment.SlopeDegrees = 15.0;
        var uphill = ElectromechanicalSim.Run(slopeCar);
        if (uphill.Motors[0].FinalCurrentAmps <= flat.Motors[0].FinalCurrentAmps * 2.0 ||
            uphill.FinalSpeedMps >= flat.FinalSpeedMps ||
            uphill.BatteryTerminalVolts >= flat.BatteryTerminalVolts)
            throw new Exception("Uphill slope must raise motor current, lower speed, and increase battery voltage sag.");
        Console.WriteLine("Car 15-deg slope: v=" + uphill.FinalSpeedMps.ToString("G4", CultureInfo.InvariantCulture) +
            " m/s, I=" + uphill.Motors[0].FinalCurrentAmps.ToString("G4", CultureInfo.InvariantCulture) +
            " A, Vbat=" + uphill.BatteryTerminalVolts.ToString("G4", CultureInfo.InvariantCulture) + " V");

        // 4. Blocked wheel => stall behavior (near-zero wheel speed, high stall current).
        var stalledCar = ProjectStore.Copy(baseCar);
        stalledCar.Mechanical.Joints[0].Blocked = true;
        var stall = ElectromechanicalSim.Run(stalledCar);
        if (Math.Abs(stall.Motors[0].FinalWheelSpeedMps) > 0.01 || stall.Motors[0].FinalCurrentAmps < 3.0)
            throw new Exception("Blocked wheel must stall motor with high current: v=" + stall.Motors[0].FinalWheelSpeedMps + ", I=" + stall.Motors[0].FinalCurrentAmps);
        Console.WriteLine("Car blocked wheel stall: v=" + stall.Motors[0].FinalWheelSpeedMps.ToString("G4", CultureInfo.InvariantCulture) +
            " m/s, I_stall=" + stall.Motors[0].FinalCurrentAmps.ToString("G4", CultureInfo.InvariantCulture) + " A");

        // 5. Lower battery voltage (12 V -> 6 V) => speed drops proportionally.
        var lowVoltCar = ProjectStore.Copy(baseCar);
        lowVoltCar.Parts.Single(p => p.Kind == Circuit.Battery).Value = 6.0;
        var halfV = ElectromechanicalSim.Run(lowVoltCar);
        if (halfV.FinalSpeedMps >= flat.FinalSpeedMps * 0.6 || halfV.FinalSpeedMps <= flat.FinalSpeedMps * 0.35)
            throw new Exception("6 V battery must yield roughly half speed: 12V=" + flat.FinalSpeedMps + ", 6V=" + halfV.FinalSpeedMps);
        Console.WriteLine("Car 6V speed (m/s): " + halfV.FinalSpeedMps.ToString("G5", CultureInfo.InvariantCulture));

        // 6. Differential steering (higher series resistance on left drive => right wheel faster => positive yaw).
        var turnCar = ProjectStore.Copy(baseCar);
        turnCar.Parts.Single(p => p.Negative == "left_drv").Value = 8.0;
        var turn = ElectromechanicalSim.Run(turnCar);
        if (turn.FinalYawDegrees < 10.0)
            throw new Exception("Differential drive must produce measurable yaw turning: yaw=" + turn.FinalYawDegrees);
        Console.WriteLine("Car differential steering yaw (deg): " + turn.FinalYawDegrees.ToString("G5", CultureInfo.InvariantCulture));

        // 7. Save & reopen .efproj round-trip preserves mechanical world and identical simulation result.
        var path = Path.Combine(Path.GetTempPath(), "electroforge-car-" + Guid.NewGuid().ToString("N") + ".efproj");
        try
        {
            ProjectStore.Save(path, slopeCar);
            var reopened = ProjectStore.Load(path);
            var replay = ElectromechanicalSim.Run(reopened);
            Near(replay.FinalSpeedMps, uphill.FinalSpeedMps, 1e-6, "Car save/reopen speed parity (m/s)");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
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
            var unsupported = Samples.Create(Samples.Fan);
            ExpectInvalid(() => format.SaveForMultisim(file, unsupported), "Multisim unsupported thermal switch");
            if (File.ReadAllText(file) != deck)
                throw new Exception("An unsupported circuit must leave an existing Multisim export intact.");
            Near(Signal(solver.Run(imported, "op"), "v(out)").Values[0], 2.5, 1e-6, "Multisim netlist round-trip output (V)");

            // All 9 core university experiments must export cleanly to Multisim and round-trip with identical physics.
            var courseKeys = new[] {
                CourseCases.Thevenin, CourseCases.RcTransient, CourseCases.RlTransient,
                CourseCases.RlcResonance, CourseCases.AcSteady, CourseCases.ThreePhaseY,
                CourseCases.ThreePhaseDelta, CourseCases.ThreePhaseUnbalanced, CourseCases.PowerFactor
            };
            foreach (var key in courseKeys)
            {
                var courseProj = CourseCases.Create(key);
                format.SaveForMultisim(file, courseProj);
                var msText = File.ReadAllText(file);
                if (msText.Any(ch => ch > 127) || !msText.Contains(".END"))
                    throw new Exception("Multisim export for " + key + " must be pure ASCII ending with .END.");
                var roundTrip = format.Open(file);
                if (roundTrip.PreferredAnalysis != null || roundTrip.Parts.Count != courseProj.Parts.Count)
                    throw new Exception("Multisim round-trip for " + key + " lost parts or emitted analysis commands.");
                for (var idx = 0; idx < courseProj.Parts.Count; idx++)
                {
                    var exp = courseProj.Parts[idx];
                    var act = roundTrip.Parts[idx];
                    if (act.Kind != exp.Kind || act.Designator != exp.Designator ||
                        act.Positive != exp.Positive || act.Negative != exp.Negative ||
                        Math.Abs(act.Value - exp.Value) > Math.Max(1e-12, Math.Abs(exp.Value) * 1e-9) ||
                        (exp.Kind == Circuit.Sine && (Math.Abs(act.EffectiveFrequencyHz - exp.EffectiveFrequencyHz) > 1e-6 ||
                            Math.Abs(act.PhaseDegrees - exp.PhaseDegrees) > 1e-6)))
                        throw new Exception("Multisim round-trip mismatch in " + key + " part " + exp.Designator);
                }
                roundTrip.Stop = courseProj.Stop;
                roundTrip.Step = courseProj.Step;
                if (key == CourseCases.RcTransient)
                    Near(Sample(solver.Run(roundTrip, "tran"), "v(out)", 0.001), 5 * (1 - Math.Exp(-1)), 0.004, "Multisim RC round-trip at 1 ms (V)");
                else if (key == CourseCases.ThreePhaseUnbalanced)
                    Near(SignalMetrics.AnalyzeLastPeriods(solver.Run(roundTrip, "tran").Time,
                        SimulationProbes.Voltage(solver.Run(roundTrip, "tran"), "neutral")).Rms,
                        (12 / Math.Sqrt(2)) / Math.Sqrt(7), 0.01, "Multisim 3-phase unbalanced neutral round-trip (V)");
            }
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

    private static void VerifyBlenderBackend()
    {
        var validBox = new Solid { Shape = "box", Size = new[] { 0.04, 0.02, 0.02 }, Center = new[] { 0.0, 0.0, 0.0 } };
        var tempRoot = Path.Combine(Path.GetTempPath(), "ef-blender-verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        var savedEnv = Environment.GetEnvironmentVariable("ELECTROFORGE_BLENDER");
        try
        {
            // 1. Declarative Solid & BlenderMesh validation (no Blender process needed)
            ExpectInvalid(() => BlenderPlugin.Render(null, tempRoot, System.Threading.CancellationToken.None), "Null solids");
            ExpectInvalid(() => BlenderPlugin.Render(new Solid[0], tempRoot, System.Threading.CancellationToken.None), "Empty solids");
            ExpectInvalid(() => BlenderPlugin.Render(new[] { new Solid { Shape = "cone", Size = new[] { 0.1, 0.1, 0.1 }, Center = new[] { 0.0, 0.0, 0.0 } } },
                tempRoot, System.Threading.CancellationToken.None), "Unsupported shape");
            ExpectInvalid(() => BlenderPlugin.Render(new[] { new Solid { Shape = "box", Size = new[] { -0.1, 0.1, 0.1 }, Center = new[] { 0.0, 0.0, 0.0 } } },
                tempRoot, System.Threading.CancellationToken.None), "Negative solid size");

            var asmCheck = BlockAssembly.DemoCar();
            asmCheck.Instances[0].VisualMesh = new BlenderMesh
            {
                Parts = new[] { validBox },
                Vertices = new[] { 0.0, 0.0, 0.0, 0.02, 0.0, 0.0, 0.0, 0.02, 0.0 },
                Indices = new[] { 0, 1, 5 }
            };
            ExpectInvalid(() => asmCheck.Validate(), "Out-of-range triangle index");
            asmCheck.Instances[0].VisualMesh = new BlenderMesh
            {
                Parts = new[] { validBox },
                Vertices = new[] { 0.0, 0.0, 0.0, 0.02, 0.0 },
                Indices = new[] { 0, 1, 2 }
            };
            ExpectInvalid(() => asmCheck.Validate(), "Unaligned vertex array");

            // 2. PluginRegistry integration
            var reg = new PluginRegistry();
            if (reg.Register(new BlenderPlugin()) != "electroforge.blender")
                throw new Exception("BlenderPlugin must register with id electroforge.blender.");
            var statusTool = reg.Resolve<Func<Project, string, string>>("agent", "electroforge.blender:status");
            var parsedStatus = Json.FromString<BlenderStatus>(statusTool(Project.Create("probe"), "{}"));
            if (string.IsNullOrEmpty(parsedStatus.Source))
                throw new Exception("BlenderPlugin status tool must report detection source.");
            var renderTool = reg.Resolve<Func<Project, string, string>>("agent", "electroforge.blender:render");
            ExpectInvalid(() => renderTool(Project.Create("probe"), "{}"), "BlenderPlugin render tool non-array input");
            if (!reg.Remove("electroforge.blender") || reg.Installed().Length != 0)
                throw new Exception("BlenderPlugin removal failed.");

            // 3. Graceful degradation when Blender is unavailable
            Environment.SetEnvironmentVariable("ELECTROFORGE_BLENDER", Path.Combine(tempRoot, "missing-blender.exe"));
            if (BlenderPlugin.Find() != null || BlenderPlugin.GetStatus().Available || BlenderPlugin.GetStatus().Source != "none")
                throw new Exception("Missing ELECTROFORGE_BLENDER must report unavailable without falling back.");
            var missingThrown = false;
            try { BlenderPlugin.Render(new[] { validBox }, tempRoot, System.Threading.CancellationToken.None); }
            catch (FileNotFoundException) { missingThrown = true; }
            if (!missingThrown) throw new Exception("Render without Blender must throw FileNotFoundException.");
            var cleanCar = BlockAssembly.DemoCar();
            cleanCar.Validate();
            if (cleanCar.ToMjcf("no_blender_car").Length == 0)
                throw new Exception("Existing assembly and MJCF export must work without Blender.");

            // 4. Real Blender end-to-end modeling, preview, persistence, and MuJoCo compatibility (when available)
            Environment.SetEnvironmentVariable("ELECTROFORGE_BLENDER", savedEnv);
            var status = BlenderPlugin.GetStatus();
            if (status.Available)
            {
                // Directory-level ELECTROFORGE_BLENDER resolution
                Environment.SetEnvironmentVariable("ELECTROFORGE_BLENDER", Path.GetDirectoryName(status.Path));
                if (!string.Equals(BlenderPlugin.Find(), status.Path, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Directory ELECTROFORGE_BLENDER must resolve to blender.exe.");
                Environment.SetEnvironmentVariable("ELECTROFORGE_BLENDER", savedEnv);

                var modeledCar = BlockAssembly.DemoCar();
                var bat = modeledCar.Instances.First(b => b.Type == "battery_3s");
                var outDir = BlenderPlugin.Model(modeledCar, bat.Id, new[]
                {
                    validBox,
                    new Solid { Shape = "cylinder", Size = new[] { 0.008, 0.008, 0.012 }, Center = new[] { 0.01, 0.0, 0.016 } }
                }, tempRoot, System.Threading.CancellationToken.None);

                foreach (var reqFile in new[] { "model.blend", "model.obj", "mesh.json", "preview.png" })
                {
                    var full = Path.Combine(outDir, reqFile);
                    if (!File.Exists(full) || new FileInfo(full).Length == 0)
                        throw new Exception("Missing Blender output artifact: " + reqFile);
                }
                var pngBytes = File.ReadAllBytes(Path.Combine(outDir, "preview.png"));
                if (pngBytes.Length < 8 || pngBytes[0] != 0x89 || pngBytes[1] != 0x50 || pngBytes[2] != 0x4E || pngBytes[3] != 0x47)
                    throw new Exception("Blender preview.png must be a valid PNG.");

                var proj = Project.Create("Blender RoundTrip");
                proj.Blocks = modeledCar;
                var projFile = Path.Combine(tempRoot, "blender-car.efproj");
                ProjectStore.Save(projFile, proj);
                var reloaded = ProjectStore.Load(projFile);
                var reloadedBat = reloaded.Blocks.Instances.First(b => b.Id == bat.Id);
                if (reloadedBat.VisualMesh == null || reloadedBat.VisualMesh.Parts == null ||
                    reloadedBat.VisualMesh.Parts.Length != 2 || reloadedBat.VisualMesh.Vertices.Length < 9)
                    throw new Exception("VisualMesh must survive ProjectStore Save/Load round-trip.");
                var copied = reloaded.Blocks.Copy();
                if (copied.Instances.First(b => b.Id == bat.Id).VisualMesh.Indices.Length != reloadedBat.VisualMesh.Indices.Length)
                    throw new Exception("VisualMesh must survive BlockAssembly.Copy().");
                var mjcf = reloaded.Blocks.ToMjcf("blender_reimported");
                if (MuJoCoRuntime.Probe().Available)
                {
                    var stepRes = MuJoCoRuntime.StepMjcf(mjcf, 0.1);
                    if (!stepRes.ModelLoaded || stepRes.StepsExecuted < 1) throw new Exception("MuJoCo simulation on Blender-modeled assembly failed.");
                }
                Console.WriteLine("Blender backend (real Cycles render, VisualMesh round-trip, MuJoCo parity): OK");
            }
            else
            {
                Console.WriteLine("Blender backend (validation, plugin registry, graceful degradation): OK (Blender not configured)");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("ELECTROFORGE_BLENDER", savedEnv);
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void VerifyPhaseB1ReusableComponents()
    {
        var car = BlockAssembly.DemoCar();
        var beam = car.Instances.First(b => b.Type == "beam_2020");
        var bat = car.Instances.First(b => b.Type == "battery_3s");
        var sw = car.Instances.First(b => b.Type == "switch_toggle");
        var extWheel = car.Instances.First(b => b.Type == "wheel_65");

        var internalJoint = car.AddConstraint(BlockConstraint.Revolute, beam.Id, bat.Id, 0, 1, 0, "bat_hinge");
        var externalJoint = car.AddConstraint(BlockConstraint.Fixed, beam.Id, extWheel.Id, 0, 0, 1, "wheel_mount");
        var subsetIds = new[] { beam.Id, bat.Id, sw.Id };
        var origInstanceCount = car.Instances.Count;
        var origWireCount = car.Wires.Count;
        var origConstraintCount = car.Constraints.Count;

        // B1.3: Copy with internal/external wires & constraints + 4x yaw & 4x pitch round-trip
        var tx = new BlockTransform(car, subsetIds, true);
        tx.MoveTo(10, 0, 0);
        var beforeParts = tx.Parts.Select(p => new { p.Id, p.X, p.Y, p.Z, p.Orient }).ToList();
        for (int i = 0; i < 4; i++) tx.Rotate(false);
        var afterYaw = tx.Parts.Select(p => new { p.Id, p.X, p.Y, p.Z, p.Orient }).ToList();
        if (!beforeParts.SequenceEqual(afterYaw))
            throw new Exception("4x yaw rotation must restore exact block positions and orientations.");
        for (int i = 0; i < 4; i++) tx.Rotate(true);
        var afterPitch = tx.Parts.Select(p => new { p.Id, p.X, p.Y, p.Z, p.Orient }).ToList();
        if (!beforeParts.SequenceEqual(afterPitch))
            throw new Exception("4x pitch rotation must restore exact block positions and orientations.");

        var duplicated = tx.Commit();
        if (car.Instances.Count != origInstanceCount || car.Constraints.Count != origConstraintCount)
            throw new Exception("BlockTransform must not mutate original assembly.");
        if (duplicated.Instances.Count != origInstanceCount + 3)
            throw new Exception("Duplicate must add 3 cloned blocks.");
        if (duplicated.Wires.Count != origWireCount + 1)
            throw new Exception("Duplicate must clone only the 1 internal wire (bat -> sw), leaving external wires on original.");
        if (duplicated.Constraints.Count != origConstraintCount + 1)
            throw new Exception("Duplicate must clone only the 1 internal constraint, leaving external constraint on original.");
        var clonedJoint = duplicated.Constraints.Last();
        if (clonedJoint.Id == internalJoint.Id || clonedJoint.ParentBlockId == beam.Id || clonedJoint.ChildBlockId == bat.Id)
            throw new Exception("Cloned internal constraint must use fresh IDs.");
        if (Math.Abs(clonedJoint.AxisX - 0) > 1e-9 || Math.Abs(clonedJoint.AxisY - 1) > 1e-9 || Math.Abs(clonedJoint.AxisZ - 0) > 1e-9)
            throw new Exception("4x yaw + 4x pitch must restore internal constraint axis exactly.");
        if (duplicated.Constraints.Count(c => c.Id == externalJoint.Id && c.ParentBlockId == beam.Id && c.ChildBlockId == extWheel.Id) != 1)
            throw new Exception("External constraint must remain exclusively on original blocks.");

        // B1.4: Export selection as reusable component, inspect preview, detect missing deps, import safely
        var compProj = BlockTransform.ExportSelection(car, subsetIds, "PowerModule");
        var tempFile = Path.Combine(Path.GetTempPath(), "ef-b1-comp-" + Guid.NewGuid().ToString("N") + ".efproj");
        try
        {
            ProjectStore.Save(tempFile, compProj);
            var loadedComp = ProjectStore.Load(tempFile);
            if (loadedComp.Blocks.Instances.Min(b => b.X) != 0 || loadedComp.Blocks.Instances.Min(b => b.Y) != 0 || loadedComp.Blocks.Instances.Min(b => b.Z) != 0)
                throw new Exception("Exported component must normalize minimum corner to (0,0,0).");

            var info = BlockTransform.InspectImport(car, loadedComp);
            if (!info.Compatible || info.Unit != "m" || Math.Abs(info.GridMeters - 0.02) > 1e-9 ||
                info.BlockCount != 3 || info.WireCount != 1 || info.ConstraintCount != 1)
                throw new Exception("InspectImport must report accurate unit, grid, and counts.");

            // Missing dependency check
            var brokenComp = ProjectStore.Copy(loadedComp);
            brokenComp.Blocks.Instances[0].Type = "missing_custom_part";
            var brokenInfo = BlockTransform.InspectImport(car, brokenComp);
            if (brokenInfo.Compatible || brokenInfo.MissingTypes == null || !brokenInfo.MissingTypes.Contains("missing_custom_part"))
                throw new Exception("InspectImport must flag missing standard part dependencies.");
            string[] ignoredIds;
            ExpectInvalid(() => BlockTransform.ImportInto(car, brokenComp, 12, 0, 0, out ignoredIds), "Import with missing dependency");
            ExpectInvalid(() => BlockTransform.ImportInto(car, loadedComp, 0, 0, 1, out ignoredIds), "Overlapping component import");
            if (car.Instances.Count != origInstanceCount)
                throw new Exception("Failed component import must leave target assembly unchanged.");

            string[] importedIds;
            var merged = BlockTransform.ImportInto(car, loadedComp, 12, 0, 0, out importedIds);
            if (importedIds.Length != 3 || merged.Instances.Count != origInstanceCount + 3 ||
                merged.Wires.Count != origWireCount + 1 || merged.Constraints.Count != origConstraintCount + 1)
                throw new Exception("Valid component import must merge blocks, internal wires, and internal constraints with fresh IDs.");
            Console.WriteLine("PhaseB1 (copy constraints, 4x rotation parity, reusable component export/import): OK");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    private static void VerifyPhaseB2Slice1()
    {
        var mjStatus = MuJoCoRuntime.Probe();

        // 1. B2.1: Constraint editability, reverse axis, enable/disable, save/reopen, and undo/redo snapshot parity
        var editAsm = BlockAssembly.Create();
        var bBase = editAsm.PlaceOnGrid("plate_100", 0, 0, 0, 0);
        var bArm = editAsm.Place("beam_2020_short", 5, 2, 0, 0);
        var cst = editAsm.AddConstraint(BlockConstraint.Revolute, bBase.Id, bArm.Id, 0, 1, 0, "arm_hinge",
            hasLimits: true, lowerLimit: -0.75, upperLimit: 0.75, damping: 0.04, stiffness: 0.5, enabled: true);

        var undoSnap = editAsm.Copy();
        editAsm.UpdateConstraint(cst.Id, kind: BlockConstraint.Prismatic, axisX: 1, axisY: 0, axisZ: 0,
            hasLimits: true, lowerLimit: -0.01, upperLimit: 0.05, damping: 0.12, stiffness: 2.0, enabled: false);
        editAsm.ReverseConstraintAxis(cst.Id);
        if (cst.Kind != BlockConstraint.Prismatic || Math.Abs(cst.AxisX + 1.0) > 1e-9 ||
            !cst.HasLimits || Math.Abs(cst.UpperLimit - 0.05) > 1e-9 || Math.Abs(cst.Damping - 0.12) > 1e-9 ||
            Math.Abs(cst.Stiffness - 2.0) > 1e-9 || cst.Enabled)
            throw new Exception("UpdateConstraint / ReverseConstraintAxis did not persist expected fields.");

        // Save / Reopen parity
        var editFile = Path.Combine(Path.GetTempPath(), "ef-b2-joint-" + Guid.NewGuid().ToString("N") + ".efproj");
        try
        {
            var proj = Project.Create("B2.1 Joint Roundtrip");
            proj.Blocks = editAsm;
            ProjectStore.Save(editFile, proj);
            var reloaded = ProjectStore.Load(editFile);
            var rc = reloaded.Blocks.FindConstraint(cst.Id);
            if (rc == null || rc.Kind != BlockConstraint.Prismatic || Math.Abs(rc.AxisX + 1.0) > 1e-9 ||
                !rc.HasLimits || Math.Abs(rc.LowerLimit + 0.01) > 1e-9 || Math.Abs(rc.UpperLimit - 0.05) > 1e-9 ||
                Math.Abs(rc.Damping - 0.12) > 1e-9 || Math.Abs(rc.Stiffness - 2.0) > 1e-9 || rc.Enabled)
                throw new Exception("Constraint properties failed .efproj save/reopen roundtrip.");
        }
        finally
        {
            if (File.Exists(editFile)) File.Delete(editFile);
        }

        // Undo snapshot parity & remove
        var origCst = undoSnap.FindConstraint(cst.Id);
        if (origCst == null || origCst.Kind != BlockConstraint.Revolute || !origCst.Enabled || Math.Abs(origCst.AxisY - 1.0) > 1e-9)
            throw new Exception("Undo snapshot was unexpectedly mutated by constraint edits.");
        if (!editAsm.RemoveConstraint(cst.Id) || editAsm.Constraints.Count != 0)
            throw new Exception("RemoveConstraint must delete the target constraint.");

        // 2. B2.2: Pre-simulation assembly inspection checks (read-only)
        var cleanCar = BlockAssembly.DemoCar();
        var cleanJsonBefore = Json.ToString(cleanCar);
        var cleanInsp = cleanCar.InspectPreSimulation(true);
        if (Json.ToString(cleanCar) != cleanJsonBefore)
            throw new Exception("InspectPreSimulation must not mutate the assembly.");
        if (cleanInsp.FaceFixedConnectionCount <= 0 || cleanInsp.IndependentRigidBodyCount != 1 ||
            !cleanInsp.IsComInsideSupport || cleanInsp.ErrorCount != 0)
            throw new Exception("Clean DemoCar pre-simulation inspection failed baseline checks.");

        var issueAsm = cleanCar.Copy();
        // Add floating isolated block
        var floater = issueAsm.PlaceOnGrid("cube_alu", 18, 0, 8, 0);
        // Add duplicate constraints & over-constrained welded pair
        var structA = issueAsm.Instances.First(b => b.Type == "beam_2020");
        var structB = issueAsm.Instances.First(b => b.Type == "battery_3s");
        var dup1 = issueAsm.AddConstraint(BlockConstraint.Revolute, structA.Id, structB.Id, 0, 1, 0, "dup1");
        var dup2 = issueAsm.AddConstraint(BlockConstraint.Revolute, structA.Id, structB.Id, 0, 1, 0, "dup2");
        // Disconnect one wire to trigger actuator power warning
        if (issueAsm.Wires != null && issueAsm.Wires.Count > 0) issueAsm.Wires.RemoveAt(issueAsm.Wires.Count - 1);
        var issueInsp = issueAsm.InspectPreSimulation(true);
        if (!issueInsp.Issues.Any(i => i.Category == "floating_body" && i.BlockIds != null && i.BlockIds.Contains(floater.Id)))
            throw new Exception("Pre-simulation inspection must locate floating isolated rigid body.");
        if (!issueInsp.Issues.Any(i => i.Category == "duplicate_constraint" && i.ConstraintIds != null && i.ConstraintIds.Contains(dup1.Id) && i.ConstraintIds.Contains(dup2.Id)))
            throw new Exception("Pre-simulation inspection must locate duplicate constraints.");
        if (!issueInsp.Issues.Any(i => i.Category == "power_actuator"))
            throw new Exception("Pre-simulation inspection must locate unwired/faulty actuators.");

        // CoM outside support polygon test (cantilever with heavy ballast hanging off edge)
        var tipAsm = BlockAssembly.Create();
        tipAsm.PlaceOnGrid("cube_alu", 0, 0, 0, 0);
        tipAsm.Place("beam_2020", 0, 0, 1, 0);
        tipAsm.Place("ballast_500g", 4, 0, 2, 0);
        var tipInsp = tipAsm.InspectPreSimulation(true);
        if (tipInsp.IsComInsideSupport || !tipInsp.Issues.Any(i => i.Code == "com_outside_support"))
            throw new Exception("Pre-simulation inspection must warn when CoM projects outside support polygon.");

        if (!mjStatus.Available)
        {
            Console.WriteLine("PhaseB2Slice1 (Core B2.1/B2.2 checks; MuJoCo unavailable, physics regressions skipped): OK");
            return;
        }

        // 3. B2.1 Real MuJoCo Regression #1: Single Pendulum Free Swing
        var pend = BlockAssembly.Create();
        pend.PlaceOnGrid("plate_100", 0, 0, 0, 0);
        pend.Place("ballast_500g", 0, 0, 1, 0);
        pend.Place("ballast_500g", 3, 3, 1, 0);
        BlockInstance towerTop = null;
        for (int z = 1; z <= 6; z++)
            towerTop = pend.Place("cube_alu", 2, 2, z, 0);
        var pendArm = pend.Place("beam_2020", 3, 2, 6, 0);
        pend.AddConstraint(BlockConstraint.Revolute, towerTop.Id, pendArm.Id, 0, 1, 0, "pendulum_hinge",
            hasLimits: false, damping: 0.0005, stiffness: 0.0, enabled: true);

        var pendPlan = pend.CompilePlan("b2_pendulum");
        if (!pendPlan.MjcfXml.Contains("type=\"hinge\"") || !pendPlan.MjcfXml.Contains("axis=\"0 1 0\"") || pendPlan.Bodies.Count < 2)
            throw new Exception("Pendulum MJCF must compile explicit revolute joint and child body.");

        using (var sess = MuJoCoRuntime.CreateSession(pendPlan))
        {
            var armIdx = pendPlan.Bodies.FindIndex(b => b.Blocks.Any(x => x.Id == pendArm.Id));
            if (armIdx < 0) throw new Exception("Pendulum arm body not found in compiled plan.");
            var armSpec = pendPlan.Bodies[armIdx];
            var armSz = BlockAssembly.EffectiveSize(pendArm);
            var lx = (pendArm.X + armSz[0] * 0.5) * pend.GridMeters - armSpec.LocalOriginX;
            var ly = (pendArm.Y + armSz[1] * 0.5) * pend.GridMeters - armSpec.LocalOriginY;
            var lz = (pendArm.Z + armSz[2] * 0.5) * pend.GridMeters - armSpec.LocalOriginZ;
            Func<BodyPose, double[]> worldCom = p =>
            {
                double qw = p.Qw, qx = p.Qx, qy = p.Qy, qz = p.Qz;
                double tx = 2.0 * (qy * lz - qz * ly);
                double ty = 2.0 * (qz * lx - qx * lz);
                double tz = 2.0 * (qx * ly - qy * lx);
                return new[]
                {
                    p.X + lx + qw * tx + (qy * tz - qz * ty),
                    p.Y + ly + qw * ty + (qz * tx - qx * tz),
                    p.Z + lz + qw * tz + (qx * ty - qy * tx)
                };
            };

            var f0 = sess.Step(1, false);
            var c0 = worldCom(f0.Poses[armIdx]);
            double z0 = c0[2], minZ = z0, maxZ = z0;
            double prevX = c0[0];
            int reversals = 0;
            int lastDir = 0;
            for (int step = 0; step < 200; step++) // 200 * 8 * 0.002s = 3.2s
            {
                var fr = sess.Step(8, false);
                var p = fr.Poses[armIdx];
                if (!Circuit.Finite(p.X) || !Circuit.Finite(p.Y) || !Circuit.Finite(p.Z) || !Circuit.Finite(p.Qw))
                    throw new Exception("Pendulum simulation diverged to NaN/Inf.");
                var wc = worldCom(p);
                if (wc[2] < minZ) minZ = wc[2];
                if (wc[2] > maxZ) maxZ = wc[2];
                var dx = wc[0] - prevX;
                var dir = dx > 5e-4 ? 1 : (dx < -5e-4 ? -1 : lastDir);
                if (lastDir != 0 && dir != lastDir) reversals++;
                lastDir = dir;
                prevX = wc[0];
            }
            if ((z0 - minZ) < 0.035 || reversals < 2)
                throw new Exception("Single pendulum must swing freely under gravity and oscillate (drop=" +
                    (z0 - minZ).ToString("0.####", CultureInfo.InvariantCulture) + ", reversals=" + reversals + ").");
        }

        // 4. B2.1 Real MuJoCo Regression #2: Motorized Linear Stage Limits & Enable/Disable
        var stage = BlockAssembly.Create();
        var sBase = stage.PlaceOnGrid("plate_100", 0, 0, 0, 0);
        stage.Place("ballast_500g", 0, 0, 1, 0);
        var sBat = stage.Place("battery_3s", 0, 3, 1, 0);
        var sSw = stage.Place("switch_toggle", 3, 3, 1, 0);
        var sLin = stage.Place("linear_actuator", 1, 2, 1, 0);
        stage.Wire(sBat.Id, "+", sSw.Id, "IN");
        stage.Wire(sSw.Id, "OUT", sLin.Id, "M+");
        stage.Wire(sLin.Id, "M-", sBat.Id, "-");
        var slideCst = stage.AddConstraint(BlockConstraint.Prismatic, sBase.Id, sLin.Id, 1, 0, 0, "stage_slide",
            hasLimits: true, lowerLimit: -0.02, upperLimit: 0.04, damping: 0.08, stiffness: 0.0, enabled: true);

        var stagePlan = stage.CompilePlan("b2_linear_stage");
        if (!stagePlan.MjcfXml.Contains("type=\"slide\"") || !stagePlan.MjcfXml.Contains("range=\"-0.02 0.04\""))
            throw new Exception("Linear stage MJCF must compile prismatic limits.");

        Func<BodyPose, BodyPose, double> localRelX = (bPose, cPose) =>
        {
            double dx = cPose.X - bPose.X, dy = cPose.Y - bPose.Y, dz = cPose.Z - bPose.Z;
            // Rotate (dx, dy, dz) by Conjugate(bPose.Quat) = (qw, -qx, -qy, -qz)
            double qw = bPose.Qw, qx = -bPose.Qx, qy = -bPose.Qy, qz = -bPose.Qz;
            double tx = 2.0 * (qy * dz - qz * dy);
            double ty = 2.0 * (qz * dx - qx * dz);
            double tz = 2.0 * (qx * dy - qy * dx);
            return dx + qw * tx + (qy * tz - qz * ty);
        };

        using (var sess = MuJoCoRuntime.CreateSession(stagePlan))
        {
            var baseIdx = stagePlan.Bodies.FindIndex(b => b.Blocks.Any(x => x.Id == sBase.Id));
            var linIdx = stagePlan.Bodies.FindIndex(b => b.Blocks.Any(x => x.Id == sLin.Id));
            var f0 = sess.Step(1, false);
            var relX0 = localRelX(f0.Poses[baseIdx], f0.Poses[linIdx]);
            double maxRel = 0, minRel = 0, finalFwd = 0, finalRev = 0;
            for (int i = 0; i < 65; i++) // ~1.04s forward
            {
                var fr = sess.StepCoupled(stage, 0.5, 0.0, true, 8, false);
                var dx = localRelX(fr.Poses[baseIdx], fr.Poses[linIdx]) - relX0;
                if (dx > maxRel) maxRel = dx;
                finalFwd = dx;
            }
            for (int i = 0; i < 80; i++) // ~1.28s reverse
            {
                var fr = sess.StepCoupled(stage, -0.5, 0.0, true, 8, false);
                var dx = localRelX(fr.Poses[baseIdx], fr.Poses[linIdx]) - relX0;
                if (dx < minRel) minRel = dx;
                finalRev = dx;
            }
            if (finalFwd < 0.035 || finalFwd > 0.043 || maxRel > 0.048)
                throw new Exception("Linear stage must stop at upper limit +0.04 m (final=" + finalFwd.ToString("0.####", CultureInfo.InvariantCulture) + ", peak=" + maxRel.ToString("0.####", CultureInfo.InvariantCulture) + ").");
            if (finalRev > -0.015 || finalRev < -0.023 || minRel < -0.028)
                throw new Exception("Linear stage must stop at lower limit -0.02 m (final=" + finalRev.ToString("0.####", CultureInfo.InvariantCulture) + ", peak=" + minRel.ToString("0.####", CultureInfo.InvariantCulture) + ").");
        }

        // Disable prismatic joint and verify it locks in MuJoCo
        stage.SetConstraintEnabled(slideCst.Id, false);
        var lockedPlan = stage.CompilePlan("b2_linear_stage_locked");
        using (var sess = MuJoCoRuntime.CreateSession(lockedPlan))
        {
            var baseIdx = lockedPlan.Bodies.FindIndex(b => b.Blocks.Any(x => x.Id == sBase.Id));
            var linIdx = lockedPlan.Bodies.FindIndex(b => b.Blocks.Any(x => x.Id == sLin.Id));
            var f0 = sess.Step(1, false);
            var relX0 = localRelX(f0.Poses[baseIdx], f0.Poses[linIdx]);
            double maxAbsDelta = 0;
            for (int i = 0; i < 50; i++)
            {
                var fr = sess.StepCoupled(stage, 1.0, 0.0, true, 8, false);
                var adx = Math.Abs(localRelX(fr.Poses[baseIdx], fr.Poses[linIdx]) - relX0);
                if (adx > maxAbsDelta) maxAbsDelta = adx;
            }
            if (maxAbsDelta > 0.002)
                throw new Exception("Disabled prismatic constraint must lock linear stage (got delta " + maxAbsDelta.ToString("0.####", CultureInfo.InvariantCulture) + ").");
        }

        // 5. B2.1 Real MuJoCo Regression #3: Two-Servo Robotic Arm Linkage
        var arm = BlockAssembly.Create();
        var aBase = arm.PlaceOnGrid("plate_100", 0, 0, 0, 0);
        arm.Place("ballast_500g", 0, 0, 1, 0);
        arm.Place("ballast_500g", 3, 3, 1, 0);
        var aBat = arm.Place("battery_3s", 0, 3, 1, 0);
        var aSw = arm.Place("switch_toggle", 3, 0, 1, 0);
        var servo1 = arm.Place("hinge_servo", 2, 2, 1, 0);
        var link1 = arm.Place("beam_2020_short", 2, 2, 3, 0);
        var servo2 = arm.Place("hinge_servo", 4, 2, 4, 0);
        var link2 = arm.Place("beam_2020_short", 4, 2, 6, 0);
        arm.Wire(aBat.Id, "+", aSw.Id, "IN");
        arm.Wire(aSw.Id, "OUT", servo1.Id, "VCC");
        arm.Wire(aSw.Id, "OUT", servo2.Id, "VCC");
        arm.Wire(servo1.Id, "GND", aBat.Id, "-");
        arm.Wire(servo2.Id, "GND", aBat.Id, "-");
        arm.Inputs.Add(new BlockInput { BlockId = servo1.Id, Source = "throttle" });
        arm.Inputs.Add(new BlockInput { BlockId = servo2.Id, Source = "steer" });
        arm.AddConstraint(BlockConstraint.Revolute, aBase.Id, servo1.Id, 0, 1, 0, "shoulder_joint",
            hasLimits: true, lowerLimit: -0.6, upperLimit: 0.6, damping: 0.05, enabled: true);
        arm.AddConstraint(BlockConstraint.Revolute, link1.Id, servo2.Id, 0, 1, 0, "elbow_joint",
            hasLimits: true, lowerLimit: -0.8, upperLimit: 0.8, damping: 0.05, enabled: true);

        var armPlan = arm.CompilePlan("b2_two_servo_arm");
        if (armPlan.Actuators.Count != 2)
            throw new Exception("Two-servo arm must compile 2 independent servo actuators.");

        using (var sess = MuJoCoRuntime.CreateSession(armPlan))
        {
            var l1Idx = armPlan.Bodies.FindIndex(b => b.Blocks.Any(x => x.Id == link1.Id));
            var l2Idx = armPlan.Bodies.FindIndex(b => b.Blocks.Any(x => x.Id == link2.Id));
            if (l1Idx < 0 || l2Idx < 0) throw new Exception("Arm link bodies missing from compiled plan.");
            Func<int, BlockInstance, BodyPose, double[]> linkWorldCom = (bIdx, blk, p) =>
            {
                var sp = armPlan.Bodies[bIdx];
                var bsz = BlockAssembly.EffectiveSize(blk);
                var lx = (blk.X + bsz[0] * 0.5) * arm.GridMeters - sp.LocalOriginX;
                var ly = (blk.Y + bsz[1] * 0.5) * arm.GridMeters - sp.LocalOriginY;
                var lz = (blk.Z + bsz[2] * 0.5) * arm.GridMeters - sp.LocalOriginZ;
                double qw = p.Qw, qx = p.Qx, qy = p.Qy, qz = p.Qz;
                double tx = 2.0 * (qy * lz - qz * ly);
                double ty = 2.0 * (qz * lx - qx * lz);
                double tz = 2.0 * (qx * ly - qy * lx);
                return new[]
                {
                    p.X + lx + qw * tx + (qy * tz - qz * ty),
                    p.Y + ly + qw * ty + (qz * tx - qx * tz),
                    p.Z + lz + qw * tz + (qx * ty - qy * tx)
                };
            };

            var f0 = sess.Step(1, false);
            var c1_0 = linkWorldCom(l1Idx, link1, f0.Poses[l1Idx]);

            SimFrame fPhase1 = null;
            for (int i = 0; i < 50; i++)
                fPhase1 = sess.StepCoupled(arm, 0.8, 0.0, true, 8, false);
            var c1_1 = linkWorldCom(l1Idx, link1, fPhase1.Poses[l1Idx]);
            var c2_1 = linkWorldCom(l2Idx, link2, fPhase1.Poses[l2Idx]);
            var l1Move1 = Math.Sqrt(Math.Pow(c1_1[0] - c1_0[0], 2) + Math.Pow(c1_1[2] - c1_0[2], 2));

            SimFrame fPhase2 = null;
            for (int i = 0; i < 50; i++)
                fPhase2 = sess.StepCoupled(arm, 0.8, -0.8, true, 8, false);
            var c1_2 = linkWorldCom(l1Idx, link1, fPhase2.Poses[l1Idx]);
            var c2_2 = linkWorldCom(l2Idx, link2, fPhase2.Poses[l2Idx]);
            var rel1 = new[] { c2_1[0] - c1_1[0], c2_1[2] - c1_1[2] };
            var rel2 = new[] { c2_2[0] - c1_2[0], c2_2[2] - c1_2[2] };
            var elbowDelta = Math.Sqrt(Math.Pow(rel2[0] - rel1[0], 2) + Math.Pow(rel2[1] - rel1[1], 2));

            if (l1Move1 < 0.005 || elbowDelta < 0.005)
                throw new Exception("Two-servo arm joints must respond independently (l1Move=" +
                    l1Move1.ToString("0.####", CultureInfo.InvariantCulture) + ", elbowDelta=" +
                    elbowDelta.ToString("0.####", CultureInfo.InvariantCulture) + ").");
            foreach (var p in fPhase2.Poses)
                if (!Circuit.Finite(p.X) || !Circuit.Finite(p.Y) || !Circuit.Finite(p.Z) || p.Z < -0.02)
                    throw new Exception("Two-servo arm diverged or penetrated ground.");
        }

        // 6. B2.2 Real MuJoCo Stability Regressions: Multi-vehicle, Free-fall, Ramp/Step collision
        // 6a. Multi-vehicle same arena
        var car1 = BlockAssembly.DemoCar();
        var car2Proj = Project.Create("Car2");
        car2Proj.Blocks = BlockAssembly.DemoCar();
        string[] car2Ids;
        var multiCar = BlockTransform.ImportInto(car1, car2Proj, 0, 14, 0, out car2Ids);
        var multiInsp = multiCar.InspectPreSimulation(true);
        if (multiInsp.IndependentRigidBodyCount != 2)
            throw new Exception("Multi-vehicle assembly must report 2 independent rigid body systems.");
        var multiPlan = multiCar.CompilePlan("b2_multi_car");
        using (var sess = MuJoCoRuntime.CreateSession(multiPlan))
        {
            var c0 = multiPlan.Bodies.FindIndex(b => b.BodyName == "chassis_0");
            var c1 = multiPlan.Bodies.FindIndex(b => b.BodyName == "chassis_1");
            var f0 = sess.Step(1, false);
            SimFrame fEnd = f0;
            for (int i = 0; i < 65; i++)
                fEnd = sess.StepCoupled(multiCar, 0.8, 0.0, true, 8, false);
            var dx0 = fEnd.Poses[c0].X - f0.Poses[c0].X;
            var dx1 = fEnd.Poses[c1].X - f0.Poses[c1].X;
            var driftY0 = Math.Abs(fEnd.Poses[c0].Y - f0.Poses[c0].Y);
            var driftY1 = Math.Abs(fEnd.Poses[c1].Y - f0.Poses[c1].Y);
            if (dx0 < 0.05 || dx1 < 0.05 || driftY0 > 0.05 || driftY1 > 0.05)
                throw new Exception("Multi-vehicle same-arena simulation failed (dx0=" + dx0.ToString("0.###", CultureInfo.InvariantCulture) +
                    ", dx1=" + dx1.ToString("0.###", CultureInfo.InvariantCulture) + ", driftY0=" + driftY0.ToString("0.###", CultureInfo.InvariantCulture) +
                    ", driftY1=" + driftY1.ToString("0.###", CultureInfo.InvariantCulture) + ").");
        }

        // 6b. Free-fall collision stability
        var dropAsm = BlockAssembly.Create();
        dropAsm.PlaceOnGrid("plate_100", 0, 0, 0, 0);
        var highBlock = dropAsm.PlaceOnGrid("ballast_500g", 6, 0, 10, 0);
        var dropPlan = dropAsm.CompilePlan("b2_free_fall");
        using (var sess = MuJoCoRuntime.CreateSession(dropPlan))
        {
            var hiIdx = dropPlan.Bodies.FindIndex(b => b.Blocks.Any(x => x.Id == highBlock.Id));
            var hiSz = BlockAssembly.EffectiveSize(highBlock);
            var localGeomZ = (highBlock.Z + hiSz[2] * 0.5) * dropAsm.GridMeters;
            var f0 = sess.Step(1, false);
            var zStart = f0.Poses[hiIdx].Z + localGeomZ;
            SimFrame fEnd = f0;
            for (int i = 0; i < 60; i++)
                fEnd = sess.Step(8, false);
            var zEnd = fEnd.Poses[hiIdx].Z + localGeomZ;
            if (!Circuit.Finite(zEnd) || (zStart - zEnd) < 0.15 || zEnd < 0.005 || zEnd > 0.025)
                throw new Exception("Free-fall body must fall and settle stably on ground without tunneling (zStart=" +
                    zStart.ToString("0.###", CultureInfo.InvariantCulture) + ", zEnd=" + zEnd.ToString("0.###", CultureInfo.InvariantCulture) + ").");
        }

        // 6c. Ramp & Step collision stability
        var terrainCar = BlockAssembly.DemoCar();
        terrainCar.Environment = BlockEnvironment.FromPreset(BlockEnvironment.PresetBumpsSteps);
        var terrainPlan = terrainCar.CompilePlan("b2_ramp_step");
        using (var sess = MuJoCoRuntime.CreateSession(terrainPlan))
        {
            var f0 = sess.Step(1, false);
            SimFrame fEnd = f0;
            var maxContacts = 0;
            for (int i = 0; i < 125; i++) // 2.0s
            {
                fEnd = sess.StepCoupled(terrainCar, 0.9, 0.0, true, 8, false);
                if (fEnd.ContactCount > maxContacts) maxContacts = fEnd.ContactCount;
                foreach (var p in fEnd.Poses)
                    if (!Circuit.Finite(p.X) || !Circuit.Finite(p.Y) || !Circuit.Finite(p.Z) || p.Z < -0.02)
                        throw new Exception("Ramp/step collision diverged or tunneled below floor.");
            }
            var dx = fEnd.Poses[0].X - f0.Poses[0].X;
            if (dx < 0.15 || maxContacts == 0)
                throw new Exception("Ramp/step traversal failed (dx=" + dx.ToString("0.###", CultureInfo.InvariantCulture) + ", maxContacts=" + maxContacts + ").");
        }

        Console.WriteLine("PhaseB2Slice1 (B2.1 pendulum/linear-stage/two-servo-arm + B2.2 inspection/multi-car/free-fall/ramp-step): OK");
    }

    private static void VerifyPhaseB2Slice2(string examplesDir)
    {
        // 1. B2.4: Solid color validation + offline Assembly OBJ export (no Blender needed)
        var validColorSolid = new Solid { Shape = "box", Size = new[] { 0.04, 0.02, 0.02 }, Center = new[] { 0.0, 0.0, 0.0 }, Color = new[] { 0.2, 0.55, 0.85 } };
        var badColorSolid = new Solid { Shape = "box", Size = new[] { 0.04, 0.02, 0.02 }, Center = new[] { 0.0, 0.0, 0.0 }, Color = new[] { 1.5, 0.0, 0.0 } };
        ExpectInvalid(() => BlenderPlugin.Render(new[] { badColorSolid }, Path.GetTempPath(), System.Threading.CancellationToken.None), "Out-of-range Solid.Color");

        var objCar = BlockAssembly.DemoCar();
        var objText = BlenderPlugin.ExportAssemblyObj(objCar);
        if (!objText.Contains("v ") || !objText.Contains("f ") || !objText.Contains("o "))
            throw new Exception("ExportAssemblyObj must emit valid Wavefront OBJ vertices and faces offline.");

        // Optional Blender tri-view + color hint render test when Blender is installed
        if (BlenderPlugin.Find() != null)
        {
            var triParent = Path.Combine(Path.GetTempPath(), "ef-b24-triview-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(triParent);
            try
            {
                var outDir = BlenderPlugin.Render(new[]
                {
                    validColorSolid,
                    new Solid { Shape = "cylinder", Size = new[] { 0.02, 0.02, 0.03 }, Center = new[] { 0.0, 0.0, 0.025 }, Color = new[] { 0.85, 0.45, 0.15 } }
                }, triParent, System.Threading.CancellationToken.None, true);
                var triPath = Path.Combine(outDir, "preview_triview.png");
                if (!File.Exists(triPath) || new FileInfo(triPath).Length < 1000)
                    throw new Exception("Blender tri-view render must produce non-empty preview_triview.png.");
            }
            finally
            {
                if (Directory.Exists(triParent)) Directory.Delete(triParent, true);
            }
        }

        // 2. B3.1: Load and inspect all 3 engineering benchmark examples (from examples/ if present, else built)
        Project climberProj = null, liftProj = null, armProj = null;
        if (!string.IsNullOrEmpty(examplesDir))
        {
            var f1 = Path.Combine(examplesDir, "bench-climber.efproj");
            var f2 = Path.Combine(examplesDir, "bench-lift.efproj");
            var f3 = Path.Combine(examplesDir, "bench-arm.efproj");
            if (File.Exists(f1)) climberProj = ProjectStore.Load(f1);
            if (File.Exists(f2)) liftProj = ProjectStore.Load(f2);
            if (File.Exists(f3)) armProj = ProjectStore.Load(f3);
        }
        if (climberProj == null) climberProj = EngineeringBenchmarks.CreateBenchClimber();
        if (liftProj == null) liftProj = EngineeringBenchmarks.CreateBenchLift();
        if (armProj == null) armProj = EngineeringBenchmarks.CreateBenchArm();

        foreach (var bp in new[] { climberProj, liftProj, armProj })
        {
            var insp = bp.Blocks.InspectPreSimulation(true);
            if (!insp.IsReadyToSimulate || insp.ErrorCount != 0)
                throw new Exception("Benchmark " + bp.Name + " failed pre-simulation inspection (errors=" + insp.ErrorCount + ").");
        }

        var mjStatus = MuJoCoRuntime.Probe();
        if (!mjStatus.Available)
        {
            Console.WriteLine("PhaseB2Slice2 (B2.4 OBJ/color + B3.1 inspection; MuJoCo unavailable, physics skipped): OK");
            return;
        }

        // 3. B2.3 + B3.1: Run real MuJoCo + electrical evaluation on all 3 benchmarks and verify RunMetricsSnapshot comparison
        // 3a. Climber benchmark (12-deg slope + bump + 500g payload, displacement >= 0.6 m, minBusVolts >= 9.0 V)
        var climberFrames = new System.Collections.Generic.List<SimFrame>();
        var climberPlan = climberProj.Blocks.CompilePlan("bench_climber");
        using (var sess = MuJoCoRuntime.CreateSession(climberPlan))
        {
            climberFrames.Add(sess.Step(1, false));
            for (int i = 0; i < 125; i++) // 2.0s
                climberFrames.Add(sess.StepCoupled(climberProj.Blocks, 1.0, 0.0, true, 8, false));
        }
        var climberMetrics = RunMetricsSnapshot.FromFrames(climberProj.Blocks, climberFrames, climberProj.Name);
        var climberEval = EngineeringBenchmarks.Evaluate(EngineeringBenchmarks.ClimberKey, climberMetrics);
        if (climberEval == null || !climberEval.Passed)
            throw new Exception("Climber benchmark failed: " + (climberEval != null ? climberEval.Summary : "null"));

        // Verify B2.3 before/after comparison formatting against a heavier variant
        var heavyClimber = climberProj.Blocks.Copy();
        heavyClimber.Place("ballast_500g", 2, 3, 3, 0);
        var heavyFrames = new System.Collections.Generic.List<SimFrame>();
        using (var sess = MuJoCoRuntime.CreateSession(heavyClimber.CompilePlan("bench_climber_heavy")))
        {
            heavyFrames.Add(sess.Step(1, false));
            for (int i = 0; i < 65; i++)
                heavyFrames.Add(sess.StepCoupled(heavyClimber, 1.0, 0.0, true, 8, false));
        }
        var heavyMetrics = RunMetricsSnapshot.FromFrames(heavyClimber, heavyFrames, "heavy");
        var cmpText = RunMetricsSnapshot.FormatComparison(heavyMetrics, climberMetrics);
        if (!cmpText.Contains("本次 vs 上次") || heavyMetrics.TotalMassKg <= climberMetrics.TotalMassKg)
            throw new Exception("RunMetricsSnapshot comparison must reflect mass/metric deltas.");

        // 3b. Lift benchmark (500g payload, lift >= 0.05 m in 2s, CoM inside support)
        var liftFrames = new System.Collections.Generic.List<SimFrame>();
        var liftPlan = liftProj.Blocks.CompilePlan("bench_lift");
        using (var sess = MuJoCoRuntime.CreateSession(liftPlan))
        {
            liftFrames.Add(sess.Step(1, false));
            for (int i = 0; i < 125; i++) // 2.0s
                liftFrames.Add(sess.StepCoupled(liftProj.Blocks, 0.6, 0.0, true, 8, false));
        }
        var liftMetrics = RunMetricsSnapshot.FromFrames(liftProj.Blocks, liftFrames, liftProj.Name);
        var liftEval = EngineeringBenchmarks.Evaluate(EngineeringBenchmarks.LiftKey, liftMetrics);
        if (liftEval == null || !liftEval.Passed)
            throw new Exception("Lift benchmark failed: " + (liftEval != null ? liftEval.Summary : "null"));

        // 3c. Arm benchmark (two-stage servo arm, coordinated motion, stable base)
        var armFrames = new System.Collections.Generic.List<SimFrame>();
        var armPlan = armProj.Blocks.CompilePlan("bench_arm");
        using (var sess = MuJoCoRuntime.CreateSession(armPlan))
        {
            armFrames.Add(sess.Step(1, false));
            for (int i = 0; i < 50; i++)
                armFrames.Add(sess.StepCoupled(armProj.Blocks, 0.8, 0.0, true, 8, false));
            for (int i = 0; i < 50; i++)
                armFrames.Add(sess.StepCoupled(armProj.Blocks, 0.8, -0.8, true, 8, false));
        }
        var armMetrics = RunMetricsSnapshot.FromFrames(armProj.Blocks, armFrames, armProj.Name);
        var armEval = EngineeringBenchmarks.Evaluate(EngineeringBenchmarks.ArmKey, armMetrics);
        if (armEval == null || !armEval.Passed)
            throw new Exception("Arm benchmark failed: " + (armEval != null ? armEval.Summary : "null"));

        Console.WriteLine("PhaseB2Slice2 (B2.3 run-compare + B2.4 OBJ/color/triview + B3.1 climber/lift/arm benchmarks): OK");
    }

    private static void VerifyDeliverabilityAndBenchmarks(ISolver solver, string examplesDir)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ef_p0_verify_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. Half-wave rectifier automated waveform regression (real ngspice)
            if (string.IsNullOrEmpty(examplesDir))
                throw new Exception("Examples directory is required for rectifier waveform regression.");
            var rectifierPath = Path.Combine(examplesDir, "rectifier-scope.efproj");
            if (!File.Exists(rectifierPath))
                throw new Exception("Missing rectifier example: " + rectifierPath);
            var rectifier = ProjectStore.Load(rectifierPath);
            var rectSim = solver.Run(rectifier, "tran");
            if (rectSim == null || rectSim.Time == null || rectSim.Time.Count < 400)
                throw new Exception("Rectifier transient simulation returned too few points.");
            var vinSig = rectSim.Signals.FirstOrDefault(s => string.Equals(s.Name, "v(vin)", StringComparison.OrdinalIgnoreCase));
            var voutSig = rectSim.Signals.FirstOrDefault(s => string.Equals(s.Name, "v(out)", StringComparison.OrdinalIgnoreCase));
            if (vinSig == null || voutSig == null)
                throw new Exception("Rectifier simulation must expose v(vin) and v(out).");
            var vinPeak = vinSig.Values.Max();
            var vinMin = vinSig.Values.Min();
            var voutPeak = voutSig.Values.Max();
            var voutMin = voutSig.Values.Min();
            if (Math.Abs(vinPeak - 5.0) > 0.05 || Math.Abs(vinMin + 5.0) > 0.05)
                throw new Exception("Rectifier input 50 Hz sine must swing ~±5 V, got [" + vinMin + ", " + vinPeak + "].");
            if (voutPeak < 4.15 || voutPeak > 4.45 || voutMin < -0.05)
                throw new Exception("Rectifier output peak expected ~4.315 V with negative half blocked, got [" + voutMin + ", " + voutPeak + "].");

            // 2. CSV + sidecar measurement notes compatibility & reproducibility (Divider OP + Rectifier TRAN)
            var divider = Samples.Create(Samples.Divider);
            var divSim = solver.Run(divider, "op");
            var divCsv = Path.Combine(tempDir, "divider.csv");
            var divNotes = MeasurementExport.WriteCsvWithNotes(divCsv, divSim, divSim.Signals,
                new MeasurementExportMetadata { Project = divider, SourceLabel = "Verify-OP" });
            var divCsvLines = File.ReadAllLines(divCsv);
            if (divCsvLines.Length < 2 || divCsvLines[0].TrimStart('\uFEFF') != "signal,value,unit")
                throw new Exception("OP CSV header must stay compatible: signal,value,unit");
            if (!File.Exists(divNotes))
                throw new Exception("OP CSV export must generate companion .notes.txt.");
            var divNotesText = File.ReadAllText(divNotes);
            if (!divNotesText.Contains("ngspice") || !divNotesText.Contains("schemaVersion=2") ||
                !divNotesText.Contains("[激励源]") || !divNotesText.Contains("电路参考地: 0 (GND)") ||
                !divNotesText.Contains("[警告与模型说明]") || !divNotesText.Contains("2.5"))
                throw new Exception("OP measurement notes missing required solver/schema/source/reference/summary fields.");

            var rectCsv = Path.Combine(tempDir, "rectifier.csv");
            var rectNotes = MeasurementExport.WriteCsvWithNotes(rectCsv, rectSim, new Signal[] { vinSig, voutSig },
                new MeasurementExportMetadata { Project = rectifier, SourceLabel = "Verify-Rectifier", ReferenceSummary = "CH1: v(vin) − v(0)；CH2: v(out) − v(0)" });
            var rectCsvLines = File.ReadAllLines(rectCsv);
            if (rectCsvLines.Length < 400 || !rectCsvLines[0].TrimStart('\uFEFF').StartsWith("time_s,v(vin)_V,v(out)_V", StringComparison.OrdinalIgnoreCase))
                throw new Exception("TRAN CSV header must stay compatible.");
            var rectNotesText = File.ReadAllText(rectNotes);
            if (!rectNotesText.Contains("50 Hz") || !rectNotesText.Contains("CH1: v(vin) − v(0)") || !rectNotesText.Contains("ngspice"))
                throw new Exception("Rectifier measurement notes missing excitation frequency or reference description.");

            // 3. RC low-pass (1 kOhm, 1 uF) AC sweep numerical verification + AC CSV/notes compatibility
            var rc = Project.Create("RC Lowpass 1k 1uF");
            rc.Add(Circuit.Voltage, "in", "0", 1.0);
            rc.Add(Circuit.Resistor, "in", "out", 1000.0);
            rc.Add(Circuit.Capacitor, "out", "0", 1e-6);
            rc.AcSweep = new AcSweep { Source = "V1", Spacing = "dec", Points = 40, StartHz = 10, StopHz = 10000 };
            rc.PreferredAnalysis = "ac";
            var acSim = solver.Run(rc, "ac");
            var acOut = acSim.Signals.FirstOrDefault(s => string.Equals(s.Name, "v(out)", StringComparison.OrdinalIgnoreCase));
            if (acOut == null || acOut.Real == null || acOut.Imaginary == null || acSim.FrequencyHz == null)
                throw new Exception("RC AC sweep must return complex v(out) and frequencyHz.");
            var targetFc = 1.0 / (2.0 * Math.PI * 1000.0 * 1e-6); // 159.1549 Hz
            var bestIdx = 0;
            var bestDiff = double.MaxValue;
            for (var i = 0; i < acSim.FrequencyHz.Count; i++)
            {
                var d = Math.Abs(acSim.FrequencyHz[i] - targetFc);
                if (d < bestDiff) { bestDiff = d; bestIdx = i; }
            }
            var magDbAtFc = 20.0 * Math.Log10(Math.Max(acOut.Values[bestIdx], 1e-30));
            var phaseDegAtFc = Math.Atan2(acOut.Imaginary[bestIdx], acOut.Real[bestIdx]) * 180.0 / Math.PI;
            if (Math.Abs(magDbAtFc - (-3.0103)) > 0.25 || Math.Abs(phaseDegAtFc - (-45.0)) > 2.0)
                throw new Exception("RC low-pass at ~159.15 Hz expected ~-3.01 dBV / -45 deg, got " +
                    magDbAtFc.ToString("F2", CultureInfo.InvariantCulture) + " dBV / " + phaseDegAtFc.ToString("F2", CultureInfo.InvariantCulture) + " deg.");
            var acCsv = Path.Combine(tempDir, "rc-bode.csv");
            var acNotes = MeasurementExport.WriteCsvWithNotes(acCsv, acSim, new Signal[] { acOut },
                new MeasurementExportMetadata { Project = rc, SourceLabel = "Verify-AC" });
            var acHeader = File.ReadAllLines(acCsv)[0].TrimStart('\uFEFF');
            if (!acHeader.Contains("frequency_Hz") || !acHeader.Contains("v(out)_dBV") || !acHeader.Contains("v(out)_deg"))
                throw new Exception("AC CSV header must include frequency_Hz, dBV, and deg columns: " + acHeader);
            if (!File.Exists(acNotes) || !File.ReadAllText(acNotes).Contains("ac (交流扫频)"))
                throw new Exception("AC measurement notes missing AC sweep metadata.");

            // 4. Persistent benchmark ID & rule version: survive rename/save/reopen, never false-match ordinary projects
            var climber = ProjectStore.Load(Path.Combine(examplesDir, "bench-climber.efproj"));
            var lift = ProjectStore.Load(Path.Combine(examplesDir, "bench-lift.efproj"));
            var arm = ProjectStore.Load(Path.Combine(examplesDir, "bench-arm.efproj"));
            if (EngineeringBenchmarks.ResolveBenchmarkKey(climber) != EngineeringBenchmarks.ClimberKey ||
                EngineeringBenchmarks.ResolveBenchmarkKey(lift) != EngineeringBenchmarks.LiftKey ||
                EngineeringBenchmarks.ResolveBenchmarkKey(arm) != EngineeringBenchmarks.ArmKey)
                throw new Exception("Saved benchmark examples must carry persistent benchmarkKey metadata.");
            if (EngineeringBenchmarks.ResolveRuleVersion(climber) != EngineeringBenchmarks.CurrentRuleVersion)
                throw new Exception("Saved benchmark examples must carry benchmarkRuleVersion.");

            climber.Name = "用户自定义重命名小车_2026";
            var renamedPath = Path.Combine(tempDir, "renamed-car.efproj");
            ProjectStore.Save(renamedPath, climber);
            var reloadedClimber = ProjectStore.Load(renamedPath);
            if (EngineeringBenchmarks.ResolveBenchmarkKey(reloadedClimber) != EngineeringBenchmarks.ClimberKey ||
                EngineeringBenchmarks.ResolveRuleVersion(reloadedClimber) != EngineeringBenchmarks.CurrentRuleVersion)
                throw new Exception("Renamed benchmark project lost benchmarkKey or ruleVersion after save/reopen.");
            var samplePassMetrics = new RunMetricsSnapshot { MaxDisplacementMeters = 0.72, MinBusVolts = 9.8, Diverged = false, TippedOver = false };
            var renamedEval = EngineeringBenchmarks.Evaluate(reloadedClimber, samplePassMetrics);
            if (renamedEval == null || !renamedEval.Passed || renamedEval.RuleVersion != EngineeringBenchmarks.CurrentRuleVersion)
                throw new Exception("Renamed benchmark evaluation must remain identical.");

            var ordinary = Project.Create("差速驱动爬坡试验台 (bench-climber) 普通练习");
            ordinary.Add(Circuit.Voltage, "vin", "0", 5);
            ordinary.Add(Circuit.Resistor, "vin", "0", 100);
            var ordinaryPath = Path.Combine(tempDir, "ordinary-similar-name.efproj");
            ProjectStore.Save(ordinaryPath, ordinary);
            var reloadedOrdinary = ProjectStore.Load(ordinaryPath);
            if (EngineeringBenchmarks.ResolveBenchmarkKey(reloadedOrdinary) != null ||
                EngineeringBenchmarks.Evaluate(reloadedOrdinary, samplePassMetrics) != null)
                throw new Exception("Ordinary project with benchmark-like name must NOT be misclassified as a benchmark.");

            Console.WriteLine("Deliverability & Benchmarks P0 (rectifier waveform, CSV+notes, RC AC -3dB/-45deg, persistent benchmarkKey): OK");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); }
            catch (IOException) { }
        }
    }

    private static void VerifyP0SandboxAndClosedLoop(ISolver solver)
    {
        var mjStatus = MuJoCoRuntime.Probe();
        if (!mjStatus.Available)
        {
            Console.WriteLine("P0 Sandbox & ClosedLoop: SKIPPED (MuJoCo unavailable)");
            return;
        }

        // 1. P0.2: Multi-assembly independent electrical networks + custom named control channels + per-domain power control
        var dual = BlockAssembly.DemoCar();
        var carAIds = new HashSet<string>(dual.Instances.Select(b => b.Id), StringComparer.OrdinalIgnoreCase);
        var carABat = dual.Instances.First(b => b.Type == "battery_3s");
        DriveController.SetPowerChannel(dual, carABat.Id, "power_carA");
        foreach (var w in dual.Instances.Where(b => b.Type == "wheel_65"))
            DriveController.SetChannel(dual, w.Id, "carA_drive");

        // Place a completely independent second vehicle shifted +30 grid units in Y (+0.60 m)
        var carBTemplate = BlockAssembly.DemoCar();
        var idMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in carBTemplate.Instances)
        {
            var placed = dual.PlaceOnGrid(b.Type, b.X, b.Y + 30, b.Z, b.Orient);
            placed.Label = "CarB_" + b.Type;
            idMap[b.Id] = placed.Id;
        }
        foreach (var w in carBTemplate.Wires)
            dual.Wire(idMap[w.FromBlockId], w.FromTerminal, idMap[w.ToBlockId], w.ToTerminal);
        var carBBat = dual.Instances.First(b => !carAIds.Contains(b.Id) && b.Type == "battery_3s");
        DriveController.SetPowerChannel(dual, carBBat.Id, "power_carB");
        foreach (var w in dual.Instances.Where(b => !carAIds.Contains(b.Id) && b.Type == "wheel_65"))
            DriveController.SetChannel(dual, w.Id, "carB_drive");

        var chList = DriveController.ListChannels(dual);
        if (!chList.Contains("carA_drive") || !chList.Contains("carB_drive"))
            throw new Exception("P0.2 Custom control channels were not recorded.");

        var dualRun1 = MuJoCoSession.RunCoupledScenario(dual, 0.8, 0.0, 0.0, true, null,
            new Dictionary<string, double> { { "carA_drive", 1.0 }, { "carB_drive", 0.0 } });
        if (dualRun1.Domains == null || dualRun1.Domains.Count != 2)
            throw new Exception("P0.2 Multi-assembly scene must expose 2 independent electrical domains, got " +
                (dualRun1.Domains == null ? 0 : dualRun1.Domains.Count));
        var bodyA1 = dualRun1.BodyFinalPositions.First(p => p.BlockIds.Contains(carABat.Id));
        var bodyB1 = dualRun1.BodyFinalPositions.First(p => p.BlockIds.Contains(carBBat.Id));
        if ((bodyA1.FinalX - bodyA1.InitialX) < 0.12 || Math.Abs(bodyB1.FinalX - bodyB1.InitialX) > 0.03)
            throw new Exception("P0.2 Independent custom channel isolation failed: dxA=" +
                (bodyA1.FinalX - bodyA1.InitialX) + ", dxB=" + (bodyB1.FinalX - bodyB1.InitialX));

        // Cut power_carA while driving carB_drive = 1.0
        var dualRun2 = MuJoCoSession.RunCoupledScenario(dual, 0.8, 0.0, 0.0, true, null,
            new Dictionary<string, double> { { "carA_drive", 1.0 }, { "carB_drive", 1.0 } },
            new Dictionary<string, bool> { { "power_carA", false }, { "power_carB", true } });
        var bodyA2 = dualRun2.BodyFinalPositions.First(p => p.BlockIds.Contains(carABat.Id));
        var bodyB2 = dualRun2.BodyFinalPositions.First(p => p.BlockIds.Contains(carBBat.Id));
        var domA2 = dualRun2.Domains.First(d => string.Equals(d.SourceBlockId, carABat.Id, StringComparison.OrdinalIgnoreCase));
        var domB2 = dualRun2.Domains.First(d => string.Equals(d.SourceBlockId, carBBat.Id, StringComparison.OrdinalIgnoreCase));
        if (domA2.BusVolts > 1e-6 || domB2.BusVolts < 7.0 || Math.Abs(bodyA2.FinalX - bodyA2.InitialX) > 0.03 || (bodyB2.FinalX - bodyB2.InitialX) < 0.12)
            throw new Exception("P0.2 Independent domain power override failed: VbusA=" + domA2.BusVolts + ", VbusB=" + domB2.BusVolts +
                ", dxA=" + (bodyA2.FinalX - bodyA2.InitialX) + ", dxB=" + (bodyB2.FinalX - bodyB2.InitialX));

        // 2. P0.3a: Overcurrent fuse_breaker tripping under stall/high load
        var fuseCar = BlockAssembly.DemoCar();
        fuseCar.Wires.Clear();
        var fBat = fuseCar.Instances.First(b => b.Type == "battery_3s");
        var fSw = fuseCar.Instances.First(b => b.Type == "switch_toggle");
        var fWheels = fuseCar.Instances.Where(b => b.Type == "wheel_65").ToList();
        var fuse = fuseCar.Place("fuse_breaker", 4, 2, 2);
        fuse.Params = new Dictionary<string, double> { { "ratedCurrentAmps", 1.2 }, { "tripTimeSeconds", 0.025 }, { "resistanceOhm", 0.05 } };
        fuseCar.Wire(fBat.Id, "+", fSw.Id, "IN");
        fuseCar.Wire(fSw.Id, "OUT", fuse.Id, "IN");
        foreach (var w in fWheels)
        {
            fuseCar.Wire(fuse.Id, "OUT", w.Id, "M+");
            fuseCar.Wire(w.Id, "M-", fBat.Id, "-");
        }
        var fuseRun = MuJoCoSession.RunCoupledScenario(fuseCar, 0.5, 1.0, 0.0, true, null);
        if (fuseRun.TrippedFuses == null || !fuseRun.TrippedFuses.Contains(fuse.Id) || fuseRun.FinalCurrentAmps > 1e-4)
            throw new Exception("P0.3a Overcurrent fuse must trip under stall/inrush current and cut current to 0 A, got finalI=" + fuseRun.FinalCurrentAmps);
        var fuseElec = BlockCircuitSync.SolveElectrical(fuseCar, solver);
        if (!fuseElec.Solved) throw new Exception("P0.3a Fuse circuit 2D ngspice sync failed: " + fuseElec.Error);

        // 3. P0.3b: 3D distance sensor -> H-bridge autonomous reverse closed loop (zero human input!)
        var hCar = BlockAssembly.DemoCar();
        hCar.Wires.Clear();
        var hBat = hCar.Instances.First(b => b.Type == "battery_3s");
        var hSw = hCar.Instances.First(b => b.Type == "switch_toggle");
        var hWheels = hCar.Instances.Where(b => b.Type == "wheel_65").ToList();
        var hBridge = hCar.Place("driver_hbridge", 1, 1, 3);
        hBridge.Params = new Dictionary<string, double> { { "rdsOnOhm", 0.12 }, { "triggerMode", 1.0 } }; // 1 = reverse on IN2 trigger
        var distSensor = hCar.Place("sensor_distance", 5, 1, 1);
        distSensor.Params = new Dictionary<string, double> { { "rangeMeters", 0.50 }, { "triggerDistanceM", 0.20 } };
        hCar.Wire(hBat.Id, "+", hSw.Id, "IN");
        hCar.Wire(hSw.Id, "OUT", hBridge.Id, "VM");
        hCar.Wire(hBridge.Id, "GND", hBat.Id, "-");
        hCar.Wire(hSw.Id, "OUT", distSensor.Id, "VCC");
        hCar.Wire(distSensor.Id, "GND", hBat.Id, "-");
        hCar.Wire(distSensor.Id, "OUT", hBridge.Id, "IN2");
        foreach (var w in hWheels)
        {
            hCar.Wire(hBridge.Id, "OUT1", w.Id, "M+");
            hCar.Wire(hBridge.Id, "OUT2", w.Id, "M-");
        }
        hCar.Environment = BlockEnvironment.Default();
        hCar.Environment.Obstacles.Add(new TerrainObstacle
        {
            Id = "front_wall", Kind = "box", X = 0.42, Y = 0.04, LengthX = 0.04, WidthY = 0.60, HeightZ = 0.25
        });
        var hPlan = hCar.CompilePlan("hbridge_dist_closed_loop");
        double hPeakX = double.MinValue;
        double hFinalX = 0;
        bool hSensorFired = false;
        using (var hSess = MuJoCoRuntime.CreateSession(hPlan))
        {
            for (var k = 0; k < 120; k++)
            {
                var fr = hSess.StepCoupled(hCar, 1.0, 0.0, true, 8, false);
                if (fr.Poses[0].X > hPeakX) hPeakX = fr.Poses[0].X;
                hFinalX = fr.Poses[0].X;
                if (fr.Sensors != null && fr.Sensors.Any(s => s.BlockType == "sensor_distance" && s.Triggered))
                    hSensorFired = true;
            }
        }
        if (!hSensorFired || hPeakX >= 0.36 || hFinalX >= hPeakX - 0.015)
            throw new Exception("P0.3b Distance->H-Bridge autonomous reverse failed: fired=" + hSensorFired +
                ", peakX=" + hPeakX + ", finalX=" + hFinalX);

        // 4. P0.3c: MOSFET gate cutoff driven by distance sensor (invertGate=1 -> cuts motor before wall)
        var mCar = BlockAssembly.DemoCar();
        mCar.Wires.Clear();
        var mBat = mCar.Instances.First(b => b.Type == "battery_3s");
        var mSw = mCar.Instances.First(b => b.Type == "switch_toggle");
        var mWheels = mCar.Instances.Where(b => b.Type == "wheel_65").ToList();
        var mosfet = mCar.Place("power_mosfet", 4, 2, 2);
        mosfet.Params = new Dictionary<string, double> { { "rdsOnOhm", 0.06 }, { "vgsThresholdV", 2.0 }, { "invertGate", 1.0 } };
        var mDist = mCar.Place("sensor_distance", 5, 1, 1);
        mDist.Params = new Dictionary<string, double> { { "rangeMeters", 0.50 }, { "triggerDistanceM", 0.22 } };
        mCar.Wire(mBat.Id, "+", mSw.Id, "IN");
        mCar.Wire(mSw.Id, "OUT", mosfet.Id, "D");
        mCar.Wire(mSw.Id, "OUT", mDist.Id, "VCC");
        mCar.Wire(mDist.Id, "GND", mBat.Id, "-");
        mCar.Wire(mDist.Id, "OUT", mosfet.Id, "G");
        foreach (var w in mWheels)
        {
            mCar.Wire(mosfet.Id, "S", w.Id, "M+");
            mCar.Wire(w.Id, "M-", mBat.Id, "-");
        }
        mCar.Environment = BlockEnvironment.Default();
        mCar.Environment.Obstacles.Add(new TerrainObstacle
        {
            Id = "mosfet_wall", Kind = "box", X = 0.36, Y = 0.04, LengthX = 0.04, WidthY = 0.60, HeightZ = 0.25
        });
        var mRun = MuJoCoSession.RunCoupledScenario(mCar, 1.2, 1.0, 0.0, true, null);
        if (mRun.FinalCurrentAmps > 1e-4 || mRun.FinalX >= 0.32)
            throw new Exception("P0.3c Distance->MOSFET cutoff failed: finalI=" + mRun.FinalCurrentAmps + ", finalX=" + mRun.FinalX);

        // 5. P0.4: Unified 2D/3D actuator contract parity
        var unified2D = DcBrushedActuatorModel.Standard2DMotor(Circuit.DcMotor, MotorModel.DefaultDamping);
        var stall2D = unified2D.EvaluateInstantaneous(12.0, 0.0);
        Near(stall2D.ArmatureCurrentAmps, 3.0, 1e-9, "P0.4 Unified 2D motor stall current (A)");
        Near(stall2D.ElectromagneticTorqueNm, 0.075, 1e-9, "P0.4 Unified 2D motor stall torque (N m)");

        // 6. P0.5: Trajectory prediction with oriented collision envelope & truncation
        var trajCar = BlockAssembly.DemoCar();
        trajCar.Environment = BlockEnvironment.Default();
        trajCar.Environment.Obstacles.Add(new TerrainObstacle
        {
            Id = "pred_wall", Kind = "box", X = 0.32, Y = 0.04, LengthX = 0.03, WidthY = 0.50, HeightZ = 0.20
        });
        var predBlocked = TrajectoryPredictor.Predict(trajCar, 2.0, 1.0, 0.0, true);
        if (!predBlocked.CollisionDetected || predBlocked.FirstCollisionIndex < 0 ||
            predBlocked.Samples.Any(s => s.FootprintCornersXY == null || s.FootprintCornersXY.Length != 4))
            throw new Exception("P0.5 TrajectoryPredictor must detect envelope collision and compute 4-corner footprints.");
        trajCar.Environment.Obstacles.Clear();
        var predClear = TrajectoryPredictor.Predict(trajCar, 2.0, 1.0, 0.0, true);
        if (predClear.CollisionDetected)
            throw new Exception("P0.5 TrajectoryPredictor reported false collision on empty arena.");

        Console.WriteLine("P0 Sandbox & ClosedLoop (multi-assembly channels, fuse trip, distance->H-bridge reverse, MOSFET cutoff, unified actuator, trajectory envelope): OK");

        // 7. P1: Simulation-driven SandboxOptimizer clears tall wall & steep slope autonomously
        var optWallCar = BlockAssembly.DemoCar();
        optWallCar.Environment = BlockEnvironment.Default();
        optWallCar.Environment.Obstacles.Add(new TerrainObstacle
        {
            Id = "opt_wall", Kind = "box", X = 0.42, Y = 0.04, LengthX = 0.04, WidthY = 0.60, HeightZ = 0.25
        });
        var optWall = SandboxOptimizer.OptimizeForArena(optWallCar, "面对前方挡墙实现闭环避障", solver, 5);
        if (!optWall.Passed || optWall.Iterations.Count < 2)
            throw new Exception("P1 SandboxOptimizer must iteratively clear wall obstacle, got: " + optWall.Summary);

        // 8. P1: KiCad 9 (version 20250114) schematic export & S-expr / ERC static schema validation
        var kicadTmp = Path.Combine(Path.GetTempPath(), "ef_kicad9_" + Guid.NewGuid().ToString("N") + ".kicad_sch");
        try
        {
            var divProj = Samples.Create(Samples.Divider);
            new KiCadFormat().Save(kicadTmp, divProj);
            var schText = File.ReadAllText(kicadTmp, System.Text.Encoding.UTF8);
            var kIssues = KiCadFormat.ValidateKiCad9SchemaAndErc(schText);
            if (kIssues.Length > 0)
                throw new Exception("P1 KiCad 9 schema/ERC validation failed: " + string.Join("; ", kIssues));
            if (!schText.Contains("\"power:GND\""))
                throw new Exception("P1 KiCad 9 export must emit proper power:GND symbols for node 0.");
        }
        finally { if (File.Exists(kicadTmp)) File.Delete(kicadTmp); }

        Console.WriteLine("P1 Iterative SandboxOptimizer + KiCad 9 schema/ERC validation: OK");
    }

    private static void VerifyLibNgspiceAndControlLayer(SpiceSolver solver)
    {
        // 1. MiniJson & CsvReader self-test (verifies zero Framework-only dependency replacements)
        var jsonRound = MiniJson.Serialize(new Dictionary<string, object>
        {
            { "name", "ElectroForge 中文 \"test\"\nline2" },
            { "nums", new object[] { 1, 2.5, -3 } },
            { "flag", true },
            { "empty", null }
        });
        var parsedObj = MiniJson.DeserializeObject(jsonRound) as Dictionary<string, object>;
        if (parsedObj == null || !Equals(parsedObj["flag"], true) || parsedObj["empty"] != null ||
            !(parsedObj["nums"] is object[]) || ((object[])parsedObj["nums"]).Length != 3 ||
            !((string)parsedObj["name"]).Contains("中文"))
            throw new Exception("MiniJson round-trip failed.");
        var csvRows = CsvReader.Read(new StringReader("a,b,c\n\"hello, world\",\"quote \"\"ok\"\"\",42\n"));
        if (csvRows.Count != 2 || csvRows[1].Fields[0] != "hello, world" || csvRows[1].Fields[1] != "quote \"ok\"" || csvRows[1].Fields[2] != "42")
            throw new Exception("CsvReader RFC-4180 parse failed.");

        // 2. libngspice (in-process ngspice.dll) vs subprocess (ngspice_con.exe) numerical parity
        var bin = SpiceSolver.Find();
        var dll = NativeNgspiceRuntime.FindDll(bin);
        if (!string.IsNullOrEmpty(dll) && !string.IsNullOrEmpty(bin) && bin.EndsWith("ngspice_con.exe", StringComparison.OrdinalIgnoreCase))
        {
            var dllSolver = new SpiceSolver(bin, true);
            var subSolver = new SpiceSolver(bin, false);
            var div = Samples.Create(Samples.Divider);
            var rc = Samples.Create(Samples.Rc);
            var opDll = dllSolver.Run(div, "op");
            var opSub = subSolver.Run(div, "op");
            Near(Signal(opDll, "v(out)").Values[0], Signal(opSub, "v(out)").Values[0], 1e-12, "libngspice vs exe OP v(out) parity");
            Near(Signal(opDll, "i(v1)").Values[0], Signal(opSub, "i(v1)").Values[0], 1e-12, "libngspice vs exe OP i(v1) parity");

            var trDll = dllSolver.Run(rc, "tran");
            var trSub = subSolver.Run(rc, "tran");
            Near(Sample(trDll, "v(out)", 0.001), Sample(trSub, "v(out)", 0.001), 1e-9, "libngspice vs exe TRAN v(out)@1ms parity");

            var acDll = dllSolver.Run(rc, "ac");
            var acSub = subSolver.Run(rc, "ac");
            if (acDll.FrequencyHz.Count != acSub.FrequencyHz.Count)
                throw new Exception("libngspice vs exe AC point count mismatch.");
            Near(Signal(acDll, "v(out)").Values[acDll.FrequencyHz.Count / 2],
                Signal(acSub, "v(out)").Values[acSub.FrequencyHz.Count / 2], 1e-10, "libngspice vs exe AC mid-band parity");
            if (opDll.Solver.IndexOf("libngspice", StringComparison.OrdinalIgnoreCase) < 0)
                throw new Exception("Expected in-process libngspice solver tag, got: " + opDll.Solver);
        }

        // 3. ControlScriptEngine validation & FSM execution check
        string scriptErr;
        if (!ControlScriptEngine.Validate("state = in1 > 2.5 ? 1 : state; out = state > 0 ? 0 : 5; out2 = state > 0 ? 5 : 0", out scriptErr))
            throw new Exception("Valid FSM script rejected: " + scriptErr);
        if (ControlScriptEngine.Validate("badvar = 123", out scriptErr))
            throw new Exception("Invalid target variable must be rejected by ControlScriptEngine.");

        if (!MuJoCoRuntime.Probe().Available) return;

        // 4. PWM -> power_mosfet -> wheel_65 duty-cycle speed modulation in real MuJoCo 4.1.0
        Func<double, double> runPwmCar = (duty) =>
        {
            var a = BlockAssembly.DemoCar();
            a.Wires.Clear();
            var bat = a.Instances.First(b => b.Type == "battery_3s");
            var sw = a.Instances.First(b => b.Type == "switch_toggle");
            var wheels = a.Instances.Where(b => b.Type == "wheel_65").ToList();
            var mos = a.Place("power_mosfet", 4, 1, 2);
            var pwm = a.Place("ctrl_pwm", 4, 2, 2);
            pwm.Params = new Dictionary<string, double> { { "frequencyHz", 200.0 }, { "dutyCycle", duty }, { "highV", 5.0 } };
            a.Wire(bat.Id, "+", sw.Id, "IN");
            a.Wire(sw.Id, "OUT", mos.Id, "D");
            a.Wire(pwm.Id, "OUT", mos.Id, "G");
            foreach (var w in wheels) { a.Wire(mos.Id, "S", w.Id, "M+"); a.Wire(w.Id, "M-", bat.Id, "-"); }
            var rep = MuJoCoSession.RunCoupledScenario(a, 0.8, 1.0, 0.0, true, null);
            return rep.FinalX;
        };
        var xLowDuty = runPwmCar(0.25);
        var xHighDuty = runPwmCar(0.90);
        if (xHighDuty <= xLowDuty + 0.08 || xLowDuty <= 0.02)
            throw new Exception("PWM duty modulation failed: x(25%)=" + xLowDuty.ToString("0.000", CultureInfo.InvariantCulture) + " m, x(90%)=" + xHighDuty.ToString("0.000", CultureInfo.InvariantCulture) + " m");

        // 5. sensor_distance -> ctrl_pid -> driver_hbridge -> wheel_65 smooth closed-loop wall approach
        {
            var a = BlockAssembly.DemoCar();
            a.Wires.Clear();
            var bat = a.Instances.First(b => b.Type == "battery_3s");
            var sw = a.Instances.First(b => b.Type == "switch_toggle");
            var wheels = a.Instances.Where(b => b.Type == "wheel_65").ToList();
            var hb = a.Place("driver_hbridge", 1, 1, 3);
            var dist = a.Place("sensor_distance", 5, 1, 1);
            dist.Params = new Dictionary<string, double> { { "rangeMeters", 0.60 }, { "triggerDistanceM", 0.14 } };
            var pid = a.Place("ctrl_pid", 3, 3, 2);
            // Distance sensor outputs higher V when closer (0..1.2 V analog, 5 V when <= 0.14 m);
            // invertError=0 with setpoint=1.0 drives forward when far (pv < 1.0 -> positive out) and reverses when close (pv > 1.0 -> negative out).
            pid.Params = new Dictionary<string, double>
            {
                { "kp", 3.0 }, { "ki", 0.2 }, { "kd", 0.05 },
                { "setpoint", 1.0 }, { "outMin", -5.0 }, { "outMax", 5.0 }
            };
            a.Wire(bat.Id, "+", sw.Id, "IN");
            a.Wire(sw.Id, "OUT", hb.Id, "VM");
            a.Wire(hb.Id, "GND", bat.Id, "-");
            a.Wire(sw.Id, "OUT", dist.Id, "VCC");
            a.Wire(dist.Id, "GND", bat.Id, "-");
            a.Wire(dist.Id, "OUT", pid.Id, "PV");
            a.Wire(pid.Id, "OUT", hb.Id, "IN1");
            foreach (var w in wheels) { a.Wire(hb.Id, "OUT1", w.Id, "M+"); a.Wire(hb.Id, "OUT2", w.Id, "M-"); }
            a.Environment = BlockEnvironment.Default();
            a.Environment.Obstacles.Add(new TerrainObstacle { Id = "pid_wall", Kind = "box", X = 0.45, Y = 0.04, LengthX = 0.04, WidthY = 0.60, HeightZ = 0.22 });
            var rep = MuJoCoSession.RunCoupledScenario(a, 1.4, 0.0, 0.0, true, null);
            if (rep.HasNaNOrDivergence || rep.FinalX <= 0.05 || rep.FinalX >= 0.42)
                throw new Exception("PID closed-loop wall regulation failed: finalX=" + rep.FinalX.ToString("0.000", CultureInfo.InvariantCulture) + " m");
        }

        // 6. ctrl_script FSM (sensor_distance -> ctrl_script -> driver_hbridge): latch reverse upon approaching wall
        {
            var a = BlockAssembly.DemoCar();
            a.Wires.Clear();
            var bat = a.Instances.First(b => b.Type == "battery_3s");
            var sw = a.Instances.First(b => b.Type == "switch_toggle");
            var wheels = a.Instances.Where(b => b.Type == "wheel_65").ToList();
            var hb = a.Place("driver_hbridge", 1, 1, 3);
            var dist = a.Place("sensor_distance", 5, 1, 1);
            dist.Params = new Dictionary<string, double> { { "rangeMeters", 0.50 }, { "triggerDistanceM", 0.18 } };
            var scr = a.Place("ctrl_script", 3, 3, 2);
            scr.Params = new Dictionary<string, double> { { "analogMode", 1.0 } };
            scr.Script = "state = in1 > 2.5 ? 1 : state; out = state > 0 ? 0 : 5; out2 = state > 0 ? 5 : 0";
            a.Wire(bat.Id, "+", sw.Id, "IN");
            a.Wire(sw.Id, "OUT", hb.Id, "VM");
            a.Wire(hb.Id, "GND", bat.Id, "-");
            a.Wire(sw.Id, "OUT", dist.Id, "VCC");
            a.Wire(dist.Id, "GND", bat.Id, "-");
            a.Wire(dist.Id, "OUT", scr.Id, "IN1");
            a.Wire(scr.Id, "OUT", hb.Id, "IN1");
            a.Wire(scr.Id, "OUT2", hb.Id, "IN2");
            foreach (var w in wheels) { a.Wire(hb.Id, "OUT1", w.Id, "M+"); a.Wire(hb.Id, "OUT2", w.Id, "M-"); }
            a.Environment = BlockEnvironment.Default();
            a.Environment.Obstacles.Add(new TerrainObstacle { Id = "fsm_wall", Kind = "box", X = 0.42, Y = 0.04, LengthX = 0.04, WidthY = 0.60, HeightZ = 0.22 });
            var plan = a.CompilePlan("verify_fsm");
            double peakX = 0.0, endX = 0.0;
            using (var sess = MuJoCoRuntime.CreateSession(plan))
            {
                for (var s = 0; s < 100; s++)
                {
                    var fr = sess.StepCoupled(a, 0.0, 0.0, true, 8, false);
                    var cx = fr.Poses[0].X;
                    if (cx > peakX) peakX = cx;
                    endX = cx;
                }
            }
            if (peakX < 0.08 || endX >= peakX - 0.02)
                throw new Exception("ctrl_script FSM failed to trigger reverse: peakX=" + peakX.ToString("0.000", CultureInfo.InvariantCulture) + " m, endX=" + endX.ToString("0.000", CultureInfo.InvariantCulture) + " m");
        }

        // 7. ctrl_pwm -> stepper_motor rising-edge deterministic stepping in real MuJoCo 4.1.0
        {
            var a = BlockAssembly.Create();
            a.Place("plate_100", 0, 0, 0);
            var bat = a.Place("battery_3s", 0, 0, 1);
            var sw = a.Place("switch_toggle", 3, 0, 1);
            var pwm = a.Place("ctrl_pwm", 4, 0, 1);
            pwm.Params = new Dictionary<string, double> { { "frequencyHz", 25.0 }, { "dutyCycle", 0.5 }, { "highV", 5.0 } };
            var stp = a.Place("stepper_motor", 2, 2, 1);
            stp.Params = new Dictionary<string, double> { { "stepAngleDeg", 15.0 } };
            a.Wire(bat.Id, "+", sw.Id, "IN");
            a.Wire(sw.Id, "OUT", stp.Id, "VCC");
            a.Wire(stp.Id, "GND", bat.Id, "-");
            a.Wire(pwm.Id, "OUT", stp.Id, "STEP");

            var plan = a.CompilePlan("verify_stepper");
            double stepperAngle = 0.0;
            using (var sess = MuJoCoRuntime.CreateSession(plan))
            {
                for (var s = 0; s < 50; s++)
                    sess.StepCoupled(a, 0.0, 0.0, true, 8, false); // 0.8 s at 25 Hz -> ~20 pulses * 15 deg = ~300 deg (~5.23 rad)
                stepperAngle = sess.GetStepperAngleRad(stp.Id);
            }
            var deg = stepperAngle * 180.0 / Math.PI;
            if (deg < 240.0 || deg > 360.0)
                throw new Exception("Stepper motor angle out of expected 25 Hz * 0.8 s * 15 deg window: " + deg.ToString("0.0", CultureInfo.InvariantCulture) + " deg");
            Console.WriteLine("Control Layer (libngspice parity + PWM duty x=" + xLowDuty.ToString("0.00", CultureInfo.InvariantCulture) + "->" + xHighDuty.ToString("0.00", CultureInfo.InvariantCulture) +
                "m + PID wall-hold + Script FSM reverse + Stepper=" + deg.ToString("0.0", CultureInfo.InvariantCulture) + " deg): OK");
        }
    }
}
