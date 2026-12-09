using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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
        public double TotalTorqueNm;
        public double ElectricalPowerWatts;
        public double MechanicalPowerWatts;
        public double MeanWheelRadPerSec;
        public double SpeedMps;
        public double PitchDeg;
        public double RollDeg;
        public int ContactCount;
        public BodyPose[] Poses;
    }

    public sealed class SimTelemetryRow
    {
        public double TimeSeconds;
        public bool PowerOn;
        public double Throttle;
        public double Steer;
        public double BusVolts;
        public double TotalCurrentAmps;
        public double MeanWheelRadPerSec;
        public double SpeedMps;
        public double X;
        public double Y;
        public double Z;
        public double PitchDeg;
        public double RollDeg;
        public int ContactCount;
        public double TotalTorqueNm;
        public double ElectricalPowerWatts;
        public double MechanicalPowerWatts;
    }

    public static class SimTelemetryCsv
    {
        public const string Header = "time_s,power_on,throttle,steer,vbus_v,current_a,wheel_rad_s,speed_m_s,x_m,y_m,z_m,pitch_deg,roll_deg,contacts,torque_nm,elec_power_w,mech_power_w";

        public static string Format(IList<SimFrame> frames)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine(Header);
            if (frames == null) return sb.ToString();
            for (var i = 0; i < frames.Count; i++)
            {
                var fr = frames[i];
                if (fr == null) continue;
                double x = 0, y = 0, z = 0;
                if (fr.Poses != null && fr.Poses.Length > 0)
                {
                    x = fr.Poses[0].X;
                    y = fr.Poses[0].Y;
                    z = fr.Poses[0].Z;
                }
                sb.Append(fr.TimeSeconds.ToString("0.######", inv)).Append(',');
                sb.Append(fr.PowerOn ? "1" : "0").Append(',');
                sb.Append(fr.Throttle.ToString("0.####", inv)).Append(',');
                sb.Append(fr.Steer.ToString("0.####", inv)).Append(',');
                sb.Append(fr.BusVolts.ToString("0.#####", inv)).Append(',');
                sb.Append(fr.TotalCurrentAmps.ToString("0.#####", inv)).Append(',');
                sb.Append(fr.MeanWheelRadPerSec.ToString("0.#####", inv)).Append(',');
                sb.Append(fr.SpeedMps.ToString("0.######", inv)).Append(',');
                sb.Append(x.ToString("0.######", inv)).Append(',');
                sb.Append(y.ToString("0.######", inv)).Append(',');
                sb.Append(z.ToString("0.######", inv)).Append(',');
                sb.Append(fr.PitchDeg.ToString("0.####", inv)).Append(',');
                sb.Append(fr.RollDeg.ToString("0.####", inv)).Append(',');
                sb.Append(fr.ContactCount.ToString(inv)).Append(',');
                sb.Append(fr.TotalTorqueNm.ToString("0.#####", inv)).Append(',');
                sb.Append(fr.ElectricalPowerWatts.ToString("0.#####", inv)).Append(',');
                sb.Append(fr.MechanicalPowerWatts.ToString("0.#####", inv)).AppendLine();
            }
            return sb.ToString();
        }

        public static void Export(string filePath, IList<SimFrame> frames)
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("CSV 输出路径不能为空。");
            File.WriteAllText(filePath, Format(frames), new UTF8Encoding(false));
        }

        public static List<SimTelemetryRow> Parse(string csvText)
        {
            var rows = new List<SimTelemetryRow>();
            if (string.IsNullOrWhiteSpace(csvText)) return rows;
            var inv = CultureInfo.InvariantCulture;
            var lines = csvText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("time_s", StringComparison.OrdinalIgnoreCase)) continue;
                var cols = line.Split(',');
                if (cols.Length < 14) throw new InvalidDataException("遥测 CSV 列数不足 14 列：" + line);
                rows.Add(new SimTelemetryRow
                {
                    TimeSeconds = double.Parse(cols[0], inv),
                    PowerOn = cols[1] == "1" || string.Equals(cols[1], "true", StringComparison.OrdinalIgnoreCase),
                    Throttle = double.Parse(cols[2], inv),
                    Steer = double.Parse(cols[3], inv),
                    BusVolts = double.Parse(cols[4], inv),
                    TotalCurrentAmps = double.Parse(cols[5], inv),
                    MeanWheelRadPerSec = double.Parse(cols[6], inv),
                    SpeedMps = double.Parse(cols[7], inv),
                    X = double.Parse(cols[8], inv),
                    Y = double.Parse(cols[9], inv),
                    Z = double.Parse(cols[10], inv),
                    PitchDeg = double.Parse(cols[11], inv),
                    RollDeg = double.Parse(cols[12], inv),
                    ContactCount = int.Parse(cols[13], inv),
                    TotalTorqueNm = cols.Length > 14 ? double.Parse(cols[14], inv) : 0.0,
                    ElectricalPowerWatts = cols.Length > 15 ? double.Parse(cols[15], inv) : 0.0,
                    MechanicalPowerWatts = cols.Length > 16 ? double.Parse(cols[16], inv) : 0.0
                });
            }
            return rows;
        }
    }

    [DataContract]
    public sealed class BlockSimulationReport
    {
        [DataMember(Name = "available", Order = 1)] public bool Available { get; set; }
        [DataMember(Name = "versionString", Order = 2)] public string VersionString { get; set; }
        [DataMember(Name = "frameCount", Order = 3)] public int FrameCount { get; set; }
        [DataMember(Name = "simulatedSeconds", Order = 4)] public double SimulatedSeconds { get; set; }
        [DataMember(Name = "finalX", Order = 5)] public double FinalX { get; set; }
        [DataMember(Name = "finalY", Order = 6)] public double FinalY { get; set; }
        [DataMember(Name = "finalZ", Order = 7)] public double FinalZ { get; set; }
        [DataMember(Name = "minZ", Order = 8)] public double MinZ { get; set; }
        [DataMember(Name = "maxZ", Order = 9)] public double MaxZ { get; set; }
        [DataMember(Name = "maxSpeedMps", Order = 10)] public double MaxSpeedMps { get; set; }
        [DataMember(Name = "finalSpeedMps", Order = 11)] public double FinalSpeedMps { get; set; }
        [DataMember(Name = "minBusVolts", Order = 12)] public double MinBusVolts { get; set; }
        [DataMember(Name = "peakCurrentAmps", Order = 13)] public double PeakCurrentAmps { get; set; }
        [DataMember(Name = "maxAbsPitchDeg", Order = 14)] public double MaxAbsPitchDeg { get; set; }
        [DataMember(Name = "maxAbsRollDeg", Order = 15)] public double MaxAbsRollDeg { get; set; }
        [DataMember(Name = "maxContactCount", Order = 16)] public int MaxContactCount { get; set; }
        [DataMember(Name = "hasNaNOrDivergence", Order = 17)] public bool HasNaNOrDivergence { get; set; }
        [DataMember(Name = "csvPath", EmitDefaultValue = false, Order = 18)] public string CsvPath { get; set; }
        [DataMember(Name = "error", EmitDefaultValue = false, Order = 19)] public string Error { get; set; }
        [DataMember(Name = "peakTorqueNm", EmitDefaultValue = false, Order = 20)] public double PeakTorqueNm { get; set; }
        [DataMember(Name = "meanElectricalPowerWatts", EmitDefaultValue = false, Order = 21)] public double MeanElectricalPowerWatts { get; set; }
        [DataMember(Name = "meanMechanicalPowerWatts", EmitDefaultValue = false, Order = 22)] public double MeanMechanicalPowerWatts { get; set; }
        [DataMember(Name = "finalCurrentAmps", EmitDefaultValue = false, Order = 23)] public double FinalCurrentAmps { get; set; }
        [DataMember(Name = "finalTorqueNm", EmitDefaultValue = false, Order = 24)] public double FinalTorqueNm { get; set; }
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
        private const int MjDataNConOffset = 160560;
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
        public double TotalTorqueNm { get; private set; }
        public double ElectricalPowerWatts { get; private set; }
        public double MechanicalPowerWatts { get; private set; }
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

            var ctrlPtr = nu > 0 ? Marshal.ReadIntPtr(data, MjDataCtrlOffset) : IntPtr.Zero;
            var qvelPtr = nv > 0 ? Marshal.ReadIntPtr(data, MjDataQVelOffset) : IntPtr.Zero;
            var coupler = MechanicalPluginRegistry.DefaultCoupler;

            for (var s = 0; s < substeps; s++)
            {
                if (qvelPtr != IntPtr.Zero && nv > 0) Marshal.Copy(qvelPtr, qvelBuf, 0, nv);

                double vBus, totalI, totalTau, elecW, mechW, meanOmega;
                coupler.StepCoupling(assembly, plan, Throttle, Steer, PowerOn, qvelBuf, ctrlBuf,
                    out vBus, out totalI, out totalTau, out elecW, out mechW, out meanOmega);

                BusVolts = vBus;
                TotalCurrentAmps = totalI;
                TotalTorqueNm = totalTau;
                ElectricalPowerWatts = elecW;
                MechanicalPowerWatts = mechW;
                MeanWheelRadPerSec = meanOmega;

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
            var ncon = Math.Max(0, Marshal.ReadInt32(data, MjDataNConOffset));

            double speedMps = 0;
            if (plan.HasRootFreeJoint && nv >= 3)
            {
                var qvelPtr = Marshal.ReadIntPtr(data, MjDataQVelOffset);
                if (qvelPtr != IntPtr.Zero)
                {
                    var vRoot = new double[3];
                    Marshal.Copy(qvelPtr, vRoot, 0, 3);
                    speedMps = Math.Sqrt(vRoot[0] * vRoot[0] + vRoot[1] * vRoot[1] + vRoot[2] * vRoot[2]);
                }
            }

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

            double pitchDeg = 0;
            double rollDeg = 0;
            if (poses.Length > 0)
            {
                ComputePitchRollDegrees(poses[0].Qw, poses[0].Qx, poses[0].Qy, poses[0].Qz, out pitchDeg, out rollDeg);
            }

            return new SimFrame
            {
                TimeSeconds = SimTimeSeconds,
                Throttle = Throttle,
                Steer = Steer,
                PowerOn = PowerOn,
                BusVolts = BusVolts,
                TotalCurrentAmps = TotalCurrentAmps,
                TotalTorqueNm = TotalTorqueNm,
                ElectricalPowerWatts = ElectricalPowerWatts,
                MechanicalPowerWatts = MechanicalPowerWatts,
                MeanWheelRadPerSec = MeanWheelRadPerSec,
                SpeedMps = speedMps,
                PitchDeg = pitchDeg,
                RollDeg = rollDeg,
                ContactCount = ncon,
                Poses = poses
            };
        }

        /// <summary>
        /// Converts a MuJoCo Z-up body quaternion (+X forward, +Y left, +Z up) into engineering pitch (nose-up positive)
        /// and roll (right-bank positive) angles in degrees.
        /// </summary>
        public static void ComputePitchRollDegrees(double qw, double qx, double qy, double qz, out double pitchDeg, out double rollDeg)
        {
            var norm2 = qw * qw + qx * qx + qy * qy + qz * qz;
            if (norm2 < 1e-12) { pitchDeg = 0; rollDeg = 0; return; }
            var invNorm = 1.0 / Math.Sqrt(norm2);
            qw *= invNorm; qx *= invNorm; qy *= invNorm; qz *= invNorm;

            // Nose-up pitch (+X tilting toward +Z corresponds to negative right-hand rotation around +Y)
            var sinPitch = -2.0 * (qw * qy - qz * qx);
            if (sinPitch > 1.0) sinPitch = 1.0;
            else if (sinPitch < -1.0) sinPitch = -1.0;
            pitchDeg = Math.Asin(sinPitch) * 180.0 / Math.PI;

            var sinrCosp = 2.0 * (qw * qx + qy * qz);
            var cosrCosp = 1.0 - 2.0 * (qx * qx + qy * qy);
            rollDeg = Math.Atan2(sinrCosp, cosrCosp) * 180.0 / Math.PI;
        }

        /// <summary>
        /// Runs a coupled MuJoCo 4.1.0 + electrical rollout on the assembly (honoring BlockEnvironment slope/friction/obstacles),
        /// optionally exports UTF-8 telemetry CSV, and reports engineering &amp; numerical stability metrics.
        /// </summary>
        public static BlockSimulationReport RunCoupledScenario(BlockAssembly assembly, double durationSeconds,
            double throttle = 1.0, double steer = 0.0, bool powerOn = true, string csvOutputPath = null)
        {
            if (assembly == null) throw new ArgumentNullException("assembly");
            if (!Circuit.Finite(durationSeconds) || durationSeconds <= 0 || durationSeconds > 60)
                throw new ArgumentException("仿真时长须在 (0, 60] 秒内。");

            var status = MuJoCoRuntime.Probe();
            if (!status.Available)
            {
                return new BlockSimulationReport
                {
                    Available = false,
                    Error = status.Message
                };
            }

            var plan = assembly.CompilePlan("scenario_run");
            using (var session = MuJoCoRuntime.CreateSession(plan))
            {
                const int substeps = 8; // 8 * 0.002s = 0.016s (~62.5 fps)
                var totalSteps = Math.Max(substeps, (int)Math.Round(durationSeconds / 0.002));
                var framesToRun = Math.Max(1, totalSteps / substeps);
                double minZ = double.MaxValue, maxZ = double.MinValue;
                double maxSpeed = 0, minBus = double.MaxValue, peakI = 0, peakTau = 0, sumElecW = 0, sumMechW = 0;
                double maxPitch = 0, maxRoll = 0;
                int maxContacts = 0;
                bool diverged = false;
                SimFrame last = null;

                for (var k = 0; k < framesToRun; k++)
                {
                    last = session.StepCoupled(assembly, throttle, steer, powerOn, substeps, true);
                    if (!Circuit.Finite(last.SpeedMps) || !Circuit.Finite(last.PitchDeg) || !Circuit.Finite(last.RollDeg) ||
                        !Circuit.Finite(last.BusVolts) || !Circuit.Finite(last.TotalCurrentAmps) || last.SpeedMps > 50.0)
                    {
                        diverged = true;
                    }
                    if (last.SpeedMps > maxSpeed) maxSpeed = last.SpeedMps;
                    if (last.BusVolts < minBus) minBus = last.BusVolts;
                    if (last.TotalCurrentAmps > peakI) peakI = last.TotalCurrentAmps;
                    if (last.TotalTorqueNm > peakTau) peakTau = last.TotalTorqueNm;
                    sumElecW += last.ElectricalPowerWatts;
                    sumMechW += last.MechanicalPowerWatts;
                    if (Math.Abs(last.PitchDeg) > maxPitch) maxPitch = Math.Abs(last.PitchDeg);
                    if (Math.Abs(last.RollDeg) > maxRoll) maxRoll = Math.Abs(last.RollDeg);
                    if (last.ContactCount > maxContacts) maxContacts = last.ContactCount;

                    if (last.Poses != null && last.Poses.Length > 0)
                    {
                        var p0 = last.Poses[0];
                        if (!Circuit.Finite(p0.X) || !Circuit.Finite(p0.Y) || !Circuit.Finite(p0.Z) ||
                            Math.Abs(p0.X) > 100.0 || Math.Abs(p0.Y) > 100.0 || Math.Abs(p0.Z) > 100.0 || p0.Z < -0.05)
                        {
                            diverged = true;
                        }
                        if (p0.Z < minZ) minZ = p0.Z;
                        if (p0.Z > maxZ) maxZ = p0.Z;
                    }
                }

                if (!string.IsNullOrWhiteSpace(csvOutputPath))
                {
                    SimTelemetryCsv.Export(csvOutputPath, session.RecordedFrames);
                }

                var hasPose = last != null && last.Poses != null && last.Poses.Length > 0;
                var nFrames = Math.Max(1, session.RecordedFrames.Count);
                return new BlockSimulationReport
                {
                    Available = true,
                    VersionString = session.VersionString,
                    FrameCount = session.RecordedFrames.Count,
                    SimulatedSeconds = last != null ? last.TimeSeconds : 0,
                    FinalX = hasPose ? last.Poses[0].X : 0,
                    FinalY = hasPose ? last.Poses[0].Y : 0,
                    FinalZ = hasPose ? last.Poses[0].Z : 0,
                    MinZ = minZ == double.MaxValue ? 0 : minZ,
                    MaxZ = maxZ == double.MinValue ? 0 : maxZ,
                    MaxSpeedMps = maxSpeed,
                    FinalSpeedMps = last != null ? last.SpeedMps : 0,
                    MinBusVolts = minBus == double.MaxValue ? 0 : minBus,
                    PeakCurrentAmps = peakI,
                    PeakTorqueNm = peakTau,
                    MeanElectricalPowerWatts = sumElecW / nFrames,
                    MeanMechanicalPowerWatts = sumMechW / nFrames,
                    FinalCurrentAmps = last != null ? last.TotalCurrentAmps : 0,
                    FinalTorqueNm = last != null ? last.TotalTorqueNm : 0,
                    MaxAbsPitchDeg = maxPitch,
                    MaxAbsRollDeg = maxRoll,
                    MaxContactCount = maxContacts,
                    HasNaNOrDivergence = diverged,
                    CsvPath = csvOutputPath
                };
            }
        }

        /// <summary>
        /// Re-executes the exact recorded control timeline from Reset() and verifies deterministic trajectory &amp; telemetry parity.
        /// </summary>
        public static double VerifyDeterministicReplayMaxDelta(BlockAssembly assembly, IList<SimFrame> recorded, int substepsPerFrame = 8)
        {
            if (assembly == null) throw new ArgumentNullException("assembly");
            if (recorded == null || recorded.Count == 0) return 0.0;
            var plan = assembly.CompilePlan("replay_verify");
            using (var session = MuJoCoRuntime.CreateSession(plan))
            {
                double maxDelta = 0.0;
                for (var i = 0; i < recorded.Count; i++)
                {
                    var exp = recorded[i];
                    var act = session.StepCoupled(assembly, exp.Throttle, exp.Steer, exp.PowerOn, substepsPerFrame, false);
                    maxDelta = Math.Max(maxDelta, Math.Abs(act.TimeSeconds - exp.TimeSeconds));
                    maxDelta = Math.Max(maxDelta, Math.Abs(act.SpeedMps - exp.SpeedMps));
                    maxDelta = Math.Max(maxDelta, Math.Abs(act.BusVolts - exp.BusVolts));
                    maxDelta = Math.Max(maxDelta, Math.Abs(act.TotalCurrentAmps - exp.TotalCurrentAmps));
                    maxDelta = Math.Max(maxDelta, Math.Abs(act.PitchDeg - exp.PitchDeg));
                    maxDelta = Math.Max(maxDelta, Math.Abs(act.RollDeg - exp.RollDeg));
                    maxDelta = Math.Max(maxDelta, Math.Abs(act.ContactCount - exp.ContactCount));
                    if (exp.Poses != null && act.Poses != null)
                    {
                        var n = Math.Min(exp.Poses.Length, act.Poses.Length);
                        for (var b = 0; b < n; b++)
                        {
                            maxDelta = Math.Max(maxDelta, Math.Abs(act.Poses[b].X - exp.Poses[b].X));
                            maxDelta = Math.Max(maxDelta, Math.Abs(act.Poses[b].Y - exp.Poses[b].Y));
                            maxDelta = Math.Max(maxDelta, Math.Abs(act.Poses[b].Z - exp.Poses[b].Z));
                        }
                    }
                }
                return maxDelta;
            }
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
