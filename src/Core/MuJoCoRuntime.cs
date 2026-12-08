using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
        private delegate IntPtr MjLoadXmlDelegate(
            [MarshalAs(UnmanagedType.LPStr)] string filename,
            IntPtr vfs,
            [Out] byte[] error,
            int errorSize);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr MjMakeDataDelegate(IntPtr model);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void MjStepDelegate(IntPtr model, IntPtr data);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void MjDeleteDataDelegate(IntPtr data);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void MjDeleteModelDelegate(IntPtr model);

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
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            candidates.Add(Path.Combine(baseDir, "mujoco.dll"));
            candidates.Add(Path.Combine(baseDir, "solver", "mujoco", "mujoco.dll"));
            candidates.Add(Path.Combine(baseDir, "third_party", "mujoco", "bin", "mujoco.dll"));

            // Walk up to find repo root third_party/mujoco/bin/mujoco.dll
            var dir = baseDir;
            for (var i = 0; i < 4 && !string.IsNullOrEmpty(dir); i++)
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
                    Message = "未检测到 mujoco.dll。请从 MuJoCo 官方 Release 下载 Windows x86_64 包（如 mujoco-3.2.x-windows-x86_64.zip），将 bin\\mujoco.dll 放入 third_party\\mujoco\\bin\\ 或设置环境变量 ELECTROFORGE_MUJOCO。"
                };
            }

            var handle = LoadLibrary(dll);
            if (handle == IntPtr.Zero)
            {
                return new MuJoCoStatus
                {
                    Available = false,
                    DllPath = dll,
                    Message = "找到 mujoco.dll 但加载失败（Win32 错误码 " + Marshal.GetLastWin32Error() + "），请确认是否为 x64 版本且已安装 VC++ 运行库。"
                };
            }
            try
            {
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
                var vStr = (v / 100) + "." + ((v / 10) % 10) + "." + (v % 10);
                return new MuJoCoStatus
                {
                    Available = true,
                    DllPath = dll,
                    Version = v,
                    VersionString = vStr,
                    Message = "MuJoCo " + vStr + " 就绪（" + dll + "）。"
                };
            }
            finally
            {
                FreeLibrary(handle);
            }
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

            var tmpXml = Path.Combine(Path.GetTempPath(), "ef_mj_" + Guid.NewGuid().ToString("N") + ".xml");
            File.WriteAllText(tmpXml, mjcfXml, new UTF8Encoding(false));
            var handle = LoadLibrary(status.DllPath);
            if (handle == IntPtr.Zero)
                return new MuJoCoStepResult { Available = false, Error = "加载 mujoco.dll 失败。" };

            var model = IntPtr.Zero;
            var data = IntPtr.Zero;
            try
            {
                var loadXml = GetFn<MjLoadXmlDelegate>(handle, "mj_loadXML");
                var makeData = GetFn<MjMakeDataDelegate>(handle, "mj_makeData");
                var step = GetFn<MjStepDelegate>(handle, "mj_step");
                var deleteData = GetFn<MjDeleteDataDelegate>(handle, "mj_deleteData");
                var deleteModel = GetFn<MjDeleteModelDelegate>(handle, "mj_deleteModel");

                var errBuf = new byte[1024];
                model = loadXml(tmpXml, IntPtr.Zero, errBuf, errBuf.Length);
                if (model == IntPtr.Zero)
                {
                    var errText = Encoding.UTF8.GetString(errBuf).TrimEnd('\0').Trim();
                    return new MuJoCoStepResult
                    {
                        Available = true,
                        VersionString = status.VersionString,
                        ModelLoaded = false,
                        Error = "MuJoCo 加载 MJCF 失败：" + errText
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
                FreeLibrary(handle);
                if (File.Exists(tmpXml)) File.Delete(tmpXml);
            }
        }

        private static T GetFn<T>(IntPtr handle, string name) where T : class
        {
            var ptr = GetProcAddress(handle, name);
            if (ptr == IntPtr.Zero) throw new MissingMethodException("mujoco.dll 缺少导出函数 " + name);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(ptr, typeof(T));
        }
    }
}
