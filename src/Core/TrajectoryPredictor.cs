using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class TrajectorySample
    {
        [DataMember(Name = "timeSeconds", Order = 1)] public double TimeSeconds { get; set; }
        [DataMember(Name = "x", Order = 2)] public double X { get; set; }
        [DataMember(Name = "y", Order = 3)] public double Y { get; set; }
        [DataMember(Name = "z", Order = 4)] public double Z { get; set; }
        [DataMember(Name = "yawRad", Order = 5)] public double YawRad { get; set; }
        [DataMember(Name = "speedMps", Order = 6)] public double SpeedMps { get; set; }
        [DataMember(Name = "currentAmps", Order = 7)] public double CurrentAmps { get; set; }
        [DataMember(Name = "minClearanceMeters", Order = 8)] public double MinClearanceMeters { get; set; }
        [DataMember(Name = "obstacleCollision", Order = 9)] public bool ObstacleCollision { get; set; }
        [DataMember(Name = "collidedObstacleId", EmitDefaultValue = false, Order = 10)] public string CollidedObstacleId { get; set; }
        [DataMember(Name = "footprintCornersXY", EmitDefaultValue = false, Order = 11)] public double[][] FootprintCornersXY { get; set; }
    }

    [DataContract]
    public sealed class TrajectoryPredictionReport
    {
        [DataMember(Name = "available", Order = 1)] public bool Available { get; set; }
        [DataMember(Name = "durationSeconds", Order = 2)] public double DurationSeconds { get; set; }
        [DataMember(Name = "finalX", Order = 3)] public double FinalX { get; set; }
        [DataMember(Name = "finalY", Order = 4)] public double FinalY { get; set; }
        [DataMember(Name = "peakSpeedMps", Order = 5)] public double PeakSpeedMps { get; set; }
        [DataMember(Name = "peakCurrentAmps", Order = 6)] public double PeakCurrentAmps { get; set; }
        [DataMember(Name = "collisionDetected", Order = 7)] public bool CollisionDetected { get; set; }
        [DataMember(Name = "firstCollisionIndex", Order = 8)] public int FirstCollisionIndex { get; set; }
        [DataMember(Name = "firstCollisionTimeSeconds", Order = 9)] public double FirstCollisionTimeSeconds { get; set; }
        [DataMember(Name = "firstCollisionX", Order = 10)] public double FirstCollisionX { get; set; }
        [DataMember(Name = "firstCollisionY", Order = 11)] public double FirstCollisionY { get; set; }
        [DataMember(Name = "firstCollisionObstacleId", EmitDefaultValue = false, Order = 12)] public string FirstCollisionObstacleId { get; set; }
        [DataMember(Name = "firstCollisionObstacleIndex", Order = 13)] public int FirstCollisionObstacleIndex { get; set; }
        [DataMember(Name = "minClearanceMeters", Order = 14)] public double MinClearanceMeters { get; set; }
        [DataMember(Name = "footprintLengthMeters", Order = 15)] public double FootprintLengthMeters { get; set; }
        [DataMember(Name = "footprintWidthMeters", Order = 16)] public double FootprintWidthMeters { get; set; }
        [DataMember(Name = "warningSummary", EmitDefaultValue = false, Order = 17)] public string WarningSummary { get; set; }
        [DataMember(Name = "samples", Order = 18)] public List<TrajectorySample> Samples { get; set; }
    }

    /// <summary>
    /// Predicts 2D/3D robot trajectory with full oriented chassis collision-envelope tracking,
    /// obstacle clearance calculation, and collision-truncation diagnostics.
    /// </summary>
    public static class TrajectoryPredictor
    {
        public static TrajectoryPredictionReport Predict(BlockAssembly assembly, double durationSeconds = 2.0,
            double throttle = 1.0, double steer = 0.0, bool powerOn = true,
            IDictionary<string, double> channels = null, IDictionary<string, bool> domainPower = null)
        {
            if (assembly == null) throw new ArgumentNullException("assembly");
            var snapshot = assembly.Copy();
            var plan = snapshot.CompilePlan("trajectory_predict");
            var env = snapshot.Environment ?? BlockEnvironment.Default();
            var obstacles = env.Obstacles ?? new List<TerrainObstacle>();
            var g = snapshot.GridMeters > 0 ? snapshot.GridMeters : BlockAssembly.DefaultGrid;

            // Compute primary assembly's true 2D local footprint envelope (including attached wheels/bumpers)
            double locMinX, locMaxX, locMinY, locMaxY, locMinZ, locMaxZ;
            ComputePrimaryFootprintBounds(snapshot, plan, g, out locMinX, out locMaxX, out locMinY, out locMaxY, out locMinZ, out locMaxZ);
            var fpLen = Math.Max(0.02, locMaxX - locMinX);
            var fpWid = Math.Max(0.02, locMaxY - locMinY);

            var stepsTotal = Math.Max(8, (int)Math.Round(durationSeconds / 0.002));
            const int substeps = 8;
            var frameCount = Math.Max(1, stepsTotal / substeps);
            var samples = new List<TrajectorySample>(frameCount);

            var firstColIdx = -1;
            var firstColObsIdx = -1;
            string firstColObsId = null;
            double firstColTime = 0, firstColX = 0, firstColY = 0;
            var globalMinClearance = double.PositiveInfinity;
            double peakSpeed = 0, peakI = 0;
            var slopeRad = plan.SlopeDegrees * Math.PI / 180.0;

            using (var session = MuJoCoRuntime.CreateSession(plan))
            {
                for (var i = 0; i < frameCount; i++)
                {
                    var f = session.StepCoupled(snapshot, throttle, steer, powerOn, substeps, false, channels, domainPower);
                    if (f.Poses == null || f.Poses.Length == 0 ||
                        !Circuit.Finite(f.Poses[0].X) || !Circuit.Finite(f.Poses[0].Y) ||
                        !Circuit.Finite(f.SpeedMps) || Math.Abs(f.SpeedMps) > 50 || !Circuit.Finite(f.TotalCurrentAmps))
                        throw new InvalidOperationException("轨迹无效，请检查装配、初始碰撞与驱动参数。");

                    var p0 = f.Poses[0];
                    var yaw = ComputeYawRad(p0.Qw, p0.Qx, p0.Qy, p0.Qz);
                    var corners = TransformFootprintCorners(p0, locMinX, locMaxX, locMinY, locMaxY);

                    var minClr = double.PositiveInfinity;
                    int hitObsIdx = -1;
                    string hitObsId = null;
                    for (var oi = 0; oi < obstacles.Count; oi++)
                    {
                        var obs = obstacles[oi];
                        if (obs == null) continue;
                        // Check vertical overlap: low speed bumps (<= 0.015 m) are traversable terrain, not blocking walls unless clearance = 0 & tall
                        var obsCorners = ObstacleCornersXY(obs);
                        var d = PolygonDistance2D(corners, obsCorners);
                        var isBlockingHeight = obs.HeightZ >= 0.018 || !string.Equals(obs.Kind, "ramp", StringComparison.OrdinalIgnoreCase);
                        if (d < minClr)
                        {
                            minClr = d;
                            if (d <= 0.0025 && isBlockingHeight)
                            {
                                hitObsIdx = oi;
                                hitObsId = string.IsNullOrEmpty(obs.Id) ? ("obs_" + (oi + 1)) : obs.Id;
                            }
                        }
                    }

                    if (minClr < globalMinClearance) globalMinClearance = minClr;
                    var collided = hitObsIdx >= 0;
                    if (collided && firstColIdx < 0)
                    {
                        firstColIdx = i;
                        firstColObsIdx = hitObsIdx;
                        firstColObsId = hitObsId;
                        firstColTime = f.TimeSeconds;
                        firstColX = p0.X;
                        firstColY = p0.Y;
                    }

                    if (Math.Abs(f.SpeedMps) > peakSpeed) peakSpeed = Math.Abs(f.SpeedMps);
                    if (Math.Abs(f.TotalCurrentAmps) > peakI) peakI = Math.Abs(f.TotalCurrentAmps);

                    samples.Add(new TrajectorySample
                    {
                        TimeSeconds = f.TimeSeconds,
                        X = p0.X,
                        Y = p0.Y,
                        Z = p0.Z,
                        YawRad = yaw,
                        SpeedMps = f.SpeedMps,
                        CurrentAmps = f.TotalCurrentAmps,
                        MinClearanceMeters = double.IsInfinity(minClr) ? 9.99 : minClr,
                        ObstacleCollision = collided,
                        CollidedObstacleId = hitObsId,
                        FootprintCornersXY = corners
                    });
                }
            }

            var last = samples.Last();
            var inv = CultureInfo.InvariantCulture;
            var warn = firstColIdx >= 0
                ? string.Format(inv, "⚠ 车体碰撞包络在 {0:0.00} s 处触碰障碍 #{1}（已截断安全轨迹 · 碰撞点 ({2:0.000}, {3:0.000}) m）",
                    firstColTime, firstColObsIdx + 1, firstColX, firstColY)
                : (obstacles.Count > 0 && !double.IsInfinity(globalMinClearance)
                    ? string.Format(inv, "✓ 全程车体包络无碰撞 · 最小障碍净距 {0:0.1} mm", globalMinClearance * 1000.0)
                    : "✓ 无障碍碰撞风险（空场地）");

            return new TrajectoryPredictionReport
            {
                Available = true,
                DurationSeconds = durationSeconds,
                FinalX = last.X,
                FinalY = last.Y,
                PeakSpeedMps = peakSpeed,
                PeakCurrentAmps = peakI,
                CollisionDetected = firstColIdx >= 0,
                FirstCollisionIndex = firstColIdx,
                FirstCollisionTimeSeconds = firstColTime,
                FirstCollisionX = firstColX,
                FirstCollisionY = firstColY,
                FirstCollisionObstacleId = firstColObsId,
                FirstCollisionObstacleIndex = firstColObsIdx,
                MinClearanceMeters = double.IsInfinity(globalMinClearance) ? 9.99 : globalMinClearance,
                FootprintLengthMeters = fpLen,
                FootprintWidthMeters = fpWid,
                WarningSummary = warn,
                Samples = samples
            };
        }

        private static void ComputePrimaryFootprintBounds(BlockAssembly assembly, CompiledMachinePlan plan, double g,
            out double minX, out double maxX, out double minY, out double maxY, out double minZ, out double maxZ)
        {
            minX = double.MaxValue; maxX = double.MinValue;
            minY = double.MaxValue; maxY = double.MinValue;
            minZ = double.MaxValue; maxZ = double.MinValue;

            IEnumerable<BlockInstance> targetBlocks = assembly.Instances;
            if (plan != null && plan.Bodies != null && plan.Bodies.Count > 0 && plan.Bodies[0].Blocks != null && plan.Bodies[0].Blocks.Count > 0)
            {
                // Include root chassis_0 blocks + any articulated blocks touching chassis_0
                var rootBlocks = new List<BlockInstance>(plan.Bodies[0].Blocks);
                foreach (var b in assembly.Instances)
                {
                    if (rootBlocks.Any(r => string.Equals(r.Id, b.Id, StringComparison.OrdinalIgnoreCase))) continue;
                    if (rootBlocks.Any(r => BlockAssembly.Touches(r, b))) rootBlocks.Add(b);
                }
                targetBlocks = rootBlocks;
            }

            foreach (var b in targetBlocks)
            {
                var d = BlockCatalog.Get(b.Type);
                var sz = BlockAssembly.EffectiveSize(b);
                var x0 = b.X * g;
                var x1 = (b.X + sz[0]) * g;
                var y0 = b.Y * g;
                var y1 = (b.Y + sz[1]) * g;
                var z0 = b.Z * g;
                var z1 = (b.Z + sz[2]) * g;
                if (d.Kind == "wheel" || d.Kind == "caster")
                {
                    var cx = (x0 + x1) * 0.5;
                    var cy = (y0 + y1) * 0.5;
                    var r = Math.Max(0.005, MechanicalPhysicsCalculator.GetParam(b, "radiusM", d.RadiusMeters));
                    var w = Math.Max(0.004, MechanicalPhysicsCalculator.GetParam(b, "widthM", d.WidthMeters));
                    x0 = Math.Min(x0, cx - r); x1 = Math.Max(x1, cx + r);
                    y0 = Math.Min(y0, cy - w * 0.5); y1 = Math.Max(y1, cy + w * 0.5);
                }
                if (x0 < minX) minX = x0;
                if (x1 > maxX) maxX = x1;
                if (y0 < minY) minY = y0;
                if (y1 > maxY) maxY = y1;
                if (z0 < minZ) minZ = z0;
                if (z1 > maxZ) maxZ = z1;
            }
            if (minX > maxX) { minX = -0.05; maxX = 0.05; minY = -0.05; maxY = 0.05; minZ = 0; maxZ = 0.05; }
        }

        private static double ComputeYawRad(double qw, double qx, double qy, double qz)
        {
            var sinyCosp = 2.0 * (qw * qz + qx * qy);
            var cosyCosp = 1.0 - 2.0 * (qy * qy + qz * qz);
            return Math.Atan2(sinyCosp, cosyCosp);
        }

        private static double[][] TransformFootprintCorners(BodyPose pose, double minX, double maxX, double minY, double maxY)
        {
            var local = new[]
            {
                new[] { minX, minY },
                new[] { maxX, minY },
                new[] { maxX, maxY },
                new[] { minX, maxY }
            };
            var res = new double[4][];
            for (var i = 0; i < 4; i++)
            {
                double rx, ry, rz;
                ClosedLoopFeedback.RotateByQuat(pose.Qw, pose.Qx, pose.Qy, pose.Qz, local[i][0], local[i][1], 0.0, out rx, out ry, out rz);
                res[i] = new[] { pose.X + rx, pose.Y + ry };
            }
            return res;
        }

        private static double[][] ObstacleCornersXY(TerrainObstacle obs)
        {
            var yaw = obs.YawDegrees * Math.PI / 180.0;
            var c = Math.Cos(yaw);
            var s = Math.Sin(yaw);
            var hx = obs.LengthX * 0.5;
            var hy = obs.WidthY * 0.5;
            var local = new[]
            {
                new[] { -hx, -hy },
                new[] { hx, -hy },
                new[] { hx, hy },
                new[] { -hx, hy }
            };
            var res = new double[4][];
            for (var i = 0; i < 4; i++)
                res[i] = new[] { obs.X + local[i][0] * c - local[i][1] * s, obs.Y + local[i][0] * s + local[i][1] * c };
            return res;
        }

        private static double PolygonDistance2D(double[][] polyA, double[][] polyB)
        {
            if (PolygonsOverlapSat(polyA, polyB)) return 0.0;
            var best = double.PositiveInfinity;
            for (var i = 0; i < polyA.Length; i++)
            {
                var p = polyA[i];
                for (var j = 0; j < polyB.Length; j++)
                {
                    var q0 = polyB[j];
                    var q1 = polyB[(j + 1) % polyB.Length];
                    var d = PointToSegmentDist(p[0], p[1], q0[0], q0[1], q1[0], q1[1]);
                    if (d < best) best = d;
                }
            }
            for (var i = 0; i < polyB.Length; i++)
            {
                var p = polyB[i];
                for (var j = 0; j < polyA.Length; j++)
                {
                    var q0 = polyA[j];
                    var q1 = polyA[(j + 1) % polyA.Length];
                    var d = PointToSegmentDist(p[0], p[1], q0[0], q0[1], q1[0], q1[1]);
                    if (d < best) best = d;
                }
            }
            return best;
        }

        private static bool PolygonsOverlapSat(double[][] polyA, double[][] polyB)
        {
            return !HasSeparatingAxis(polyA, polyB) && !HasSeparatingAxis(polyB, polyA);
        }

        private static bool HasSeparatingAxis(double[][] polyA, double[][] polyB)
        {
            for (var i = 0; i < polyA.Length; i++)
            {
                var p0 = polyA[i];
                var p1 = polyA[(i + 1) % polyA.Length];
                var nx = -(p1[1] - p0[1]);
                var ny = p1[0] - p0[0];
                double minA = double.MaxValue, maxA = double.MinValue;
                for (var k = 0; k < polyA.Length; k++)
                {
                    var pr = polyA[k][0] * nx + polyA[k][1] * ny;
                    if (pr < minA) minA = pr;
                    if (pr > maxA) maxA = pr;
                }
                double minB = double.MaxValue, maxB = double.MinValue;
                for (var k = 0; k < polyB.Length; k++)
                {
                    var pr = polyB[k][0] * nx + polyB[k][1] * ny;
                    if (pr < minB) minB = pr;
                    if (pr > maxB) maxB = pr;
                }
                if (maxA < minB - 1e-9 || maxB < minA - 1e-9) return true;
            }
            return false;
        }

        private static double PointToSegmentDist(double px, double py, double ax, double ay, double bx, double by)
        {
            var dx = bx - ax;
            var dy = by - ay;
            var l2 = dx * dx + dy * dy;
            if (l2 < 1e-12) return Math.Sqrt((px - ax) * (px - ax) + (py - ay) * (py - ay));
            var t = Math.Max(0.0, Math.Min(1.0, ((px - ax) * dx + (py - ay) * dy) / l2));
            var qx = ax + t * dx;
            var qy = ay + t * dy;
            return Math.Sqrt((px - qx) * (px - qx) + (py - qy) * (py - qy));
        }
    }
}
