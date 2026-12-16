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

        private static bool IsCustomChannel(BlockInput b, string id)
        {
            return b != null && string.Equals(b.BlockId, id, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(b.Source) &&
                b.Source.StartsWith("channel:", StringComparison.OrdinalIgnoreCase) &&
                (b.Action == "drive" || b.Action == "drive_reverse" || b.Action == "gate" || b.Action == "hbridge");
        }

        public static string ChannelFor(BlockAssembly machine, string id, out bool reversed)
        {
            reversed = false;
            if (machine == null || machine.Inputs == null || string.IsNullOrWhiteSpace(id)) return null;
            var binding = machine.Inputs.LastOrDefault(b => IsCustomChannel(b, id));
            if (binding == null) return null;
            reversed = string.Equals(binding.Action, "drive_reverse", StringComparison.OrdinalIgnoreCase);
            var name = binding.Source.Substring("channel:".Length).Trim();
            return name.Length > 0 ? name : null;
        }

        public static void SetChannel(BlockAssembly machine, string id, string channelName, bool reversed = false, string action = null)
        {
            if (machine == null || machine.Instances == null || !machine.Instances.Any(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("执行器或器件不存在。");
            if (machine.Inputs == null) machine.Inputs = new List<BlockInput>();
            machine.Inputs.RemoveAll(b => IsCustomChannel(b, id) || IsDrive(b, id));
            if (string.IsNullOrWhiteSpace(channelName)) return;
            var clean = channelName.Trim();
            if (clean.Length > 48 || !clean.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.'))
                throw new InvalidDataException("控制通道名仅允许 1–48 位字母、数字、下划线、短横线或点号。");
            var act = !string.IsNullOrWhiteSpace(action) ? action.Trim().ToLowerInvariant() : (reversed ? "drive_reverse" : "drive");
            machine.Inputs.Add(new BlockInput
            {
                BlockId = id,
                Source = "channel:" + clean,
                Action = act
            });
        }

        public static List<string> ListChannels(BlockAssembly machine)
        {
            var result = new List<string>();
            if (machine == null || machine.Inputs == null) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in machine.Inputs)
            {
                if (b == null || string.IsNullOrWhiteSpace(b.Source)) continue;
                if (b.Source.StartsWith("channel:", StringComparison.OrdinalIgnoreCase))
                {
                    var name = b.Source.Substring("channel:".Length).Trim();
                    if (name.Length > 0 && seen.Add(name)) result.Add(name);
                }
            }
            return result;
        }

        public static string PowerChannelFor(BlockAssembly machine, string blockId)
        {
            if (machine == null || machine.Inputs == null || string.IsNullOrWhiteSpace(blockId)) return null;
            var b = machine.Inputs.LastOrDefault(i =>
                i != null && string.Equals(i.BlockId, blockId, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(i.Source) &&
                i.Source.StartsWith("power:", StringComparison.OrdinalIgnoreCase));
            if (b == null) return null;
            var name = b.Source.Substring("power:".Length).Trim();
            return name.Length > 0 ? name : null;
        }

        public static void SetPowerChannel(BlockAssembly machine, string blockId, string powerChannelName)
        {
            if (machine == null || machine.Instances == null || !machine.Instances.Any(b => string.Equals(b.Id, blockId, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("电源或开关不存在。");
            if (machine.Inputs == null) machine.Inputs = new List<BlockInput>();
            machine.Inputs.RemoveAll(i =>
                i != null && string.Equals(i.BlockId, blockId, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(i.Source) &&
                i.Source.StartsWith("power:", StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrWhiteSpace(powerChannelName)) return;
            var clean = powerChannelName.Trim();
            if (clean.Length > 48 || !clean.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.'))
                throw new InvalidDataException("电源通道名仅允许 1–48 位字母、数字、下划线、短横线或点号。");
            machine.Inputs.Add(new BlockInput
            {
                BlockId = blockId,
                Source = "power:" + clean,
                Action = "power"
            });
        }
    }
}
