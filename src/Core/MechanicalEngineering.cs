using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    /// <summary>
    /// Standard engineering material definition (SI units).
    /// Used for mass scaling, friction estimation, and visual rendering hints.
    /// </summary>
    [DataContract]
    public sealed class MaterialDefinition
    {
        [DataMember(Name = "id", Order = 1)] public string Id { get; set; }
        [DataMember(Name = "name", Order = 2)] public string Name { get; set; }
        [DataMember(Name = "densityKgM3", Order = 3)] public double DensityKgM3 { get; set; }
        [DataMember(Name = "friction", Order = 4)] public double Friction { get; set; }
        [DataMember(Name = "restitution", Order = 5)] public double Restitution { get; set; }
        [DataMember(Name = "rgba", Order = 6)] public string Rgba { get; set; }
        [DataMember(Name = "materialHint", Order = 7)] public string MaterialHint { get; set; }
    }

    public static class MaterialCatalog
    {
        public const string Aluminum6061 = "alu_6061";
        public const string Steel45 = "steel_45";
        public const string RubberNbr = "rubber_nbr";
        public const string AbsPlastic = "abs_plastic";
        public const string BrassH62 = "brass_h62";
        public const string LipoPack = "lipo_pack";

        private static readonly Dictionary<string, MaterialDefinition> Items = new[]
        {
            new MaterialDefinition { Id = Aluminum6061, Name = "6061-T6 铝合金", DensityKgM3 = 2700, Friction = 0.45, Restitution = 0.15, Rgba = "0.66 0.70 0.75 1", MaterialHint = "brushed_metal" },
            new MaterialDefinition { Id = Steel45, Name = "45# 碳素结构钢", DensityKgM3 = 7850, Friction = 0.35, Restitution = 0.20, Rgba = "0.46 0.49 0.54 1", MaterialHint = "brushed_metal" },
            new MaterialDefinition { Id = RubberNbr, Name = "丁腈橡胶轮胎", DensityKgM3 = 1200, Friction = 1.00, Restitution = 0.08, Rgba = "0.16 0.18 0.22 1", MaterialHint = "rubber" },
            new MaterialDefinition { Id = AbsPlastic, Name = "工程 ABS 塑料", DensityKgM3 = 1050, Friction = 0.50, Restitution = 0.12, Rgba = "0.86 0.72 0.18 1", MaterialHint = "plastic_yellow" },
            new MaterialDefinition { Id = BrassH62, Name = "H62 黄铜", DensityKgM3 = 8430, Friction = 0.30, Restitution = 0.18, Rgba = "0.78 0.66 0.32 1", MaterialHint = "brushed_metal" },
            new MaterialDefinition { Id = LipoPack, Name = "锂电芯模组", DensityKgM3 = 2100, Friction = 0.55, Restitution = 0.05, Rgba = "0.15 0.36 0.78 1", MaterialHint = "battery_wrap" }
        }.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);

        public static IEnumerable<MaterialDefinition> All { get { return Items.Values; } }

        public static bool TryGet(string id, out MaterialDefinition mat)
        {
            mat = null;
            return !string.IsNullOrWhiteSpace(id) && Items.TryGetValue(id.Trim(), out mat);
        }

        public static MaterialDefinition GetOrDefault(string id, string fallbackId = Aluminum6061)
        {
            MaterialDefinition mat;
            if (TryGet(id, out mat)) return mat;
            if (TryGet(fallbackId, out mat)) return mat;
            return Items[Aluminum6061];
        }
    }

    /// <summary>
    /// Standard mechanical connection port on a part (mounting face, bolt hole, shaft, bore, gear pitch, rail carriage, spring end).
    /// Coordinates are in SI meters relative to the unrotated part AABB center.
    /// </summary>
    [DataContract]
    public sealed class MechanicalPort
    {
        public const string FaceMount = "face_mount";
        public const string ShaftMale = "shaft_male";
        public const string BoreFemale = "bore_female";
        public const string GearMesh = "gear_mesh";
        public const string RailCarriage = "rail_carriage";
        public const string SpringEnd = "spring_end";
        public const string BoltHole = "bolt_hole";

        [DataMember(Name = "name", Order = 1)] public string Name { get; set; }
        [DataMember(Name = "kind", Order = 2)] public string Kind { get; set; }
        [DataMember(Name = "offsetMeters", Order = 3)] public double[] OffsetMeters { get; set; }
        [DataMember(Name = "axis", Order = 4)] public int[] Axis { get; set; }
        [DataMember(Name = "nominalDiameterMeters", EmitDefaultValue = false, Order = 5)] public double NominalDiameterMeters { get; set; }
    }

    /// <summary>
    /// Explicit mechanical constraint between two part instances (or between a part and world).
    /// Supports fixed, revolute, prismatic, gear, spring_damper, and universal constraints.
    /// </summary>
    [DataContract]
    public sealed class BlockConstraint
    {
        public const string Fixed = "fixed";
        public const string Revolute = "revolute";
        public const string Prismatic = "prismatic";
        public const string Gear = "gear";
        public const string SpringDamper = "spring_damper";
        public const string Universal = "universal";

        public static readonly string[] ValidKinds = { Fixed, Revolute, Prismatic, Gear, SpringDamper, Universal };

        [DataMember(Name = "id", Order = 1)] public string Id { get; set; }
        [DataMember(Name = "name", EmitDefaultValue = false, Order = 2)] public string Name { get; set; }
        [DataMember(Name = "kind", Order = 3)] public string Kind { get; set; }
        [DataMember(Name = "parentBlockId", Order = 4)] public string ParentBlockId { get; set; }
        [DataMember(Name = "childBlockId", Order = 5)] public string ChildBlockId { get; set; }
        [DataMember(Name = "parentPort", EmitDefaultValue = false, Order = 6)] public string ParentPort { get; set; }
        [DataMember(Name = "childPort", EmitDefaultValue = false, Order = 7)] public string ChildPort { get; set; }
        [DataMember(Name = "axisX", EmitDefaultValue = false, Order = 8)] public double AxisX { get; set; }
        [DataMember(Name = "axisY", EmitDefaultValue = false, Order = 9)] public double AxisY { get; set; }
        [DataMember(Name = "axisZ", EmitDefaultValue = false, Order = 10)] public double AxisZ { get; set; }
        [DataMember(Name = "hasLimits", EmitDefaultValue = false, Order = 11)] public bool HasLimits { get; set; }
        [DataMember(Name = "lowerLimit", EmitDefaultValue = false, Order = 12)] public double LowerLimit { get; set; }
        [DataMember(Name = "upperLimit", EmitDefaultValue = false, Order = 13)] public double UpperLimit { get; set; }
        [DataMember(Name = "damping", EmitDefaultValue = false, Order = 14)] public double Damping { get; set; }
        [DataMember(Name = "stiffness", EmitDefaultValue = false, Order = 15)] public double Stiffness { get; set; }
        [DataMember(Name = "frictionLoss", EmitDefaultValue = false, Order = 16)] public double FrictionLoss { get; set; }
        [DataMember(Name = "gearRatio", EmitDefaultValue = false, Order = 17)] public double GearRatio { get; set; }
        [DataMember(Name = "autoGenerated", EmitDefaultValue = false, Order = 18)] public bool AutoGenerated { get; set; }
        [DataMember(Name = "disabled", EmitDefaultValue = false, Order = 19)] public bool Disabled { get; set; }

        [IgnoreDataMember]
        public bool Enabled
        {
            get { return !Disabled; }
            set { Disabled = !value; }
        }

        public void Validate(Func<string, BlockInstance> findBlock)
        {
            Guid g;
            if (!Guid.TryParse(Id, out g))
                throw new InvalidDataException("机械约束 ID 无效。");
            var k = (Kind ?? "").Trim().ToLowerInvariant();
            if (!ValidKinds.Contains(k))
                throw new InvalidDataException("不支持的机械约束类型：" + Kind);
            if (string.IsNullOrWhiteSpace(ParentBlockId) || string.IsNullOrWhiteSpace(ChildBlockId) ||
                string.Equals(ParentBlockId, ChildBlockId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("机械约束必须连接两个不同的零件实例。");
            if (findBlock(ParentBlockId) == null || findBlock(ChildBlockId) == null)
                throw new InvalidDataException("机械约束引用了不存在的零件实例。");
            if (!Circuit.Finite(AxisX) || !Circuit.Finite(AxisY) || !Circuit.Finite(AxisZ))
                throw new InvalidDataException("机械约束轴线向量包含无效数值。");
            if ((k == Revolute || k == Prismatic) &&
                (Math.Abs(AxisX) + Math.Abs(AxisY) + Math.Abs(AxisZ)) <= 1e-9)
                throw new InvalidDataException("转动副或移动副的局部轴向量不能为零向量。");
            if (HasLimits && (!Circuit.Finite(LowerLimit) || !Circuit.Finite(UpperLimit) || LowerLimit > UpperLimit))
                throw new InvalidDataException("机械约束上下限无效。");
            if (!Circuit.Finite(Damping) || Damping < 0 || !Circuit.Finite(Stiffness) || Stiffness < 0 ||
                !Circuit.Finite(FrictionLoss) || FrictionLoss < 0)
                throw new InvalidDataException("机械约束阻尼、刚度或摩擦损耗不能为负。");
        }
    }

    /// <summary>
    /// Automatically detected candidate mate between two adjacent/coaxial part ports.
    /// </summary>
    [DataContract]
    public sealed class MateCandidate
    {
        [DataMember(Name = "parentBlockId", Order = 1)] public string ParentBlockId { get; set; }
        [DataMember(Name = "childBlockId", Order = 2)] public string ChildBlockId { get; set; }
        [DataMember(Name = "parentPort", Order = 3)] public string ParentPort { get; set; }
        [DataMember(Name = "childPort", Order = 4)] public string ChildPort { get; set; }
        [DataMember(Name = "suggestedKind", Order = 5)] public string SuggestedKind { get; set; }
        [DataMember(Name = "axis", Order = 6)] public double[] Axis { get; set; }
        [DataMember(Name = "alignmentScore", Order = 7)] public double AlignmentScore { get; set; }
        [DataMember(Name = "reason", Order = 8)] public string Reason { get; set; }
    }

    /// <summary>
    /// Principal moments of inertia (kg*m^2) and effective physical properties of a block instance.
    /// </summary>
    [DataContract]
    public sealed class PartPhysicalProperties
    {
        [DataMember(Name = "massKg", Order = 1)] public double MassKg { get; set; }
        [DataMember(Name = "ixx", Order = 2)] public double Ixx { get; set; }
        [DataMember(Name = "iyy", Order = 3)] public double Iyy { get; set; }
        [DataMember(Name = "izz", Order = 4)] public double Izz { get; set; }
        [DataMember(Name = "materialId", Order = 5)] public string MaterialId { get; set; }
        [DataMember(Name = "friction", Order = 6)] public double Friction { get; set; }
    }

    /// <summary>
    /// Computes real SI mass, principal inertia tensors, and effective electrical/mechanical parameters
    /// taking per-instance parametric overrides and material properties into account.
    /// </summary>
    public static class MechanicalPhysicsCalculator
    {
        public static double GetParam(BlockInstance inst, string key, double defaultValue)
        {
            if (inst == null || inst.Params == null || string.IsNullOrWhiteSpace(key))
                return defaultValue;
            double v;
            if (inst.Params.TryGetValue(key, out v) && Circuit.Finite(v))
                return v;
            foreach (var kv in inst.Params)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase) && Circuit.Finite(kv.Value))
                    return kv.Value;
            }
            return defaultValue;
        }

        public static PartPhysicalProperties ComputeProperties(BlockInstance inst, double gridMeters = BlockAssembly.DefaultGrid)
        {
            var def = BlockCatalog.Get(inst.Type);
            var g = gridMeters > 0 ? gridMeters : BlockAssembly.DefaultGrid;
            var defaultMat = MaterialCatalog.GetOrDefault(def.DefaultMaterialId);
            var mat = MaterialCatalog.GetOrDefault(inst.MaterialId, def.DefaultMaterialId);

            var baseMass = def.MassKg;
            if (!string.IsNullOrWhiteSpace(inst.MaterialId) &&
                !string.Equals(mat.Id, defaultMat.Id, StringComparison.OrdinalIgnoreCase) &&
                defaultMat.DensityKgM3 > 0)
            {
                baseMass = def.MassKg * (mat.DensityKgM3 / defaultMat.DensityKgM3);
            }
            var mass = Math.Max(1e-4, GetParam(inst, "massKg", baseMass));
            var friction = Math.Max(0.05, GetParam(inst, "friction", mat.Friction));

            var sz = BlockAssembly.EffectiveSize(inst);
            var lx = Math.Max(0.005, GetParam(inst, "lengthM", sz[0] * g));
            var ly = Math.Max(0.005, GetParam(inst, "widthM", sz[1] * g));
            var lz = Math.Max(0.005, GetParam(inst, "heightM", sz[2] * g));

            double ixx, iyy, izz;
            if (def.Kind == "wheel" || def.Kind == "gear" || def.Kind == "shaft" || def.Kind == "bearing")
            {
                var r = Math.Max(0.003, GetParam(inst, "radiusM", def.RadiusMeters > 0 ? def.RadiusMeters : 0.015));
                var w = Math.Max(0.004, GetParam(inst, "widthM", def.WidthMeters > 0 ? def.WidthMeters : 0.020));
                var rIn = def.Kind == "bearing" ? r * 0.45 : 0.0;
                var iAxial = 0.5 * mass * (r * r + rIn * rIn);
                var iRadial = (1.0 / 12.0) * mass * (3.0 * (r * r + rIn * rIn) + w * w);

                var axis = BlockOrientation.RotateVector(inst.Orient, def.AxisX, def.AxisY, def.AxisZ);
                if (Math.Abs(axis[0]) == 1) { ixx = iAxial; iyy = iRadial; izz = iRadial; }
                else if (Math.Abs(axis[1]) == 1) { ixx = iRadial; iyy = iAxial; izz = iRadial; }
                else { ixx = iRadial; iyy = iRadial; izz = iAxial; }
            }
            else if (def.Kind == "caster")
            {
                var r = Math.Max(0.005, GetParam(inst, "radiusM", def.RadiusMeters > 0 ? def.RadiusMeters : 0.020));
                var iSphere = 0.4 * mass * r * r;
                ixx = iSphere; iyy = iSphere; izz = iSphere;
            }
            else
            {
                ixx = (1.0 / 12.0) * mass * (ly * ly + lz * lz);
                iyy = (1.0 / 12.0) * mass * (lx * lx + lz * lz);
                izz = (1.0 / 12.0) * mass * (lx * lx + ly * ly);
            }

            return new PartPhysicalProperties
            {
                MassKg = mass,
                Ixx = Math.Max(1e-7, ixx),
                Iyy = Math.Max(1e-7, iyy),
                Izz = Math.Max(1e-7, izz),
                MaterialId = mat.Id,
                Friction = friction
            };
        }

        public static void ResolveBatteryParams(BlockAssembly assembly, out double voltageV, out double internalResistanceOhm)
        {
            voltageV = 0.0;
            internalResistanceOhm = 0.30;
            if (assembly == null || assembly.Instances == null) return;
            var bat = assembly.Instances.FirstOrDefault(b => b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase));
            if (bat == null) return;
            var is3s = string.Equals(bat.Type, "battery_3s", StringComparison.OrdinalIgnoreCase);
            var defV = is3s ? 11.1 : 7.4;
            var defR = is3s ? 0.30 : 0.25;
            voltageV = Math.Max(0.0, GetParam(bat, "voltageV", defV));
            internalResistanceOhm = Math.Max(0.01, GetParam(bat, "internalResistanceOhm", defR));
        }

        public static void ResolveMotorParams(BlockInstance inst, out double ra, out double keMotor, out double ktMotor,
            out double gearRatio, out double efficiency, out double loadTorqueNm, out double maxTorqueNm)
        {
            var type = inst != null ? (inst.Type ?? "") : "";
            var is775 = string.Equals(type, "wheel_90", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(type, "dc_motor_775", StringComparison.OrdinalIgnoreCase);
            var defRa = is775 ? 1.8 : 5.2;
            var defGear = is775 ? 20.0 : 48.0;
            var defKe = is775 ? 0.012 : 0.008;
            var defKt = is775 ? 0.012 : 0.008;
            var defEff = 0.85;
            var defMaxNm = is775 ? 0.55 : 0.16;
            if (type == "bench_motor")
            {
                defRa = MotorModel.WindingResistance;
                defKe = defKt = MotorModel.TorqueConstant;
                defEff = defGear = 1;
            }

            ra = Math.Max(0.1, GetParam(inst, "armatureResistanceOhm", defRa));
            gearRatio = Math.Max(1.0, GetParam(inst, "gearRatio", defGear));
            keMotor = Math.Max(1e-4, GetParam(inst, "ke", defKe));
            ktMotor = Math.Max(1e-4, GetParam(inst, "kt", defKt));
            efficiency = Math.Max(0.1, Math.Min(1.0, GetParam(inst, "efficiency", defEff)));
            loadTorqueNm = Math.Max(0.0, GetParam(inst, "loadTorqueNm", 0.0));
            maxTorqueNm = Math.Max(0.05, GetParam(inst, "maxTorqueNm", defMaxNm));
        }
    }

    /// <summary>
    /// Detects compatible mechanical interfaces (coaxial shafts/bores, mounting faces, gear meshes, rails)
    /// and auto-generates explicit BlockConstraint entries.
    /// </summary>
    public static class AssemblyMateEngine
    {
        public static List<MateCandidate> DetectCandidateMates(BlockAssembly assembly)
        {
            var results = new List<MateCandidate>();
            if (assembly == null || assembly.Instances == null || assembly.Instances.Count < 2)
                return results;

            var g = assembly.GridMeters > 0 ? assembly.GridMeters : BlockAssembly.DefaultGrid;
            var list = assembly.Instances;
            for (var i = 0; i < list.Count; i++)
            {
                for (var j = i + 1; j < list.Count; j++)
                {
                    var a = list[i];
                    var b = list[j];
                    if (!BlockAssembly.Touches(a, b)) continue;

                    var da = BlockCatalog.Get(a.Type);
                    var db = BlockCatalog.Get(b.Type);
                    var mate = InferMate(a, da, b, db, g);
                    if (mate != null) results.Add(mate);
                }
            }
            return results;
        }

        private static MateCandidate InferMate(BlockInstance a, BlockDefinition da, BlockInstance b, BlockDefinition db, double g)
        {
            var axA = BlockOrientation.RotateVector(a.Orient, da.AxisX, da.AxisY, da.AxisZ);
            var axB = BlockOrientation.RotateVector(b.Orient, db.AxisX, db.AxisY, db.AxisZ);

            // 1. Gear-to-gear mesh
            if (da.Kind == "gear" && db.Kind == "gear")
            {
                var dot = Math.Abs(axA[0] * axB[0] + axA[1] * axB[1] + axA[2] * axB[2]);
                if (dot > 0.9)
                {
                    return new MateCandidate
                    {
                        ParentBlockId = a.Id,
                        ChildBlockId = b.Id,
                        ParentPort = "gear_teeth",
                        ChildPort = "gear_teeth",
                        SuggestedKind = BlockConstraint.Gear,
                        Axis = new double[] { axA[0], axA[1], axA[2] },
                        AlignmentScore = 0.98,
                        Reason = "检测到平行轴直齿轮啮合接口，建议建立齿轮传动约束。"
                    };
                }
            }

            // 2. Coaxial shaft / bearing / motor / independent wheel
            var aRotary = da.Kind == "wheel" || da.Kind == "bearing" || da.Kind == "shaft" || da.Kind == "motor";
            var bRotary = db.Kind == "wheel" || db.Kind == "bearing" || db.Kind == "shaft" || db.Kind == "motor";
            if (aRotary && bRotary)
            {
                var dot = Math.Abs(axA[0] * axB[0] + axA[1] * axB[1] + axA[2] * axB[2]);
                if (dot > 0.9)
                {
                    var isRevolute = da.Kind == "bearing" || db.Kind == "bearing" || da.Kind == "wheel" || db.Kind == "wheel";
                    var parent = (da.Kind == "motor" || da.Kind == "bearing" || da.Kind == "shaft") ? a : b;
                    var child = parent == a ? b : a;
                    var axis = parent == a ? axA : axB;
                    return new MateCandidate
                    {
                        ParentBlockId = parent.Id,
                        ChildBlockId = child.Id,
                        ParentPort = "shaft_out",
                        ChildPort = "bore_center",
                        SuggestedKind = isRevolute ? BlockConstraint.Revolute : BlockConstraint.Fixed,
                        Axis = new double[] { axis[0], axis[1], axis[2] },
                        AlignmentScore = 0.99,
                        Reason = "检测到同轴孔/轴配合，自动对齐旋转轴线。"
                    };
                }
            }

            // 3. Structural <-> Wheel / Bearing / Hinge / Linear / Spring / Rail
            if (da.IsArticulated ^ db.IsArticulated)
            {
                var parent = da.IsArticulated ? b : a;
                var child = da.IsArticulated ? a : b;
                var dc = da.IsArticulated ? da : db;
                var axis = BlockOrientation.RotateVector(child.Orient, dc.AxisX, dc.AxisY, dc.AxisZ);
                var kind = BlockConstraint.Revolute;
                if (dc.Kind == "linear" || dc.Kind == "rail") kind = BlockConstraint.Prismatic;
                else if (dc.Kind == "spring") kind = BlockConstraint.SpringDamper;
                else if (dc.Kind == "caster") kind = BlockConstraint.Universal;
                return new MateCandidate
                {
                    ParentBlockId = parent.Id,
                    ChildBlockId = child.Id,
                    ParentPort = "face_mount",
                    ChildPort = dc.Kind == "wheel" ? "bore_center" : "mount_base",
                    SuggestedKind = kind,
                    Axis = new double[] { axis[0], axis[1], axis[2] },
                    AlignmentScore = 0.95,
                    Reason = "检测到结构件与运动副零件贴合，建议建立 " + kind + " 约束。"
                };
            }

            // 4. Default structural face mount
            return new MateCandidate
            {
                ParentBlockId = a.Id,
                ChildBlockId = b.Id,
                ParentPort = "face_mount",
                ChildPort = "face_mount",
                SuggestedKind = BlockConstraint.Fixed,
                Axis = new double[] { 0, 0, 1 },
                AlignmentScore = 0.90,
                Reason = "检测到相邻结构件贴合面，建立固定副。"
            };
        }

        public static int AutoGenerateConstraints(BlockAssembly assembly)
        {
            if (assembly == null) return 0;
            if (assembly.Constraints == null) assembly.Constraints = new List<BlockConstraint>();
            var candidates = DetectCandidateMates(assembly);
            var added = 0;
            foreach (var c in candidates)
            {
                // Skip structural-to-structural fixed noise unless needed; always record kinematic joints & rotary chains
                if (c.SuggestedKind == BlockConstraint.Fixed && c.AlignmentScore < 0.95)
                    continue;
                var exists = assembly.Constraints.Any(x =>
                    (string.Equals(x.ParentBlockId, c.ParentBlockId, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(x.ChildBlockId, c.ChildBlockId, StringComparison.OrdinalIgnoreCase)) ||
                    (string.Equals(x.ParentBlockId, c.ChildBlockId, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(x.ChildBlockId, c.ParentBlockId, StringComparison.OrdinalIgnoreCase)));
                if (exists) continue;
                var childDef = BlockCatalog.Get(assembly.Instances.First(b => b.Id == c.ChildBlockId).Type);
                var cst = new BlockConstraint
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = childDef.Name + " (" + c.SuggestedKind + ")",
                    Kind = c.SuggestedKind,
                    ParentBlockId = c.ParentBlockId,
                    ChildBlockId = c.ChildBlockId,
                    ParentPort = c.ParentPort,
                    ChildPort = c.ChildPort,
                    AxisX = c.Axis != null && c.Axis.Length == 3 ? c.Axis[0] : 0,
                    AxisY = c.Axis != null && c.Axis.Length == 3 ? c.Axis[1] : 1,
                    AxisZ = c.Axis != null && c.Axis.Length == 3 ? c.Axis[2] : 0,
                    Damping = c.SuggestedKind == BlockConstraint.SpringDamper ? 2.5 : 0.015,
                    Stiffness = c.SuggestedKind == BlockConstraint.SpringDamper ? 180.0 : 0.0,
                    GearRatio = c.SuggestedKind == BlockConstraint.Gear ? 1.0 : 0.0,
                    AutoGenerated = true
                };
                assembly.Constraints.Add(cst);
                added++;
            }
            return added;
        }
    }

    /// <summary>
    /// Plugin extension contract for external physics engines (e.g., MuJoCo, Bullet, Chrono, ODE).
    /// </summary>
    public interface IPhysicsEngine
    {
        string Id { get; }
        string DisplayName { get; }
        bool IsAvailable { get; }
        string VersionString { get; }
        BlockSimulationReport RunCoupledScenario(BlockAssembly assembly, double durationSeconds,
            double throttle = 1.0, double steer = 0.0, bool powerOn = true, string csvOutputPath = null);
    }

    /// <summary>
    /// Plugin extension contract for external mechanical part catalogs and CAD mesh providers.
    /// </summary>
    public interface IMechanicalPartProvider
    {
        string ProviderId { get; }
        IEnumerable<BlockDefinition> GetDefinitions();
    }

    [DataContract]
    public sealed class ActuatorBranchReading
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
        [DataMember(Name = "busVolts", Order = 13)] public double BusVolts { get; set; }
        [DataMember(Name = "armatureCurrentAmps", Order = 14)] public double ArmatureCurrentAmps { get; set; }
        [DataMember(Name = "supplyCurrentAmps", Order = 15)] public double SupplyCurrentAmps { get; set; }
        [DataMember(Name = "activeTorqueNm", Order = 16)] public double ActiveTorqueNm { get; set; }
        [DataMember(Name = "brakingTorqueNm", Order = 17)] public double BrakingTorqueNm { get; set; }
        [DataMember(Name = "netTorqueNm", Order = 18)] public double NetTorqueNm { get; set; }
        [DataMember(Name = "wheelRadPerSec", Order = 19)] public double WheelRadPerSec { get; set; }
        [DataMember(Name = "reason", EmitDefaultValue = false, Order = 20)] public string Reason { get; set; }
    }

    [DataContract]
    public sealed class DomainBusReading
    {
        [DataMember(Name = "domainId", Order = 1)] public int DomainId { get; set; }
        [DataMember(Name = "sourceBlockId", EmitDefaultValue = false, Order = 2)] public string SourceBlockId { get; set; }
        [DataMember(Name = "assemblyBodyName", EmitDefaultValue = false, Order = 3)] public string AssemblyBodyName { get; set; }
        [DataMember(Name = "openCircuitVoltageV", Order = 4)] public double OpenCircuitVoltageV { get; set; }
        [DataMember(Name = "internalResistanceOhm", Order = 5)] public double InternalResistanceOhm { get; set; }
        [DataMember(Name = "busVolts", Order = 6)] public double BusVolts { get; set; }
        [DataMember(Name = "totalCurrentAmps", Order = 7)] public double TotalCurrentAmps { get; set; }
        [DataMember(Name = "suppliedPowerWatts", Order = 8)] public double SuppliedPowerWatts { get; set; }
        [DataMember(Name = "powerOn", Order = 9)] public bool PowerOn { get; set; }
        [DataMember(Name = "overcurrentTripped", Order = 10)] public bool OvercurrentTripped { get; set; }
        [DataMember(Name = "status", Order = 11)] public string Status { get; set; }
    }

    [DataContract]
    public sealed class SensorLiveReading
    {
        [DataMember(Name = "blockId", Order = 1)] public string BlockId { get; set; }
        [DataMember(Name = "blockType", Order = 2)] public string BlockType { get; set; }
        [DataMember(Name = "label", EmitDefaultValue = false, Order = 3)] public string Label { get; set; }
        [DataMember(Name = "triggered", Order = 4)] public bool Triggered { get; set; }
        [DataMember(Name = "measuredValue", Order = 5)] public double MeasuredValue { get; set; }
        [DataMember(Name = "unit", Order = 6)] public string Unit { get; set; }
        [DataMember(Name = "outputVolts", Order = 7)] public double OutputVolts { get; set; }
    }

    public sealed class CouplingStepContext
    {
        public IDictionary<string, double> ControlChannels { get; set; }
        public IDictionary<string, bool> DomainPowerOverrides { get; set; }
        public IDictionary<string, double> BranchCommandOverrides { get; set; }
        public IDictionary<string, bool> DynamicBranchCutoffs { get; set; }
        public IDictionary<string, int> DynamicPolarityOverrides { get; set; }
        public IDictionary<string, bool> DynamicActiveBrake { get; set; }
        public IDictionary<string, double> DynamicExtraSeriesResistanceOhm { get; set; }
        public IDictionary<string, double> StepperTargetAnglesRad { get; set; }
        public HashSet<string> TrippedFuseBlockIds { get; set; }
        public double StepDtSeconds { get; set; }

        public CouplingStepContext()
        {
            StepDtSeconds = 0.002;
        }
    }

    /// <summary>
    /// Bidirectional electromechanical coupling contract between electrical solver and mechanical physics engine.
    /// </summary>
    public interface IElectromechanicalCoupler
    {
        string Name { get; }
        void StepCoupling(BlockAssembly assembly, CompiledMachinePlan plan, double throttle, double steer, bool powerOn,
            double[] qvel, double[] ctrlOut, out double busVolts, out double totalCurrentAmps,
            out double totalTorqueNm, out double electricalPowerWatts, out double mechanicalPowerWatts, out double meanWheelRadPerSec);
    }

    public interface IDetailedElectromechanicalCoupler : IElectromechanicalCoupler
    {
        void StepCouplingDetailed(BlockAssembly assembly, CompiledMachinePlan plan, double throttle, double steer, bool powerOn,
            double[] qvel, double[] ctrlOut, out double busVolts, out double totalCurrentAmps,
            out double totalTorqueNm, out double electricalPowerWatts, out double mechanicalPowerWatts,
            out double meanWheelRadPerSec, out ActuatorBranchReading[] branchReadings, out PowerTopologyReport topology);
    }

    public interface IContextElectromechanicalCoupler : IDetailedElectromechanicalCoupler
    {
        void StepCouplingWithContext(BlockAssembly assembly, CompiledMachinePlan plan, double throttle, double steer, bool powerOn,
            CouplingStepContext context, double[] qvel, double[] ctrlOut, out double busVolts, out double totalCurrentAmps,
            out double totalTorqueNm, out double electricalPowerWatts, out double mechanicalPowerWatts,
            out double meanWheelRadPerSec, out ActuatorBranchReading[] branchReadings, out DomainBusReading[] domainReadings,
            out PowerTopologyReport topology);
    }

    /// <summary>
    /// Built-in lumped DC bus + back-EMF electromechanical coupler honoring per-instance battery &amp; motor parameters,
    /// multi-assembly independent electrical domains, custom control channels, and dynamic power/protection feedback.
    /// </summary>
    public sealed class LumpedBusCoupler : IContextElectromechanicalCoupler
    {
        public string Name { get { return "lumped-dc-bus"; } }

        public void StepCoupling(BlockAssembly assembly, CompiledMachinePlan plan, double throttle, double steer, bool powerOn,
            double[] qvel, double[] ctrlOut, out double busVolts, out double totalCurrentAmps,
            out double totalTorqueNm, out double electricalPowerWatts, out double mechanicalPowerWatts, out double meanWheelRadPerSec)
        {
            ActuatorBranchReading[] readings;
            DomainBusReading[] domains;
            PowerTopologyReport topo;
            StepCouplingWithContext(assembly, plan, throttle, steer, powerOn, null, qvel, ctrlOut,
                out busVolts, out totalCurrentAmps, out totalTorqueNm, out electricalPowerWatts, out mechanicalPowerWatts,
                out meanWheelRadPerSec, out readings, out domains, out topo);
        }

        public void StepCouplingDetailed(BlockAssembly assembly, CompiledMachinePlan plan, double throttle, double steer, bool powerOn,
            double[] qvel, double[] ctrlOut, out double busVolts, out double totalCurrentAmps,
            out double totalTorqueNm, out double electricalPowerWatts, out double mechanicalPowerWatts,
            out double meanWheelRadPerSec, out ActuatorBranchReading[] branchReadings, out PowerTopologyReport topology)
        {
            DomainBusReading[] domains;
            StepCouplingWithContext(assembly, plan, throttle, steer, powerOn, null, qvel, ctrlOut,
                out busVolts, out totalCurrentAmps, out totalTorqueNm, out electricalPowerWatts, out mechanicalPowerWatts,
                out meanWheelRadPerSec, out branchReadings, out domains, out topology);
        }

        public void StepCouplingWithContext(BlockAssembly assembly, CompiledMachinePlan plan, double throttle, double steer, bool powerOn,
            CouplingStepContext context, double[] qvel, double[] ctrlOut, out double busVolts, out double totalCurrentAmps,
            out double totalTorqueNm, out double electricalPowerWatts, out double mechanicalPowerWatts,
            out double meanWheelRadPerSec, out ActuatorBranchReading[] branchReadings, out DomainBusReading[] domainReadings,
            out PowerTopologyReport topology)
        {
            busVolts = 0;
            totalCurrentAmps = 0;
            totalTorqueNm = 0;
            electricalPowerWatts = 0;
            mechanicalPowerWatts = 0;
            meanWheelRadPerSec = 0;
            branchReadings = new ActuatorBranchReading[0];
            domainReadings = new DomainBusReading[0];
            topology = null;

            var nu = ctrlOut != null ? ctrlOut.Length : 0;
            for (var i = 0; i < nu; i++) ctrlOut[i] = 0;
            if (nu <= 0 || plan == null || plan.Actuators == null || assembly == null) return;

            // Topology is cached on the plan and only rebuilt when wires, parts, params or power state change.
            var topo = plan.GetOrUpdateTopology(assembly, powerOn);
            topology = topo;
            var prm = plan.GetOrUpdateActuatorParams(assembly, topo.TopologyStamp);

            var channels = context != null ? context.ControlChannels : null;
            var domPowerOverrides = context != null ? context.DomainPowerOverrides : null;
            var cmdOverrides = context != null ? context.BranchCommandOverrides : null;
            var dynamicCutoffs = context != null ? context.DynamicBranchCutoffs : null;
            var dynPolOverrides = context != null ? context.DynamicPolarityOverrides : null;
            var dynBrake = context != null ? context.DynamicActiveBrake : null;
            var dynExtraR = context != null ? context.DynamicExtraSeriesResistanceOhm : null;

            var nv = qvel != null ? qvel.Length : 0;
            var count = plan.Actuators.Count;
            var uCmds = new double[count];
            var uEffs = new double[count];
            var omegas = new double[count];
            var raEffs = new double[count];
            var dynOpen = new bool[count];
            var dynBrakeActive = new bool[count];
            var branches = new MotorBranchTopology[count];
            branchReadings = new ActuatorBranchReading[count];

            // Resolve per-domain power enablement (independent assembly circuits can be powered on/off separately).
            var domainEnabled = new Dictionary<int, bool>();
            var domainBodyName = new Dictionary<int, string>();
            if (plan.Bodies != null)
            {
                foreach (var body in plan.Bodies)
                {
                    if (body == null || body.Blocks == null) continue;
                    foreach (var blk in body.Blocks)
                    {
                        if (blk == null) continue;
                        foreach (var d in topo.Domains)
                        {
                            if (string.Equals(d.SourceBlockId, blk.Id, StringComparison.OrdinalIgnoreCase))
                                domainBodyName[d.DomainId] = body.BodyName;
                        }
                    }
                }
            }
            foreach (var d in topo.Domains)
            {
                var enabled = d.Status == PowerConnectionStatus.Closed;
                if (enabled && domPowerOverrides != null)
                {
                    bool ov;
                    if (!string.IsNullOrEmpty(d.SourceBlockId) && domPowerOverrides.TryGetValue(d.SourceBlockId, out ov))
                        enabled = ov;
                    else
                    {
                        var pCh = DriveController.PowerChannelFor(assembly, d.SourceBlockId);
                        if (!string.IsNullOrEmpty(pCh) && domPowerOverrides.TryGetValue(pCh, out ov))
                            enabled = ov;
                        else
                        {
                            string bName;
                            if (domainBodyName.TryGetValue(d.DomainId, out bName) && !string.IsNullOrEmpty(bName) &&
                                domPowerOverrides.TryGetValue(bName, out ov))
                                enabled = ov;
                        }
                    }
                }
                domainEnabled[d.DomainId] = enabled;
            }

            // Per independent supply domain: track active domains and Norton accumulation for shared bus voltage.
            var domNum = new Dictionary<int, double>();
            var domDen = new Dictionary<int, double>();
            var domHasActuator = new Dictionary<int, bool>();
            foreach (var d in topo.Domains)
            {
                if (!domainEnabled[d.DomainId]) continue;
                // An ideal supply fixes the bus voltage. Do not approximate it by a small resistor.
                domNum[d.DomainId] = d.InternalResistanceOhm > 0 ? d.OpenCircuitVoltageV / d.InternalResistanceOhm : 0;
                domDen[d.DomainId] = (d.InternalResistanceOhm > 0 ? 1.0 / d.InternalResistanceOhm : 0) + d.ShuntConductanceSiemens;
                domHasActuator[d.DomainId] = false;
            }

            double omegaSum = 0;
            int wheelCount = 0;
            for (var idx = 0; idx < count; idx++)
            {
                var act = plan.Actuators[idx];
                var elecId = !string.IsNullOrEmpty(act.ElectricalBlockId) ? act.ElectricalBlockId : act.BlockId;
                var branch = topo.GetBranch(elecId);
                branches[idx] = branch;
                var p = prm[idx];
                double extraR = 0.0;
                if (dynExtraR != null)
                {
                    double er;
                    if (dynExtraR.TryGetValue(elecId, out er) || dynExtraR.TryGetValue(act.BlockId, out er))
                        extraR = Math.Max(0.0, er);
                }
                raEffs[idx] = p.Ra + (branch != null ? branch.SeriesResistanceOhm : 0.0) + extraR;

                if (act.Index < 0 || act.Index >= nu) continue;

                var omega = (act.DofIndex >= 0 && act.DofIndex < nv) ? qvel[act.DofIndex] : 0.0;
                omegas[idx] = omega;
                if (act.Kind == "wheel")
                {
                    omegaSum += Math.Abs(omega);
                    wheelCount++;
                }

                bool cut = false;
                if (dynamicCutoffs != null)
                {
                    bool cFlag;
                    if ((dynamicCutoffs.TryGetValue(elecId, out cFlag) && cFlag) ||
                        (dynamicCutoffs.TryGetValue(act.BlockId, out cFlag) && cFlag))
                        cut = true;
                }
                bool brk = false;
                if (dynBrake != null)
                {
                    bool bFlag;
                    if ((dynBrake.TryGetValue(elecId, out bFlag) && bFlag) ||
                        (dynBrake.TryGetValue(act.BlockId, out bFlag) && bFlag))
                        brk = true;
                }
                dynOpen[idx] = cut;
                dynBrakeActive[idx] = brk;

                if (cut || brk || act.PowerStatus != PowerConnectionStatus.Closed || !domNum.ContainsKey(act.PowerDomainId))
                    continue;

                domHasActuator[act.PowerDomainId] = true;
                double uCmd;
                if (cmdOverrides != null && (cmdOverrides.TryGetValue(elecId, out uCmd) || cmdOverrides.TryGetValue(act.BlockId, out uCmd)))
                    uCmd = Clamp(uCmd, -1.0, 1.0);
                else
                    uCmd = act.Demand(throttle, steer, channels);
                uCmds[idx] = uCmd;
                var pol = act.PowerPolarity == 0 ? 1 : act.PowerPolarity;
                if (dynPolOverrides != null)
                {
                    int ovPol;
                    if (dynPolOverrides.TryGetValue(elecId, out ovPol) || dynPolOverrides.TryGetValue(act.BlockId, out ovPol))
                        pol *= (ovPol == 0 ? 1 : Math.Sign(ovPol));
                }
                var uEff = uCmd * pol;
                uEffs[idx] = uEff;

                if (act.Kind == "wheel")
                {
                    domNum[act.PowerDomainId] += (uEff * p.KeEff * omega) / raEffs[idx];
                    domDen[act.PowerDomainId] += (uEff * uEff) / raEffs[idx];
                }
                else if (act.Kind == "linear")
                {
                    domDen[act.PowerDomainId] += (uEff * uEff) / raEffs[idx];
                }
            }

            var domV = new Dictionary<int, double>();
            var domI = new Dictionary<int, double>();
            var domW = new Dictionary<int, double>();
            double activeDomainVSum = 0;
            int activeDomainCount = 0;
            foreach (var d in topo.Domains)
            {
                bool hasAct;
                if (!domNum.ContainsKey(d.DomainId)) continue;
                var v = d.InternalResistanceOhm > 0 && domDen[d.DomainId] > 1e-12
                    ? domNum[d.DomainId] / domDen[d.DomainId] : d.OpenCircuitVoltageV;
                domV[d.DomainId] = v;
                domI[d.DomainId] = 0.0;
                domW[d.DomainId] = 0.0;
                if (domHasActuator.TryGetValue(d.DomainId, out hasAct) && hasAct)
                {
                    activeDomainVSum += v;
                    activeDomainCount++;
                }
            }
            busVolts = activeDomainCount > 0 ? activeDomainVSum / activeDomainCount : 0.0;

            // Pre-compute floating voltages for passive multi-motor / parallel-resistor loops
            Dictionary<int, double> passiveV = null;
            if (topo.PassiveLoopById != null && topo.PassiveLoopById.Count > 0)
            {
                var pNum = new Dictionary<int, double>();
                var pDen = new Dictionary<int, double>();
                foreach (var kv in topo.PassiveLoopById)
                {
                    pNum[kv.Key] = 0.0;
                    pDen[kv.Key] = kv.Value.ParallelConductanceSiemens;
                }
                for (var idx = 0; idx < count; idx++)
                {
                    var act = plan.Actuators[idx];
                    var branch = branches[idx];
                    if (act.Kind != "wheel" || act.PowerStatus == PowerConnectionStatus.Closed ||
                        branch == null || branch.PassiveLoopGroupId < 0)
                        continue;
                    if (!pNum.ContainsKey(branch.PassiveLoopGroupId)) continue;
                    var p = prm[idx];
                    pNum[branch.PassiveLoopGroupId] += (branch.PassiveLoopSign * p.KeEff * omegas[idx]) / p.Ra;
                    pDen[branch.PassiveLoopGroupId] += 1.0 / p.Ra;
                }
                passiveV = new Dictionary<int, double>();
                foreach (var kv in topo.PassiveLoopById)
                {
                    var den = pDen[kv.Key];
                    passiveV[kv.Key] = den > 1e-12 ? pNum[kv.Key] / den : 0.0;
                }
            }

            double totalI = 0, totalTau = 0, totalElecW = 0, totalPMech = 0;
            for (var idx = 0; idx < count; idx++)
            {
                var act = plan.Actuators[idx];
                var branch = branches[idx];
                var p = prm[idx];
                var omega = omegas[idx];

                var reading = new ActuatorBranchReading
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
                    WheelRadPerSec = omega,
                    Reason = act.PowerReason
                };

                if (act.Index >= 0 && act.Index < nu)
                {
                    if (act.Kind == "wheel")
                    {
                        var maxT = p.MaxTrq;
                        double vb = 0;
                        if (dynBrakeActive[idx])
                        {
                            var iArm = -p.KeEff * omega / Math.Max(0.05, raEffs[idx]);
                            var emBrake = Clamp(p.KtEff * iArm, -maxT, maxT);
                            var netTorque = emBrake;
                            if (p.LoadNm > 0.0)
                            {
                                var sign = Math.Abs(omega) > 1e-3 ? Math.Sign(omega) : Math.Sign(emBrake);
                                netTorque = emBrake - sign * p.LoadNm;
                                if (Math.Abs(omega) <= 1e-3 && Math.Sign(netTorque) != Math.Sign(emBrake))
                                    netTorque = 0.0;
                            }
                            var netOut = Clamp(netTorque, -maxT, maxT);
                            ctrlOut[act.Index] = netOut;
                            reading.Status = "closed_brake";
                            reading.ArmatureCurrentAmps = iArm;
                            reading.BrakingTorqueNm = emBrake;
                            reading.NetTorqueNm = netOut;
                        }
                        else if (!dynOpen[idx] && act.PowerStatus == PowerConnectionStatus.Closed && domV.TryGetValue(act.PowerDomainId, out vb))
                        {
                            var uCmd = uCmds[idx];
                            var uEff = uEffs[idx];
                            var eval = DcBrushedActuatorModel.EvaluateSteadyArmature(uEff * vb, omega, raEffs[idx], p.KeEff, p.KtEff, p.LoadNm, maxT);
                            var iArm = eval.ArmatureCurrentAmps;
                            var supplyI = Math.Abs(uEff * iArm);
                            var satEmTorque = eval.ElectromagneticTorqueNm;
                            var netOut = eval.NetTorqueNm;
                            ctrlOut[act.Index] = netOut;

                            reading.BusVolts = vb;
                            reading.ArmatureCurrentAmps = iArm;
                            reading.SupplyCurrentAmps = supplyI;
                            if (Math.Abs(uCmd) > 1e-12)
                            {
                                reading.ActiveTorqueNm = satEmTorque;
                                reading.BrakingTorqueNm = 0.0;
                            }
                            else
                            {
                                reading.ActiveTorqueNm = 0.0;
                                reading.BrakingTorqueNm = satEmTorque;
                            }
                            reading.NetTorqueNm = netOut;

                            totalI += supplyI;
                            totalElecW += vb * supplyI;
                            totalTau += Math.Abs(satEmTorque);
                            totalPMech += eval.MechanicalPowerWatts;
                            domI[act.PowerDomainId] += supplyI;
                            domW[act.PowerDomainId] += vb * supplyI;
                        }
                        else if (dynOpen[idx])
                        {
                            var netOut = 0.0;
                            if (p.LoadNm > 0.0 && Math.Abs(omega) > 1e-3)
                                netOut = Clamp(-Math.Sign(omega) * p.LoadNm, -maxT, maxT);
                            ctrlOut[act.Index] = netOut;
                            reading.Status = "open";
                            reading.NetTorqueNm = netOut;
                            reading.Reason = "动态保护/开关或功率器件已断开该支路。";
                        }
                        else if (branch != null && branch.PassiveLoopGroupId >= 0 &&
                                 passiveV != null && passiveV.ContainsKey(branch.PassiveLoopGroupId))
                        {
                            var vf = passiveV[branch.PassiveLoopGroupId];
                            var iArm = (branch.PassiveLoopSign * vf - p.KeEff * omega) / p.Ra;
                            var emBrake = Clamp(p.KtEff * iArm, -maxT, maxT);

                            var netTorque = emBrake;
                            if (p.LoadNm > 0.0)
                            {
                                var sign = Math.Abs(omega) > 1e-3 ? Math.Sign(omega) : Math.Sign(emBrake);
                                netTorque = emBrake - sign * p.LoadNm;
                                if (Math.Abs(omega) <= 1e-3 && Math.Sign(netTorque) != Math.Sign(emBrake))
                                    netTorque = 0.0;
                            }
                            var netOut = Clamp(netTorque, -maxT, maxT);
                            ctrlOut[act.Index] = netOut;

                            reading.ArmatureCurrentAmps = iArm;
                            reading.BrakingTorqueNm = emBrake;
                            reading.NetTorqueNm = netOut;
                        }
                        else if (act.PowerStatus == PowerConnectionStatus.ClosedBrake)
                        {
                            var rb = (branch != null && branch.BrakeLoopResistanceOhm.HasValue)
                                ? Math.Max(0.0, branch.BrakeLoopResistanceOhm.Value)
                                : 0.0;
                            var iArm = -p.KeEff * omega / (p.Ra + rb);
                            var emBrake = Clamp(p.KtEff * iArm, -maxT, maxT);

                            var netTorque = emBrake;
                            if (p.LoadNm > 0.0)
                            {
                                var sign = Math.Abs(omega) > 1e-3 ? Math.Sign(omega) : Math.Sign(emBrake);
                                netTorque = emBrake - sign * p.LoadNm;
                                if (Math.Abs(omega) <= 1e-3 && Math.Sign(netTorque) != Math.Sign(emBrake))
                                    netTorque = 0.0;
                            }
                            var netOut = Clamp(netTorque, -maxT, maxT);
                            ctrlOut[act.Index] = netOut;

                            reading.ArmatureCurrentAmps = iArm;
                            reading.BrakingTorqueNm = emBrake;
                            reading.NetTorqueNm = netOut;
                        }
                        else
                        {
                            // Open / Conflict / Unsupported: no electromagnetic torque; preserve inertia, gravity, friction, and passive load.
                            var netOut = 0.0;
                            if (p.LoadNm > 0.0 && Math.Abs(omega) > 1e-3)
                                netOut = Clamp(-Math.Sign(omega) * p.LoadNm, -maxT, maxT);
                            ctrlOut[act.Index] = netOut;
                            reading.NetTorqueNm = netOut;
                        }
                    }
                    else if (act.Kind == "linear")
                    {
                        double vb = 0;
                        if (!dynOpen[idx] && act.PowerStatus == PowerConnectionStatus.Closed && domV.TryGetValue(act.PowerDomainId, out vb))
                        {
                            var uEff = uEffs[idx];
                            var iArm = (uEff * vb) / raEffs[idx];
                            var supplyI = Math.Abs(uEff * iArm);
                            var outVal = uEff * act.MaxCtrl;
                            ctrlOut[act.Index] = outVal;

                            reading.BusVolts = vb;
                            reading.ArmatureCurrentAmps = iArm;
                            reading.SupplyCurrentAmps = supplyI;
                            reading.ActiveTorqueNm = outVal;
                            reading.NetTorqueNm = outVal;

                            totalI += supplyI;
                            totalElecW += vb * supplyI;
                            totalTau += Math.Abs(outVal);
                            domI[act.PowerDomainId] += supplyI;
                            domW[act.PowerDomainId] += vb * supplyI;
                        }
                    }
                    else if (act.Kind == "hinge")
                    {
                        double vb = 0;
                        if (!dynOpen[idx] && act.PowerStatus == PowerConnectionStatus.Closed && domV.TryGetValue(act.PowerDomainId, out vb))
                        {
                            var outVal = uCmds[idx] * act.MaxCtrl;
                            ctrlOut[act.Index] = outVal;
                            reading.BusVolts = vb;
                            reading.NetTorqueNm = outVal;
                        }
                    }
                    else if (act.Kind == "stepper")
                    {
                        double vb = 0;
                        if (!dynOpen[idx] && act.PowerStatus == PowerConnectionStatus.Closed && domV.TryGetValue(act.PowerDomainId, out vb))
                        {
                            double targetAngle;
                            var stpElecId = !string.IsNullOrEmpty(act.ElectricalBlockId) ? act.ElectricalBlockId : act.BlockId;
                            if (context != null && context.StepperTargetAnglesRad != null &&
                                (context.StepperTargetAnglesRad.TryGetValue(act.BlockId, out targetAngle) ||
                                 context.StepperTargetAnglesRad.TryGetValue(stpElecId, out targetAngle)))
                            {
                                ctrlOut[act.Index] = Clamp(targetAngle, -act.MaxCtrl, act.MaxCtrl);
                            }
                            else
                            {
                                ctrlOut[act.Index] = uCmds[idx] * Math.PI;
                            }
                            var holdCurrent = Math.Min(1.2, Math.Max(0.15, vb / 24.0));
                            reading.BusVolts = vb;
                            reading.ArmatureCurrentAmps = holdCurrent;
                            reading.SupplyCurrentAmps = holdCurrent;
                            reading.NetTorqueNm = ctrlOut[act.Index];
                            totalI += holdCurrent;
                            totalElecW += vb * holdCurrent;
                            domI[act.PowerDomainId] += holdCurrent;
                            domW[act.PowerDomainId] += vb * holdCurrent;
                        }
                    }
                }

                branchReadings[idx] = reading;
            }

            var domList = new List<DomainBusReading>(topo.Domains.Count);
            foreach (var d in topo.Domains)
            {
                double v = 0, cur = 0, pw = 0;
                domV.TryGetValue(d.DomainId, out v);
                domI.TryGetValue(d.DomainId, out cur);
                domW.TryGetValue(d.DomainId, out pw);
                string bName;
                domainBodyName.TryGetValue(d.DomainId, out bName);
                var en = domainEnabled.ContainsKey(d.DomainId) && domainEnabled[d.DomainId];
                domList.Add(new DomainBusReading
                {
                    DomainId = d.DomainId,
                    SourceBlockId = d.SourceBlockId,
                    AssemblyBodyName = bName,
                    OpenCircuitVoltageV = d.OpenCircuitVoltageV,
                    InternalResistanceOhm = d.InternalResistanceOhm,
                    BusVolts = en ? v : 0.0,
                    TotalCurrentAmps = en ? cur : 0.0,
                    SuppliedPowerWatts = en ? pw : 0.0,
                    PowerOn = en,
                    OvercurrentTripped = false,
                    Status = en ? BlockPowerTopology.StatusToCode(d.Status) : "open"
                });
            }
            domainReadings = domList.ToArray();

            totalCurrentAmps = totalI;
            totalTorqueNm = totalTau;
            electricalPowerWatts = totalElecW;
            mechanicalPowerWatts = totalPMech;
            meanWheelRadPerSec = wheelCount > 0 ? omegaSum / wheelCount : 0.0;
        }

        private static double Clamp(double val, double min, double max)
        {
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }
    }

    /// <summary>
    /// Built-in MuJoCo 4.1.0 physics engine adapter implementing IPhysicsEngine.
    /// </summary>
    public sealed class MuJoCoPhysicsEngine : IPhysicsEngine
    {
        public string Id { get { return "mujoco-4.1"; } }
        public string DisplayName { get { return "MuJoCo 4.1.0 刚体物理引擎"; } }
        public bool IsAvailable { get { return MuJoCoRuntime.Probe().Available; } }
        public string VersionString { get { return MuJoCoRuntime.Probe().VersionString ?? ""; } }

        public BlockSimulationReport RunCoupledScenario(BlockAssembly assembly, double durationSeconds,
            double throttle = 1.0, double steer = 0.0, bool powerOn = true, string csvOutputPath = null)
        {
            return MuJoCoSession.RunCoupledScenario(assembly, durationSeconds, throttle, steer, powerOn, csvOutputPath);
        }
    }

    /// <summary>
    /// Registry for pluggable physics engines, electromechanical couplers, and external CAD/part providers.
    /// </summary>
    public static class MechanicalPluginRegistry
    {
        private static readonly Dictionary<string, IPhysicsEngine> Engines = new Dictionary<string, IPhysicsEngine>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, IElectromechanicalCoupler> Couplers = new Dictionary<string, IElectromechanicalCoupler>(StringComparer.OrdinalIgnoreCase);

        static MechanicalPluginRegistry()
        {
            RegisterEngine(new MuJoCoPhysicsEngine());
            RegisterCoupler(new LumpedBusCoupler());
        }

        public static void RegisterEngine(IPhysicsEngine engine)
        {
            if (engine == null || string.IsNullOrWhiteSpace(engine.Id)) throw new ArgumentException("物理引擎插件无效。");
            Engines[engine.Id] = engine;
        }

        public static IPhysicsEngine DefaultEngine
        {
            get { return Engines["mujoco-4.1"]; }
        }

        public static IEnumerable<IPhysicsEngine> AllEngines { get { return Engines.Values; } }

        public static void RegisterCoupler(IElectromechanicalCoupler coupler)
        {
            if (coupler == null || string.IsNullOrWhiteSpace(coupler.Name)) throw new ArgumentException("机电耦合器插件无效。");
            Couplers[coupler.Name] = coupler;
        }

        public static IElectromechanicalCoupler DefaultCoupler
        {
            get { return Couplers["lumped-dc-bus"]; }
        }
    }
}
