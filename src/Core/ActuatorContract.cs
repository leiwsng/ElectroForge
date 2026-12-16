using System;
using System.Globalization;
using System.Runtime.Serialization;
using System.Text;

namespace ElectroForge.Core
{
    /// <summary>
    /// Unified electrical-mechanical parameter contract shared by both 2D schematic actuators
    /// (fan / conveyor / hoist in ngspice) and 3D MuJoCo coupled actuators (TT / 775 / linear drives).
    /// </summary>
    [DataContract]
    public sealed class ActuatorElectroMechanicalProfile
    {
        [DataMember(Name = "profileId", Order = 1)] public string ProfileId { get; set; }
        [DataMember(Name = "armatureResistanceOhm", Order = 2)] public double ArmatureResistanceOhm { get; set; }
        [DataMember(Name = "armatureInductanceH", Order = 3)] public double ArmatureInductanceH { get; set; }
        [DataMember(Name = "torqueConstantNmPerA", Order = 4)] public double TorqueConstantNmPerA { get; set; }
        [DataMember(Name = "backEmfConstantVsPerRad", Order = 5)] public double BackEmfConstantVsPerRad { get; set; }
        [DataMember(Name = "rotorInertiaKgM2", Order = 6)] public double RotorInertiaKgM2 { get; set; }
        [DataMember(Name = "viscousDampingNmsPerRad", Order = 7)] public double ViscousDampingNmsPerRad { get; set; }
        [DataMember(Name = "gearRatio", Order = 8)] public double GearRatio { get; set; }
        [DataMember(Name = "transmissionEfficiency", Order = 9)] public double TransmissionEfficiency { get; set; }
        [DataMember(Name = "drumOrWheelRadiusMeters", Order = 10)] public double DrumOrWheelRadiusMeters { get; set; }
        [DataMember(Name = "staticLoadTorqueNm", Order = 11)] public double StaticLoadTorqueNm { get; set; }
        [DataMember(Name = "maxTorqueNm", Order = 12)] public double MaxTorqueNm { get; set; }

        public double EffectiveKeOutputVsPerRad { get { return BackEmfConstantVsPerRad * Math.Max(1e-6, GearRatio); } }
        public double EffectiveKtOutputNmPerA { get { return TorqueConstantNmPerA * Math.Max(1e-6, GearRatio) * Math.Max(0.01, TransmissionEfficiency); } }
        public double LinearTravelPerMotorRad { get { return GearRatio > 1e-6 ? DrumOrWheelRadiusMeters / GearRatio : 0.0; } }
    }

    public struct ActuatorCouplingOutput
    {
        public double ArmatureCurrentAmps;
        public double BackEmfVolts;
        public double ElectromagneticTorqueNm;
        public double NetTorqueNm;
        public double ElectricalPowerWatts;
        public double MechanicalPowerWatts;
    }

    /// <summary>
    /// Canonical contract unifying 2D SPICE actuator models and 3D real-time physics couplers.
    /// </summary>
    public interface IActuatorElectroMechanicalModel
    {
        ActuatorElectroMechanicalProfile Profile { get; }
        ActuatorCouplingOutput EvaluateInstantaneous(double appliedTerminalVolts, double outputRadPerSec, double extraSeriesResistanceOhm = 0.0);
        void WriteSpiceSubcircuit(StringBuilder deck, string subcktName);
        string FormatSpiceInstanceCall(string subcktName, double? overrideDamping = null, double? overrideInertia = null, double? overrideLoadTorque = null);
    }

    /// <summary>
    /// Canonical DC brushed electromechanical actuator model powering both 2D ngspice playback
    /// (DC motor / conveyor / hoist) and 3D MuJoCo bidirectional bus coupling.
    /// </summary>
    public sealed class DcBrushedActuatorModel : IActuatorElectroMechanicalModel
    {
        public ActuatorElectroMechanicalProfile Profile { get; private set; }

        public DcBrushedActuatorModel(ActuatorElectroMechanicalProfile profile)
        {
            if (profile == null) throw new ArgumentNullException("profile");
            Profile = profile;
        }

        public static DcBrushedActuatorModel Standard2DMotor(string kind = null, double loadMassOrDamping = 0.0001)
        {
            var isHoist = kind == Circuit.Hoist;
            var isConveyor = kind == Circuit.Conveyor;
            var linear = isHoist || isConveyor;
            var gear = isHoist ? 25.0 : (isConveyor ? 12.0 : 1.0);
            var radius = isHoist ? 0.035 : (isConveyor ? 0.030 : 0.0);
            var lever = linear ? radius / gear : 0.0;
            var inertia = 0.00002 + (linear ? loadMassOrDamping * lever * lever : 0.0);
            var gravityTorque = isHoist ? loadMassOrDamping * 9.80665 * lever : 0.0;
            return new DcBrushedActuatorModel(new ActuatorElectroMechanicalProfile
            {
                ProfileId = linear ? kind : "dc_motor_2d",
                ArmatureResistanceOhm = 4.0,
                ArmatureInductanceH = 0.005,
                TorqueConstantNmPerA = 0.025,
                BackEmfConstantVsPerRad = 0.025,
                RotorInertiaKgM2 = inertia,
                ViscousDampingNmsPerRad = linear ? 0.0001 : loadMassOrDamping,
                GearRatio = gear,
                TransmissionEfficiency = 1.0,
                DrumOrWheelRadiusMeters = radius,
                StaticLoadTorqueNm = gravityTorque,
                MaxTorqueNm = 10.0
            });
        }

