using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;

namespace ElectroForge.Core
{
    /// <summary>
    /// Forge3D milestone 3.1: grid-snapped block assembly, Besiege-style.
    /// Engine-agnostic data model with 24 discrete orientations, electrical terminals/wires,
    /// connected-component rigid-body grouping, and MuJoCo MJCF scene compilation (SI, +Z up, +X forward).
    /// </summary>
    [DataContract]
    public sealed class BlockAssembly
    {
        public const double DefaultGrid = 0.02;

        [DataMember(Name = "schema", Order = 1)] public int Schema { get; set; }
        [DataMember(Name = "gridMeters", Order = 2)] public double GridMeters { get; set; }
        [DataMember(Name = "instances", Order = 3)] public List<BlockInstance> Instances { get; set; }
        [DataMember(Name = "wires", EmitDefaultValue = false, Order = 4)] public List<BlockWire> Wires { get; set; }
        [DataMember(Name = "inputs", EmitDefaultValue = false, Order = 5)] public List<BlockInput> Inputs { get; set; }
        [DataMember(Name = "environment", EmitDefaultValue = false, Order = 6)] public BlockEnvironment Environment { get; set; }
        [DataMember(Name = "constraints", EmitDefaultValue = false, Order = 7)] public List<BlockConstraint> Constraints { get; set; }
        [DataMember(Name = "lastSimulation", EmitDefaultValue = false, Order = 8)] public BlockSimulationReport LastSimulation { get; set; }
        [DataMember(Name = "driveKeys", EmitDefaultValue = false, Order = 9)] public string[] DriveKeys { get; set; }
        [DataMember(Name = "momentaryDrive", EmitDefaultValue = false, Order = 10)] public bool MomentaryDrive { get; set; }
        // One block may own several electrical parts (e.g. a battery and its series resistance).
        [DataMember(Name = "circuitLinks", EmitDefaultValue = false, Order = 11)]
        public Dictionary<string, string[]> CircuitLinks { get; set; }

        public static BlockAssembly Create()
        {
            return new BlockAssembly
            {
                Schema = 1,
                GridMeters = DefaultGrid,
                Instances = new List<BlockInstance>(),
                Wires = new List<BlockWire>(),
                Inputs = new List<BlockInput>(),
                Constraints = new List<BlockConstraint>()
            };
        }

        public BlockAssembly Copy()
        {
            var copy = BlockTransform.CloneFast(this);
            if (LastSimulation != null)
                copy.LastSimulation = Json.FromString<BlockSimulationReport>(Json.ToString(LastSimulation));
            return copy;
        }

        public bool CanPlace(string type, int x, int y, int z, int orient, out string reason)
        {
            return CheckPlacement(type, x, y, z, orient, true, out reason);
        }

        public bool CanPlaceOnGrid(string type, int x, int y, int z, int orient, out string reason)
        {
            return CheckPlacement(type, x, y, z, orient, false, out reason);
        }

        internal bool CheckPlacement(string type, int x, int y, int z, int orient, bool requireContact, out string reason)
        {
            reason = null;
            BlockDefinition def;
            if (!BlockCatalog.TryGet(type, out def)) { reason = "未知积木类型：" + type; return false; }
            if (orient < 0 || orient >= 24) { reason = "积木朝向须在 0–23 之间。"; return false; }
            if (Instances == null) Instances = new List<BlockInstance>();
            if (Instances.Count >= 2048) { reason = "积木数量已达 2048 上限。"; return false; }

            var candidate = new BlockInstance { Id = "probe", Type = def.Type, X = x, Y = y, Z = z, Orient = orient };
            var occupied = new HashSet<string>(Instances.SelectMany(Cells));
            foreach (var cell in Cells(candidate))
            {
                if (occupied.Contains(cell))
                {
                    reason = "该位置已被其他积木占用。";
                    return false;
                }
            }
            if (requireContact && Instances.Count > 0 && !Instances.Any(i => Touches(i, candidate)))
            {
                reason = "新积木必须贴附在已有积木的某个面上。";
                return false;
            }
            return true;
        }

        public BlockInstance PlaceOnGrid(string type, int x, int y, int z, int orient = 0)
        {
            return InsertBlock(type, x, y, z, orient, false);
        }

        public BlockInstance Place(string type, int x, int y, int z, int orient = 0)
        {
            return InsertBlock(type, x, y, z, orient, true);
        }

        private BlockInstance InsertBlock(string type, int x, int y, int z, int orient, bool requireContact)
        {
            string reason;
            if (!CheckPlacement(type, x, y, z, orient, requireContact, out reason))
                throw new InvalidDataException(reason);
            var block = new BlockInstance
            {
                Id = Guid.NewGuid().ToString("D"),
                Type = type,
                X = x,
                Y = y,
                Z = z,
                Orient = orient
            };
            Instances.Add(block);
            return block;
        }

