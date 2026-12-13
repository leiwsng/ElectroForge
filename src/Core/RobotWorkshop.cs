using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ElectroForge.Core
{
    /// <summary>Deterministic starting assemblies shared by the local picker and the model tool.</summary>
    public static class RobotWorkshop
    {
        public static string Match(string goal)
        {
            var s = (goal ?? "").Trim().ToLowerInvariant();
            if (s.Length == 0 || s.Length > 2000) throw new ArgumentException("请填写 1–2000 字的机器人需求。");
            Func<string[], bool> has = words => words.Any(w => s.Contains(w));
            if (has(new[] { "机械臂", "舵机", "servo", "robot arm" })) return "arm";
            if (has(new[] { "升降", "推杆", "lift" })) return "lift";
            if (has(new[] { "四驱", "越野", "4wd", "四轮驱动" })) return "rover";
            if (has(new[] { "模块化", "轴承", "传动轴", "modular" })) return "modular";
            if (has(new[] { "小车", "底盘", "双驱", "两驱", "差速", "巡线", "巡检", "移动机器人", "car", "differential" })) return "differential";
            throw new ArgumentException("未匹配到本地结构。可尝试双驱小车、四驱越野车、模块化小车、升降台或机械臂。");
        }

        public static BlockAssembly Create(string kind, BlockAssembly current)
        {
            BlockAssembly draft;
            switch (kind)
            {
                case "differential": draft = BlockAssembly.DemoCar(); break;
                case "rover": draft = BlockAssembly.Demo4wdOffroad(); break;
                case "modular": draft = BlockAssembly.DemoModularCar(); break;
                case "arm": draft = BlockAssembly.DemoServoArm(); break;
                case "lift": draft = BlockAssembly.DemoLiftPlatform(); break;
                default: throw new ArgumentException("未知机器人结构。");
            }
            if (current != null)
            {
                draft.Environment = current.Copy().Environment;
                DriveController.Inherit(current, draft);
            }
            draft.Validate();
            return draft;
        }
    }

    public enum DriveRoute { Automatic, Reverse, Throttle, ThrottleReverse, Steer, SteerReverse, Neutral }

    /// <summary>Project-level controls live alongside part-specific inputs. No OS shortcuts or executable commands.</summary>
    public static class DriveController
    {
        // Persistent order: increase, decrease, left, right, neutral, power, pause, reset.
        public static string[] Defaults() { return new[] { "W", "S", "A", "D", "X", "Space", "P", "R" }; }

        internal static bool Valid(string[] keys)
        {
            return keys != null && keys.Length == 8 && keys.Distinct().Count() == keys.Length &&
                keys.All(k => k == "Space" || (k != null && k.Length == 1 && k[0] >= 'A' && k[0] <= 'Z' && k != "H"));
        }

        public static string[] Read(BlockAssembly machine)
        {
            return machine == null || !Valid(machine.DriveKeys) ? Defaults() : (string[])machine.DriveKeys.Clone();
        }

        public static void Bind(BlockAssembly machine, string[] keys)
        {
            if (machine == null) throw new ArgumentNullException("machine");
            if (!Valid(keys)) throw new InvalidDataException("请为每个动作选择不同的字母键或空格。H 保留用于聚焦。");
            machine.DriveKeys = (string[])keys.Clone();
        }

        public static void Inherit(BlockAssembly source, BlockAssembly destination)
        {
            if (source != null) destination.MomentaryDrive = source.MomentaryDrive;
            if (source != null && source.DriveKeys != null) Bind(destination, Read(source));
        }

        private static bool IsDrive(BlockInput b, string id)
        {
            return b != null && string.Equals(b.BlockId, id, StringComparison.OrdinalIgnoreCase) &&
                (b.Action == "drive" || b.Action == "drive_reverse") &&
                (b.Source == "axis:throttle" || b.Source == "axis:steer" || b.Source == "axis:auto" || b.Source == "axis:neutral");
        }

        public static DriveRoute RouteFor(BlockAssembly machine, string id)
        {
            var route = machine.Inputs == null ? null : machine.Inputs.LastOrDefault(b => IsDrive(b, id));
            if (route == null) return DriveRoute.Automatic;
            var reverse = route.Action == "drive_reverse";
            if (route.Source == "axis:neutral") return DriveRoute.Neutral;
            if (route.Source == "axis:throttle") return reverse ? DriveRoute.ThrottleReverse : DriveRoute.Throttle;
            if (route.Source == "axis:steer") return reverse ? DriveRoute.SteerReverse : DriveRoute.Steer;
            return reverse ? DriveRoute.Reverse : DriveRoute.Automatic;
        }

        public static void SetRoute(BlockAssembly machine, string id, DriveRoute route)
        {
            if (!machine.Instances.Any(b => b.Id == id) || !Enum.IsDefined(typeof(DriveRoute), route))
                throw new InvalidDataException("执行器或控制轴无效。");
            if (RouteFor(machine, id) == route) return;
            if (machine.Inputs == null) machine.Inputs = new List<BlockInput>();
            machine.Inputs.RemoveAll(b => IsDrive(b, id));
            if (route == DriveRoute.Automatic) return;
            machine.Inputs.Add(new BlockInput {
                BlockId = id,
                Source = route == DriveRoute.Reverse ? "axis:auto" : route == DriveRoute.Neutral ? "axis:neutral" :
                    (route == DriveRoute.Throttle || route == DriveRoute.ThrottleReverse) ? "axis:throttle" : "axis:steer",
                Action = route == DriveRoute.Reverse || route == DriveRoute.SteerReverse || route == DriveRoute.ThrottleReverse ? "drive_reverse" : "drive"
            });
        }
    }
}
