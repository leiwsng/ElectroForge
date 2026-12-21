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
        private static int probeCount;

        public static int ProbeCount { get { return System.Threading.Interlocked.CompareExchange(ref probeCount, 0, 0); } }
        public static void ResetProbeCount() { System.Threading.Interlocked.Exchange(ref probeCount, 0); }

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

        private static readonly string ConfigFile = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "ElectroForge", "mujoco.txt");

        private static string ResolveDll(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var trimmed = path.Trim().Trim('"');
            if (!Path.IsPathRooted(trimmed) || trimmed.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            var full = Path.GetFullPath(trimmed);
            if (File.Exists(full) && string.Equals(Path.GetFileName(full), "mujoco.dll", StringComparison.OrdinalIgnoreCase))
                return full;
            if (Directory.Exists(full))
            {
                var direct = Path.Combine(full, "mujoco.dll");
                if (File.Exists(direct)) return Path.GetFullPath(direct);
                var nested = Path.Combine(full, "bin", "mujoco.dll");
                if (File.Exists(nested)) return Path.GetFullPath(nested);
            }
            return null;
        }

        public static void Configure(string path)
        {
            var resolved = ResolveDll(path);
            if (resolved == null)
                throw new FileNotFoundException("请选择有效的 mujoco.dll 或包含它的目录（需使用完整绝对路径）。");
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigFile));
            File.WriteAllText(ConfigFile, resolved);
        }

        public static void ClearConfiguration()
        {
            if (File.Exists(ConfigFile)) File.Delete(ConfigFile);
        }

        public static string FindDll()
        {
            string source;
            return FindDllWithSource(out source);
        }

        public static string FindDllWithSource(out string source)
        {
            if (string.Equals(Environment.GetEnvironmentVariable("ELECTROFORGE_DISABLE_MUJOCO"), "1", StringComparison.OrdinalIgnoreCase))
            {
                source = "disabled";
                return null;
            }
            var env = Environment.GetEnvironmentVariable("ELECTROFORGE_MUJOCO");
            if (!string.IsNullOrWhiteSpace(env))
            {
                var resolved = ResolveDll(env);
                if (resolved != null) { source = "env"; return resolved; }
                foreach (var c in new[] { env, Path.Combine(env, "mujoco.dll"), Path.Combine(env, "bin", "mujoco.dll") })
                    if (!string.IsNullOrEmpty(c) && File.Exists(c)) { source = "env"; return Path.GetFullPath(c); }
            }
            if (File.Exists(ConfigFile))
            {
                try
                {
                    var saved = ResolveDll(File.ReadAllText(ConfigFile));
                    if (saved != null) { source = "config"; return saved; }
                }
                catch { }
            }
            var baseDir = (AppDomain.CurrentDomain.BaseDirectory ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var bundled = new[]
            {
                Path.Combine(baseDir, "mujoco.dll"),
                Path.Combine(baseDir, "solver", "mujoco", "mujoco.dll"),
                Path.Combine(baseDir, "third_party", "mujoco", "bin", "mujoco.dll")
            };
            foreach (var c in bundled)
                if (!string.IsNullOrEmpty(c) && File.Exists(c)) { source = "bundled"; return Path.GetFullPath(c); }

            // Walk up to find repo root third_party/mujoco/bin/mujoco.dll
            var dir = baseDir;
            for (var i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
            {
                foreach (var c in new[] { Path.Combine(dir, "third_party", "mujoco", "bin", "mujoco.dll"), Path.Combine(dir, "third_party", "mujoco", "mujoco.dll") })
                    if (!string.IsNullOrEmpty(c) && File.Exists(c)) { source = "repo"; return Path.GetFullPath(c); }
                dir = Path.GetDirectoryName(dir);
            }
            source = "none";
            return null;
        }

        public static MuJoCoStatus Probe()
        {
            System.Threading.Interlocked.Increment(ref probeCount);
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
        public ActuatorBranchReading[] Branches;
        public DomainBusReading[] Domains;
        public SensorLiveReading[] Sensors;
        public string[] TrippedFuses;
        public bool HasPowerConflict;
        public string PowerWarning;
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
        [DataMember(Name = "initialX", EmitDefaultValue = false, Order = 25)] public double InitialX { get; set; }
        [DataMember(Name = "initialY", EmitDefaultValue = false, Order = 26)] public double InitialY { get; set; }
        [DataMember(Name = "initialZ", EmitDefaultValue = false, Order = 27)] public double InitialZ { get; set; }
        [DataMember(Name = "couplerName", EmitDefaultValue = false, Order = 28)] public string CouplerName { get; set; }
        [DataMember(Name = "hasPowerConflict", EmitDefaultValue = false, Order = 29)] public bool HasPowerConflict { get; set; }
        [DataMember(Name = "branches", EmitDefaultValue = false, Order = 30)] public List<ActuatorBranchSummary> Branches { get; set; }
        [DataMember(Name = "powerIssues", EmitDefaultValue = false, Order = 31)] public List<PowerTopologyIssue> PowerIssues { get; set; }
        [DataMember(Name = "bodyFinalPositions", EmitDefaultValue = false, Order = 32)] public List<BodyPositionSummary> BodyFinalPositions { get; set; }
        [DataMember(Name = "domains", EmitDefaultValue = false, Order = 33)] public List<DomainBusReading> Domains { get; set; }
        [DataMember(Name = "sensors", EmitDefaultValue = false, Order = 34)] public List<SensorLiveReading> Sensors { get; set; }
        [DataMember(Name = "trippedFuses", EmitDefaultValue = false, Order = 35)] public List<string> TrippedFuses { get; set; }
    }

    [DataContract]
    public sealed class ActuatorBranchSummary
    {
        [DataMember(Name = "actuatorIndex", Order = 1)] public int ActuatorIndex { get; set; }
        [DataMember(Name = "actuatorName", Order = 2)] public string ActuatorName { get; set; }
        [DataMember(Name = "blockId", Order = 3)] public string BlockId { get; set; }
        [DataMember(Name = "electricalBlockId", Order = 4)] public string ElectricalBlockId { get; set; }
        [DataMember(Name = "blockType", Order = 5)] public string BlockType { get; set; }
        [DataMember(Name = "kind", Order = 6)] public string Kind { get; set; }
        [DataMember(Name = "side", Order = 7)] public string Side { get; set; }
        [DataMember(Name = "chassisBodyName", EmitDefaultValue = false, Order = 8)] public string ChassisBodyName { get; set; }
        [DataMember(Name = "status", Order = 9)] public string Status { get; set; }
        [DataMember(Name = "domainId", Order = 10)] public int DomainId { get; set; }
        [DataMember(Name = "sourceBlockId", EmitDefaultValue = false, Order = 11)] public string SourceBlockId { get; set; }
        [DataMember(Name = "polarity", Order = 12)] public int Polarity { get; set; }
        [DataMember(Name = "reason", EmitDefaultValue = false, Order = 13)] public string Reason { get; set; }
        [DataMember(Name = "initialArmatureCurrentAmps", Order = 14)] public double InitialArmatureCurrentAmps { get; set; }
        [DataMember(Name = "initialActiveTorqueNm", Order = 15)] public double InitialActiveTorqueNm { get; set; }
        [DataMember(Name = "peakAbsArmatureCurrentAmps", Order = 16)] public double PeakAbsArmatureCurrentAmps { get; set; }
        [DataMember(Name = "peakSupplyCurrentAmps", Order = 17)] public double PeakSupplyCurrentAmps { get; set; }
        [DataMember(Name = "peakAbsActiveTorqueNm", Order = 18)] public double PeakAbsActiveTorqueNm { get; set; }
        [DataMember(Name = "peakAbsBrakingTorqueNm", Order = 19)] public double PeakAbsBrakingTorqueNm { get; set; }
        [DataMember(Name = "finalArmatureCurrentAmps", Order = 20)] public double FinalArmatureCurrentAmps { get; set; }
        [DataMember(Name = "finalActiveTorqueNm", Order = 21)] public double FinalActiveTorqueNm { get; set; }
        [DataMember(Name = "finalBrakingTorqueNm", Order = 22)] public double FinalBrakingTorqueNm { get; set; }
        [DataMember(Name = "finalWheelRadPerSec", Order = 23)] public double FinalWheelRadPerSec { get; set; }
    }

    [DataContract]
    public sealed class BodyPositionSummary
    {
        [DataMember(Name = "bodyName", Order = 1)] public string BodyName { get; set; }
        [DataMember(Name = "initialX", Order = 2)] public double InitialX { get; set; }
        [DataMember(Name = "initialY", Order = 3)] public double InitialY { get; set; }
        [DataMember(Name = "initialZ", Order = 4)] public double InitialZ { get; set; }
        [DataMember(Name = "finalX", Order = 5)] public double FinalX { get; set; }
        [DataMember(Name = "finalY", Order = 6)] public double FinalY { get; set; }
        [DataMember(Name = "finalZ", Order = 7)] public double FinalZ { get; set; }
        [DataMember(Name = "blockIds", Order = 8)] public List<string> BlockIds { get; set; }
    }

    [DataContract]
    public sealed class NgspiceBranchComparison
    {
        [DataMember(Name = "electricalBlockId", Order = 1)] public string ElectricalBlockId { get; set; }
        [DataMember(Name = "blockLabel", Order = 2)] public string BlockLabel { get; set; }
        [DataMember(Name = "status", Order = 3)] public string Status { get; set; }
        [DataMember(Name = "polarity", Order = 4)] public int Polarity { get; set; }
        [DataMember(Name = "armatureResistanceOhm", Order = 5)] public double ArmatureResistanceOhm { get; set; }
        [DataMember(Name = "speedRadPerSec", Order = 6)] public double SpeedRadPerSec { get; set; }
        [DataMember(Name = "realtimeCurrentAmps", Order = 7)] public double RealtimeCurrentAmps { get; set; }
        [DataMember(Name = "ngspiceCurrentAmps", Order = 8)] public double NgspiceCurrentAmps { get; set; }
        [DataMember(Name = "absDiffAmps", Order = 9)] public double AbsDiffAmps { get; set; }
        [DataMember(Name = "relativeDiff", Order = 10)] public double RelativeDiff { get; set; }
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
        [DataMember(Name = "comparisonMode", EmitDefaultValue = false)] public string ComparisonMode { get; set; }
        [DataMember(Name = "hasPowerConflict", EmitDefaultValue = false)] public bool HasPowerConflict { get; set; }
        [DataMember(Name = "powerIssues", EmitDefaultValue = false)] public List<PowerTopologyIssue> PowerIssues { get; set; }
        [DataMember(Name = "branchComparisons", EmitDefaultValue = false)] public List<NgspiceBranchComparison> BranchComparisons { get; set; }
        [DataMember(Name = "maxBranchAbsDiffAmps", EmitDefaultValue = false)] public double MaxBranchAbsDiffAmps { get; set; }
        [DataMember(Name = "maxBranchRelativeDiff", EmitDefaultValue = false)] public double MaxBranchRelativeDiff { get; set; }
        [DataMember(Name = "hasMotorLoad", EmitDefaultValue = false)] public bool HasMotorLoad { get; set; }
        [DataMember(Name = "closedMotorBranchCount", EmitDefaultValue = false)] public int ClosedMotorBranchCount { get; set; }
        [DataMember(Name = "applicability", EmitDefaultValue = false)] public string Applicability { get; set; }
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
        public ActuatorBranchReading[] LastBranchReadings { get; private set; }
        public DomainBusReading[] LastDomainReadings { get; private set; }
        public SensorLiveReading[] LastSensorReadings { get; private set; }
        public PowerTopologyReport LastPowerTopology { get; private set; }
        public List<SimFrame> RecordedFrames { get; private set; }
        public Dictionary<string, double> ControlChannels { get; private set; }
        public Dictionary<string, bool> DomainPowerOverrides { get; private set; }
        internal readonly Dictionary<string, double> FuseThermalAccumSeconds = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        internal readonly HashSet<string> TrippedFuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, bool> SensorLatchStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, double> StepperAngleRad = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, bool> StepperPrevStepHigh = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        internal LogicBlockRuntimeState LogicState = new LogicBlockRuntimeState();

        public void SetChannel(string name, double value)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            ControlChannels[name.Trim()] = Math.Max(-1.0, Math.Min(1.0, value));
        }

        public void ClearChannels() { ControlChannels.Clear(); }

        public void SetDomainPower(string key, bool on)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            DomainPowerOverrides[key.Trim()] = on;
        }

        public void ClearDomainPower() { DomainPowerOverrides.Clear(); }

        public double GetStepperAngleRad(string blockId)
        {
            double a;
            return !string.IsNullOrEmpty(blockId) && StepperAngleRad.TryGetValue(blockId, out a) ? a : 0.0;
        }

        public double GetLogicOutput(string blockId, string terminal = "OUT")
        {
            double v;
            return LogicState != null && !string.IsNullOrEmpty(blockId) &&
                LogicState.LastOutputs.TryGetValue(blockId + "." + (terminal ?? "OUT"), out v) ? v : 0.0;
        }

        public void ResetProtectionState()
        {
            FuseThermalAccumSeconds.Clear();
            TrippedFuses.Clear();
            SensorLatchStates.Clear();
            StepperAngleRad.Clear();
            StepperPrevStepHigh.Clear();
            LogicState = new LogicBlockRuntimeState();
        }

        internal MuJoCoSession(CompiledMachinePlan plan)
        {
            if (plan == null || string.IsNullOrWhiteSpace(plan.MjcfXml))
                throw new ArgumentException("编译后的机器方案无效。");
            this.plan = plan;
            PowerOn = true;
            RecordedFrames = new List<SimFrame>();
            ControlChannels = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            DomainPowerOverrides = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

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
                    if (plan.PowerTopology != null && act.PowerStatus != PowerConnectionStatus.Closed)
                        continue;
                    if (act.Kind == "wheel" || act.Kind == "linear")
                    {
                        var pol = act.PowerPolarity == 0 ? 1 : act.PowerPolarity;
                        ctrlBuf[act.Index] = act.Demand(Throttle, Steer) * act.MaxCtrl * pol;
                    }
                    else if (act.Kind == "hinge")
                    {
                        ctrlBuf[act.Index] = act.Demand(Throttle, Steer) * act.MaxCtrl;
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
            return StepCoupled(assembly, throttle, steer, powerOn, substeps, record, null, null);
        }

        public SimFrame StepCoupled(BlockAssembly assembly, double throttle, double steer, bool powerOn, int substeps, bool record,
            IDictionary<string, double> channels, IDictionary<string, bool> domainPower = null)
        {
            if (disposed) throw new ObjectDisposedException("MuJoCoSession");
            Throttle = Math.Max(-1.0, Math.Min(1.0, throttle));
            Steer = Math.Max(-1.0, Math.Min(1.0, steer));
            PowerOn = powerOn;

            var mergedChannels = ControlChannels.Count > 0 || (channels != null && channels.Count > 0)
                ? new Dictionary<string, double>(ControlChannels, StringComparer.OrdinalIgnoreCase)
                : null;
            if (channels != null)
            {
                if (mergedChannels == null) mergedChannels = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in channels) mergedChannels[kv.Key] = kv.Value;
            }
            var mergedDomPower = DomainPowerOverrides.Count > 0 || (domainPower != null && domainPower.Count > 0)
                ? new Dictionary<string, bool>(DomainPowerOverrides, StringComparer.OrdinalIgnoreCase)
                : null;
            if (domainPower != null)
            {
                if (mergedDomPower == null) mergedDomPower = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in domainPower) mergedDomPower[kv.Key] = kv.Value;
            }

            var ctrlPtr = nu > 0 ? Marshal.ReadIntPtr(data, MjDataCtrlOffset) : IntPtr.Zero;
            var qvelPtr = nv > 0 ? Marshal.ReadIntPtr(data, MjDataQVelOffset) : IntPtr.Zero;
            var coupler = MechanicalPluginRegistry.DefaultCoupler;
            var contextual = coupler as IContextElectromechanicalCoupler;
            var detailed = coupler as IDetailedElectromechanicalCoupler;

            for (var s = 0; s < substeps; s++)
            {
                if (qvelPtr != IntPtr.Zero && nv > 0) Marshal.Copy(qvelPtr, qvelBuf, 0, nv);

                var ctx = new CouplingStepContext
                {
                    ControlChannels = mergedChannels,
                    DomainPowerOverrides = mergedDomPower,
                    TrippedFuseBlockIds = TrippedFuses,
                    StepDtSeconds = 0.002
                };

                var liveSensors = ClosedLoopFeedback.EvaluateBeforeCoupling(assembly, plan, this, ctx, qvelBuf);
                LastSensorReadings = liveSensors;

                double vBus, totalI, totalTau, elecW, mechW, meanOmega;
                if (contextual != null)
                {
                    ActuatorBranchReading[] branchReadings;
                    DomainBusReading[] domainReadings;
                    PowerTopologyReport topo;
                    contextual.StepCouplingWithContext(assembly, plan, Throttle, Steer, PowerOn, ctx, qvelBuf, ctrlBuf,
                        out vBus, out totalI, out totalTau, out elecW, out mechW, out meanOmega,
                        out branchReadings, out domainReadings, out topo);
                    ClosedLoopFeedback.UpdateProtectionAfterCoupling(assembly, plan, this, branchReadings, domainReadings, 0.002);
                    LastBranchReadings = branchReadings;
                    LastDomainReadings = domainReadings;
                    LastPowerTopology = topo;
                }
                else if (detailed != null)
                {
                    ActuatorBranchReading[] branchReadings;
                    PowerTopologyReport topo;
                    detailed.StepCouplingDetailed(assembly, plan, Throttle, Steer, PowerOn, qvelBuf, ctrlBuf,
                        out vBus, out totalI, out totalTau, out elecW, out mechW, out meanOmega, out branchReadings, out topo);
                    LastBranchReadings = branchReadings;
                    LastDomainReadings = null;
                    LastPowerTopology = topo;
                }
                else
                {
                    coupler.StepCoupling(assembly, plan, Throttle, Steer, PowerOn, qvelBuf, ctrlBuf,
                        out vBus, out totalI, out totalTau, out elecW, out mechW, out meanOmega);
                    LastBranchReadings = null;
                    LastDomainReadings = null;
                    LastPowerTopology = plan.PowerTopology;
                }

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

        /// <summary>
        /// Cross-checks real-time coupled electrical state against authoritative ngspice_con DC stall solve
        /// with fixed source internal resistance, armature resistance, polarity, and omega = 0 rad/s.
        /// </summary>
        public static CoupledVerificationReport VerifyWithNgspice(BlockAssembly assembly, ISolver solver)
        {
            var report = new CoupledVerificationReport
            {
                ComparisonMode = "dc-stall-fixed-params",
                ModelScopeNote = "固定电源内阻、绕组电阻、接线极性与零转速（ω=0 rad/s 堵转直流稳态，u=1.0）下，按有效供电域与支路逐一对照真实 ngspice_con 稳态电流；启动峰值与稳态电流属于不同工况，冲突或未支持拓扑会显式拒绝求解。",
                PowerIssues = new List<PowerTopologyIssue>(),
                BranchComparisons = new List<NgspiceBranchComparison>()
            };
            try
            {
                if (assembly == null) throw new ArgumentNullException("assembly");
                if (solver == null) throw new ArgumentNullException("solver");
                assembly.Validate();

                var topo = BlockPowerTopology.Analyze(assembly, true);
                report.HasPowerConflict = topo.HasBlockingConflict;
                report.PowerIssues = topo.Issues ?? new List<PowerTopologyIssue>();

                if (topo.HasBlockingConflict)
                {
                    var errIssue = report.PowerIssues.FirstOrDefault(i => string.Equals(i.Severity, "error", StringComparison.OrdinalIgnoreCase))
                        ?? report.PowerIssues.FirstOrDefault();
                    report.NgspiceSolved = false;
                    report.Applicability = "power_conflict";
                    report.Error = errIssue != null ? errIssue.Message : "检测到供电拓扑冲突或未支持的多电源拓扑，已停止求解。";
                    return report;
                }

                var plan = assembly.CompilePlan("ngspice_stall_check");
                var nu = plan.Actuators != null ? plan.Actuators.Count : 0;
                var ctrl = new double[Math.Max(1, nu)];
                var qvel = new double[128];

                double vBus = 0, totalI = 0, totalTau = 0, elecW = 0, mechW = 0, meanOmega = 0;
                ActuatorBranchReading[] branchReadings = null;
                PowerTopologyReport evalTopo = topo;
                var coupler = MechanicalPluginRegistry.DefaultCoupler;
                var detailed = coupler as IDetailedElectromechanicalCoupler;
                if (detailed != null)
                {
                    detailed.StepCouplingDetailed(assembly, plan, 1.0, 0.0, true, qvel, ctrl,
                        out vBus, out totalI, out totalTau, out elecW, out mechW, out meanOmega, out branchReadings, out evalTopo);
                }
                else
                {
                    coupler.StepCoupling(assembly, plan, 1.0, 0.0, true, qvel, ctrl,
                        out vBus, out totalI, out totalTau, out elecW, out mechW, out meanOmega);
                }
                report.RealtimeBusVolts = vBus;
                report.RealtimeCurrentAmps = totalI;

                var blockMap = assembly.Instances != null
                    ? assembly.Instances.Where(b => b != null).ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, BlockInstance>(StringComparer.OrdinalIgnoreCase);

                var readingByBlockId = new Dictionary<string, ActuatorBranchReading>(StringComparer.OrdinalIgnoreCase);
                if (branchReadings != null)
                {
                    foreach (var br in branchReadings)
                    {
                        if (br == null) continue;
                        var key = !string.IsNullOrEmpty(br.ElectricalBlockId) ? br.ElectricalBlockId : br.BlockId;
                        if (!string.IsNullOrEmpty(key) && !readingByBlockId.ContainsKey(key))
                            readingByBlockId[key] = br;
                    }
                }

                // Collect active closed domains that power at least one closed motor/linear branch
                var closedDomains = new HashSet<int>();
                var closedMotorBranches = new List<MotorBranchTopology>();
                var totalMotorLoads = 0;
                if (evalTopo != null && evalTopo.Branches != null)
                {
                    foreach (var b in evalTopo.Branches)
                    {
                        if (b == null) continue;
                        if (!BlockPowerTopology.IsMotorLoad(b.BlockType)) continue;
                        totalMotorLoads++;
                        if (b.Status == PowerConnectionStatus.Closed && b.DomainId >= 0)
                        {
                            closedDomains.Add(b.DomainId);
                            closedMotorBranches.Add(b);
                        }
                    }
                }
                report.HasMotorLoad = totalMotorLoads > 0;
                report.ClosedMotorBranchCount = closedMotorBranches.Count;

                var ngBranchCurrentByBlock = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                if (totalMotorLoads == 0)
                {
                    report.Applicability = "no_motor_load";
                    report.NgspiceSolved = false;
                    report.NgspiceSuppliedWatts = 0.0;
                    report.NgspiceBatteryCurrentAmps = 0.0;
                    report.Error = "当前 3D 装配不包含电机执行器支路，机电耦合校核不适用；纯电路直流结果请使用「同步 2D 并电气校核」或切换到 2D 原理图按 F5 求解。";
                    return report;
                }
                else if (closedDomains.Count == 0)
                {
                    report.Applicability = "open_or_unpowered";
                    report.NgspiceSolved = true;
                    report.NgspiceSuppliedWatts = 0.0;
                    report.NgspiceBatteryCurrentAmps = 0.0;
                }
                else
                {
                    report.Applicability = "applicable";
                    var stallProj = Project.Create("Forge3D Fixed-Parameter DC Stall Verification");
                    var domPosNet = new Dictionary<int, string>();
                    var domGndNet = new Dictionary<int, string>();
                    var domIndex = 0;

                    foreach (var domId in closedDomains.OrderBy(id => id))
                    {
                        var dom = evalTopo.GetDomain(domId);
                        if (dom == null || dom.Status != PowerConnectionStatus.Closed) continue;
                        var emfNet = "dom_" + domIndex + "_emf";
                        var posNet = "dom_" + domIndex + "_pos";
                        // ngspice needs a single ground reference "0"; isolated domains can share "0" without cross-talk
                        // because each domain has only one terminal pair tied to "0" (KCL sum at floating return == 0).
                        var gndNet = domIndex == 0 ? "0" : ("dom_" + domIndex + "_gnd");
                        if (domIndex > 0)
                            stallProj.Add(Circuit.Resistor, gndNet, "0", 1e9);

                        stallProj.Add(Circuit.Battery, dom.InternalResistanceOhm > 0 ? emfNet : posNet, gndNet, dom.OpenCircuitVoltageV);
                        if (dom.InternalResistanceOhm > 0)
                            stallProj.Add(Circuit.Resistor, emfNet, posNet, dom.InternalResistanceOhm);
                        if (dom.ShuntConductanceSiemens > 1e-12)
                            stallProj.Add(Circuit.Resistor, posNet, gndNet, 1.0 / dom.ShuntConductanceSiemens);

                        domPosNet[domId] = posNet;
                        domGndNet[domId] = gndNet;
                        domIndex++;
                    }

                    var motorPartMap = new Dictionary<string, Part>(StringComparer.OrdinalIgnoreCase);
                    foreach (var b in closedMotorBranches)
                    {
                        string posNet, gndNet;
                        if (!domPosNet.TryGetValue(b.DomainId, out posNet) || !domGndNet.TryGetValue(b.DomainId, out gndNet))
                            continue;
                        BlockInstance motorInst = null;
                        blockMap.TryGetValue(b.ElectricalBlockId, out motorInst);
                        double ra, keM, ktM, gear, eff, loadNm, maxNm;
                        MechanicalPhysicsCalculator.ResolveMotorParams(motorInst, out ra, out keM, out ktM, out gear, out eff, out loadNm, out maxNm);
                        var raEff = ra + b.SeriesResistanceOhm;
                        var pNode = b.Polarity >= 0 ? posNet : gndNet;
                        var nNode = b.Polarity >= 0 ? gndNet : posNet;
                        var rPart = stallProj.Add(Circuit.Resistor, pNode, nNode, raEff);
                        motorPartMap[b.ElectricalBlockId] = rPart;
                    }

                    var opSim = solver.Run(stallProj, "op");
                    var pwr = PowerReport.Calculate(stallProj, solver);
                    report.NgspiceSolved = true;
                    report.NgspiceSuppliedWatts = pwr.SuppliedWatts;
                    report.NgspiceBatteryCurrentAmps = pwr.Branches
                        .Where(br => br.Part != null && br.Part.StartsWith("V", StringComparison.OrdinalIgnoreCase) && br.Amps.HasValue)
                        .Sum(br => Math.Abs(br.Amps.Value));

                    foreach (var kv in motorPartMap)
                    {
                        var curSig = SimulationProbes.Current(opSim, kv.Value);
                        ngBranchCurrentByBlock[kv.Key] = (curSig != null && curSig.Values.Count > 0) ? curSig.Values[0] : 0.0;
                    }
                }

                double maxAbsDiff = 0.0, maxRelDiff = 0.0;
                if (evalTopo != null && evalTopo.Branches != null)
                {
                    foreach (var b in evalTopo.Branches)
                    {
                        if (b == null || !BlockPowerTopology.IsMotorLoad(b.BlockType)) continue;
                        BlockInstance motorInst = null;
                        blockMap.TryGetValue(b.ElectricalBlockId, out motorInst);
                        double ra, keM, ktM, gear, eff, loadNm, maxNm;
                        MechanicalPhysicsCalculator.ResolveMotorParams(motorInst, out ra, out keM, out ktM, out gear, out eff, out loadNm, out maxNm);
                        var raEff = ra + b.SeriesResistanceOhm;

                        ActuatorBranchReading brReading = null;
                        readingByBlockId.TryGetValue(b.ElectricalBlockId, out brReading);
                        var rtI = brReading != null ? brReading.ArmatureCurrentAmps : 0.0;
                        double ngI = 0.0;
                        ngBranchCurrentByBlock.TryGetValue(b.ElectricalBlockId, out ngI);

                        var absDiff = Math.Abs(rtI - ngI);
                        var relDiff = absDiff / Math.Max(1e-6, Math.Abs(ngI));
                        if (absDiff > maxAbsDiff) maxAbsDiff = absDiff;
                        if (relDiff > maxRelDiff) maxRelDiff = relDiff;

                        report.BranchComparisons.Add(new NgspiceBranchComparison
                        {
                            ElectricalBlockId = b.ElectricalBlockId,
                            BlockLabel = b.BlockLabel,
                            Status = b.StatusCode,
                            Polarity = b.Polarity,
                            ArmatureResistanceOhm = raEff,
                            SpeedRadPerSec = 0.0,
                            RealtimeCurrentAmps = rtI,
                            NgspiceCurrentAmps = ngI,
                            AbsDiffAmps = absDiff,
                            RelativeDiff = relDiff
                        });
                    }
                }

                report.MaxBranchAbsDiffAmps = maxAbsDiff;
                report.MaxBranchRelativeDiff = maxRelDiff;
                var denom = Math.Max(1e-6, report.NgspiceBatteryCurrentAmps);
                report.RelativeCurrentDiff = Math.Abs(report.RealtimeCurrentAmps - report.NgspiceBatteryCurrentAmps) / denom;
            }
            catch (Exception ex)
            {
                report.NgspiceSolved = false;
                report.Error = ex.Message;
            }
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

            var hasConflict = LastPowerTopology != null && LastPowerTopology.HasBlockingConflict;
            string powerWarn = null;
            if (LastPowerTopology != null && LastPowerTopology.Issues != null && LastPowerTopology.Issues.Count > 0)
            {
                var firstErr = LastPowerTopology.Issues.FirstOrDefault(i => string.Equals(i.Severity, "error", StringComparison.OrdinalIgnoreCase))
                    ?? LastPowerTopology.Issues[0];
                powerWarn = firstErr != null ? firstErr.Message : null;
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
                Poses = poses,
                Branches = LastBranchReadings,
                Domains = LastDomainReadings,
                Sensors = LastSensorReadings,
                TrippedFuses = TrippedFuses.Count > 0 ? TrippedFuses.OrderBy(x => x).ToArray() : null,
                HasPowerConflict = hasConflict,
                PowerWarning = powerWarn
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
            return RunCoupledScenario(assembly, durationSeconds, throttle, steer, powerOn, csvOutputPath, null, null);
        }

        public static BlockSimulationReport RunCoupledScenario(BlockAssembly assembly, double durationSeconds,
            double throttle, double steer, bool powerOn, string csvOutputPath,
            IDictionary<string, double> controlChannels, IDictionary<string, bool> domainPower = null)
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
                var fInit = session.CaptureFrame();
                double initX = 0, initY = 0, initZ = 0;
                if (fInit.Poses != null && fInit.Poses.Length > 0)
                {
                    initX = fInit.Poses[0].X;
                    initY = fInit.Poses[0].Y;
                    initZ = fInit.Poses[0].Z;
                }

                double minZ = double.MaxValue, maxZ = double.MinValue;
                double maxSpeed = 0, minBus = double.MaxValue, peakI = 0, peakTau = 0, sumElecW = 0, sumMechW = 0;
                double maxPitch = 0, maxRoll = 0;
                int maxContacts = 0;
                bool diverged = false;
                SimFrame last = null;

                var branchSummaries = new Dictionary<int, ActuatorBranchSummary>();
                bool capturedInitialBranch = false;
                if (plan.Actuators != null)
                {
                    foreach (var act in plan.Actuators)
                    {
                        branchSummaries[act.Index] = new ActuatorBranchSummary
                        {
                            ActuatorIndex = act.Index,
                            ActuatorName = act.Name,
                            BlockId = act.BlockId,
                            ElectricalBlockId = act.ElectricalBlockId,
                            BlockType = act.BlockType,
                            Kind = act.Kind,
                            Side = act.Side,
                            ChassisBodyName = act.ChassisBodyName,
                            Status = BlockPowerTopology.StatusToCode(act.PowerStatus),
                            DomainId = act.PowerDomainId,
                            SourceBlockId = act.PowerSourceBlockId,
                            Polarity = act.PowerPolarity,
                            Reason = act.PowerReason
                        };
                    }
                }

                for (var k = 0; k < framesToRun; k++)
                {
                    last = session.StepCoupled(assembly, throttle, steer, powerOn, substeps, true, controlChannels, domainPower);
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

                    if (last.Branches != null)
                    {
                        for (var bi = 0; bi < last.Branches.Length; bi++)
                        {
                            var br = last.Branches[bi];
                            if (br == null) continue;
                            ActuatorBranchSummary sum;
                            if (!branchSummaries.TryGetValue(br.ActuatorIndex, out sum))
                            {
                                sum = new ActuatorBranchSummary
                                {
                                    ActuatorIndex = br.ActuatorIndex,
                                    ActuatorName = br.ActuatorName,
                                    BlockId = br.BlockId,
                                    ElectricalBlockId = br.ElectricalBlockId,
                                    BlockType = br.BlockType,
                                    Kind = br.Kind,
                                    Side = br.Side,
                                    ChassisBodyName = br.ChassisBodyName
                                };
                                branchSummaries[br.ActuatorIndex] = sum;
                            }
                            sum.Status = br.Status;
                            sum.DomainId = br.DomainId;
                            sum.SourceBlockId = br.SourceBlockId;
                            sum.Polarity = br.Polarity;
                            sum.Reason = br.Reason;
                            if (!capturedInitialBranch)
                            {
                                sum.InitialArmatureCurrentAmps = br.ArmatureCurrentAmps;
                                sum.InitialActiveTorqueNm = br.ActiveTorqueNm;
                            }
                            if (Math.Abs(br.ArmatureCurrentAmps) > sum.PeakAbsArmatureCurrentAmps)
                                sum.PeakAbsArmatureCurrentAmps = Math.Abs(br.ArmatureCurrentAmps);
                            if (br.SupplyCurrentAmps > sum.PeakSupplyCurrentAmps)
                                sum.PeakSupplyCurrentAmps = br.SupplyCurrentAmps;
                            if (Math.Abs(br.ActiveTorqueNm) > sum.PeakAbsActiveTorqueNm)
                                sum.PeakAbsActiveTorqueNm = Math.Abs(br.ActiveTorqueNm);
                            if (Math.Abs(br.BrakingTorqueNm) > sum.PeakAbsBrakingTorqueNm)
                                sum.PeakAbsBrakingTorqueNm = Math.Abs(br.BrakingTorqueNm);
                            sum.FinalArmatureCurrentAmps = br.ArmatureCurrentAmps;
                            sum.FinalActiveTorqueNm = br.ActiveTorqueNm;
                            sum.FinalBrakingTorqueNm = br.BrakingTorqueNm;
                            sum.FinalWheelRadPerSec = br.WheelRadPerSec;
                        }
                        capturedInitialBranch = true;
                    }

                    if (last.Poses != null && last.Poses.Length > 0)
                    {
                        var p0 = last.Poses[0];
                        var slopeSurfaceZ = Math.Abs(plan.SlopeDegrees) > 1e-4
                            ? p0.X * Math.Tan(plan.SlopeDegrees * Math.PI / 180.0)
                            : 0.0;
                        if (!Circuit.Finite(p0.X) || !Circuit.Finite(p0.Y) || !Circuit.Finite(p0.Z) ||
                            Math.Abs(p0.X) > 100.0 || Math.Abs(p0.Y) > 100.0 || Math.Abs(p0.Z) > 100.0 ||
                            p0.Z < slopeSurfaceZ - 0.15)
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

                var bodyPositions = new List<BodyPositionSummary>();
                if (plan.Bodies != null && last != null && last.Poses != null)
                {
                    var nb = Math.Min(plan.Bodies.Count, last.Poses.Length);
                    for (var bi = 0; bi < nb; bi++)
                    {
                        var initPose = (fInit.Poses != null && bi < fInit.Poses.Length) ? fInit.Poses[bi] : new BodyPose();
                        var finPose = last.Poses[bi];
                        bodyPositions.Add(new BodyPositionSummary
                        {
                            BodyName = plan.Bodies[bi].BodyName,
                            InitialX = initPose.X,
                            InitialY = initPose.Y,
                            InitialZ = initPose.Z,
                            FinalX = finPose.X,
                            FinalY = finPose.Y,
                            FinalZ = finPose.Z,
                            BlockIds = plan.Bodies[bi].Blocks != null
                                ? plan.Bodies[bi].Blocks.Select(b => b.Id).ToList()
                                : new List<string>()
                        });
                    }
                }

                var topo = session.LastPowerTopology ?? plan.PowerTopology;
                var hasPose = last != null && last.Poses != null && last.Poses.Length > 0;
                var nFrames = Math.Max(1, session.RecordedFrames.Count);
                return new BlockSimulationReport
                {
                    Available = true,
                    VersionString = session.VersionString,
                    FrameCount = session.RecordedFrames.Count,
                    SimulatedSeconds = last != null ? last.TimeSeconds : 0,
                    InitialX = initX,
                    InitialY = initY,
                    InitialZ = initZ,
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
                    CsvPath = csvOutputPath,
                    CouplerName = MechanicalPluginRegistry.DefaultCoupler.Name,
                    HasPowerConflict = topo != null && topo.HasBlockingConflict,
                    Branches = branchSummaries.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList(),
                    PowerIssues = topo != null && topo.Issues != null ? topo.Issues : new List<PowerTopologyIssue>(),
                    BodyFinalPositions = bodyPositions,
                    Domains = last != null && last.Domains != null ? last.Domains.ToList() : null,
                    Sensors = last != null && last.Sensors != null ? last.Sensors.ToList() : null,
                    TrippedFuses = last != null && last.TrippedFuses != null ? last.TrippedFuses.ToList() : null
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
                    if (exp.Branches != null && act.Branches != null)
                    {
                        var nb = Math.Min(exp.Branches.Length, act.Branches.Length);
                        for (var j = 0; j < nb; j++)
                        {
                            if (exp.Branches[j] == null || act.Branches[j] == null) continue;
                            maxDelta = Math.Max(maxDelta, Math.Abs(act.Branches[j].ArmatureCurrentAmps - exp.Branches[j].ArmatureCurrentAmps));
                            maxDelta = Math.Max(maxDelta, Math.Abs(act.Branches[j].ActiveTorqueNm - exp.Branches[j].ActiveTorqueNm));
                        }
                    }
                }
                return maxDelta;
            }
        }

        internal BodyPose[] ReadLivePoses(out int contactCount)
        {
            contactCount = Math.Max(0, Marshal.ReadInt32(data, MjDataNConOffset));
            var xposPtr = Marshal.ReadIntPtr(data, MjDataXPosOffset);
            var xquatPtr = Marshal.ReadIntPtr(data, MjDataXQuatOffset);
            var poses = new BodyPose[plan.Bodies.Count];
            var tmpPos = new double[3];
            var tmpQuat = new double[4];
            for (var i = 0; i < plan.Bodies.Count; i++)
            {
                var bid = bodyIds[i];
                var pose = new BodyPose { BodyName = plan.Bodies[i].BodyName, Qw = 1 };
                if (bid >= 0 && bid < nbody && xposPtr != IntPtr.Zero && xquatPtr != IntPtr.Zero)
                {
                    Marshal.Copy(IntPtr.Add(xposPtr, bid * 3 * sizeof(double)), tmpPos, 0, 3);
                    Marshal.Copy(IntPtr.Add(xquatPtr, bid * 4 * sizeof(double)), tmpQuat, 0, 4);
                    pose.X = tmpPos[0]; pose.Y = tmpPos[1]; pose.Z = tmpPos[2];
                    pose.Qw = tmpQuat[0]; pose.Qx = tmpQuat[1]; pose.Qy = tmpQuat[2]; pose.Qz = tmpQuat[3];
                }
                poses[i] = pose;
            }
            return poses;
        }

        public void Reset()
        {
            if (disposed) return;
            mjResetData(model, data);
            SimTimeSeconds = 0;
            RecordedFrames.Clear();
            ResetProtectionState();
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
