using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class CourseCaseInfo
    {
        [DataMember(Name = "key")] public string Key { get; internal set; }
        [DataMember(Name = "number")] public int Number { get; internal set; }
        [DataMember(Name = "title")] public string Title { get; internal set; }
        [DataMember(Name = "analysis")] public string Analysis { get; internal set; }
        [DataMember(Name = "theorySummary")] public string TheorySummary { get; internal set; }
        [DataMember(Name = "instructions")] public string Instructions { get; internal set; }
    }

    [DataContract]
    public sealed class CourseMetricCheck
    {
        [DataMember(Name = "metric")] public string Metric { get; internal set; }
        [DataMember(Name = "unit")] public string Unit { get; internal set; }
        [DataMember(Name = "formula")] public string Formula { get; internal set; }
        [DataMember(Name = "expected")] public double Expected { get; internal set; }
        [DataMember(Name = "actual")] public double Actual { get; internal set; }
        [DataMember(Name = "absoluteError")] public double AbsoluteError { get; internal set; }
        [DataMember(Name = "relativeErrorPercent")] public double? RelativeErrorPercent { get; internal set; }
        [DataMember(Name = "tolerance")] public double Tolerance { get; internal set; }
        [DataMember(Name = "passed")] public bool Passed { get; internal set; }
    }

    [DataContract]
    public sealed class CourseVerificationReport
    {
        [DataMember(Name = "key")] public string Key { get; internal set; }
        [DataMember(Name = "number")] public int Number { get; internal set; }
        [DataMember(Name = "title")] public string Title { get; internal set; }
        [DataMember(Name = "analysis")] public string Analysis { get; internal set; }
        [DataMember(Name = "solver")] public string Solver { get; internal set; }
        [DataMember(Name = "passed")] public bool Passed { get; internal set; }
        [DataMember(Name = "checks")] public List<CourseMetricCheck> Checks { get; internal set; }
    }

    /// <summary>
    /// Ten standard Chinese university Circuits course (《电路》) acceptance cases.
    /// Every case produces an editable Project with clean 2D coordinates, theoretical formulas,
    /// and automated real-ngspice numerical error comparison.
    /// </summary>
    public static class CourseCases
    {
        public const string KclKvl = "kcl-kvl";
        public const string Thevenin = "thevenin";
        public const string RcTransient = "rc-transient";
        public const string RlTransient = "rl-transient";
        public const string RlcResonance = "rlc-resonance";
        public const string AcSteady = "ac-steady";
        public const string ThreePhaseY = "three-phase-y";
        public const string ThreePhaseDelta = "three-phase-delta";
        public const string ThreePhaseUnbalanced = "three-phase-unbalanced";
        public const string PowerFactor = "power-factor";

        public static readonly CourseCaseInfo[] All =
        {
            new CourseCaseInfo
            {
                Key = KclKvl, Number = 1, Title = "实验 1：基尔霍夫定律验证（KCL 与 KVL）", Analysis = "op",
                TheorySummary = "V1=12 V, V2=4 V, R1=1 kΩ, R2=2 kΩ, R3=2 kΩ。节点电压 Va=7.0 V；I1=5.0 mA，I2=-1.5 mA，I3=3.5 mA，满足 KCL (I1+I2=I3) 与 KVL (U_R1+U_R3=V1)。",
                Instructions = "按 F5 运行直流工作点，查看节点 va 电压及 R1/R2/R3 电流，验证 ΣI=0 与 ΣU=0。"
            },
            new CourseCaseInfo
            {
                Key = Thevenin, Number = 2, Title = "实验 2：叠加定理与戴维南定理验证", Analysis = "op",
                TheorySummary = "V1=12 V, V2=4 V, R1=1 kΩ, R2=2 kΩ 构成有源二端网络，开路电压 Uoc=28/3≈9.3333 V，等效电阻 Req=666.67 Ω；接 RL=1 kΩ 时 Uout=5.6 V（V1 单独 4.8 V + V2 单独 0.8 V）。",
                Instructions = "运行直流工作点读出 v(out)=5.6 V；将 V2 或 V1 改为 0 V 可分别验证叠加分量 4.8 V 与 0.8 V。"
            },
            new CourseCaseInfo
            {
                Key = RcTransient, Number = 3, Title = "实验 3：RC 一阶暂态响应", Analysis = "tran",
                TheorySummary = "5 V 阶跃激励，R1=1 kΩ，C1=1 µF，时间常数 τ=RC=1 ms。t=1 ms 时 uC=5(1−e⁻¹)=3.16060 V，t=5 ms 时 uC=4.96631 V。",
                Instructions = "按 F5 运行瞬态分析（5 ms），在波形图或示波器游标处读取 t=1 ms 与 t=5 ms 的 v(out)。"
            },
            new CourseCaseInfo
            {
                Key = RlTransient, Number = 4, Title = "实验 4：RL 一阶暂态响应", Analysis = "tran",
                TheorySummary = "5 V 阶跃激励，R1=100 Ω，L1=0.1 H，时间常数 τ=L/R=1 ms。t=1 ms 时 iL=0.05(1−e⁻¹)=31.606 mA，uL=5e⁻¹=1.83940 V。",
                Instructions = "按 F5 运行瞬态分析（5 ms），读取 t=1 ms 的电感电流 i(l1) 与电感电压 v(out)。"
            },
            new CourseCaseInfo
            {
                Key = RlcResonance, Number = 5, Title = "实验 5：RLC 二阶响应与串联谐振", Analysis = "tran",
                TheorySummary = "10 Vpk / 1 kHz 正弦激励，R1=100 Ω，L1=10 mH，C1=2.53303 µF，谐振频率 f0=1/(2π√LC)=1000 Hz。谐振时 Irms=70.71 mA，P=0.50 W，PF=1.0，QL+QC=0。",
                Instructions = "按 F5 运行瞬态或打开「工具 → 交流功率与相量图…」，验证谐振电流、功率因数=1 及 UL/UC 等幅反相。"
            },
            new CourseCaseInfo
            {
                Key = AcSteady, Number = 6, Title = "实验 6：正弦稳态交流电路（RL 阻抗与相量）", Analysis = "tran",
                TheorySummary = "10 Vpk / 50 Hz（Urms=7.071 V），R1=100 Ω，L1=0.31831 H（XL=100 Ω）。|Z|=141.42 Ω，Irms=50.0 mA，UR=UL=5.0 Vrms，电流滞后电压 45°，PF=0.7071。",
                Instructions = "打开「工具 → 交流功率与相量图…」，观察 UR、UL、Us 构成直角电压三角形及电流滞后 45°。"
            },
            new CourseCaseInfo
            {
                Key = ThreePhaseY, Number = 7, Title = "实验 7：对称三相星形（Y）连接", Analysis = "tran",
                TheorySummary = "50 Hz 对称三相电源 Up_pk=12 V（Up_rms=8.4853 V，UL_rms=√3·Up=14.6969 V），三相对称负载 100 Ω。Ip=IL=84.85 mA，总有功功率 P=3·Up²/R=2.16 W。",
                Instructions = "运行瞬态并打开「工具 → 交流功率与相量图…」，检查三相 0°/−120°/+120° 对称相量与总功率 2.16 W。"
            },
            new CourseCaseInfo
            {
                Key = ThreePhaseDelta, Number = 8, Title = "实验 8：对称三相三角形（Δ）连接", Analysis = "tran",
                TheorySummary = "50 Hz 对称三相电源 Up_pk=12 V，三角形负载 100 Ω 接于线电压 UL_rms=14.6969 V。单相功率 2.16 W，总有功功率 P=6.48 W（为同阻抗星形接法的 3 倍）。",
                Instructions = "运行瞬态并打开「工具 → 交流功率与相量图…」，对比星形与三角形接法的功率 3 倍关系。"
            },
            new CourseCaseInfo
            {
                Key = ThreePhaseUnbalanced, Number = 9, Title = "实验 9：不对称三相负载与中性点位移", Analysis = "tran",
                TheorySummary = "50 Hz 对称三相电源 Up_pk=12 V，不对称无中线星形负载 RA=100 Ω、RB=200 Ω、RC=400 Ω。中性点位移电压 UN'N_rms = Up_rms / √7 = 3.2071 V。",
                Instructions = "运行瞬态测量节点 neutral 相对参考地有效值（约 3.207 V），观察无中线时三相负载电压严重不对称。"
            },
            new CourseCaseInfo
            {
                Key = PowerFactor, Number = 10, Title = "实验 10：感性负载功率与功率因数补偿", Analysis = "tran",
                TheorySummary = "50 Hz / 10 Vpk 电源驱动感性支路（R1=100 Ω + L1=0.31831 H，原 PF=0.707），并联补偿电容 C1=15.9155 µF（XC=200 Ω）后无功完全抵消，电源视在功率由 0.3536 VA 降至 0.2500 VA，PF 提升至 1.000。",
                Instructions = "打开「工具 → 交流功率与相量图…」，查看 C1 发出 −0.25 var 抵消 L1 吸收的 +0.25 var，总功率因数接近 1.0。"
            }
        };

        public static CourseCaseInfo Find(string key)
        {
            return All.FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
        }

        public static Project Create(string key)
        {
            var info = Find(key);
            if (info == null) throw new ArgumentException("未知课程案例：" + key);
            var project = Project.Create(info.Title);
            project.PreferredAnalysis = info.Analysis;
            switch (info.Key)
            {
                case KclKvl:
                    Place(project.Add(Circuit.Voltage, "v1", "0", 12), 112, 160, 1);
                    Place(project.Add(Circuit.Resistor, "v1", "va", 1000), 240, 112, 0);
                    Place(project.Add(Circuit.Resistor, "va", "0", 2000), 368, 160, 1);
                    Place(project.Add(Circuit.Resistor, "v2", "va", 2000), 496, 112, 2);
                    Place(project.Add(Circuit.Voltage, "v2", "0", 4), 624, 160, 1);
                    break;
                case Thevenin:
                    Place(project.Add(Circuit.Voltage, "v1", "0", 12), 112, 160, 1);
                    Place(project.Add(Circuit.Resistor, "v1", "out", 1000), 240, 112, 0);
                    Place(project.Add(Circuit.Resistor, "v2", "out", 2000), 496, 112, 2);
                    Place(project.Add(Circuit.Voltage, "v2", "0", 4), 624, 160, 1);
                    Place(project.Add(Circuit.Resistor, "out", "0", 1000), 368, 160, 1);
                    break;
                case RcTransient:
                    project.Stop = 0.005;
                    project.Step = 1e-5;
                    Place(project.Add(Circuit.Pulse, "vin", "0", 5), 112, 160, 1);
                    Place(project.Add(Circuit.Resistor, "vin", "out", 1000), 256, 112, 0);
                    Place(project.Add(Circuit.Capacitor, "out", "0", 1e-6), 400, 160, 1);
                    break;
                case RlTransient:
                    project.Stop = 0.005;
                    project.Step = 1e-5;
                    Place(project.Add(Circuit.Pulse, "vin", "0", 5), 112, 160, 1);
                    Place(project.Add(Circuit.Resistor, "vin", "out", 100), 256, 112, 0);
                    Place(project.Add(Circuit.Inductor, "out", "0", 0.1), 400, 160, 1);
                    break;
                case RlcResonance:
                    project.Stop = 0.010;
                    project.Step = 5e-6;
                    var vRes = Place(project.Add(Circuit.Sine, "vin", "0", 10), 112, 160, 1);
                    vRes.FrequencyHz = 1000;
                    Place(project.Add(Circuit.Resistor, "vin", "n1", 100), 240, 112, 0);
                    Place(project.Add(Circuit.Inductor, "n1", "n2", 0.01), 400, 112, 0);
                    Place(project.Add(Circuit.Capacitor, "n2", "0", 1.0 / (4 * Math.PI * Math.PI * 1000 * 1000 * 0.01)), 528, 160, 1);
                    break;
                case AcSteady:
                    project.Stop = 0.12;
                    project.Step = 5e-5;
                    var vAc = Place(project.Add(Circuit.Sine, "vin", "0", 10), 112, 160, 1);
                    vAc.FrequencyHz = 50;
                    Place(project.Add(Circuit.Resistor, "vin", "mid", 100), 256, 112, 0);
                    Place(project.Add(Circuit.Inductor, "mid", "0", 100.0 / (2 * Math.PI * 50)), 400, 160, 1);
                    break;
                case ThreePhaseY:
                    project.Stop = 0.06;
                    project.Step = 5e-5;
                    var yNets = new[] { "phase_a", "phase_b", "phase_c" };
                    var yPhases = new[] { 0.0, -120.0, 120.0 };
                    for (var i = 0; i < 3; i++)
                    {
                        var rowY = 112 + i * 128;
                        var src = Place(project.Add(Circuit.Sine, yNets[i], "0", 12), 160, rowY, 2);
                        src.FrequencyHz = 50;
                        src.PhaseDegrees = yPhases[i];
                        Place(project.Add(Circuit.Resistor, yNets[i], "0", 100), 400, rowY, 0);
                    }
                    break;
                case ThreePhaseDelta:
                    project.Stop = 0.06;
                    project.Step = 5e-5;
                    var dPhases = new[] { 0.0, -120.0, 120.0 };
                    var dNets = new[] { "phase_a", "phase_b", "phase_c" };
                    for (var i = 0; i < 3; i++)
                    {
                        var src = Place(project.Add(Circuit.Sine, dNets[i], "0", 12), 160, 112 + i * 128, 2);
                        src.FrequencyHz = 50;
                        src.PhaseDegrees = dPhases[i];
                    }
                    Place(project.Add(Circuit.Resistor, "phase_a", "phase_b", 100), 384, 176, 1);
                    Place(project.Add(Circuit.Resistor, "phase_b", "phase_c", 100), 384, 304, 1);
                    Place(project.Add(Circuit.Resistor, "phase_c", "phase_a", 100), 544, 240, 3);
                    break;
                case ThreePhaseUnbalanced:
                    project.Stop = 0.06;
                    project.Step = 5e-5;
                    var uPhases = new[] { 0.0, -120.0, 120.0 };
                    var uNets = new[] { "phase_a", "phase_b", "phase_c" };
                    var uLoads = new[] { 100.0, 200.0, 400.0 };
                    for (var i = 0; i < 3; i++)
                    {
                        var rowY = 112 + i * 128;
                        var src = Place(project.Add(Circuit.Sine, uNets[i], "0", 12), 160, rowY, 2);
                        src.FrequencyHz = 50;
                        src.PhaseDegrees = uPhases[i];
                        Place(project.Add(Circuit.Resistor, uNets[i], "neutral", uLoads[i]), 400, rowY, 0);
                    }
                    break;
                case PowerFactor:
                    project.Stop = 0.12;
                    project.Step = 5e-5;
                    var vPf = Place(project.Add(Circuit.Sine, "vin", "0", 10), 112, 160, 1);
                    vPf.FrequencyHz = 50;
                    Place(project.Add(Circuit.Capacitor, "vin", "0", 1.0 / (2 * Math.PI * 50 * 200)), 288, 160, 1);
                    Place(project.Add(Circuit.Resistor, "vin", "mid", 100), 432, 112, 0);
                    Place(project.Add(Circuit.Inductor, "mid", "0", 100.0 / (2 * Math.PI * 50)), 576, 160, 1);
                    break;
            }
            return project;
        }

        public static CourseVerificationReport Verify(string key, ISolver solver)
        {
            var info = Find(key);
            if (info == null) throw new ArgumentException("未知课程案例：" + key);
            var project = Create(key);
            var checks = new List<CourseMetricCheck>();
            string solverName = null;

            switch (info.Key)
            {
                case KclKvl:
                {
                    var op = solver.Run(project, "op");
                    solverName = op.Solver;
                    var va = SimulationProbes.Voltage(op, "va").Values[0];
                    var i1 = SimulationProbes.Current(op, project.Parts[1]).Values[0];
                    var i2 = SimulationProbes.Current(op, project.Parts[3]).Values[0];
                    var i3 = SimulationProbes.Current(op, project.Parts[2]).Values[0];
                    checks.Add(Check("节点电压 Va", "V", "Va = (V1/R1 + V2/R2)/(1/R1 + 1/R2 + 1/R3)", 7.0, va, 1e-6));
                    checks.Add(Check("支路电流 I1", "A", "I1 = (V1 - Va)/R1", 0.005, i1, 1e-8));
                    checks.Add(Check("支路电流 I2", "A", "I2 = (V2 - Va)/R2", -0.0015, i2, 1e-8));
                    checks.Add(Check("KCL 残差 I1 + I2 - I3", "A", "I1 + I2 - I3 = 0", 0.0, i1 + i2 - i3, 1e-9));
                    break;
                }
                case Thevenin:
                {
                    var op = solver.Run(project, "op");
                    solverName = op.Solver;
                    var vOut = SimulationProbes.Voltage(op, "out").Values[0];
                    checks.Add(Check("总输出电压 Uout", "V", "Uoc * RL / (Req + RL) = (28/3)*(1000/(2000/3+1000))", 5.6, vOut, 1e-6));
                    var onlyV1 = ProjectStore.Copy(project);
                    onlyV1.Parts.Single(p => p.Designator == "V2").Value = 0;
                    var vOut1 = SimulationProbes.Voltage(solver.Run(onlyV1, "op"), "out").Values[0];
                    var onlyV2 = ProjectStore.Copy(project);
                    onlyV2.Parts.Single(p => p.Designator == "V1").Value = 0;
                    var vOut2 = SimulationProbes.Voltage(solver.Run(onlyV2, "op"), "out").Values[0];
                    checks.Add(Check("V1 单独作用分量", "V", "12 * (R2||RL)/(R1 + R2||RL)", 4.8, vOut1, 1e-6));
                    checks.Add(Check("V2 单独作用分量", "V", "4 * (R1||RL)/(R2 + R1||RL)", 0.8, vOut2, 1e-6));
                    checks.Add(Check("叠加和校验", "V", "Uout1 + Uout2 = Uout", vOut, vOut1 + vOut2, 1e-6));

                    var openCircuit = ProjectStore.Copy(project);
                    openCircuit.Parts.RemoveAll(p => p.Designator == "R3");
                    var uoc = SimulationProbes.Voltage(solver.Run(openCircuit, "op"), "out").Values[0];
                    checks.Add(Check("戴维南开路电压 Uoc", "V", "(V1/R1 + V2/R2) / (1/R1 + 1/R2) = 28/3", 28.0 / 3.0, uoc, 1e-6));

                    var shortCircuit = ProjectStore.Copy(project);
                    shortCircuit.Parts.RemoveAll(p => p.Designator == "R3");
                    var ammeter = shortCircuit.Add(Circuit.Voltage, "out", "0", 0);
                    var isc = SimulationProbes.Current(solver.Run(shortCircuit, "op"), ammeter).Values[0];
                    checks.Add(Check("戴维南短路电流 Isc", "A", "V1/R1 + V2/R2", 0.014, isc, 1e-8));
                    var req = uoc / isc;
                    checks.Add(Check("戴维南等效电阻 Req", "Ω", "Uoc / Isc = R1 || R2 = 2000/3", 2000.0 / 3.0, req, 1e-4));

                    var equivalent = Project.Create("Thevenin equivalent");
                    equivalent.Add(Circuit.Voltage, "oc", "0", uoc);
                    equivalent.Add(Circuit.Resistor, "oc", "out", req);
                    equivalent.Add(Circuit.Resistor, "out", "0", 1000);
                    var vEq = SimulationProbes.Voltage(solver.Run(equivalent, "op"), "out").Values[0];
                    checks.Add(Check("戴维南等效电路输出 Uout_eq", "V", "Uoc * RL / (Req + RL)", 5.6, vEq, 1e-6));
                    break;
                }
                case RcTransient:
                {
                    var tran = solver.Run(project, "tran");
                    solverName = tran.Solver;
                    var uTau = SimulationProbes.ReadValue(tran, SimulationProbes.Voltage(tran, "out"), 0.001);
                    var u5Tau = SimulationProbes.ReadValue(tran, SimulationProbes.Voltage(tran, "out"), 0.005);
                    checks.Add(Check("uC(τ = 1 ms)", "V", "5 * (1 - exp(-1))", 5 * (1 - Math.Exp(-1)), uTau, 0.01));
                    checks.Add(Check("uC(5τ = 5 ms)", "V", "5 * (1 - exp(-5))", 5 * (1 - Math.Exp(-5)), u5Tau, 0.01));
                    break;
                }
                case RlTransient:
                {
                    var tran = solver.Run(project, "tran");
                    solverName = tran.Solver;
                    var iTau = SimulationProbes.ReadValue(tran, SimulationProbes.Current(tran, project.Parts[2]), 0.001);
                    var uLTau = SimulationProbes.ReadValue(tran, SimulationProbes.Voltage(tran, "out"), 0.001);
                    checks.Add(Check("iL(τ = 1 ms)", "A", "(5/100) * (1 - exp(-1))", 0.05 * (1 - Math.Exp(-1)), iTau, 2e-4));
                    checks.Add(Check("uL(τ = 1 ms)", "V", "5 * exp(-1)", 5 * Math.Exp(-1), uLTau, 0.02));
                    break;
                }
                case RlcResonance:
                {
                    var ac = PowerReport.CalculateAc(project, solver);
                    solverName = ac.Solver;
                    var r1 = ac.Branches.Single(b => b.Part == "R1");
                    var l1 = ac.Branches.Single(b => b.Part == "L1");
                    var c1 = ac.Branches.Single(b => b.Part == "C1");
                    var iExpected = 10 / (Math.Sqrt(2) * 100);
                    var uReactive = iExpected * 2 * Math.PI * 1000 * 0.01;
                    var lcAngleDiff = Math.Abs(WrapDegrees(l1.VoltagePhaseDegrees.Value - c1.VoltagePhaseDegrees.Value));
                    checks.Add(Check("谐振电流 Irms", "A", "Urms / R", iExpected, r1.CurrentRms.Value, 5e-4));
                    checks.Add(Check("电阻有功功率 P", "W", "Urms^2 / R", 0.5, r1.ActiveWatts.Value, 5e-3));
                    checks.Add(Check("功率因数 PF", "", "cos(0°)", 1.0, r1.PowerFactor.Value, 5e-3));
                    checks.Add(Check("无功抵消 QL + QC", "var", "QL + QC = 0", 0.0, l1.ReactiveVar.Value + c1.ReactiveVar.Value, 5e-3));
                    checks.Add(Check("电感端电压 UL_rms", "V", "Irms * 2πf0*L", uReactive, l1.VoltageRms.Value, 0.02));
                    checks.Add(Check("电容端电压 UC_rms", "V", "Irms / (2πf0*C)", uReactive, c1.VoltageRms.Value, 0.02));
                    checks.Add(Check("UL 与 UC 反相角差", "°", "|∠UL - ∠UC| = 180°", 180.0, lcAngleDiff, 0.5));
                    break;
                }
                case AcSteady:
                {
                    var ac = PowerReport.CalculateAc(project, solver);
                    solverName = ac.Solver;
                    var r1 = ac.Branches.Single(b => b.Part == "R1");
                    var l1 = ac.Branches.Single(b => b.Part == "L1");
                    var v1 = ac.Branches.Single(b => b.Part == "V1");
                    var impedanceAngle = WrapDegrees(v1.VoltagePhaseDegrees.Value - r1.CurrentPhaseDegrees.Value);
                    checks.Add(Check("回路电流 Irms", "A", "Urms / sqrt(R^2 + XL^2)", 0.05, r1.CurrentRms.Value, 5e-4));
                    checks.Add(Check("电阻端电压 UR_rms", "V", "Irms * R", 5.0, r1.VoltageRms.Value, 0.01));
                    checks.Add(Check("电感端电压 UL_rms", "V", "Irms * XL", 5.0, l1.VoltageRms.Value, 0.01));
                    checks.Add(Check("阻抗相角 φ (电压超前电流)", "°", "arctan(XL / R) = 45°", 45.0, impedanceAngle, 0.5));
                    checks.Add(Check("有功功率 P", "W", "Irms^2 * R", 0.25, r1.ActiveWatts.Value, 3e-3));
                    checks.Add(Check("感性无功功率 Q", "var", "Irms^2 * XL", 0.25, l1.ReactiveVar.Value, 3e-3));
                    checks.Add(Check("电路总功率因数", "", "R / |Z| = cos(45°)", 1 / Math.Sqrt(2), Math.Abs(v1.PowerFactor.Value), 5e-3));
                    break;
                }
                case ThreePhaseY:
                {
                    var ac = PowerReport.CalculateAc(project, solver);
                    var tran = solver.Run(project, "tran");
                    solverName = ac.Solver;
                    var r1 = ac.Branches.Single(b => b.Part == "R1");
                    var r2 = ac.Branches.Single(b => b.Part == "R2");
                    var r3 = ac.Branches.Single(b => b.Part == "R3");
                    var uPhase = 12 / Math.Sqrt(2);
                    var uLine = SignalMetrics.Analyze(tran.Time, SimulationProbes.Difference(tran, "phase_a", "phase_b"),
                        ac.WindowStartSeconds, ac.WindowEndSeconds).Rms;
                    checks.Add(Check("相电压有效值 Up", "V", "12 / sqrt(2)", uPhase, r1.VoltageRms.Value, 0.02));
                    checks.Add(Check("线电压有效值 UL (Uab)", "V", "sqrt(3) * Up", Math.Sqrt(3) * uPhase, uLine, 0.02));
                    checks.Add(Check("线/相电压比 UL / Up", "", "sqrt(3)", Math.Sqrt(3), uLine / r1.VoltageRms.Value, 0.005));
                    checks.Add(Check("B 相电压相角 ∠Ub", "°", "-120°", -120.0, r2.VoltagePhaseDegrees.Value, 0.5));
                    checks.Add(Check("C 相电压相角 ∠Uc", "°", "+120°", 120.0, r3.VoltagePhaseDegrees.Value, 0.5));
                    checks.Add(Check("相电流有效值 Ip", "A", "Up / 100", uPhase / 100, r1.CurrentRms.Value, 5e-4));
                    checks.Add(Check("三相总有功功率 P", "W", "3 * Up^2 / R", 2.16, ac.AbsorbedActiveWatts, 0.02));
                    break;
                }
                case ThreePhaseDelta:
                {
                    var ac = PowerReport.CalculateAc(project, solver);
                    solverName = ac.Solver;
                    var v1 = ac.Branches.Single(b => b.Part == "V1");
                    var r1 = ac.Branches.Single(b => b.Part == "R1");
                    var uLine = 12 * Math.Sqrt(1.5);
                    var iPhase = uLine / 100.0;
                    var iLine = Math.Sqrt(3) * iPhase;
                    checks.Add(Check("线电压有效值 UL", "V", "sqrt(3) * 12 / sqrt(2)", uLine, r1.VoltageRms.Value, 0.02));
                    checks.Add(Check("相电流有效值 Ip (Iab)", "A", "UL / 100", iPhase, r1.CurrentRms.Value, 5e-4));
                    checks.Add(Check("线电流有效值 IL (IA)", "A", "sqrt(3) * Ip", iLine, v1.CurrentRms.Value, 1e-3));
                    checks.Add(Check("线/相电流比 IL / Ip", "", "sqrt(3)", Math.Sqrt(3), v1.CurrentRms.Value / r1.CurrentRms.Value, 0.005));
                    checks.Add(Check("单相负载功率 P_ab", "W", "UL^2 / 100", 2.16, r1.ActiveWatts.Value, 0.01));
                    checks.Add(Check("三相总有功功率 P", "W", "3 * UL^2 / R", 6.48, ac.AbsorbedActiveWatts, 0.03));
                    break;
                }
                case ThreePhaseUnbalanced:
                {
                    var ac = PowerReport.CalculateAc(project, solver);
                    var tran = solver.Run(project, "tran");
                    solverName = ac.Solver;
                    var uPhase = 12 / Math.Sqrt(2);
                    var uNeutral = SignalMetrics.Analyze(tran.Time, SimulationProbes.Voltage(tran, "neutral"),
                        ac.WindowStartSeconds, ac.WindowEndSeconds).Rms;
                    var r1 = ac.Branches.Single(b => b.Part == "R1");
                    var r2 = ac.Branches.Single(b => b.Part == "R2");
                    var r3 = ac.Branches.Single(b => b.Part == "R3");
                    checks.Add(Check("中性点位移电压 UN'N", "V", "Up_rms / sqrt(7)", uPhase / Math.Sqrt(7), uNeutral, 0.02));
                    checks.Add(Check("A 相负载电压 UA'", "V", "Up_rms * sqrt(3/7)", uPhase * Math.Sqrt(3.0 / 7.0), r1.VoltageRms.Value, 0.02));
                    checks.Add(Check("B 相负载电压 UB'", "V", "Up_rms * 3 / sqrt(7)", uPhase * 3.0 / Math.Sqrt(7.0), r2.VoltageRms.Value, 0.02));
                    checks.Add(Check("C 相负载电压 UC'", "V", "Up_rms * 2 * sqrt(3/7)", uPhase * 2.0 * Math.Sqrt(3.0 / 7.0), r3.VoltageRms.Value, 0.02));
                    break;
                }
                case PowerFactor:
                {
                    var uncompensated = ProjectStore.Copy(project);
                    uncompensated.Parts.RemoveAll(p => p.Designator == "C1");
                    var before = PowerReport.CalculateAc(uncompensated, solver);
                    var beforeV1 = before.Branches.Single(b => b.Part == "V1");

                    var ac = PowerReport.CalculateAc(project, solver);
                    solverName = ac.Solver;
                    var v1 = ac.Branches.Single(b => b.Part == "V1");
                    var l1 = ac.Branches.Single(b => b.Part == "L1");
                    var c1 = ac.Branches.Single(b => b.Part == "C1");
                    checks.Add(Check("补偿前电源视在功率 S0", "VA", "P / cos(45°) = 0.25 * sqrt(2)", 0.25 * Math.Sqrt(2), beforeV1.ApparentVA.Value, 5e-3));
                    checks.Add(Check("补偿前总功率因数 PF0", "", "cos(45°)", 1 / Math.Sqrt(2), Math.Abs(beforeV1.PowerFactor.Value), 5e-3));
                    checks.Add(Check("补偿前总电流 I0", "A", "Urms / |Z_RL|", 0.05, beforeV1.CurrentRms.Value, 5e-4));
                    checks.Add(Check("补偿后电源视在功率 S", "VA", "P / 1.0 = 0.25", 0.25, v1.ApparentVA.Value, 5e-3));
                    checks.Add(Check("补偿后总功率因数", "", "|P / S| = 1.0", 1.0, Math.Abs(v1.PowerFactor.Value), 5e-3));
                    checks.Add(Check("补偿后总电流 I1", "A", "I0 * cos(45°)", 0.05 / Math.Sqrt(2), v1.CurrentRms.Value, 5e-4));
                    checks.Add(Check("无功平衡 QL + QC", "var", "0.25 - 0.25 = 0", 0.0, l1.ReactiveVar.Value + c1.ReactiveVar.Value, 5e-3));
                    break;
                }
            }

            return new CourseVerificationReport
            {
                Key = info.Key,
                Number = info.Number,
                Title = info.Title,
                Analysis = info.Analysis,
                Solver = solverName,
                Passed = checks.All(c => c.Passed),
                Checks = checks
            };
        }

        public static List<CourseVerificationReport> VerifyAll(ISolver solver)
        {
            return All.Select(item => Verify(item.Key, solver)).ToList();
        }

        private static Part Place(Part part, double x, double y, int rotation)
        {
            part.X = x;
            part.Y = y;
            part.Rotation = rotation;
            return part;
        }

        private static double WrapDegrees(double degrees)
        {
            while (degrees <= -180.0) degrees += 360.0;
            while (degrees > 180.0) degrees -= 360.0;
            return degrees;
        }

        private static CourseMetricCheck Check(string metric, string unit, string formula, double expected, double actual, double tolerance)
        {
            var abs = Math.Abs(actual - expected);
            double? rel = Math.Abs(expected) > 1e-12 ? (double?)(abs / Math.Abs(expected) * 100.0) : null;
            return new CourseMetricCheck
            {
                Metric = metric,
                Unit = unit,
                Formula = formula,
                Expected = expected,
                Actual = actual,
                AbsoluteError = abs,
                RelativeErrorPercent = rel,
                Tolerance = tolerance,
                Passed = Circuit.Finite(actual) && abs <= tolerance
            };
        }
    }
}
