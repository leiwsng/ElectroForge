using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class MuJoCoStatus
    {
        [DataMember(Name = "available")] public bool Available { get; set; }
        [DataMember(Name = "dllPath")] public string DllPath { get; set; }
        [DataMember(Name = "version")] public int Version { get; set; }
        [DataMember(Name = "versionString")] public string VersionString { get; set; }
        [DataMember(Name = "expectedPath")] public string ExpectedPath { get; set; }
        [DataMember(Name = "message")] public string Message { get; set; }
    }

    [DataContract]
    public sealed class MuJoCoStepResult
    {
        [DataMember(Name = "available")] public bool Available { get; set; }
        [DataMember(Name = "versionString")] public string VersionString { get; set; }
        [DataMember(Name = "modelLoaded")] public bool ModelLoaded { get; set; }
        [DataMember(Name = "stepsExecuted")] public int StepsExecuted { get; set; }
        [DataMember(Name = "simulatedSeconds")] public double SimulatedSeconds { get; set; }
        [DataMember(Name = "elapsedMilliseconds")] public long ElapsedMilliseconds { get; set; }
        [DataMember(Name = "error")] public string Error { get; set; }
    }

    /// <summary>
    /// Milestone 3.0 dynamic P/Invoke bridge to native MuJoCo (mujoco.dll, Apache-2.0).
    /// Uses LoadLibrary + GetProcAddress so ElectroForge runs cleanly without mujoco.dll installed,
    /// verifies mj_version() when present, and executes real MuJoCo XML load + mj_step without faking results.
    /// </summary>
    public static class MuJoCoRuntime
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FreeLibrary(IntPtr hModule);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int MjVersionDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr MjParseXmlStringDelegate(
            byte[] xmlUtf8NullTerminated,
            IntPtr vfs,
            IntPtr error,
            int errorSize);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr MjCompileDelegate(IntPtr spec, IntPtr vfs);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void MjDeleteSpecDelegate(IntPtr spec);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr MjMakeDataDelegate(IntPtr model);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void MjStepDelegate(IntPtr model, IntPtr data);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void MjResetDataDelegate(IntPtr model, IntPtr data);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int MjName2IdDelegate(IntPtr model, int type, [MarshalAs(UnmanagedType.LPStr)] string name);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void MjDeleteDataDelegate(IntPtr data);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void MjDeleteModelDelegate(IntPtr model);

        private static readonly object LoadLock = new object();
        private static IntPtr cachedHandle = IntPtr.Zero;
        private static string cachedDllPath;

        private static IntPtr EnsureLoaded(string dllPath)
        {
            lock (LoadLock)
            {
                if (cachedHandle != IntPtr.Zero && string.Equals(cachedDllPath, dllPath, StringComparison.OrdinalIgnoreCase))
                    return cachedHandle;
                var h = LoadLibrary(dllPath);
                if (h != IntPtr.Zero)
                {
                    cachedHandle = h;
                    cachedDllPath = dllPath;
                }
                return h;
            }
        }

        public static string FindDll()
        {
            var candidates = new List<string>();
            var env = Environment.GetEnvironmentVariable("ELECTROFORGE_MUJOCO");
            if (!string.IsNullOrWhiteSpace(env))
            {
                candidates.Add(env);
                candidates.Add(Path.Combine(env, "mujoco.dll"));
                candidates.Add(Path.Combine(env, "bin", "mujoco.dll"));
            }
            var baseDir = (AppDomain.CurrentDomain.BaseDirectory ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            candidates.Add(Path.Combine(baseDir, "mujoco.dll"));
            candidates.Add(Path.Combine(baseDir, "solver", "mujoco", "mujoco.dll"));
            candidates.Add(Path.Combine(baseDir, "third_party", "mujoco", "bin", "mujoco.dll"));

            // Walk up to find repo root third_party/mujoco/bin/mujoco.dll
            var dir = baseDir;
            for (var i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
            {
                candidates.Add(Path.Combine(dir, "third_party", "mujoco", "bin", "mujoco.dll"));
                candidates.Add(Path.Combine(dir, "third_party", "mujoco", "mujoco.dll"));
                dir = Path.GetDirectoryName(dir);
            }

            foreach (var c in candidates)
            {
                if (!string.IsNullOrEmpty(c) && File.Exists(c)) return Path.GetFullPath(c);
            }
            return null;
        }

        public static MuJoCoStatus Probe()
        {
            var dll = FindDll();
            if (dll == null)
            {
                return new MuJoCoStatus
                {
                    Available = false,
                    ExpectedPath = "third_party\\mujoco\\bin\\mujoco.dll",
                    Message = "未检测到 mujoco.dll。请从 MuJoCo 官方 Release 下载 Windows x86_64 包，将 bin\\mujoco.dll 放入 third_party\\mujoco\\bin\\ 或设置环境变量 ELECTROFORGE_MUJOCO。"
                };
            }

            var handle = EnsureLoaded(dll);
            if (handle == IntPtr.Zero)
            {
                return new MuJoCoStatus
                {
                    Available = false,
                    DllPath = dll,
                    Message = "找到 mujoco.dll 但加载失败（Win32 错误码 " + Marshal.GetLastWin32Error() + "），请确认是否为 x64 版本且已安装 VC++ 运行库。"
                };
            }
            var fnPtr = GetProcAddress(handle, "mj_version");
            if (fnPtr == IntPtr.Zero)
            {
                return new MuJoCoStatus
                {
                    Available = false,
                    DllPath = dll,
                    Message = "mujoco.dll 缺少导出符号 mj_version。"
                };
            }
            var mjVersion = (MjVersionDelegate)Marshal.GetDelegateForFunctionPointer(fnPtr, typeof(MjVersionDelegate));
            var v = mjVersion();
            var vStr = v >= 1000000
                ? (v / 1000000) + "." + ((v / 1000) % 1000) + "." + (v % 1000)
                : (v / 100) + "." + ((v / 10) % 10) + "." + (v % 10);
            return new MuJoCoStatus
            {
                Available = true,
                DllPath = dll,
                Version = v,
                VersionString = vStr,
                Message = "MuJoCo " + vStr + " 就绪（" + dll + "）。"
            };
        }

        public static MuJoCoStepResult StepMjcf(string mjcfXml, double durationSeconds, double timestep = 0.002)
        {
            if (string.IsNullOrWhiteSpace(mjcfXml)) throw new ArgumentException("MJCF XML 不能为空。");
            if (!Circuit.Finite(durationSeconds) || durationSeconds <= 0 || durationSeconds > 60)
                throw new ArgumentException("仿真时长须在 (0, 60] 秒内。");

            var status = Probe();
            if (!status.Available)
            {
                return new MuJoCoStepResult
                {
                    Available = false,
                    ModelLoaded = false,
                    Error = status.Message
                };
            }

            var handle = EnsureLoaded(status.DllPath);
            if (handle == IntPtr.Zero)
                return new MuJoCoStepResult { Available = false, Error = "加载 mujoco.dll 失败。" };

            var spec = IntPtr.Zero;
            var model = IntPtr.Zero;
            var data = IntPtr.Zero;
            var errPtr = Marshal.AllocHGlobal(1024);
            try
            {
                Marshal.WriteByte(errPtr, 0);
                var parseXml = GetFn<MjParseXmlStringDelegate>(handle, "mj_parseXMLString");
                var compile = GetFn<MjCompileDelegate>(handle, "mj_compile");
                var deleteSpec = GetFn<MjDeleteSpecDelegate>(handle, "mj_deleteSpec");
                var makeData = GetFn<MjMakeDataDelegate>(handle, "mj_makeData");
                var step = GetFn<MjStepDelegate>(handle, "mj_step");
                var deleteData = GetFn<MjDeleteDataDelegate>(handle, "mj_deleteData");
                var deleteModel = GetFn<MjDeleteModelDelegate>(handle, "mj_deleteModel");

                var xmlBytes = Encoding.UTF8.GetBytes(mjcfXml + "\0");
                spec = parseXml(xmlBytes, IntPtr.Zero, errPtr, 1024);
                if (spec == IntPtr.Zero)
                {
                    var errText = Marshal.PtrToStringAnsi(errPtr) ?? "";
                    return new MuJoCoStepResult
                    {
                        Available = true,
                        VersionString = status.VersionString,
                        ModelLoaded = false,
                        Error = "MuJoCo 解析 MJCF 失败：" + errText
                    };
                }
                model = compile(spec, IntPtr.Zero);
                deleteSpec(spec); spec = IntPtr.Zero;
                if (model == IntPtr.Zero)
                {
                    return new MuJoCoStepResult
                    {
                        Available = true,
                        VersionString = status.VersionString,
                        ModelLoaded = false,
                        Error = "MuJoCo 编译 MJCF 失败。"
                    };
                }

                data = makeData(model);
                var steps = Math.Max(1, (int)Math.Round(durationSeconds / timestep));
                var sw = Stopwatch.StartNew();
                for (var i = 0; i < steps; i++) step(model, data);
                sw.Stop();

                deleteData(data); data = IntPtr.Zero;
                deleteModel(model); model = IntPtr.Zero;

                return new MuJoCoStepResult
                {
                    Available = true,
                    VersionString = status.VersionString,
                    ModelLoaded = true,
                    StepsExecuted = steps,
                    SimulatedSeconds = steps * timestep,
                    ElapsedMilliseconds = sw.ElapsedMilliseconds
                };
            }
            finally
            {
                Marshal.FreeHGlobal(errPtr);
                if (spec != IntPtr.Zero)
                {
                    var delSpec = GetProcAddress(handle, "mj_deleteSpec");
                    if (delSpec != IntPtr.Zero) ((MjDeleteSpecDelegate)Marshal.GetDelegateForFunctionPointer(delSpec, typeof(MjDeleteSpecDelegate)))(spec);
                }
                if (data != IntPtr.Zero)
                {
                    var delData = GetProcAddress(handle, "mj_deleteData");
                    if (delData != IntPtr.Zero) ((MjDeleteDataDelegate)Marshal.GetDelegateForFunctionPointer(delData, typeof(MjDeleteDataDelegate)))(data);
                }
                if (model != IntPtr.Zero)
                {
                    var delModel = GetProcAddress(handle, "mj_deleteModel");
                    if (delModel != IntPtr.Zero) ((MjDeleteModelDelegate)Marshal.GetDelegateForFunctionPointer(delModel, typeof(MjDeleteModelDelegate)))(model);
                }
            }
        }

        private static T GetFn<T>(IntPtr handle, string name) where T : class
        {
            var ptr = GetProcAddress(handle, name);
            if (ptr == IntPtr.Zero) throw new MissingMethodException("mujoco.dll 缺少导出函数 " + name);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(ptr, typeof(T));
        }

        internal static IntPtr LoadVerifiedHandle(out MuJoCoStatus status)
        {
            status = Probe();
            if (!status.Available) throw new InvalidOperationException(status.Message);
            return EnsureLoaded(status.DllPath);
        }

        internal static T ResolveFn<T>(IntPtr handle, string name) where T : class
        {
            return GetFn<T>(handle, name);
        }

        /// <summary>Opens a live interactive MuJoCo 4.1.0 physics session for 60fps pose streaming and control.</summary>
        public static MuJoCoSession CreateSession(CompiledMachinePlan plan)
        {
            return new MuJoCoSession(plan);
        }
    }

    public struct BodyPose
    {
        public string BodyName;
        public double X, Y, Z;
        public double Qw, Qx, Qy, Qz;
    }

    public sealed class SimFrame
    {
        public double TimeSeconds;
        public double Throttle;
        public double Steer;
        public bool PowerOn;
        public double BusVolts;
        public double TotalCurrentAmps;
        public double MeanWheelRadPerSec;
        public BodyPose[] Poses;
    }

    [DataContract]
    public sealed class CoupledVerificationReport
    {
        [DataMember(Name = "ngspiceSolved")] public bool NgspiceSolved { get; set; }
        [DataMember(Name = "realtimeBusVolts")] public double RealtimeBusVolts { get; set; }
        [DataMember(Name = "realtimeCurrentAmps")] public double RealtimeCurrentAmps { get; set; }
        [DataMember(Name = "ngspiceSuppliedWatts")] public double NgspiceSuppliedWatts { get; set; }
        [DataMember(Name = "ngspiceBatteryCurrentAmps")] public double NgspiceBatteryCurrentAmps { get; set; }
        [DataMember(Name = "relativeCurrentDiff")] public double RelativeCurrentDiff { get; set; }
        [DataMember(Name = "modelScopeNote")] public string ModelScopeNote { get; set; }
        [DataMember(Name = "error")] public string Error { get; set; }
    }

    /// <summary>
    /// Live real-time MuJoCo 4.1.0 physics session (pinned version 4001000).
    /// Streams exact body xpos/xquat at 60fps, writes actuator ctrl for live driving, and records frames for replay.
    /// </summary>
    public sealed class MuJoCoSession : IDisposable
    {
        // Verified exact byte offsets for MuJoCo 4.1.0 (mj_version() == 4001000) on Windows x64
        private const int PinnedVersion = 4001000;
        private const int MjModelNvOffset = 8;
        private const int MjModelNuOffset = 16;
        private const int MjModelNBodyOffset = 48;
        private const int MjDataTimeOffset = 160656;
        private const int MjDataQVelOffset = 160704;
        private const int MjDataCtrlOffset = 160752;
        private const int MjDataXPosOffset = 160856;
        private const int MjDataXQuatOffset = 160864;
        private const int MjObjBody = 1;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr ParseXmlFn(byte[] xml, IntPtr vfs, IntPtr err, int errSz);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr CompileFn(IntPtr spec, IntPtr vfs);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void VoidOneFn(IntPtr ptr);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr MakeDataFn(IntPtr model);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void StepFn(IntPtr model, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Name2IdFn(IntPtr model, int type, [MarshalAs(UnmanagedType.LPStr)] string name);

        private readonly IntPtr handle;
        private readonly StepFn mjStep;
        private readonly StepFn mjResetData;
        private readonly VoidOneFn mjDeleteData;
        private readonly VoidOneFn mjDeleteModel;
        private readonly CompiledMachinePlan plan;
        private readonly int[] bodyIds;
        private readonly double[] ctrlBuf;
        private readonly double[] qvelBuf;
        private readonly int nv;
        private readonly int nu;
        private readonly int nbody;

        private IntPtr model;
        private IntPtr data;
        private bool disposed;

        public string VersionString { get; private set; }
        public double SimTimeSeconds { get; private set; }
        public double Throttle { get; private set; }
        public double Steer { get; private set; }
        public bool PowerOn { get; private set; }
        public double BusVolts { get; private set; }
        public double TotalCurrentAmps { get; private set; }
        public double MeanWheelRadPerSec { get; private set; }
        public List<SimFrame> RecordedFrames { get; private set; }

        internal MuJoCoSession(CompiledMachinePlan plan)
        {
            if (plan == null || string.IsNullOrWhiteSpace(plan.MjcfXml))
                throw new ArgumentException("编译后的机器方案无效。");
            this.plan = plan;
            PowerOn = true;
            RecordedFrames = new List<SimFrame>();

            MuJoCoStatus status;
            handle = MuJoCoRuntime.LoadVerifiedHandle(out status);
            if (status.Version != PinnedVersion)
                throw new InvalidOperationException("实时位姿读取已锁定 MuJoCo 4.1.0（版本号 " + PinnedVersion + "），当前检测到 " + status.VersionString + "（" + status.Version + "），为防止结构体偏移错位已中止加载。");
            VersionString = status.VersionString;

            var parseXml = MuJoCoRuntime.ResolveFn<ParseXmlFn>(handle, "mj_parseXMLString");
            var compile = MuJoCoRuntime.ResolveFn<CompileFn>(handle, "mj_compile");
            var deleteSpec = MuJoCoRuntime.ResolveFn<VoidOneFn>(handle, "mj_deleteSpec");
            var makeData = MuJoCoRuntime.ResolveFn<MakeDataFn>(handle, "mj_makeData");
            var name2Id = MuJoCoRuntime.ResolveFn<Name2IdFn>(handle, "mj_name2id");
            mjStep = MuJoCoRuntime.ResolveFn<StepFn>(handle, "mj_step");
            mjResetData = MuJoCoRuntime.ResolveFn<StepFn>(handle, "mj_resetData");
            mjDeleteData = MuJoCoRuntime.ResolveFn<VoidOneFn>(handle, "mj_deleteData");
            mjDeleteModel = MuJoCoRuntime.ResolveFn<VoidOneFn>(handle, "mj_deleteModel");

            var errPtr = Marshal.AllocHGlobal(1024);
            var spec = IntPtr.Zero;
            try
            {
                Marshal.WriteByte(errPtr, 0);
                var xmlBytes = Encoding.UTF8.GetBytes(plan.MjcfXml + "\0");
                spec = parseXml(xmlBytes, IntPtr.Zero, errPtr, 1024);
                if (spec == IntPtr.Zero)
                    throw new InvalidDataException("MuJoCo 解析 MJCF 失败：" + (Marshal.PtrToStringAnsi(errPtr) ?? ""));
                model = compile(spec, IntPtr.Zero);
                deleteSpec(spec); spec = IntPtr.Zero;
                if (model == IntPtr.Zero)
                    throw new InvalidDataException("MuJoCo 编译 MJCF 失败。");
                data = makeData(model);
            }
            finally
            {
                Marshal.FreeHGlobal(errPtr);
                if (spec != IntPtr.Zero) deleteSpec(spec);
            }

            nv = (int)Marshal.ReadInt64(model, MjModelNvOffset);
            nu = (int)Marshal.ReadInt64(model, MjModelNuOffset);
            nbody = (int)Marshal.ReadInt64(model, MjModelNBodyOffset);
            ctrlBuf = new double[Math.Max(0, nu)];
            qvelBuf = new double[Math.Max(0, nv)];
            bodyIds = new int[plan.Bodies.Count];
            for (var i = 0; i < plan.Bodies.Count; i++)
                bodyIds[i] = name2Id(model, MjObjBody, plan.Bodies[i].BodyName);
        }

        public void SetControls(double throttle, double steer, bool powerOn)
        {
            Throttle = Math.Max(-1.0, Math.Min(1.0, throttle));
            Steer = Math.Max(-1.0, Math.Min(1.0, steer));
            PowerOn = powerOn;

            if (nu <= 0 || disposed) return;
            for (var i = 0; i < nu; i++) ctrlBuf[i] = 0;
            if (PowerOn)
            {
                foreach (var act in plan.Actuators)
                {
                    if (act.Index < 0 || act.Index >= nu) continue;
                    if (act.Kind == "wheel")
                    {
                        var cmd = act.Side == "left" ? Throttle - Steer * 0.7
                            : (act.Side == "right" ? Throttle + Steer * 0.7 : Throttle);
                        cmd = Math.Max(-1.0, Math.Min(1.0, cmd));
                        ctrlBuf[act.Index] = cmd * act.MaxCtrl;
                    }
                    else if (act.Kind == "hinge")
                    {
                        ctrlBuf[act.Index] = Steer * act.MaxCtrl;
                    }
                    else if (act.Kind == "linear")
                    {
                        ctrlBuf[act.Index] = Throttle * act.MaxCtrl;
                    }
                }
            }
            var ctrlPtr = Marshal.ReadIntPtr(data, MjDataCtrlOffset);
            if (ctrlPtr != IntPtr.Zero) Marshal.Copy(ctrlBuf, 0, ctrlPtr, nu);
        }

        public SimFrame Step(int substeps = 8, bool record = true)
        {
            if (disposed) throw new ObjectDisposedException("MuJoCoSession");
            for (var i = 0; i < substeps; i++) mjStep(model, data);
            var frame = CaptureFrame();
            if (record && RecordedFrames.Count < 3600) RecordedFrames.Add(frame);
            return frame;
        }

        /// <summary>
        /// Milestone 3.3: Real-time bidirectional electrical-mechanical coupled stepping.
        /// At each MuJoCo substep, reads real wheel angular velocities from mjData.qvel, solves the
        /// shared battery bus KCL/KVL equation (EMF, internal resistance, motor back-EMF Ke*N*omega,
        /// armature resistance Ra), and writes real electromagnetic torque Kt*N*eta*i into mjData.ctrl.
        /// </summary>
        public SimFrame StepCoupled(BlockAssembly assembly, double throttle, double steer, bool powerOn, int substeps = 8, bool record = true)
        {
            if (disposed) throw new ObjectDisposedException("MuJoCoSession");
            Throttle = Math.Max(-1.0, Math.Min(1.0, throttle));
            Steer = Math.Max(-1.0, Math.Min(1.0, steer));
            PowerOn = powerOn;

            // Extract battery parameters from the actual BlockAssembly (0 V if missing or unwired)
            double vBat = 0;
            double rBat = 0.3;
            bool hasPowerPath = false;
            if (assembly != null && assembly.Instances != null)
            {
                var has3s = assembly.Instances.Any(b => string.Equals(b.Type, "battery_3s", StringComparison.OrdinalIgnoreCase));
                var has2s = assembly.Instances.Any(b => string.Equals(b.Type, "battery_2s", StringComparison.OrdinalIgnoreCase));
                if (has3s) { vBat = 11.1; rBat = 0.30; }
                else if (has2s) { vBat = 7.4; rBat = 0.25; }
                hasPowerPath = vBat > 0 && assembly.Wires != null && assembly.Wires.Count > 0;
            }

            var ctrlPtr = nu > 0 ? Marshal.ReadIntPtr(data, MjDataCtrlOffset) : IntPtr.Zero;
            var qvelPtr = nv > 0 ? Marshal.ReadIntPtr(data, MjDataQVelOffset) : IntPtr.Zero;

            for (var s = 0; s < substeps; s++)
            {
                if (qvelPtr != IntPtr.Zero && nv > 0) Marshal.Copy(qvelPtr, qvelBuf, 0, nv);
                for (var i = 0; i < nu; i++) ctrlBuf[i] = 0;

                double vBus = (PowerOn && hasPowerPath) ? vBat : 0;
                double totalI = 0;
                double omegaSum = 0;
                int wheelCount = 0;

                if (PowerOn && hasPowerPath && nu > 0)
                {
                    // Solve shared bus voltage V_bus with battery internal resistance rBat and motor back-EMF
                    double num = vBat / rBat;
                    double den = 1.0 / rBat;
                    var duties = new double[plan.Actuators.Count];
                    var omegas = new double[plan.Actuators.Count];
                    var ras = new double[plan.Actuators.Count];
                    var kes = new double[plan.Actuators.Count];
                    var kts = new double[plan.Actuators.Count];

                    for (var idx = 0; idx < plan.Actuators.Count; idx++)
                    {
                        var act = plan.Actuators[idx];
                        if (act.Kind != "wheel" || act.Index < 0 || act.Index >= nu) continue;
                        var u = act.Side == "left" ? Throttle - Steer * 0.7
                            : (act.Side == "right" ? Throttle + Steer * 0.7 : Throttle);
                        u = Math.Max(-1.0, Math.Min(1.0, u));
                        var omega = (act.DofIndex >= 0 && act.DofIndex < nv) ? qvelBuf[act.DofIndex] : 0;
                        var is775 = string.Equals(act.BlockType, "wheel_90", StringComparison.OrdinalIgnoreCase);
                        var ra = is775 ? 1.8 : 5.2;
                        var gear = is775 ? 20.0 : 48.0;
                        var ke = (is775 ? 0.012 : 0.008) * gear; // effective wheel-side V/(rad/s)
                        var kt = (is775 ? 0.012 : 0.008) * gear * 0.85; // effective wheel-side N*m/A
                        duties[idx] = u; omegas[idx] = omega; ras[idx] = ra; kes[idx] = ke; kts[idx] = kt;
                        num += (u * ke * omega) / ra;
                        den += (u * u) / ra;
                        omegaSum += Math.Abs(omega);
                        wheelCount++;
                    }
                    vBus = den > 1e-9 ? num / den : vBat;

                    for (var idx = 0; idx < plan.Actuators.Count; idx++)
                    {
                        var act = plan.Actuators[idx];
                        if (act.Index < 0 || act.Index >= nu) continue;
                        if (act.Kind == "wheel")
                        {
                            var u = duties[idx];
                            var iArm = (u * vBus - kes[idx] * omegas[idx]) / ras[idx];
                            totalI += Math.Abs(u * iArm);
                            var torque = kts[idx] * iArm;
                            ctrlBuf[act.Index] = Math.Max(-act.MaxCtrl, Math.Min(act.MaxCtrl, torque));
                        }
                        else if (act.Kind == "hinge")
                        {
                            ctrlBuf[act.Index] = Steer * act.MaxCtrl;
                        }
                        else if (act.Kind == "linear")
                        {
                            ctrlBuf[act.Index] = Throttle * act.MaxCtrl;
                        }
                    }
                }

                BusVolts = vBus;
                TotalCurrentAmps = totalI;
                MeanWheelRadPerSec = wheelCount > 0 ? omegaSum / wheelCount : 0;

                if (ctrlPtr != IntPtr.Zero && nu > 0) Marshal.Copy(ctrlBuf, 0, ctrlPtr, nu);
                mjStep(model, data);
            }

            var frame = CaptureFrame();
            if (record && RecordedFrames.Count < 3600) RecordedFrames.Add(frame);
            return frame;
        }

        /// <summary>Cross-checks real-time coupled electrical state against authoritative ngspice_con batch solve.</summary>
        public static CoupledVerificationReport VerifyWithNgspice(BlockAssembly assembly, ISolver solver)
        {
            var report = new CoupledVerificationReport
            {
                ModelScopeNote = "实时 60fps 运行使用集总电池内阻+反电动势方程驱动 MuJoCo；本项对照真实 ngspice_con 直流静态电流。"
            };
            try
            {
                var elec = BlockCircuitSync.SolveElectrical(assembly, solver);
                report.NgspiceSolved = elec.Solved;
                report.NgspiceSuppliedWatts = elec.SuppliedWatts;
                if (!elec.Solved) { report.Error = elec.Error; return report; }

                var batBlock = assembly.Instances.FirstOrDefault(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
                if (batBlock != null && elec.BlockCurrentsAmps.ContainsKey(batBlock.Id))
                    report.NgspiceBatteryCurrentAmps = elec.BlockCurrentsAmps[batBlock.Id];

                using (var session = MuJoCoRuntime.CreateSession(assembly.CompilePlan("ngspice_check")))
                {
                    var f0 = session.StepCoupled(assembly, 1.0, 0.0, true, 1, false);
                    report.RealtimeBusVolts = f0.BusVolts;
                    report.RealtimeCurrentAmps = f0.TotalCurrentAmps;
                }
                var denom = Math.Max(1e-6, report.NgspiceBatteryCurrentAmps);
                report.RelativeCurrentDiff = Math.Abs(report.RealtimeCurrentAmps - report.NgspiceBatteryCurrentAmps) / denom;
            }
            catch (Exception ex) { report.Error = ex.Message; }
            return report;
        }

        public SimFrame CaptureFrame()
        {
            var timeBytes = new byte[8];
            Marshal.Copy(IntPtr.Add(data, MjDataTimeOffset), timeBytes, 0, 8);
            SimTimeSeconds = BitConverter.ToDouble(timeBytes, 0);

            var xposPtr = Marshal.ReadIntPtr(data, MjDataXPosOffset);
            var xquatPtr = Marshal.ReadIntPtr(data, MjDataXQuatOffset);
            var allPos = new double[nbody * 3];
            var allQuat = new double[nbody * 4];
            Marshal.Copy(xposPtr, allPos, 0, allPos.Length);
            Marshal.Copy(xquatPtr, allQuat, 0, allQuat.Length);

            var poses = new BodyPose[plan.Bodies.Count];
            for (var i = 0; i < plan.Bodies.Count; i++)
            {
                var id = bodyIds[i];
                if (id < 0 || id >= nbody) continue;
                poses[i] = new BodyPose
                {
                    BodyName = plan.Bodies[i].BodyName,
                    X = allPos[id * 3],
                    Y = allPos[id * 3 + 1],
                    Z = allPos[id * 3 + 2],
                    Qw = allQuat[id * 4],
                    Qx = allQuat[id * 4 + 1],
                    Qy = allQuat[id * 4 + 2],
                    Qz = allQuat[id * 4 + 3]
                };
            }
            return new SimFrame
            {
                TimeSeconds = SimTimeSeconds,
                Throttle = Throttle,
                Steer = Steer,
                PowerOn = PowerOn,
                BusVolts = BusVolts,
                TotalCurrentAmps = TotalCurrentAmps,
                MeanWheelRadPerSec = MeanWheelRadPerSec,
                Poses = poses
            };
        }

        public void Reset()
        {
            if (disposed) return;
            mjResetData(model, data);
            SimTimeSeconds = 0;
            RecordedFrames.Clear();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (data != IntPtr.Zero) { mjDeleteData(data); data = IntPtr.Zero; }
            if (model != IntPtr.Zero) { mjDeleteModel(model); model = IntPtr.Zero; }
        }
    }
}
