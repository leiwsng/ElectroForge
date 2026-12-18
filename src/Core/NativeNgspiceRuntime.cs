using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class NgspiceDllStatus
    {
        [DataMember(Name = "available")] public bool Available { get; set; }
        [DataMember(Name = "dllPath")] public string DllPath { get; set; }
        [DataMember(Name = "mode")] public string Mode { get; set; }
        [DataMember(Name = "message")] public string Message { get; set; }
    }

    /// <summary>
    /// In-process libngspice (ngspice.dll) P/Invoke bridge following official ngspice 47 sharedspice.h ABI.
    /// Eliminates external process spawn and temporary file I/O (~64-74 ms -> ~1-4 ms per solve),
    /// enabling smooth 30-60 FPS interactive 2D tuning and high-frequency SPICE checkpoints.
    /// Thread-safe via internal lock (libngspice maintains single simulation state per process).
    /// </summary>
    public static class NativeNgspiceRuntime
    {
        private const uint LoadWithAlteredSearchPath = 0x00000008;

        // ngspice dvec.h / sim.h SV_* vector type constants
        private const int SvNoType = 0;
        private const int SvTime = 1;
        private const int SvFrequency = 2;
        private const int SvVoltage = 3;
        private const int SvCurrent = 4;

        // ngspice VF_* flags
        private const short VfReal = 1;
        private const short VfComplex = 2;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hFile, uint dwFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [StructLayout(LayoutKind.Sequential)]
        private struct VectorInfoNative
        {
            public IntPtr v_name;
            public int v_type;
            public short v_flags;
            public IntPtr v_realdata;
            public IntPtr v_compdata;
            public int v_length;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int SendCharCallback(IntPtr output, int ident, IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int SendStatCallback(IntPtr status, int ident, IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int ControlledExitCallback(int exitStatus, [MarshalAs(UnmanagedType.I1)] bool immediateUnload, [MarshalAs(UnmanagedType.I1)] bool quitExit, int ident, IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int SendDataCallback(IntPtr vecValuesAll, int count, int ident, IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int SendInitDataCallback(IntPtr vecInfoAll, int ident, IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int BgThreadRunningCallback([MarshalAs(UnmanagedType.I1)] bool running, int ident, IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NgSpiceNoSpinitDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NgSpiceInitDelegate(
            IntPtr printfcn,
            IntPtr statfcn,
            IntPtr ngexit,
            IntPtr sdata,
            IntPtr sinitdata,
            IntPtr bgtrun,
            IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NgSpiceCommandDelegate([MarshalAs(UnmanagedType.LPStr)] string command);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NgSpiceCircDelegate(IntPtr[] circArray);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr NgSpiceCurPlotDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr NgSpiceAllVecsDelegate([MarshalAs(UnmanagedType.LPStr)] string plotName);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr NgGetVecInfoDelegate([MarshalAs(UnmanagedType.LPStr)] string vecName);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NgSpiceResetDelegate();

        private static readonly object SyncLock = new object();
        private static IntPtr dllHandle = IntPtr.Zero;
        private static string loadedDllPath;
        private static bool initialized;
        private static bool initFailed;
        private static string initError;

        // Pinned delegates so GC never collects native callbacks
        private static SendCharCallback sendCharCb;
        private static SendStatCallback sendStatCb;
        private static ControlledExitCallback exitCb;
        private static SendDataCallback sendDataCb;
        private static SendInitDataCallback sendInitDataCb;
        private static BgThreadRunningCallback bgRunningCb;

        private static NgSpiceCommandDelegate ngCommand;
        private static NgSpiceCircDelegate ngCirc;
        private static NgSpiceCurPlotDelegate ngCurPlot;
        private static NgSpiceAllVecsDelegate ngAllVecs;
        private static NgGetVecInfoDelegate ngGetVecInfo;
        private static NgSpiceResetDelegate ngReset;

        private static readonly List<string> CaptureLog = new List<string>();
        private static bool controlledExitTriggered;
        private static bool hasLoadedCircuitOnce;

        public static bool IsSubprocessForced()
        {
            var mode = Environment.GetEnvironmentVariable("ELECTROFORGE_NGSPICE_MODE");
            return string.Equals(mode, "subprocess", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(mode, "exe", StringComparison.OrdinalIgnoreCase);
        }

        public static string FindDll(string preferredSolverBinary = null)
        {
            if (IsSubprocessForced()) return null;

            var envDll = Environment.GetEnvironmentVariable("ELECTROFORGE_NGSPICE_DLL");
            if (!string.IsNullOrWhiteSpace(envDll))
            {
                var p = ResolveDllPath(envDll);
                if (p != null) return p;
            }

            // Look next to preferred solver binary (e.g. solver/bin/ngspice_con.exe -> solver/bin/ngspice.dll)
            if (!string.IsNullOrWhiteSpace(preferredSolverBinary))
            {
                try
                {
                    var binDir = File.Exists(preferredSolverBinary)
                        ? Path.GetDirectoryName(Path.GetFullPath(preferredSolverBinary))
                        : (Directory.Exists(preferredSolverBinary) ? Path.GetFullPath(preferredSolverBinary) : null);
                    var p = ResolveDllPath(binDir);
                    if (p != null) return p;
                }
                catch { }
            }

            var baseDir = (AppDomain.CurrentDomain.BaseDirectory ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var candidates = new[]
            {
                Path.Combine(baseDir, "ngspice.dll"),
                Path.Combine(baseDir, "solver", "bin", "ngspice.dll"),
                Path.Combine(baseDir, "..", "solver", "bin", "ngspice.dll"),
                Path.Combine(baseDir, "third_party", "ngspice-dll", "Spice64_dll", "dll-vs", "ngspice.dll")
            };
            foreach (var c in candidates)
            {
                try
                {
                    var full = Path.GetFullPath(c);
                    if (File.Exists(full)) return full;
                }
                catch { }
            }

            // Walk up to find repo root third_party/ngspice-dll/Spice64_dll/dll-vs/ngspice.dll
            var dir = baseDir;
            for (var i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
            {
                foreach (var rel in new[]
                {
                    Path.Combine(dir, "third_party", "ngspice-dll", "Spice64_dll", "dll-vs", "ngspice.dll"),
                    Path.Combine(dir, "third_party", "ngspice", "Spice64", "bin", "ngspice.dll")
                })
                {
                    if (File.Exists(rel)) return Path.GetFullPath(rel);
                }
                dir = Path.GetDirectoryName(dir);
            }
            return null;
        }

        private static string ResolveDllPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var trimmed = path.Trim().Trim('"');
            if (!Path.IsPathRooted(trimmed) || trimmed.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            var full = Path.GetFullPath(trimmed);
            if (File.Exists(full) && string.Equals(Path.GetFileName(full), "ngspice.dll", StringComparison.OrdinalIgnoreCase))
                return full;
            if (Directory.Exists(full))
            {
                foreach (var cand in new[]
                {
                    Path.Combine(full, "ngspice.dll"),
                    Path.Combine(full, "bin", "ngspice.dll"),
                    Path.Combine(full, "dll-vs", "ngspice.dll"),
                    Path.Combine(full, "Spice64_dll", "dll-vs", "ngspice.dll")
                })
                {
                    if (File.Exists(cand)) return Path.GetFullPath(cand);
                }
            }
            return null;
        }

        public static NgspiceDllStatus Probe(string preferredSolverBinary = null)
        {
            if (IsSubprocessForced())
            {
                return new NgspiceDllStatus
                {
                    Available = false,
                    Mode = "subprocess-forced",
                    Message = "已通过 ELECTROFORGE_NGSPICE_MODE=subprocess 强制使用外部子进程模式。"
                };
            }
            var dll = FindDll(preferredSolverBinary);
            if (dll == null)
            {
                return new NgspiceDllStatus
                {
                    Available = false,
                    Mode = "subprocess",
                    Message = "未检测到 ngspice.dll，当前使用外部子进程模式（ngspice_con.exe）。运行 setup-deps.ps1 可启用进程内 libngspice 加速。"
                };
            }
            lock (SyncLock)
            {
                if (EnsureInitializedLocked(dll))
                {
                    return new NgspiceDllStatus
                    {
                        Available = true,
                        DllPath = loadedDllPath,
                        Mode = "in-process-dll",
                        Message = "libngspice 进程内共享库就绪（" + loadedDllPath + "）。"
                    };
                }
                return new NgspiceDllStatus
                {
                    Available = false,
                    DllPath = dll,
                    Mode = "subprocess-fallback",
                    Message = "检测到 ngspice.dll 但初始化失败，已自动回退到子进程模式：" + (initError ?? "未知错误")
                };
            }
        }

        private static bool EnsureInitializedLocked(string dllPath)
        {
            if (initialized && !controlledExitTriggered) return true;
            if (initFailed && string.Equals(loadedDllPath, dllPath, StringComparison.OrdinalIgnoreCase)) return false;

            try
            {
                if (dllHandle == IntPtr.Zero)
                {
                    dllHandle = LoadLibraryEx(dllPath, IntPtr.Zero, LoadWithAlteredSearchPath);
                    if (dllHandle == IntPtr.Zero)
                    {
                        initFailed = true;
                        loadedDllPath = dllPath;
                        initError = "LoadLibraryEx 失败 (Win32=" + Marshal.GetLastWin32Error() + ")";
                        return false;
                    }
                    loadedDllPath = dllPath;
                }

                var ngInit = Resolve<NgSpiceInitDelegate>(dllHandle, "ngSpice_Init");
                ngCommand = Resolve<NgSpiceCommandDelegate>(dllHandle, "ngSpice_Command");
                ngCirc = Resolve<NgSpiceCircDelegate>(dllHandle, "ngSpice_Circ");
                ngCurPlot = Resolve<NgSpiceCurPlotDelegate>(dllHandle, "ngSpice_CurPlot");
                ngAllVecs = Resolve<NgSpiceAllVecsDelegate>(dllHandle, "ngSpice_AllVecs");
                ngGetVecInfo = Resolve<NgGetVecInfoDelegate>(dllHandle, "ngGet_Vec_Info");
                ngReset = TryResolve<NgSpiceResetDelegate>(dllHandle, "ngSpice_Reset");

                sendCharCb = OnSendChar;
                sendStatCb = OnSendStat;
                exitCb = OnControlledExit;
                sendDataCb = OnSendData;
                sendInitDataCb = OnSendInitData;
                bgRunningCb = OnBgThreadRunning;

                CaptureLog.Clear();
                controlledExitTriggered = false;
                var rc = ngInit(
                    Marshal.GetFunctionPointerForDelegate(sendCharCb),
                    Marshal.GetFunctionPointerForDelegate(sendStatCb),
                    Marshal.GetFunctionPointerForDelegate(exitCb),
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero);
                if (rc != 0)
                {
                    initFailed = true;
                    initError = "ngSpice_Init 返回错误码 " + rc;
                    return false;
                }
                ngCommand("set noaskquit");
                ngCommand("set nomoremode");
                initialized = true;
                initFailed = false;
                initError = null;
                return true;
            }
            catch (Exception ex)
            {
                initFailed = true;
                initError = ex.Message;
                return false;
            }
        }

        private static T Resolve<T>(IntPtr handle, string name) where T : class
        {
            var ptr = GetProcAddress(handle, name);
            if (ptr == IntPtr.Zero) throw new EntryPointNotFoundException("ngspice.dll 缺少导出函数 " + name);
            return Marshal.GetDelegateForFunctionPointer(ptr, typeof(T)) as T;
        }

        private static T TryResolve<T>(IntPtr handle, string name) where T : class
        {
            var ptr = GetProcAddress(handle, name);
            if (ptr == IntPtr.Zero) return null;
            return Marshal.GetDelegateForFunctionPointer(ptr, typeof(T)) as T;
        }

        private static int OnSendChar(IntPtr output, int ident, IntPtr userData)
        {
            if (output != IntPtr.Zero)
            {
                var line = Marshal.PtrToStringAnsi(output);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    if (CaptureLog.Count < 512) CaptureLog.Add(line);
                }
            }
            return 0;
        }

        private static int OnSendStat(IntPtr status, int ident, IntPtr userData) { return 0; }

        private static int OnControlledExit(int exitStatus, bool immediateUnload, bool quitExit, int ident, IntPtr userData)
        {
            controlledExitTriggered = true;
            return exitStatus;
        }

        private static int OnSendData(IntPtr vecValuesAll, int count, int ident, IntPtr userData) { return 0; }
        private static int OnSendInitData(IntPtr vecInfoAll, int ident, IntPtr userData) { return 0; }
        private static int OnBgThreadRunning(bool running, int ident, IntPtr userData) { return 0; }

        /// <summary>
        /// Executes a SpiceSolver project deck directly in-process via ngspice.dll without spawning
        /// a child process or touching disk. Returns null only if ngspice.dll is unavailable.
        /// </summary>
        internal static Simulation TryRun(string dllPath, string deckWithoutControl, string[] saveCurrents,
            Project project, string analysis, CancellationToken cancellation)
        {
            if (string.IsNullOrEmpty(dllPath)) return null;
            cancellation.ThrowIfCancellationRequested();

            lock (SyncLock)
            {
                if (!EnsureInitializedLocked(dllPath)) return null;
                cancellation.ThrowIfCancellationRequested();

                var watch = Stopwatch.StartNew();
                CaptureLog.Clear();
                controlledExitTriggered = false;

                // Clean up previous plots & circuit in-memory
                if (hasLoadedCircuitOnce)
                {
                    ngCommand("destroy all");
                    ngCommand("remcirc");
                }

                // Prepare line array terminated by .end and NULL
                var rawLines = deckWithoutControl.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                var deckLines = new List<string>(rawLines.Length + 4);
                foreach (var rawLine in rawLines)
                {
                    if (rawLine == null) continue;
                    var trimmed = rawLine.Trim();
                    if (trimmed.Equals(".end", StringComparison.OrdinalIgnoreCase)) continue;
                    deckLines.Add(rawLine);
                }
                if (analysis != "ac" && saveCurrents != null && saveCurrents.Length > 0)
                {
                    deckLines.Add(".save all " + string.Join(" ", saveCurrents));
                }
                deckLines.Add(".end");

                var unmanagedLines = new IntPtr[deckLines.Count + 1];
                try
                {
                    for (var i = 0; i < deckLines.Count; i++)
                        unmanagedLines[i] = Marshal.StringToHGlobalAnsi(deckLines[i]);
                    unmanagedLines[deckLines.Count] = IntPtr.Zero;

                    var circRc = ngCirc(unmanagedLines);
                    hasLoadedCircuitOnce = true;
                    if (circRc != 0)
                        throw new InvalidOperationException(BuildFriendlyFailureMessage(CaptureLog, "电路网表加载失败（ngSpice_Circ=" + circRc + "）。"));

                    cancellation.ThrowIfCancellationRequested();
                    var runRc = ngCommand("run");

                    var logLines = CaptureLog
                        .Select(l => StripStreamPrefix(l).Trim())
                        .Where(l => l.Length > 0)
                        .ToArray();

                    var failures = logLines.Where(line =>
                        line.StartsWith("Error", StringComparison.OrdinalIgnoreCase) ||
                        line.IndexOf("timestep too small", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        line.IndexOf("simulation(s) aborted", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        line.IndexOf("singular matrix", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        line.IndexOf("no such function", StringComparison.OrdinalIgnoreCase) >= 0).ToArray();

                    var curPlotPtr = ngCurPlot();
                    var plotName = curPlotPtr != IntPtr.Zero ? (Marshal.PtrToStringAnsi(curPlotPtr) ?? "") : "";

                    if (runRc != 0 || failures.Length > 0 || string.IsNullOrWhiteSpace(plotName) ||
                        string.Equals(plotName, "const", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(BuildFriendlyFailureMessage(failures.Length > 0 ? (IEnumerable<string>)failures : logLines, "求解失败。"));
                    }

                    var result = ReadCurrentPlotLocked(plotName, analysis);
                    result.Solver = "libngspice (in-process)";
                    result.ElapsedMilliseconds = watch.ElapsedMilliseconds;
                    result.Warnings = logLines.Where(line => line.IndexOf("warning", StringComparison.OrdinalIgnoreCase) >= 0)
                        .Distinct().Take(20).ToList();
                    return result;
                }
                finally
                {
                    for (var i = 0; i < deckLines.Count; i++)
                    {
                        if (unmanagedLines[i] != IntPtr.Zero) Marshal.FreeHGlobal(unmanagedLines[i]);
                    }
                    // Free plot vectors immediately to keep memory flat across thousands of live drags
                    try { ngCommand("destroy all"); } catch { }
                }
            }
        }

        private static string StripStreamPrefix(string line)
        {
            if (string.IsNullOrEmpty(line)) return "";
            if (line.StartsWith("stdout ", StringComparison.OrdinalIgnoreCase)) return line.Substring(7);
            if (line.StartsWith("stderr ", StringComparison.OrdinalIgnoreCase)) return line.Substring(7);
            return line;
        }

        internal static string BuildFriendlyFailureMessage(IEnumerable<string> rawLines, string fallbackTitle)
        {
            var lines = (rawLines ?? new string[0])
                .Select(l => StripStreamPrefix(l).Trim())
                .Where(l => l.Length > 0)
                .Distinct()
                .ToList();
            var joined = string.Join("\n", lines);
            var lower = joined.ToLowerInvariant();

            string hint = null;
            if (lower.Contains("singular matrix") || lower.Contains("check node"))
            {
                hint = "建议排查：电路中存在悬空节点、缺少接地 (0 / GND)、或纯电容/电压源串联导致无直流通路。请检查提示的节点是否已闭合到地。";
            }
            else if (lower.Contains("timestep too small"))
            {
                hint = "建议排查：非线性器件（二极管/三极管/电机）在瞬态切换时梯度过陡。尝试略微增大瞬态步长、在感性负载两端并联续流电阻，或检查是否存在电压源直连短路。";
            }
            else if (lower.Contains("voltage source and/or inductor loop") || lower.Contains("zero resistance"))
            {
                hint = "建议排查：检测到电压源/闭合开关/电感构成零电阻短路环路。请在回路中串联限流电阻或检查电源正负极是否被导线直接短接。";
            }
            else if (lower.Contains("no dc path to ground"))
            {
                hint = "建议排查：存在未接地的孤立子网络（例如变压器副边或悬空支路）。请将参考端接到地 (GND) 或通过高阻（如 1 MΩ）接地。";
            }

            var sb = new StringBuilder();
            sb.Append(fallbackTitle);
            if (!string.IsNullOrEmpty(hint))
            {
                sb.Append('\n').Append(hint);
            }
            if (lines.Count > 0)
            {
                sb.Append('\n').Append(string.Join("\n", lines.Take(8)));
            }
            return sb.ToString();
        }

        private static Simulation ReadCurrentPlotLocked(string plotName, string analysis)
        {
            var ac = analysis == "ac";
            var result = new Simulation
            {
                Analysis = analysis,
                Time = new List<double>(),
                Signals = new List<Signal>()
            };

            var vecsPtr = ngAllVecs(plotName);
            if (vecsPtr == IntPtr.Zero)
                throw new InvalidDataException("libngspice 未返回当前分析结果向量列表。");

            var vecNames = new List<string>();
            for (var i = 0; i < 2048; i++)
            {
                var namePtr = Marshal.ReadIntPtr(vecsPtr, i * IntPtr.Size);
                if (namePtr == IntPtr.Zero) break;
                var nm = Marshal.PtrToStringAnsi(namePtr);
                if (!string.IsNullOrEmpty(nm)) vecNames.Add(nm);
            }
            if (vecNames.Count == 0)
                throw new InvalidDataException("libngspice 分析结果为空。");

            Signal scaleSignal = null;
            var expectedPoints = -1;

            foreach (var rawName in vecNames)
            {
                var infoPtr = ngGetVecInfo(plotName + "." + rawName);
                if (infoPtr == IntPtr.Zero) infoPtr = ngGetVecInfo(rawName);
                if (infoPtr == IntPtr.Zero) continue;

                var info = (VectorInfoNative)Marshal.PtrToStructure(infoPtr, typeof(VectorInfoNative));
                var len = info.v_length;
                if (len <= 0 || len > 100000) continue;
                if (expectedPoints < 0) expectedPoints = len;

                var isComplex = (info.v_flags & VfComplex) != 0 || (info.v_compdata != IntPtr.Zero && info.v_realdata == IntPtr.Zero);
                var vType = info.v_type;
                var lowerName = rawName.ToLowerInvariant();

                var unit = vType == SvVoltage ? "V"
                    : vType == SvCurrent ? "A"
                    : vType == SvTime ? "s"
                    : vType == SvFrequency ? "Hz"
                    : (lowerName == "time" ? "s" : lowerName == "frequency" ? "Hz" : "");

                var isScale = (analysis == "tran" && (vType == SvTime || lowerName == "time")) ||
                              (ac && (vType == SvFrequency || lowerName == "frequency")) ||
                              (analysis == "dc" && (lowerName == "v-sweep" || lowerName == "sweep"));

                var normalizedName = NormalizeVectorName(rawName, vType, unit);
                var sig = new Signal
                {
                    Name = normalizedName,
                    Unit = unit,
                    Values = new List<double>(len),
                    Real = ac ? new List<double>(len) : null,
                    Imaginary = ac ? new List<double>(len) : null
                };

                if (isComplex && info.v_compdata != IntPtr.Zero)
                {
                    var buf = new double[len * 2];
                    Marshal.Copy(info.v_compdata, buf, 0, len * 2);
                    for (var p = 0; p < len; p++)
                    {
                        var re = buf[p * 2];
                        var im = buf[p * 2 + 1];
                        if (ac) sig.AddPhasor(re, im);
                        else
                        {
                            if (!Circuit.Finite(re)) throw new InvalidDataException("libngspice 返回了无效采样值。");
                            sig.Values.Add(re);
                        }
                    }
                }
                else if (info.v_realdata != IntPtr.Zero)
                {
                    var buf = new double[len];
                    Marshal.Copy(info.v_realdata, buf, 0, len);
                    for (var p = 0; p < len; p++)
                    {
                        var val = buf[p];
                        if (!Circuit.Finite(val)) throw new InvalidDataException("libngspice 返回了无效采样值。");
                        if (ac) sig.AddPhasor(val, 0.0);
                        else sig.Values.Add(val);
                    }
                }
                else
                {
                    continue;
                }

                if (isScale && scaleSignal == null)
                {
                    scaleSignal = sig;
                }
                else
                {
                    result.Signals.Add(sig);
                }
            }

            if (analysis == "tran")
            {
                if (scaleSignal == null || scaleSignal.Values.Count == 0)
                    throw new InvalidDataException("瞬态结果缺少时间坐标。");
                result.Time = scaleSignal.Values;
            }
            else if (ac)
            {
                if (scaleSignal == null || scaleSignal.Real == null || scaleSignal.Real.Count == 0 || scaleSignal.Real[0] <= 0)
                    throw new InvalidDataException("交流结果缺少递增的频率坐标。");
                for (var i = 1; i < scaleSignal.Real.Count; i++)
                {
                    if (scaleSignal.Real[i] <= scaleSignal.Real[i - 1])
                        throw new InvalidDataException("交流结果缺少递增的频率坐标。");
                }
                result.FrequencyHz = scaleSignal.Real;
            }
            else if (analysis == "dc")
            {
                if (scaleSignal == null || scaleSignal.Values.Count == 0)
                    throw new InvalidDataException("扫描结果缺少电压坐标。");
                result.SweepVolts = scaleSignal.Values;
            }
            else if (result.Signals.Count == 0)
            {
                throw new InvalidDataException("直流工作点分析未返回任何信号。");
            }

            return result;
        }

        private static string NormalizeVectorName(string rawName, int vType, string unit)
        {
            if (string.IsNullOrEmpty(rawName)) return rawName;
            var name = rawName.Trim();
            if (vType == SvCurrent || unit == "A")
            {
                if (name.StartsWith("i(@", StringComparison.OrdinalIgnoreCase))
                {
                    var bracket = name.IndexOf('[', 3);
                    if (bracket > 3) return "i(" + name.Substring(3, bracket - 3) + ")";
                }
                if (name.StartsWith("@", StringComparison.Ordinal))
                {
                    var bracket = name.IndexOf('[', 1);
                    if (bracket > 1) return "i(" + name.Substring(1, bracket - 1) + ")";
                }
                if (name.EndsWith("#branch", StringComparison.OrdinalIgnoreCase))
                {
                    return "i(" + name.Substring(0, name.Length - 7) + ")";
                }
                if (!name.StartsWith("i(", StringComparison.OrdinalIgnoreCase))
                    return "i(" + name + ")";
                return name;
            }
            if (vType == SvVoltage || unit == "V")
            {
                if (name.Equals("v-sweep", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("sweep", StringComparison.OrdinalIgnoreCase))
                    return name;
                if (!name.StartsWith("v(", StringComparison.OrdinalIgnoreCase))
                    return "v(" + name + ")";
                return name;
            }
            return name;
        }
    }
}
