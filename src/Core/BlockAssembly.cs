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

        public static BlockAssembly Create()
        {
            return new BlockAssembly
            {
                Schema = 1,
                GridMeters = DefaultGrid,
                Instances = new List<BlockInstance>(),
                Wires = new List<BlockWire>(),
                Inputs = new List<BlockInput>()
            };
        }

        public BlockAssembly Copy()
        {
            return Json.FromString<BlockAssembly>(Json.ToString(this));
        }

        public bool CanPlace(string type, int x, int y, int z, int orient, out string reason)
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
            if (Instances.Count > 0 && !Instances.Any(i => Touches(i, candidate)))
            {
                reason = "新积木必须贴附在已有积木的某个面上。";
                return false;
            }
            return true;
        }

        public BlockInstance Place(string type, int x, int y, int z, int orient = 0)
        {
            string reason;
            if (!CanPlace(type, x, y, z, orient, out reason))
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
            }
            return removed;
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

        private BlockInstance FindBlock(string id)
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
            foreach (var i in Instances)
            {
                Guid g;
                if (i == null || !Guid.TryParse(i.Id, out g) || !ids.Add(i.Id))
                    throw new InvalidDataException("积木实例 ID 无效或重复。");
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
        }

        public double TotalMassKg()
        {
            return Instances == null ? 0 : Instances.Sum(i => BlockCatalog.Get(i.Type).MassKg);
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
            var clusters = GroupConnected(structural);
            summary.RigidBodyCount = clusters.Count + articulated.Count;
            summary.JointCount = articulated.Count;
            summary.ActuatorCount = articulated.Count(a => BlockCatalog.Get(a.Type).Actuated);

            double mx = 0, my = 0, mz = 0, totalM = 0;
            foreach (var b in Instances)
            {
                var d = BlockCatalog.Get(b.Type);
                var sz = EffectiveSize(b);
                var cx = (b.X + sz[0] * 0.5) * GridMeters;
                var cy = (b.Y + sz[1] * 0.5) * GridMeters;
                var cz = (b.Z + sz[2] * 0.5) * GridMeters;
                mx += d.MassKg * cx; my += d.MassKg * cy; mz += d.MassKg * cz; totalM += d.MassKg;
            }
            if (totalM > 0)
            {
                summary.ComX = mx / totalM;
                summary.ComY = my / totalM;
                summary.ComZ = mz / totalM;
            }

            if (clusters.Count > 1)
                summary.Warnings.Add("检测到 " + clusters.Count + " 个未相连的结构刚体组，将在物理中各自自由下落。");

            var hasBattery = Instances.Any(i => i.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
            var poweredBlocks = Instances.Where(i => BlockCatalog.Get(i.Type).Actuated).ToList();
            if (poweredBlocks.Count > 0 && !hasBattery)
                summary.Warnings.Add("存在电动执行器/驱动轮，但尚未安装电源电池包。");
            if (poweredBlocks.Count > 0 && (Wires == null || Wires.Count == 0))
                summary.Warnings.Add("尚未连接任何三维电气导线，电机回路未闭合。");

            return summary;
        }

        private static List<List<BlockInstance>> GroupConnected(List<BlockInstance> blocks)
        {
            var n = blocks.Count;
            var parent = new int[n];
            for (var i = 0; i < n; i++) parent[i] = i;
            Func<int, int> find = null;
            find = x => parent[x] == x ? x : (parent[x] = find(parent[x]));
            for (var i = 0; i < n; i++)
                for (var j = i + 1; j < n; j++)
                    if (Touches(blocks[i], blocks[j]))
                    {
                        var ra = find(i); var rb = find(j);
                        if (ra != rb) parent[ra] = rb;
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
        /// Compiles to a MuJoCo MJCF scene plus body/actuator metadata for live 60fps MuJoCoSession driving.
        /// </summary>
        public CompiledMachinePlan CompilePlan(string modelName, double slopeDegrees = 0.0)
        {
            Validate();
            var safeName = string.IsNullOrWhiteSpace(modelName) ? "electroforge_machine" :
                new string(modelName.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
            var g = GridMeters;
            var inv = CultureInfo.InvariantCulture;
            Func<double, string> f = v => v.ToString("0.#####", inv);
            var slopeRad = slopeDegrees * Math.PI / 180.0;
            var gx = -9.81 * Math.Sin(slopeRad);
            var gz = -9.81 * Math.Cos(slopeRad);

            var structural = Instances.Where(i => !BlockCatalog.Get(i.Type).IsArticulated).ToList();
            var articulated = Instances.Where(i => BlockCatalog.Get(i.Type).IsArticulated).ToList();
            var clusters = GroupConnected(structural);

            // Compute vertical clearance so lowest geometry sits slightly above z = 0
            double minZ = 0;
            double midY = 0;
            if (Instances.Count > 0)
            {
                minZ = double.MaxValue;
                midY = Instances.Average(b => (b.Y + EffectiveSize(b)[1] * 0.5) * g);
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
                Bodies = new List<CompiledBodySpec>(),
                Actuators = new List<CompiledActuatorSpec>()
            };

            var sb = new StringBuilder();
            sb.AppendLine("<mujoco model=\"" + safeName + "\">");
            sb.AppendLine("  <compiler angle=\"radian\" autolimits=\"true\"/>");
            sb.AppendLine("  <option timestep=\"0.002\" integrator=\"implicitfast\" gravity=\"" + f(gx) + " 0 " + f(gz) + "\"/>");
            sb.AppendLine("  <default>");
            sb.AppendLine("    <joint damping=\"0.015\" armature=\"0.002\"/>");
            sb.AppendLine("    <geom condim=\"4\" friction=\"0.8 0.02 0.002\" solref=\"0.01 1\" solimp=\"0.95 0.99 0.001\"/>");
            sb.AppendLine("  </default>");
            sb.AppendLine("  <worldbody>");
            sb.AppendLine("    <light pos=\"0 0 3\" dir=\"0 0 -1\"/>");
            sb.AppendLine("    <geom name=\"ground\" type=\"plane\" size=\"5 5 0.1\" rgba=\"0.85 0.88 0.92 1\"/>");

            var actuators = new List<string>();
            var excludes = new List<string>();
            var attachedArticulated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var geomIndex = 0;
            var nextDof = 0;

            for (var cIdx = 0; cIdx < clusters.Count; cIdx++)
            {
                var cluster = clusters[cIdx];
                var bodyName = "chassis_" + cIdx;
                plan.Bodies.Add(new CompiledBodySpec { BodyName = bodyName, IsCenteredLocal = false, Blocks = cluster.ToList() });
                sb.AppendLine("    <body name=\"" + bodyName + "\" pos=\"0 0 " + f(liftZ) + "\">");
                sb.AppendLine("      <freejoint name=\"" + bodyName + "_free\"/>");
                nextDof += 6;

                foreach (var b in cluster)
                {
                    var d = BlockCatalog.Get(b.Type);
                    var sz = EffectiveSize(b);
                    var cx = (b.X + sz[0] * 0.5) * g;
                    var cy = (b.Y + sz[1] * 0.5) * g;
                    var cz = (b.Z + sz[2] * 0.5) * g;
                    var gName = d.Type + "_" + (geomIndex++);
                    sb.AppendLine("      <geom name=\"" + gName + "_col\" type=\"box\" pos=\"" +
                        f(cx) + " " + f(cy) + " " + f(cz) + "\" size=\"" +
                        f(sz[0] * 0.5 * g) + " " + f(sz[1] * 0.5 * g) + " " + f(sz[2] * 0.5 * g) +
                        "\" mass=\"" + f(d.MassKg) + "\" rgba=\"" + d.Rgba + "\"/>");
                }

                // Attach articulated blocks that touch any block in this structural cluster
                foreach (var a in articulated)
                {
                    if (attachedArticulated.Contains(a.Id)) continue;
                    if (!cluster.Any(s => Touches(s, a))) continue;
                    attachedArticulated.Add(a.Id);
                    EmitArticulatedChild(sb, bodyName, a, g, midY, f, ref geomIndex, ref nextDof, actuators, excludes, plan);
                }

                sb.AppendLine("    </body>");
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
                plan.Bodies.Add(new CompiledBodySpec { BodyName = name, IsCenteredLocal = true, Blocks = new List<BlockInstance> { a } });
                sb.AppendLine("    <body name=\"" + name + "\" pos=\"" + f(cx) + " " + f(cy) + " " + f(cz) + "\">");
                sb.AppendLine("      <freejoint name=\"" + name + "_free\"/>");
                nextDof += 6;
                EmitArticulatedGeom(sb, name, a, d, g, f);
                sb.AppendLine("    </body>");
            }

            sb.AppendLine("  </worldbody>");
            if (excludes.Count > 0)
            {
                sb.AppendLine("  <contact>");
                foreach (var ex in excludes) sb.AppendLine("    " + ex);
                sb.AppendLine("  </contact>");
            }
            if (actuators.Count > 0)
            {
                sb.AppendLine("  <actuator>");
                foreach (var act in actuators) sb.AppendLine("    " + act);
                sb.AppendLine("  </actuator>");
            }
            sb.AppendLine("</mujoco>");
            plan.MjcfXml = sb.ToString();
            return plan;
        }

        private static void EmitArticulatedChild(StringBuilder sb, string parentBody, BlockInstance a, double g, double midY,
            Func<double, string> f, ref int geomIndex, ref int nextDof, List<string> actuators, List<string> excludes, CompiledMachinePlan plan)
        {
            var d = BlockCatalog.Get(a.Type);
            var sz = EffectiveSize(a);
            var cx = (a.X + sz[0] * 0.5) * g;
            var cy = (a.Y + sz[1] * 0.5) * g;
            var cz = (a.Z + sz[2] * 0.5) * g;
            var name = d.Type + "_" + (geomIndex++);
            var axis = BlockOrientation.RotateVector(a.Orient, d.AxisX, d.AxisY, d.AxisZ);
            var side = cy > midY + 1e-4 ? "left" : (cy < midY - 1e-4 ? "right" : "center");
            var dofIdx = nextDof++;

            plan.Bodies.Add(new CompiledBodySpec { BodyName = name, IsCenteredLocal = true, Blocks = new List<BlockInstance> { a } });

            sb.AppendLine("      <body name=\"" + name + "\" pos=\"" + f(cx) + " " + f(cy) + " " + f(cz) + "\">");
            if (d.Kind == "linear")
            {
                sb.AppendLine("        <joint name=\"" + name + "_slide\" type=\"slide\" axis=\"" +
                    axis[0] + " " + axis[1] + " " + axis[2] + "\" range=\"0 0.06\"/>");
                plan.Actuators.Add(new CompiledActuatorSpec { Index = actuators.Count, DofIndex = dofIdx, BlockId = a.Id, BlockType = a.Type, Name = name + "_motor", Kind = "linear", Side = side, MaxCtrl = 1.0 });
                actuators.Add("<motor name=\"" + name + "_motor\" joint=\"" + name + "_slide\" gear=\"50\" ctrlrange=\"-1 1\"/>");
            }
            else if (d.Kind == "hinge")
            {
                sb.AppendLine("        <joint name=\"" + name + "_hinge\" type=\"hinge\" axis=\"" +
                    axis[0] + " " + axis[1] + " " + axis[2] + "\" range=\"-1.5708 1.5708\"/>");
                plan.Actuators.Add(new CompiledActuatorSpec { Index = actuators.Count, DofIndex = dofIdx, BlockId = a.Id, BlockType = a.Type, Name = name + "_servo", Kind = "hinge", Side = side, MaxCtrl = 1.5708 });
                actuators.Add("<position name=\"" + name + "_servo\" joint=\"" + name + "_hinge\" kp=\"12\" ctrlrange=\"-1.5708 1.5708\"/>");
            }
            else
            {
                sb.AppendLine("        <joint name=\"" + name + "_axle\" type=\"hinge\" axis=\"" +
                    axis[0] + " " + axis[1] + " " + axis[2] + "\"/>");
                if (d.Actuated)
                {
                    var maxNm = d.Type.Equals("wheel_90", StringComparison.OrdinalIgnoreCase) ? 0.35 : 0.08;
                    plan.Actuators.Add(new CompiledActuatorSpec { Index = actuators.Count, DofIndex = dofIdx, BlockId = a.Id, BlockType = a.Type, Name = name + "_motor", Kind = "wheel", Side = side, MaxCtrl = maxNm });
                    actuators.Add("<motor name=\"" + name + "_motor\" joint=\"" + name + "_axle\" gear=\"1\" ctrlrange=\"" +
                        f(-maxNm) + " " + f(maxNm) + "\"/>");
                }
            }
            EmitArticulatedGeom(sb, name, a, d, g, f);
            sb.AppendLine("      </body>");
            excludes.Add("<exclude name=\"ex_" + parentBody + "_" + name + "\" body1=\"" + parentBody + "\" body2=\"" + name + "\"/>");
        }

        private static void EmitArticulatedGeom(StringBuilder sb, string name, BlockInstance a, BlockDefinition d,
            double g, Func<double, string> f)
        {
            if (d.Kind == "wheel" || d.Kind == "caster")
            {
                // MuJoCo cylinder axis is local +Z; rotate local +Z to align with rotated wheel axle (local +Y).
                var axis = BlockOrientation.RotateVector(a.Orient, d.AxisX, d.AxisY, d.AxisZ);
                var euler = CylinderEulerForAxis(axis);
                sb.AppendLine("        <geom name=\"" + name + "_col\" type=\"cylinder\" size=\"" +
                    f(d.RadiusMeters) + " " + f(d.WidthMeters * 0.5) + "\" euler=\"" + euler +
                    "\" mass=\"" + f(d.MassKg) + "\" condim=\"6\" friction=\"1.0 0.02 0.002\" rgba=\"" + d.Rgba + "\"/>");
            }
            else
            {
                var sz = EffectiveSize(a);
                sb.AppendLine("        <geom name=\"" + name + "_col\" type=\"box\" size=\"" +
                    f(sz[0] * 0.5 * g) + " " + f(sz[1] * 0.5 * g) + " " + f(sz[2] * 0.5 * g) +
                    "\" mass=\"" + f(d.MassKg) + "\" rgba=\"" + d.Rgba + "\"/>");
            }
        }

        private static string CylinderEulerForAxis(int[] axis)
        {
            if (Math.Abs(axis[0]) == 1) return "0 1.5708 0";
            if (Math.Abs(axis[1]) == 1) return "1.5708 0 0";
            return "0 0 0";
        }

        /// <summary>Hand-buildable reference: 3-beam chassis, battery, toggle switch, two 65mm TT-motor wheels, wired.</summary>
        public static BlockAssembly DemoCar()
        {
            var a = Create();
            a.Place("beam_2020", 0, 0, 1);
            a.Place("beam_2020", 0, 1, 1);
            a.Place("beam_2020", 0, 2, 1);
            var bat = a.Place("battery_3s", 1, 0, 2);
            var sw = a.Place("switch_toggle", 0, 1, 2);
            var wL = a.Place("wheel_65", 2, -1, 0);
            var wR = a.Place("wheel_65", 2, 3, 0);
            a.Wire(bat.Id, "+", sw.Id, "IN");
            a.Wire(sw.Id, "OUT", wL.Id, "M+");
            a.Wire(sw.Id, "OUT", wR.Id, "M+");
            a.Wire(wL.Id, "M-", bat.Id, "-");
            a.Wire(wR.Id, "M-", bat.Id, "-");
            a.Inputs.Add(new BlockInput { BlockId = sw.Id, Source = "key:Space", Action = "toggle" });
            return a;
        }
    }

    [DataContract]
    public sealed class BlockInstance
    {
        [DataMember(Name = "id", Order = 1)] public string Id { get; set; }
        [DataMember(Name = "type", Order = 2)] public string Type { get; set; }
        [DataMember(Name = "x", Order = 3)] public int X { get; set; }
        [DataMember(Name = "y", Order = 4)] public int Y { get; set; }
        [DataMember(Name = "z", Order = 5)] public int Z { get; set; }
        [DataMember(Name = "orient", EmitDefaultValue = false, Order = 6)] public int Orient { get; set; }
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
        [DataMember(Name = "wireCount")] public int WireCount { get; set; }
        [DataMember(Name = "totalMassKg")] public double TotalMassKg { get; set; }
        [DataMember(Name = "comX")] public double ComX { get; set; }
        [DataMember(Name = "comY")] public double ComY { get; set; }
        [DataMember(Name = "comZ")] public double ComZ { get; set; }
        [DataMember(Name = "warnings")] public List<string> Warnings { get; set; }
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

    public sealed class CompiledMachinePlan
    {
        public string MjcfXml { get; set; }
        public double LiftZ { get; set; }
        public List<CompiledBodySpec> Bodies { get; set; }
        public List<CompiledActuatorSpec> Actuators { get; set; }
    }

    public sealed class CompiledBodySpec
    {
        public string BodyName { get; set; }
        public bool IsCenteredLocal { get; set; }
        public List<BlockInstance> Blocks { get; set; }
    }

    public sealed class CompiledActuatorSpec
    {
        public int Index { get; set; }
        public int DofIndex { get; set; }
        public string BlockId { get; set; }
        public string BlockType { get; set; }
        public string Name { get; set; }
        public string Kind { get; set; }
        public string Side { get; set; }
        public double MaxCtrl { get; set; }
    }

    public sealed class BlockDefinition
    {
        public string Type, Name, Category, Kind, Rgba;
        public int SizeX, SizeY, SizeZ;
        public double MassKg;
        public double RadiusMeters, WidthMeters, GearRatio;
        public int AxisX, AxisY, AxisZ;
        public bool Actuated;
        public string[] Terminals;

        public bool IsArticulated { get { return Kind == "wheel" || Kind == "caster" || Kind == "hinge" || Kind == "linear"; } }
    }

    public static class BlockCatalog
    {
        private static readonly Dictionary<string, BlockDefinition> defs = new[]
        {
            // 结构件
            new BlockDefinition { Type = "cube_alu", Name = "铝方块 20mm", Category = "结构件", Kind = "structure", SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.022, Rgba = "0.70 0.73 0.78 1" },
            new BlockDefinition { Type = "beam_2020", Name = "2020 铝型材 100mm", Category = "结构件", Kind = "structure", SizeX = 5, SizeY = 1, SizeZ = 1, MassKg = 0.050, Rgba = "0.58 0.62 0.68 1" },
            new BlockDefinition { Type = "beam_2020_short", Name = "2020 铝型材 60mm", Category = "结构件", Kind = "structure", SizeX = 3, SizeY = 1, SizeZ = 1, MassKg = 0.030, Rgba = "0.62 0.66 0.72 1" },
            new BlockDefinition { Type = "plate_100", Name = "铝底板 100×100", Category = "结构件", Kind = "structure", SizeX = 5, SizeY = 5, SizeZ = 1, MassKg = 0.270, Rgba = "0.52 0.58 0.64 1" },
            new BlockDefinition { Type = "ballast_500g", Name = "配重块 500g", Category = "结构件", Kind = "structure", SizeX = 2, SizeY = 2, SizeZ = 1, MassKg = 0.500, Rgba = "0.35 0.38 0.42 1" },
            new BlockDefinition { Type = "bracket_l", Name = "L型角码", Category = "结构件", Kind = "structure", SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.015, Rgba = "0.78 0.70 0.45 1" },

            // 驱动与关节
            new BlockDefinition { Type = "wheel_65", Name = "TT 电机 + 65mm 轮", Category = "驱动与关节", Kind = "wheel", SizeX = 3, SizeY = 1, SizeZ = 3, MassKg = 0.060, RadiusMeters = 0.0325, WidthMeters = 0.020, GearRatio = 48, AxisY = 1, Actuated = true, Terminals = new[] { "M+", "M-" }, Rgba = "0.18 0.20 0.24 1" },
            new BlockDefinition { Type = "wheel_90", Name = "775 电机 + 90mm 越野轮", Category = "驱动与关节", Kind = "wheel", SizeX = 4, SizeY = 2, SizeZ = 4, MassKg = 0.220, RadiusMeters = 0.045, WidthMeters = 0.036, GearRatio = 20, AxisY = 1, Actuated = true, Terminals = new[] { "M+", "M-" }, Rgba = "0.14 0.16 0.20 1" },
            new BlockDefinition { Type = "caster_wheel", Name = "万向从动轮 40mm", Category = "驱动与关节", Kind = "caster", SizeX = 2, SizeY = 2, SizeZ = 2, MassKg = 0.035, RadiusMeters = 0.020, WidthMeters = 0.016, AxisY = 1, Actuated = false, Rgba = "0.42 0.46 0.52 1" },
            new BlockDefinition { Type = "hinge_servo", Name = "MG996R 舵机铰链", Category = "驱动与关节", Kind = "hinge", SizeX = 2, SizeY = 1, SizeZ = 2, MassKg = 0.055, AxisY = 1, Actuated = true, Terminals = new[] { "VCC", "GND", "SIG" }, Rgba = "0.16 0.48 0.42 1" },
            new BlockDefinition { Type = "linear_actuator", Name = "电动推杆 60mm", Category = "驱动与关节", Kind = "linear", SizeX = 4, SizeY = 1, SizeZ = 1, MassKg = 0.140, AxisX = 1, Actuated = true, Terminals = new[] { "M+", "M-" }, Rgba = "0.30 0.52 0.68 1" },

            // 电气与控制
            new BlockDefinition { Type = "battery_3s", Name = "3S 18650 电池包 11.1V", Category = "电气与控制", Kind = "electrical", SizeX = 3, SizeY = 2, SizeZ = 1, MassKg = 0.150, Terminals = new[] { "+", "-" }, Rgba = "0.15 0.36 0.78 1" },
            new BlockDefinition { Type = "battery_2s", Name = "2S 18650 电池包 7.4V", Category = "电气与控制", Kind = "electrical", SizeX = 3, SizeY = 1, SizeZ = 1, MassKg = 0.100, Terminals = new[] { "+", "-" }, Rgba = "0.22 0.44 0.82 1" },
            new BlockDefinition { Type = "switch_toggle", Name = "拨动主开关", Category = "电气与控制", Kind = "electrical", SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.008, Terminals = new[] { "IN", "OUT" }, Rgba = "0.86 0.24 0.20 1" },
            new BlockDefinition { Type = "driver_tb6612", Name = "TB6612 双路驱动板", Category = "电气与控制", Kind = "electrical", SizeX = 2, SizeY = 2, SizeZ = 1, MassKg = 0.012, Terminals = new[] { "VM", "GND", "A1", "A2", "B1", "B2" }, Rgba = "0.12 0.50 0.32 1" },
            new BlockDefinition { Type = "mcu_board", Name = "嵌入式控制板", Category = "电气与控制", Kind = "electrical", SizeX = 3, SizeY = 2, SizeZ = 1, MassKg = 0.025, Terminals = new[] { "5V", "GND", "PWM1", "PWM2" }, Rgba = "0.10 0.42 0.36 1" },
            new BlockDefinition { Type = "sensor_imu", Name = "6轴姿态传感器 IMU", Category = "电气与控制", Kind = "electrical", SizeX = 1, SizeY = 1, SizeZ = 1, MassKg = 0.004, Terminals = new[] { "VCC", "GND" }, Rgba = "0.52 0.28 0.72 1" }
        }.ToDictionary(d => d.Type, StringComparer.OrdinalIgnoreCase);

        public static IEnumerable<BlockDefinition> All { get { return defs.Values; } }

        public static bool TryGet(string type, out BlockDefinition def)
        {
            def = null;
            return type != null && defs.TryGetValue(type, out def);
        }

        public static BlockDefinition Get(string type)
        {
            BlockDefinition d;
            if (!TryGet(type, out d)) throw new InvalidDataException("未知积木类型：" + type);
            return d;
        }
    }
}
