using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class EngineeringPackageEntry
    {
        [DataMember(Name = "name", Order = 1)] public string Name { get; set; }
        [DataMember(Name = "bytes", Order = 2)] public long Bytes { get; set; }
        [DataMember(Name = "sha256", Order = 3)] public string Sha256 { get; set; }
    }

    [DataContract]
    public sealed class EngineeringPackageManifest
    {
        [DataMember(Name = "projectName", Order = 1)] public string ProjectName { get; set; }
        [DataMember(Name = "zipPath", Order = 2)] public string ZipPath { get; set; }
        [DataMember(Name = "createdUtc", Order = 3)] public string CreatedUtc { get; set; }
        [DataMember(Name = "blockCount", Order = 4)] public int BlockCount { get; set; }
        [DataMember(Name = "wireCount", Order = 5)] public int WireCount { get; set; }
        [DataMember(Name = "constraintCount", Order = 6)] public int ConstraintCount { get; set; }
        [DataMember(Name = "customVisualCount", Order = 7)] public int CustomVisualCount { get; set; }
        [DataMember(Name = "hasTelemetry", Order = 8)] public bool HasTelemetry { get; set; }
        [DataMember(Name = "hasObj", Order = 9)] public bool HasObj { get; set; }
        [DataMember(Name = "hasPreviewImage", Order = 10)] public bool HasPreviewImage { get; set; }
        [DataMember(Name = "entries", Order = 11)] public List<EngineeringPackageEntry> Entries { get; set; }
    }

    /// <summary>
    /// B3.2 Self-contained engineering review/submission package exporter (.zip):
    /// bundles .efproj + BOM.csv + assembly.obj + optional telemetry.csv / preview.png + SHA-256 SUMMARY.md.
    /// </summary>
    public static class EngineeringPackageExporter
    {
        private static readonly UTF8Encoding Utf8Bom = new UTF8Encoding(true);
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static EngineeringPackageManifest ExportZip(
            Project project,
            string zipPath,
            IList<SimFrame> telemetryFrames = null,
            string optionalPreviewPngPath = null)
        {
            if (project == null) throw new ArgumentNullException("project");
            if (string.IsNullOrWhiteSpace(zipPath)) throw new ArgumentException("请指定输出压缩包路径。", "zipPath");

            var fullZip = Path.GetFullPath(zipPath);
            var parent = Path.GetDirectoryName(fullZip);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            var blocks = project.Blocks;
            var hasBlocks = blocks != null && blocks.Instances != null && blocks.Instances.Count > 0;
            var entries = new List<EngineeringPackageEntry>();

            var tmp = fullZip + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, true, Encoding.UTF8))
                    {
                        // 1. Self-contained .efproj
                        var projJson = Json.ToString(project);
                        entries.Add(WriteTextEntry(archive, "project.efproj", projJson, Utf8NoBom));

                        // 2. BOM.csv
                        var bomCsv = BuildBomCsv(project);
                        entries.Add(WriteTextEntry(archive, "BOM.csv", bomCsv, Utf8Bom));

                        // 3. assembly.obj (offline, no Blender required)
                        var hasObj = false;
                        if (hasBlocks)
                        {
                            var objText = BlenderPlugin.ExportAssemblyObj(blocks);
                            entries.Add(WriteTextEntry(archive, "assembly.obj", objText, Utf8NoBom));
                            hasObj = true;
                        }

                        // 4. Optional telemetry.csv
                        var hasTelemetry = false;
                        if (telemetryFrames != null && telemetryFrames.Count > 0)
                        {
                            var csvText = SimTelemetryCsv.Format(telemetryFrames);
                            entries.Add(WriteTextEntry(archive, "telemetry.csv", csvText, Utf8Bom));
                            hasTelemetry = true;
                        }

                        // 5. Optional preview image
                        var hasPreview = false;
                        if (!string.IsNullOrWhiteSpace(optionalPreviewPngPath) && File.Exists(optionalPreviewPngPath))
                        {
                            var imgBytes = File.ReadAllBytes(optionalPreviewPngPath);
                            entries.Add(WriteBinaryEntry(archive, "preview.png", imgBytes));
                            hasPreview = true;
                        }

                        // 6. SUMMARY.md with SHA-256 inventory
                        var summaryMd = BuildSummaryMarkdown(project, entries, hasTelemetry, hasObj, hasPreview);
                        entries.Add(WriteTextEntry(archive, "SUMMARY.md", summaryMd, Utf8NoBom));

                        var manifest = new EngineeringPackageManifest
                        {
                            ProjectName = project.Name ?? "ElectroForge 工程",
                            ZipPath = fullZip,
                            CreatedUtc = DateTime.UtcNow.ToString("o"),
                            BlockCount = hasBlocks ? blocks.Instances.Count : 0,
                            WireCount = blocks != null && blocks.Wires != null ? blocks.Wires.Count : 0,
                            ConstraintCount = blocks != null && blocks.Constraints != null ? blocks.Constraints.Count : 0,
                            CustomVisualCount = hasBlocks ? blocks.Instances.Count(b => b != null && b.VisualMesh != null) : 0,
                            HasTelemetry = hasTelemetry,
                            HasObj = hasObj,
                            HasPreviewImage = hasPreview,
                            Entries = entries
                        };
                        entries.Add(WriteTextEntry(archive, "manifest.json", Json.ToString(manifest), Utf8NoBom));
                    }
                    fs.Flush(true);
                }

                if (File.Exists(fullZip)) File.Replace(tmp, fullZip, null);
                else File.Move(tmp, fullZip);

                return new EngineeringPackageManifest
                {
                    ProjectName = project.Name ?? "ElectroForge 工程",
                    ZipPath = fullZip,
                    CreatedUtc = DateTime.UtcNow.ToString("o"),
                    BlockCount = hasBlocks ? blocks.Instances.Count : 0,
                    WireCount = blocks != null && blocks.Wires != null ? blocks.Wires.Count : 0,
                    ConstraintCount = blocks != null && blocks.Constraints != null ? blocks.Constraints.Count : 0,
                    CustomVisualCount = hasBlocks ? blocks.Instances.Count(b => b != null && b.VisualMesh != null) : 0,
                    HasTelemetry = telemetryFrames != null && telemetryFrames.Count > 0,
                    HasObj = hasBlocks,
                    HasPreviewImage = !string.IsNullOrWhiteSpace(optionalPreviewPngPath) && File.Exists(optionalPreviewPngPath),
                    Entries = entries
                };
            }
            finally
            {
                if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
            }
        }

        private static EngineeringPackageEntry WriteTextEntry(ZipArchive archive, string name, string text, Encoding encoding)
        {
            var bytes = encoding.GetBytes(text ?? "");
            return WriteBinaryEntry(archive, name, bytes);
        }

        private static EngineeringPackageEntry WriteBinaryEntry(ZipArchive archive, string name, byte[] bytes)
        {
            var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
            using (var s = entry.Open())
                s.Write(bytes, 0, bytes.Length);
            return new EngineeringPackageEntry
            {
                Name = name,
                Bytes = bytes.Length,
                Sha256 = ComputeSha256(bytes)
            };
        }

        private static string ComputeSha256(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(bytes);
                var sb = new StringBuilder(hash.Length * 2);
                for (var i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static string BuildBomCsv(Project project)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("Category,TypeOrKind,Name,Material,Quantity,UnitMassKg,TotalMassKg");
            if (project.Blocks != null && project.Blocks.Instances != null && project.Blocks.Instances.Count > 0)
            {
                var groups = project.Blocks.Instances
                    .GroupBy(b => (b.Type ?? "") + "|" + (b.MaterialId ?? ""), StringComparer.OrdinalIgnoreCase)
                    .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
                foreach (var g in groups)
                {
                    var sample = g.First();
                    BlockDefinition def;
                    var name = BlockCatalog.TryGet(sample.Type, out def) ? def.Name : (sample.Type ?? "零件");
                    var gMeters = project.Blocks.GridMeters > 0 ? project.Blocks.GridMeters : BlockAssembly.DefaultGrid;
                    var unitMass = def != null ? MechanicalPhysicsCalculator.ComputeProperties(sample, gMeters).MassKg : 0.0;
                    var mat = string.IsNullOrWhiteSpace(sample.MaterialId) ? (def != null ? def.DefaultMaterialId : "default") : sample.MaterialId;
                    var qty = g.Count();
                    sb.AppendLine(string.Format(inv, "3DBlock,{0},{1},{2},{3},{4:0.####},{5:0.####}",
                        CsvEscape(sample.Type), CsvEscape(name), CsvEscape(mat), qty, unitMass, unitMass * qty));
                }
            }
            if (project.Parts != null && project.Parts.Count > 0)
            {
                var pGroups = project.Parts
                    .GroupBy(p => (p.Kind ?? "") + "|" + (p.Value.ToString("G6", inv)), StringComparer.OrdinalIgnoreCase)
                    .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
                foreach (var g in pGroups)
                {
                    var p = g.First();
                    sb.AppendLine(string.Format(inv, "2DPart,{0},{1},-,{2},0,0",
                        CsvEscape(p.Kind), CsvEscape(p.Kind + " (" + p.Value.ToString("G6", inv) + ")"), g.Count()));
                }
            }
            return sb.ToString();
        }

        private static string CsvEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        private static string BuildSummaryMarkdown(
            Project project,
            IList<EngineeringPackageEntry> entries,
            bool hasTelemetry,
            bool hasObj,
            bool hasPreview)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("# ElectroForge 工程数据包摘要");
            sb.AppendLine();
            sb.AppendLine("- **工程名称**：" + (project.Name ?? "未命名工程"));
            if (!string.IsNullOrWhiteSpace(project.BenchmarkKey))
                sb.AppendLine("- **工程基准标识**：`" + project.BenchmarkKey + "` (规则版本 v" + project.BenchmarkRuleVersion + ")");
            sb.AppendLine("- **导出时间 (UTC)**：" + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("- **2D 原理图元件 / 导线**：" +
                (project.Parts == null ? 0 : project.Parts.Count) + " / " +
                (project.Wires == null ? 0 : project.Wires.Count));

            if (project.Blocks != null && project.Blocks.Instances != null && project.Blocks.Instances.Count > 0)
            {
                var s = project.Blocks.Summarize();
                var stab = project.Blocks.ComputeStability();
                var customVis = project.Blocks.Instances.Count(b => b != null && b.VisualMesh != null);
                sb.AppendLine("- **3D 积木 / 导线 / 机械约束**：" + s.BlockCount + " / " + s.WireCount + " / " + s.JointCount);
                sb.AppendLine("- **自定义外观零件数（VisualMesh）**：" + customVis);
                sb.AppendLine("- **总质量**：" + s.TotalMassKg.ToString("0.000", inv) + " kg");
                sb.AppendLine(string.Format(inv, "- **质心 (m)**：({0:0.000}, {1:0.000}, {2:0.000})", s.ComX, s.ComY, s.ComZ));
                sb.AppendLine("- **抗倾稳定裕度**：" + StabilitySummary.FormatMarginMm(stab.StabilityMarginMeters, includePositiveSign: true));
            }
            sb.AppendLine();
            sb.AppendLine("## 包含文件与 SHA-256 校验");
            sb.AppendLine();
            sb.AppendLine("| 文件名 | 大小 (Bytes) | SHA-256 |");
            sb.AppendLine("| --- | ---: | --- |");
            foreach (var e in entries)
                sb.AppendLine(string.Format(inv, "| `{0}` | {1} | `{2}` |", e.Name, e.Bytes, e.Sha256));
            if (!hasTelemetry)
                sb.AppendLine("\n> 注：导出时尚未包含试跑遥测帧，因此未附带 `telemetry.csv`；运行一次 3D 物理试跑后再导出即可自动附带。");
            if (hasObj)
                sb.AppendLine("> 注：`assembly.obj` 为离线导出的 3D 外观网格，不影响底层物理质量与碰撞参数。");
            if (hasPreview)
                sb.AppendLine("> 注：已附带预览图 `preview.png`。");
            return sb.ToString();
        }
    }

    [DataContract]
    public sealed class AssemblyPhysicalDiff
    {
        [DataMember(Name = "blockCountBefore", Order = 1)] public int BlockCountBefore { get; set; }
        [DataMember(Name = "blockCountAfter", Order = 2)] public int BlockCountAfter { get; set; }
        [DataMember(Name = "wireCountBefore", Order = 3)] public int WireCountBefore { get; set; }
        [DataMember(Name = "wireCountAfter", Order = 4)] public int WireCountAfter { get; set; }
        [DataMember(Name = "constraintCountBefore", Order = 5)] public int ConstraintCountBefore { get; set; }
        [DataMember(Name = "constraintCountAfter", Order = 6)] public int ConstraintCountAfter { get; set; }
        [DataMember(Name = "visualMeshCountBefore", Order = 7)] public int VisualMeshCountBefore { get; set; }
        [DataMember(Name = "visualMeshCountAfter", Order = 8)] public int VisualMeshCountAfter { get; set; }
        [DataMember(Name = "visualTrianglesBefore", Order = 9)] public int VisualTrianglesBefore { get; set; }
        [DataMember(Name = "visualTrianglesAfter", Order = 10)] public int VisualTrianglesAfter { get; set; }
        [DataMember(Name = "visualChangedBlocks", Order = 11)] public int VisualChangedBlocks { get; set; }
        [DataMember(Name = "totalMassKgBefore", Order = 12)] public double TotalMassKgBefore { get; set; }
        [DataMember(Name = "totalMassKgAfter", Order = 13)] public double TotalMassKgAfter { get; set; }
        [DataMember(Name = "collisionSizeMmBefore", Order = 14)] public double[] CollisionSizeMmBefore { get; set; }
        [DataMember(Name = "collisionSizeMmAfter", Order = 15)] public double[] CollisionSizeMmAfter { get; set; }
        [DataMember(Name = "inertiaDiagBefore", Order = 16)] public double[] InertiaDiagBefore { get; set; }
        [DataMember(Name = "inertiaDiagAfter", Order = 17)] public double[] InertiaDiagAfter { get; set; }
        [DataMember(Name = "physicalChanged", Order = 18)] public bool PhysicalChanged { get; set; }
        [DataMember(Name = "visualOnlyChange", Order = 19)] public bool VisualOnlyChange { get; set; }
        [DataMember(Name = "notice", Order = 20)] public string Notice { get; set; }

        public string FormatComparisonText()
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("应用草稿前对比（外观 vs 物理参数）：");
            sb.AppendLine(string.Format(inv, "• 外观网格（VisualMesh）：{0} 件 ({1} 三角面)  →  {2} 件 ({3} 三角面)  [外观变更 {4} 件]",
                VisualMeshCountBefore, VisualTrianglesBefore, VisualMeshCountAfter, VisualTrianglesAfter, VisualChangedBlocks));
            sb.AppendLine(string.Format(inv, "• 零件 / 导线 / 约束：{0}/{1}/{2}  →  {3}/{4}/{5}",
                BlockCountBefore, WireCountBefore, ConstraintCountBefore,
                BlockCountAfter, WireCountAfter, ConstraintCountAfter));
            sb.AppendLine(string.Format(inv, "• 总质量：{0:0.000} kg  →  {1:0.000} kg  (Δ {2:+0.000;-0.000;0.000} kg)",
                TotalMassKgBefore, TotalMassKgAfter, TotalMassKgAfter - TotalMassKgBefore));
            sb.AppendLine(string.Format(inv, "• 碰撞包络尺寸 (mm)：{0:0.#}×{1:0.#}×{2:0.#}  →  {3:0.#}×{4:0.#}×{5:0.#}",
                CollisionSizeMmBefore[0], CollisionSizeMmBefore[1], CollisionSizeMmBefore[2],
                CollisionSizeMmAfter[0], CollisionSizeMmAfter[1], CollisionSizeMmAfter[2]));
            sb.AppendLine(string.Format(inv, "• 等效转动惯量 Ixx/Iyy/Izz (g·m²)：({0:0.00}, {1:0.00}, {2:0.00})  →  ({3:0.00}, {4:0.00}, {5:0.00})",
                InertiaDiagBefore[0] * 1000.0, InertiaDiagBefore[1] * 1000.0, InertiaDiagBefore[2] * 1000.0,
                InertiaDiagAfter[0] * 1000.0, InertiaDiagAfter[1] * 1000.0, InertiaDiagAfter[2] * 1000.0));
            if (!string.IsNullOrWhiteSpace(Notice))
            {
                sb.AppendLine();
                sb.AppendLine(Notice);
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Compares two BlockAssembly states side-by-side across VisualMesh appearance, mass,
    /// collision bounding box, equivalent inertia, wiring, and constraints so users never confuse
    /// a visual-only Blender mesh replacement with physical model calibration.
    /// </summary>
    public static class AssemblyDiffAnalyzer
    {
        public static AssemblyPhysicalDiff Compare(BlockAssembly before, BlockAssembly after)
        {
            var bList = before != null && before.Instances != null ? before.Instances : new List<BlockInstance>();
            var aList = after != null && after.Instances != null ? after.Instances : new List<BlockInstance>();
            var gBefore = before != null && before.GridMeters > 0 ? before.GridMeters : BlockAssembly.DefaultGrid;
            var gAfter = after != null && after.GridMeters > 0 ? after.GridMeters : BlockAssembly.DefaultGrid;

            double massBefore, massAfter;
            double[] sizeBefore, sizeAfter;
            double[] inertiaBefore, inertiaAfter;
            ComputePhysicalMetrics(bList, gBefore, out massBefore, out sizeBefore, out inertiaBefore);
            ComputePhysicalMetrics(aList, gAfter, out massAfter, out sizeAfter, out inertiaAfter);

            int visBefore = bList.Count(x => x != null && x.VisualMesh != null);
            int visAfter = aList.Count(x => x != null && x.VisualMesh != null);
            int triBefore = bList.Sum(x => x != null && x.VisualMesh != null && x.VisualMesh.Indices != null ? x.VisualMesh.Indices.Length / 3 : 0);
            int triAfter = aList.Sum(x => x != null && x.VisualMesh != null && x.VisualMesh.Indices != null ? x.VisualMesh.Indices.Length / 3 : 0);

            var beforeMap = bList.Where(x => x != null && x.Id != null).ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
            var afterMap = aList.Where(x => x != null && x.Id != null).ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
            int visChanged = 0;
            bool physDiff = bList.Count != aList.Count ||
                Math.Abs(massBefore - massAfter) > 1e-9 ||
                (before != null && before.Wires != null ? before.Wires.Count : 0) != (after != null && after.Wires != null ? after.Wires.Count : 0) ||
                (before != null && before.Constraints != null ? before.Constraints.Count : 0) != (after != null && after.Constraints != null ? after.Constraints.Count : 0);

            foreach (var kv in afterMap)
            {
                BlockInstance prev;
                if (!beforeMap.TryGetValue(kv.Key, out prev))
                {
                    physDiff = true;
                    if (kv.Value.VisualMesh != null) visChanged++;
                    continue;
                }
                if (!string.Equals(prev.Type, kv.Value.Type, StringComparison.OrdinalIgnoreCase) ||
                    prev.X != kv.Value.X || prev.Y != kv.Value.Y || prev.Z != kv.Value.Z ||
                    prev.Orient != kv.Value.Orient ||
                    !string.Equals(prev.MaterialId ?? "", kv.Value.MaterialId ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    physDiff = true;
                }
                var prevVisJson = prev.VisualMesh == null ? "" : Json.ToString(prev.VisualMesh);
                var nextVisJson = kv.Value.VisualMesh == null ? "" : Json.ToString(kv.Value.VisualMesh);
                if (!string.Equals(prevVisJson, nextVisJson, StringComparison.Ordinal))
                    visChanged++;
            }
            for (var i = 0; i < 3; i++)
            {
                if (Math.Abs(sizeBefore[i] - sizeAfter[i]) > 1e-6 || Math.Abs(inertiaBefore[i] - inertiaAfter[i]) > 1e-12)
                    physDiff = true;
            }

            var visualOnly = !physDiff && visChanged > 0;
            string notice = visualOnly
                ? "⚠ 仅替换视觉外观（VisualMesh）：总质量、碰撞包络尺寸、等效转动惯量与电气接线均保持不变。外观轮廓吻合不代表物理模型已重新校准。"
                : (physDiff
                    ? "提示：物理结构、质量或电气接线已变化，建议应用后运行一次真实仿真复核动力学与电流指标。"
                    : "当前草稿与原装配在外观及物理参数上均无变化。");

            return new AssemblyPhysicalDiff
            {
                BlockCountBefore = bList.Count,
                BlockCountAfter = aList.Count,
                WireCountBefore = before != null && before.Wires != null ? before.Wires.Count : 0,
                WireCountAfter = after != null && after.Wires != null ? after.Wires.Count : 0,
                ConstraintCountBefore = before != null && before.Constraints != null ? before.Constraints.Count : 0,
                ConstraintCountAfter = after != null && after.Constraints != null ? after.Constraints.Count : 0,
                VisualMeshCountBefore = visBefore,
                VisualMeshCountAfter = visAfter,
                VisualTrianglesBefore = triBefore,
                VisualTrianglesAfter = triAfter,
                VisualChangedBlocks = visChanged,
                TotalMassKgBefore = Math.Round(massBefore, 6),
                TotalMassKgAfter = Math.Round(massAfter, 6),
                CollisionSizeMmBefore = sizeBefore,
                CollisionSizeMmAfter = sizeAfter,
                InertiaDiagBefore = inertiaBefore,
                InertiaDiagAfter = inertiaAfter,
                PhysicalChanged = physDiff,
                VisualOnlyChange = visualOnly,
                Notice = notice
            };
        }

        private static void ComputePhysicalMetrics(
            IList<BlockInstance> blocks,
            double gridMeters,
            out double totalMassKg,
            out double[] sizeMm,
            out double[] inertiaDiag)
        {
            totalMassKg = 0;
            sizeMm = new double[] { 0, 0, 0 };
            inertiaDiag = new double[] { 0, 0, 0 };
            if (blocks == null || blocks.Count == 0) return;

            double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
            double cxSum = 0, cySum = 0, czSum = 0;
            var entries = new List<Tuple<double, double, double, double, double, double, double>>(blocks.Count);

            foreach (var b in blocks)
            {
                if (b == null) continue;
                var sz = BlockAssembly.EffectiveSize(b);
                double lx = sz[0] * gridMeters;
                double ly = sz[1] * gridMeters;
                double lz = sz[2] * gridMeters;
                double x0 = b.X * gridMeters, y0 = b.Y * gridMeters, z0 = b.Z * gridMeters;
                double x1 = x0 + lx, y1 = y0 + ly, z1 = z0 + lz;
                if (x0 < minX) minX = x0; if (y0 < minY) minY = y0; if (z0 < minZ) minZ = z0;
                if (x1 > maxX) maxX = x1; if (y1 > maxY) maxY = y1; if (z1 > maxZ) maxZ = z1;

                var m = MechanicalPhysicsCalculator.ComputeProperties(b, gridMeters).MassKg;
                double px = (x0 + x1) * 0.5, py = (y0 + y1) * 0.5, pz = (z0 + z1) * 0.5;
                totalMassKg += m;
                cxSum += m * px; cySum += m * py; czSum += m * pz;
                entries.Add(Tuple.Create(m, px, py, pz, lx, ly, lz));
            }
            if (double.IsInfinity(minX)) return;

            sizeMm = new[]
            {
                Math.Round((maxX - minX) * 1000.0, 2),
                Math.Round((maxY - minY) * 1000.0, 2),
                Math.Round((maxZ - minZ) * 1000.0, 2)
            };

            if (totalMassKg <= 1e-12) return;
            double cx = cxSum / totalMassKg, cy = cySum / totalMassKg, cz = czSum / totalMassKg;
            double ixx = 0, iyy = 0, izz = 0;
            foreach (var e in entries)
            {
                double m = e.Item1;
                double dx = e.Item2 - cx, dy = e.Item3 - cy, dz = e.Item4 - cz;
                double lx = e.Item5, ly = e.Item6, lz = e.Item7;
                // Box self-inertia + parallel-axis theorem
                ixx += m * ((ly * ly + lz * lz) / 12.0 + dy * dy + dz * dz);
                iyy += m * ((lx * lx + lz * lz) / 12.0 + dx * dx + dz * dz);
                izz += m * ((lx * lx + ly * ly) / 12.0 + dx * dx + dy * dy);
            }
            inertiaDiag = new[] { ixx, iyy, izz };
        }
    }
}
