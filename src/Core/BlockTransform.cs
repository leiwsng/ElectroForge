using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class BlockComponentSummary
    {
        [DataMember(Name = "name", Order = 1)] public string Name { get; set; }
        [DataMember(Name = "unit", Order = 2)] public string Unit { get; set; }
        [DataMember(Name = "gridMeters", Order = 3)] public double GridMeters { get; set; }
        [DataMember(Name = "blockCount", Order = 4)] public int BlockCount { get; set; }
        [DataMember(Name = "wireCount", Order = 5)] public int WireCount { get; set; }
        [DataMember(Name = "constraintCount", Order = 6)] public int ConstraintCount { get; set; }
        [DataMember(Name = "customVisualCount", Order = 7)] public int CustomVisualCount { get; set; }
        [DataMember(Name = "missingTypes", EmitDefaultValue = false, Order = 8)] public List<string> MissingTypes { get; set; }
        [DataMember(Name = "warnings", EmitDefaultValue = false, Order = 9)] public List<string> Warnings { get; set; }
        [DataMember(Name = "compatible", Order = 10)] public bool Compatible { get; set; }
    }

    /// <summary>Isolated, grid-aligned move or copy. Only Commit returns a model to the caller.</summary>
    public sealed class BlockTransform
    {
        private readonly BlockAssembly draft;
        private readonly List<BlockInstance> parts;
        private readonly List<BlockConstraint> internalJoints;
        private readonly HashSet<string> occupied;
        public bool IsCopy { get; private set; }
        public IEnumerable<BlockInstance> Parts { get { return parts; } }
        public int X { get { return parts.Min(b => b.X); } }
        public int Y { get { return parts.Min(b => b.Y); } }
        public int Z { get { return parts.Min(b => b.Z); } }
        public int Width { get { return parts.Max(b => b.X + BlockAssembly.EffectiveSize(b)[0]) - X; } }
        public int Depth { get { return parts.Max(b => b.Y + BlockAssembly.EffectiveSize(b)[1]) - Y; } }
        public bool Overlaps { get { return parts.SelectMany(BlockAssembly.Cells).Any(occupied.Contains); } }

        public BlockTransform(BlockAssembly original, IEnumerable<string> ids, bool duplicate)
        {
            if (original == null || ids == null) throw new ArgumentNullException();
            original.Validate();
            var selected = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            draft = original.Copy();
            IsCopy = duplicate;
            parts = draft.Instances.Where(b => selected.Contains(b.Id)).ToList();
            if (parts.Count != selected.Count || parts.Count == 0)
                throw new InvalidDataException("请先选中要编辑的积木。");
            if (duplicate && draft.Instances.Count + parts.Count > 2048)
                throw new InvalidDataException("复制后将超过 2048 块积木。");
            occupied = new HashSet<string>(draft.Instances.Where(b => duplicate || !selected.Contains(b.Id)).SelectMany(BlockAssembly.Cells));
            internalJoints = (draft.Constraints ?? new List<BlockConstraint>())
                .Where(j => selected.Contains(j.ParentBlockId) && selected.Contains(j.ChildBlockId)).ToList();
            if (!duplicate) return;

            // All references within the clone use fresh IDs. External links stay on the original.
            var clone = original.Copy();
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            parts = clone.Instances.Where(b => selected.Contains(b.Id)).ToList();
            foreach (var part in parts)
            {
                var id = Guid.NewGuid().ToString("D");
                map.Add(part.Id, id);
                part.Id = id;
                part.Designator = null;
                draft.Instances.Add(part);
            }
            foreach (var wire in clone.Wires ?? new List<BlockWire>())
            {
                if (!selected.Contains(wire.FromBlockId) || !selected.Contains(wire.ToBlockId)) continue;
                wire.Id = Guid.NewGuid().ToString("D");
                wire.FromBlockId = map[wire.FromBlockId];
                wire.ToBlockId = map[wire.ToBlockId];
                draft.Wires.Add(wire);
            }
            foreach (var binding in clone.Inputs ?? new List<BlockInput>())
            {
                if (!selected.Contains(binding.BlockId)) continue;
                binding.BlockId = map[binding.BlockId];
                draft.Inputs.Add(binding);
            }
            internalJoints.Clear();
            foreach (var joint in clone.Constraints ?? new List<BlockConstraint>())
            {
                if (!selected.Contains(joint.ParentBlockId) || !selected.Contains(joint.ChildBlockId)) continue;
                joint.Id = Guid.NewGuid().ToString("D");
                joint.ParentBlockId = map[joint.ParentBlockId];
                joint.ChildBlockId = map[joint.ChildBlockId];
                draft.Constraints.Add(joint);
                internalJoints.Add(joint);
            }
        }

        public void MoveTo(int x, int y, int z)
        {
            var dx = (long)x - X; var dy = (long)y - Y; var dz = (long)z - Z;
            if (parts.Any(b => Math.Abs(b.X + dx) > 100000 || Math.Abs(b.Y + dy) > 100000 || Math.Abs(b.Z + dz) > 100000))
                throw new InvalidDataException("积木位置超出编辑范围。");
            foreach (var b in parts)
            {
                b.X = (int)(b.X + dx); b.Y = (int)(b.Y + dy); b.Z = (int)(b.Z + dz);
            }
        }

        public void Rotate(bool pitch)
        {
            // Rotate occupied cell intervals around the selection's lower corner, keeping the minimum fixed.
            int x0 = X, y0 = Y, z0 = Z, w = Width, d = Depth;
            foreach (var b in parts)
            {
                int x = b.X - x0;
                var size = BlockAssembly.EffectiveSize(b);
                if (pitch)
                {
                    b.X = x0 + b.Z - z0;
                    b.Z = z0 + w - x - size[0];
                    b.Orient = BlockOrientation.RotatePitch(b.Orient);
                }
                else
                {
                    b.X = x0 + d - (b.Y - y0) - size[1];
                    b.Y = y0 + x;
                    b.Orient = BlockOrientation.RotateYaw(b.Orient);
                }
            }
            foreach (var joint in internalJoints)
            {
                double x = joint.AxisX;
                if (pitch) { joint.AxisX = joint.AxisZ; joint.AxisZ = -x; }
                else { joint.AxisX = -joint.AxisY; joint.AxisY = x; }
            }
        }

        public BlockAssembly Commit()
        {
            if (Overlaps) throw new InvalidDataException("目标位置与其他积木重叠，请移动预览后再确认。");
            draft.Validate();
            draft.LastSimulation = null;
            return draft.Copy();
        }

        /// <summary>Exports selected blocks and their internal wires/constraints/inputs as a normalized reusable .efproj component.</summary>
        public static Project ExportSelection(BlockAssembly original, IEnumerable<string> ids, string name)
        {
            if (original == null || ids == null) throw new ArgumentNullException();
            original.Validate();
            var selected = new HashSet<string>(ids.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
            if (selected.Count == 0) throw new InvalidDataException("请先选中要另存为组件的积木。");

            var clone = original.Copy();
            var chosen = clone.Instances.Where(b => selected.Contains(b.Id)).ToList();
            if (chosen.Count != selected.Count) throw new InvalidDataException("选区包含不存在的积木 ID。");

            int minX = chosen.Min(b => b.X);
            int minY = chosen.Min(b => b.Y);
            int minZ = chosen.Min(b => b.Z);

            var component = BlockAssembly.Create();
            component.GridMeters = clone.GridMeters;
            var idMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in chosen)
            {
                var freshId = Guid.NewGuid().ToString("D");
                idMap.Add(part.Id, freshId);
                part.Id = freshId;
                part.X -= minX;
                part.Y -= minY;
                part.Z -= minZ;
                part.Designator = null;
                component.Instances.Add(part);
            }
            foreach (var wire in clone.Wires ?? new List<BlockWire>())
            {
                if (!selected.Contains(wire.FromBlockId) || !selected.Contains(wire.ToBlockId)) continue;
                wire.Id = Guid.NewGuid().ToString("D");
                wire.FromBlockId = idMap[wire.FromBlockId];
                wire.ToBlockId = idMap[wire.ToBlockId];
                component.Wires.Add(wire);
            }
            foreach (var joint in clone.Constraints ?? new List<BlockConstraint>())
            {
                if (!selected.Contains(joint.ParentBlockId) || !selected.Contains(joint.ChildBlockId)) continue;
                joint.Id = Guid.NewGuid().ToString("D");
                joint.ParentBlockId = idMap[joint.ParentBlockId];
                joint.ChildBlockId = idMap[joint.ChildBlockId];
                component.Constraints.Add(joint);
            }
            foreach (var inp in clone.Inputs ?? new List<BlockInput>())
            {
                if (!selected.Contains(inp.BlockId)) continue;
                inp.BlockId = idMap[inp.BlockId];
                component.Inputs.Add(inp);
            }
            component.Validate();

            var project = Project.Create(string.IsNullOrWhiteSpace(name) ? "可复用 3D 组件" : name.Trim());
            project.Blocks = component;
            return project;
        }

        /// <summary>Inspects a component project before importing, reporting unit, grid, counts, and missing dependencies without mutating target.</summary>
        public static BlockComponentSummary InspectImport(BlockAssembly target, Project componentProject)
        {
            if (componentProject == null || componentProject.Blocks == null || componentProject.Blocks.Instances == null || componentProject.Blocks.Instances.Count == 0)
                throw new InvalidDataException("所选工程不包含可导入的 3D 组件（blocks）。");

            var src = componentProject.Blocks;
            var missing = new List<string>();
            var warnings = new List<string>();
            int customVisuals = 0;

            foreach (var b in src.Instances)
            {
                if (b == null) { warnings.Add("包含空积木条目。"); continue; }
                BlockDefinition def;
                if (!BlockCatalog.TryGet(b.Type, out def))
                {
                    var key = b.Type ?? "(null)";
                    if (!missing.Contains(key, StringComparer.OrdinalIgnoreCase)) missing.Add(key);
                }
                if (b.VisualMesh != null) customVisuals++;
            }

            if (src.Schema != 1 || !Circuit.Finite(src.GridMeters) || src.GridMeters <= 0 || src.GridMeters > 1.0)
                warnings.Add("组件网格定义无效（gridMeters=" + src.GridMeters + "）。");
            if (target != null && Math.Abs(src.GridMeters - target.GridMeters) > 1e-9)
                warnings.Add("网格步长不一致：组件为 " + (src.GridMeters * 1000.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
                    " mm，当前工程为 " + (target.GridMeters * 1000.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " mm。");
            if (target != null && target.Instances != null && target.Instances.Count + src.Instances.Count > 2048)
                warnings.Add("导入后将超过 2048 块积木上限。");

            return new BlockComponentSummary
            {
                Name = componentProject.Name ?? "未命名组件",
                Unit = "m",
                GridMeters = src.GridMeters,
                BlockCount = src.Instances.Count,
                WireCount = src.Wires == null ? 0 : src.Wires.Count,
                ConstraintCount = src.Constraints == null ? 0 : src.Constraints.Count,
                CustomVisualCount = customVisuals,
                MissingTypes = missing.Count > 0 ? missing : null,
                Warnings = warnings.Count > 0 ? warnings : null,
                Compatible = missing.Count == 0 && warnings.Count == 0
            };
        }

        /// <summary>Imports a component project into a copy of target at the given grid offset. On failure, target is never modified.</summary>
        public static BlockAssembly ImportInto(BlockAssembly target, Project componentProject, int offsetX, int offsetY, int offsetZ, out string[] importedIds)
        {
            if (target == null) throw new ArgumentNullException("target");
            var summary = InspectImport(target, componentProject);
            if (!summary.Compatible)
            {
                var reasons = new List<string>();
                if (summary.MissingTypes != null && summary.MissingTypes.Count > 0)
                    reasons.Add("缺少标准件依赖：" + string.Join(", ", summary.MissingTypes));
                if (summary.Warnings != null) reasons.AddRange(summary.Warnings);
                throw new InvalidDataException("无法导入组件：" + string.Join("；", reasons));
            }

            target.Validate();
            var src = componentProject.Blocks.Copy();
            src.Validate();

            var merged = target.Copy();
            var occupied = new HashSet<string>(merged.Instances.SelectMany(BlockAssembly.Cells));
            var idMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var addedIds = new List<string>();

            foreach (var part in src.Instances)
            {
                long nx = (long)part.X + offsetX;
                long ny = (long)part.Y + offsetY;
                long nz = (long)part.Z + offsetZ;
                if (Math.Abs(nx) > 100000 || Math.Abs(ny) > 100000 || Math.Abs(nz) > 100000)
                    throw new InvalidDataException("导入位置超出编辑范围。");
                var freshId = Guid.NewGuid().ToString("D");
                idMap.Add(part.Id, freshId);
                part.Id = freshId;
                part.X = (int)nx;
                part.Y = (int)ny;
                part.Z = (int)nz;
                part.Designator = null;
                if (BlockAssembly.Cells(part).Any(occupied.Contains))
                    throw new InvalidDataException("导入组件与当前工程已有积木重叠，请调整偏移位置。");
                foreach (var cell in BlockAssembly.Cells(part)) occupied.Add(cell);
                merged.Instances.Add(part);
                addedIds.Add(freshId);
            }

            if (merged.Wires == null) merged.Wires = new List<BlockWire>();
            foreach (var wire in src.Wires ?? new List<BlockWire>())
            {
                if (!idMap.ContainsKey(wire.FromBlockId) || !idMap.ContainsKey(wire.ToBlockId)) continue;
                wire.Id = Guid.NewGuid().ToString("D");
                wire.FromBlockId = idMap[wire.FromBlockId];
                wire.ToBlockId = idMap[wire.ToBlockId];
                merged.Wires.Add(wire);
            }

            if (merged.Constraints == null) merged.Constraints = new List<BlockConstraint>();
            foreach (var joint in src.Constraints ?? new List<BlockConstraint>())
            {
                if (!idMap.ContainsKey(joint.ParentBlockId) || !idMap.ContainsKey(joint.ChildBlockId)) continue;
                joint.Id = Guid.NewGuid().ToString("D");
                joint.ParentBlockId = idMap[joint.ParentBlockId];
                joint.ChildBlockId = idMap[joint.ChildBlockId];
                merged.Constraints.Add(joint);
            }

            if (merged.Inputs == null) merged.Inputs = new List<BlockInput>();
            foreach (var inp in src.Inputs ?? new List<BlockInput>())
            {
                if (!idMap.ContainsKey(inp.BlockId)) continue;
                inp.BlockId = idMap[inp.BlockId];
                merged.Inputs.Add(inp);
            }

            merged.LastSimulation = null;
            merged.Validate();
            importedIds = addedIds.ToArray();
            return merged;
        }
    }
}