        public bool Remove(string blockId)
        {
            if (Instances == null || string.IsNullOrWhiteSpace(blockId)) return false;
            var removed = Instances.RemoveAll(b => string.Equals(b.Id, blockId, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
            {
                if (Wires != null)
                    Wires.RemoveAll(w => string.Equals(w.FromBlockId, blockId, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(w.ToBlockId, blockId, StringComparison.OrdinalIgnoreCase));
                if (Inputs != null)
                    Inputs.RemoveAll(i => string.Equals(i.BlockId, blockId, StringComparison.OrdinalIgnoreCase));
                if (Constraints != null)
                    Constraints.RemoveAll(c => string.Equals(c.ParentBlockId, blockId, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(c.ChildBlockId, blockId, StringComparison.OrdinalIgnoreCase));
            }
            return removed;
        }

        public BlockInstance SetBlockParam(string blockId, string key, double value)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new InvalidDataException("参数名称不能为空。");
            if (!Circuit.Finite(value)) throw new InvalidDataException("参数数值必须为有限实数。");
            var block = FindBlock(blockId);
            if (block == null) throw new InvalidDataException("未找到指定零件实例：" + blockId);
            if (block.Params == null) block.Params = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            block.Params[key.Trim()] = value;
            return block;
        }

        public BlockInstance SetBlockMaterial(string blockId, string materialId)
        {
            MaterialDefinition mat;
            if (!MaterialCatalog.TryGet(materialId, out mat))
                throw new InvalidDataException("未知工程材料：" + materialId);
            var block = FindBlock(blockId);
            if (block == null) throw new InvalidDataException("未找到指定零件实例：" + blockId);
            block.MaterialId = mat.Id;
            return block;
        }

        public BlockConstraint AddConstraint(string kind, string parentBlockId, string childBlockId,
            double axisX = 0, double axisY = 1, double axisZ = 0, string name = null,
            bool hasLimits = false, double lowerLimit = 0, double upperLimit = 0,
            double damping = 0.015, double stiffness = 0, double frictionLoss = 0, double gearRatio = 0,
            string parentPort = null, string childPort = null, bool enabled = true)
        {
            if (Constraints == null) Constraints = new List<BlockConstraint>();
            var c = new BlockConstraint
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = string.IsNullOrWhiteSpace(name) ? (kind + "_joint_" + (Constraints.Count + 1)) : name.Trim(),
                Kind = (kind ?? "").Trim().ToLowerInvariant(),
                ParentBlockId = parentBlockId,
                ChildBlockId = childBlockId,
                ParentPort = parentPort,
                ChildPort = childPort,
                AxisX = axisX,
                AxisY = axisY,
                AxisZ = axisZ,
                HasLimits = hasLimits,
                LowerLimit = lowerLimit,
                UpperLimit = upperLimit,
                Damping = damping,
                Stiffness = stiffness,
                FrictionLoss = frictionLoss,
                GearRatio = gearRatio,
                AutoGenerated = false,
                Enabled = enabled
            };
            c.Validate(FindBlock);
            Constraints.Add(c);
            LastSimulation = null;
            return c;
        }

        public BlockConstraint FindConstraint(string constraintId)
        {
            if (Constraints == null || string.IsNullOrWhiteSpace(constraintId)) return null;
            return Constraints.FirstOrDefault(c => string.Equals(c.Id, constraintId, StringComparison.OrdinalIgnoreCase));
        }

        public BlockConstraint UpdateConstraint(string constraintId, string kind = null,
            double? axisX = null, double? axisY = null, double? axisZ = null,
            bool? hasLimits = null, double? lowerLimit = null, double? upperLimit = null,
            double? damping = null, double? stiffness = null, double? frictionLoss = null,
            double? gearRatio = null, bool? enabled = null, string name = null)
        {
            var existing = FindConstraint(constraintId);
            if (existing == null) throw new InvalidDataException("未找到指定机械约束：" + constraintId);

            var probe = new BlockConstraint
            {
                Id = existing.Id,
                Name = name != null ? (string.IsNullOrWhiteSpace(name) ? existing.Name : name.Trim()) : existing.Name,
                Kind = kind != null ? kind.Trim().ToLowerInvariant() : existing.Kind,
                ParentBlockId = existing.ParentBlockId,
                ChildBlockId = existing.ChildBlockId,
                ParentPort = existing.ParentPort,
                ChildPort = existing.ChildPort,
                AxisX = axisX.HasValue ? axisX.Value : existing.AxisX,
                AxisY = axisY.HasValue ? axisY.Value : existing.AxisY,
                AxisZ = axisZ.HasValue ? axisZ.Value : existing.AxisZ,
                HasLimits = hasLimits.HasValue ? hasLimits.Value : existing.HasLimits,
                LowerLimit = lowerLimit.HasValue ? lowerLimit.Value : existing.LowerLimit,
                UpperLimit = upperLimit.HasValue ? upperLimit.Value : existing.UpperLimit,
                Damping = damping.HasValue ? damping.Value : existing.Damping,
                Stiffness = stiffness.HasValue ? stiffness.Value : existing.Stiffness,
                FrictionLoss = frictionLoss.HasValue ? frictionLoss.Value : existing.FrictionLoss,
                GearRatio = gearRatio.HasValue ? gearRatio.Value : existing.GearRatio,
                AutoGenerated = false,
                Enabled = enabled.HasValue ? enabled.Value : existing.Enabled
            };
            probe.Validate(FindBlock);

            existing.Name = probe.Name;
            existing.Kind = probe.Kind;
            existing.AxisX = probe.AxisX;
            existing.AxisY = probe.AxisY;
            existing.AxisZ = probe.AxisZ;
            existing.HasLimits = probe.HasLimits;
            existing.LowerLimit = probe.LowerLimit;
            existing.UpperLimit = probe.UpperLimit;
            existing.Damping = probe.Damping;
            existing.Stiffness = probe.Stiffness;
            existing.FrictionLoss = probe.FrictionLoss;
            existing.GearRatio = probe.GearRatio;
            existing.AutoGenerated = false;
            existing.Enabled = probe.Enabled;
            LastSimulation = null;
            return existing;
        }

        public BlockConstraint ReverseConstraintAxis(string constraintId)
        {
            var existing = FindConstraint(constraintId);
            if (existing == null) throw new InvalidDataException("未找到指定机械约束：" + constraintId);
            return UpdateConstraint(constraintId, axisX: -existing.AxisX, axisY: -existing.AxisY, axisZ: -existing.AxisZ);
        }

        public BlockConstraint SetConstraintEnabled(string constraintId, bool enabled)
        {
            return UpdateConstraint(constraintId, enabled: enabled);
        }

        public bool RemoveConstraint(string constraintId)
        {
            if (Constraints == null || string.IsNullOrWhiteSpace(constraintId)) return false;
            var removed = Constraints.RemoveAll(c => string.Equals(c.Id, constraintId, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) LastSimulation = null;
            return removed;
        }

        public AssemblyInspectionReport InspectPreSimulation(bool powerOn = true)
        {
            return AssemblyInspection.Analyze(this, powerOn);
        }

        public List<MateCandidate> DetectCandidateMates()
        {
            return AssemblyMateEngine.DetectCandidateMates(this);
        }

        public int AutoGenerateConstraints()
        {
            return AssemblyMateEngine.AutoGenerateConstraints(this);
        }

        public void Rotate(string blockId, int newOrient)
        {
            if (newOrient < 0 || newOrient >= 24) throw new InvalidDataException("积木朝向须在 0–23 之间。");
            var block = Instances == null ? null : Instances.FirstOrDefault(b => string.Equals(b.Id, blockId, StringComparison.OrdinalIgnoreCase));
            if (block == null) throw new InvalidDataException("未找到指定积木。");
            var probe = new BlockInstance { Id = block.Id, Type = block.Type, X = block.X, Y = block.Y, Z = block.Z, Orient = newOrient };
            var others = Instances.Where(i => i != block).ToList();
            var occupied = new HashSet<string>(others.SelectMany(Cells));
            if (Cells(probe).Any(occupied.Contains))
                throw new InvalidDataException("旋转后的积木与其他积木重叠。");
            if (others.Count > 0 && !others.Any(i => Touches(i, probe)))
                throw new InvalidDataException("旋转后的积木不再贴附在任何已有积木上。");
            block.Orient = newOrient;
        }

        public BlockWire Wire(string fromBlockId, string fromTerminal, string toBlockId, string toTerminal)
        {
            if (Wires == null) Wires = new List<BlockWire>();
            var a = FindBlock(fromBlockId);
            var b = FindBlock(toBlockId);
            if (a == null || b == null) throw new InvalidDataException("接线目标积木不存在。");
            if (a.Id == b.Id && string.Equals(fromTerminal, toTerminal, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("不能将同一端子连接到自身。");
            ValidateTerminal(a, fromTerminal);
            ValidateTerminal(b, toTerminal);
            var wire = new BlockWire
            {
                Id = Guid.NewGuid().ToString("D"),
                FromBlockId = a.Id,
                FromTerminal = fromTerminal,
                ToBlockId = b.Id,
                ToTerminal = toTerminal
            };
            Wires.Add(wire);
            return wire;
        }

        public bool Unwire(string wireId)
        {
            if (Wires == null || string.IsNullOrWhiteSpace(wireId)) return false;
            return Wires.RemoveAll(w => string.Equals(w.Id, wireId, StringComparison.OrdinalIgnoreCase)) > 0;
        }

        internal BlockInstance FindBlock(string id)
        {
            return Instances == null ? null : Instances.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        private static void ValidateTerminal(BlockInstance block, string terminal)
        {
            var def = BlockCatalog.Get(block.Type);
            if (def.Terminals == null || !def.Terminals.Any(t => string.Equals(t, terminal, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(def.Name + " 不存在端子 " + terminal + "。");
        }

        public void Validate()
        {
            if (Schema != 1 || !Circuit.Finite(GridMeters) || GridMeters <= 0 || GridMeters > 1.0 ||
                Instances == null || Instances.Count > 2048)
                throw new InvalidDataException("积木装配定义无效。");

            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenCells = new HashSet<string>();
            if (CircuitLinks != null)
            {
                var parts = new HashSet<Guid>();
                foreach (var link in CircuitLinks)
                {
                    Guid id;
                    if (!Guid.TryParse(link.Key, out id) || link.Value == null || link.Value.Length == 0 ||
                        link.Value.Length > 4 || link.Value.Any(value => !Guid.TryParse(value, out id) || !parts.Add(id)))
                        throw new InvalidDataException("2D / 3D 元件关联无效或重复。");
                }
            }
            foreach (var i in Instances)
            {
                Guid g;
                if (i == null || !Guid.TryParse(i.Id, out g) || !ids.Add(i.Id))
                    throw new InvalidDataException("积木实例 ID 无效或重复。");
                if (i.VisualMesh != null) i.VisualMesh.Validate();
                if (i.Orient < 0 || i.Orient >= 24)
                    throw new InvalidDataException("积木 " + i.Id + " 的朝向无效。");
                BlockCatalog.Get(i.Type);
                foreach (var c in Cells(i))
                    if (!seenCells.Add(c))
                        throw new InvalidDataException("积木 " + i.Id + " 与其他积木重叠。");
            }
            if (Wires != null)
            {
                var wireIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var w in Wires)
                {
                    Guid g;
                    if (w == null || !Guid.TryParse(w.Id, out g) || !wireIds.Add(w.Id))
                        throw new InvalidDataException("三维导线 ID 无效或重复。");
                    var a = FindBlock(w.FromBlockId);
                    var b = FindBlock(w.ToBlockId);
                    if (a == null || b == null)
                        throw new InvalidDataException("三维导线引用了不存在的积木。");
                    ValidateTerminal(a, w.FromTerminal);
                    ValidateTerminal(b, w.ToTerminal);
                }
            }
            if (Inputs != null)
            {
                foreach (var inp in Inputs)
                {
                    if (inp == null || FindBlock(inp.BlockId) == null || string.IsNullOrWhiteSpace(inp.Source))
                        throw new InvalidDataException("操作输入绑定引用了无效积木或输入源。");
                }
            }
            if (DriveKeys != null && !DriveController.Valid(DriveKeys))
                throw new InvalidDataException("驾驶控制器键位无效或重复。");
            if (Environment != null)
            {
                Environment.Validate();
            }
            if (Constraints != null)
            {
                var cIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in Constraints)
                {
                    if (c == null) throw new InvalidDataException("机械约束项不能为空。");
                    c.Validate(FindBlock);
                    if (!cIds.Add(c.Id)) throw new InvalidDataException("机械约束 ID 重复：" + c.Id);
                }
            }
        }

        public double TotalMassKg()
        {
            if (Instances == null) return 0;
            var g = GridMeters > 0 ? GridMeters : DefaultGrid;
            return Instances.Sum(i => MechanicalPhysicsCalculator.ComputeProperties(i, g).MassKg);
        }

        public static int[] EffectiveSize(BlockInstance b)
        {
            var d = BlockCatalog.Get(b.Type);
            return BlockOrientation.RotatedSize(b.Orient, d.SizeX, d.SizeY, d.SizeZ);
        }

        internal static IEnumerable<string> Cells(BlockInstance b)
        {
            var sz = EffectiveSize(b);
            for (var dx = 0; dx < sz[0]; dx++)
                for (var dy = 0; dy < sz[1]; dy++)
                    for (var dz = 0; dz < sz[2]; dz++)
                        yield return (b.X + dx) + "," + (b.Y + dy) + "," + (b.Z + dz);
        }

        internal static IEnumerable<int[]> CellCoords(BlockInstance b)
        {
            var sz = EffectiveSize(b);
            for (var dx = 0; dx < sz[0]; dx++)
                for (var dy = 0; dy < sz[1]; dy++)
                    for (var dz = 0; dz < sz[2]; dz++)
                        yield return new[] { b.X + dx, b.Y + dy, b.Z + dz };
        }

        internal static bool Touches(BlockInstance a, BlockInstance b)
        {
            var ca = CellCoords(a).ToList();
            foreach (var p in CellCoords(b))
                foreach (var q in ca)
                    if (Math.Abs(p[0] - q[0]) + Math.Abs(p[1] - q[1]) + Math.Abs(p[2] - q[2]) == 1)
                        return true;
            return false;
        }

        /// <summary>Summarizes the compiled machine topology and basic engineering checks.</summary>
        public BlockCompileSummary Summarize()
        {
            Validate();
            var summary = new BlockCompileSummary
            {
                BlockCount = Instances.Count,
                WireCount = Wires == null ? 0 : Wires.Count,
                TotalMassKg = TotalMassKg(),
                Warnings = new List<string>()
            };
            if (Instances.Count == 0) return summary;

            var structural = Instances.Where(i => !BlockCatalog.Get(i.Type).IsArticulated).ToList();
            var articulated = Instances.Where(i => BlockCatalog.Get(i.Type).IsArticulated).ToList();
            var clusters = GroupConnected(structural, Constraints);
            var activeStructJoints = Constraints == null ? 0 : Constraints.Count(c =>
                IsKinematicConstraint(c) &&
                structural.Any(s => string.Equals(s.Id, c.ParentBlockId, StringComparison.OrdinalIgnoreCase)) &&
                structural.Any(s => string.Equals(s.Id, c.ChildBlockId, StringComparison.OrdinalIgnoreCase)));
            summary.RigidBodyCount = clusters.Count + articulated.Count;
            summary.JointCount = articulated.Count + activeStructJoints;
            summary.ActuatorCount = Instances.Count(b => BlockCatalog.Get(b.Type).Actuated);

            double mx = 0, my = 0, mz = 0, totalM = 0;
            foreach (var b in Instances)
            {
                var props = MechanicalPhysicsCalculator.ComputeProperties(b, GridMeters);
                var sz = EffectiveSize(b);
                var cx = (b.X + sz[0] * 0.5) * GridMeters;
                var cy = (b.Y + sz[1] * 0.5) * GridMeters;
                var cz = (b.Z + sz[2] * 0.5) * GridMeters;
                mx += props.MassKg * cx; my += props.MassKg * cy; mz += props.MassKg * cz; totalM += props.MassKg;
            }
            if (totalM > 0)
            {
                summary.ComX = mx / totalM;
                summary.ComY = my / totalM;
                summary.ComZ = mz / totalM;
            }

            if (clusters.Count > 1)
                summary.Warnings.Add("检测到 " + clusters.Count + " 个未相连的结构刚体组，将在物理中各自自由下落。");

            var topo = BlockPowerTopology.Analyze(this, true);
            summary.PowerDomains = topo.Domains;
            summary.PowerBranches = topo.Branches;
            summary.PowerIssues = topo.Issues;
            summary.PoweredActuatorCount = topo.Branches == null ? 0
                : topo.Branches.Count(b => b != null && BlockPowerTopology.IsMotorLoad(b.BlockType) && b.Status == PowerConnectionStatus.Closed);
            foreach (var issue in topo.Issues)
            {
                if (!string.IsNullOrWhiteSpace(issue.Message) && !summary.Warnings.Contains(issue.Message))
                    summary.Warnings.Add(issue.Message);
            }

            return summary;
        }

        internal static bool IsKinematicConstraint(BlockConstraint c)
        {
            if (c == null || !c.Enabled) return false;
            var k = (c.Kind ?? "").Trim().ToLowerInvariant();
            return k == BlockConstraint.Revolute || k == BlockConstraint.Prismatic ||
                   k == BlockConstraint.SpringDamper || k == BlockConstraint.Universal;
        }

        internal static bool IsFixedConstraint(BlockConstraint c)
        {
            if (c == null || !c.Enabled) return false;
            return string.Equals(c.Kind, BlockConstraint.Fixed, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool MatchesBlockPair(BlockConstraint c, string idA, string idB)
        {
            if (c == null) return false;
            return (string.Equals(c.ParentBlockId, idA, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(c.ChildBlockId, idB, StringComparison.OrdinalIgnoreCase)) ||
                   (string.Equals(c.ParentBlockId, idB, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(c.ChildBlockId, idA, StringComparison.OrdinalIgnoreCase));
        }

        internal static bool IsStructuralSplitConstraint(BlockConstraint c)
        {
            return IsKinematicConstraint(c) && !c.AutoGenerated;
        }

        internal static List<List<BlockInstance>> GroupConnected(List<BlockInstance> blocks, List<BlockConstraint> constraints = null)
        {
            var n = blocks.Count;
            var parent = new int[n];
            for (var i = 0; i < n; i++) parent[i] = i;
            Func<int, int> find = null;
            find = x => parent[x] == x ? x : (parent[x] = find(parent[x]));
            for (var i = 0; i < n; i++)
            {
                for (var j = i + 1; j < n; j++)
                {
                    var a = blocks[i];
                    var b = blocks[j];
                    var hasActiveKinematic = constraints != null && constraints.Any(c => IsStructuralSplitConstraint(c) && MatchesBlockPair(c, a.Id, b.Id));
                    if (hasActiveKinematic) continue;
                    var hasActiveFixed = constraints != null && constraints.Any(c => IsFixedConstraint(c) && MatchesBlockPair(c, a.Id, b.Id));
                    if (hasActiveFixed || Touches(a, b))
                    {
                        var ra = find(i); var rb = find(j);
                        if (ra != rb) parent[ra] = rb;
                    }
                }
            }
            var groups = new Dictionary<int, List<BlockInstance>>();
            for (var i = 0; i < n; i++)
            {
                var r = find(i);
                List<BlockInstance> list;
                if (!groups.TryGetValue(r, out list)) groups.Add(r, list = new List<BlockInstance>());
                list.Add(blocks[i]);
            }
            return groups.Values.ToList();
        }

        public static double[] ComputeConstraintPivot(BlockInstance parentBlock, BlockInstance childBlock, double g)
        {
            if (parentBlock != null && childBlock != null)
            {
                var cellsA = CellCoords(parentBlock).ToList();
                var cellsB = CellCoords(childBlock).ToList();
                double sx = 0, sy = 0, sz = 0;
                var count = 0;
                foreach (var p in cellsA)
                {
                    foreach (var q in cellsB)
                    {
                        if (Math.Abs(p[0] - q[0]) + Math.Abs(p[1] - q[1]) + Math.Abs(p[2] - q[2]) == 1)
                        {
                            sx += (p[0] + q[0] + 1.0) * 0.5 * g;
                            sy += (p[1] + q[1] + 1.0) * 0.5 * g;
                            sz += (p[2] + q[2] + 1.0) * 0.5 * g;
                            count++;
                        }
                    }
                }
                if (count > 0) return new[] { sx / count, sy / count, sz / count };

                var szA = EffectiveSize(parentBlock);
                var szB = EffectiveSize(childBlock);
                return new[]
                {
                    ((parentBlock.X + szA[0] * 0.5) + (childBlock.X + szB[0] * 0.5)) * 0.5 * g,
                    ((parentBlock.Y + szA[1] * 0.5) + (childBlock.Y + szB[1] * 0.5)) * 0.5 * g,
                    ((parentBlock.Z + szA[2] * 0.5) + (childBlock.Z + szB[2] * 0.5)) * 0.5 * g
                };
            }
            var target = childBlock ?? parentBlock;
            if (target == null) return new[] { 0.0, 0.0, 0.0 };
            var szT = EffectiveSize(target);
            return new[]
            {
                (target.X + szT[0] * 0.5) * g,
                (target.Y + szT[1] * 0.5) * g,
                (target.Z + szT[2] * 0.5) * g
            };
        }

        /// <summary>
        /// Compiles to a MuJoCo MJCF scene (SI, +Z up, +X forward).
        /// Connected structural/electrical blocks weld into compound rigid bodies via Union-Find;
        /// wheels, servos, and linear actuators attach as articulated child bodies with contact exclusions.
        /// </summary>
        public string ToMjcf(string modelName)
        {
            return CompilePlan(modelName).MjcfXml;
        }

        /// <summary>
        /// Compiles to a MuJoCo MJCF scene plus body/actuator metadata using the assembly's configured BlockEnvironment.
        /// </summary>
        public CompiledMachinePlan CompilePlan(string modelName)
        {
            var slope = Environment != null ? Environment.SlopeDegrees : 0.0;
            return CompilePlan(modelName, slope);
        }

        /// <summary>
        /// Compiles to a MuJoCo MJCF scene plus body/actuator metadata for live 60fps MuJoCoSession driving.
        /// </summary>
        public CompiledMachinePlan CompilePlan(string modelName, double slopeDegrees)
        {
            Validate();
            var safeName = string.IsNullOrWhiteSpace(modelName) ? "electroforge_machine" :
                new string(modelName.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
            var g = GridMeters;
            var inv = CultureInfo.InvariantCulture;
            Func<double, string> f = v => v.ToString("0.#####", inv);
            var env = Environment ?? BlockEnvironment.Default();
            var gravityMag = env.GravityMps2 > 0 ? env.GravityMps2 : 9.81;
            var mu = env.GroundFriction > 0 ? env.GroundFriction : 0.8;
            var slopeRad = slopeDegrees * Math.PI / 180.0;
            var hasSlope = Math.Abs(slopeDegrees) > 1e-4;
            var obstacles = env.Obstacles ?? new List<TerrainObstacle>();

            var structural = Instances.Where(i => !BlockCatalog.Get(i.Type).IsArticulated).ToList();
            var articulated = Instances.Where(i => BlockCatalog.Get(i.Type).IsArticulated).ToList();
            var clusters = GroupConnected(structural, Constraints);

            // Compute vertical clearance so lowest geometry sits slightly above z = 0
            double minZ = 0;
            if (Instances.Count > 0)
            {
                minZ = double.MaxValue;
                foreach (var b in Instances)
                {
                    var d = BlockCatalog.Get(b.Type);
                    var sz = EffectiveSize(b);
                    var cz = (b.Z + sz[2] * 0.5) * g;
                    var halfH = d.Kind == "wheel" || d.Kind == "caster" ? d.RadiusMeters : sz[2] * 0.5 * g;
                    if (cz - halfH < minZ) minZ = cz - halfH;
                }
            }
            var liftZ = -minZ + 0.005;

            var plan = new CompiledMachinePlan
            {
                LiftZ = liftZ,
                SlopeDegrees = slopeDegrees,
                HasRootFreeJoint = clusters.Count > 0 || articulated.Count > 0,
                Bodies = new List<CompiledBodySpec>(),
                Actuators = new List<CompiledActuatorSpec>()
            };

            var sb = new StringBuilder();
            sb.AppendLine("<mujoco model=\"" + safeName + "\">");
            sb.AppendLine("  <compiler angle=\"radian\" autolimits=\"true\"/>");
            // Always use true vertical gravity; represent arena slope with native MuJoCo inclined static geometry.
            sb.AppendLine("  <option timestep=\"0.002\" integrator=\"implicitfast\" gravity=\"0 0 " + f(-gravityMag) + "\"/>");
            sb.AppendLine("  <default>");
            sb.AppendLine("    <joint damping=\"0.015\" armature=\"0.002\" solreflimit=\"0.003 1\" solimplimit=\"0.995 0.999 0.0002\"/>");
            sb.AppendLine("    <geom condim=\"4\" friction=\"" + f(mu) + " 0.02 0.002\" solref=\"0.01 1\" solimp=\"0.95 0.99 0.001\"/>");
            sb.AppendLine("  </default>");
            if (obstacles.Any(o => string.Equals(o.Kind, "ramp", StringComparison.OrdinalIgnoreCase)))
            {
                sb.AppendLine("  <asset>");
                for (var oi = 0; oi < obstacles.Count; oi++)
                {
                    var obs = obstacles[oi];
                    if (!string.Equals(obs.Kind, "ramp", StringComparison.OrdinalIgnoreCase)) continue;
                    var hx = obs.LengthX * 0.5;
                    var hy = obs.WidthY * 0.5;
                    var hz = obs.HeightZ;
                    var verts =
                        f(-hx) + " " + f(-hy) + " 0  " +
                        f(-hx) + " " + f(hy) + " 0  " +
                        f(hx) + " " + f(-hy) + " 0  " +
                        f(hx) + " " + f(hy) + " 0  " +
                        f(hx) + " " + f(-hy) + " " + f(hz) + "  " +
                        f(hx) + " " + f(hy) + " " + f(hz);
                    sb.AppendLine("    <mesh name=\"obs_ramp_mesh_" + oi + "\" vertex=\"" + verts + "\"/>");
                }
                sb.AppendLine("  </asset>");
            }
            sb.AppendLine("  <worldbody>");
            sb.AppendLine("    <light pos=\"0 0 3\" dir=\"0 0 -1\"/>");
            if (hasSlope)
            {
                const double slopeHalfThickness = 0.10;
                var slopeCx = slopeHalfThickness * Math.Sin(slopeRad);
                var slopeCz = -slopeHalfThickness * Math.Cos(slopeRad);
                sb.AppendLine("    <geom name=\"slope_ground\" type=\"box\" pos=\"" + f(slopeCx) + " 0 " + f(slopeCz) +
                    "\" euler=\"0 " + f(-slopeRad) + " 0\" size=\"25 10 " + f(slopeHalfThickness) +
                    "\" priority=\"1\" friction=\"" + f(mu) + " 0.02 0.002\" rgba=\"0.85 0.88 0.92 1\"/>");
            }
            else
            {
                sb.AppendLine("    <geom name=\"ground\" type=\"plane\" size=\"5 5 0.1\" priority=\"1\" friction=\"" +
                    f(mu) + " 0.02 0.002\" rgba=\"0.85 0.88 0.92 1\"/>");
            }
            for (var oi = 0; oi < obstacles.Count; oi++)
            {
                EmitObstacleMjcf(sb, obstacles[oi], oi, mu, slopeRad, f);
            }

            var actuators = new List<string>();
            var excludes = new List<string>();
            var equalities = new List<string>();
            var attachedArticulated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var attachedClusters = new HashSet<int>();
            var blockToJointName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var blockToCluster = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var cIdx = 0; cIdx < clusters.Count; cIdx++)
                foreach (var b in clusters[cIdx])
                    blockToCluster[b.Id] = cIdx;

            var geomIndex = 0;
            var nextDof = 0;
            var rootChassisIndex = 0;

            // Identify structural clusters that are explicit children of another structural cluster or an articulated payload carrier
            var explicitChildClusters = new HashSet<int>();
            if (Constraints != null)
            {
                foreach (var c in Constraints)
                {
                    if (!IsKinematicConstraint(c)) continue;
                    int pIdx, chIdx;
                    if (blockToCluster.TryGetValue(c.ParentBlockId, out pIdx) &&
                        blockToCluster.TryGetValue(c.ChildBlockId, out chIdx) &&
                        pIdx != chIdx)
                    {
                        explicitChildClusters.Add(chIdx);
                    }
                    else if (blockToCluster.TryGetValue(c.ChildBlockId, out chIdx) &&
                             articulated.Any(a => string.Equals(a.Id, c.ParentBlockId, StringComparison.OrdinalIgnoreCase)))
                    {
                        explicitChildClusters.Add(chIdx);
                    }
                }
            }

            // Order root candidate clusters: non-explicit-child clusters first, then lowest minZ (ground base first), then heaviest
            var clusterOrder = Enumerable.Range(0, clusters.Count)
                .OrderBy(i => explicitChildClusters.Contains(i) ? 1 : 0)
                .ThenBy(i => clusters[i].Min(b => b.Z))
                .ThenByDescending(i => clusters[i].Sum(b => MechanicalPhysicsCalculator.ComputeProperties(b, g).MassKg))
                .ThenBy(i => i)
                .ToList();

            foreach (var cIdx in clusterOrder)
            {
                if (attachedClusters.Contains(cIdx)) continue;
                var cluster = clusters[cIdx];
                attachedClusters.Add(cIdx);
                var midY = cluster.Average(b => (b.Y + EffectiveSize(b)[1] * 0.5) * g);
                var bodyName = "chassis_" + (rootChassisIndex++);
                plan.Bodies.Add(new CompiledBodySpec { BodyName = bodyName, IsCenteredLocal = false, Blocks = cluster.ToList() });
                if (hasSlope)
                {
                    var clusterMinZ = double.MaxValue;
                    foreach (var b in cluster)
                    {
                        var sz = EffectiveSize(b);
                        var bz = b.Z * g;
                        if (bz < clusterMinZ) clusterMinZ = bz;
                    }
                    foreach (var a in articulated)
                    {
                        if (attachedArticulated.Contains(a.Id)) continue;
                        if (!cluster.Any(s => Touches(s, a))) continue;
                        var ad = BlockCatalog.Get(a.Type);
                        var asz = EffectiveSize(a);
                        var acz = (a.Z + asz[2] * 0.5) * g;
                        var halfH = ad.Kind == "wheel" || ad.Kind == "caster" ? ad.RadiusMeters : asz[2] * 0.5 * g;
                        if (acz - halfH < clusterMinZ) clusterMinZ = acz - halfH;
                    }
                    var onGround = clusterMinZ <= minZ + 0.025;
                    if (onGround)
                    {
                        var px = -liftZ * Math.Sin(slopeRad);
                        var pz = liftZ * Math.Cos(slopeRad);
                        sb.AppendLine("    <body name=\"" + bodyName + "\" pos=\"" + f(px) + " 0 " + f(pz) +
                            "\" euler=\"0 " + f(-slopeRad) + " 0\">");
                    }
                    else
                    {
                        var clusterCenterX = cluster.Average(b => (b.X + EffectiveSize(b)[0] * 0.5) * g);
                        var slopeAtX = clusterCenterX * Math.Tan(slopeRad);
                        sb.AppendLine("    <body name=\"" + bodyName + "\" pos=\"0 0 " + f(liftZ + Math.Max(0.0, slopeAtX)) + "\">");
                    }
                }
                else
                {
                    sb.AppendLine("    <body name=\"" + bodyName + "\" pos=\"0 0 " + f(liftZ) + "\">");
                }
                sb.AppendLine("      <freejoint name=\"" + bodyName + "_free\"/>");
                nextDof += 6;

                EmitStructuralClusterGeoms(sb, cluster, 0, 0, 0, g, f, "      ", ref geomIndex);
                EmitClusterChildren(sb, bodyName, cIdx, cluster, 0, 0, 0, clusters, articulated, blockToCluster,
                    attachedClusters, attachedArticulated, blockToJointName, g, midY, f, "      ",
                    ref geomIndex, ref nextDof, actuators, excludes, plan);

                sb.AppendLine("    </body>");
            }

            // Emit gear / equality constraints between compiled articulated joints (enabled only)
            if (Constraints != null)
            {
                foreach (var c in Constraints)
                {
                    if (!c.Enabled || !string.Equals(c.Kind, BlockConstraint.Gear, StringComparison.OrdinalIgnoreCase)) continue;
                    string j1, j2;
                    if (blockToJointName.TryGetValue(c.ParentBlockId, out j1) && blockToJointName.TryGetValue(c.ChildBlockId, out j2))
                    {
                        var ratio = Math.Abs(c.GearRatio) > 1e-6 ? c.GearRatio : -1.0;
                        equalities.Add("<joint joint1=\"" + j1 + "\" joint2=\"" + j2 + "\" polycoef=\"0 " + f(ratio) + " 0 0 0\"/>");
                    }
                }
            }

            // Any standalone articulated blocks not touching a structural cluster
            foreach (var a in articulated)
            {
                if (attachedArticulated.Contains(a.Id)) continue;
                var d = BlockCatalog.Get(a.Type);
                var sz = EffectiveSize(a);
                var cx = (a.X + sz[0] * 0.5) * g;
                var cy = (a.Y + sz[1] * 0.5) * g;
                var cz = (a.Z + sz[2] * 0.5) * g + liftZ;
                var name = d.Type + "_" + (geomIndex++);
                plan.Bodies.Add(new CompiledBodySpec { BodyName = name, IsCenteredLocal = true, LocalOriginX = cx, LocalOriginY = cy, LocalOriginZ = cz - liftZ, Blocks = new List<BlockInstance> { a } });
                sb.AppendLine("    <body name=\"" + name + "\" pos=\"" + f(cx) + " " + f(cy) + " " + f(cz) + "\">");
                sb.AppendLine("      <freejoint name=\"" + name + "_free\"/>");
                nextDof += 6;
                EmitArticulatedGeom(sb, name, a, d, g, f, "      ");
                sb.AppendLine("    </body>");
            }

            sb.AppendLine("  </worldbody>");
            if (excludes.Count > 0)
            {
                sb.AppendLine("  <contact>");
                foreach (var ex in excludes) sb.AppendLine("    " + ex);
                sb.AppendLine("  </contact>");
            }
            if (equalities.Count > 0)
            {
                sb.AppendLine("  <equality>");
                foreach (var eq in equalities) sb.AppendLine("    " + eq);
                sb.AppendLine("  </equality>");
            }
            if (actuators.Count > 0)
            {
                sb.AppendLine("  <actuator>");
                foreach (var act in actuators) sb.AppendLine("    " + act);
                sb.AppendLine("  </actuator>");
            }
            sb.AppendLine("</mujoco>");
            plan.MjcfXml = sb.ToString();
            foreach (var actuator in plan.Actuators)
            {
                var route = DriveController.RouteFor(this, actuator.BlockId);
                if (route == DriveRoute.Automatic && !string.IsNullOrEmpty(actuator.ElectricalBlockId) &&
                    !string.Equals(actuator.ElectricalBlockId, actuator.BlockId, StringComparison.OrdinalIgnoreCase))
                    route = DriveController.RouteFor(this, actuator.ElectricalBlockId);
                actuator.Route = route;

                bool chRev;
                var ch = DriveController.ChannelFor(this, actuator.BlockId, out chRev);
                if (string.IsNullOrEmpty(ch) && !string.IsNullOrEmpty(actuator.ElectricalBlockId) &&
                    !string.Equals(actuator.ElectricalBlockId, actuator.BlockId, StringComparison.OrdinalIgnoreCase))
                    ch = DriveController.ChannelFor(this, actuator.ElectricalBlockId, out chRev);
                actuator.ControlChannel = ch;
                actuator.ControlChannelReversed = chRev;
            }
            plan.GetOrUpdateTopology(this, true);
            return plan;
        }

        private BlockInstance FindCoupledDriveMotor(BlockInstance wheel, List<BlockInstance> cluster)
        {
            // BFS through touching or explicitly constrained shaft/bearing/motor parts in the structural cluster to locate a driving dc_motor
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { wheel.Id };
            var queue = new Queue<BlockInstance>();
            queue.Enqueue(wheel);
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                foreach (var cand in cluster)
                {
                    if (visited.Contains(cand.Id)) continue;
                    var dc = BlockCatalog.Get(cand.Type);
                    if (dc.Kind != "motor" && dc.Kind != "shaft" && dc.Kind != "bearing") continue;
                    var linkedByConstraint = Constraints != null && Constraints.Any(c =>
                        (string.Equals(c.ParentBlockId, cur.Id, StringComparison.OrdinalIgnoreCase) && string.Equals(c.ChildBlockId, cand.Id, StringComparison.OrdinalIgnoreCase)) ||
                        (string.Equals(c.ParentBlockId, cand.Id, StringComparison.OrdinalIgnoreCase) && string.Equals(c.ChildBlockId, cur.Id, StringComparison.OrdinalIgnoreCase)));
                    if (!linkedByConstraint && !Touches(cur, cand)) continue;
                    if (dc.Kind == "motor") return cand;
                    visited.Add(cand.Id);
                    queue.Enqueue(cand);
                }
            }
            return null;
        }

        private static void EmitStructuralClusterGeoms(StringBuilder sb, List<BlockInstance> cluster,
            double originX, double originY, double originZ, double g, Func<double, string> f, string indent, ref int geomIndex)
        {
            foreach (var b in cluster)
            {
                var d = BlockCatalog.Get(b.Type);
                var props = MechanicalPhysicsCalculator.ComputeProperties(b, g);
                var sz = EffectiveSize(b);
                var cx = (b.X + sz[0] * 0.5) * g - originX;
                var cy = (b.Y + sz[1] * 0.5) * g - originY;
                var cz = (b.Z + sz[2] * 0.5) * g - originZ;
                var gName = d.Type + "_" + (geomIndex++);
                sb.AppendLine(indent + "<geom name=\"" + gName + "_col\" type=\"box\" pos=\"" +
                    f(cx) + " " + f(cy) + " " + f(cz) + "\" size=\"" +
                    f(sz[0] * 0.5 * g) + " " + f(sz[1] * 0.5 * g) + " " + f(sz[2] * 0.5 * g) +
                    "\" mass=\"" + f(props.MassKg) + "\" rgba=\"" + d.Rgba + "\"/>");
            }
        }

        private void EmitClusterChildren(StringBuilder sb, string parentBody, int parentClusterIdx, List<BlockInstance> cluster,
            double parentOx, double parentOy, double parentOz,
            List<List<BlockInstance>> clusters, List<BlockInstance> articulated,
            Dictionary<string, int> blockToCluster, HashSet<int> attachedClusters, HashSet<string> attachedArticulated,
            Dictionary<string, string> blockToJointName, double g, double midY, Func<double, string> f, string indent,
            ref int geomIndex, ref int nextDof, List<string> actuators, List<string> excludes, CompiledMachinePlan plan)
        {
            // 1. Attach articulated blocks that touch or are constrained to this structural cluster
            foreach (var a in articulated)
            {
                if (attachedArticulated.Contains(a.Id)) continue;
                var linkedByConstraint = Constraints != null && Constraints.Any(c =>
                    (string.Equals(c.ChildBlockId, a.Id, StringComparison.OrdinalIgnoreCase) && cluster.Any(s => string.Equals(s.Id, c.ParentBlockId, StringComparison.OrdinalIgnoreCase))) ||
                    (string.Equals(c.ParentBlockId, a.Id, StringComparison.OrdinalIgnoreCase) && cluster.Any(s => string.Equals(s.Id, c.ChildBlockId, StringComparison.OrdinalIgnoreCase))));
                if (!linkedByConstraint && !cluster.Any(s => Touches(s, a))) continue;
                attachedArticulated.Add(a.Id);
                var jointName = EmitArticulatedChild(sb, parentBody, a, cluster, parentOx, parentOy, parentOz,
                    clusters, articulated, blockToCluster, attachedClusters, attachedArticulated, blockToJointName,
                    g, midY, f, indent, ref geomIndex, ref nextDof, actuators, excludes, plan);
                if (!string.IsNullOrEmpty(jointName)) blockToJointName[a.Id] = jointName;
            }

            // 2. Attach child structural clusters connected via explicit enabled kinematic constraints (revolute/prismatic/spring_damper/universal)
            if (Constraints == null) return;
            foreach (var c in Constraints)
            {
                if (!IsKinematicConstraint(c)) continue;
                int pIdx, chIdx;
                if (!blockToCluster.TryGetValue(c.ParentBlockId, out pIdx) || !blockToCluster.TryGetValue(c.ChildBlockId, out chIdx))
                    continue;
                if (pIdx != parentClusterIdx || chIdx == parentClusterIdx || attachedClusters.Contains(chIdx))
                    continue;

                attachedClusters.Add(chIdx);
                var childCluster = clusters[chIdx];
                var pBlock = FindBlock(c.ParentBlockId);
                var chBlock = FindBlock(c.ChildBlockId);
                var pivot = ComputeConstraintPivot(pBlock, chBlock, g);
                var childBodyName = "sub_" + chIdx;
                plan.Bodies.Add(new CompiledBodySpec
                {
                    BodyName = childBodyName,
                    IsCenteredLocal = false,
                    LocalOriginX = pivot[0],
                    LocalOriginY = pivot[1],
                    LocalOriginZ = pivot[2],
                    Blocks = childCluster.ToList()
                });

                sb.AppendLine(indent + "<body name=\"" + childBodyName + "\" pos=\"" +
                    f(pivot[0] - parentOx) + " " + f(pivot[1] - parentOy) + " " + f(pivot[2] - parentOz) + "\">");
                var jointName = EmitExplicitStructuralJoint(sb, childBodyName, c, f, indent + "  ", ref nextDof);
                if (!string.IsNullOrEmpty(jointName))
                    blockToJointName[c.ChildBlockId] = jointName;
                EmitStructuralClusterGeoms(sb, childCluster, pivot[0], pivot[1], pivot[2], g, f, indent + "  ", ref geomIndex);
                EmitClusterChildren(sb, childBodyName, chIdx, childCluster, pivot[0], pivot[1], pivot[2],
                    clusters, articulated, blockToCluster, attachedClusters, attachedArticulated, blockToJointName,
                    g, midY, f, indent + "  ", ref geomIndex, ref nextDof, actuators, excludes, plan);
                sb.AppendLine(indent + "</body>");
                excludes.Add("<exclude name=\"ex_" + parentBody + "_" + childBodyName + "\" body1=\"" + parentBody + "\" body2=\"" + childBodyName + "\"/>");
            }
        }

        private static string EmitExplicitStructuralJoint(StringBuilder sb, string bodyName, BlockConstraint c,
            Func<double, string> f, string indent, ref int nextDof)
        {
            var kind = (c.Kind ?? "").Trim().ToLowerInvariant();
            var axLen = Math.Sqrt(c.AxisX * c.AxisX + c.AxisY * c.AxisY + c.AxisZ * c.AxisZ);
            var axStr = axLen > 1e-9
                ? (f(c.AxisX / axLen) + " " + f(c.AxisY / axLen) + " " + f(c.AxisZ / axLen))
                : "0 1 0";
            var dampAttr = " damping=\"" + f(Math.Max(0.0, c.Damping)) + "\"";
            var stiffAttr = c.Stiffness > 0 ? (" stiffness=\"" + f(c.Stiffness) + "\"") : "";
            var flAttr = c.FrictionLoss > 0 ? (" frictionloss=\"" + f(c.FrictionLoss) + "\"") : "";
            var limAttr = c.HasLimits ? (" range=\"" + f(c.LowerLimit) + " " + f(c.UpperLimit) + "\"") : "";

            if (kind == BlockConstraint.Prismatic || kind == BlockConstraint.SpringDamper)
            {
                var jName = bodyName + "_slide";
                nextDof += 1;
                sb.AppendLine(indent + "<joint name=\"" + jName + "\" type=\"slide\" axis=\"" + axStr + "\"" +
                    limAttr + dampAttr + stiffAttr + flAttr + "/>");
                return jName;
            }
            if (kind == BlockConstraint.Universal)
            {
                var jName = bodyName + "_ball";
                nextDof += 3;
                sb.AppendLine(indent + "<joint name=\"" + jName + "\" type=\"ball\"" + dampAttr + stiffAttr + "/>");
                return jName;
            }
            var hName = bodyName + "_hinge";
            nextDof += 1;
            sb.AppendLine(indent + "<joint name=\"" + hName + "\" type=\"hinge\" axis=\"" + axStr + "\"" +
                limAttr + dampAttr + stiffAttr + flAttr + "/>");
            return hName;
        }

        private string EmitArticulatedChild(StringBuilder sb, string parentBody, BlockInstance a, List<BlockInstance> cluster,
            double parentOx, double parentOy, double parentOz,
            List<List<BlockInstance>> clusters, List<BlockInstance> articulated,
            Dictionary<string, int> blockToCluster, HashSet<int> attachedClusters, HashSet<string> attachedArticulated,
            Dictionary<string, string> blockToJointName, double g, double midY,
            Func<double, string> f, string indent, ref int geomIndex, ref int nextDof, List<string> actuators, List<string> excludes, CompiledMachinePlan plan)
        {
            var d = BlockCatalog.Get(a.Type);
            var sz = EffectiveSize(a);
            var cx = (a.X + sz[0] * 0.5) * g;
            var cy = (a.Y + sz[1] * 0.5) * g;
            var cz = (a.Z + sz[2] * 0.5) * g;
            var name = d.Type + "_" + (geomIndex++);
            var axis = BlockOrientation.RotateVector(a.Orient, d.AxisX, d.AxisY, d.AxisZ);
            var side = cy > midY + 1e-4 ? "left" : (cy < midY - 1e-4 ? "right" : "center");

            // Check for an explicit BlockConstraint governing this articulated child
            BlockConstraint explicitCst = null;
            if (Constraints != null)
            {
                explicitCst = Constraints.FirstOrDefault(c =>
                    !string.Equals(c.Kind, BlockConstraint.Gear, StringComparison.OrdinalIgnoreCase) &&
                    ((string.Equals(c.ChildBlockId, a.Id, StringComparison.OrdinalIgnoreCase) && cluster.Any(s => string.Equals(s.Id, c.ParentBlockId, StringComparison.OrdinalIgnoreCase))) ||
                     (string.Equals(c.ParentBlockId, a.Id, StringComparison.OrdinalIgnoreCase) && cluster.Any(s => string.Equals(s.Id, c.ChildBlockId, StringComparison.OrdinalIgnoreCase)))));
                if (explicitCst == null)
                {
                    explicitCst = Constraints.FirstOrDefault(c =>
                        string.Equals(c.ChildBlockId, a.Id, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(c.Kind, BlockConstraint.Gear, StringComparison.OrdinalIgnoreCase));
                }
            }
            var isLocked = explicitCst != null && (!explicitCst.Enabled || string.Equals(explicitCst.Kind, BlockConstraint.Fixed, StringComparison.OrdinalIgnoreCase));
            var axLen = explicitCst != null ? Math.Sqrt(explicitCst.AxisX * explicitCst.AxisX + explicitCst.AxisY * explicitCst.AxisY + explicitCst.AxisZ * explicitCst.AxisZ) : 0.0;
            var axStr = (explicitCst != null && axLen > 1e-6)
                ? (f(explicitCst.AxisX / axLen) + " " + f(explicitCst.AxisY / axLen) + " " + f(explicitCst.AxisZ / axLen))
                : (axis[0] + " " + axis[1] + " " + axis[2]);

            plan.Bodies.Add(new CompiledBodySpec
            {
                BodyName = name,
                IsCenteredLocal = true,
                LocalOriginX = cx,
                LocalOriginY = cy,
                LocalOriginZ = cz,
                Blocks = new List<BlockInstance> { a }
            });
            string jointName = null;

            sb.AppendLine(indent + "<body name=\"" + name + "\" pos=\"" + f(cx - parentOx) + " " + f(cy - parentOy) + " " + f(cz - parentOz) + "\">");
            if (d.Kind == "rotor")
            {
                var j = f(MotorModel.RotorInertia);
                sb.AppendLine(indent + "  <inertial pos=\"0 0 0\" mass=\"" +
                    f(MechanicalPhysicsCalculator.GetParam(a, "massKg", d.MassKg)) +
                    "\" diaginertia=\"" + j + " " + j + " " + j + "\"/>");
            }
            if (!isLocked)
            {
                var dofIdx = nextDof;
                nextDof += d.Kind == "caster" ? 3 : 1;
                var stiffAttr = explicitCst != null && explicitCst.Stiffness > 0 ? (" stiffness=\"" + f(explicitCst.Stiffness) + "\"") : "";
                var flAttr = explicitCst != null && explicitCst.FrictionLoss > 0 ? (" frictionloss=\"" + f(explicitCst.FrictionLoss) + "\"") : "";

                if (d.Kind == "linear" || d.Kind == "rail" ||
                    (explicitCst != null && string.Equals(explicitCst.Kind, BlockConstraint.Prismatic, StringComparison.OrdinalIgnoreCase)))
                {
                    jointName = name + "_slide";
                    var damp = explicitCst != null ? Math.Max(0.0, explicitCst.Damping) : 0.05;
                    string limAttr;
                    if (explicitCst != null)
                        limAttr = explicitCst.HasLimits ? (" range=\"" + f(explicitCst.LowerLimit) + " " + f(explicitCst.UpperLimit) + "\"") : "";
                    else
                        limAttr = " range=\"0 " + f(d.Kind == "rail" ? 0.08 : 0.06) + "\"";
                    sb.AppendLine(indent + "  <joint name=\"" + jointName + "\" type=\"slide\" axis=\"" + axStr + "\"" +
                        limAttr + " damping=\"" + f(damp) + "\"" + stiffAttr + flAttr + "/>");
                    if (d.Actuated)
                    {
                        plan.Actuators.Add(new CompiledActuatorSpec { Index = actuators.Count, DofIndex = dofIdx, BlockId = a.Id, ElectricalBlockId = a.Id, BlockType = a.Type, Name = name + "_motor", Kind = "linear", Side = side, MaxCtrl = 1.0, ChassisBodyName = parentBody });
                        actuators.Add("<motor name=\"" + name + "_motor\" joint=\"" + jointName + "\" gear=\"50\" ctrlrange=\"-1 1\"/>");
                    }
                }
                else if (d.Kind == "spring")
                {
                    jointName = name + "_spring";
                    var stiff = explicitCst != null && explicitCst.Stiffness > 0 ? explicitCst.Stiffness : MechanicalPhysicsCalculator.GetParam(a, "stiffness", 180.0);
                    var damp = explicitCst != null && explicitCst.Damping > 0 ? explicitCst.Damping : MechanicalPhysicsCalculator.GetParam(a, "damping", 2.5);
                    var lo = explicitCst != null && explicitCst.HasLimits ? explicitCst.LowerLimit : -0.02;
                    var hi = explicitCst != null && explicitCst.HasLimits ? explicitCst.UpperLimit : 0.02;
                    sb.AppendLine(indent + "  <joint name=\"" + jointName + "\" type=\"slide\" axis=\"" + axStr +
                        "\" range=\"" + f(lo) + " " + f(hi) + "\" stiffness=\"" + f(stiff) + "\" damping=\"" + f(damp) + "\"" + flAttr + "/>");
                }
                else if (d.Kind == "hinge")
                {
                    jointName = name + "_hinge";
                    var hasLim = explicitCst == null || explicitCst.HasLimits;
                    var lo = explicitCst != null && explicitCst.HasLimits ? explicitCst.LowerLimit : -1.5708;
                    var hi = explicitCst != null && explicitCst.HasLimits ? explicitCst.UpperLimit : 1.5708;
                    var dampAttr = explicitCst != null ? (" damping=\"" + f(Math.Max(0.0, explicitCst.Damping)) + "\"") : "";
                    var limAttr = hasLim ? (" range=\"" + f(lo) + " " + f(hi) + "\"") : "";
                    sb.AppendLine(indent + "  <joint name=\"" + jointName + "\" type=\"hinge\" axis=\"" + axStr + "\"" +
                        limAttr + dampAttr + stiffAttr + flAttr + "/>");
                    var maxCtrl = hasLim ? Math.Max(1e-3, Math.Max(Math.Abs(lo), Math.Abs(hi))) : 3.14159;
                    var ctrlLo = hasLim ? lo : -3.14159;
                    var ctrlHi = hasLim ? hi : 3.14159;
                    plan.Actuators.Add(new CompiledActuatorSpec { Index = actuators.Count, DofIndex = dofIdx, BlockId = a.Id, ElectricalBlockId = a.Id, BlockType = a.Type, Name = name + "_servo", Kind = "hinge", Side = side, MaxCtrl = maxCtrl, ChassisBodyName = parentBody });
                    actuators.Add("<position name=\"" + name + "_servo\" joint=\"" + jointName + "\" kp=\"12\" ctrlrange=\"" + f(ctrlLo) + " " + f(ctrlHi) + "\"/>");
                }
                else if (d.Kind == "stepper")
                {
                    jointName = name + "_stepper_joint";
                    var hasLim = explicitCst != null && explicitCst.HasLimits;
                    var lo = hasLim ? explicitCst.LowerLimit : -628.3185;
                    var hi = hasLim ? explicitCst.UpperLimit : 628.3185;
                    var damp = explicitCst != null ? Math.Max(0.0, explicitCst.Damping) : 0.04;
                    var kp = Math.Max(1.0, MechanicalPhysicsCalculator.GetParam(a, "kp", 18.0));
                    var limAttr = hasLim ? (" range=\"" + f(lo) + " " + f(hi) + "\"") : "";
                    sb.AppendLine(indent + "  <joint name=\"" + jointName + "\" type=\"hinge\" axis=\"" + axStr + "\"" +
                        limAttr + " damping=\"" + f(damp) + "\"" + stiffAttr + flAttr + "/>");
                    plan.Actuators.Add(new CompiledActuatorSpec { Index = actuators.Count, DofIndex = dofIdx, BlockId = a.Id, ElectricalBlockId = a.Id, BlockType = a.Type, Name = name + "_stepper", Kind = "stepper", Side = side, MaxCtrl = 628.3185, ChassisBodyName = parentBody });
                    actuators.Add("<position name=\"" + name + "_stepper\" joint=\"" + jointName + "\" kp=\"" + f(kp) + "\" ctrlrange=\"" + f(lo) + " " + f(hi) + "\"/>");
                }
                else if (d.Kind == "caster")
                {
                    jointName = name + "_ball";
                    sb.AppendLine(indent + "  <joint name=\"" + jointName + "\" type=\"ball\" damping=\"0.0002\" armature=\"0.0001\"/>");
                }
                else
                {
                    jointName = name + "_axle";
                    var damp = explicitCst != null ? Math.Max(0.0, explicitCst.Damping) : 0.015;
                    if (d.Kind == "rotor") damp = MechanicalPhysicsCalculator.GetParam(a, "damping", MotorModel.DefaultDamping);
                    var lim = explicitCst != null && explicitCst.HasLimits ? (" range=\"" + f(explicitCst.LowerLimit) + " " + f(explicitCst.UpperLimit) + "\"") : "";
                    sb.AppendLine(indent + "  <joint name=\"" + jointName + "\" type=\"hinge\" axis=\"" + axStr +
                        "\" damping=\"" + f(damp) + "\"" + (d.Kind == "rotor" ? " armature=\"0\"" : "") + stiffAttr + flAttr + lim + "/>");
                    var coupledMotor = !d.Actuated && d.Kind == "wheel" ? FindCoupledDriveMotor(a, cluster) : null;
                    if (d.Actuated || coupledMotor != null)
                    {
                        var elecId = coupledMotor != null ? coupledMotor.Id : a.Id;
                        var elecType = coupledMotor != null ? coupledMotor.Type : a.Type;
                        var maxNm = (elecType.Equals("wheel_90", StringComparison.OrdinalIgnoreCase) || elecType.Equals("dc_motor_775", StringComparison.OrdinalIgnoreCase)) ? 0.55 : 0.16;
                        plan.Actuators.Add(new CompiledActuatorSpec { Index = actuators.Count, DofIndex = dofIdx, BlockId = a.Id, ElectricalBlockId = elecId, BlockType = elecType, Name = name + "_motor", Kind = "wheel", Side = side, MaxCtrl = maxNm, ChassisBodyName = parentBody });
                        actuators.Add("<motor name=\"" + name + "_motor\" joint=\"" + jointName + "\" gear=\"1\" ctrlrange=\"" +
                            f(-maxNm) + " " + f(maxNm) + "\"/>");
                    }
                }
            }
            EmitArticulatedGeom(sb, name, a, d, g, f, indent + "  ");

            // Attach downstream structural payload/link clusters carried by hinge/stepper/linear/rail/spring blocks (e.g. multi-joint arm or lift stage)
            if (d.Kind == "hinge" || d.Kind == "stepper" || d.Kind == "linear" || d.Kind == "rail" || d.Kind == "spring")
            {
                for (var chIdx = 0; chIdx < clusters.Count; chIdx++)
                {
                    if (attachedClusters.Contains(chIdx)) continue;
                    var childCluster = clusters[chIdx];
                    var linkedExplicit = Constraints != null && Constraints.Any(c =>
                        c.Enabled && string.Equals(c.ParentBlockId, a.Id, StringComparison.OrdinalIgnoreCase) &&
                        childCluster.Any(s => string.Equals(s.Id, c.ChildBlockId, StringComparison.OrdinalIgnoreCase)));
                    if (!linkedExplicit && !childCluster.Any(s => Touches(s, a))) continue;
                    attachedClusters.Add(chIdx);
                    var subName = "sub_" + chIdx;
                    plan.Bodies.Add(new CompiledBodySpec
                    {
                        BodyName = subName,
                        IsCenteredLocal = false,
                        LocalOriginX = cx,
                        LocalOriginY = cy,
                        LocalOriginZ = cz,
                        Blocks = childCluster.ToList()
                    });
                    sb.AppendLine(indent + "  <body name=\"" + subName + "\" pos=\"0 0 0\">");
                    EmitStructuralClusterGeoms(sb, childCluster, cx, cy, cz, g, f, indent + "    ", ref geomIndex);
                    EmitClusterChildren(sb, subName, chIdx, childCluster, cx, cy, cz,
                        clusters, articulated, blockToCluster, attachedClusters, attachedArticulated, blockToJointName,
                        g, midY, f, indent + "    ", ref geomIndex, ref nextDof, actuators, excludes, plan);
                    sb.AppendLine(indent + "  </body>");
                    excludes.Add("<exclude name=\"ex_" + name + "_" + subName + "\" body1=\"" + name + "\" body2=\"" + subName + "\"/>");
                }
            }

            sb.AppendLine(indent + "</body>");
            excludes.Add("<exclude name=\"ex_" + parentBody + "_" + name + "\" body1=\"" + parentBody + "\" body2=\"" + name + "\"/>");
            return jointName;
        }

        private static void EmitArticulatedGeom(StringBuilder sb, string name, BlockInstance a, BlockDefinition d,
            double g, Func<double, string> f, string indent = "        ")
        {
            var props = MechanicalPhysicsCalculator.ComputeProperties(a, g);
            if (d.Kind == "caster")
            {
                var r = Math.Max(0.005, MechanicalPhysicsCalculator.GetParam(a, "radiusM", d.RadiusMeters));
                sb.AppendLine(indent + "<geom name=\"" + name + "_col\" type=\"sphere\" size=\"" +
                    f(r) + "\" mass=\"" + f(props.MassKg) + "\" condim=\"4\" friction=\"0.4 0.005 0.001\" rgba=\"" + d.Rgba + "\"/>");
            }
            else if (d.Kind == "wheel" || d.Kind == "gear" || d.Kind == "rotor")
            {
                // MuJoCo cylinder axis is local +Z; rotate local +Z to align with rotated wheel/gear axle (local +Y).
                var axis = BlockOrientation.RotateVector(a.Orient, d.AxisX, d.AxisY, d.AxisZ);
                var euler = CylinderEulerForAxis(axis);
                var r = Math.Max(0.005, MechanicalPhysicsCalculator.GetParam(a, "radiusM", d.RadiusMeters));
                var w = Math.Max(0.004, MechanicalPhysicsCalculator.GetParam(a, "widthM", d.WidthMeters));
                sb.AppendLine(indent + "<geom name=\"" + name + "_col\" type=\"cylinder\" size=\"" +
                    f(r) + " " + f(w * 0.5) + "\" euler=\"" + euler +
                    "\" mass=\"" + f(props.MassKg) + "\" condim=\"6\" friction=\"" + f(props.Friction) + " 0.02 0.002\" rgba=\"" + d.Rgba + "\"/>");
            }
            else
            {
                var sz = EffectiveSize(a);
                sb.AppendLine(indent + "<geom name=\"" + name + "_col\" type=\"box\" size=\"" +
                    f(sz[0] * 0.5 * g) + " " + f(sz[1] * 0.5 * g) + " " + f(sz[2] * 0.5 * g) +
                    "\" mass=\"" + f(props.MassKg) + "\" rgba=\"" + d.Rgba + "\"/>");
            }
        }

        private static string CylinderEulerForAxis(int[] axis)
        {
            if (Math.Abs(axis[0]) == 1) return "0 1.5708 0";
            if (Math.Abs(axis[1]) == 1) return "1.5708 0 0";
            return "0 0 0";
        }

        private static void EmitObstacleMjcf(StringBuilder sb, TerrainObstacle obs, int index, double mu, double slopeRad, Func<double, string> f)
        {
            var kind = (obs.Kind ?? "box").ToLowerInvariant();
            var rgba = string.IsNullOrWhiteSpace(obs.Rgba) ? "0.52 0.48 0.42 1" : obs.Rgba;
            var yawRad = obs.YawDegrees * Math.PI / 180.0;
            var hx = obs.LengthX * 0.5;
            var hy = obs.WidthY * 0.5;
            var hz = obs.HeightZ;
            var hasSlope = Math.Abs(slopeRad) > 1e-6;
            var slopeTan = hasSlope ? Math.Tan(slopeRad) : 0.0;
            var baseZ = hasSlope ? obs.X * slopeTan : 0.0;
            var sink = hasSlope ? Math.Abs(hx * slopeTan) + 0.005 : 0.0;
            var fric = "priority=\"1\" friction=\"" + f(mu) + " 0.02 0.002\"";

            if (kind == "ramp")
            {
                sb.AppendLine("    <geom name=\"obs_ramp_" + index + "\" type=\"mesh\" mesh=\"obs_ramp_mesh_" + index +
                    "\" pos=\"" + f(obs.X) + " " + f(obs.Y) + " " + f(baseZ) + "\" euler=\"0 0 " + f(yawRad) + "\" " + fric +
                    " rgba=\"" + rgba + "\"/>");
            }
            else if (kind == "step")
            {
                var lowH = hz * 0.5 + sink;
                sb.AppendLine("    <body name=\"obs_step_" + index + "\" pos=\"" + f(obs.X) + " " + f(obs.Y) +
                    " " + f(baseZ) + "\" euler=\"0 0 " + f(yawRad) + "\">");
                sb.AppendLine("      <geom name=\"obs_step_" + index + "_low\" type=\"box\" pos=\"0 0 " + f(hz * 0.25 - sink * 0.5) +
                    "\" size=\"" + f(hx) + " " + f(hy) + " " + f(lowH * 0.5) + "\" " + fric + " rgba=\"" + rgba + "\"/>");
                sb.AppendLine("      <geom name=\"obs_step_" + index + "_high\" type=\"box\" pos=\"" + f(hx * 0.5) + " 0 " + f(hz * 0.75) +
                    "\" size=\"" + f(hx * 0.5) + " " + f(hy) + " " + f(hz * 0.25) + "\" " + fric + " rgba=\"" + rgba + "\"/>");
                sb.AppendLine("    </body>");
            }
            else
            {
                var effH = hz + sink;
                sb.AppendLine("    <geom name=\"obs_box_" + index + "\" type=\"box\" pos=\"" +
                    f(obs.X) + " " + f(obs.Y) + " " + f(baseZ + hz * 0.5 - sink * 0.5) + "\" size=\"" +
                    f(hx) + " " + f(hy) + " " + f(effH * 0.5) + "\" euler=\"0 0 " + f(yawRad) + "\" " +
                    fric + " rgba=\"" + rgba + "\"/>");
            }
        }

        /// <summary>
        /// Hand-buildable reference: Y-symmetric 4-beam chassis, 3S battery, toggle switch,
        /// dual center 65mm TT-motor wheels, plus front and rear 40mm caster wheels preventing pitch/tip-over.
        /// </summary>
        /// <summary>
        /// Smartly wires power, switch, driver, MCU, sensors, and actuators in the current assembly
        /// without duplicating existing wires. Returns the number of newly added wires and a summary message.
        /// </summary>
        public int AutoWire(out string summary)
        {
            if (Instances == null || Instances.Count == 0)
            {
                summary = "当前没有积木，无法自动接线。";
                return 0;
            }
            if (Wires == null) Wires = new List<BlockWire>();
            if (Inputs == null) Inputs = new List<BlockInput>();

            var allBatteries = Instances.Where(b => b.Type == "battery_3s" || b.Type == "battery_2s" || b.Type == "bench_source").ToList();
            if (allBatteries.Count == 0)
            {
                summary = "未找到电池包（请先放置 3S 或 2S 电池包）。";
                return 0;
            }

            // Partition mechanically disconnected assemblies so independent machines with their own batteries
            // receive isolated circuit networks rather than being merged onto a single shared bus.
            var groups = GroupConnected(Instances, Constraints);
            var poweredGroups = groups.Where(grp => grp.Any(b => b.Type == "battery_3s" || b.Type == "battery_2s" || b.Type == "bench_source")).ToList();
            if (poweredGroups.Count <= 1)
                poweredGroups = new List<List<BlockInstance>> { Instances.ToList() };

            var added = 0;
            Action<string, string, string, string> tryWire = delegate(string fId, string fTerm, string tId, string tTerm)
            {
                if (string.IsNullOrEmpty(fId) || string.IsNullOrEmpty(tId) || fId == tId) return;
                var exists = Wires.Any(w =>
                    (w.FromBlockId == fId && string.Equals(w.FromTerminal, fTerm, StringComparison.OrdinalIgnoreCase) &&
                     w.ToBlockId == tId && string.Equals(w.ToTerminal, tTerm, StringComparison.OrdinalIgnoreCase)) ||
                    (w.FromBlockId == tId && string.Equals(w.FromTerminal, tTerm, StringComparison.OrdinalIgnoreCase) &&
                     w.ToBlockId == fId && string.Equals(w.ToTerminal, fTerm, StringComparison.OrdinalIgnoreCase)));
                if (exists) return;
                Wire(fId, fTerm, tId, tTerm);
                added++;
            };

            foreach (var grp in poweredGroups)
            {
                var bat = grp.FirstOrDefault(b => b.Type == "battery_3s" || b.Type == "battery_2s")
                    ?? grp.FirstOrDefault(b => b.Type == "bench_source");
                if (bat == null) continue;
                var sw = grp.FirstOrDefault(b => b.Type == "switch_toggle");
                var fuse = grp.FirstOrDefault(b => b.Type == "fuse_breaker");
                var driver = grp.FirstOrDefault(b => b.Type == "driver_tb6612");
                var hbridge = grp.FirstOrDefault(b => b.Type == "driver_hbridge");
                var mcu = grp.FirstOrDefault(b => b.Type == "mcu_board");
                var wheels = grp.Where(b => b.Type == "wheel_65" || b.Type == "wheel_90" || b.Type == "dc_motor_tt").OrderBy(b => b.Y).ToList();
                var linears = grp.Where(b => b.Type == "linear_actuator").ToList();
                var servos = grp.Where(b => b.Type == "hinge_servo").ToList();
                var steppers = grp.Where(b => b.Type == "stepper_motor").ToList();
                var pwms = grp.Where(b => b.Type == "ctrl_pwm").ToList();
                var poweredSensors = grp.Where(b => b.Type == "sensor_imu" || b.Type == "sensor_distance" || b.Type == "sensor_photo").ToList();

                // Positive rail: Battery[+] -> (optional Switch[IN->OUT]) -> (optional Fuse[IN->OUT])
                var posBlockId = bat.Id;
                var posTerm = "+";
                if (sw != null)
                {
                    tryWire(posBlockId, posTerm, sw.Id, "IN");
                    posBlockId = sw.Id;
                    posTerm = "OUT";
                    if (!Inputs.Any(i => i.BlockId == sw.Id))
                        Inputs.Add(new BlockInput { BlockId = sw.Id, Source = "key:Space", Action = "toggle" });
                }
                if (fuse != null)
                {
                    tryWire(posBlockId, posTerm, fuse.Id, "IN");
                    posBlockId = fuse.Id;
                    posTerm = "OUT";
                }

                // Motor driver & wheels
                if (driver != null && wheels.Count > 0)
                {
                    tryWire(posBlockId, posTerm, driver.Id, "VM");
                    tryWire(driver.Id, "GND", bat.Id, "-");
                    for (var i = 0; i < wheels.Count; i++)
                    {
                        var rightSide = i >= (wheels.Count + 1) / 2;
                        tryWire(driver.Id, rightSide ? "B1" : "A1", wheels[i].Id, "M+");
                        tryWire(driver.Id, rightSide ? "B2" : "A2", wheels[i].Id, "M-");
                    }
                }
                else if (hbridge != null && wheels.Count > 0)
                {
                    tryWire(posBlockId, posTerm, hbridge.Id, "VM");
                    tryWire(hbridge.Id, "GND", bat.Id, "-");
                    foreach (var w in wheels)
                    {
                        tryWire(hbridge.Id, "OUT1", w.Id, "M+");
                        tryWire(hbridge.Id, "OUT2", w.Id, "M-");
                    }
                }
                else
                {
                    foreach (var w in wheels)
                    {
                        tryWire(posBlockId, posTerm, w.Id, "M+");
                        tryWire(w.Id, "M-", bat.Id, "-");
                    }
                }

                // Linear actuators
                foreach (var lin in linears)
                {
                    tryWire(posBlockId, posTerm, lin.Id, "M+");
                    tryWire(lin.Id, "M-", bat.Id, "-");
                }

                // MCU & Servos & Powered Sensors
                if (mcu != null)
                {
                    tryWire(posBlockId, posTerm, mcu.Id, "5V");
                    tryWire(mcu.Id, "GND", bat.Id, "-");
                }
                for (var i = 0; i < servos.Count; i++)
                {
                    tryWire(posBlockId, posTerm, servos[i].Id, "VCC");
                    tryWire(servos[i].Id, "GND", bat.Id, "-");
                    if (mcu != null)
                        tryWire(mcu.Id, i % 2 == 0 ? "PWM1" : "PWM2", servos[i].Id, "SIG");
                }
                for (var i = 0; i < steppers.Count; i++)
                {
                    tryWire(posBlockId, posTerm, steppers[i].Id, "VCC");
                    tryWire(steppers[i].Id, "GND", bat.Id, "-");
                    if (pwms.Count > 0)
                        tryWire(pwms[i % pwms.Count].Id, "OUT", steppers[i].Id, "STEP");
                }
                foreach (var s in poweredSensors)
                {
                    tryWire(posBlockId, posTerm, s.Id, "VCC");
                    tryWire(s.Id, "GND", bat.Id, "-");
                }
            }

            summary = added > 0
                ? "智能接线完成：新增 " + added + " 根导线（共 " + Wires.Count + " 根，独立电路域 " + poweredGroups.Count + " 组），已连接供电与执行器回路。"
                : "当前供电与执行器回路已连接完整（共 " + Wires.Count + " 根导线，无需重复添加）。";
            return added;
        }

        /// <summary>4WD off-road rover with four 90mm high-torque wheels, TB6612 driver, IMU, and 3S battery.</summary>
        public static BlockAssembly Demo4wdOffroad()
        {
            var a = Create();
            a.Place("plate_100", 0, 0, 1);
            a.Place("plate_100", 5, 0, 1);
            a.Place("battery_3s", 3, 1, 2);
            a.Place("switch_toggle", 1, 2, 2);
            a.Place("driver_tb6612", 6, 1, 2);
            a.Place("sensor_imu", 8, 2, 2);
            a.Place("wheel_90", 0, -2, -1);
            a.Place("wheel_90", 6, -2, -1);
            a.Place("wheel_90", 0, 5, -1);
            a.Place("wheel_90", 6, 5, -1);
            string _;
            a.AutoWire(out _);
            return a;
        }

        /// <summary>Motorized scissor/linear lift platform with 60mm linear actuator, 3S battery, and toggle switch.</summary>
        public static BlockAssembly DemoLiftPlatform()
        {
            var a = Create();
            a.Place("plate_100", 0, 0, 0);
            a.Place("battery_3s", 1, 0, 1);
            a.Place("switch_toggle", 0, 2, 1);
            // Vertical linear actuator (pitch rotated so stroke extends along +Z)
            var pitchUp = BlockOrientation.RotatePitch(0);
            a.Place("linear_actuator", 2, 2, 1, pitchUp);
            a.Place("plate_100", 0, 0, 5);
            string _;
            a.AutoWire(out _);
            return a;
        }

        /// <summary>Desktop 2-DOF servo robotic arm with MCU board, 3S battery, and toggle switch.</summary>
        public static BlockAssembly DemoServoArm()
        {
            var a = Create();
            a.Place("plate_100", 0, 0, 0);
            a.Place("battery_3s", 0, 0, 1);
            a.Place("mcu_board", 0, 3, 1);
            a.Place("switch_toggle", 3, 0, 1);
            a.Place("hinge_servo", 2, 2, 1);
            a.Place("beam_2020_short", 2, 2, 3);
            a.Place("hinge_servo", 4, 2, 4);
            a.Place("beam_2020_short", 4, 2, 6);
            string _;
            a.AutoWire(out _);
            return a;
        }

        public static BlockAssembly DemoCar()
        {
            var a = Create();
            a.Place("beam_2020", 0, 0, 1);
            a.Place("beam_2020", 0, 1, 1);
            a.Place("beam_2020", 0, 2, 1);
            a.Place("beam_2020", 0, 3, 1);
            var bat = a.Place("battery_3s", 1, 1, 2);
            var sw = a.Place("switch_toggle", 0, 1, 2);
            var wL = a.Place("wheel_65", 1, -1, -1);
            var wR = a.Place("wheel_65", 1, 4, -1);
            a.Place("caster_wheel", 3, 1, -1);
            a.Place("caster_wheel", 0, 1, -1);
            a.Wire(bat.Id, "+", sw.Id, "IN");
            a.Wire(sw.Id, "OUT", wL.Id, "M+");
            a.Wire(sw.Id, "OUT", wR.Id, "M+");
            a.Wire(wL.Id, "M-", bat.Id, "-");
            a.Wire(wR.Id, "M-", bat.Id, "-");
            a.Inputs.Add(new BlockInput { BlockId = sw.Id, Source = "key:Space", Action = "toggle" });
            a.AutoGenerateConstraints();
            return a;
        }

        /// <summary>Closed-loop PID distance-keeping rover: 3D distance sensor -> PID controller -> H-bridge -> dual wheels facing wall obstacle.</summary>
        public static BlockAssembly DemoPidClosedLoopCar()
        {
            var a = DemoCar();
            a.Wires.Clear();
            var bat = a.Instances.First(b => b.Type == "battery_3s");
            var sw = a.Instances.First(b => b.Type == "switch_toggle");
            var wheels = a.Instances.Where(b => b.Type == "wheel_65").ToList();
            var hb = a.Place("driver_hbridge", 1, 1, 3);
            hb.Label = "H 桥驱动器";
            var dist = a.Place("sensor_distance", 5, 1, 1);
            dist.Label = "前向测距传感器";
            dist.Params = new Dictionary<string, double> { { "rangeMeters", 0.60 }, { "triggerDistanceM", 0.14 } };
            var pid = a.Place("ctrl_pid", 3, 3, 2);
            pid.Label = "PID 定距控制器";
            pid.Params = new Dictionary<string, double>
            {
                { "kp", 3.0 }, { "ki", 0.25 }, { "kd", 0.06 },
                { "setpoint", 1.0 }, { "outMin", -5.0 }, { "outMax", 5.0 }
            };
            a.Wire(bat.Id, "+", sw.Id, "IN");
            a.Wire(sw.Id, "OUT", hb.Id, "VM");
            a.Wire(hb.Id, "GND", bat.Id, "-");
            a.Wire(sw.Id, "OUT", dist.Id, "VCC");
            a.Wire(dist.Id, "GND", bat.Id, "-");
            a.Wire(dist.Id, "OUT", pid.Id, "PV");
            a.Wire(pid.Id, "OUT", hb.Id, "IN1");
            foreach (var w in wheels) { a.Wire(hb.Id, "OUT1", w.Id, "M+"); a.Wire(hb.Id, "OUT2", w.Id, "M-"); }
            a.Environment = BlockEnvironment.Default();
            a.Environment.Obstacles.Add(new TerrainObstacle
            {
                Id = "pid_target_wall", Kind = "box", X = 0.45, Y = 0.04, LengthX = 0.04, WidthY = 0.60, HeightZ = 0.22,
                Rgba = "0.86 0.34 0.22 1"
            });
            return a;
        }

        /// <summary>
        /// Phase 1 Engineering Acceptance Car: assembled from separate chassis beams, battery, toggle switch,
        /// independent DC motors, steel axles, 608 ball bearings, independent 65mm wheels, and anti-tip casters,
        /// with explicit revolute constraints and real electrical-mechanical coupling.
        /// </summary>
        public static BlockAssembly DemoModularCar()
        {
            var a = Create();
            // 1. Aluminum chassis frame
            a.Place("beam_2020", 0, 0, 1);
            a.Place("beam_2020", 0, 1, 1);
            a.Place("beam_2020", 0, 2, 1);
            a.Place("beam_2020", 0, 3, 1);
            // 2. Power pack & switch
            var bat = a.Place("battery_3s", 1, 1, 2);
            bat.Label = "主动力电池 3S";
            var sw = a.Place("switch_toggle", 0, 1, 2);
            sw.Label = "主电源开关";
            // 3. Left drivetrain: independent DC motor -> steel shaft -> 608 bearing -> 65mm independent wheel
            var mL = a.Place("dc_motor_tt", 2, 0, 0); mL.Label = "左驱动电机";
            var shL = a.Place("shaft_steel", 2, -1, 0); shL.Label = "左传动轴";
            var brL = a.Place("bearing_608", 2, -2, 0); brL.Label = "左608轴承";
            var wL = a.Place("wheel_hub_65", 1, -3, -1); wL.Label = "左驱动轮";
            // 4. Right drivetrain: independent DC motor -> steel shaft -> 608 bearing -> 65mm independent wheel
            var mR = a.Place("dc_motor_tt", 2, 3, 0); mR.Label = "右驱动电机";
            var shR = a.Place("shaft_steel", 2, 4, 0); shR.Label = "右传动轴";
            var brR = a.Place("bearing_608", 2, 5, 0); brR.Label = "右608轴承";
            var wR = a.Place("wheel_hub_65", 1, 6, -1); wR.Label = "右驱动轮";
            // 5. Front & rear support casters
            a.Place("caster_wheel", 3, 1, -1);
            a.Place("caster_wheel", 0, 1, -1);
            // 6. Electrical wiring: Battery -> Switch -> Independent DC Motors -> Battery(-)
            a.Wire(bat.Id, "+", sw.Id, "IN");
            a.Wire(sw.Id, "OUT", mL.Id, "M+");
            a.Wire(sw.Id, "OUT", mR.Id, "M+");
            a.Wire(mL.Id, "M-", bat.Id, "-");
            a.Wire(mR.Id, "M-", bat.Id, "-");
            a.Inputs.Add(new BlockInput { BlockId = sw.Id, Source = "key:Space", Action = "toggle" });
            // 7. Explicit revolute constraints linking bearings to independent wheels + auto-detected mates
            a.AddConstraint(BlockConstraint.Revolute, brL.Id, wL.Id, 0, 1, 0, "左轮旋转副", damping: 0.012, parentPort: "bore_center", childPort: "bore_center");
            a.AddConstraint(BlockConstraint.Revolute, brR.Id, wR.Id, 0, 1, 0, "右轮旋转副", damping: 0.012, parentPort: "bore_center", childPort: "bore_center");
            a.AutoGenerateConstraints();
            return a;
        }

        /// <summary>
        /// Computes the world-space highlight quad (4 ordered corners in SI meters, slightly offset along outward normal)
        /// for the block face closest to a 3D ray hit point, decoupling snap-face rendering from WPF/Helix.
        /// </summary>
        public SnapFaceHighlight DescribeSnapFace(BlockInstance hitBlock, double hitX, double hitY, double hitZ)
        {
            if (hitBlock == null) throw new ArgumentNullException("hitBlock");
            var g = GridMeters > 0 ? GridMeters : DefaultGrid;
            var sz = EffectiveSize(hitBlock);
            var minX = hitBlock.X * g; var maxX = (hitBlock.X + sz[0]) * g;
            var minY = hitBlock.Y * g; var maxY = (hitBlock.Y + sz[1]) * g;
            var minZ = hitBlock.Z * g; var maxZ = (hitBlock.Z + sz[2]) * g;

            var dists = new[]
            {
                Math.Abs(hitX - maxX), Math.Abs(hitX - minX),
                Math.Abs(hitY - maxY), Math.Abs(hitY - minY),
                Math.Abs(hitZ - maxZ), Math.Abs(hitZ - minZ)
            };
            var face = 0;
            for (var i = 1; i < 6; i++) if (dists[i] < dists[face]) face = i;

            const double eps = 0.0004;
            int[] normal;
            double[][] corners;
            switch (face)
            {
                case 0: // +X
                    normal = new[] { 1, 0, 0 };
                    corners = new[] {
                        new[] { maxX + eps, minY, minZ }, new[] { maxX + eps, maxY, minZ },
                        new[] { maxX + eps, maxY, maxZ }, new[] { maxX + eps, minY, maxZ }
                    };
                    break;
                case 1: // -X
                    normal = new[] { -1, 0, 0 };
                    corners = new[] {
                        new[] { minX - eps, maxY, minZ }, new[] { minX - eps, minY, minZ },
                        new[] { minX - eps, minY, maxZ }, new[] { minX - eps, maxY, maxZ }
                    };
                    break;
                case 2: // +Y
                    normal = new[] { 0, 1, 0 };
                    corners = new[] {
                        new[] { maxX, maxY + eps, minZ }, new[] { minX, maxY + eps, minZ },
                        new[] { minX, maxY + eps, maxZ }, new[] { maxX, maxY + eps, maxZ }
                    };
                    break;
                case 3: // -Y
                    normal = new[] { 0, -1, 0 };
                    corners = new[] {
                        new[] { minX, minY - eps, minZ }, new[] { maxX, minY - eps, minZ },
                        new[] { maxX, minY - eps, maxZ }, new[] { minX, minY - eps, maxZ }
                    };
                    break;
                case 4: // +Z
                    normal = new[] { 0, 0, 1 };
                    corners = new[] {
                        new[] { minX, minY, maxZ + eps }, new[] { maxX, minY, maxZ + eps },
                        new[] { maxX, maxY, maxZ + eps }, new[] { minX, maxY, maxZ + eps }
                    };
                    break;
                default: // -Z
                    normal = new[] { 0, 0, -1 };
                    corners = new[] {
                        new[] { minX, maxY, minZ - eps }, new[] { maxX, maxY, minZ - eps },
                        new[] { maxX, minY, minZ - eps }, new[] { minX, minY, minZ - eps }
                    };
                    break;
            }
            return new SnapFaceHighlight
            {
                BlockId = hitBlock.Id,
                FaceIndex = face,
                Normal = normal,
                CenterMeters = new[]
                {
                    0.25 * (corners[0][0] + corners[1][0] + corners[2][0] + corners[3][0]),
                    0.25 * (corners[0][1] + corners[1][1] + corners[2][1] + corners[3][1]),
                    0.25 * (corners[0][2] + corners[1][2] + corners[2][2] + corners[3][2])
                },
                CornersMeters = corners
            };
        }

        /// <summary>
        /// Computes whole-machine Center of Mass (CoM), ground-contact 2D convex support polygon,
        /// signed stability margin (m), and tip-over diagnostics.
        /// </summary>
        public StabilitySummary ComputeStability()
        {
            Validate();
            var result = new StabilitySummary
            {
                SupportPolygonXY = new List<double[]>(),
                TipOverRiskWarning = ""
            };
            if (Instances == null || Instances.Count == 0) return result;

            var g = GridMeters > 0 ? GridMeters : DefaultGrid;
            var s = Summarize();
            result.ComX = s.ComX;
            result.ComY = s.ComY;
            result.ComZ = s.ComZ;

            // Identify lowest ground-plane Z across all parts
            double minBottomZ = double.MaxValue;
            foreach (var b in Instances)
            {
                var d = BlockCatalog.Get(b.Type);
                var sz = EffectiveSize(b);
                var cz = (b.Z + sz[2] * 0.5) * g;
                var halfH = (d.Kind == "wheel" || d.Kind == "caster") ? d.RadiusMeters : sz[2] * 0.5 * g;
                if (cz - halfH < minBottomZ) minBottomZ = cz - halfH;
            }

            // Collect ground-contact patch points within 6mm of lowest contact plane (includes slightly raised anti-tip casters)
            const double contactBandMeters = 0.006;
            var pts = new List<double[]>();
            foreach (var b in Instances)
            {
                var d = BlockCatalog.Get(b.Type);
                var sz = EffectiveSize(b);
                var cx = (b.X + sz[0] * 0.5) * g;
                var cy = (b.Y + sz[1] * 0.5) * g;
                var cz = (b.Z + sz[2] * 0.5) * g;
                var halfH = (d.Kind == "wheel" || d.Kind == "caster") ? d.RadiusMeters : sz[2] * 0.5 * g;
                if ((cz - halfH) > minBottomZ + contactBandMeters) continue;

                if (d.Kind == "wheel" || d.Kind == "caster")
                {
                    var axis = BlockOrientation.RotateVector(b.Orient, d.AxisX, d.AxisY, d.AxisZ);
                    var hw = d.WidthMeters * 0.5;
                    pts.Add(new[] { cx - Math.Abs(axis[0]) * hw, cy - Math.Abs(axis[1]) * hw });
                    pts.Add(new[] { cx + Math.Abs(axis[0]) * hw, cy + Math.Abs(axis[1]) * hw });
                }
                else
                {
                    var hx = sz[0] * 0.5 * g;
                    var hy = sz[1] * 0.5 * g;
                    pts.Add(new[] { cx - hx, cy - hy });
                    pts.Add(new[] { cx + hx, cy - hy });
                    pts.Add(new[] { cx + hx, cy + hy });
                    pts.Add(new[] { cx - hx, cy + hy });
                }
            }

            var hull = ConvexHull2D(pts);
            result.SupportPolygonXY = hull;

            if (hull.Count < 3)
            {
                result.IsComInsideSupport = false;
                result.StabilityMarginMeters = hull.Count == 2
                    ? -DistancePointToSegment(result.ComX, result.ComY, hull[0][0], hull[0][1], hull[1][0], hull[1][1])
                    : (hull.Count == 1 ? -Math.Sqrt(Math.Pow(result.ComX - hull[0][0], 2) + Math.Pow(result.ComY - hull[0][1], 2)) : 0.0);
                result.TipOverRiskWarning = "接地支撑呈共线/单点（仅两轮无万向轮），起步或爬坡极易前后仰翻。";
                return result;
            }

            double minSignedDist = double.MaxValue;
            for (var i = 0; i < hull.Count; i++)
            {
                var a = hull[i];
                var b = hull[(i + 1) % hull.Count];
                var ex = b[0] - a[0];
                var ey = b[1] - a[1];
                var len = Math.Sqrt(ex * ex + ey * ey);
                if (len < 1e-9) continue;
                var cross = ex * (result.ComY - a[1]) - ey * (result.ComX - a[0]);
                var signedDist = cross / len;
                if (signedDist < minSignedDist) minSignedDist = signedDist;
            }
            if (minSignedDist == double.MaxValue) minSignedDist = 0;

            result.StabilityMarginMeters = minSignedDist;
            result.IsComInsideSupport = minSignedDist >= -1e-6;
            if (!result.IsComInsideSupport)
                result.TipOverRiskWarning = "整机质心投影超出接地支撑多边形，静止或轻载即有倾覆风险。";
            else if (minSignedDist < 0.008)
                result.TipOverRiskWarning = "质心距支撑边界仅 " + (minSignedDist * 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " mm，急加速或爬坡易抬头/侧倾。";

            return result;
        }

        private static List<double[]> ConvexHull2D(List<double[]> points)
        {
            if (points == null || points.Count == 0) return new List<double[]>();
            var sorted = points
                .OrderBy(p => p[0])
                .ThenBy(p => p[1])
                .ToList();
            var unique = new List<double[]>();
            foreach (var p in sorted)
            {
                if (unique.Count == 0 ||
                    Math.Abs(p[0] - unique[unique.Count - 1][0]) > 1e-6 ||
                    Math.Abs(p[1] - unique[unique.Count - 1][1]) > 1e-6)
                    unique.Add(p);
            }
            if (unique.Count <= 2) return unique;

            var lower = new List<double[]>();
            foreach (var p in unique)
            {
                while (lower.Count >= 2 && Cross2D(lower[lower.Count - 2], lower[lower.Count - 1], p) <= 1e-12)
                    lower.RemoveAt(lower.Count - 1);
                lower.Add(p);
            }
            var upper = new List<double[]>();
            for (var i = unique.Count - 1; i >= 0; i--)
            {
                var p = unique[i];
                while (upper.Count >= 2 && Cross2D(upper[upper.Count - 2], upper[upper.Count - 1], p) <= 1e-12)
                    upper.RemoveAt(upper.Count - 1);
                upper.Add(p);
            }
            lower.RemoveAt(lower.Count - 1);
            upper.RemoveAt(upper.Count - 1);
            lower.AddRange(upper);
            return lower;
        }

        private static double Cross2D(double[] o, double[] a, double[] b)
        {
            return (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);
        }

        private static double DistancePointToSegment(double px, double py, double ax, double ay, double bx, double by)
        {
            var dx = bx - ax; var dy = by - ay;
            var l2 = dx * dx + dy * dy;
            if (l2 < 1e-12) return Math.Sqrt((px - ax) * (px - ax) + (py - ay) * (py - ay));
            var t = Math.Max(0.0, Math.Min(1.0, ((px - ax) * dx + (py - ay) * dy) / l2));
            var qx = ax + t * dx; var qy = ay + t * dy;
            return Math.Sqrt((px - qx) * (px - qx) + (py - qy) * (py - qy));
        }
    }

    [DataContract]
    public sealed class BlockInstance
    {
        [DataMember(Name = "visualMesh", EmitDefaultValue = false, Order = 11)] public BlenderMesh VisualMesh { get; set; }
        [DataMember(Name = "id", Order = 1)] public string Id { get; set; }
        [DataMember(Name = "type", Order = 2)] public string Type { get; set; }
        [DataMember(Name = "x", Order = 3)] public int X { get; set; }
        [DataMember(Name = "y", Order = 4)] public int Y { get; set; }
        [DataMember(Name = "z", Order = 5)] public int Z { get; set; }
        [DataMember(Name = "orient", EmitDefaultValue = false, Order = 6)] public int Orient { get; set; }
        [DataMember(Name = "label", EmitDefaultValue = false, Order = 7)] public string Label { get; set; }
        [DataMember(Name = "materialId", EmitDefaultValue = false, Order = 8)] public string MaterialId { get; set; }
        [DataMember(Name = "params", EmitDefaultValue = false, Order = 9)] public Dictionary<string, double> Params { get; set; }
        [DataMember(Name = "designator", EmitDefaultValue = false, Order = 10)] public string Designator { get; set; }
        [DataMember(Name = "script", EmitDefaultValue = false, Order = 12)] public string Script { get; set; }
    }

    [DataContract]
    public sealed class BlockWire
    {
        [DataMember(Name = "id", Order = 1)] public string Id { get; set; }
        [DataMember(Name = "fromBlockId", Order = 2)] public string FromBlockId { get; set; }
        [DataMember(Name = "fromTerminal", Order = 3)] public string FromTerminal { get; set; }
        [DataMember(Name = "toBlockId", Order = 4)] public string ToBlockId { get; set; }
        [DataMember(Name = "toTerminal", Order = 5)] public string ToTerminal { get; set; }
    }

    [DataContract]
    public sealed class BlockInput
    {
        [DataMember(Name = "blockId", Order = 1)] public string BlockId { get; set; }
        [DataMember(Name = "source", Order = 2)] public string Source { get; set; }
        [DataMember(Name = "action", Order = 3)] public string Action { get; set; }
    }

    [DataContract]
    public sealed class BlockCompileSummary
    {
        [DataMember(Name = "blockCount")] public int BlockCount { get; set; }
        [DataMember(Name = "rigidBodyCount")] public int RigidBodyCount { get; set; }
        [DataMember(Name = "jointCount")] public int JointCount { get; set; }
        [DataMember(Name = "actuatorCount")] public int ActuatorCount { get; set; }
        [DataMember(Name = "poweredActuatorCount", EmitDefaultValue = false)] public int PoweredActuatorCount { get; set; }
        [DataMember(Name = "wireCount")] public int WireCount { get; set; }
        [DataMember(Name = "totalMassKg")] public double TotalMassKg { get; set; }
        [DataMember(Name = "comX")] public double ComX { get; set; }
        [DataMember(Name = "comY")] public double ComY { get; set; }
        [DataMember(Name = "comZ")] public double ComZ { get; set; }
        [DataMember(Name = "warnings")] public List<string> Warnings { get; set; }
        [DataMember(Name = "powerDomains", EmitDefaultValue = false)] public List<PowerDomainInfo> PowerDomains { get; set; }
        [DataMember(Name = "powerBranches", EmitDefaultValue = false)] public List<MotorBranchTopology> PowerBranches { get; set; }
        [DataMember(Name = "powerIssues", EmitDefaultValue = false)] public List<PowerTopologyIssue> PowerIssues { get; set; }
    }

    [DataContract]
    public sealed class SnapFaceHighlight
    {
        [DataMember(Name = "blockId", Order = 1)] public string BlockId { get; set; }
        [DataMember(Name = "faceIndex", Order = 2)] public int FaceIndex { get; set; }
        [DataMember(Name = "normal", Order = 3)] public int[] Normal { get; set; }
        [DataMember(Name = "centerMeters", Order = 4)] public double[] CenterMeters { get; set; }
        [DataMember(Name = "cornersMeters", Order = 5)] public double[][] CornersMeters { get; set; }
    }

    [DataContract]
    public sealed class StabilitySummary
    {
        [DataMember(Name = "comX", Order = 1)] public double ComX { get; set; }
        [DataMember(Name = "comY", Order = 2)] public double ComY { get; set; }
        [DataMember(Name = "comZ", Order = 3)] public double ComZ { get; set; }
        [DataMember(Name = "supportPolygonXY", Order = 4)] public List<double[]> SupportPolygonXY { get; set; }
        [DataMember(Name = "isComInsideSupport", Order = 5)] public bool IsComInsideSupport { get; set; }
        [DataMember(Name = "stabilityMarginMeters", Order = 6)] public double StabilityMarginMeters { get; set; }
        [DataMember(Name = "tipOverRiskWarning", Order = 7)] public string TipOverRiskWarning { get; set; }

        public static string FormatMarginMm(double marginMeters, bool includePositiveSign = false)
        {
            return FormatMillimeters(marginMeters * 1000.0, includePositiveSign);
        }

        public static string FormatMillimeters(double marginMm, bool includePositiveSign = false)
        {
            if (double.IsNaN(marginMm) || double.IsInfinity(marginMm)) return "—";
            var rounded = Math.Round(marginMm, 1, MidpointRounding.AwayFromZero);
            if (rounded == 0.0) rounded = 0.0;
            var format = includePositiveSign ? "+0.0;-0.0;0.0" : "0.0";
            return rounded.ToString(format, CultureInfo.InvariantCulture) + " mm";
        }
    }

    /// <summary>The 24 proper cube rotations (det = +1) for discrete grid block orientation.</summary>
    public static class BlockOrientation
    {
        private static readonly int[,,] Matrices = BuildMatrices();

        private static int[,,] BuildMatrices()
        {
            var axes = new[]
            {
                new[] { 1, 0, 0 }, new[] { -1, 0, 0 },
                new[] { 0, 1, 0 }, new[] { 0, -1, 0 },
                new[] { 0, 0, 1 }, new[] { 0, 0, -1 }
            };
            var list = new List<int[,]>();
            // Put identity first (index 0)
            list.Add(new[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } });
            foreach (var x in axes)
            {
                foreach (var y in axes)
                {
                    if (x[0] * y[0] + x[1] * y[1] + x[2] * y[2] != 0) continue;
                    var z = new[]
                    {
                        x[1] * y[2] - x[2] * y[1],
                        x[2] * y[0] - x[0] * y[2],
                        x[0] * y[1] - x[1] * y[0]
                    };
                    var m = new[,]
                    {
                        { x[0], y[0], z[0] },
                        { x[1], y[1], z[1] },
                        { x[2], y[2], z[2] }
                    };
                    if (m[0, 0] == 1 && m[1, 1] == 1 && m[2, 2] == 1) continue;
                    list.Add(m);
                }
            }
            var result = new int[24, 3, 3];
            for (var i = 0; i < 24; i++)
                for (var r = 0; r < 3; r++)
                    for (var c = 0; c < 3; c++)
                        result[i, r, c] = list[i][r, c];
            return result;
        }

        public static int[] RotateVector(int orient, int vx, int vy, int vz)
        {
            var o = ((orient % 24) + 24) % 24;
            return new[]
            {
                Matrices[o, 0, 0] * vx + Matrices[o, 0, 1] * vy + Matrices[o, 0, 2] * vz,
                Matrices[o, 1, 0] * vx + Matrices[o, 1, 1] * vy + Matrices[o, 1, 2] * vz,
                Matrices[o, 2, 0] * vx + Matrices[o, 2, 1] * vy + Matrices[o, 2, 2] * vz
            };
        }

        public static int[] RotatedSize(int orient, int sx, int sy, int sz)
        {
            var ex = RotateVector(orient, sx, 0, 0);
            var ey = RotateVector(orient, 0, sy, 0);
            var ez = RotateVector(orient, 0, 0, sz);
            return new[]
            {
                Math.Abs(ex[0]) + Math.Abs(ey[0]) + Math.Abs(ez[0]),
                Math.Abs(ex[1]) + Math.Abs(ey[1]) + Math.Abs(ez[1]),
                Math.Abs(ex[2]) + Math.Abs(ey[2]) + Math.Abs(ez[2])
            };
        }

        /// <summary>Compose a world-axis 90-degree rotation on the left of the current orientation.</summary>
        public static int RotateYaw(int orient)
        {
            // +90 deg around world +Z: (x, y, z) -> (-y, x, z)
            return Compose(new[,] { { 0, -1, 0 }, { 1, 0, 0 }, { 0, 0, 1 } }, orient);
        }

        public static int RotatePitch(int orient)
        {
            // +90 deg around world +Y: (x, y, z) -> (z, y, -x)
            return Compose(new[,] { { 0, 0, 1 }, { 0, 1, 0 }, { -1, 0, 0 } }, orient);
        }

        private static int Compose(int[,] left, int orient)
        {
            var o = ((orient % 24) + 24) % 24;
            var prod = new int[3, 3];
            for (var r = 0; r < 3; r++)
                for (var c = 0; c < 3; c++)
                    prod[r, c] = left[r, 0] * Matrices[o, 0, c] + left[r, 1] * Matrices[o, 1, c] + left[r, 2] * Matrices[o, 2, c];
            for (var i = 0; i < 24; i++)
            {
                var match = true;
                for (var r = 0; r < 3 && match; r++)
                    for (var c = 0; c < 3 && match; c++)
                        if (Matrices[i, r, c] != prod[r, c]) match = false;
                if (match) return i;
            }
            return 0;
        }
    }

    [DataContract]
    public sealed class TerrainObstacle
    {
        [DataMember(Name = "id", EmitDefaultValue = false, Order = 1)] public string Id { get; set; }
        [DataMember(Name = "kind", Order = 2)] public string Kind { get; set; }
        [DataMember(Name = "x", Order = 3)] public double X { get; set; }
        [DataMember(Name = "y", Order = 4)] public double Y { get; set; }
        [DataMember(Name = "lengthX", Order = 5)] public double LengthX { get; set; }
        [DataMember(Name = "widthY", Order = 6)] public double WidthY { get; set; }
        [DataMember(Name = "heightZ", Order = 7)] public double HeightZ { get; set; }
        [DataMember(Name = "yawDegrees", EmitDefaultValue = false, Order = 8)] public double YawDegrees { get; set; }
        [DataMember(Name = "rgba", EmitDefaultValue = false, Order = 9)] public string Rgba { get; set; }

        public void Validate()
        {
            if (string.IsNullOrWhiteSpace(Kind))
                throw new InvalidDataException("地形障碍物缺少类型（支持 box、ramp、step）。");
            var k = Kind.ToLowerInvariant();
            if (k != "box" && k != "ramp" && k != "step")
                throw new InvalidDataException("不支持的地形障碍物类型：" + Kind);
            if (!Circuit.Finite(X) || !Circuit.Finite(Y) || !Circuit.Finite(YawDegrees) ||
                Math.Abs(X) > 50.0 || Math.Abs(Y) > 50.0 || Math.Abs(YawDegrees) > 360.0)
                throw new InvalidDataException("地形障碍物坐标或偏航角超出允许范围。");
            if (!Circuit.Finite(LengthX) || LengthX <= 0 || LengthX > 10.0 ||
                !Circuit.Finite(WidthY) || WidthY <= 0 || WidthY > 10.0 ||
                !Circuit.Finite(HeightZ) || HeightZ <= 0 || HeightZ > 5.0)
                throw new InvalidDataException("地形障碍物尺寸须为正有限值且不超过场地边界。");
        }
    }

    [DataContract]
    public sealed class BlockEnvironmentPresetInfo
    {
        [DataMember(Name = "key", Order = 1)] public string Key { get; set; }
        [DataMember(Name = "name", Order = 2)] public string Name { get; set; }
        [DataMember(Name = "description", Order = 3)] public string Description { get; set; }
        [DataMember(Name = "environment", Order = 4)] public BlockEnvironment Environment { get; set; }
    }

    [DataContract]
    public sealed class BlockEnvironment
    {
        public const string PresetFlat = "flat";
        public const string PresetClimb12 = "climb_12";
        public const string PresetBumpsSteps = "bumps_steps";
        public const string PresetWetLowFriction = "wet_low_friction";

        [DataMember(Name = "preset", EmitDefaultValue = false, Order = 1)] public string Preset { get; set; }
        [DataMember(Name = "slopeDegrees", Order = 2)] public double SlopeDegrees { get; set; }
        [DataMember(Name = "groundFriction", Order = 3)] public double GroundFriction { get; set; }
        [DataMember(Name = "gravityMps2", Order = 4)] public double GravityMps2 { get; set; }
        [DataMember(Name = "obstacles", EmitDefaultValue = false, Order = 5)] public List<TerrainObstacle> Obstacles { get; set; }
        [DataMember(Name = "ambientLux", EmitDefaultValue = false, Order = 6)] public double AmbientLux { get; set; }

        public static BlockEnvironment Default()
        {
            return new BlockEnvironment
            {
                Preset = PresetFlat,
                SlopeDegrees = 0.0,
                GroundFriction = 0.8,
                GravityMps2 = 9.81,
                AmbientLux = 300.0,
                Obstacles = new List<TerrainObstacle>()
            };
        }

        public static List<BlockEnvironmentPresetInfo> AllPresets()
        {
            return new List<BlockEnvironmentPresetInfo>
            {
                new BlockEnvironmentPresetInfo
                {
                    Key = PresetFlat,
                    Name = "平地基准",
                    Description = "0° 水平面，标准干地面摩擦系数 μ=0.80，g=9.81 m/s²",
                    Environment = FromPreset(PresetFlat)
                },
                new BlockEnvironmentPresetInfo
                {
                    Key = PresetClimb12,
                    Name = "12° 爬坡道",
                    Description = "12° 持续上坡坡道，检验电机爬坡扭矩、母线压降与抗后仰稳定性",
                    Environment = FromPreset(PresetClimb12)
                },
                new BlockEnvironmentPresetInfo
                {
                    Key = PresetBumpsSteps,
                    Name = "连续减速带/台阶",
                    Description = "依次通过 6 mm 斜坡楔块、5 mm 减速带与 8 mm 双级台阶，检验三维接触越障",
                    Environment = FromPreset(PresetBumpsSteps)
                },
                new BlockEnvironmentPresetInfo
                {
                    Key = PresetWetLowFriction,
                    Name = "低摩擦湿滑地面 (μ=0.25)",
                    Description = "摩擦系数降至 μ=0.25，检验起步打滑、牵引力受限与转向响应",
                    Environment = FromPreset(PresetWetLowFriction)
                }
            };
        }

        public static BlockEnvironment FromPreset(string presetKey)
        {
            var key = (presetKey ?? PresetFlat).Trim().ToLowerInvariant();
            if (key == PresetFlat)
                return Default();
            if (key == PresetClimb12)
            {
                return new BlockEnvironment
                {
                    Preset = PresetClimb12,
                    SlopeDegrees = 12.0,
                    GroundFriction = 0.9,
                    GravityMps2 = 9.81,
                    Obstacles = new List<TerrainObstacle>()
                };
            }
            if (key == PresetBumpsSteps)
            {
                return new BlockEnvironment
                {
                    Preset = PresetBumpsSteps,
                    SlopeDegrees = 0.0,
                    GroundFriction = 0.9,
                    GravityMps2 = 9.81,
                    Obstacles = new List<TerrainObstacle>
                    {
                        new TerrainObstacle
                        {
                            Id = "obs_ramp_1", Kind = "ramp",
                            X = 0.16, Y = 0.04, LengthX = 0.04, WidthY = 0.60, HeightZ = 0.005,
                            Rgba = "0.86 0.64 0.18 1"
                        },
                        new TerrainObstacle
                        {
                            Id = "obs_bump_2", Kind = "box",
                            X = 0.24, Y = 0.04, LengthX = 0.02, WidthY = 0.60, HeightZ = 0.004,
                            Rgba = "0.88 0.56 0.14 1"
                        },
                        new TerrainObstacle
                        {
                            Id = "obs_step_3", Kind = "step",
                            X = 0.33, Y = 0.04, LengthX = 0.06, WidthY = 0.60, HeightZ = 0.006,
                            Rgba = "0.52 0.56 0.62 1"
                        }
                    }
                };
            }
            if (key == PresetWetLowFriction)
            {
                return new BlockEnvironment
                {
                    Preset = PresetWetLowFriction,
                    SlopeDegrees = 0.0,
                    GroundFriction = 0.25,
                    GravityMps2 = 9.81,
                    Obstacles = new List<TerrainObstacle>()
                };
            }
            throw new InvalidDataException("未知场地预设：" + presetKey + "（支持 flat、climb_12、bumps_steps、wet_low_friction）。");
        }

        public void Validate()
        {
            if (!Circuit.Finite(SlopeDegrees) || SlopeDegrees < -45.0 || SlopeDegrees > 45.0)
                throw new InvalidDataException("地形坡度角须在 -45° 至 +45° 之间。");
            if (!Circuit.Finite(GroundFriction) || GroundFriction < 0.1 || GroundFriction > 2.0)
                throw new InvalidDataException("地面摩擦系数须在 0.1 至 2.0 之间。");
            if (!Circuit.Finite(GravityMps2) || GravityMps2 <= 0.0 || GravityMps2 > 50.0)
                throw new InvalidDataException("重力加速度须在 (0, 50] m/s² 范围内。");
            if (Obstacles != null)
            {
                if (Obstacles.Count > 256)
                    throw new InvalidDataException("地形障碍物数量超出 256 上限。");
                foreach (var obs in Obstacles)
                {
                    if (obs == null) throw new InvalidDataException("地形障碍物项不能为空。");
                    obs.Validate();
                }
            }
        }
    }

    internal sealed class CachedActuatorParams
    {
        public double Ra;
        public double KeEff;
        public double KtEff;
        public double LoadNm;
        public double MaxTrq;
    }

    public sealed class CompiledMachinePlan
    {
        private PowerTopologyReport cachedOnTopology;
        private PowerTopologyReport cachedOffTopology;
        private long cachedParamStamp;
        private bool hasCachedParams;
        private CachedActuatorParams[] cachedActuatorParams;

        public string MjcfXml { get; set; }
        public double LiftZ { get; set; }
        public double SlopeDegrees { get; set; }
        public bool HasRootFreeJoint { get; set; }
        public List<CompiledBodySpec> Bodies { get; set; }
        public List<CompiledActuatorSpec> Actuators { get; set; }
        public PowerTopologyReport PowerTopology { get; internal set; }
        public int TopologyRebuildCount { get; internal set; }

        public PowerTopologyReport GetOrUpdateTopology(BlockAssembly assembly, bool powerOn)
        {
            var stamp = BlockPowerTopology.ComputeTopologyStamp(assembly, powerOn);
            var cached = powerOn ? cachedOnTopology : cachedOffTopology;
            if (cached != null && cached.TopologyStamp == stamp)
            {
                if (PowerTopology != cached)
                {
                    PowerTopology = cached;
                    BindActuatorsToTopology(cached);
                }
                return cached;
            }
            var fresh = BlockPowerTopology.Analyze(assembly, powerOn);
            if (powerOn) cachedOnTopology = fresh;
            else cachedOffTopology = fresh;
            PowerTopology = fresh;
            TopologyRebuildCount++;
            BindActuatorsToTopology(fresh);
            RefreshActuatorParams(assembly, stamp);
            return fresh;
        }

        internal CachedActuatorParams[] GetOrUpdateActuatorParams(BlockAssembly assembly, long stamp)
        {
            if (hasCachedParams && cachedParamStamp == stamp && cachedActuatorParams != null &&
                Actuators != null && cachedActuatorParams.Length == Actuators.Count)
                return cachedActuatorParams;
            RefreshActuatorParams(assembly, stamp);
            return cachedActuatorParams;
        }

        private void RefreshActuatorParams(BlockAssembly assembly, long stamp)
        {
            var count = Actuators != null ? Actuators.Count : 0;
            var arr = new CachedActuatorParams[count];
            var blockMap = assembly != null && assembly.Instances != null
                ? assembly.Instances.Where(b => b != null).ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, BlockInstance>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < count; i++)
            {
                var act = Actuators[i];
                BlockInstance motorInst = null;
                if (!string.IsNullOrEmpty(act.ElectricalBlockId))
                    blockMap.TryGetValue(act.ElectricalBlockId, out motorInst);
                if (motorInst == null && !string.IsNullOrEmpty(act.BlockId))
                    blockMap.TryGetValue(act.BlockId, out motorInst);

                double ra, keM, ktM, gear, eff, loadNm, maxNm;
                MechanicalPhysicsCalculator.ResolveMotorParams(motorInst, out ra, out keM, out ktM, out gear, out eff, out loadNm, out maxNm);

                BlockInstance wheelInst = null;
                if (!string.IsNullOrEmpty(act.BlockId) && blockMap.TryGetValue(act.BlockId, out wheelInst) && wheelInst != motorInst)
                    loadNm += Math.Max(0.0, MechanicalPhysicsCalculator.GetParam(wheelInst, "loadTorqueNm", 0.0));

                arr[i] = new CachedActuatorParams
                {
                    Ra = ra,
                    KeEff = keM * gear,
                    KtEff = ktM * gear * eff,
                    LoadNm = loadNm,
                    MaxTrq = Math.Max(act.MaxCtrl, maxNm)
                };
            }
            cachedActuatorParams = arr;
            cachedParamStamp = stamp;
            hasCachedParams = true;
        }

        private void BindActuatorsToTopology(PowerTopologyReport topology)
        {
            if (Actuators == null) return;
            for (var i = 0; i < Actuators.Count; i++)
            {
                var act = Actuators[i];
                var elecId = !string.IsNullOrEmpty(act.ElectricalBlockId) ? act.ElectricalBlockId : act.BlockId;
                var branch = topology != null ? topology.GetBranch(elecId) : null;
                if (branch != null)
                {
                    act.PowerStatus = branch.Status;
                    act.PowerDomainId = branch.DomainId;
                    act.PowerPolarity = branch.Polarity;
                    act.PowerSourceBlockId = branch.SourceBlockId;
                    act.PowerDriverBlockId = branch.DriverBlockId;
                    act.PowerReason = branch.Reason;
                }
                else
                {
                    act.PowerStatus = PowerConnectionStatus.Open;
                    act.PowerDomainId = -1;
                    act.PowerPolarity = 0;
                    act.PowerSourceBlockId = null;
                    act.PowerDriverBlockId = null;
                    act.PowerReason = "未绑定有效电气供电支路。";
                }
            }
        }
    }

    public sealed class CompiledBodySpec
    {
        public string BodyName { get; set; }
        public bool IsCenteredLocal { get; set; }
        public double LocalOriginX { get; set; }
        public double LocalOriginY { get; set; }
        public double LocalOriginZ { get; set; }
        public List<BlockInstance> Blocks { get; set; }
    }

    public sealed class CompiledActuatorSpec
    {
        public int Index { get; set; }
        public int DofIndex { get; set; }
        public string BlockId { get; set; }
        public string ElectricalBlockId { get; set; }
        public string BlockType { get; set; }
        public string Name { get; set; }
        public string Kind { get; set; }
        public string Side { get; set; }
        public double MaxCtrl { get; set; }
        public string ChassisBodyName { get; set; }
        public DriveRoute Route { get; internal set; }
        public string ControlChannel { get; internal set; }
        public bool ControlChannelReversed { get; internal set; }
        public PowerConnectionStatus PowerStatus { get; internal set; }
        public int PowerDomainId { get; internal set; }
        public int PowerPolarity { get; internal set; }
        public string PowerSourceBlockId { get; internal set; }
        public string PowerDriverBlockId { get; internal set; }
        public string PowerReason { get; internal set; }

        public double Demand(double throttle, double steer)
        {
            return Demand(throttle, steer, null);
        }

        public double Demand(double throttle, double steer, IDictionary<string, double> channels)
        {
            if (!string.IsNullOrEmpty(ControlChannel))
            {
                double chVal = 0.0;
                if (channels != null)
                {
                    if (!channels.TryGetValue(ControlChannel, out chVal))
                    {
                        foreach (var kv in channels)
                        {
                            if (string.Equals(kv.Key, ControlChannel, StringComparison.OrdinalIgnoreCase))
                            {
                                chVal = kv.Value;
                                break;
                            }
                        }
                    }
                }
                if (ControlChannelReversed) chVal = -chVal;
                return Math.Max(-1, Math.Min(1, chVal));
            }

            var value = Kind == "hinge" ? steer : throttle;
            if (Kind == "wheel")
                value += Side == "left" ? -steer * .7 : Side == "right" ? steer * .7 : 0;
            switch (Route)
            {
                case DriveRoute.Throttle: value = throttle; break;
                case DriveRoute.ThrottleReverse: value = -throttle; break;
                case DriveRoute.Steer: value = steer; break;
                case DriveRoute.SteerReverse: value = -steer; break;
                case DriveRoute.Reverse: value = -value; break;
                case DriveRoute.Neutral: return 0;
            }
            return Math.Max(-1, Math.Min(1, value));
        }
    }

    public sealed class BlockDefinition
    {
        public string Type, Name, Category, Kind, Rgba, DefaultMaterialId;
        public int SizeX, SizeY, SizeZ;
        public double MassKg;
        public double RadiusMeters, WidthMeters, GearRatio;
        public int AxisX, AxisY, AxisZ;
        public bool Actuated;
        public string[] Terminals;
        public MechanicalPort[] Ports;

        public bool IsArticulated { get { return Kind == "wheel" || Kind == "rotor" || Kind == "caster" || Kind == "hinge" || Kind == "stepper" || Kind == "linear" || Kind == "gear" || Kind == "spring" || Kind == "rail"; } }
    }

    public static class BlockCatalog
    {
        private static readonly Dictionary<string, BlockDefinition> defs = new[]
        {
            new BlockDefinition { Type = "bench_motor", Name = "直流电机实验转子", Category = "驱动与关节", Kind = "rotor", DefaultMaterialId = MaterialCatalog.Steel45, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.032, RadiusMeters = 0.008, WidthMeters = 0.016, GearRatio = 1, AxisY = 1, Actuated = true, Terminals = new[] { "M+", "M-" }, Rgba = "0.78 0.44 0.12 1" },
            // 结构件
            new BlockDefinition { Type = "cube_alu", Name = "铝方块 20mm", Category = "结构件", Kind = "structure", DefaultMaterialId = MaterialCatalog.Aluminum6061, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.022, Rgba = "0.70 0.73 0.78 1" },
            new BlockDefinition { Type = "beam_2020", Name = "2020 铝型材 100mm", Category = "结构件", Kind = "structure", DefaultMaterialId = MaterialCatalog.Aluminum6061, SizeX = 5, SizeY = 1, SizeZ = 1, MassKg = 0.050, Rgba = "0.58 0.62 0.68 1" },
            new BlockDefinition { Type = "beam_2020_short", Name = "2020 铝型材 60mm", Category = "结构件", Kind = "structure", DefaultMaterialId = MaterialCatalog.Aluminum6061, SizeX = 3, SizeY = 1, SizeZ = 1, MassKg = 0.030, Rgba = "0.62 0.66 0.72 1" },
            new BlockDefinition { Type = "plate_100", Name = "铝底板 100×100", Category = "结构件", Kind = "structure", DefaultMaterialId = MaterialCatalog.Aluminum6061, SizeX = 5, SizeY = 5, SizeZ = 1, MassKg = 0.270, Rgba = "0.52 0.58 0.64 1" },
            new BlockDefinition { Type = "ballast_500g", Name = "配重块 500g", Category = "结构件", Kind = "structure", DefaultMaterialId = MaterialCatalog.Steel45, SizeX = 2, SizeY = 2, SizeZ = 1, MassKg = 0.500, Rgba = "0.35 0.38 0.42 1" },
            new BlockDefinition { Type = "bracket_l", Name = "L型角码支架", Category = "结构件", Kind = "structure", DefaultMaterialId = MaterialCatalog.BrassH62, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.015, Rgba = "0.78 0.70 0.45 1" },

            // 传动与标准机械件（独立电机、轴、轴承、齿轮、独立车轮、弹簧、滑轨）
            new BlockDefinition { Type = "dc_motor_tt", Name = "独立 TT 直流减速电机", Category = "驱动与关节", Kind = "motor", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 2, SizeY = 1, SizeZ = 1, MassKg = 0.032, GearRatio = 48, AxisY = 1, Actuated = true, Terminals = new[] { "M+", "M-" }, Rgba = "0.92 0.75 0.14 1",
                Ports = new[] { new MechanicalPort { Name = "shaft_out", Kind = MechanicalPort.ShaftMale, OffsetMeters = new[] { 0.0, 0.01, 0.0 }, Axis = new[] { 0, 1, 0 }, NominalDiameterMeters = 0.008 } } },
            new BlockDefinition { Type = "shaft_steel", Name = "45# 钢传动轴 Ø8mm", Category = "驱动与关节", Kind = "shaft", DefaultMaterialId = MaterialCatalog.Steel45, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.012, RadiusMeters = 0.004, WidthMeters = 0.020, AxisY = 1, Rgba = "0.62 0.66 0.72 1",
                Ports = new[] { new MechanicalPort { Name = "shaft_out", Kind = MechanicalPort.ShaftMale, OffsetMeters = new[] { 0.0, 0.01, 0.0 }, Axis = new[] { 0, 1, 0 }, NominalDiameterMeters = 0.008 } } },
            new BlockDefinition { Type = "bearing_608", Name = "608 滚珠轴承座", Category = "驱动与关节", Kind = "bearing", DefaultMaterialId = MaterialCatalog.Steel45, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.014, RadiusMeters = 0.011, WidthMeters = 0.014, AxisY = 1, Rgba = "0.48 0.54 0.62 1",
                Ports = new[] { new MechanicalPort { Name = "bore_center", Kind = MechanicalPort.BoreFemale, OffsetMeters = new[] { 0.0, 0.0, 0.0 }, Axis = new[] { 0, 1, 0 }, NominalDiameterMeters = 0.008 } } },
            new BlockDefinition { Type = "wheel_hub_65", Name = "65mm 独立橡胶车轮", Category = "驱动与关节", Kind = "wheel", DefaultMaterialId = MaterialCatalog.RubberNbr, SizeX = 3, SizeY = 1, SizeZ = 3, MassKg = 0.030, RadiusMeters = 0.0325, WidthMeters = 0.020, AxisY = 1, Actuated = false, Rgba = "0.18 0.20 0.24 1",
                Ports = new[] { new MechanicalPort { Name = "bore_center", Kind = MechanicalPort.BoreFemale, OffsetMeters = new[] { 0.0, 0.0, 0.0 }, Axis = new[] { 0, 1, 0 }, NominalDiameterMeters = 0.008 } } },
            new BlockDefinition { Type = "gear_spur", Name = "模数直齿轮 24T", Category = "驱动与关节", Kind = "gear", DefaultMaterialId = MaterialCatalog.BrassH62, SizeX = 2, SizeY = 1, SizeZ = 2, MassKg = 0.024, RadiusMeters = 0.018, WidthMeters = 0.012, AxisY = 1, Actuated = false, Rgba = "0.80 0.66 0.30 1",
                Ports = new[] { new MechanicalPort { Name = "gear_teeth", Kind = MechanicalPort.GearMesh, OffsetMeters = new[] { 0.018, 0.0, 0.0 }, Axis = new[] { 0, 1, 0 }, NominalDiameterMeters = 0.036 } } },
            new BlockDefinition { Type = "spring_damper", Name = "螺旋弹簧阻尼器", Category = "驱动与关节", Kind = "spring", DefaultMaterialId = MaterialCatalog.Steel45, SizeX = 1, SizeY = 1, SizeZ = 2, MassKg = 0.028, AxisZ = 1, Actuated = false, Rgba = "0.82 0.34 0.22 1",
                Ports = new[] { new MechanicalPort { Name = "spring_top", Kind = MechanicalPort.SpringEnd, OffsetMeters = new[] { 0.0, 0.0, 0.02 }, Axis = new[] { 0, 0, 1 } } } },
            new BlockDefinition { Type = "linear_rail", Name = "直线滑轨滑块 80mm", Category = "驱动与关节", Kind = "rail", DefaultMaterialId = MaterialCatalog.Steel45, SizeX = 4, SizeY = 1, SizeZ = 1, MassKg = 0.085, AxisX = 1, Actuated = false, Rgba = "0.42 0.48 0.56 1",
                Ports = new[] { new MechanicalPort { Name = "rail_slide", Kind = MechanicalPort.RailCarriage, OffsetMeters = new[] { 0.0, 0.0, 0.01 }, Axis = new[] { 1, 0, 0 } } } },

            // 集成驱动与关节
            new BlockDefinition { Type = "wheel_65", Name = "TT 电机 + 65mm 轮", Category = "驱动与关节", Kind = "wheel", DefaultMaterialId = MaterialCatalog.RubberNbr, SizeX = 3, SizeY = 1, SizeZ = 3, MassKg = 0.060, RadiusMeters = 0.0325, WidthMeters = 0.020, GearRatio = 48, AxisY = 1, Actuated = true, Terminals = new[] { "M+", "M-" }, Rgba = "0.18 0.20 0.24 1" },
            new BlockDefinition { Type = "wheel_90", Name = "775 电机 + 90mm 越野轮", Category = "驱动与关节", Kind = "wheel", DefaultMaterialId = MaterialCatalog.RubberNbr, SizeX = 4, SizeY = 2, SizeZ = 4, MassKg = 0.220, RadiusMeters = 0.045, WidthMeters = 0.036, GearRatio = 20, AxisY = 1, Actuated = true, Terminals = new[] { "M+", "M-" }, Rgba = "0.14 0.16 0.20 1" },
            new BlockDefinition { Type = "caster_wheel", Name = "万向从动轮 40mm", Category = "驱动与关节", Kind = "caster", DefaultMaterialId = MaterialCatalog.RubberNbr, SizeX = 2, SizeY = 2, SizeZ = 2, MassKg = 0.035, RadiusMeters = 0.020, WidthMeters = 0.016, AxisY = 1, Actuated = false, Rgba = "0.42 0.46 0.52 1" },
            new BlockDefinition { Type = "hinge_servo", Name = "MG996R 舵机铰链", Category = "驱动与关节", Kind = "hinge", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 2, SizeY = 1, SizeZ = 2, MassKg = 0.055, AxisY = 1, Actuated = true, Terminals = new[] { "VCC", "GND", "SIG" }, Rgba = "0.16 0.48 0.42 1" },
            new BlockDefinition { Type = "stepper_motor", Name = "NEMA-17 步进电机", Category = "驱动与关节", Kind = "stepper", DefaultMaterialId = MaterialCatalog.Steel45, SizeX = 2, SizeY = 2, SizeZ = 2, MassKg = 0.180, AxisY = 1, Actuated = true, Terminals = new[] { "VCC", "GND", "STEP", "DIR", "EN" }, Rgba = "0.22 0.26 0.34 1" },
            new BlockDefinition { Type = "linear_actuator", Name = "电动推杆 60mm", Category = "驱动与关节", Kind = "linear", DefaultMaterialId = MaterialCatalog.Aluminum6061, SizeX = 4, SizeY = 1, SizeZ = 1, MassKg = 0.140, AxisX = 1, Actuated = true, Terminals = new[] { "M+", "M-" }, Rgba = "0.30 0.52 0.68 1" },

            // 电气与控制
            new BlockDefinition { Type = "battery_3s", Name = "3S 18650 电池包 11.1V", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.LipoPack, SizeX = 3, SizeY = 2, SizeZ = 1, MassKg = 0.150, Terminals = new[] { "+", "-" }, Rgba = "0.15 0.36 0.78 1" },
            new BlockDefinition { Type = "battery_2s", Name = "2S 18650 电池包 7.4V", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.LipoPack, SizeX = 3, SizeY = 1, SizeZ = 1, MassKg = 0.100, Terminals = new[] { "+", "-" }, Rgba = "0.22 0.44 0.82 1" },
            new BlockDefinition { Type = "switch_toggle", Name = "拨动主开关", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.008, Terminals = new[] { "IN", "OUT" }, Rgba = "0.86 0.24 0.20 1" },
            new BlockDefinition { Type = "driver_tb6612", Name = "TB6612 双路驱动板", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 2, SizeY = 2, SizeZ = 1, MassKg = 0.012, Terminals = new[] { "VM", "GND", "A1", "A2", "B1", "B2" }, Rgba = "0.12 0.50 0.32 1" },
            new BlockDefinition { Type = "mcu_board", Name = "嵌入式控制板", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 3, SizeY = 2, SizeZ = 1, MassKg = 0.025, Terminals = new[] { "5V", "GND", "PWM1", "PWM2" }, Rgba = "0.10 0.42 0.36 1" },
            new BlockDefinition { Type = "sensor_imu", Name = "6轴姿态传感器 IMU", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.004, Terminals = new[] { "VCC", "GND" }, Rgba = "0.52 0.28 0.72 1" },
            new BlockDefinition { Type = "bench_source", Name = "台式直流/交流电源模块", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 2, SizeY = 2, SizeZ = 1, MassKg = 0.090, Terminals = new[] { "+", "-" }, Rgba = "0.18 0.44 0.78 1" },
            new BlockDefinition { Type = "bench_resistor", Name = "实验电阻模块", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 2, SizeY = 1, SizeZ = 1, MassKg = 0.010, Terminals = new[] { "1", "2" }, Rgba = "0.78 0.64 0.42 1" },
            new BlockDefinition { Type = "bench_capacitor", Name = "实验电容模块", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.Aluminum6061, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.008, Terminals = new[] { "+", "-" }, Rgba = "0.16 0.52 0.80 1" },
            new BlockDefinition { Type = "bench_inductor", Name = "实验电感线圈模块", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.BrassH62, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.014, Terminals = new[] { "1", "2" }, Rgba = "0.76 0.46 0.20 1" },
            new BlockDefinition { Type = "bench_diode", Name = "二极管 / LED 模块", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.006, Terminals = new[] { "A", "K" }, Rgba = "0.86 0.28 0.22 1" },

            // 功率驱动、过流保护与 3D 物理反馈传感器
            new BlockDefinition { Type = "power_mosfet", Name = "N-MOSFET 功率开关管", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.009, Terminals = new[] { "G", "D", "S" }, Rgba = "0.18 0.22 0.28 1" },
            new BlockDefinition { Type = "driver_hbridge", Name = "H 桥全桥功率驱动器", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 2, SizeY = 2, SizeZ = 1, MassKg = 0.022, Terminals = new[] { "VM", "GND", "IN1", "IN2", "OUT1", "OUT2" }, Rgba = "0.16 0.34 0.56 1" },
            new BlockDefinition { Type = "fuse_breaker", Name = "过流熔断保护器", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.008, Terminals = new[] { "IN", "OUT" }, Rgba = "0.88 0.42 0.14 1" },
            new BlockDefinition { Type = "sensor_bumper", Name = "3D 碰撞微动开关", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.007, Terminals = new[] { "COM", "NO", "NC" }, Rgba = "0.86 0.22 0.26 1" },
            new BlockDefinition { Type = "sensor_limit", Name = "3D 行程限位开关", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.007, Terminals = new[] { "COM", "NO", "NC" }, Rgba = "0.90 0.58 0.14 1" },
            new BlockDefinition { Type = "sensor_distance", Name = "3D 红外/超声测距传感器", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 2, SizeZ = 1, MassKg = 0.010, Terminals = new[] { "VCC", "GND", "OUT" }, Rgba = "0.14 0.56 0.72 1" },
            new BlockDefinition { Type = "sensor_photo", Name = "3D 光敏传感器", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.006, Terminals = new[] { "VCC", "GND", "OUT" }, Rgba = "0.88 0.76 0.18 1" },
            // 可编排无代数环逻辑控制块
            new BlockDefinition { Type = "logic_gate", Name = "组合逻辑门 (AND/OR/NOT/XOR)", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.005, Terminals = new[] { "IN1", "IN2", "OUT" }, Rgba = "0.28 0.52 0.78 1" },
            new BlockDefinition { Type = "logic_comparator", Name = "滞回比较器", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.005, Terminals = new[] { "IN", "OUT" }, Rgba = "0.34 0.62 0.70 1" },
            new BlockDefinition { Type = "logic_sr_latch", Name = "SR 锁存器 (状态保持)", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 2, SizeZ = 1, MassKg = 0.006, Terminals = new[] { "S", "R", "Q", "QN" }, Rgba = "0.48 0.36 0.76 1" },
            new BlockDefinition { Type = "logic_delay", Name = "定时延时控制块", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.005, Terminals = new[] { "IN", "OUT" }, Rgba = "0.56 0.42 0.68 1" },
            // 实时机电控制层（PWM / PID / 轻量脚本状态机）
            new BlockDefinition { Type = "ctrl_pwm", Name = "PWM 脉宽调制发生器", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.006, Terminals = new[] { "DUTY", "EN", "OUT" }, Rgba = "0.18 0.62 0.78 1" },
            new BlockDefinition { Type = "ctrl_pid", Name = "PID 闭环控制模块", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 2, SizeY = 1, SizeZ = 1, MassKg = 0.008, Terminals = new[] { "SP", "PV", "OUT" }, Rgba = "0.16 0.54 0.64 1" },
            new BlockDefinition { Type = "ctrl_script", Name = "脚本/状态机控制块", Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic, SizeX = 2, SizeY = 1, SizeZ = 1, MassKg = 0.007, Terminals = new[] { "IN1", "IN2", "IN3", "OUT", "OUT2" }, Rgba = "0.36 0.44 0.78 1" }
        }.ToDictionary(d => d.Type, StringComparer.OrdinalIgnoreCase);

        // Schematic-only symbols keep their real pins without impersonating a motor, source or resistor.
        private static readonly Dictionary<string, BlockDefinition> symbols = Circuit.Kinds.ToDictionary(
            kind => "schematic_" + kind, kind => new BlockDefinition {
                Type = "schematic_" + kind, Name = Circuit.Label(kind) + "（电路模型）",
                Category = "电气与控制", Kind = "electrical", DefaultMaterialId = MaterialCatalog.AbsPlastic,
                SizeX = 2, SizeY = 2, SizeZ = 1, MassKg = 0.01, Terminals = Circuit.PinNames(kind),
                Rgba = "0.23 0.49 0.62 1" }, StringComparer.OrdinalIgnoreCase);

        public static void RegisterCustom(BlockDefinition definition)
        {
            if (definition == null || string.IsNullOrWhiteSpace(definition.Type))
                throw new ArgumentException("自定义零件定义无效。");
            defs[definition.Type] = definition;
        }

        public static IEnumerable<BlockDefinition> All { get { return defs.Values; } }

        public static bool TryGet(string type, out BlockDefinition def)
        {
            def = null;
            return type != null && (defs.TryGetValue(type, out def) || symbols.TryGetValue(type, out def));
        }

        public static BlockDefinition Get(string type)
        {
            BlockDefinition d;
            if (!TryGet(type, out d)) throw new InvalidDataException("未知积木类型：" + type);
            return d;
        }
    }
}
