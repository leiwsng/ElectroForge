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
        private struct CellKey : IEquatable<CellKey>
        {
            public readonly int X;
            public readonly int Y;
            public readonly int Z;
            public CellKey(int x, int y, int z) { X = x; Y = y; Z = z; }
            public bool Equals(CellKey other) { return X == other.X && Y == other.Y && Z == other.Z; }
            public override bool Equals(object obj) { return obj is CellKey && Equals((CellKey)obj); }
            public override int GetHashCode()
            {
                unchecked
                {
                    var h = X;
                    h = (h * 397) ^ Y;
                    h = (h * 397) ^ Z;
                    return h;
                }
            }
        }

        private readonly BlockAssembly draft;
        private readonly List<BlockInstance> parts;
        private readonly List<BlockConstraint> internalJoints;
        private readonly Dictionary<CellKey, string> occupiedOwners;
        public bool IsCopy { get; private set; }
        public IEnumerable<BlockInstance> Parts { get { return parts; } }
        public int PartCount { get { return parts.Count; } }
        public int X { get { return parts.Min(b => b.X); } }
        public int Y { get { return parts.Min(b => b.Y); } }
        public int Z { get { return parts.Min(b => b.Z); } }
        public int Width { get { return parts.Max(b => b.X + BlockAssembly.EffectiveSize(b)[0]) - X; } }
        public int Depth { get { return parts.Max(b => b.Y + BlockAssembly.EffectiveSize(b)[1]) - Y; } }
        public bool Overlaps
        {
            get
            {
                for (var i = 0; i < parts.Count; i++)
                {
                    var b = parts[i];
                    var sz = BlockAssembly.EffectiveSize(b);
                    for (var dx = 0; dx < sz[0]; dx++)
                        for (var dy = 0; dy < sz[1]; dy++)
                            for (var dz = 0; dz < sz[2]; dz++)
                                if (occupiedOwners.ContainsKey(new CellKey(b.X + dx, b.Y + dy, b.Z + dz)))
                                    return true;
                }
                return false;
            }
        }

        /// <summary>Returns distinct display labels of non-selected blocks overlapping the current preview.</summary>
        public string[] GetConflictNames(int maxCount = 4)
        {
            var limit = Math.Max(1, maxCount);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<string>();
            for (var i = 0; i < parts.Count && list.Count < limit; i++)
            {
                var b = parts[i];
                var sz = BlockAssembly.EffectiveSize(b);
                for (var dx = 0; dx < sz[0] && list.Count < limit; dx++)
                    for (var dy = 0; dy < sz[1] && list.Count < limit; dy++)
                        for (var dz = 0; dz < sz[2] && list.Count < limit; dz++)
                        {
                            string owner;
                            if (occupiedOwners.TryGetValue(new CellKey(b.X + dx, b.Y + dy, b.Z + dz), out owner) &&
                                seen.Add(owner))
                                list.Add(owner);
                        }
            }
            return list.ToArray();
        }

        private static string BlockDisplayName(BlockInstance b)
        {
            if (b == null) return "未知零件";
            var name = !string.IsNullOrWhiteSpace(b.Label) ? b.Label.Trim() : null;
            if (name == null)
            {
                BlockDefinition def;
                name = BlockCatalog.TryGet(b.Type, out def) && !string.IsNullOrWhiteSpace(def.Name) ? def.Name : (b.Type ?? "零件");
            }
            return !string.IsNullOrWhiteSpace(b.Designator) && name.IndexOf(b.Designator, StringComparison.OrdinalIgnoreCase) < 0
                ? name + " (" + b.Designator + ")"
                : name;
        }

        internal static BlockInstance CloneBlock(BlockInstance src)
        {
            if (src == null) return null;
            BlenderMesh mesh = null;
            if (src.VisualMesh != null)
            {
                mesh = new BlenderMesh
                {
                    Vertices = src.VisualMesh.Vertices == null ? null : (double[])src.VisualMesh.Vertices.Clone(),
                    Indices = src.VisualMesh.Indices == null ? null : (int[])src.VisualMesh.Indices.Clone(),
                    Parts = src.VisualMesh.Parts == null ? null : Json.FromString<Solid[]>(Json.ToString(src.VisualMesh.Parts))
                };
            }
            return new BlockInstance
            {
                Id = src.Id,
                Type = src.Type,
                X = src.X,
                Y = src.Y,
                Z = src.Z,
                Orient = src.Orient,
                Label = src.Label,
                MaterialId = src.MaterialId,
                Params = src.Params == null ? null : new Dictionary<string, double>(src.Params, StringComparer.OrdinalIgnoreCase),
                Designator = src.Designator,
                Script = src.Script,
                VisualMesh = mesh
            };
        }

        internal static BlockWire CloneWire(BlockWire w)
        {
            return w == null ? null : new BlockWire
            {
                Id = w.Id,
                FromBlockId = w.FromBlockId,
                FromTerminal = w.FromTerminal,
                ToBlockId = w.ToBlockId,
                ToTerminal = w.ToTerminal
            };
        }

        internal static BlockInput CloneInput(BlockInput inp)
        {
            return inp == null ? null : new BlockInput
            {
                BlockId = inp.BlockId,
                Source = inp.Source,
                Action = inp.Action
            };
        }

        internal static BlockConstraint CloneConstraint(BlockConstraint c)
        {
            return c == null ? null : new BlockConstraint
            {
                Id = c.Id,
                Name = c.Name,
                Kind = c.Kind,
                ParentBlockId = c.ParentBlockId,
                ChildBlockId = c.ChildBlockId,
                ParentPort = c.ParentPort,
                ChildPort = c.ChildPort,
                AxisX = c.AxisX,
                AxisY = c.AxisY,
                AxisZ = c.AxisZ,
                HasLimits = c.HasLimits,
                LowerLimit = c.LowerLimit,
                UpperLimit = c.UpperLimit,
                Damping = c.Damping,
                Stiffness = c.Stiffness,
                FrictionLoss = c.FrictionLoss,
                GearRatio = c.GearRatio,
                AutoGenerated = c.AutoGenerated,
                Disabled = c.Disabled
            };
        }

        internal static BlockAssembly CloneFast(BlockAssembly src)
        {
            if (src == null) return null;
            var copy = new BlockAssembly
            {
                Schema = src.Schema,
                GridMeters = src.GridMeters,
                Instances = new List<BlockInstance>(src.Instances == null ? 0 : src.Instances.Count),
                Wires = new List<BlockWire>(src.Wires == null ? 0 : src.Wires.Count),
                Inputs = new List<BlockInput>(src.Inputs == null ? 0 : src.Inputs.Count),
                Constraints = new List<BlockConstraint>(src.Constraints == null ? 0 : src.Constraints.Count),
                DriveKeys = src.DriveKeys == null ? null : (string[])src.DriveKeys.Clone(),
                MomentaryDrive = src.MomentaryDrive,
                CircuitLinks = src.CircuitLinks == null ? null :
                    src.CircuitLinks.ToDictionary(x => x.Key, x => (string[])x.Value.Clone()),
                LastSimulation = null
            };
            if (src.Instances != null)
                for (var i = 0; i < src.Instances.Count; i++) copy.Instances.Add(CloneBlock(src.Instances[i]));
            if (src.Wires != null)
                for (var i = 0; i < src.Wires.Count; i++) copy.Wires.Add(CloneWire(src.Wires[i]));
            if (src.Inputs != null)
                for (var i = 0; i < src.Inputs.Count; i++) copy.Inputs.Add(CloneInput(src.Inputs[i]));
            if (src.Constraints != null)
                for (var i = 0; i < src.Constraints.Count; i++) copy.Constraints.Add(CloneConstraint(src.Constraints[i]));
            if (src.Environment != null)
            {
                var e = src.Environment;
                var envCopy = new BlockEnvironment
                {
                    Preset = e.Preset,
                    SlopeDegrees = e.SlopeDegrees,
                    GroundFriction = e.GroundFriction,
                    GravityMps2 = e.GravityMps2,
                    AmbientLux = e.AmbientLux,
                    Obstacles = e.Obstacles == null ? null : new List<TerrainObstacle>(e.Obstacles.Count)
                };
                if (e.Obstacles != null)
                {
                    for (var i = 0; i < e.Obstacles.Count; i++)
                    {
                        var o = e.Obstacles[i];
                        if (o == null) continue;
                        envCopy.Obstacles.Add(new TerrainObstacle
                        {
                            Id = o.Id, Kind = o.Kind, X = o.X, Y = o.Y,
                            LengthX = o.LengthX, WidthY = o.WidthY, HeightZ = o.HeightZ,
                            YawDegrees = o.YawDegrees, Rgba = o.Rgba
                        });
                    }
                }
                copy.Environment = envCopy;
            }
            return copy;
        }

        public BlockTransform(BlockAssembly original, IEnumerable<string> ids, bool duplicate)
        {
            if (original == null || ids == null) throw new ArgumentNullException();
            original.Validate();
            var selected = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            draft = CloneFast(original);
            IsCopy = duplicate;
            parts = draft.Instances.Where(b => selected.Contains(b.Id)).ToList();
            if (parts.Count != selected.Count || parts.Count == 0)
                throw new InvalidDataException("请先选中要编辑的积木。");
            if (duplicate && draft.Instances.Count + parts.Count > 2048)
                throw new InvalidDataException("复制后将超过 2048 块积木。");
            occupiedOwners = new Dictionary<CellKey, string>();
            for (var i = 0; i < draft.Instances.Count; i++)
            {
                var inst = draft.Instances[i];
                if (!duplicate && selected.Contains(inst.Id)) continue;
                var ownerLabel = BlockDisplayName(inst);
                var sz = BlockAssembly.EffectiveSize(inst);
                for (var dx = 0; dx < sz[0]; dx++)
                    for (var dy = 0; dy < sz[1]; dy++)
                        for (var dz = 0; dz < sz[2]; dz++)
                        {
                            var key = new CellKey(inst.X + dx, inst.Y + dy, inst.Z + dz);
                            if (!occupiedOwners.ContainsKey(key)) occupiedOwners[key] = ownerLabel;
                        }
            }
            internalJoints = (draft.Constraints ?? new List<BlockConstraint>())
                .Where(j => selected.Contains(j.ParentBlockId) && selected.Contains(j.ChildBlockId)).ToList();
            if (!duplicate) return;

            // All references within the clone use fresh IDs. External links stay on the original.
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var origParts = parts;
            parts = new List<BlockInstance>(origParts.Count);
            foreach (var origPart in origParts)
            {
                var part = CloneBlock(origPart);
                var id = Guid.NewGuid().ToString("D");
                map.Add(origPart.Id, id);
                part.Id = id;
                part.Designator = null;
                draft.Instances.Add(part);
                parts.Add(part);
            }
            var wireCount = draft.Wires == null ? 0 : draft.Wires.Count;
            for (var i = 0; i < wireCount; i++)
            {
                var w = draft.Wires[i];
                if (!selected.Contains(w.FromBlockId) || !selected.Contains(w.ToBlockId)) continue;
                var nw = CloneWire(w);
                nw.Id = Guid.NewGuid().ToString("D");
                nw.FromBlockId = map[w.FromBlockId];
                nw.ToBlockId = map[w.ToBlockId];
                draft.Wires.Add(nw);
            }
            var inputCount = draft.Inputs == null ? 0 : draft.Inputs.Count;
            for (var i = 0; i < inputCount; i++)
            {
                var inp = draft.Inputs[i];
                if (!selected.Contains(inp.BlockId)) continue;
                var ni = CloneInput(inp);
                ni.BlockId = map[inp.BlockId];
                draft.Inputs.Add(ni);
            }
            internalJoints.Clear();
            var jointCount = draft.Constraints == null ? 0 : draft.Constraints.Count;
            for (var i = 0; i < jointCount; i++)
            {
                var joint = draft.Constraints[i];
                if (!selected.Contains(joint.ParentBlockId) || !selected.Contains(joint.ChildBlockId)) continue;
                var nj = CloneConstraint(joint);
                nj.Id = Guid.NewGuid().ToString("D");
                nj.ParentBlockId = map[joint.ParentBlockId];
                nj.ChildBlockId = map[joint.ChildBlockId];
                draft.Constraints.Add(nj);
                internalJoints.Add(nj);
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
            return CloneFast(draft);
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