        public static DcBrushedActuatorModel From3DParameters(string profileId, double raOhm, double keMotor, double ktMotor,
            double gearRatio, double efficiency, double loadTorqueNm, double maxTorqueNm)
        {
            return new DcBrushedActuatorModel(new ActuatorElectroMechanicalProfile
            {
                ProfileId = profileId ?? "dc_motor_3d",
                ArmatureResistanceOhm = Math.Max(0.05, raOhm),
                ArmatureInductanceH = 0.002,
                TorqueConstantNmPerA = Math.Max(1e-5, ktMotor),
                BackEmfConstantVsPerRad = Math.Max(1e-5, keMotor),
                RotorInertiaKgM2 = 2e-5,
                ViscousDampingNmsPerRad = 1e-4,
                GearRatio = Math.Max(1.0, gearRatio),
                TransmissionEfficiency = Math.Max(0.05, Math.Min(1.0, efficiency)),
                StaticLoadTorqueNm = Math.Max(0.0, loadTorqueNm),
                MaxTorqueNm = Math.Max(0.01, maxTorqueNm)
            });
        }

        public ActuatorCouplingOutput EvaluateInstantaneous(double appliedTerminalVolts, double outputRadPerSec, double extraSeriesResistanceOhm = 0.0)
        {
            var rEff = Math.Max(0.01, Profile.ArmatureResistanceOhm + Math.Max(0.0, extraSeriesResistanceOhm));
            return EvaluateSteadyArmature(appliedTerminalVolts, outputRadPerSec, rEff,
                Profile.EffectiveKeOutputVsPerRad, Profile.EffectiveKtOutputNmPerA,
                Profile.StaticLoadTorqueNm, Profile.MaxTorqueNm);
        }

        public static ActuatorCouplingOutput EvaluateSteadyArmature(double appliedTerminalVolts, double outputRadPerSec,
            double totalArmatureOhms, double keEff, double ktEff, double staticLoadNm, double maxTorqueNm)
        {
            var rEff = Math.Max(0.01, totalArmatureOhms);
            var backEmf = keEff * outputRadPerSec;
            var iArm = (appliedTerminalVolts - backEmf) / rEff;
            var rawEmTorque = ktEff * iArm;
            var satEmTorque = Clamp(rawEmTorque, -maxTorqueNm, maxTorqueNm);

            var sign = Math.Abs(outputRadPerSec) > 1e-3 ? Math.Sign(outputRadPerSec) : Math.Sign(satEmTorque);
            var netTorque = satEmTorque - sign * staticLoadNm;
            if (Math.Abs(outputRadPerSec) <= 1e-3 && Math.Sign(netTorque) != Math.Sign(satEmTorque))
                netTorque = 0.0;
            var netOut = Clamp(netTorque, -maxTorqueNm, maxTorqueNm);

            return new ActuatorCouplingOutput
            {
                ArmatureCurrentAmps = iArm,
                BackEmfVolts = backEmf,
                ElectromagneticTorqueNm = satEmTorque,
                NetTorqueNm = netOut,
                ElectricalPowerWatts = appliedTerminalVolts * iArm,
                MechanicalPowerWatts = Math.Max(0.0, satEmTorque * outputRadPerSec)
            };
        }

        public void WriteSpiceSubcircuit(StringBuilder deck, string subcktName)
        {
            var name = string.IsNullOrWhiteSpace(subcktName) ? "ef_dc_motor" : subcktName;
            var ke = Circuit.Number(Profile.BackEmfConstantVsPerRad);
            var kt = Circuit.Number(Profile.TorqueConstantNmPerA);
            deck.AppendLine(".subckt " + name + " p n params: damping=" + Circuit.Number(Profile.ViscousDampingNmsPerRad) +
                " inertia=" + Circuit.Number(Profile.RotorInertiaKgM2) +
                " loadtorque=" + Circuit.Number(Profile.StaticLoadTorqueNm));
            deck.AppendLine("Vsense p winding 0");
            deck.AppendLine("Rw winding coil " + Circuit.Number(Profile.ArmatureResistanceOhm));
            deck.AppendLine("Lw coil emf " + Circuit.Number(Profile.ArmatureInductanceH));
            deck.AppendLine("Eback emf n speed 0 " + ke);
            deck.AppendLine("Fdrive 0 speed Vsense " + kt);
            deck.AppendLine("Crotor speed 0 {inertia}");
            deck.AppendLine("Rdamping speed 0 {1/damping}");
            deck.AppendLine("Iload speed 0 DC {loadtorque}");
            deck.AppendLine("Fread 0 amps Vsense 1");
            deck.AppendLine("Rread amps 0 1");
            deck.AppendLine(".ends " + name);
        }

        public string FormatSpiceInstanceCall(string subcktName, double? overrideDamping = null,
            double? overrideInertia = null, double? overrideLoadTorque = null)
        {
            var name = string.IsNullOrWhiteSpace(subcktName) ? "ef_dc_motor" : subcktName;
            return name +
                " damping=" + Circuit.Number(overrideDamping ?? Profile.ViscousDampingNmsPerRad) +
                " inertia=" + Circuit.Number(overrideInertia ?? Profile.RotorInertiaKgM2) +
                " loadtorque=" + Circuit.Number(overrideLoadTorque ?? Profile.StaticLoadTorqueNm);
        }

        private static double Clamp(double val, double min, double max)
        {
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }
    }
}
