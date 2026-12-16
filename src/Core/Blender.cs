using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class Solid
    {
        [DataMember(Name="shape")] public string Shape;
        [DataMember(Name="size")] public double[] Size;
        [DataMember(Name="center")] public double[] Center;
        [DataMember(Name="rotation", EmitDefaultValue=false)] public double[] Rotation;
        [DataMember(Name="color", EmitDefaultValue=false)] public double[] Color;

        internal void Validate()
        {
            if ((Shape != "box" && Shape != "cylinder" && Shape != "sphere") ||
                Size == null || Size.Length != 3 || !Size.All(x => x >= .0001 && x <= 5) ||
                Center == null || Center.Length != 3 || !Center.All(x => Math.Abs(x) <= 5) ||
                (Rotation != null && (Rotation.Length != 3 || !Rotation.All(x => Math.Abs(x) <= 100))) ||
                (Color != null && (Color.Length != 3 || !Color.All(x => Circuit.Finite(x) && x >= 0.0 && x <= 1.0))))
                throw new InvalidDataException("需要 box/cylinder/sphere，size 为 0.0001–5 米，center 为 ±5 米，rotation 为弧度，可选 color 为 [0,1] RGB 三元组。");
        }
    }

    [DataContract]
    public sealed class BlenderMesh
    {
        [DataMember(Name="vertices")] public double[] Vertices;
        [DataMember(Name="indices")] public int[] Indices;
        [DataMember(Name="parts")] public Solid[] Parts;

        internal static void Check(Solid[] parts)
        {
            if (parts == null || parts.Length < 1 || parts.Length > 16 || parts.Any(p => p == null))
                throw new InvalidDataException("需要 1–16 个实体。");
            foreach (var p in parts) p.Validate();
        }

        internal void Validate()
        {
            Check(Parts);
            if (Vertices == null || Vertices.Length < 9 || Vertices.Length > 12000 || Vertices.Length % 3 != 0 ||
                !Vertices.All(x => Math.Abs(x) <= 10) || Indices == null || Indices.Length < 3 ||
                Indices.Length > 24000 || Indices.Length % 3 != 0 || Indices.Any(i => i < 0 || i >= Vertices.Length / 3))
                throw new InvalidDataException("Blender 三角网格无效。");
        }
    }

    [DataContract]
    public sealed class BlenderStatus
    {
        [DataMember(Name = "available", Order = 1)] public bool Available { get; set; }
        [DataMember(Name = "source", Order = 2)] public string Source { get; set; }
        [DataMember(Name = "path", EmitDefaultValue = false, Order = 3)] public string Path { get; set; }
    }

    public sealed class BlenderPlugin : IElectroForgePlugin
    {
        public string Id { get { return "electroforge.blender"; } }
        public int ApiVersion { get { return 1; } }
        public void Register(IPluginHost host)
        {
            host.AgentTool("status", (project, json) => Json.ToString(GetStatus()));
            host.AgentTool("render", (project, json) =>
            {
                if (string.IsNullOrWhiteSpace(json) || !json.TrimStart().StartsWith("[", StringComparison.Ordinal))
                    throw new InvalidDataException("请传入 Solid[] JSON 数组，例如 [{\"shape\":\"box\",\"size\":[0.04,0.02,0.02],\"center\":[0,0,0]}]");
                return Render(Json.FromString<Solid[]>(json), Path.GetTempPath(), CancellationToken.None);
            });
        }

        private static readonly string Config = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "ElectroForge", "blender.txt");

        private static string ResolveExe(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var trimmed = path.Trim().Trim('"');
            if (!Path.IsPathRooted(trimmed) || trimmed.StartsWith(@"\", StringComparison.Ordinal)) return null;
            var full = Path.GetFullPath(trimmed);
            if (File.Exists(full) && string.Equals(Path.GetFileName(full), "blender.exe", StringComparison.OrdinalIgnoreCase))
                return full;
            if (Directory.Exists(full))
            {
                var nested = Path.Combine(full, "blender.exe");
                if (File.Exists(nested)) return Path.GetFullPath(nested);
            }
            return null;
        }

        public static void Configure(string path)
        {
            var resolved = ResolveExe(path);
            if (resolved == null)
                throw new FileNotFoundException("请选择受信任的 blender.exe 或包含它的目录（需使用完整绝对路径）。");
            Directory.CreateDirectory(Path.GetDirectoryName(Config));
            File.WriteAllText(Config, resolved);
        }

        public static void ClearConfiguration()
        {
            if (File.Exists(Config)) File.Delete(Config);
        }

        public static BlenderStatus GetStatus()
        {
            try
            {
                string source;
                var resolved = Locate(out source);
                return new BlenderStatus
                {
                    Available = resolved != null,
                    Source = source ?? "none",
                    Path = resolved
                };
            }
            catch (IOException) { return new BlenderStatus { Available = false, Source = "none" }; }
            catch (UnauthorizedAccessException) { return new BlenderStatus { Available = false, Source = "none" }; }
            catch (ArgumentException) { return new BlenderStatus { Available = false, Source = "none" }; }
            catch (NotSupportedException) { return new BlenderStatus { Available = false, Source = "none" }; }
        }

        public static string Find()
        {
            return GetStatus().Path;
        }

        private static string Locate(out string source)
        {
            var env = Environment.GetEnvironmentVariable("ELECTROFORGE_BLENDER");
            if (!string.IsNullOrWhiteSpace(env))
            {
                var resolved = ResolveExe(env);
                source = resolved != null ? "env" : "none";
                return resolved;
            }
            if (File.Exists(Config))
            {
                var saved = ResolveExe(File.ReadAllText(Config));
                if (saved != null)
                {
                    source = "config";
                    return saved;
                }
            }
            var bin = AppDomain.CurrentDomain.BaseDirectory;
            var foundation = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation");
            var folders = new[] { Path.Combine(bin, "Blender"), Path.Combine(bin, @"..\Blender") }
                .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));
            if (Directory.Exists(foundation))
                folders = folders.Concat(Directory.GetDirectories(foundation, "Blender *").OrderByDescending(s => s));
            foreach (var folder in folders)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(folder)) continue;
                    var trimmed = folder.Trim().Trim('"');
                    if (!Path.IsPathRooted(trimmed) || trimmed.StartsWith(@"\", StringComparison.Ordinal)) continue;
                    var candidate = Path.Combine(trimmed, "blender.exe");
                    if (File.Exists(candidate))
                    {
                        source = "auto";
                        return Path.GetFullPath(candidate);
                    }
                }
                catch (ArgumentException) { }
            }
            source = "none";
            return null;
        }

        public static string Render(Solid[] parts, string parent, CancellationToken token)
        {
            return Render(parts, parent, token, false);
        }

        public static string Render(Solid[] parts, string parent, CancellationToken token, bool triView)
        {
            BlenderMesh.Check(parts);
            token.ThrowIfCancellationRequested();
            var exe = Find();
            if (exe == null)
                throw new FileNotFoundException("找不到 Blender，请设置环境变量 ELECTROFORGE_BLENDER、运行 CLI blender-config 或在桌面「更多 → 设置 Blender 路径…」指定 blender.exe。");
            var dir = Path.Combine(Path.GetFullPath(parent), "blender-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var worker = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".py");
            var ok = false;
            try
            {
                Json.Save(Path.Combine(dir, "parts.json"), parts);
                using (var source = typeof(BlenderPlugin).Assembly.GetManifestResourceStream("ElectroForge.blender.py"))
                using (var output = File.Open(worker, FileMode.CreateNew)) source.CopyTo(output);
                var extraFlag = triView ? " --triview" : "";
                var start = new ProcessStartInfo(exe, "--background --factory-startup --disable-autoexec --python-exit-code 1 --python \"" +
                    worker + "\" -- \"" + dir + "\"" + extraFlag) {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe),
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var proc = Process.Start(start))
                {
                    var stdout = proc.StandardOutput.ReadToEndAsync();
                    var stderr = proc.StandardError.ReadToEndAsync();
                    var timer = Stopwatch.StartNew();
                    while (!proc.WaitForExit(200))
                    {
                        if (!token.IsCancellationRequested && timer.Elapsed.TotalSeconds < 100) continue;
                        proc.Kill();
                        proc.WaitForExit();
                        token.ThrowIfCancellationRequested();
                        throw new TimeoutException("Blender 超时。");
                    }
                    proc.WaitForExit();
                    if (proc.ExitCode != 0)
                    {
                        var detail = stdout.Result + stderr.Result;
                        throw new InvalidDataException("Blender " + proc.ExitCode + " " + detail.Substring(Math.Max(0, detail.Length - 1200)));
                    }
                }
                var required = triView
                    ? new[] { "model.blend", "model.obj", "preview.png", "preview_triview.png", "mesh.json" }
                    : new[] { "model.blend", "model.obj", "preview.png", "mesh.json" };
                foreach (var file in required)
                {
                    var full = Path.Combine(dir, file);
                    if (!File.Exists(full) || new FileInfo(full).Length == 0)
                        throw new InvalidDataException("Blender 未生成有效输出：" + file);
                }
                ok = true;
                return dir;
            }
            finally
            {
                if (File.Exists(worker))
                {
                    try { File.Delete(worker); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                if (!ok && Directory.Exists(dir))
                {
                    try { Directory.Delete(dir, true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        public static string Model(BlockAssembly assembly, string id, Solid[] parts, string parent, CancellationToken token)
        {
            return Model(assembly, id, parts, parent, token, false);
        }

        public static string Model(BlockAssembly assembly, string id, Solid[] parts, string parent, CancellationToken token, bool triView)
        {
            var block = assembly == null ? null : assembly.Instances.SingleOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));
            if (block == null) throw new InvalidDataException("请先读取装配并选择已有 blockId。");
            var dir = Render(parts, parent, token, triView);
            var mesh = Json.FromString<BlenderMesh>(File.ReadAllText(Path.Combine(dir, "mesh.json")));
            mesh.Parts = parts;
            mesh.Validate();
            token.ThrowIfCancellationRequested();
            block.VisualMesh = mesh;
            return dir;
        }

        /// <summary>
        /// Exports the entire assembly visual geometry (custom Blender VisualMesh when attached,
        /// standard SI box geometry otherwise) to Wavefront OBJ format (meters, +Z up).
        /// Works offline with zero Blender dependency.
        /// </summary>
        public static string ExportAssemblyObj(BlockAssembly assembly)
        {
            if (assembly == null) throw new ArgumentNullException("assembly");
            assembly.Validate();
            var g = assembly.GridMeters > 0 ? assembly.GridMeters : BlockAssembly.DefaultGrid;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("# ElectroForge Assembly Visual Export (SI meters, +Z up)");
            sb.AppendLine("# Visual reference only; physical/electrical parameters remain governed by BlockAssembly.");
            var vBase = 1;
            var idx = 0;
            foreach (var b in assembly.Instances ?? new System.Collections.Generic.List<BlockInstance>())
            {
                var sz = BlockAssembly.EffectiveSize(b);
                var cx = (b.X + sz[0] * 0.5) * g;
                var cy = (b.Y + sz[1] * 0.5) * g;
                var cz = (b.Z + sz[2] * 0.5) * g;
                sb.AppendLine("o " + b.Type + "_" + (idx++));

                if (b.VisualMesh != null && b.VisualMesh.Vertices != null && b.VisualMesh.Indices != null)
                {
                    var ex = BlockOrientation.RotateVector(b.Orient, 1, 0, 0);
                    var ey = BlockOrientation.RotateVector(b.Orient, 0, 1, 0);
                    var ez = BlockOrientation.RotateVector(b.Orient, 0, 0, 1);
                    var verts = b.VisualMesh.Vertices;
                    var tris = b.VisualMesh.Indices;
                    for (var i = 0; i < verts.Length; i += 3)
                    {
                        var x = verts[i]; var y = verts[i + 1]; var z = verts[i + 2];
                        var wx = cx + ex[0] * x + ey[0] * y + ez[0] * z;
                        var wy = cy + ex[1] * x + ey[1] * y + ez[1] * z;
                        var wz = cz + ex[2] * x + ey[2] * y + ez[2] * z;
                        sb.AppendFormat(inv, "v {0:0.######} {1:0.######} {2:0.######}\n", wx, wy, wz);
                    }
                    for (var i = 0; i < tris.Length; i += 3)
                    {
                        sb.AppendFormat(inv, "f {0} {1} {2}\n", vBase + tris[i], vBase + tris[i + 1], vBase + tris[i + 2]);
                    }
                    vBase += verts.Length / 3;
                }
                else
                {
                    var hx = sz[0] * 0.5 * g;
                    var hy = sz[1] * 0.5 * g;
                    var hz = sz[2] * 0.5 * g;
                    double[,] c =
                    {
                        { cx - hx, cy - hy, cz - hz }, { cx + hx, cy - hy, cz - hz },
                        { cx + hx, cy + hy, cz - hz }, { cx - hx, cy + hy, cz - hz },
                        { cx - hx, cy - hy, cz + hz }, { cx + hx, cy - hy, cz + hz },
                        { cx + hx, cy + hy, cz + hz }, { cx - hx, cy + hy, cz + hz }
                    };
                    for (var k = 0; k < 8; k++)
                        sb.AppendFormat(inv, "v {0:0.######} {1:0.######} {2:0.######}\n", c[k, 0], c[k, 1], c[k, 2]);
                    int[,] faces =
                    {
                        {0,2,1},{0,3,2}, {4,5,6},{4,6,7},
                        {0,1,5},{0,5,4}, {2,3,7},{2,7,6},
                        {0,4,7},{0,7,3}, {1,2,6},{1,6,5}
                    };
                    for (var f = 0; f < 12; f++)
                        sb.AppendFormat(inv, "f {0} {1} {2}\n", vBase + faces[f, 0], vBase + faces[f, 1], vBase + faces[f, 2]);
                    vBase += 8;
                }
            }
            return sb.ToString();
        }

        public static void ExportAssemblyObjToFile(BlockAssembly assembly, string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("OBJ 导出路径不能为空。");
            var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(filePath, ExportAssemblyObj(assembly), new System.Text.UTF8Encoding(false));
        }
    }
}
