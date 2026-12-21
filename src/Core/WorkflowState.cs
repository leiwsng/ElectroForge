using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ElectroForge.Core
{
    public enum WorkflowStepStatus
    {
        Pending,
        Active,
        Done,
        Warning,
        Error
    }

    public sealed class WorkflowStep
    {
        public string Id { get; set; }
        public int Number { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        public string Tooltip { get; set; }
        public WorkflowStepStatus Status { get; set; }
    }

    public sealed class WorkflowSummary
    {
        public int Stage { get; set; }
        public List<WorkflowStep> Steps { get; set; }
        public string NextActionHint { get; set; }

        public WorkflowSummary()
        {
            Steps = new List<WorkflowStep>();
        }
    }

    /// <summary>
    /// Computes live, stage-aware workflow progress for both 2D circuit design and 3D Forge3D electromechanical assembly.
    /// Pure Core logic with no UI dependencies so Desktop, CLI, and automated tests share one truth.
    /// </summary>
    public static class WorkflowGuide
    {
        public static WorkflowSummary Evaluate2D(
            Project project,
            bool hasFreshSimulation,
            int lastSolveMs,
            int signalCount,
            bool dirty,
            bool hasSavedPath)
        {
            var summary = new WorkflowSummary { Stage = 0 };
            var parts = project != null && project.Parts != null ? project.Parts : new List<Part>();
            var partCount = parts.Count;
            var issues = project != null ? ElectricalRules.Check(project) : new List<ElectricalIssue>();
            var errorCount = issues.Count(item => string.Equals(item.Severity, "error", StringComparison.OrdinalIgnoreCase));
            var warningCount = issues.Count - errorCount;

            var unconnected = 0;
            if (project != null && partCount > 0)
            {
                try
                {
                    var resolved = SchematicConnections.Resolve(project);
                    var counts = resolved.Values.GroupBy(net => net).ToDictionary(group => group.Key, group => group.Count());
                    foreach (var pair in resolved)
                    {
                        if (counts[pair.Value] == 1 && pair.Value.StartsWith("n_", StringComparison.Ordinal))
                            unconnected++;
                    }
                }
                catch (Exception)
                {
                    unconnected = 0;
                }
            }

            // Step 1: Build & Wire
            var buildStatus = partCount == 0
                ? WorkflowStepStatus.Active
                : unconnected > 0 ? WorkflowStepStatus.Warning : WorkflowStepStatus.Done;
            var buildDetail = partCount == 0
                ? "空白画布"
                : unconnected > 0
                    ? string.Format(CultureInfo.InvariantCulture, "{0} 件 · {1} 端未接", partCount, unconnected)
                    : string.Format(CultureInfo.InvariantCulture, "{0} 件 · 已连通", partCount);
            summary.Steps.Add(new WorkflowStep
            {
                Id = "build",
                Number = 1,
                Title = "搭建接线",
                Detail = buildDetail,
                Tooltip = "从左侧速取卡或元件库拖入元件并连线 (Ctrl+F 搜索元件)",
                Status = buildStatus
            });

            // Step 2: ERC
            var ercStatus = partCount == 0
                ? WorkflowStepStatus.Pending
                : errorCount > 0
                    ? WorkflowStepStatus.Error
                    : warningCount > 0 ? WorkflowStepStatus.Warning : WorkflowStepStatus.Done;
            var ercDetail = partCount == 0
                ? "待搭建"
                : errorCount > 0
                    ? string.Format(CultureInfo.InvariantCulture, "{0} 错误", errorCount)
                    : warningCount > 0
                        ? string.Format(CultureInfo.InvariantCulture, "{0} 警告", warningCount)
                        : "已通过";
            summary.Steps.Add(new WorkflowStep
            {
                Id = "erc",
                Number = 2,
                Title = "电气检查",
                Detail = ercDetail,
                Tooltip = "点击运行电气规则检查 (ERC)，双击结果项可直接高亮问题网络",
                Status = ercStatus
            });

            // Step 3: Simulate
            var simStatus = partCount == 0 || errorCount > 0
                ? WorkflowStepStatus.Pending
                : hasFreshSimulation ? WorkflowStepStatus.Done : WorkflowStepStatus.Active;
            var simDetail = hasFreshSimulation
                ? string.Format(CultureInfo.InvariantCulture, "{0} ms", Math.Max(1, lastSolveMs))
                : errorCount > 0 ? "先修错误" : "按 F5 求解";
            summary.Steps.Add(new WorkflowStep
            {
                Id = "simulate",
                Number = 3,
                Title = "仿真求解",
                Detail = simDetail,
                Tooltip = "调用本机 ngspice 47 按当前分析模式求解 (F5)",
                Status = simStatus
            });

            // Step 4: Inspect & Measure
            var instCount = project != null && project.Oscilloscopes != null ? project.Oscilloscopes.Count : 0;
            var inspectStatus = !hasFreshSimulation
                ? WorkflowStepStatus.Pending
                : signalCount > 0 ? WorkflowStepStatus.Done : WorkflowStepStatus.Active;
            var inspectDetail = hasFreshSimulation
                ? (instCount > 0
                    ? string.Format(CultureInfo.InvariantCulture, "{0} 信号 · {1} 仪表", signalCount, instCount)
                    : string.Format(CultureInfo.InvariantCulture, "{0} 条信号", signalCount))
                : "待结果";
            summary.Steps.Add(new WorkflowStep
            {
                Id = "inspect",
                Number = 4,
                Title = "测量分析",
                Detail = inspectDetail,
                Tooltip = "打开独立结果窗口查看数值和波形，或在画布 Ctrl+点击添加探针",
                Status = inspectStatus
            });

            // Step 5: Save & Deliver
            var saveStatus = !dirty && hasSavedPath
                ? WorkflowStepStatus.Done
                : dirty ? WorkflowStepStatus.Active : WorkflowStepStatus.Pending;
            var saveDetail = dirty ? "未保存 *" : hasSavedPath ? "已保存" : "保存/导出";
            summary.Steps.Add(new WorkflowStep
            {
                Id = "deliver",
                Number = 5,
                Title = "保存交付",
                Detail = saveDetail,
                Tooltip = "保存 .efproj 工程，或导出高清国标 PNG / 实验报告 / SPICE / Multisim / KiCad",
                Status = saveStatus
            });

            if (partCount == 0)
                summary.NextActionHint = "下一步：从左侧速取卡拖入元件，或点击顶栏工程菜单载入示例";
            else if (errorCount > 0)
                summary.NextActionHint = string.Format(CultureInfo.InvariantCulture, "下一步：点击「电气检查」修复 {0} 处连接错误（如缺少 GND 或悬空端）", errorCount);
            else if (!hasFreshSimulation)
                summary.NextActionHint = "下一步：按 F5 运行 ngspice 仿真查看电压、电流与波形";
            else if (dirty)
                summary.NextActionHint = "仿真已完成 · 可点击「测量分析」看波形，或按 Ctrl+S 保存工程";
            else
                summary.NextActionHint = "工程已求解并保存 · 点击「保存交付」导出仿真 CSV、原理图或实验报告";

            return summary;
        }

        public static WorkflowSummary Evaluate3D(
            BlockAssembly blocks,
            bool electricalSynced,
            bool mujocoAvailable,
            bool runningPhysics,
            int recordedFrames,
            bool dirty,
            bool hasSavedPath,
            bool schematicSynced = false,
            string lastSolveError = null)
        {
            var summary = new WorkflowSummary { Stage = 1 };
            var count = blocks != null && blocks.Instances != null ? blocks.Instances.Count : 0;
            var wires = blocks != null && blocks.Wires != null ? blocks.Wires.Count : 0;
            var massKg = 0.0;
            var hasPowerConflict = false;
            var unconnectedTerminalCount = 0;
            var electricalBlockCount = 0;
            if (blocks != null && count > 0)
            {
                try
                {
                    var s = blocks.Summarize();
                    massKg = s.TotalMassKg;
                    hasPowerConflict = s.PowerIssues != null &&
                        s.PowerIssues.Any(i => i != null && string.Equals(i.Severity, "error", StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception) { massKg = 0.0; }

                var wiredTerminals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (blocks.Wires != null)
                {
                    foreach (var w in blocks.Wires)
                    {
                        if (w == null) continue;
                        wiredTerminals.Add(w.FromBlockId + ":" + w.FromTerminal);
                        wiredTerminals.Add(w.ToBlockId + ":" + w.ToTerminal);
                    }
                }
                foreach (var b in blocks.Instances)
                {
                    if (b == null) continue;
                    var def = BlockCatalog.Get(b.Type);
                    if (def == null || def.Terminals == null || def.Terminals.Length < 2) continue;
                    var isCoreElectrical = b.Type.StartsWith("battery_", StringComparison.OrdinalIgnoreCase) ||
                        b.Type.StartsWith("bench_", StringComparison.OrdinalIgnoreCase) ||
                        b.Type.StartsWith("switch_", StringComparison.OrdinalIgnoreCase) ||
                        b.Type.StartsWith("schematic_", StringComparison.OrdinalIgnoreCase) ||
                        BlockPowerTopology.IsMotorLoad(b.Type);
                    if (!isCoreElectrical) continue;
                    electricalBlockCount++;
                    foreach (var term in def.Terminals)
                    {
                        if (!wiredTerminals.Contains(b.Id + ":" + term))
                            unconnectedTerminalCount++;
                    }
                }
            }

            // Step 1: Assemble 3D blocks
            summary.Steps.Add(new WorkflowStep
            {
                Id = "assemble",
                Number = 1,
                Title = "积木拼装",
                Detail = count == 0
                    ? "空白场地"
                    : string.Format(CultureInfo.InvariantCulture, "{0} 块 · {1:0} g", count, massKg * 1000.0),
                Tooltip = "左键贴面放置积木 · R/F 旋转 · M 镜像 · H 聚焦整机",
                Status = count == 0 ? WorkflowStepStatus.Active : WorkflowStepStatus.Done
            });

            // Step 2: 3D Wiring (UX-06: distinguish empty / incomplete / conflict / closed)
            WorkflowStepStatus wireStatus;
            string wireDetail;
            if (count == 0)
            {
                wireStatus = WorkflowStepStatus.Pending;
                wireDetail = "未接线";
            }
            else if (hasPowerConflict)
            {
                wireStatus = WorkflowStepStatus.Warning;
                wireDetail = "接线错误";
            }
            else if (wires == 0)
            {
                wireStatus = WorkflowStepStatus.Warning;
                wireDetail = "未接线";
            }
            else if (electricalBlockCount > 0 && unconnectedTerminalCount > 0)
            {
                wireStatus = WorkflowStepStatus.Warning;
                wireDetail = string.Format(CultureInfo.InvariantCulture, "{0} 条导线 · 未闭合", wires);
            }
            else
            {
                wireStatus = WorkflowStepStatus.Done;
                wireDetail = string.Format(CultureInfo.InvariantCulture, "{0} 条导线 · 已闭合", wires);
            }
            summary.Steps.Add(new WorkflowStep
            {
                Id = "wire3d",
                Number = 2,
                Title = "三维接线",
                Detail = wireDetail,
                Tooltip = "点击切换接线模式 (W)，依次点选两个 3D 端子球连线；需所有电气元件端子闭合构成回路",
                Status = wireStatus
            });

            // Step 3: Sync to 2D Schematic & ngspice check (UX-06: separate schematic sync vs solve)
            WorkflowStepStatus syncStatus;
            string syncDetail;
            string syncTooltip = "将 3D 积木接线同步生成 2D 原理图，并用 ngspice 计算实时导线电流";
            if (count == 0)
            {
                syncStatus = WorkflowStepStatus.Pending;
                syncDetail = "待同步";
            }
            else if (electricalSynced)
            {
                syncStatus = WorkflowStepStatus.Done;
                syncDetail = "已同步并校核";
            }
            else if (schematicSynced && !string.IsNullOrEmpty(lastSolveError))
            {
                syncStatus = WorkflowStepStatus.Warning;
                syncDetail = "已同步 · 校核未通过";
                syncTooltip = "原理图已同步，但电气校核未通过：" + lastSolveError;
            }
            else if (schematicSynced)
            {
                syncStatus = WorkflowStepStatus.Active;
                syncDetail = "已同步 · 待校核";
            }
            else
            {
                syncStatus = WorkflowStepStatus.Active;
                syncDetail = "待同步";
            }
            summary.Steps.Add(new WorkflowStep
            {
                Id = "sync2d",
                Number = 3,
                Title = "同步 2D 电路",
                Detail = syncDetail,
                Tooltip = syncTooltip,
                Status = syncStatus
            });

            // Step 4: MuJoCo 60fps Physics Run
            var physStatus = !mujocoAvailable
                ? WorkflowStepStatus.Warning
                : runningPhysics
                    ? WorkflowStepStatus.Active
                    : recordedFrames > 0 ? WorkflowStepStatus.Done : WorkflowStepStatus.Pending;
            var physDetail = !mujocoAvailable
                ? "缺少 DLL"
                : runningPhysics
                    ? "物理运行中"
                    : recordedFrames > 0
                        ? string.Format(CultureInfo.InvariantCulture, "已录 {0} 帧", recordedFrames)
                        : "按 F5 运行";
            summary.Steps.Add(new WorkflowStep
            {
                Id = "physics",
                Number = 4,
                Title = "MuJoCo 运行",
                Detail = physDetail,
                Tooltip = "启动/停止 MuJoCo 4.1.0 实时物理与机电耦合 (F5 / Esc)",
                Status = physStatus
            });

            // Step 5: Export BOM / MJCF / Save
            summary.Steps.Add(new WorkflowStep
            {
                Id = "export3d",
                Number = 5,
                Title = "导出与保存",
                Detail = dirty ? "未保存 *" : hasSavedPath ? "已保存" : "BOM / 保存",
                Tooltip = "保存完整 .efproj（含 2D+3D），或导出 BOM 清单 / MJCF / 遥测 CSV",
                Status = !dirty && hasSavedPath ? WorkflowStepStatus.Done : dirty ? WorkflowStepStatus.Active : WorkflowStepStatus.Pending
            });

            if (count == 0)
                summary.NextActionHint = "下一步：从底部零件栏选积木贴面拼装，或点顶栏「启动台」载入双电机小车";
            else if (wires == 0)
                summary.NextActionHint = "下一步：按 W 进入三维接线模式，将电池、开关与电机连成回路";
            else if (!electricalSynced)
                summary.NextActionHint = "下一步：点击「同步 2D 电路」自动生成原理图并用 ngspice 校核电流";
            else if (runningPhysics)
                summary.NextActionHint = "MuJoCo 实时运行中 · W/S 油门 · A/D 转向 · Space 主电源 · Esc 返回构建";
            else if (recordedFrames == 0)
                summary.NextActionHint = "下一步：按 F5 启动 MuJoCo 实时物理运行，测试爬坡、越障与遥测曲线";
            else
                summary.NextActionHint = "物理验证已完成 · 可导出遥测 CSV / BOM / MJCF，或按 Ctrl+S 保存工程";

            return summary;
        }
    }
}
