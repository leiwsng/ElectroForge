using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    /// <summary>
    /// General-purpose, engine-agnostic mechanical assembly and physical environment model.
    /// Supports rigid bodies, colliders, joints, motor-shaft couplings, and environment
    /// parameters for cars, conveyors, hoists, robotic arms, and general electromechanical devices.
    /// </summary>
    [DataContract]
    public sealed class MechanicalWorld
    {
        [DataMember(Name = "bodies")] public List<RigidBody> Bodies { get; set; }
        [DataMember(Name = "joints")] public List<MechanicalJoint> Joints { get; set; }
        [DataMember(Name = "motorLinks")] public List<MotorShaftLink> MotorLinks { get; set; }
        [DataMember(Name = "environment")] public PhysicsEnvironment Environment { get; set; }

        public static MechanicalWorld CreateDefault()
        {
            return new MechanicalWorld
            {
                Bodies = new List<RigidBody>(),
                Joints = new List<MechanicalJoint>(),
                MotorLinks = new List<MotorShaftLink>(),
                Environment = PhysicsEnvironment.Default()
            };
        }

        public void Validate()
        {
            if (Bodies == null || Bodies.Count > 128)
                throw new InvalidDataException("机械刚体列表无效或超过 128 个上限。");
            var bodyIds = new HashSet<Guid>();
            foreach (var body in Bodies)
            {
                Guid id;
                if (body == null || !Guid.TryParse(body.Id, out id) || !bodyIds.Add(id) ||
                    string.IsNullOrWhiteSpace(body.Name) ||
                    !Circuit.Finite(body.MassKg) || body.MassKg <= 0 || body.MassKg > 1e5 ||
                    !Circuit.Finite(body.InertiaKgM2) || body.InertiaKgM2 <= 0)
                    throw new InvalidDataException("刚体定义无效（需有效 ID、正质量与正转动惯量）。");
            }
            var jointIds = new HashSet<Guid>();
            foreach (var joint in Joints ?? new List<MechanicalJoint>())
            {
                Guid id, parentId, childId;
                if (joint == null || !Guid.TryParse(joint.Id, out id) || !jointIds.Add(id) ||
                    !Guid.TryParse(joint.ParentBodyId, out parentId) || !bodyIds.Contains(parentId) ||
                    !Guid.TryParse(joint.ChildBodyId, out childId) || !bodyIds.Contains(childId) ||
                    parentId == childId ||
                    !Circuit.Finite(joint.ViscousDamping) || joint.ViscousDamping < 0)
                    throw new InvalidDataException("机械关节定义或连接的刚体 ID 无效。");
            }
            foreach (var link in MotorLinks ?? new List<MotorShaftLink>())
            {
                Guid id, jid;
                if (link == null || !Guid.TryParse(link.Id, out id) ||
                    string.IsNullOrWhiteSpace(link.MotorDesignator) ||
                    !Guid.TryParse(link.JointId, out jid) || !jointIds.Contains(jid) ||
                    !Circuit.Finite(link.GearRatio) || link.GearRatio <= 0 || link.GearRatio > 1000 ||
                    !Circuit.Finite(link.Efficiency) || link.Efficiency <= 0.05 || link.Efficiency > 1.0 ||
                    !Circuit.Finite(link.WheelRadiusMeters) || link.WheelRadiusMeters <= 0 || link.WheelRadiusMeters > 10)
                    throw new InvalidDataException("电机轴与机械关节耦合参数无效。");
            }
            (Environment ?? PhysicsEnvironment.Default()).Validate();
        }
    }

    [DataContract]
    public sealed class RigidBody
    {
        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "role")] public string Role { get; set; }
        [DataMember(Name = "massKg")] public double MassKg { get; set; }
        [DataMember(Name = "inertiaKgM2")] public double InertiaKgM2 { get; set; }
        [DataMember(Name = "x")] public double X { get; set; }
        [DataMember(Name = "y")] public double Y { get; set; }
        [DataMember(Name = "z")] public double Z { get; set; }
        [DataMember(Name = "lengthMeters", EmitDefaultValue = false)] public double LengthMeters { get; set; }
        [DataMember(Name = "widthMeters", EmitDefaultValue = false)] public double WidthMeters { get; set; }
        [DataMember(Name = "heightMeters", EmitDefaultValue = false)] public double HeightMeters { get; set; }
        [DataMember(Name = "radiusMeters", EmitDefaultValue = false)] public double RadiusMeters { get; set; }
        [DataMember(Name = "collider")] public string Collider { get; set; }
        [DataMember(Name = "model3dUri", EmitDefaultValue = false)] public string Model3dUri { get; set; }
    }

    [DataContract]
    public sealed class MechanicalJoint
    {
        public const string Fixed = "fixed";
        public const string Revolute = "revolute";
        public const string WheelDrive = "wheel_drive";

        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "kind")] public string Kind { get; set; }
        [DataMember(Name = "parentBodyId")] public string ParentBodyId { get; set; }
        [DataMember(Name = "childBodyId")] public string ChildBodyId { get; set; }
        [DataMember(Name = "anchorX")] public double AnchorX { get; set; }
        [DataMember(Name = "anchorY")] public double AnchorY { get; set; }
        [DataMember(Name = "anchorZ")] public double AnchorZ { get; set; }
        [DataMember(Name = "viscousDamping")] public double ViscousDamping { get; set; }
        [DataMember(Name = "blocked", EmitDefaultValue = false)] public bool Blocked { get; set; }
    }

    [DataContract]
    public sealed class MotorShaftLink
    {
        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "motorDesignator")] public string MotorDesignator { get; set; }
        [DataMember(Name = "jointId")] public string JointId { get; set; }
        [DataMember(Name = "gearRatio")] public double GearRatio { get; set; }
        [DataMember(Name = "efficiency")] public double Efficiency { get; set; }
        [DataMember(Name = "wheelRadiusMeters")] public double WheelRadiusMeters { get; set; }
        [DataMember(Name = "side", EmitDefaultValue = false)] public string Side { get; set; }
    }

    [DataContract]
    public sealed class EnvironmentObstacle
    {
        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "x")] public double X { get; set; }
        [DataMember(Name = "y")] public double Y { get; set; }
        [DataMember(Name = "lengthMeters")] public double LengthMeters { get; set; }
        [DataMember(Name = "widthMeters")] public double WidthMeters { get; set; }
        [DataMember(Name = "heightMeters")] public double HeightMeters { get; set; }
    }

    [DataContract]
    public sealed class PhysicsEnvironment
    {
        [DataMember(Name = "gravityMps2")] public double GravityMps2 { get; set; }
        [DataMember(Name = "groundFriction")] public double GroundFriction { get; set; }
        [DataMember(Name = "rollingResistance")] public double RollingResistance { get; set; }
        [DataMember(Name = "slopeDegrees")] public double SlopeDegrees { get; set; }
        [DataMember(Name = "obstacles", EmitDefaultValue = false)] public List<EnvironmentObstacle> Obstacles { get; set; }

        public static PhysicsEnvironment Default()
        {
            return new PhysicsEnvironment
            {
                GravityMps2 = 9.81,
                GroundFriction = 0.7,
                RollingResistance = 0.02,
                SlopeDegrees = 0.0,
                Obstacles = new List<EnvironmentObstacle>()
            };
        }

        public void Validate()
        {
            if (!Circuit.Finite(GravityMps2) || GravityMps2 < 0 || GravityMps2 > 50)
                throw new InvalidDataException("重力加速度须在 0–50 m/s² 内。");
            if (!Circuit.Finite(GroundFriction) || GroundFriction < 0 || GroundFriction > 3)
                throw new InvalidDataException("地面摩擦系数须在 0–3 内。");
            if (!Circuit.Finite(RollingResistance) || RollingResistance < 0 || RollingResistance > 0.5)
                throw new InvalidDataException("滚动阻力系数须在 0–0.5 内。");
            if (!Circuit.Finite(SlopeDegrees) || Math.Abs(SlopeDegrees) > 60)
                throw new InvalidDataException("坡度角须在 ±60° 内。");
        }
    }

    /// <summary>
    /// High-level assembly builders that operate strictly through the common Project + MechanicalWorld API.
    /// </summary>
    public static class MechanicalBuilder
    {
        /// <summary>
        /// Assembles a complete dual-motor differential-drive electric car from scratch:
        /// Battery + internal resistance + main power switch + left/right drive circuits +
        /// left/right DC motors + chassis & wheel rigid bodies + wheel drive joints + shaft couplings.
        /// </summary>
        public static Project AssembleDualMotorCar(string name = "双电机差速电动小车",
            double batteryVolts = 12.0, double chassisMassKg = 1.8, double slopeDegrees = 0.0)
        {
            var project = Project.Create(name);
            project.Stop = 1.0;
            project.Step = 0.002;
            project.PreferredAnalysis = "tran";

            // Electrical circuit: Battery -> Internal Resistance (0.5 ohm) -> Power Switch -> Left/Right Drive -> Motors
            var vBat = project.Add(Circuit.Battery, "vbat_emf", "0", batteryVolts);
            vBat.X = 104; vBat.Y = 136; vBat.Rotation = 1; vBat.Mirrored = false;
            var rBat = project.Add(Circuit.Resistor, "vbat_emf", "vbat", 0.5);
            rBat.X = 240; rBat.Y = 88;
            var swMain = project.Add(Circuit.ManualSwitch, "vbat", "bus", 1); // 1 = closed
            swMain.X = 400; swMain.Y = 88;

            // Left & right series drive resistors (can be adjusted or replaced by PWM/H-bridge for differential steering)
            var rLeft = project.Add(Circuit.Resistor, "bus", "left_drv", 0.1);
            rLeft.X = 560; rLeft.Y = 88;
            var mLeft = project.Add(Circuit.DcMotor, "left_drv", "0", MotorModel.DefaultDamping);
            mLeft.X = 688; mLeft.Y = 136; mLeft.Rotation = 1;

            var rRight = project.Add(Circuit.Resistor, "bus", "right_drv", 0.1);
            rRight.X = 560; rRight.Y = 232;
            var mRight = project.Add(Circuit.DcMotor, "right_drv", "0", MotorModel.DefaultDamping);
            mRight.X = 688; mRight.Y = 280; mRight.Rotation = 1;

            // General MechanicalWorld assembly
            var world = MechanicalWorld.CreateDefault();
            world.Environment.SlopeDegrees = slopeDegrees;

            var chassis = new RigidBody
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = "车架底盘",
                Role = "chassis",
                MassKg = chassisMassKg,
                InertiaKgM2 = chassisMassKg * (0.24 * 0.24 + 0.18 * 0.18) / 12.0,
                X = 0, Y = 0, Z = 0.06,
                LengthMeters = 0.24, WidthMeters = 0.18, HeightMeters = 0.05,
                Collider = "box"
            };
            var wheelRadius = 0.05;
            var wheelMass = 0.1;
            var wheelInertia = 0.5 * wheelMass * wheelRadius * wheelRadius;
            var leftWheel = new RigidBody
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = "左驱动轮",
                Role = "wheel",
                MassKg = wheelMass,
                InertiaKgM2 = wheelInertia,
                X = 0, Y = 0.09, Z = wheelRadius,
                RadiusMeters = wheelRadius, WidthMeters = 0.025,
                Collider = "cylinder"
            };
            var rightWheel = new RigidBody
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = "右驱动轮",
                Role = "wheel",
                MassKg = wheelMass,
                InertiaKgM2 = wheelInertia,
                X = 0, Y = -0.09, Z = wheelRadius,
                RadiusMeters = wheelRadius, WidthMeters = 0.025,
                Collider = "cylinder"
            };
            world.Bodies.AddRange(new[] { chassis, leftWheel, rightWheel });

            var leftJoint = new MechanicalJoint
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = "左轮驱动轴",
                Kind = MechanicalJoint.WheelDrive,
                ParentBodyId = chassis.Id,
                ChildBodyId = leftWheel.Id,
                AnchorX = 0, AnchorY = 0.09, AnchorZ = wheelRadius,
                ViscousDamping = 0.0004
            };
            var rightJoint = new MechanicalJoint
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = "右轮驱动轴",
                Kind = MechanicalJoint.WheelDrive,
                ParentBodyId = chassis.Id,
                ChildBodyId = rightWheel.Id,
                AnchorX = 0, AnchorY = -0.09, AnchorZ = wheelRadius,
                ViscousDamping = 0.0004
            };
            world.Joints.AddRange(new[] { leftJoint, rightJoint });

            world.MotorLinks.Add(new MotorShaftLink
            {
                Id = Guid.NewGuid().ToString("D"),
                MotorDesignator = mLeft.Designator,
                JointId = leftJoint.Id,
                GearRatio = 8.0,
                Efficiency = 0.85,
                WheelRadiusMeters = wheelRadius,
                Side = "left"
            });
            world.MotorLinks.Add(new MotorShaftLink
            {
                Id = Guid.NewGuid().ToString("D"),
                MotorDesignator = mRight.Designator,
                JointId = rightJoint.Id,
                GearRatio = 8.0,
                Efficiency = 0.85,
                WheelRadiusMeters = wheelRadius,
                Side = "right"
            });

            project.Mechanical = world;
            Circuit.Validate(project, true);
            return project;
        }
    }
}
