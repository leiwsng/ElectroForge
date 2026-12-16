using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class InspectionRigidBodyGroup
    {
        [DataMember(Name = "groupIndex", Order = 1)] public int GroupIndex { get; set; }
        [DataMember(Name = "role", Order = 2)] public string Role { get; set; }
        [DataMember(Name = "blockIds", Order = 3)] public List<string> BlockIds { get; set; }
        [DataMember(Name = "faceFixedPairCount", Order = 4)] public int FaceFixedPairCount { get; set; }
        [DataMember(Name = "explicitJointCount", Order = 5)] public int ExplicitJointCount { get; set; }
        [DataMember(Name = "isGrounded", Order = 6)] public bool IsGrounded { get; set; }
        [DataMember(Name = "massKg", Order = 7)] public double MassKg { get; set; }
        [DataMember(Name = "minZMeters", Order = 8)] public double MinZMeters { get; set; }
        [DataMember(Name = "summary", Order = 9)] public string Summary { get; set; }
    }

    [DataContract]
    public sealed class AssemblyInspectionIssue
    {
        [DataMember(Name = "id", Order = 1)] public string Id { get; set; }
        [DataMember(Name = "code", Order = 2)] public string Code { get; set; }
        [DataMember(Name = "severity", Order = 3)] public string Severity { get; set; }
        [DataMember(Name = "category", Order = 4)] public string Category { get; set; }
        [DataMember(Name = "title", Order = 5)] public string Title { get; set; }
        [DataMember(Name = "message", Order = 6)] public string Message { get; set; }
        [DataMember(Name = "blockIds", EmitDefaultValue = false, Order = 7)] public List<string> BlockIds { get; set; }
        [DataMember(Name = "constraintIds", EmitDefaultValue = false, Order = 8)] public List<string> ConstraintIds { get; set; }
        [DataMember(Name = "terminals", EmitDefaultValue = false, Order = 9)] public List<TerminalRef> Terminals { get; set; }
    }

    [DataContract]
    public sealed class AssemblyInspectionReport
    {
        [DataMember(Name = "blockCount", Order = 1)] public int BlockCount { get; set; }
        [DataMember(Name = "rigidBodyCount", Order = 2)] public int RigidBodyCount { get; set; }
        [DataMember(Name = "independentRigidBodyCount", Order = 3)] public int IndependentRigidBodyCount { get; set; }
        [DataMember(Name = "faceFixedConnectionCount", Order = 4)] public int FaceFixedConnectionCount { get; set; }
        [DataMember(Name = "explicitJointCount", Order = 5)] public int ExplicitJointCount { get; set; }
        [DataMember(Name = "disabledConstraintCount", Order = 6)] public int DisabledConstraintCount { get; set; }
        [DataMember(Name = "actuatorCount", Order = 7)] public int ActuatorCount { get; set; }
        [DataMember(Name = "errorCount", Order = 8)] public int ErrorCount { get; set; }
        [DataMember(Name = "warningCount", Order = 9)] public int WarningCount { get; set; }
        [DataMember(Name = "isReadyToSimulate", Order = 10)] public bool IsReadyToSimulate { get; set; }
        [DataMember(Name = "isComInsideSupport", Order = 11)] public bool IsComInsideSupport { get; set; }
        [DataMember(Name = "stabilityMarginMeters", Order = 12)] public double StabilityMarginMeters { get; set; }
        [DataMember(Name = "comX", Order = 13)] public double ComX { get; set; }
        [DataMember(Name = "comY", Order = 14)] public double ComY { get; set; }
        [DataMember(Name = "comZ", Order = 15)] public double ComZ { get; set; }
        [DataMember(Name = "topologyGroups", Order = 16)] public List<InspectionRigidBodyGroup> TopologyGroups { get; set; }
        [DataMember(Name = "issues", Order = 17)] public List<AssemblyInspectionIssue> Issues { get; set; }
    }

    /// <summary>
    /// Pre-simulation assembly inspection (B2.2): classifies face-fixed welds, explicit joints, and
    /// independent rigid bodies, and locates floating/isolated parts, duplicate or over-constrained joints,
    /// unwired or faulty actuators, and center-of-mass support-polygon stability warnings.
    /// Pure read-only analysis; never mutates the source assembly.
    /// </summary>
    public static class AssemblyInspection
    {
        public static AssemblyInspectionReport Analyze(BlockAssembly assembly, bool powerOn = true)
        {
            if (assembly == null) throw new ArgumentNullException("assembly");
            assembly.Validate();

            var g = assembly.GridMeters > 0 ? assembly.GridMeters : BlockAssembly.DefaultGrid;
            var instances = assembly.Instances ?? new List<BlockInstance>();
            var constraints = assembly.Constraints ?? new List<BlockConstraint>();

            var report = new AssemblyInspectionReport
            {
                BlockCount = instances.Count,
                TopologyGroups = new List<InspectionRigidBodyGroup>(),
                Issues = new List<AssemblyInspectionIssue>()
            };
            if (instances.Count == 0)
            {
                report.IsReadyToSimulate = false;
                report.Issues.Add(new AssemblyInspectionIssue
                {
                    Id = "empty_assembly",
                    Code = "empty_assembly",
                    Severity = "warning",
                    Category = "floating_body",
                    Title = "装配为空",
                    Message = "当前装配不包含任何零件，无法进行物理仿真。"
                });
                FinalizeCounts(report);
                return report;
            }

            var blockMap = instances.ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase);
            var structural = instances.Where(i => !BlockCatalog.Get(i.Type).IsArticulated).ToList();
            var articulated = instances.Where(i => BlockCatalog.Get(i.Type).IsArticulated).ToList();
            var clusters = BlockAssembly.GroupConnected(structural, constraints);

            report.RigidBodyCount = clusters.Count + articulated.Count;
            report.ActuatorCount = instances.Count(b => BlockCatalog.Get(b.Type).Actuated);
            report.ExplicitJointCount = constraints.Count(c => c.Enabled && !string.Equals(c.Kind, BlockConstraint.Fixed, StringComparison.OrdinalIgnoreCase));
            report.DisabledConstraintCount = constraints.Count(c => !c.Enabled);

            // Count face-fixed pairs among structural blocks (touching without active kinematic constraint between them)
            var faceFixedPairs = 0;
            var clusterFaceFixed = new int[clusters.Count];
            var blockToCluster = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var ci = 0; ci < clusters.Count; ci++)
            {
                var cl = clusters[ci];
                foreach (var b in cl) blockToCluster[b.Id] = ci;
                for (var i = 0; i < cl.Count; i++)
                {
                    for (var j = i + 1; j < cl.Count; j++)
                    {
                        var hasKin = constraints.Any(c => BlockAssembly.IsKinematicConstraint(c) && BlockAssembly.MatchesBlockPair(c, cl[i].Id, cl[j].Id));
                        if (!hasKin && BlockAssembly.Touches(cl[i], cl[j]))
                        {
                            faceFixedPairs++;
                            clusterFaceFixed[ci]++;
                        }
                    }
                }
            }
            report.FaceFixedConnectionCount = faceFixedPairs;

            // Compute ground plane minZ across entire assembly
            double globalMinZ = double.MaxValue;
            var blockMinZ = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in instances)
            {
                var d = BlockCatalog.Get(b.Type);
                var sz = BlockAssembly.EffectiveSize(b);
                var cz = (b.Z + sz[2] * 0.5) * g;
                var halfH = d.Kind == "wheel" || d.Kind == "caster" ? d.RadiusMeters : sz[2] * 0.5 * g;
                var mz = cz - halfH;
                blockMinZ[b.Id] = mz;
                if (mz < globalMinZ) globalMinZ = mz;
            }

            // Build connected kinematic trees across ALL instances using:
            // - face-fixed structural welds
            // - enabled explicit constraints (any kind except gear)
            // - articulated blocks touching structural blocks
            var idxById = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < instances.Count; i++) idxById[instances[i].Id] = i;
            var uf = new int[instances.Count];
            for (var i = 0; i < instances.Count; i++) uf[i] = i;
            Func<int, int> find = null;
            find = x => uf[x] == x ? x : (uf[x] = find(uf[x]));
            Action<int, int> union = (a, b) => { var ra = find(a); var rb = find(b); if (ra != rb) uf[ra] = rb; };

            // 1. Structural cluster welds
            foreach (var cl in clusters)
            {
                for (var i = 1; i < cl.Count; i++) union(idxById[cl[0].Id], idxById[cl[i].Id]);
            }
            // 2. Enabled explicit constraints (non-gear)
            foreach (var c in constraints)
            {
                if (!c.Enabled || string.Equals(c.Kind, BlockConstraint.Gear, StringComparison.OrdinalIgnoreCase)) continue;
                int ia, ib;
                if (idxById.TryGetValue(c.ParentBlockId, out ia) && idxById.TryGetValue(c.ChildBlockId, out ib))
                    union(ia, ib);
            }
            // 3. Articulated blocks touching structural blocks
            foreach (var a in articulated)
            {
                foreach (var s in structural)
                {
                    if (BlockAssembly.Touches(a, s))
                        union(idxById[a.Id], idxById[s.Id]);
                }
            }

            var treeMap = new Dictionary<int, List<BlockInstance>>();
            for (var i = 0; i < instances.Count; i++)
            {
                var r = find(i);
                List<BlockInstance> list;
                if (!treeMap.TryGetValue(r, out list)) treeMap[r] = list = new List<BlockInstance>();
                list.Add(instances[i]);
            }
            var trees = treeMap.Values
                .OrderByDescending(t => t.Count)
                .ThenBy(t => t.Min(b => blockMinZ[b.Id]))
                .ToList();
            report.IndependentRigidBodyCount = trees.Count;

            var issueSeq = 1;
            var inv = CultureInfo.InvariantCulture;

            // Populate topology groups and detect floating/isolated bodies
            for (var ti = 0; ti < trees.Count; ti++)
            {
                var tree = trees[ti];
                var idSet = new HashSet<string>(tree.Select(b => b.Id), StringComparer.OrdinalIgnoreCase);
                var tMinZ = tree.Min(b => blockMinZ[b.Id]);
                var isGrounded = (tMinZ - globalMinZ) <= (g * 0.5 + 1e-4);
                var mass = tree.Sum(b => MechanicalPhysicsCalculator.ComputeProperties(b, g).MassKg);
                var explicitInTree = constraints.Count(c => c.Enabled && idSet.Contains(c.ParentBlockId) && idSet.Contains(c.ChildBlockId));
                var faceFixedInTree = 0;
                for (var ci = 0; ci < clusters.Count; ci++)
                    if (clusters[ci].Count > 0 && idSet.Contains(clusters[ci][0].Id))
                        faceFixedInTree += clusterFaceFixed[ci];

                var isStandaloneArticulated = tree.Count == 1 && BlockCatalog.Get(tree[0].Type).IsArticulated;
                var role = !isGrounded ? "floating_body"
                    : (isStandaloneArticulated ? "articulated_body"
                    : (ti == 0 ? "root_chassis" : "independent_body"));

                report.TopologyGroups.Add(new InspectionRigidBodyGroup
                {
                    GroupIndex = ti,
                    Role = role,
                    BlockIds = tree.Select(b => b.Id).ToList(),
                    FaceFixedPairCount = faceFixedInTree,
                    ExplicitJointCount = explicitInTree,
                    IsGrounded = isGrounded,
                    MassKg = mass,
                    MinZMeters = tMinZ,
                    Summary = string.Format(inv, "刚体系统 #{0}（{1} 块，{2:0.###} kg，贴面固定 {3}，显式关节 {4}）",
                        ti + 1, tree.Count, mass, faceFixedInTree, explicitInTree)
                });

                if (!isGrounded)
                {
                    var gapMm = (tMinZ - globalMinZ) * 1000.0;
                    var names = string.Join("、", tree.Take(3).Select(FormatBlockLabel));
                    report.Issues.Add(new AssemblyInspectionIssue
                    {
                        Id = "insp_" + (issueSeq++),
                        Code = "floating_body",
                        Severity = "warning",
                        Category = "floating_body",
                        Title = "检测到悬空孤立刚体部件",
                        Message = string.Format(inv, "{0}{1} 未与主结构连接且距最低接触面悬空 {2:0.#} mm，仿真启动时将自由下落。",
                            names, tree.Count > 3 ? " 等 " + tree.Count + " 块" : "", gapMm),
                        BlockIds = tree.Select(b => b.Id).ToList()
                    });
                }
                else if (isStandaloneArticulated)
                {
                    report.Issues.Add(new AssemblyInspectionIssue
                    {
                        Id = "insp_" + (issueSeq++),
                        Code = "isolated_articulated",
                        Severity = "warning",
                        Category = "floating_body",
                        Title = "独立运动副零件未连接到结构件",
                        Message = FormatBlockLabel(tree[0]) + " 未贴合或约束到任何底盘/结构件，将作为孤立刚体自由运动。",
                        BlockIds = new List<string> { tree[0].Id }
                    });
                }
                else if (ti > 0)
                {
                    var names = string.Join("、", tree.Take(3).Select(FormatBlockLabel));
                    report.Issues.Add(new AssemblyInspectionIssue
                    {
                        Id = "insp_" + (issueSeq++),
                        Code = "independent_rigid_body",
                        Severity = "info",
                        Category = "disconnected_body",
                        Title = "检测到多个独立刚体系统",
                        Message = string.Format(inv, "独立刚体组 #{0}（{1}{2}）与主结构无连接，将在场地中各自独立运动（适合多车同场或自由落体测试）。",
                            ti + 1, names, tree.Count > 3 ? " 等 " + tree.Count + " 块" : ""),
                        BlockIds = tree.Select(b => b.Id).ToList()
                    });
                }
            }

            // Check constraints: duplicates, over-constrained closed rigid loops, multi-parent child joints, disabled constraints
            var pairMap = new Dictionary<string, List<BlockConstraint>>(StringComparer.OrdinalIgnoreCase);
            var childKinematicMap = new Dictionary<string, List<BlockConstraint>>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in constraints)
            {
                if (!c.Enabled)
                {
                    report.Issues.Add(new AssemblyInspectionIssue
                    {
                        Id = "insp_" + (issueSeq++),
                        Code = "constraint_disabled",
                        Severity = "info",
                        Category = "constraint_disabled",
                        Title = "机械约束已禁用",
                        Message = "约束「" + (c.Name ?? c.Kind) + "」处于禁用状态，仿真中该关节将被锁定/不生效。",
                        BlockIds = new List<string> { c.ParentBlockId, c.ChildBlockId },
                        ConstraintIds = new List<string> { c.Id }
                    });
                    continue;
                }

                var a = string.Compare(c.ParentBlockId, c.ChildBlockId, StringComparison.OrdinalIgnoreCase) <= 0 ? c.ParentBlockId : c.ChildBlockId;
                var b = a == c.ParentBlockId ? c.ChildBlockId : c.ParentBlockId;
                var key = a + "|" + b;
                List<BlockConstraint> pairList;
                if (!pairMap.TryGetValue(key, out pairList)) pairMap[key] = pairList = new List<BlockConstraint>();
                pairList.Add(c);

                if (BlockAssembly.IsKinematicConstraint(c))
                {
                    List<BlockConstraint> chList;
                    if (!childKinematicMap.TryGetValue(c.ChildBlockId, out chList))
                        childKinematicMap[c.ChildBlockId] = chList = new List<BlockConstraint>();
                    chList.Add(c);

                    // Over-constrained check: explicit kinematic constraint between two structural blocks already welded in the same rigid cluster
                    int pc, cc;
                    if (!c.AutoGenerated &&
                        blockToCluster.TryGetValue(c.ParentBlockId, out pc) &&
                        blockToCluster.TryGetValue(c.ChildBlockId, out cc) && pc == cc)
                    {
                        report.Issues.Add(new AssemblyInspectionIssue
                        {
                            Id = "insp_" + (issueSeq++),
                            Code = "over_constrained_weld",
                            Severity = "warning",
                            Category = "over_constrained",
                            Title = "关节被其他贴面固定路径过约束",
                            Message = "约束「" + (c.Name ?? c.Kind) + "」连接的两零件已通过其他结构件贴面焊成同一刚体，该运动副无法独立运动，请断开多余贴面或禁用/删除冲突约束。",
                            BlockIds = new List<string> { c.ParentBlockId, c.ChildBlockId },
                            ConstraintIds = new List<string> { c.Id }
                        });
                    }
                }
            }

            foreach (var kv in pairMap)
            {
                if (kv.Value.Count > 1)
                {
                    var first = kv.Value[0];
                    report.Issues.Add(new AssemblyInspectionIssue
                    {
                        Id = "insp_" + (issueSeq++),
                        Code = "duplicate_constraint",
                        Severity = "warning",
                        Category = "duplicate_constraint",
                        Title = "同一对零件存在重复约束",
                        Message = "零件 " + FormatBlockLabel(blockMap, first.ParentBlockId) + " 与 " +
                            FormatBlockLabel(blockMap, first.ChildBlockId) + " 之间存在 " + kv.Value.Count + " 条已启用约束，可能引发过约束或冲突。",
                        BlockIds = new List<string> { first.ParentBlockId, first.ChildBlockId },
                        ConstraintIds = kv.Value.Select(x => x.Id).ToList()
                    });
                }
            }

            foreach (var kv in childKinematicMap)
            {
                if (kv.Value.Count > 1)
                {
                    var blkIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { kv.Key };
                    foreach (var c in kv.Value) blkIds.Add(c.ParentBlockId);
                    report.Issues.Add(new AssemblyInspectionIssue
                    {
                        Id = "insp_" + (issueSeq++),
                        Code = "over_constrained_multi_parent",
                        Severity = "warning",
                        Category = "over_constrained",
                        Title = "子零件被多个运动副过约束",
                        Message = "零件 " + FormatBlockLabel(blockMap, kv.Key) + " 同时作为 " + kv.Value.Count + " 条已启用运动副的子端，存在过约束风险。",
                        BlockIds = blkIds.ToList(),
                        ConstraintIds = kv.Value.Select(x => x.Id).ToList()
                    });
                }
            }

            // Check electrical power topology & unwired / faulty actuators
            var topo = BlockPowerTopology.Analyze(assembly, powerOn);
            var reportedActuatorIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (topo.Issues != null)
            {
                foreach (var pi in topo.Issues)
                {
                    var blkIds = new List<string>();
                    if (pi.Terminals != null)
                    {
                        foreach (var tr in pi.Terminals)
                        {
                            if (!string.IsNullOrEmpty(tr.BlockId) && !blkIds.Contains(tr.BlockId, StringComparer.OrdinalIgnoreCase))
                            {
                                blkIds.Add(tr.BlockId);
                                reportedActuatorIds.Add(tr.BlockId);
                            }
                        }
                    }
                    report.Issues.Add(new AssemblyInspectionIssue
                    {
                        Id = "insp_" + (issueSeq++),
                        Code = string.IsNullOrWhiteSpace(pi.Code) ? "power_issue" : pi.Code,
                        Severity = string.Equals(pi.Severity, "error", StringComparison.OrdinalIgnoreCase) ? "error" : "warning",
                        Category = "power_actuator",
                        Title = string.Equals(pi.Severity, "error", StringComparison.OrdinalIgnoreCase) ? "供电拓扑冲突/异常" : "执行器供电或接线异常",
                        Message = pi.Message,
                        BlockIds = blkIds.Count > 0 ? blkIds : null,
                        Terminals = pi.Terminals != null && pi.Terminals.Count > 0 ? pi.Terminals.ToList() : null
                    });
                }
            }

            // Ensure every actuated part with non-closed power status is surfaced
            if (topo.Branches != null)
            {
                foreach (var br in topo.Branches)
                {
                    if (br == null || br.Status == PowerConnectionStatus.Closed) continue;
                    if (reportedActuatorIds.Contains(br.ElectricalBlockId)) continue;
                    reportedActuatorIds.Add(br.ElectricalBlockId);
                    report.Issues.Add(new AssemblyInspectionIssue
                    {
                        Id = "insp_" + (issueSeq++),
                        Code = "actuator_unpowered",
                        Severity = (br.Status == PowerConnectionStatus.Conflict || br.Status == PowerConnectionStatus.Unsupported) ? "error" : "warning",
                        Category = "power_actuator",
                        Title = "执行器未形成有效供电回路",
                        Message = string.IsNullOrWhiteSpace(br.Reason) ? (br.BlockLabel + " 未正常供电。") : br.Reason,
                        BlockIds = new List<string> { br.ElectricalBlockId },
                        Terminals = br.OffendingTerminals != null && br.OffendingTerminals.Count > 0 ? br.OffendingTerminals.ToList() : null
                    });
                }
            }

            // Check center of mass vs support polygon stability
            var stab = assembly.ComputeStability();
            report.ComX = stab.ComX;
            report.ComY = stab.ComY;
            report.ComZ = stab.ComZ;
            report.IsComInsideSupport = stab.IsComInsideSupport;
            report.StabilityMarginMeters = stab.StabilityMarginMeters;

            if (!stab.IsComInsideSupport)
            {
                // Locate the heaviest or most-offset blocks contributing to CoM overhang
                var topHeavy = instances
                    .OrderByDescending(b => MechanicalPhysicsCalculator.ComputeProperties(b, g).MassKg)
                    .Take(3)
                    .Select(b => b.Id)
                    .ToList();
                report.Issues.Add(new AssemblyInspectionIssue
                {
                    Id = "insp_" + (issueSeq++),
                    Code = "com_outside_support",
                    Severity = "warning",
                    Category = "stability",
                    Title = "质心超出支撑多边形（倾翻预警）",
                    Message = string.Format(inv, "整体质心 ({0:0.0}, {1:0.0}) mm 投影落在底面支撑多边形之外（裕度 {2:0.0} mm），仿真启动或负载变化时可能倾翻。",
                        stab.ComX * 1000.0, stab.ComY * 1000.0, stab.StabilityMarginMeters * 1000.0),
                    BlockIds = topHeavy
                });
            }
            else if (instances.Count > 1 && stab.StabilityMarginMeters < 0.008)
            {
                var topHeavy = instances
                    .OrderByDescending(b => MechanicalPhysicsCalculator.ComputeProperties(b, g).MassKg)
                    .Take(2)
                    .Select(b => b.Id)
                    .ToList();
                report.Issues.Add(new AssemblyInspectionIssue
                {
                    Id = "insp_" + (issueSeq++),
                    Code = "com_low_margin",
                    Severity = "warning",
                    Category = "stability",
                    Title = "质心稳定裕度偏低",
                    Message = string.Format(inv, "质心距支撑多边形边界仅 {0:0.0} mm（建议 ≥ 8 mm），加减速或爬坡时存在倾翻风险。",
                        stab.StabilityMarginMeters * 1000.0),
                    BlockIds = topHeavy
                });
            }

            FinalizeCounts(report);
            return report;
        }

        private static void FinalizeCounts(AssemblyInspectionReport report)
        {
            report.ErrorCount = report.Issues.Count(i => string.Equals(i.Severity, "error", StringComparison.OrdinalIgnoreCase));
            report.WarningCount = report.Issues.Count(i => string.Equals(i.Severity, "warning", StringComparison.OrdinalIgnoreCase));
            report.IsReadyToSimulate = report.ErrorCount == 0 && report.BlockCount > 0;
        }

        private static string FormatBlockLabel(Dictionary<string, BlockInstance> map, string blockId)
        {
            BlockInstance b;
            return (blockId != null && map.TryGetValue(blockId, out b)) ? FormatBlockLabel(b) : (blockId ?? "(unknown)");
        }

        private static string FormatBlockLabel(BlockInstance b)
        {
            if (b == null) return "(unknown)";
            BlockDefinition def;
            var name = BlockCatalog.TryGet(b.Type, out def) ? def.Name : b.Type;
            return name + " @(" + b.X + "," + b.Y + "," + b.Z + ")";
        }
    }
}
